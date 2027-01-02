using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// Mods that ship their own copies of the game's data tables (DT_Cars, DT_CarsPresets, DT_AvailableCars…). A copy
/// replaces the whole stock table, so one made for an older game hides what an update added or renamed (2026-11-19:
/// the Delta S4s missing, presets renamed). The launcher merges them into one pak of its own, loaded after every mod:
/// the current game's tables plus each mod's own rows (<c>TableMerge</c> in AcrLauncher.Content). This class finds
/// those mods and tells when that merged pak is missing or out of date (game updated, mods changed).
/// </summary>
public static partial class TableMods
{
    /// <summary>The merged pak: its own folder in ~mods (shown as one mod), named so it loads after the others.</summary>
    public const string Folder = "AcrLauncher Merged Tables";
    public const string Stem = "AcrLauncherTables_9_P";

    public static string Dir(GameInstall game) => Path.Combine(game.ModsDir, Folder);
    /// <summary>The merged pak under any of its names: <see cref="StemAfter"/>'s, and "zz_…" (2026-11-19).</summary>
    public static bool IsOwn(PakMod m) => OwnName().IsMatch(m.Name);

    [GeneratedRegex(@"^(zz_)?AcrLauncherTables_\d+_P$", RegexOptions.IgnoreCase)]
    private static partial Regex OwnName();

    /// <summary>The merged pak's name when these mods are merged: <see cref="Stem"/>, or a higher number when one of them
    /// has a higher priority ("zzz_Tables_100_P"), whose copy would otherwise hide the merged tables in game.</summary>
    public static string StemAfter(IEnumerable<TableMod> mods)
    {
        var highest = mods.Select(m => PakOrder(m.Mod.Name)).DefaultIfEmpty(0).Max();
        if (highest < PakOrder(Stem)) return Stem;
        var n = highest / 100; // "_n_P" is 100 × (n + 1)
        return n == 998 ? "AcrLauncherTables_999_P" : $"AcrLauncherTables_{n}_P"; // 998: StagePak's
    }

    // --- beside ACR Daily (agreed with its author, 2026-12-25) ---

    /// <summary>
    /// How the merge shares the game with ACR Daily, which makes a stage list of its own (_999_P, loaded over ours) from
    /// every stage set and <see cref="StagePak"/>. <see cref="None"/>: no ACR Daily that shares, one merged pak with
    /// everything. <see cref="StagesListed"/>: the stage tables go in <see cref="StagePak"/>, without the stages directly in
    /// ~mods. <see cref="Split"/>: the same with every stage, when ACR Daily couldn't make its list.
    /// </summary>
    public enum Sharing { None, Split, StagesListed }

    /// <summary>The merged stage tables beside ACR Daily: over every mod's, under ACR Daily's list (_999_P).</summary>
    public const string StagePak = "AcrLauncherTables_998_P";
    public static bool IsStagePak(PakMod m) => m.Name.Equals(StagePak, StringComparison.OrdinalIgnoreCase);

    /// <param name="Found">the mods with tables to merge, and the tables to take from each.</param>
    /// <param name="Levels">the mods with levels the merge looks at.</param>
    /// <param name="All">every mod with tables, whoever lists it: two copies of a table are never read together.</param>
    /// <param name="Stem">the name of the merged pak (beside ACR Daily: of the one with the other tables). ACR Daily's own
    /// tables don't count for it: its car list (_9000_P) loads over ours, as its author asked.</param>
    public sealed record MergePlan(List<TableMod> Found, List<LevelMod> Levels, List<TableMod> All, Sharing Sharing, string Stem);

    /// <summary>What is merged from the given (switched-on) mods, and how it is shared with ACR Daily.</summary>
    /// <param name="force">test builds: as if ACR Daily were there.</param>
    public static MergePlan Plan(GameInstall game, IEnumerable<PakMod> mods, Sharing? force = null)
    {
        var on = mods.ToList();
        return Share(FindAll(game, on), FindLevels(game, on), force != null || AcrDaily.Find() != null, force == Sharing.Split || force == null && AcrDaily.ListsFailed(game));
    }

