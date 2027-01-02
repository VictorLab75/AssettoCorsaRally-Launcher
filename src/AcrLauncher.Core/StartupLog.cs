using System.Diagnostics;

namespace AcrLauncher.Core;

/// <summary>
/// How long the launcher takes to start, step by step, in %LOCALAPPDATA%\AcrLauncher\startup.log (the last start only;
/// "Report a problem" adds it). Times count from the process start, .NET's own start included.
/// </summary>
public static class StartupLog
{
    static readonly DateTime Start = ReadStart();
    static readonly List<string> Lines = [];
    static readonly Lock Gate = new();
    static bool _saved;

    static DateTime ReadStart()
    {
        try { return Process.GetCurrentProcess().StartTime; } catch { return DateTime.Now; }
    }

    public static string Path => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "startup.log");

    /// <summary>Notes a step, with the time since the process started.</summary>
    public static void Mark(string step)
    {
        var ms = (DateTime.Now - Start).TotalMilliseconds;
        ActionLog.Add(step);
        lock (Gate) if (!_saved) Lines.Add($"{ms,8:0} ms  {step}");
    }

    /// <summary>Times one step on its own ("took …") and notes it.</summary>
    public static T Time<T>(string step, Func<T> f)
    {
        var sw = Stopwatch.StartNew();
        var r = f();
        Mark($"{step} (took {sw.ElapsedMilliseconds} ms)");
        return r;
    }

    /// <summary>Writes the log once, after the last step of a start.</summary>
    public static void Save()
    {
        string text;
        lock (Gate)
        {
            if (_saved) return;
            _saved = true;
            text = $"ACR Launcher {UpdateCheck.Current}, started {Start:yyyy-MM-dd HH:mm:ss}{Environment.NewLine}{string.Join(Environment.NewLine, Lines)}{Environment.NewLine}";
        }
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            File.WriteAllText(Path, text);
        }
        catch { }
    }
}
