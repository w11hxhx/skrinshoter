param([string]$BuildDirectory = (Join-Path $PSScriptRoot '..\Skrinshoter.Decompiled\bin\Release\net48'), [switch]$TestHardwareCapture, [switch]$TestRecording)
$ErrorActionPreference = 'Stop'
$BuildDirectory = [IO.Path]::GetFullPath($BuildDirectory)
Add-Type -AssemblyName WindowsBase, PresentationCore, PresentationFramework, System.Drawing, System.Windows.Forms
. "$PSScriptRoot/Load-TestDependencies.ps1"
$background = $null
$session = $null
try {
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory 'Skrinshoter.exe'))
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory 'Microsoft.Extensions.Logging.Abstractions.dll'))
    [SkrinshoterApp.UIThread]::Initialize([Windows.Threading.Dispatcher]::CurrentDispatcher)
    foreach ($test in @(@(0,3,1), @(2.5,3,1), @(2.85,3,0.5), @(3,3,0), @(4,3,0))) {
        $actual = [SkrinshoterApp.VideoAnnotationLifetime]::Opacity($test[0],$test[1])
        if ([Math]::Abs($actual - $test[2]) -gt 0.001) { throw 'Annotation lifetime/fade boundary is incorrect.' }
    }
    $canvas = New-Object SkrinshoterApp.VideoAnnotationCanvas
    $canvas.Width = 300; $canvas.Height = 250
    foreach ($tool in [Enum]::GetValues([SkrinshoterApp.VideoAnnotationTool])) {
        $canvas.ClearAll(); $canvas.Tool = $tool
        $canvas.BeginStroke([Windows.Point]::new(20,20))
        $canvas.UpdateStroke([Windows.Point]::new(170,150))
        $canvas.CompleteStroke()
        if ($canvas.CompletedCount -ne 1 -or $canvas.HasActiveStroke) { throw "Tool $tool failed to complete." }
        $canvas.Measure([Windows.Size]::new(300,250)); $canvas.Arrange([Windows.Rect]::new(0,0,300,250)); $canvas.UpdateLayout()
        $render = [Windows.Media.Imaging.RenderTargetBitmap]::new(300,250,96,96,[Windows.Media.PixelFormats]::Pbgra32)
        $render.Render($canvas)
        $bytes = New-Object byte[] (300*250*4)
        $render.CopyPixels($bytes,300*4,0)
        $visible = $false
        for ($i=3; $i -lt $bytes.Length; $i+=4) { if ($bytes[$i] -gt 0) { $visible=$true; break } }
        if (-not $visible) { throw "Tool $tool produced no visible pixels." }
    }
    $canvas.ClearAll(); $canvas.Tool = [SkrinshoterApp.VideoAnnotationTool]::Line
    $canvas.BeginStroke([Windows.Point]::new(1,1)); $canvas.CancelStroke()
    if ($canvas.HasActiveStroke -or $canvas.Children.Count -ne 0) { throw 'Cancelled stroke remained on screen.' }
    for ($i=0; $i -lt 220; $i++) { $canvas.BeginStroke([Windows.Point]::new(1,1)); $canvas.CompleteStroke() }
    if ($canvas.CompletedCount -ne 200) { throw 'Annotation count is not bounded.' }
    $canvas.ClearAll(); $canvas.LifetimeSeconds = 0.5
    $canvas.BeginStroke([Windows.Point]::new(10,10)); $canvas.CompleteStroke()
    [Threading.Thread]::Sleep(600); $canvas.Advance()
    if ($canvas.CompletedCount -ne 0 -or $canvas.Children.Count -ne 0) { throw 'Expired annotations retained visuals.' }
    Write-Host 'PASS: all six annotation tools render, lifetime/fade boundaries, cancellation, expiration and bounded memory.'

    # SettingsStorage is only used for serialization; no real profile is loaded or saved.
    $storage = New-Object SkrinshoterApp.SettingsStorage $null, ([Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.SettingsStorage]]::Instance)
    $settings = New-Object SkrinshoterApp.Settings
    $settingsManager = New-Object SkrinshoterApp.SettingsManager $settings, $storage, ([Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.SettingsManager]]::Instance)
    $workArea = [Windows.Forms.Screen]::PrimaryScreen.WorkingArea
    $area = [Drawing.Rectangle]::new($workArea.X+30,$workArea.Y+30,[Math]::Min(800,$workArea.Width-60),[Math]::Min(500,$workArea.Height-60))
    $background = [Windows.Window]::new()
    $background.WindowStyle = 'None'; $background.ResizeMode='NoResize'; $background.ShowInTaskbar=$false; $background.Topmost=$true
    $background.Background = [Windows.Media.Brushes]::White
    $background.Show()
    [SkrinshoterApp.WindowExtensions]::SetPosition($background, $area.Location, $false)
    $dpi = [Windows.Media.VisualTreeHelper]::GetDpi($background)
    $background.Width=$area.Width/$dpi.DpiScaleX; $background.Height=$area.Height/$dpi.DpiScaleY
    $background.UpdateLayout()
    $session = New-Object SkrinshoterApp.VideoAnnotationSession $area, $settingsManager
    $flags = [Reflection.BindingFlags]'Instance,NonPublic'
    $overlay = $session.GetType().GetField('overlay',$flags).GetValue($session)
    $toolbar = $session.GetType().GetField('toolbar',$flags).GetValue($session)
    $canvas = $session.GetType().GetField('canvas',$flags).GetValue($session)
    $canvas.Tool = [SkrinshoterApp.VideoAnnotationTool]::Line
    $canvas.LifetimeSeconds = 60; $canvas.Thickness = 12
    $canvas.BeginStroke([Windows.Point]::new(40,220)); $canvas.UpdateStroke([Windows.Point]::new(200,220)); $canvas.CompleteStroke()
    $session.ToggleDrawing() # mouse must pass through after leaving drawing mode
    $overlay.UpdateLayout(); $toolbar.UpdateLayout()
    Add-Type -TypeDefinition @"
