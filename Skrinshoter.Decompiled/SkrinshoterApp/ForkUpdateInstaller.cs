using System;
using System.Diagnostics;
using System.IO;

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

        string workerPath = Path.Combine(Path.GetDirectoryName(archivePath), "Skrinshoter.Update.exe");
        File.Copy(Path.Combine(target, "Skrinshoter.Update.exe"), workerPath);
        var start = new ProcessStartInfo
        {
            FileName = workerPath,
            WorkingDirectory = Path.GetDirectoryName(workerPath),
            UseShellExecute = false,
            CreateNoWindow = true
        };
        start.EnvironmentVariables["SKR_UPDATE_ARCHIVE"] = archivePath;
        start.EnvironmentVariables["SKR_UPDATE_TARGET"] = target;
        start.EnvironmentVariables["SKR_UPDATE_PID"] = current.Id.ToString(System.Globalization.CultureInfo.InvariantCulture);
        using var worker = Process.Start(start) ?? throw new InvalidOperationException("Не удалось запустить обновление.");
    }

}
