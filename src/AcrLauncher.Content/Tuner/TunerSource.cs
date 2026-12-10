using System.Collections.Concurrent;
using AcrLauncher.Core;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content.Tuner;

/// <summary>A car the tuner shows: a modded car (editable) or a stock car (compared against).</summary>
public sealed class TunerCar
{
    public required string Id { get; init; }
    /// <summary>"mod" or "stock".</summary>
    public required string Kind { get; init; }
    public string Name { get; set; } = "";
    /// <summary>Root of the car's UAssetAPI JSON tree ("Data/Vehicles/&lt;Id&gt;/DA_&lt;Id&gt;.json" under it).</summary>
    public required string Root { get; init; }
    /// <summary>Mods: the legacy packages the JSON was made from (acr/Content/... under it), for writing a tune.</summary>
    public string? Legacy { get; init; }
    /// <summary>Mods: the container the car comes from, and the launcher's fix of it (when there is one).</summary>
    public PakMod? Mod { get; init; }
    public PakMod? Fix { get; init; }
    public string Dir => Path.Combine(Root, "Data", "Vehicles", Id);
    /// <summary>The car's data asset: DA_&lt;Id&gt; (a stock car may name it otherwise: the Alfa's folder is
    /// AlfaRomeoGiuliaGTA1300Junior, its DA_AlfaRomeoGiuliaGTAJunior1300).</summary>
    public string? DaFile { get; init; }
    public string Da => DaFile ?? Path.Combine(Dir, "DA_" + Id + ".json");
    public bool IsMod => Kind == "mod";
}

/// <summary>
/// Where the Car Tuner's data comes from (ACR Launcher Prototype). The C# port of the Car Tuner's stock_cache.py and
/// workspace discovery: on a player's PC there are no conversion workspaces, so the cars come from the game itself.
/// <list type="bullet">
/// <item>Stock cars: the game's car packages, unpacked once per game build (retoc to-legacy) and kept as UAssetAPI JSON in
/// %LOCALAPPDATA%\AcrLauncher\cartuner\stock\&lt;build&gt;.</item>
/// <item>Modded cars: every switched-on mod container that ships a car (Data/Vehicles/&lt;X&gt;/DA_&lt;X&gt;) the game doesn't
/// have. Its car packages are unpacked from the mod as the game loads it: the launcher's fix of the mod over the mod
/// (a fix-only stage unpacks the fixed packages). Kept per car with the containers' fingerprint: a changed mod, fix or
/// game build unpacks it again.</item>
/// </list>
/// The tuner's own containers (<see cref="CarTunes"/>) are never read: a tune always starts from the car as its mod ships it.
/// </summary>
public sealed class TunerSource(GameInstall game, string usmapPath, string retoc)
{
    public static string Store { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "cartuner");

    public GameInstall Game => game;
    public string UsmapPath => usmapPath;
    public string Retoc => retoc;
    public string Build => string.IsNullOrEmpty(game.BuildId) ? "unknown" : game.BuildId!;
    public string StockRoot => Path.Combine(Store, "stock", Build, "json");
    string WorkRoot => Path.Combine(game.Root, "AcrLauncher-tunerwork");
    public static string TunesDir => Path.Combine(Store, "tunes");

    // the stock packages the tuner reads (stock_cache.py FILTERS + the setup definition)
    static readonly string[] StockFilters =
    [
        "Data/Vehicles/", "Data/CarSetups/", "Customization/DT_Gears", "MasterCylinders", "DT_SteeringAngles",
        "CentreGearsLists", "CarSelection/DT_Cars", "DT_WheelsSets", "Customization/DT_Wheels", "DT_Tires", "DT_Discs",
        "DT_Manufacturers", "DT_CarsClasses",
    ];

    /// <summary>The DB tables a mod may ship its own copy of (rows its car refers to).</summary>
    static readonly HashSet<string> ModTables = new(StringComparer.OrdinalIgnoreCase)
    {
        "DT_Cars", "DT_Gears", "DT_GearsSets", "DT_GearsSetsLists", "DT_WheelsSets", "DT_Wheels", "DT_Tires", "DT_Discs",
        "DT_DiscsLists", "DT_MasterCylinders", "DT_MasterCylindersSets", "DT_MasterCylindersLists",
        "DT_MasterCylindersSetsLists", "DT_SteeringAngles", "DT_CentreGearsLists", "DT_GearsLists", "DT_Manufacturers",
        "DT_CarsClasses",
    };

