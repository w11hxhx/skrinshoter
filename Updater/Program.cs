using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Windows.Forms;

internal static class Program
{
    static readonly StringComparer Names = StringComparer.OrdinalIgnoreCase;

    static int Main()
    {
        string archive = Environment.GetEnvironmentVariable("SKR_UPDATE_ARCHIVE");
        string target = Environment.GetEnvironmentVariable("SKR_UPDATE_TARGET");
        if (string.IsNullOrEmpty(archive) || string.IsNullOrEmpty(target) ||
            !int.TryParse(Environment.GetEnvironmentVariable("SKR_UPDATE_PID"), out int pid)) return 1;
        string work = Path.GetDirectoryName(Path.GetFullPath(archive));
        string exe = Path.Combine(target, "Skrinshoter.exe");
        var restart = new ProcessStartInfo(exe) { WorkingDirectory = target, UseShellExecute = false };
        foreach (string key in new[] { "SKR_UPDATE_ARCHIVE", "SKR_UPDATE_TARGET", "SKR_UPDATE_PID" })
            restart.EnvironmentVariables.Remove(key);
        bool stopped = false;
        try
        {
            Process parent = null;
            try { parent = Process.GetProcessById(pid); } catch (ArgumentException) { }
            using (parent)
                if (parent != null && !parent.WaitForExit(60000)) throw new IOException("Приложение ещё работает.");
            stopped = true;
            Apply(archive, target, () => Process.Start(restart).Dispose());
            try { File.Delete(archive); } catch (IOException) { }
            return 0;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(work, "error.log"), ex.ToString()); } catch { }
            if (stopped && !(ex is AggregateException))
                try { Process.Start(restart)?.Dispose(); } catch { }
            MessageBox.Show("Не удалось обновить Скриншотер.\n" + ex.Message + "\n" + work, "Скриншотер");
            return 1;
        }
    }

    static void CheckPath(string path)
    {
        if ((File.Exists(path) || Directory.Exists(path)) &&
            (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
            throw new IOException("Обнаружена ссылка в каталоге обновления.");
    }

    internal static void Apply(string archive, string target, Action restart)
    {
        target = Path.GetFullPath(target);
        CheckPath(target);
        string work = Path.Combine(Path.GetDirectoryName(archive), Guid.NewGuid().ToString("N"));
        var changed = new Stack<(string file, string backup)>();
        bool cleanup = true;
        Directory.CreateDirectory(work);
        try
        {
            using (var zip = ZipFile.OpenRead(archive))
            {
                var files = new Dictionary<string, ZipArchiveEntry>(Names);
                long total = 0;
                foreach (var entry in zip.Entries)
                {
                    if (entry.Name.Length == 0) continue;
                    string relative = entry.FullName.Replace('/', '\\');
                    string[] parts = relative.Split('\\');
                    if (parts.Any(p => p.Length == 0 || p.EndsWith(".") || p.EndsWith(" ") ||
                        p.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) ||
                        new[] { "settings.json", "trial-state.json", "trial.json" }.Contains(parts.Last(), Names)
                        || entry.Length > 1073741824L - total)
                        throw new InvalidDataException("Недопустимый файл обновления.");
                    total += entry.Length;
                    files.Add(relative, entry);
                }
                foreach (var required in new[] { "Skrinshoter.exe", "Skrinshoter.exe.config", @"scrrec\scrrec.exe" })
                    if (!files.ContainsKey(required)) throw new InvalidDataException("Нет файла " + required);

                var buffer = new byte[81920];
                var previous = new byte[81920];
                foreach (var pair in files)
                {
                    string output = Path.Combine(target, pair.Key);
                    for (string p = output; !Names.Equals(p, target); p = Path.GetDirectoryName(p))
                        CheckPath(p);
                    Directory.CreateDirectory(Path.GetDirectoryName(output));
                    string stage = Path.Combine(work, "new");
                    string backup = null;
                    if (File.Exists(output))
                    {
                        if (Identical(output, pair.Value, buffer, previous)) continue;
                        backup = Path.Combine(work, changed.Count.ToString());
                        File.Copy(output, backup);
                    }
                    pair.Value.ExtractToFile(stage);
                    changed.Push((output, backup));
                    File.Copy(stage, output, true);
                    File.Delete(stage);
                }
            }
            restart();
        }
        catch (Exception failure)
        {
            var errors = new List<Exception> { failure };
            foreach (var item in changed)
            {
                try
                {
                    if (item.backup == null) File.Delete(item.file);
                    else File.Copy(item.backup, item.file, true);
                }
                catch (Exception error) { errors.Add(error); }
            }
            if (errors.Count > 1)
            {
                cleanup = false;
                throw new AggregateException("Не удалось восстановить все файлы. Копии в " + work, errors);
            }
            throw;
        }
        finally
        {
            if (cleanup) try { Directory.Delete(work, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }

    static bool Identical(string path, ZipArchiveEntry entry, byte[] buffer, byte[] previous)
    {
        using var file = File.OpenRead(path);
        if (file.Length != entry.Length) return false;
        using var data = entry.Open();
        int count;
        while ((count = data.Read(buffer, 0, buffer.Length)) > 0)
        {
            if (file.Read(previous, 0, count) != count) return false;
            for (int i = 0; i < count; i++)
                if (buffer[i] != previous[i]) return false;
        }
        return file.Position == file.Length;
    }
}
