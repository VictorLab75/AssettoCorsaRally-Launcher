using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// Mods made for an older version of the game. Their packages store values by position in each class's layout
/// (unversioned properties), so when an update changes a class the game misreads them: 2026-11-19, the car mods'
/// DA_…Rally2 crashed the game ("Bad import index") because CarData lost three settings and SteerData was redone.
/// The launcher reads such a mod with the layout of the build it was made for (it keeps every build's mappings),
/// rewrites what the update changed with the current layout, and puts the rewritten packages in a small container of
/// its own that loads after the mod (<c>ModConvert</c> in AcrLauncher.Content). The mod's own files are never touched.
/// This class knows where those fixes live and when a check is due (a mod not checked for this build, a fix whose mod
/// was switched off or changed).
/// </summary>
public static partial class ModFixes
{
    /// <summary>The fixes: one container per fixed mod, in a folder of their own in ~mods (shown as one group).</summary>
    public const string Folder = "AcrLauncher Mod Fixes";
    const string Prefix = "AcrLauncherFix-";

    public static string Dir(GameInstall game) => Path.Combine(game.ModsDir, Folder);

    /// <summary>One of the launcher's fix containers (on or off).</summary>
    public static bool IsFix(PakMod m) => m.Name.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && m.Name.EndsWith("_9_P", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The fix container's name for a mod: "AcrLauncherFix-…_9_P", a "_9_P" name so it loads after the mod
    /// (<see cref="TableMods.PakOrder"/>: 1003 against 103 for a plain "_P" mod).
    /// </summary>
    public static string StemFor(PakMod mod)
    {
        var name = mod.Name.EndsWith("_P", StringComparison.OrdinalIgnoreCase) ? mod.Name[..^2] : mod.Name;
        name = Unsafe().Replace(name, "_");
        return Prefix + name + "_9_P";
    }

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex Unsafe();

    /// <summary>The mods a check looks at: switched-on IoStore mods, not the launcher's own paks.</summary>
    public static List<PakMod> Candidates(IEnumerable<PakMod> mods) =>
        mods.Where(m => m.Readable && !IsFix(m) && !TableMods.IsOwn(m) && !PacenoteEdits.IsOwn(m)).ToList();

    /// <summary>A mod's version: its .utoc's size and time (a changed or replaced mod is checked again).</summary>
    public static string Fingerprint(PakMod m)
    {
        var utoc = m.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return "";
        var fi = new FileInfo(utoc);
        return fi.Exists ? $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}" : "";
    }

    /// <summary>
    /// What's on record for a mod: its own entry, or the one of the same files under another folder (a mod folder
    /// renamed or moved by hand: ids are paths). A fixed mod's only when that other one is gone: both would share a fix.
    /// </summary>
    public static Entry? Find(State state, PakMod m, IEnumerable<PakMod> all)
    {
        if (state.Mods.GetValueOrDefault(m.Id) is { } own) return own;
        var print = Fingerprint(m);
        if (print == "") return null;
        foreach (var (id, e) in state.Mods)
            if (e.Fingerprint == print && id[(id.LastIndexOf('/') + 1)..].Equals(m.Name, StringComparison.OrdinalIgnoreCase)
                && (e.Verdict != Verdict.Fixed || !all.Any(x => x.Id.Equals(id, StringComparison.OrdinalIgnoreCase))))
                return e;
        return null;
    }

    /// <summary>How the check is made; raised when a launcher update checks differently, so mods are checked again.</summary>
    public const int CheckVersion = 2; // 2: car settings follow their stock car, material shaders refreshed

    public enum Verdict { Current, Fixed, CantFix }