    /// <param name="daily">an ACR Daily that shares is there; <paramref name="failed"/>: it couldn't make its stage list.</param>
    public static MergePlan Share(List<TableMod> all, List<LevelMod> levels, bool daily, bool failed)
    {
        if (!daily) return new MergePlan(all, levels, all, Sharing.None, StemAfter(all));
        static bool Theirs(PakMod m) => AcrDaily.IsList(m.Name) || AcrDaily.IsRemix(m.Name);
        var found = all.Where(t => !Theirs(t.Mod)).ToList();
        levels = levels.Where(l => !Theirs(l.Mod)).ToList();
        // a stage mod that loads over ACR Daily's list hides it whatever we do: then one pak over them all
        if (found.Any(t => t.Tables.Any(AcrDaily.IsStageTable) && PakOrder(t.Mod.Name) >= PakOrder(StagePak)))
            return new MergePlan(found, levels, all, Sharing.None, StemAfter(all.Where(t => !Theirs(t.Mod) || PakOrder(t.Mod.Name) == PakOrder("x_999_P"))));
        // one stage mod needs no list: then it was the car list ACR Daily couldn't make
        var stageMods = found.Where(t => t.Tables.Any(AcrDaily.IsStageTable)).Select(t => t.Mod.Id).Concat(levels.Select(l => l.Mod.Id)).Distinct().Count();
        if (failed && stageMods > 1) return new MergePlan(found, levels, all, Sharing.Split, StemAfter(found));
        found = found.Select(t => AcrDaily.Reads(t.Mod) ? t with { Tables = t.Tables.Where(x => !AcrDaily.IsStageTable(x)).ToList() } : t)
            .Where(t => t.Tables.Count > 0).ToList();
        return new MergePlan(found, levels.Where(l => !AcrDaily.Reads(l.Mod)).ToList(), all, Sharing.StagesListed, StemAfter(found));
    }

