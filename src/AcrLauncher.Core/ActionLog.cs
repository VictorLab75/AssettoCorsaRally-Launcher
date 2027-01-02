using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// What the launcher was doing: pages opened, buttons clicked, mods installed, tables merged, the game started… one line
/// each in %LOCALAPPDATA%\AcrLauncher\actions.log, written at once: a crash in native code or in .NET itself leaves
/// nothing else to go by. The session before is kept (actions.previous.log), and the last one that crashed until another
/// does (actions.crashed.log). Never what the player types. Stays on the PC; "Report a problem" adds all three.
/// </summary>
public static class ActionLog
{
    const string Name = "actions.log", Previous = "actions.previous.log", Crash = "actions.crashed.log";
    public static readonly string[] Files = [Name, Previous, Crash];

    static readonly Lock Gate = new();
    static FileStream? _file;
    static string _dir = "", _lastStatus = "";
    static int _max;

    /// <summary>A new session: the log of the one before is put aside. Until then (command line, setup) nothing is written.</summary>
    public static void Start(string? dir = null, int maxBytes = 512 * 1024)
    {
        lock (Gate)
        {
            Close();
            try
            {
                (_dir, _max, _lastStatus) = (dir ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher"), maxBytes, "");
                Directory.CreateDirectory(_dir);
                var path = Path.Combine(_dir, Name);
                if (File.Exists(path)) File.Move(path, Path.Combine(_dir, Previous), overwrite: true);
                // shared: a report reads it meanwhile, and a launcher opened beside a frozen one puts it aside
                _file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _file = null; }
        }
        Add($"ACR Launcher {UpdateCheck.Current} started, {DateTime.Now:yyyy-MM-dd}");
    }

    /// <summary>The session before this one ended in a crash (<see cref="CrashWatch"/>): its log is kept until the next crash.</summary>
    public static void LastOneCrashed()
    {
        lock (Gate)
        {
            if (_file == null) return;
            try { File.Copy(Path.Combine(_dir, Previous), Path.Combine(_dir, Crash), overwrite: true); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        Add("the last session ended in a crash");
    }

    /// <summary>One line: the time, the memory in use, what happens.</summary>
    public static void Add(string what)
    {
        lock (Gate)
        {
            if (_file == null) return;
            try
            {
                what = what.ReplaceLineEndings(" ").Trim();
                if (what.Length > 300) what = what[..300] + "…";
                if (_file.Length > _max) KeepEnd(_file);
                _file.Write(Encoding.UTF8.GetBytes($"{DateTime.Now:HH:mm:ss.fff} {Environment.WorkingSet >> 20,5} MB  {what}{Environment.NewLine}"));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ObjectDisposedException) { }
        }
    }

    /// <summary>The message at the bottom of the window; one that only counts up is written once.</summary>
    public static void Status(string text)
    {
        var same = Regex.Replace(text, @"\d+", "");
        lock (Gate)
        {
            if (same.Length == 0 || same == _lastStatus) return;
            _lastStatus = same;
        }
        Add("status: " + text);
    }

    /// <summary>A longer job: its start and its end. A start with no end is what was going on.</summary>
    public static IDisposable During(string what)
    {
        Add(what + "…");
        return new Job(what);
    }

    sealed class Job(string what) : IDisposable
    {
        readonly long _from = Stopwatch.GetTimestamp();
        public void Dispose() => Add($"{what}: ended ({Stopwatch.GetElapsedTime(_from).TotalSeconds:0.0} s)");
    }

    /// <summary>The launcher closes the normal way.</summary>
    public static void End()
    {
        Add("closed");
        lock (Gate) Close();
    }

    static void Close() { _file?.Dispose(); _file = null; }

    /// <summary>The last half stays, from the start of a line.</summary>
    static void KeepEnd(FileStream f)
    {
        var tail = new byte[(int)Math.Min(f.Length, _max / 2)];
        f.Seek(-tail.Length, SeekOrigin.End);
        f.ReadExactly(tail);
        var from = Array.IndexOf(tail, (byte)'\n') + 1;
        f.SetLength(0);
        f.Write(tail.AsSpan(from));
    }
}
