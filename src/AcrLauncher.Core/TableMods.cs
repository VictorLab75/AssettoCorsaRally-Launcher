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
    /// <summary>Earlier names of the merged pak (2026-11-19: "zz_…"), still the launcher's own until the next merge replaces them.</summary>
    static readonly string[] OldStems = ["zz_AcrLauncherTables_9_P"];

    public static string Dir(GameInstall game) => Path.Combine(game.ModsDir, Folder);
    public static string Utoc(GameInstall game) => Path.Combine(Dir(game), Stem + ".utoc");
    public static bool IsOwn(PakMod m) => m.Name.Equals(Stem, StringComparison.OrdinalIgnoreCase) ||
                                          OldStems.Contains(m.Name, StringComparer.OrdinalIgnoreCase);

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

    static (string Build, HashSet<string> Paths)? _stockCache;

    /// <summary>Asset paths in the game's own containers (directory indexes only), cached per build.</summary>
    public static HashSet<string> StockAssets(GameInstall game)
    {
        if (_stockCache is { } c && c.Build == (game.BuildId ?? "")) return c.Paths;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var utoc in Directory.EnumerateFiles(game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
        {
            if (!ModScanner.IsStock(Path.GetFileNameWithoutExtension(utoc))) continue;
            var res = IoStoreToc.Read(utoc);
            foreach (var f in res.Files) if (AssetPath(res.MountPoint + f) is { } a) set.Add(a);
        }
        _stockCache = (game.BuildId ?? "", set);
        return set;
    }

    /// <summary>"../../../acr/Content/X/DT_Y.uasset" → "acr/Content/X/DT_Y"; null for non-package files.</summary>
    static string? AssetPath(string path)
    {
        if (!path.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) return null;
        var p = path.Replace('\\', '/');
        while (p.StartsWith("../")) p = p[3..];
        return p[..^".uasset".Length];
    }

    /// <summary>The given mods that ship copies of stock tables (the launcher's own merged pak left out).</summary>
    public static List<TableMod> Find(GameInstall game, IEnumerable<PakMod> mods)
    {
        var stock = StockAssets(game);
        var list = new List<TableMod>();
        foreach (var m in mods)
        {
            if (IsOwn(m) || PacenoteEdits.IsOwn(m) || CarTunes.IsOwn(m) || !m.Set.IsIoStore) continue; // the edited pacenotes are ours too
            var tables = IoStoreToc.PathsOf(m.Set).Select(AssetPath).OfType<string>()
                .Where(a => IsTable(a) && stock.Contains(a)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(a => a).ToList();
            if (tables.Count > 0) list.Add(new TableMod(m, tables));
        }
        // the order the game loads them in: the last one wins where two mods ship the same row
        return list.OrderBy(t => PakOrder(t.Mod.Name)).ThenBy(t => t.Mod.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // --- what the last merge was made from ---

    /// <summary>
    /// How the merge is made; raised when a launcher update merges differently, so a pak built by an older launcher is
    /// offered again. 1: first version (2026-11-19). 2: optional properties read (DT_Tracks, DT_TracksVariants), mods'
    /// additions to game rows' sets kept: stage mods no longer hidden (2026-11-20).
    /// </summary>
    public const int MergeVersion = 2;

    public sealed class State
    {
        /// <summary><see cref="MergeVersion"/> of the launcher that made it (0: before it was recorded).</summary>
        public int Version { get; set; }
        public string BuildId { get; set; } = "";
        public DateTime Created { get; set; }
        /// <summary>Mod id → fingerprint (.utoc size and time) of each mod merged.</summary>
        public Dictionary<string, string> Mods { get; set; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Tables { get; set; } = [];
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
            return s;
        }
        catch { return null; }
    }

    public static void SaveState(State s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(StatePath)!);
        File.WriteAllText(StatePath, JsonSerializer.Serialize(s, CoreJson.Default.TableModsState));
    }

    public enum Need { None, NotMerged, GameUpdated, ModsChanged, OwnPakLeft, LauncherUpdated }

    /// <summary>Whether the merged pak is missing or out of date, and why.</summary>
    public sealed record Status(Need Need, IReadOnlyList<TableMod> Mods, bool OwnPakPresent)
    {
        public bool NeedsMerge => Need != Need.None;
    }

    /// <param name="mods">every mod the scanner found; only the switched-on ones count.</param>
    public static Status Check(GameInstall game, IEnumerable<PakMod> mods)
    {
        var all = mods.ToList();
        var own = all.Any(m => IsOwn(m) && m.Enabled);
        var found = Find(game, all.Where(m => m.Enabled));
        return new Status(Decide(found, own, LoadState(), game.BuildId), found, own);
    }

    /// <param name="found">the switched-on mods with tables; <paramref name="own"/>: the merged pak is there and on.</param>
    public static Need Decide(IReadOnlyList<TableMod> found, bool own, State? state, string? buildId)
    {
        if (found.Count == 0)
            // nothing to merge: a merged pak left over from earlier still overrides the game's tables with old copies
            return own ? Need.OwnPakLeft : Need.None;
        if (!own || state == null) return Need.NotMerged;
        if (state.BuildId != (buildId ?? "")) return Need.GameUpdated;
        if (state.Mods.Count != found.Count || found.Any(t => state.Mods.GetValueOrDefault(t.Mod.Id) != t.Fingerprint))
            return Need.ModsChanged;
        if (state.Version < MergeVersion) return Need.LauncherUpdated;
        return Need.None;
    }
}
