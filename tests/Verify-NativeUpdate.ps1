$ErrorActionPreference = 'Stop'
$root = Join-Path $env:TEMP ('skr-update-test-' + [Guid]::NewGuid().ToString('N'))
$target = Join-Path $root 'target'
$payload = Join-Path $root 'payload'
$work = Join-Path $root 'work'
New-Item -ItemType Directory -Path $target,$work,(Join-Path $payload 'scrrec') | Out-Null
$env:SKR_UPDATE_TEST_MARKER = Join-Path $root 'restarted'
Add-Type -OutputAssembly (Join-Path $payload 'Skrinshoter.exe') -OutputType WindowsApplication -TypeDefinition 'public static class TestApp { public static void Main() { System.IO.File.WriteAllText(System.Environment.GetEnvironmentVariable("SKR_UPDATE_TEST_MARKER"), "restarted"); } }'
Set-Content (Join-Path $payload 'Skrinshoter.exe.config') '<configuration/>'
Set-Content (Join-Path $payload 'scrrec/scrrec.exe') 'recorder'
Set-Content (Join-Path $target 'Skrinshoter.exe') 'old version'
Set-Content (Join-Path $target 'settings.json') 'preserve me'
$env:SKR_UPDATE_ARCHIVE = Join-Path $work 'package.zip'
Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $env:SKR_UPDATE_ARCHIVE
$env:SKR_UPDATE_TARGET = $target
$env:SKR_UPDATE_PID = '2147483647'

$worker = Join-Path $PSScriptRoot '..\Skrinshoter.Decompiled\bin\Release\net48\Skrinshoter.Update.exe'
$assembly = [Reflection.Assembly]::LoadFrom($worker)
$apply = $assembly.GetType('Program').GetMethod('Apply',[Reflection.BindingFlags]'Static,NonPublic')
try {
    $apply.Invoke($null,@($env:SKR_UPDATE_ARCHIVE,[string]$target,[Action]{throw 'simulated restart failure'}))
    throw 'Expected rollback'
} catch { if ($_.Exception.ToString() -notmatch 'simulated restart failure') { throw } }
if ((Get-Content (Join-Path $target 'Skrinshoter.exe') -Raw).Trim() -ne 'old version' -or
    (Test-Path (Join-Path $target 'scrrec/scrrec.exe'))) { throw 'Rollback failed' }
$bad = Join-Path $work 'bad.zip'
Set-Content (Join-Path $payload 'settings.json') 'overwrite'
Compress-Archive -Path (Join-Path $payload '*') -DestinationPath $bad
try {
    $apply.Invoke($null,@([string]$bad,[string]$target,[Action]{}))
    throw 'Accepted settings in package'
} catch { if ($_.Exception.GetBaseException() -isnot [IO.InvalidDataException]) { throw } }
Copy-Item $worker $work
$process = Start-Process (Join-Path $work 'Skrinshoter.Update.exe') -WindowStyle Hidden -PassThru
if (!$process.WaitForExit(15000)) { throw 'Worker timeout' }
if ($process.ExitCode -ne 0 -or (Test-Path $env:SKR_UPDATE_ARCHIVE)) { throw 'Native update failed' }
if ((Get-Content (Join-Path $target 'settings.json') -Raw).Trim() -ne 'preserve me') { throw 'Settings changed' }
for($i=0; $i -lt 40 -and !(Test-Path $env:SKR_UPDATE_TEST_MARKER); $i++){Start-Sleep -Milliseconds 100}
if (!(Test-Path $env:SKR_UPDATE_TEST_MARKER)) {throw 'App did not restart'}
Write-Host 'PASS: native update, restart, protected settings and rollback'
