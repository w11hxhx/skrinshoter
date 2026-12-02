using System;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SkrinshoterApp;

public interface IForkUpdateInstaller
{
    void Start(string archivePath, string targetDirectory);
}

public sealed class ForkUpdateInstaller : IForkUpdateInstaller
{
    public void Start(string archivePath, string targetDirectory)
    {
        string target = Path.GetFullPath(targetDirectory);
        using var current = Process.GetCurrentProcess();
        if (!string.Equals(current.MainModule.FileName, Path.Combine(target, "Skrinshoter.exe"),
            StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Не удалось определить папку приложения.");

        var start = new ProcessStartInfo
        {
            FileName = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"),
            Arguments = "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(ApplyUpdateScript)),
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.EnvironmentVariables["SKR_UPDATE_ARCHIVE"] = archivePath;
        start.EnvironmentVariables["SKR_UPDATE_TARGET"] = target;
        start.EnvironmentVariables["SKR_UPDATE_PID"] = current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить обновление.");
    }

    private const string ApplyUpdateScript = """
        $ErrorActionPreference = 'Stop'
        $archive = $env:SKR_UPDATE_ARCHIVE
        $target = $env:SKR_UPDATE_TARGET
        $work = [IO.Path]::GetDirectoryName($archive)
        $exe = Join-Path $target 'Skrinshoter.exe'
        $stage = Join-Path $work 'stage'
        $backup = Join-Path $work 'backup'
        $changed = [Collections.Generic.List[object]]::new()
        $exited = $false
        $failed = $false

        function Assert-OrdinaryPath([string]$path) {
            if ((Test-Path -LiteralPath $path) -and
                ([IO.File]::GetAttributes($path) -band [IO.FileAttributes]::ReparsePoint)) {
                throw "Update directory contains a link: $path"
            }
        }

        try {
            $app = Get-Process -Id ([int]$env:SKR_UPDATE_PID) -ErrorAction SilentlyContinue
            if ($app -and -not $app.WaitForExit(60000)) { throw 'Application did not exit.' }
            $exited = $true
            Assert-OrdinaryPath $target
            Add-Type -AssemblyName System.IO.Compression.FileSystem
            [IO.Directory]::CreateDirectory($stage) | Out-Null
            $zip = [IO.Compression.ZipFile]::OpenRead($archive)
            try {
                foreach ($entry in $zip.Entries) {
                    if (-not $entry.Name) { continue }
                    $relative = $entry.FullName.Replace('/', '\')
                    if ($relative -notmatch '^[^\\:]+(?:\\[^\\:]+)*$' -or
                        ($relative -split '\\' | Where-Object { $_ -match '^\.{1,2}$|[. ]$' })) {
                        throw 'Invalid update archive path.'
                    }
                    if ($entry.Name -in @('settings.json', 'trial-state.json', 'trial.json')) {
                        throw 'The update archive contains user settings.'
                    }
                    $output = [IO.Path]::GetFullPath((Join-Path $stage $relative))
                    if (-not $output.StartsWith($stage + '\', [StringComparison]::OrdinalIgnoreCase)) {
                        throw 'Invalid update archive path.'
                    }
                    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
                    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, $output)
                }
            } finally { $zip.Dispose() }
            foreach ($required in @('Skrinshoter.exe', 'Skrinshoter.exe.config', 'scrrec\scrrec.exe')) {
                if (-not [IO.File]::Exists((Join-Path $stage $required))) { throw "Missing $required in update." }
            }
            foreach ($file in Get-ChildItem -LiteralPath $stage -Recurse -File) {
                $relative = $file.FullName.Substring($stage.Length + 1)
                $destination = Join-Path $target $relative
                $parent = [IO.Path]::GetDirectoryName($destination)
                $check = $parent
                while ($check -ne $target) {
                    Assert-OrdinaryPath $check
                    $check = [IO.Path]::GetDirectoryName($check)
                }
                Assert-OrdinaryPath $destination
                [IO.Directory]::CreateDirectory($parent) | Out-Null
                $saved = $null
                if ([IO.File]::Exists($destination)) {
                    $saved = Join-Path $backup $relative
                    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($saved)) | Out-Null
                    [IO.File]::Copy($destination, $saved)
                }
                $changed.Add(@{ Destination = $destination; Backup = $saved })
                [IO.File]::Copy($file.FullName, $destination, $true)
            }
            Start-Process -FilePath $exe -WorkingDirectory $target
        } catch {
            $failed = $true
            $message = $_.Exception.Message
            $restored = $true
            for ($i = $changed.Count - 1; $i -ge 0; $i--) {
                $file = $changed[$i]
                try {
                    if ($file.Backup) { [IO.File]::Copy($file.Backup, $file.Destination, $true) }
                    else { [IO.File]::Delete($file.Destination) }
                } catch {
                    $restored = $false
                    $message += [Environment]::NewLine + $_.Exception.Message
                }
            }
            [IO.File]::WriteAllText((Join-Path $work 'error.log'), $message)
            if ($exited -and $restored) {
                try { Start-Process -FilePath $exe -WorkingDirectory $target } catch { }
            }
            Add-Type -AssemblyName System.Windows.Forms
            [Windows.Forms.MessageBox]::Show("Обновление не применено.`n$message`n$work", 'Скриншотер') | Out-Null
        } finally {
            if (-not $failed) {
                [IO.File]::Delete($archive)
                [IO.Directory]::Delete($stage, $true)
                if ([IO.Directory]::Exists($backup)) { [IO.Directory]::Delete($backup, $true) }
                [IO.Directory]::Delete($work)
            }
        }
        """;
}
