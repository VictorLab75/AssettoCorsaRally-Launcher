using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// Notices that the launcher closed by itself last time: a small file per running launcher, removed when it closes the
/// normal way. One left by a launcher that no longer runs is a crash (a native one leaves no other trace), unless the PC
/// was started again since, or it was another version or copy.
/// </summary>
public static class CrashWatch
{
    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "running");
    static string? _mine;

    /// <summary>Notes this start; true when the last one ended in a crash (said once).</summary>
    public static bool Start(string? dir = null)
    {
        try
        {
            dir ??= Dir;
            Directory.CreateDirectory(dir);
            var me = Environment.ProcessPath + "|" + UpdateCheck.Current;
            var crashed = false;
            foreach (var f in Directory.GetFiles(dir, "*.txt"))
            {
                if (int.TryParse(Path.GetFileNameWithoutExtension(f), out var pid) && Runs(pid, File.GetLastWriteTime(f))) continue;
                crashed |= File.ReadAllText(f) == me && File.GetLastWriteTime(f) > DateTime.Now.AddMilliseconds(-Environment.TickCount64);
                File.Delete(f);
            }
            EndOnSignals();
            File.WriteAllText(_mine = Path.Combine(dir, Environment.ProcessId + ".txt"), me);
            return crashed;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    static List<PosixSignalRegistration>? _signals;

    /// <summary>On Linux, Ctrl+C in the terminal, its closing and the end of the session stop the launcher at once: not a crash.</summary>
    static void EndOnSignals()
    {
        if (OperatingSystem.IsWindows()) return;
        _signals ??= new[] { PosixSignal.SIGINT, PosixSignal.SIGTERM, PosixSignal.SIGHUP }.Select(s => PosixSignalRegistration.Create(s, _ => End())).ToList();
    }

    /// <summary>The launcher closes the normal way.</summary>
    public static void End()
    {
        try { if (_mine != null) File.Delete(_mine); } catch { }
        _mine = null;
    }

    /// <summary>The process that wrote the file still runs (its number may have gone to another one since).</summary>
    static bool Runs(int pid, DateTime wrote)
    {
        try { using var p = Process.GetProcessById(pid); return p.StartTime <= wrote; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        catch { return true; } // not ours to look at: no guess
    }

    /// <summary>What Windows wrote down about the launcher's and the game's crashes these last 7 days: when, and which
    /// file failed. Only the crash's own fields: the PC's name and the account are left out.</summary>
    public static string WindowsEvents()
    {
        if (!OperatingSystem.IsWindows()) return "";
        try
        {
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"))
                { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.Unicode };
            foreach (var a in new[] { "qe", "Application", "/q:*[System[(EventID=1000 or EventID=1026) and TimeCreated[timediff(@SystemTime) <= 604800000]]]", "/rd:true", "/c:200", "/f:xml", "/uni:true" })
                psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            if (p == null) return "";
            var read = p.StandardOutput.ReadToEndAsync();
            if (!read.Wait(10_000)) { try { p.Kill(); } catch { } return ""; }
            return Pick(read.Result);
        }
        catch { return ""; }
    }

    internal static string Pick(string xml)
    {
        var sb = new StringBuilder();
        foreach (var e in Regex.Matches(xml, "<Event .*?</Event>", RegexOptions.Singleline).Select(m => m.Value)
                     .Where(e => Regex.IsMatch(e, @"AcrLauncher|AcrTableMerger|\bacr(-Win64-Shipping)?\.exe", RegexOptions.IgnoreCase)).Take(10))
        {
            sb.AppendLine(Regex.Match(e, "SystemTime=['\"]([^'\"]*)").Groups[1].Value);
            foreach (Match d in Regex.Matches(e, "<Data[^>]*>(.*?)</Data>", RegexOptions.Singleline))
                sb.AppendLine("  " + System.Net.WebUtility.HtmlDecode(d.Groups[1].Value).Trim());
        }
        return sb.ToString();
    }
}
