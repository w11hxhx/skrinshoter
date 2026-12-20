param([string]$BuildDirectory = (Join-Path $PSScriptRoot '..\Skrinshoter.Decompiled\bin\Release\net48'))
$ErrorActionPreference='Stop'
$BuildDirectory=(Resolve-Path $BuildDirectory).Path
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Drawing
. "$PSScriptRoot/Load-TestDependencies.ps1"
$asm=[Reflection.Assembly]::LoadFrom("$BuildDirectory\Skrinshoter.exe")
[Windows.Application]::ResourceAssembly=$asm
[SkrinshoterApp.UIThread]::Initialize([Windows.Threading.Dispatcher]::CurrentDispatcher)
$application=[SkrinshoterApp.App]::new()
$application.InitializeComponent()
$size=[Windows.Size]::new(420,250)
foreach($tool in 'Line','Arrow','Marker','Pencil','Rectangle','Oval','Number','Text','Blur') {
    if ($tool -eq 'Blur') {
        $bitmap = [Windows.Media.Imaging.WriteableBitmap]::new(420,250,96,96,[Windows.Media.PixelFormats]::Bgra32,$null)
        $noise = [byte[]]::new(420*250*4)
        [Random]::new(53).NextBytes($noise)
        $bitmap.WritePixels([Windows.Int32Rect]::new(0,0,420,250),$noise,1680,0)
        $manager = [SkrinshoterApp.OverlayWindowStateManager]::new()
        $overlay = [SkrinshoterApp.OverlayWindowVM]::new($manager,[SkrinshoterApp.AreaSelectionManager]::new(),$null,1.0,$size,$bitmap)
        $provider = [SkrinshoterApp.BlurredImageProvider]::new()
        $job = $provider.GetBlurredImageAsync($overlay)
        if (!$job.Wait(5000) -or ![object]::ReferenceEquals($job,$provider.GetBlurredImageAsync($overlay))) { throw 'Blur task not cached' }
        $vm = [SkrinshoterApp.BlurObjectVM]::new($overlay,$manager,[SkrinshoterApp.SelectionManager]::new(),[SkrinshoterApp.UndoManager]::new($null),4,[Windows.Media.Colors]::Red,$provider)
        [SkrinshoterApp.BlurObjectVM].GetProperty('Rect').SetValue($vm,[Windows.Rect]::new(12,12,120,90))
    } else {
        $factory=[Activator]::CreateInstance($asm.GetType("SkrinshoterApp.${tool}ObjectVMDesignFactory"))
        $vm=$factory.Create($null)
    }
    $asm.GetType("SkrinshoterApp.${tool}ObjectVM").GetProperty("SelectionVisible").SetValue($vm,$false)
    $control=[Activator]::CreateInstance($asm.GetType("SkrinshoterApp.${tool}Object"))
    $control.DataContext=$vm
    $control.Measure($size)
    $control.Arrange([Windows.Rect]::new($size))
    $control.UpdateLayout()
    $target=[Windows.Media.Imaging.RenderTargetBitmap]::new(420,250,96,96,[Windows.Media.PixelFormats]::Pbgra32)
    $target.Render($control)
    $pixels=[byte[]]::new(420*250*4)
    $target.CopyPixels($pixels,1680,0)
    if (![Convert]::ToBase64String($pixels).Trim('A','=').Length) { throw "$tool rendered no pixels" }
    Write-Host "PASS: $tool rendered"
}
foreach ($name in 'About','General','Hotkeys','Screenshots','UploadServices','Video') {
    $panel = [Activator]::CreateInstance($asm.GetType("SkrinshoterApp.${name}TabView"))
    $panel.Measure([Windows.Size]::new(860,740))
    if (!$panel.Content -or $panel.DesiredSize.Width -le 0) { throw "Could not lay out $name settings" }
    Write-Host "PASS: $name settings XAML and layout"
}
$folder = [IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ([guid]::NewGuid().ToString()))).FullName
try {
    $resolver=[SkrinshoterApp.TemplateFileNameResolver]::new()
    $parameters=[SkrinshoterApp.FileNameTemplateArgs]::new([datetime]::new(2026,1,7,9,10,11),'x:y/invalid*')
    foreach ($pattern in 'capture-{YYYY}-{MM}-{DD}-{w}','capture-{hh}{mm}{ss}-{nn}') {
        $template=[SkrinshoterApp.FileNameTemplate]::new($pattern)
        $first=$resolver.Resolve($template,$folder,'.png',$parameters)
        if ($first.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) { throw 'Invalid filename' }
        $file = [IO.Path]::Combine($folder,$first)
        [IO.File]::WriteAllText($file,'test')
        try {
            $second=$resolver.Resolve($template,$folder,'.png',$parameters)
            if ($first -eq $second) { throw 'Name collision' }
        } finally { [IO.File]::Delete($file) }
    }
    Write-Host 'PASS: screenshot templates, unsafe title characters and duplicate names'
} finally { [IO.Directory]::Delete($folder) }
foreach ($name in 'DependencyInjection.Abstractions','DependencyInjection') {
    $null=[Reflection.Assembly]::LoadFrom("$BuildDirectory\Microsoft.Extensions.$name.dll")
}
$settings=[SkrinshoterApp.Settings]::new()
$services=[Microsoft.Extensions.DependencyInjection.ServiceCollection]::new()
$null=[Microsoft.Extensions.DependencyInjection.ServiceCollectionServiceExtensions]::AddSingleton($services,[SkrinshoterApp.Settings],$settings)
$provider=[Microsoft.Extensions.DependencyInjection.ServiceCollectionContainerBuilderExtensions]::BuildServiceProvider($services)
try {
    $asm.GetType('SkrinshoterApp.Program').GetProperty('Services').SetValue($null,$provider)
    $apply=[SkrinshoterApp.EditorButton].GetMethod('Apply',[Reflection.BindingFlags]'Static,NonPublic')
    $properties=[SkrinshoterApp.Settings].GetProperties() | Where-Object Name -like 'ShowEditor*'
    $views=Get-ChildItem "$PSScriptRoot\..\Skrinshoter.Decompiled\SkrinshoterApp\*.xaml" | Get-Content -Raw
    foreach ($prop in $properties) {
        $key=$prop.Name.Substring(10)
        if (!($views -match ('EditorButton.Key="' + $key + '"'))) { throw "No editor control for $key" }
        $button=[Windows.Controls.Button]::new()
        [SkrinshoterApp.EditorButton]::SetKey($button,$key)
        foreach ($show in $false,$true) {
            $prop.SetValue($settings,$show)
            $null=$apply.Invoke($null,@($button,$null))
            if (($button.Visibility -eq 'Visible') -ne $show) { throw "Visibility did not follow $key" }
        }
    }
    Write-Host "PASS: $($properties.Count) editor visibility switches"
} finally { $provider.Dispose() }
$selection = [SkrinshoterApp.SelectionManager]::new()
$undo = [SkrinshoterApp.UndoManager]::new($null)
$existing = [SkrinshoterApp.ArrowObjectVM]::new($overlay,$manager,$selection,$undo,4,[Windows.Media.Colors]::Red)
$next = [SkrinshoterApp.ArrowObjectVM]::new($overlay,$manager,$selection,$undo,4,[Windows.Media.Colors]::Green)
$overlay.VisualObjects.Add($existing)
$overlay.FloatingObject = $next
$draw = [SkrinshoterApp.ScreenshotEditor].GetMethod('TryDrawOver',[Reflection.BindingFlags]'Static,NonPublic')
$selected = [SkrinshoterApp.OverlayWindowState]::DrawingToolSelected
foreach ($modifier in [Windows.Input.ModifierKeys]::None,[Windows.Input.ModifierKeys]::Shift) {
    if ($draw.Invoke($null,@($overlay,$selected,$modifier))) { throw 'Regular drag intercepted' }
}
if (!$draw.Invoke($null,@($overlay,$selected,[Windows.Input.ModifierKeys]::Control)) -or
    $overlay.VisualObjects.Count -ne 2 -or $overlay.VisualObjects[0] -ne $existing -or
    $overlay.VisualObjects[1] -ne $next -or $overlay.FloatingObject) { throw 'Ctrl draw over failed' }
Write-Host 'PASS: Ctrl starts a second arrow above the existing arrow, normal and Shift drag unaffected'
