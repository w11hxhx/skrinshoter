param([string]$BuildDirectory = (Join-Path $PSScriptRoot '..\Skrinshoter.Decompiled\bin\Release\net48'))
$ErrorActionPreference = 'Stop'
$BuildDirectory = (Resolve-Path $BuildDirectory).Path
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Drawing
. "$PSScriptRoot/Load-TestDependencies.ps1"
foreach ($dll in 'Skrinshoter.exe','Microsoft.Extensions.Logging.Abstractions.dll','AudioDevices.dll') {
    $null = [Reflection.Assembly]::LoadFrom((Join-Path $BuildDirectory $dll))
}
$audio = [AudioDevices.AudioDeviceEnumerator]::new($false,[Microsoft.Extensions.Logging.Abstractions.NullLoggerFactory]::Instance)
try {
    $resolver = [SkrinshoterApp.AudioDeviceResolver]::new($audio)
    foreach ($flow in [AudioDevices.AudioDataFlow]::Capture,[AudioDevices.AudioDataFlow]::Render) {
        $devices = $audio.EnumerateDevices($flow,[AudioDevices.AudioDeviceState]::Active)
        $default = $resolver.Resolve('Default',$flow)
        if ($devices.Count -gt 0 -and !$default) { throw "No default $flow device" }
        foreach ($device in $devices) {
            if ($resolver.Resolve($device.Id,$flow) -ne $device.Id) { throw "Could not select $flow device" }
        }
        Write-Host "PASS: $flow enumeration and default selection ($($devices.Count) active)"
    }
} finally { $audio.Dispose() }