    /// <summary>A stock asset path a mod overrides, e.g. "acr/Content/Data/Database/Main/CarSelection/DT_Cars".</summary>
    public static bool IsTable(string assetPath)
    {
        var name = assetPath[(assetPath.LastIndexOf('/') + 1)..];
        return name.StartsWith("DT_", StringComparison.OrdinalIgnoreCase) || name.StartsWith("FMBL_", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Pak priority the way UE gives it (FPakPlatformFile::GetPakOrderFromPakFilePath + the "_P" patch rule): a
    /// "…_P" file gets +100 × (n+1) for a "…_n_P" name (n ≥ 1), else +100. Higher loads later and wins; equal ones are
    /// ordered by name here (the engine's tie order isn't documented).
    /// </summary>
    public static int PakOrder(string baseName)
    {
        int order = 3; // project content dir
        if (!baseName.EndsWith("_P", StringComparison.OrdinalIgnoreCase)) return order;
        var version = 1;
        if (PatchNumber().Match(baseName) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var n) && n >= 1)
            version = n + 1;
        return order + 100 * version;
    }

    [GeneratedRegex(@"_(\d+)_P$", RegexOptions.IgnoreCase)]
    private static partial Regex PatchNumber();

    /// <summary>A mod and the stock tables it ships a copy of ("acr/Content/…/DT_Cars", no extension).</summary>
    public sealed record TableMod(PakMod Mod, IReadOnlyList<string> Tables)
    {
        public string Fingerprint
        {
            get
            {
                var utoc = Mod.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
                if (utoc == null) return "";
                var fi = new FileInfo(utoc);
                return fi.Exists ? $"{fi.Length}:{fi.LastWriteTimeUtc.Ticks}" : "";
            }
        }
    }

    /// <summary>A mod and the levels of its own ("acr/Content/Levels/X", no extension; a partitioned level's cells left out).</summary>
    public sealed record LevelMod(PakMod Mod, IReadOnlyList<string> Levels)
    {
        public string Fingerprint => new TableMod(Mod, []).Fingerprint;
    }

    static (string Build, HashSet<string> Paths)? _stockCache;

    /// <summary>Asset paths in the game's own containers (directory indexes only), cached per build once all of them could
    /// be read (one held by an update or an antivirus is tried again the next time).</summary>
    public static HashSet<string> StockAssets(GameInstall game)
    {
        if (_stockCache is { } c && c.Build == (game.BuildId ?? "")) return c.Paths;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var whole = true;
        foreach (var utoc in Directory.EnumerateFiles(game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
        {
            if (!ModScanner.IsStock(Path.GetFileNameWithoutExtension(utoc))) continue;
            var res = IoStoreToc.Read(utoc);
            if (res.Error != null && res.Error != IoStoreToc.NoFileList) whole = false;
            foreach (var f in res.Files) if ((AssetPath(res.MountPoint + f) ?? LevelPath(res.MountPoint + f)) is { } a) set.Add(a);
        }
        if (whole) _stockCache = (game.BuildId ?? "", set);
        return set;
    }

    /// <summary>"../../../acr/Content/X/DT_Y.uasset" → "acr/Content/X/DT_Y"; null for non-package files.</summary>
    static string? AssetPath(string path) => Package(path, ".uasset");

    /// <summary>The same for a level; null for the cells a partitioned level is split into.</summary>
    static string? LevelPath(string path) =>
        path.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase) ? null : Package(path, ".umap");

    static string? Package(string path, string ext)
    {
        if (!path.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) return null;
        var p = path.Replace('\\', '/');
        while (p.StartsWith("../")) p = p[3..];
        return p[..^ext.Length];
    }

    /// <summary>The given mods the merge takes tables from (<see cref="Plan"/>).</summary>
    public static List<TableMod> Find(GameInstall game, IEnumerable<PakMod> mods) => Plan(game, mods).Found;

    /// <summary>The given mods that ship copies of stock tables (the launcher's own merged pak left out).</summary>
    static List<TableMod> FindAll(GameInstall game, IEnumerable<PakMod> mods)
    {
        var stock = StockAssets(game);
        var list = new List<TableMod>();
        foreach (var m in mods)
        {
            if (IsOwn(m) || PacenoteEdits.IsOwn(m) || !m.Set.IsIoStore || !m.Set.IsComplete) continue; // the edited pacenotes are ours too
            var tables = IoStoreToc.PathsOf(m.Set).Select(AssetPath).OfType<string>()
                .Where(a => IsTable(a) && stock.Contains(a)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToList();
            if (tables.Count > 0) list.Add(new TableMod(m, tables));
        }
        // the order the game loads them in: the last one wins where two mods ship the same row. The stages of the ACR Extra
        // Stages kit (London, Lousã) go first: after WRC Generations stages their Rally Weekend had no tyres to allocate
        // and the game crashed (ACR Daily's author, who doesn't know why)
        return list.OrderBy(t => t.Mod.Name.StartsWith("zz_acrxs_", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(t => PakOrder(t.Mod.Name)).ThenBy(t => t.Mod.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The given mods that bring levels of their own, whether or not something registers them in the menu (the
    /// merge finds out: <c>StageEntries</c> in AcrLauncher.Content).</summary>
    public static List<LevelMod> FindLevels(GameInstall game, IEnumerable<PakMod> mods)
    {
        var stock = StockAssets(game);
        var list = new List<LevelMod>();
        foreach (var m in mods)
        {
            if (ModStore.IsLaunchers(m) || !m.Set.IsIoStore || !m.Set.IsComplete) continue;
            var levels = IoStoreToc.PathsOf(m.Set).Select(LevelPath).OfType<string>()
                .Where(l => !stock.Contains(l)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(l => l, StringComparer.OrdinalIgnoreCase).ToList();
            if (levels.Count > 0) list.Add(new LevelMod(m, levels));
        }
        return list;
    }

    // --- what the last merge was made from ---

    /// <summary>
    /// How the merge is made; raised when a launcher update merges differently, so a pak built by an older launcher is
    /// offered again. 1: first version (2026-11-19). 2: optional properties read (DT_Tracks, DT_TracksVariants), mods'
    /// additions to game rows' sets kept: stage mods no longer hidden (2026-11-20). 3: stages whose mod has no menu entry
    /// get one, and the pak loads after mods with a high patch number too (2026-12-15). 4: a mod's copy that can't be
    /// rewritten no longer leaves its stages with half of their rows (2026-12-27).
    /// </summary>
    public const int MergeVersion = 4;

    public sealed class State
    {
        /// <summary><see cref="MergeVersion"/> of the launcher that made it (0: before it was recorded).</summary>
        public int Version { get; set; }
        public string BuildId { get; set; } = "";
        /// <summary>How that merge shared the game with ACR Daily.</summary>
        public Sharing Sharing { get; set; }
        public DateTime Created { get; set; }
        /// <summary>Mod id → fingerprint (.utoc size and time) of each mod merged.</summary>
        public Dictionary<string, string> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Tables { get; set; } = [];
        /// <summary>Mod id → fingerprint of each mod with levels of its own that the merge looked at.</summary>
        public Dictionary<string, string> Levels { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The menu entries the merge made for stages that had none: variant row → mod id.</summary>
        public Dictionary<string, string> Stages { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Where the state is kept (tests point it elsewhere).</summary>
    public static string StatePath { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "tables_merge.json");
    public static string ReportPath => Path.Combine(Path.GetDirectoryName(StatePath)!, "tables_merge_report.txt");

    public static State? LoadState()
    {
        try
        {
            if (!File.Exists(StatePath) || JsonSerializer.Deserialize(File.ReadAllText(StatePath), CoreJson.Default.TableModsState) is not { } s) return null;
            s.Mods = new(s.Mods, StringComparer.OrdinalIgnoreCase); // the reader makes a plain dictionary
            s.Levels = new(s.Levels ?? [], StringComparer.OrdinalIgnoreCase);
            s.Stages = new(s.Stages ?? [], StringComparer.OrdinalIgnoreCase);
            return s;
        }
        catch { return null; }
    }

    public static void SaveState(State s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(s, CoreJson.Default.TableModsState));
    }

    public enum Need { None, NotMerged, GameUpdated, ModsChanged, OwnPakLeft, LauncherUpdated, StagesWithoutEntry, StagesChanged }

    /// <summary>Whether the merged pak is missing or out of date, and why.</summary>
    public sealed record Status(Need Need, IReadOnlyList<TableMod> Mods, bool OwnPakPresent)
    {
        public bool NeedsMerge => Need != Need.None;
        /// <summary>Names of the stages the last merge hasn't looked at (<see cref="Need.StagesWithoutEntry"/>).</summary>
        public IReadOnlyList<string> NewStages { get; init; } = [];
        /// <summary>Names of the stages the last merge made an entry for (<see cref="Need.StagesChanged"/>).</summary>
        public IReadOnlyList<string> MadeStages { get; init; } = [];
    }

    /// <param name="mods">every mod the scanner found; only the switched-on ones count.</param>
    public static Status Check(GameInstall game, IEnumerable<PakMod> mods)
    {
        var all = mods.ToList();
        var own = all.Any(m => IsOwn(m) && m.Enabled);
        var (found, levels, _, sharing, _) = Plan(game, all.Where(m => m.Enabled));
        var state = LoadState();
        var need = Decide(found, own, state, game.BuildId, levels);
        if (need == Need.None && state != null && (own || found.Count > 0 || levels.Count > 0))
        {
            bool Missing(bool stages) => state.Tables.Any(t => AcrDaily.IsStageTable(t) == stages) && !all.Any(m => IsOwn(m) && m.Enabled && IsStagePak(m) == stages);
            if (state.Sharing != sharing) need = Need.ModsChanged; // ACR Daily came or went, or its list
            else if (sharing != Sharing.None && (Missing(true) || Missing(false))) need = Need.NotMerged;
        }
        return new Status(need, found, own)
        {
            NewStages = Names(Unseen(found, levels, state).Select(l => l.Mod.Id)),
            MadeStages = Names(state?.Stages.Values ?? Enumerable.Empty<string>()),
        };
    }

    static List<string> Names(IEnumerable<string> ids) => ids.Select(StageName).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    /// <summary>A stage's name from its mod's id: the mod's folder ("Stages/Cicekly/pakchunk99-X_P" → Cicekly), else the
    /// pak's name without its packaging.</summary>
    public static string StageName(string modId)
    {
        var seg = modId.Split('/');
        var first = ModOrganizer.IsCategoryFolder(seg[0]) ? 1 : 0;
        var n = seg.Length - 1 > first ? seg[^2] : Packaging().Replace(seg[^1], "");
        n = n.Replace('_', ' ').Trim();
        return n.Length > 0 ? n : seg[^1];
    }

    [GeneratedRegex(@"^(z+_|pakchunk\d+(optional)?-)|(_\d+)?_P$", RegexOptions.IgnoreCase)]
    private static partial Regex Packaging();

    /// <summary>Mods with levels the last merge didn't look at, and no level table of their own.</summary>
    static List<LevelMod> Unseen(IReadOnlyList<TableMod> found, IReadOnlyList<LevelMod> levels, State? state) =>
        levels.Where(l => state?.Levels.ContainsKey(l.Mod.Id) != true &&
                          !found.Any(f => f.Mod.Id == l.Mod.Id && f.Tables.Any(t => t.EndsWith("/DT_Levels", StringComparison.OrdinalIgnoreCase)))).ToList();

    /// <param name="found">the switched-on mods with tables; <paramref name="own"/>: the merged pak is there and on.</param>
    /// <param name="levels">the switched-on mods with levels of their own.</param>
    public static Need Decide(IReadOnlyList<TableMod> found, bool own, State? state, string? buildId, IReadOnlyList<LevelMod>? levels = null)
    {
        levels ??= [];
        if (found.Count == 0)
        {
            if (levels.Count == 0)
                // nothing to merge: a merged pak left over from earlier still overrides the game's tables with old copies
                return own ? Need.OwnPakLeft : Need.None;
            // stages, and nothing that could register them: the merge makes their entries (or found it can't: no pak then)
            if (state == null || own != state.Tables.Count > 0 || state.Version < MergeVersion) return Need.StagesWithoutEntry;
            if (state.BuildId != (buildId ?? "")) return own ? Need.StagesChanged : Need.StagesWithoutEntry;
        }
        else
        {
            if (!own || state == null) return Need.NotMerged;
            if (state.BuildId != (buildId ?? "")) return Need.GameUpdated;
        }
        if (state.Mods.Count != found.Count || found.Any(t => state.Mods.GetValueOrDefault(t.Mod.Id) != t.Fingerprint))
            return Need.ModsChanged;
        if (state.Version < MergeVersion) return Need.LauncherUpdated;
        if (Unseen(found, levels, state).Count > 0) return Need.StagesWithoutEntry;
        // a stage the merge made an entry for was switched off or changed (its length may have)
        if (state.Stages.Values.Distinct(StringComparer.OrdinalIgnoreCase)
            .Any(id => levels.FirstOrDefault(l => l.Mod.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is not { } l || state.Levels.GetValueOrDefault(id) != l.Fingerprint))
            return Need.StagesChanged;
        return Need.None;
    }
}
