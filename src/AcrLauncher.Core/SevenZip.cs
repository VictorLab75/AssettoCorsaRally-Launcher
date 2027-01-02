using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// The 7-Zip installed on this PC, if any. It unpacks a big .7z many times faster than the launcher's own unpacker
/// (every core instead of one); without it, or when it fails, <see cref="ModInstaller"/> uses its own.
/// </summary>
public static partial class SevenZip
{
    /// <summary>7z.exe where 7-Zip's setup puts it, or null.</summary>
    public static string? Find()
    {
        if (!OperatingSystem.IsWindows()) return null;
        var dirs = new List<string?>();
        foreach (var hive in new[] { Microsoft.Win32.Registry.LocalMachine, Microsoft.Win32.Registry.CurrentUser })
            foreach (var name in new[] { "Path64", "Path" })
                try { using var k = hive.OpenSubKey(@"SOFTWARE\7-Zip"); dirs.Add(k?.GetValue(name) as string); } catch { }
        foreach (var f in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86 })
            dirs.Add(Path.Combine(Environment.GetFolderPath(f), "7-Zip"));
        return dirs.Where(d => !string.IsNullOrWhiteSpace(d) && Path.IsPathFullyQualified(d)).Select(d => Path.Combine(d!, "7z.exe")).FirstOrDefault(File.Exists);
    }

    /// <summary>Unpacks the named files (paths in the archive, with "/") into <paramref name="dir"/>, with their folders.
    /// False when 7-Zip couldn't; <paramref name="progress"/> gets 0 to 1.</summary>
    public static bool Extract(string exe, string archive, string dir, IReadOnlyCollection<string> files, Action<double>? progress, CancellationToken ct)
    {
        var list = Path.Combine(Path.GetTempPath(), $"acrl-7z-{Guid.NewGuid():N}.txt");
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllLines(list, files.Select(f => f.Replace('/', Path.DirectorySeparatorChar)), new UTF8Encoding(false));
            var si = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!, // never the folder of unpacked files
            };
            // -spd: names as they are, no wildcards; -bsp1: the percentage on standard output, and nothing else there
            foreach (var a in new[] { "x", "-y", "-spd", "-scsUTF-8", "-bso0", "-bsp1", "-o" + dir, "-i@" + list, "--", archive }) si.ArgumentList.Add(a);
            using var p = Process.Start(si);
            if (p == null) return false;
            try
            {
                p.StandardInput.Close(); // a password is never typed in: it fails instead of waiting
                _ = p.StandardError.ReadToEndAsync(CancellationToken.None);
                using var stop = ct.Register(() => { try { p.Kill(); } catch { } });
                var buf = new char[256];
                var tail = "";
                int n;
                while ((n = p.StandardOutput.Read(buf, 0, buf.Length)) > 0)
                {
                    tail += new string(buf, 0, n);
                    if (Percent().Matches(tail).LastOrDefault() is { } m) progress?.Invoke(Math.Min(100, int.Parse(m.Groups[1].Value)) / 100.0);
                    if (tail.Length > 8) tail = tail[^8..]; // a number cut in two by the read
                }
                p.WaitForExit();
            }
            catch { try { p.Kill(); } catch { } throw; }
            ct.ThrowIfCancellationRequested();
            return p.ExitCode == 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or InvalidOperationException) { return false; }
        finally { try { File.Delete(list); } catch { } }
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,3})%")]
    private static partial Regex Percent();
}