using System;
using System.Runtime.InteropServices;
public static class AnnotationWindowProbe {
    [DllImport("user32.dll")] public static extern int GetWindowLong(IntPtr hwnd, int index);
    [DllImport("user32.dll")] public static extern bool GetWindowDisplayAffinity(IntPtr hwnd, out uint affinity);
    [DllImport("dwmapi.dll")] public static extern int DwmFlush();
}
"@
    $overlayHandle = ([Windows.Interop.WindowInteropHelper]::new($overlay)).Handle
    $toolbarHandle = ([Windows.Interop.WindowInteropHelper]::new($toolbar)).Handle
    if (([AnnotationWindowProbe]::GetWindowLong($overlayHandle,-20) -band 0x20) -eq 0) { throw 'Overlay blocks the mouse outside drawing mode.' }
    [uint32]$affinity = 0
    if (-not [AnnotationWindowProbe]::GetWindowDisplayAffinity($toolbarHandle,[ref]$affinity) -or $affinity -ne 0x11) { throw 'Drawing toolbar is not excluded from capture.' }
    [uint32]$affinity = 0
    $null = [AnnotationWindowProbe]::GetWindowDisplayAffinity($overlayHandle,[ref]$affinity)
    if ($affinity -ne 0) { throw 'Annotations themselves are excluded from capture.' }
    for ($i=0; $i -lt 5; $i++) { [Windows.Forms.Application]::DoEvents(); [Threading.Thread]::Sleep(50) }
    $null = [AnnotationWindowProbe]::DwmFlush()
    $point = $overlay.PointToScreen([Windows.Point]::new(100,220))
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory 'scrrec\ScreenCaptureGdi.dll'))
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory 'AudioVideoCore.dll'))
    $capturer = New-Object ScreenCaptureGdi.ScreenCapturerGdi $area, $false, ([Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory]::Instance)
    $format = New-Object AudioVideoCore.ImageFormat $area.Size, ([AudioVideoCore.PixelFormat]::BGRA)
    $image = New-Object AudioVideoCore.UnmanagedRawImage $format
    try {
        $capturer.TakeScreenshot($image)
        $pixels = $image.Data[0].ToArray()
        $offset = ([int][Math]::Round($point.Y-$area.Y)*$area.Width+[int][Math]::Round($point.X-$area.X))*4
        if ($pixels[$offset+2] -lt 200 -or $pixels[$offset+1] -gt 70 -or $pixels[$offset] -gt 70) { throw 'Production GDI capture did not include the red annotation.' }
    } finally { $image.Dispose() }
    if ($TestHardwareCapture -or $TestRecording) {
        $monitor = [SkrinshoterApp.WindowExtensions]::GetMonitor($overlay)
        $monitorRect = $monitor.GetRectangle()
        $localArea = [Drawing.Rectangle]::new($area.X-$monitorRect.X,$area.Y-$monitorRect.Y,$area.Width,$area.Height)
        foreach ($engine in @('Wgc','Dda')) {
            $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory ("scrrec\ScreenCapture$engine.dll")))
            if ($engine -eq 'Wgc') { $capture = New-Object ScreenCaptureWgc.ScreenCapturerWgc $monitor.MonitorName, $localArea, $false, $null }
            else { $capture = New-Object ScreenCaptureDda.ScreenCapturerDda $monitor.MonitorName, $localArea, $null, $null }
            $frame = New-Object AudioVideoCore.UnmanagedRawImage $format
            try {
                if (-not $capture.GetFrame($frame,[TimeSpan]::FromSeconds(5))) { throw "$engine returned no video frame." }
                $data = $frame.Data[0].ToArray()
                if ($data[$offset+2] -lt 200 -or $data[$offset+1] -gt 70 -or $data[$offset] -gt 70) { throw "$engine video frame did not contain the annotation." }
                Write-Host "PASS: production $engine video capture includes the annotation."
            } finally { $frame.Dispose(); $capture.Dispose() }
        }
    }
    if ($TestRecording) {
        # Use the same command parser, executor and shared image as scrrec.exe,
        # without connecting to the installed application's live pipe.
        $env:PATH = "$BuildDirectory\scrrec;$BuildDirectory;$env:PATH"
        $null = [Reflection.Assembly]::LoadFrom("$BuildDirectory\scrrec\FFmpeg.AutoGen.dll")
        [FFmpeg.AutoGen.ffmpeg]::RootPath = "$BuildDirectory\scrrec"
        $rec = [Reflection.Assembly]::LoadFrom("$BuildDirectory\scrrec\scrrec.exe")
        $channel = [Activator]::CreateInstance($rec.GetType('ScreenRecorder.MessageChannel'))
        $factory = [Activator]::CreateInstance($rec.GetType('ScreenRecorder.Commands.CommandFactory'))
        $type = $rec.GetType('ScreenRecorder.CommandExecutor')
        $executor = [Activator]::CreateInstance($type,@($channel,[Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory]::Instance))
        $state = $type.GetField('pipelineState',$flags)
        function Invoke-RecorderCommand([string]$name, [string[]]$parameters = @()) {
            $cmd = $factory.CreateCommand($name,$parameters)
            $method = $type.GetMethod("Process${name}CommandAsync",($flags -bor [Reflection.BindingFlags]::IgnoreCase))
            $inputs = [object[]]::new($method.GetParameters().Length)
            if ($inputs.Length) { $inputs[0] = $cmd }
            $task = $method.Invoke($executor,$inputs).AsTask()
            $watch = [Diagnostics.Stopwatch]::StartNew()
            while (!$task.IsCompleted -and $watch.Elapsed.TotalSeconds -lt 12) {
                [Windows.Forms.Application]::DoEvents()
                [Threading.Thread]::Sleep(10)
            }
            if (!$task.IsCompleted) { throw "Timeout for $name" }
            $null = $task.GetAwaiter().GetResult()
        }
        $shared = [AudioVideoCore.SharedMemoryRawImage]::new($format)
        try {
            $globalRect = $area.X,$area.Y,$area.Width,$area.Height -join ','
            Invoke-RecorderCommand screenshot @('GDI','',$globalRect,$shared.SharedMemoryName,'0')
            $sample = $shared.Data[0].ToArray()
            if ($sample[$offset+2] -lt 200 -or $sample[$offset+1] -gt 70 -or $sample[$offset] -gt 70) { throw 'Shared image lost the test stroke.' }
            Write-Host 'PASS: recorder screenshot command and shared memory transfer'
        } finally { $shared.Dispose() }
        $rect = $localArea.X,$localArea.Y,($localArea.Width -band -2),($localArea.Height -band -2) -join ','
        foreach ($mode in 'stop','cancel') {
            $mp4 = Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString() + '.mp4')
            try {
                Invoke-RecorderCommand start @('WGC',$monitor.MonitorName,$rect,'480','30','2500',$mp4,'','1','','1','1','0','0','0')
                for ($i=0; $i -lt 24; $i++) { [Windows.Forms.Application]::DoEvents(); [Threading.Thread]::Sleep(50) }
                if ($state.GetValue($executor).ToString() -ne 'Running') {
                    $reader = $rec.GetType('ScreenRecorder.ICommandProducer').GetProperty('OutgoingMessages').GetValue($channel).Reader
                    $response = $null
                    while ($reader.TryRead([ref]$response)) { if ($response.Exception) { throw $response.Exception } }
                    throw 'Recorder stopped unexpectedly'
                }
                Invoke-RecorderCommand togglePause
                if ($state.GetValue($executor).ToString() -ne 'Paused') { throw 'Pause failed' }
                [Threading.Thread]::Sleep(200)
                Invoke-RecorderCommand togglePause
                if ($state.GetValue($executor).ToString() -ne 'Running') { throw 'Resume failed' }
                [Threading.Thread]::Sleep(450)
                Invoke-RecorderCommand $mode
                if ($state.GetValue($executor).ToString() -ne 'Stopped') { throw 'Recorder still active' }
                if ($mode -eq 'cancel') {
                    if ([IO.File]::Exists($mp4)) { throw 'Cancelled video retained' }
                } else {
                    $bytes = [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($mp4))
                    if (!$bytes.Contains('moov') -or !$bytes.Contains('mdat')) { throw 'Invalid MP4' }
                }
                Write-Host "PASS: recorder start, pause, resume, $mode"
            } finally {
                if ($state.GetValue($executor).ToString() -ne 'Stopped') { Invoke-RecorderCommand cancel }
                [IO.File]::Delete($mp4)
            }
        }
    }
    $session.SetPaused($true)
    if ($canvas.CompletedCount -ne 0 -or $toolbar.IsEnabled) { throw 'Paused recording accepts or retains annotations.' }
    $session.SetPaused($false)
    $session.Dispose(); $session=$null
    if ($overlay.IsVisible -or $toolbar.IsVisible) { throw 'Recording cleanup left drawing windows behind.' }
    Write-Host 'PASS: production annotation session is captured by GDI, toolbar excluded, mouse pass-through, pause and window cleanup.'
} finally {
    if ($session) { $session.Dispose() }
    if ($background) { $background.Close() }
    [AppDomain]::CurrentDomain.remove_AssemblyResolve($resolve)
}