    public sealed class Entry
    {
        public string Fingerprint { get; set; } = "";
        public Verdict Verdict { get; set; }
        /// <summary>The build the mod was made for, when older than the game.</summary>
        public string? MadeFor { get; set; }
        /// <summary>The fix container's name (<see cref="Verdict.Fixed"/>).</summary>
        public string? Fix { get; set; }
        /// <summary>Packages rewritten (<see cref="Verdict.Fixed"/>).</summary>
        public List<string> Packages { get; set; } = [];
        /// <summary>
        /// <see cref="Verdict.Current"/>: the classes the mod's packages are made of, and a hash of their whole layout in
        /// this build's mappings (with every struct and enum they hold). After a game update whose mappings give the
        /// same hash, the mod reads as it did: its result carries over without reading it again. Null when a class
        /// comes from a game blueprint (not in the mappings) or the mod has material instances with their own shaders.
        /// </summary>
        public List<string>? Classes { get; set; }
        public string? Layout { get; set; }
    }

    public sealed class State
    {
        public int Version { get; set; }
        public string BuildId { get; set; } = "";
        public DateTime Checked { get; set; }
        /// <summary>Mod id → what the check found.</summary>
        public Dictionary<string, Entry> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where the state is kept (tests point it elsewhere).</summary>
    public static string StatePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "mod_fixes.json");
    public static string ReportPath => Path.Combine(Path.GetDirectoryName(StatePath)!, "mod_fixes_report.txt");

    public static State? LoadState()
    {
        try
        {
            if (!File.Exists(StatePath) || JsonSerializer.Deserialize(File.ReadAllText(StatePath), CoreJson.Default.ModFixesState) is not { } s) return null;
            s.Mods = new(s.Mods, StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch { return null; }
    }

    public static void SaveState(State s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(s, CoreJson.Default.ModFixesState));
    }

    public enum Need { None, Unchecked, StaleFix }

    /// <param name="Mods">the mods to check (not checked for this build, or changed since).</param>
    /// <param name="Stale">fix containers to remove (their mod is off, changed or gone, or the game was updated).</param>
    public sealed record Status(Need Need, IReadOnlyList<PakMod> Mods, IReadOnlyList<PakMod> Stale)
    {
        public bool NeedsRun => Need != Need.None;
    }

    public static Status Check(GameInstall game, IEnumerable<PakMod> mods) => Decide(mods.ToList(), LoadState(), game.BuildId);

    /// <param name="mods">every mod the scanner found.</param>
    public static Status Decide(IReadOnlyList<PakMod> mods, State? state, string? buildId)
    {
        var build = buildId ?? "";
        var fresh = state != null && state.BuildId == build && state.Version >= CheckVersion;
        var candidates = Candidates(mods);
        var fixes = mods.Where(IsFix).ToList();
        var todo = new List<PakMod>();
        var wanted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in candidates)
        {
            var e = fresh ? Find(state!, m, mods) : null;
            if (e == null || e.Fingerprint != Fingerprint(m)) { todo.Add(m); continue; }
            if (e.Verdict != Verdict.Fixed || e.Fix == null) continue;
            wanted.Add(e.Fix);
            // its fix went missing (removed by hand, or the mod was off and is back): made again. A fix the player
            // switched off stays off (and stays: switching it back on is theirs to do)
            if (!fixes.Any(f => f.Name.Equals(e.Fix, StringComparison.OrdinalIgnoreCase))) todo.Add(m);
        }
        var stale = fixes.Where(f => !wanted.Contains(f.Name)).ToList();
        // a stale fix for a mod about to be checked again is replaced by that check: the mod's run removes it
        var need = todo.Count > 0 ? Need.Unchecked : stale.Count > 0 ? Need.StaleFix : Need.None;
        return new Status(need, todo, stale);
    }

    /// <summary>The mappings of every build the launcher made them for, newest first (file name = build id).</summary>
    public static List<(string Build, string File)> KnownMappings(string dir) =>
        Directory.Exists(dir)
            ? Directory.EnumerateFiles(dir, "*.usmap")
                .Select(f => (Build: Path.GetFileNameWithoutExtension(f), File: f))
                .Where(x => long.TryParse(x.Build, out _))
                .OrderByDescending(x => long.Parse(x.Build)).ToList()
            : [];
}