    static readonly EngineVersion Engine = EngineVersion.VER_UE5_6;

    // ---------------------------------------------------------------- stock

    public bool StockReady => File.Exists(Path.Combine(StockRoot, "..", "done.txt"));

    /// <summary>Unpacks the game's car packages once per build (about a minute). Reads the paks only: the game may run.</summary>
    public void EnsureStock(Action<string> say, CancellationToken ct)
    {
        if (StockReady) return;
        var dir = Path.GetFullPath(Path.Combine(StockRoot, ".."));
        TableMerge.DeleteDir(dir);
        var work = Path.Combine(WorkRoot, "stock");
        TableMerge.DeleteDir(work);
        try
        {
            say(("Reading the game's cars…"));
            var stage = StageStock(Path.Combine(work, "stage"));
            var legacy = Path.Combine(work, "legacy");
            var args = new List<string> { "to-legacy", stage, legacy, "--no-shaders", "--version", "UE5_6" };
            foreach (var f in StockFilters) { args.Add("--filter"); args.Add(f); }
            TableMerge.Run(retoc, [.. args]);
            ct.ThrowIfCancellationRequested();
            var content = Path.Combine(legacy, "acr", "Content");
            var jobs = new List<string>();
            foreach (var f in Directory.EnumerateFiles(content, "*.uasset", SearchOption.AllDirectories))
            {
                var rel = Path.GetRelativePath(content, f).Replace('\\', '/');
                var stem = Path.GetFileNameWithoutExtension(f);
                if (rel.StartsWith("Data/Vehicles/Common/Tires/", StringComparison.OrdinalIgnoreCase))
                {
                    if (!stem.StartsWith("DA_", StringComparison.OrdinalIgnoreCase)) continue;
                }
                else if (rel.StartsWith("Data/Vehicles/", StringComparison.OrdinalIgnoreCase))
                {
                    var folder = rel.Split('/')[2];
                    if (folder.Equals("Common", StringComparison.OrdinalIgnoreCase) || TunerModel.RoleOf(stem) == null) continue;
                }
                jobs.Add(rel);
            }
            say(string.Format("Converting {0} car packages…", jobs.Count));
            var bad = ToJson(content, StockRoot, jobs, ct);
            File.WriteAllText(Path.Combine(dir, "done.txt"),
                $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {jobs.Count} packages, {bad.Count} unreadable{Environment.NewLine}{string.Join(Environment.NewLine, bad)}");
        }
        finally { try { TableMerge.DeleteDir(work); } catch { } }
    }

    string StageStock(string stage)
    {
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && IsContainer(f)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
        return stage;
    }

    public List<TunerCar> StockCars()
    {
        var res = new List<TunerCar>();
        var vdir = Path.Combine(StockRoot, "Data", "Vehicles");
        if (!Directory.Exists(vdir)) return res;
        foreach (var d in Directory.EnumerateDirectories(vdir).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
        {
            var id = Path.GetFileName(d);
            var da = Path.Combine(d, "DA_" + id + ".json");
            if (!File.Exists(da))
                da = Directory.EnumerateFiles(d, "DA_*.json").OrderBy(x => x, StringComparer.Ordinal)
                         .FirstOrDefault(f => TunerModel.RoleOf(Path.GetFileNameWithoutExtension(f)) == "DA") ?? "";
            if (!File.Exists(da)) continue;
            res.Add(new TunerCar { Id = id, Kind = "stock", Root = StockRoot, DaFile = da });
        }
        return res;
    }

    // ---------------------------------------------------------------- mods

    /// <summary>The cars the switched-on mods ship (their DA_&lt;X&gt; in Data/Vehicles/&lt;X&gt;/), from the containers' tables of
    /// contents only (nothing unpacked). A car the game has too is left out (the tuner tunes added cars, as before).</summary>
    public List<(string CarId, PakMod Mod, PakMod? Fix)> ModCars(IReadOnlyList<PakMod> mods)
    {
        var stock = StockCars().Select(c => c.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var fixes = mods.Where(m => m.Enabled && ModFixes.IsFix(m)).ToDictionary(m => m.Name, StringComparer.OrdinalIgnoreCase);
        var res = new List<(string, PakMod, PakMod?)>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods.Where(m => m.Enabled && m.Set.IsIoStore && m.Set.IsComplete && !ModFixes.IsFix(m) && !TableMods.IsOwn(m)
                                          && !PacenoteEdits.IsOwn(m) && !CarTunes.IsOwn(m))
                              .OrderByDescending(m => TableMods.PakOrder(m.Name)).ThenByDescending(m => m.Name, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var p in Packages(m))
            {
                var parts = p.Split('/');
                // Data/Vehicles/<X>/DA_<X>.uasset
                if (parts.Length != 4 || !parts[0].Equals("Data", StringComparison.OrdinalIgnoreCase) || !parts[1].Equals("Vehicles", StringComparison.OrdinalIgnoreCase)) continue;
                var id = parts[2];
                if (!parts[3].Equals("DA_" + id + ".uasset", StringComparison.OrdinalIgnoreCase) || stock.Contains(id) || !seen.Add(id)) continue;
                res.Add((id, m, fixes.GetValueOrDefault(ModFixes.StemFor(m))));
            }
        }
        return res.OrderBy(x => x.Item1, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>A container's package paths, relative to acr/Content ("Data/Vehicles/X/DA_X.uasset").</summary>
    static List<string> Packages(PakMod m)
    {
        var res = new List<string>();
        foreach (var p in IoStoreToc.PathsOf(m.Set))
        {
            var i = p.IndexOf("acr/Content/", StringComparison.OrdinalIgnoreCase);
            if (i < 0) continue;
            var rel = p[(i + "acr/Content/".Length)..];
            if (rel.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)) res.Add(rel);
        }
        return res;
    }

    static string Fingerprint(string build, string usmap, PakMod mod, PakMod? fix)
    {
        static string Of(PakMod? m)
        {
            var utoc = m?.Set.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            if (utoc == null || !File.Exists(utoc)) return "-";
            var fi = new FileInfo(utoc);
            return $"{m!.Name}:{fi.Length}:{fi.LastWriteTimeUtc.Ticks}";
        }
        return $"v2|{build}|{Path.GetFileName(usmap)}|{Of(mod)}|{Of(fix)}";
    }

    public string ModDir(string carId) => Path.Combine(Store, "mods", CarTunes.StemFor(carId));

    /// <summary>The modded car's packages as UAssetAPI JSON, unpacked from its mod (and fix) when not yet done for these containers.</summary>
    public TunerCar EnsureMod(string carId, PakMod mod, PakMod? fix, Action<string> say, CancellationToken ct)
    {
        var dir = ModDir(carId);
        var json = Path.Combine(dir, "json");
        var legacyKeep = Path.Combine(dir, "legacy");
        var fp = Fingerprint(Build, usmapPath, mod, fix);
        var fpFile = Path.Combine(dir, "fingerprint.txt");
        TunerCar Car() => new() { Id = carId, Kind = "mod", Root = json, Legacy = legacyKeep, Mod = mod, Fix = fix };
        if (File.Exists(fpFile) && File.ReadAllText(fpFile) == fp && File.Exists(Path.Combine(json, "Data", "Vehicles", carId, "DA_" + carId + ".json")))
            return Car();

        say(string.Format("Reading {0} from {1}…", carId, mod.Name));
        TableMerge.DeleteDir(dir);
        var work = Path.Combine(WorkRoot, CarTunes.StemFor(carId));
        TableMerge.DeleteDir(work);
        try
        {
            // the mod's car packages: its Data/Vehicles (every folder: a DA can point at another of the mod's folders),
            // its presets and its copies of the DB tables the car refers to
            var mine = Packages(mod).Where(Wanted).ToList();
            var stage = StageStock(Path.Combine(work, "stage"));
            foreach (var f in mod.Files.Where(IsContainer)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
            var legacy = Path.Combine(work, "legacy");
            ModConvert.Extract(retoc, stage, legacy, mine.Select(Path.GetFileName).OfType<string>(), ct);
            // the launcher's fix of the mod: its packages are what the game loads, unpacked over the mod's
            if (fix != null)
            {
                var fixed_ = Packages(fix).Where(Wanted).ToList();
                if (fixed_.Count > 0)
                {
                    var stage2 = StageStock(Path.Combine(work, "stage-fix"));
                    foreach (var f in fix.Files.Where(IsContainer)) TableMerge.Link(f, Path.Combine(stage2, Path.GetFileName(f)));
                    var legacy2 = Path.Combine(work, "legacy-fix");
                    ModConvert.Extract(retoc, stage2, legacy2, fixed_.Select(Path.GetFileName).OfType<string>(), ct);
                    foreach (var rel in fixed_)
                    {
                        var from = Path.Combine(legacy2, "acr", "Content", rel);
                        if (!File.Exists(from)) continue;
                        foreach (var ext in new[] { ".uasset", ".uexp", ".ubulk" })
                        {
                            var src = Path.ChangeExtension(from, ext);
                            if (!File.Exists(src)) continue;
                            var to = Path.ChangeExtension(Path.Combine(legacy, "acr", "Content", rel), ext);
                            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                            File.Copy(src, to, true);
                        }
                    }
                }
            }
            ct.ThrowIfCancellationRequested();
            var content = Path.Combine(legacy, "acr", "Content");
            var rels = mine.Where(r => File.Exists(Path.Combine(content, r))).ToList();
            if (!rels.Any(r => r.Equals($"Data/Vehicles/{carId}/DA_{carId}.uasset", StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException(string.Format("retoc could not unpack {0} from {1}.", "DA_" + carId, mod.Name));
            var bad = ToJson(content, json, rels, ct);
            // keep the legacy packages (the tune is written from them)
            CopyTree(legacy, legacyKeep);
            File.WriteAllText(Path.Combine(dir, "unreadable.txt"), string.Join(Environment.NewLine, bad));
            File.WriteAllText(fpFile, fp);
            return Car();
        }
        finally { try { TableMerge.DeleteDir(work); } catch { } }
    }

    /// <summary>A folder's files copied (the store and the game's drive may differ: no move).</summary>
    static void CopyTree(string from, string to)
    {
        foreach (var f in Directory.EnumerateFiles(from, "*", SearchOption.AllDirectories))
        {
            var t = Path.Combine(to, Path.GetRelativePath(from, f));
            Directory.CreateDirectory(Path.GetDirectoryName(t)!);
            File.Copy(f, t, true);
        }
    }

    static bool Wanted(string rel)
    {
        var stem = Path.GetFileNameWithoutExtension(rel);
        if (rel.StartsWith("Data/Vehicles/", StringComparison.OrdinalIgnoreCase))
            return TunerModel.RoleOf(stem) != null || (rel.Contains("/Tires/", StringComparison.OrdinalIgnoreCase) && stem.StartsWith("DA_", StringComparison.OrdinalIgnoreCase));
        if (rel.StartsWith("Data/CarSetups/", StringComparison.OrdinalIgnoreCase)) return stem.EndsWith("Presets", StringComparison.OrdinalIgnoreCase);
        if (rel.StartsWith("Data/Database/Main/", StringComparison.OrdinalIgnoreCase)) return ModTables.Contains(stem);
        // the mod's own FMOD events: the sound lab finds them in the mod's bank by their GUID (AssetGuid)
        if (rel.StartsWith("Events/", StringComparison.OrdinalIgnoreCase)) return stem.StartsWith("FME_", StringComparison.OrdinalIgnoreCase);
        return false;
    }

    static bool IsContainer(string f) => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase);

    /// <summary>Legacy packages → UAssetAPI JSON (the Car Tuner's uajson tojson), a few at a time. Returns the unreadable ones.</summary>
    List<string> ToJson(string content, string outRoot, List<string> rels, CancellationToken ct)
    {
        var bad = new ConcurrentBag<string>();
        using var maps = new ThreadLocal<Usmap>(() => { lock (UsmapLock) return new Usmap(usmapPath); });
        Parallel.ForEach(rels, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 6), CancellationToken = ct }, rel =>
        {
            var src = Path.Combine(content, rel);
            var dst = Path.Combine(outRoot, Path.ChangeExtension(rel, ".json"));
            // multi-core runs failed at random on correct files on a busy PC: tried three times before it counts
            for (var attempt = 0; ; attempt++)
            {
                try
                {
                    var a = new UAsset(src, Engine, maps.Value);
                    Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                    File.WriteAllText(dst, a.SerializeJson(Newtonsoft.Json.Formatting.None));
                    return;
                }
                catch (Exception ex) when (ex is not OutOfMemoryException)
                {
                    if (attempt >= 2) { bad.Add(rel + ": " + ex.Message); return; }
                }
            }
        });
        return bad.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static readonly object UsmapLock = new();
    Usmap? _usmap;
    public Usmap Mappings { get { lock (UsmapLock) return _usmap ??= new Usmap(usmapPath); } }
}
