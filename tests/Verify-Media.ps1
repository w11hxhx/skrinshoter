param([string]$BuildDirectory = (Join-Path $PSScriptRoot '..\Skrinshoter.Decompiled\bin\Release\net48'), [switch]$BenchmarkOnly, [switch]$Test4K)
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path $BuildDirectory).Path
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Drawing
$app = [Reflection.Assembly]::LoadFrom("$root\Skrinshoter.exe")
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$blur = $app.GetType('SkrinshoterApp.BlurredImageProvider')
$method = $blur.GetMethod('GaussianBlur',$flags)
$rng = [Random]::new(42)
$data = [byte[]]::new(1920*1080*4)
$rng.NextBytes($data)
$bitmap = [Windows.Media.Imaging.WriteableBitmap]::new(1920,1080,96,96,[Windows.Media.PixelFormats]::Bgra32,$null)
$times = foreach ($i in 0..5) {
    $bitmap.WritePixels([Windows.Int32Rect]::new(0,0,1920,1080),$data,7680,0)
    $watch = [Diagnostics.Stopwatch]::StartNew()
    $method.Invoke($null,@($bitmap,4))
    if ($i) { $watch.ElapsedMilliseconds }
}
$bitmap.CopyPixels($data,7680,0)
$hash = [Convert]::ToBase64String([Security.Cryptography.SHA256]::Create().ComputeHash($data))
Write-Host "1080p blur median $(@($times | Sort-Object)[2]) ms, hash $hash"
if ($BenchmarkOnly) { return }
$BuildDirectory = $root
. "$PSScriptRoot/Load-TestDependencies.ps1"

$history = [SkrinshoterApp.UndoManager]::new($null)
$model = [Text.StringBuilder]::new('a')
$apply = [Action[Text.StringBuilder,string]]{ param($target,$value) $null = $target.Clear().Append($value) }
function Register-TestEdit($kind,$next) {
    $change = [SkrinshoterApp.ChangeObjectStateAction[Text.StringBuilder,string]]::new($kind,$model,$model.ToString(),$next,$apply,$true)
    $change.Redo()
    $history.RegisterAction($change)
}
Register-TestEdit ChangeText 'b'
Register-TestEdit Move 'c'
$history.UndoCommand.Execute($null)
if ($model.ToString() -ne 'b' -or !$history.RedoCommand.CanExecute($null)) { throw 'Undo failed' }
Register-TestEdit ChangeText 'd'
if ($history.RedoCommand.CanExecute($null)) { throw 'Merged edit retained stale redo history' }
$history.UndoCommand.Execute($null)
if ($model.ToString() -ne 'a') { throw 'Merged undo failed' }
$history.RedoCommand.Execute($null)
if ($model.ToString() -ne 'd') { throw 'Merged redo failed' }
Write-Host 'PASS: undo, redo and branching history'
foreach ($size in 1,3,8,121) {
    $tiny = [Windows.Media.Imaging.WriteableBitmap]::new($size,$size,96,96,[Windows.Media.PixelFormats]::Bgra32,$null)
    $result = $blur.GetMethod('CreateBlurredImage',$flags).Invoke($null,@($tiny,1.0))
    if ($result.PixelWidth -ne $size -or $result.PixelHeight -ne $size) { throw 'Blur size changed' }
}
$file = [IO.Path]::GetTempFileName()
$page = [IO.Path]::GetTempFileName()
try {
    $sample = [Drawing.Bitmap]::new(120,60)
    try {
        $sample.SetResolution(96,96)
        [SkrinshoterApp.Common.ImageHelpers]::SaveAsPng($sample,$file)
        [SkrinshoterApp.Common.ImageHelpers]::SaveAsJpeg($sample,$page,85)
        foreach ($path in $file,$page) {
            if ([SkrinshoterApp.Common.ImageHelpers]::GetImageDimensions($path) -ne $sample.Size) { throw 'Saved image dimensions changed' }
        }
        $small = [SkrinshoterApp.Common.ImageHelpers]::DownscaleImage($file,60,[Drawing.Imaging.ImageFormat]::Jpeg,80)
        try {
            if ([SkrinshoterApp.Common.ImageHelpers]::GetImageDimensions($small) -ne [Drawing.Size]::new(60,30)) { throw 'Incorrect JPEG downscale' }
        } finally { [IO.File]::Delete($small) }
        Write-Host 'PASS: PNG, JPEG and aspect-preserving downscale'
    } finally { $sample.Dispose() }
    Write-Host 'PASS: blur sizes'
} finally { [IO.File]::Delete($file); [IO.File]::Delete($page) }

