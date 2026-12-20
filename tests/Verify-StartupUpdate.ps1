$ErrorActionPreference='Stop'
Add-Type -AssemblyName WindowsBase,PresentationCore,PresentationFramework,System.Net.Http,System.Windows.Forms
$BuildDirectory=(Resolve-Path "$PSScriptRoot/../Skrinshoter.Decompiled/bin/Release/net48").Path
. "$PSScriptRoot/Load-TestDependencies.ps1"
$app=[Reflection.Assembly]::LoadFrom("$BuildDirectory\Skrinshoter.exe")
foreach($n in 'DependencyInjection.Abstractions','DependencyInjection','Logging.Abstractions','Http'){$null=[Reflection.Assembly]::LoadFrom("$BuildDirectory\Microsoft.Extensions.$n.dll")}
$d=[Windows.Threading.Dispatcher]::CurrentDispatcher
[SkrinshoterApp.UIThread]::Initialize($d)
[Threading.SynchronizationContext]::SetSynchronizationContext([Windows.Threading.DispatcherSynchronizationContext]::new($d))
$storage=[SkrinshoterApp.SettingsStorage]::new($null,([Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.SettingsStorage]]::Instance))
$settings=[SkrinshoterApp.Settings]::new()
$manager=[SkrinshoterApp.SettingsManager]::new($settings,$storage,([Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.SettingsManager]]::Instance))
$info=[SkrinshoterApp.AppInfoProvider]::new($settings,$null)
Add-Type -ReferencedAssemblies 'System.Net.Http.dll',"$BuildDirectory\Microsoft.Extensions.Http.dll" -TypeDefinition @"
using System.Net.Http;
using System.Threading;
public class CountChecks : IHttpClientFactory {
    public int Count;
    public HttpClient CreateClient(string name) {
        Interlocked.Increment(ref Count);
        throw new HttpRequestException("Simulated offline startup");
    }
}
"@
$factory = [CountChecks]::new()
$updates = [SkrinshoterApp.ForkUpdateService]::new($factory)
$logger = [Microsoft.Extensions.Logging.Abstractions.NullLogger[SkrinshoterApp.BackgroundServices.AppUpdateChecker]]::Instance
$token = [Threading.CancellationToken]::None
foreach ($enabled in $false,$true,$true) {
    $settings.CheckForUpdates = $enabled
    $before = $factory.Count
    $checker = [SkrinshoterApp.BackgroundServices.AppUpdateChecker]::new($info,$manager,$updates,$null,$null,$d,$null,$logger)
    try {
        $checker.StartAsync($token).Wait()
        $checker.StartAsync($token).Wait()
        $pending = $checker.GetType().GetField('check',[Reflection.BindingFlags]'NonPublic,Instance').GetValue($checker)
        if (!$pending.Wait(5000)) { throw 'Startup check did not finish promptly' }
        if ($factory.Count -ne ($before + [int]$enabled)) { throw 'Unexpected update check count' }
    } finally { $checker.StopAsync($token).Wait(); $checker.Dispose() }
}
Write-Host 'PASS: one immediate check per startup, no periodic loop or duplicates, disabled setting respected'
