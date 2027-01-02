using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>
/// The copies of the game's containers a run makes on a drive that can't hard-link (exFAT, FAT32): each is made once and
/// handed from one work folder to the next. Before, every mod had its own, 24 GB each, behind a bar that stood still at
/// 3 % (Discord report M8BKQZ, 2026-12-27). Where links work there is nothing to keep and this does nothing. The mods' own
/// containers aren't kept: together they could take far more room than one at a time.
/// </summary>
internal sealed class WorkCopies : IDisposable
{
    static readonly AsyncLocal<WorkCopies?> Running = new();
    /// <summary>The run's, if one is on.</summary>
    public static WorkCopies? Now => Running.Value;

    readonly string _paks, _work, _spare;
    readonly Action<string> _say;
    readonly long _total;
    readonly Dictionary<string, string> _made = new(StringComparer.OrdinalIgnoreCase); // copy -> the game's file
    readonly object _lock = new();
    long _copied, _said;
    bool _started;
    int _n;

    /// <param name="paks">the game's Paks folder: only its files are kept.</param>
    /// <param name="work">the run's work folder.</param>
    public WorkCopies(string paks, string work, Action<string> say)
    {
        (_paks, _work, _spare, _say) = (Path.GetFullPath(paks).TrimEnd(Path.DirectorySeparatorChar), Path.GetFullPath(work), Path.Combine(Path.GetFullPath(work), "spare"), say);
        try
        {
            _total = Directory.EnumerateFiles(paks).Where(f => IsOurs(f) && Path.GetExtension(f).ToLowerInvariant() is ".utoc" or ".ucas").Sum(f => new FileInfo(f).Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Running.Value = this;
    }

    public void Dispose() { if (Running.Value == this) Running.Value = null; }

    bool IsOurs(string from) =>
        string.Equals(Path.GetDirectoryName(Path.GetFullPath(from)), _paks, StringComparison.OrdinalIgnoreCase) && ModScanner.IsStock(Path.GetFileNameWithoutExtension(from));

    /// <summary>A copy made before that no work folder uses any more, moved to <paramref name="to"/>.</summary>
    public bool Take(string from, string to)
    {
        lock (_lock)
        {
            from = Path.GetFullPath(from);
            var spare = _made.FirstOrDefault(c => c.Value.Equals(from, StringComparison.OrdinalIgnoreCase) && Path.GetDirectoryName(c.Key) == _spare).Key;
            if (spare == null || new FileInfo(spare) is not { Exists: true } copy || copy.Length != new FileInfo(from).Length) return false;
            File.Move(spare, to);
            _made.Remove(spare);
            _made[Path.GetFullPath(to)] = from;
            return true;
        }
    }

    /// <summary>A copy was made whole.</summary>
    public void Made(string from, string to)
    {
        if (!IsOurs(from)) return;
        lock (_lock) _made[Path.GetFullPath(to)] = Path.GetFullPath(from);
    }

    /// <summary>So many more bytes copied of a file: said now and then.</summary>
    public void Copied(string from, long bytes)
    {
        if (!IsOurs(from)) return;
        lock (_lock)
        {
            var root = Path.GetPathRoot(_work);
            if (!_started) { _started = true; ActionLog.Add($"no hard links on {root}: the game's files are copied ({_total >> 20} MB)"); }
            _copied += bytes;
            if (_said != 0 && Environment.TickCount64 - _said < 300) return;
            _said = Environment.TickCount64;
            static string Gb(long b) => (b / (double)(1L << 30)).ToString("0.0");
            // a second set of them, for the materials: counted on from the first
            _say(L.F("Copying the game's files: {0} of {1} GB. {2} can't make links (exFAT or FAT32 drive?), so this takes a while.", Gb(_copied), Gb(Math.Max(_total, _copied)), root ?? "?"));
        }
    }

    /// <summary>Before a work folder is deleted: its copies of the game's files are put aside for the next one.</summary>
    public void Keep(string dir)
    {
        lock (_lock)
        {
            dir = Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
            // the whole work folder goes: nothing comes after
            if (_spare.StartsWith(dir, StringComparison.OrdinalIgnoreCase)) { _made.Clear(); return; }
            foreach (var (copy, from) in _made.Where(c => c.Key.StartsWith(dir, StringComparison.OrdinalIgnoreCase)).ToList())
            {
                _made.Remove(copy);
                try
                {
                    Directory.CreateDirectory(_spare);
                    var to = Path.Combine(_spare, _n++ + Path.GetExtension(copy));
                    File.Move(copy, to);
                    _made[to] = from;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // copied again when needed
            }
        }
    }
}