$env:PATH = "$root\scrrec;$root;$env:PATH"
foreach ($dll in 'AudioVideoCore','FFmpeg.AutoGen','FFmpeg') {
    $null = [Reflection.Assembly]::LoadFrom("$root\scrrec\$dll.dll")
}
[FFmpeg.AutoGen.ffmpeg]::RootPath = "$root\scrrec"
$format = [AudioVideoCore.ImageFormat]::new(320,240,[AudioVideoCore.PixelFormat]::BGRA)
$src = [AudioVideoCore.UnmanagedRawImage]::new($format)
$dest = [AudioVideoCore.UnmanagedRawImage]::new($format)
$scroll = [SkrinshoterApp.ScrollingCaptureImage]::new(320)
$mp4 = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString() + '.mp4')
try {
    $memory = [System.Memory[byte]]::new($data,0,320*240*4); $memory.CopyTo($src.Data[0])
    $null = $scroll.AddFragment($src,0,130)
    $null = $scroll.AddFragment($src,120,120,10)
    if ($scroll.Height -ne 240) { throw 'Scroll overlap mismatch' }
    $scroll.CopyTo($dest)
    if ([Convert]::ToBase64String($src.Data[0].ToArray()) -cne [Convert]::ToBase64String($dest.Data[0].ToArray())) { throw 'Scroll pixels differ' }
    Write-Host 'PASS: scrolling fragments and overlap'
    # Build native clipboard payloads without changing the system clipboard.
    $instance = [Reflection.BindingFlags]'Instance,NonPublic'
    $clip = [SkrinshoterApp.ClipboardService]::new([Windows.Threading.Dispatcher]::CurrentDispatcher,[Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.ClipboardService]]::Instance)
    try {
        foreach ($entry in @{CreateUnicodeTextMemory='sample'; CreateHDropMemory=$mp4; CreateDibMemory=$src}.GetEnumerator()) {
            $payload = $clip.GetType().GetMethod($entry.Key,$instance).Invoke($clip,@($entry.Value.PSObject.BaseObject))
            $payload.Dispose()
        }
        Write-Host 'PASS: clipboard text, file and DIB allocation'
    } finally { $clip.GetType().GetField('clipboardOwnerSource',$instance).GetValue($clip).Dispose() }

    $audio = [AudioVideoCore.AudioFormat]::new(48000,2,[AudioVideoCore.SampleFormat]::FloatP)
    $aac = [FFmpeg.AudioEncoder]::new($audio,$null)
    try {
        $packets = 0
        foreach ($index in 0..8) {
            $sound = $null
            if ($index -lt 8) {
                $stamp = [AudioVideoCore.FrameTimestamp]::new($index*$aac.InputFrameSize,48000)
                $sound = [AudioVideoCore.SilentAudioFrame]::new($audio,$aac.InputFrameSize,$stamp)
            }
            try {
                foreach ($packet in $aac.EncodeFrame($sound)) { $packets++; $packet.Dispose() }
            } finally { if ($sound) { $sound.Dispose() } }
        }
        if ($packets -lt 8) { throw 'Truncated AAC output' }
        Write-Host 'PASS: synthetic stereo AAC encoding and flush'
    } finally { $aac.Dispose() }
    $width, $height, $fps, $bitrate = 320,240,30,1000
    if ($Test4K) { $width, $height, $fps, $bitrate = 3840,2160,60,30000 }
    $out = [AudioVideoCore.ImageFormat]::new($width,$height,[AudioVideoCore.PixelFormat]::YUV420P)
    $convert = [FFmpeg.ImageResizerAndConverter]::new($format,$out,'SWS_BILINEAR',$null)
    $encoder = [FFmpeg.VideoEncoder]::new($out,$fps,$bitrate,$null)
    $writer = [FFmpeg.VideoFileWriter]::new($mp4,$encoder,$null,$null)
    $count = 0
    $encoding = [Diagnostics.Stopwatch]::StartNew()
    foreach ($i in 0..$fps) {
        $frame = $null
        if ($i -lt $fps) { $frame = [AudioVideoCore.VideoFrame]::new($convert.ResizeAndConvert($src),[AudioVideoCore.FrameTimestamp]::new($i,$fps)) }
        try {
            foreach ($packet in $encoder.EncodeFrame($frame)) {
                try { $writer.WriteFrame($packet,0); $count++ } finally { $packet.Dispose() }
            }
        } finally { if ($frame) { $frame.Dispose() } }
    }
    $writer.Dispose()
    $writer = $null
    $content = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($mp4))
    if ($count -ne $fps -or !$content.Contains('moov') -or !$content.Contains('mdat')) { throw "Invalid MP4, packets $count" }
    Write-Host "PASS: H.264 conversion, encoding, flush and MP4 writing ($width x $height, $count frames in $($encoding.ElapsedMilliseconds) ms)"
} finally {
    foreach ($obj in $writer,$encoder,$convert,$scroll,$dest,$src) { if ($obj) { $obj.Dispose() } }
    [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolve)
    [IO.File]::Delete($mp4)
}
