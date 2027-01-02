using System.Text.Json;
using AcrLauncher.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>A word the co-driver can say (DT_PacenoteTokens_EA): its row, category (DT_PacenoteCategories) and, for
/// pauses, how long.</summary>
public sealed record PacenoteToken(string Row, string Category, float Pause, bool BreakingPause);

/// <summary>A stage's road line (the CenterSpline of its direction's SplinesActor), sampled: X/Y/Z in metres and the
/// distance along it, which is what a call's DistanceM is measured in.</summary>
public sealed class StageRoad
{
    public List<float[]> Points { get; set; } = []; // [x, y, z, distance]
    public double LengthM => Points.Count == 0 ? 0 : Points[^1][3];

    /// <summary>The point at a distance along the road (clamped), and the road's heading there (radians, X→Y).</summary>
    public (double X, double Y, double Heading) At(double d)
    {
        if (Points.Count == 0) return (0, 0, 0);
        if (Points.Count == 1) return (Points[0][0], Points[0][1], 0);
        int lo = 0, hi = Points.Count - 1;
        if (d <= Points[0][3]) hi = 1;
        else if (d >= Points[^1][3]) lo = Points.Count - 2;
        else
            while (hi - lo > 1) { var m = (lo + hi) / 2; if (Points[m][3] <= d) lo = m; else hi = m; }
        if (hi <= lo) hi = lo + 1;
        var a = Points[lo]; var b = Points[hi];
        var span = b[3] - a[3];
        var t = span <= 0 ? 0 : Math.Clamp((d - a[3]) / span, 0, 1);
        return (a[0] + (b[0] - a[0]) * t, a[1] + (b[1] - a[1]) * t, Math.Atan2(b[1] - a[1], b[0] - a[0]));
    }
}

/// <summary>Where a stage's pacenotes live: the table, its level, and the road line (null when not found).</summary>
public sealed class StagePacenoteSource
{
    public string Variant { get; set; } = "";
    public string Level { get; set; } = "";
    /// <summary>The level's package ("acr/Content/Levels/X"), and the data layers the stage loads of it (their assets' names).</summary>
    public string LevelPath { get; set; } = "";
    public List<string> Layers { get; set; } = [];
    public string Table { get; set; } = "";
    public StageRoad? Road { get; set; }
}

public sealed record StagePacenotes(StagePacenoteSource Source, IReadOnlyList<PacenoteCall> Calls);

/// <summary>
/// Reads a stage's pacenotes the way the game finds them: DT_TracksVariants.DataLayers (its GameplayActors data layer)
/// → the stage's level (DT_Tracks.Asset → DT_Levels) → the level's streaming cells in that data layer → the cell with
/// the PacenoteSetupActor (its PacenoteTable) and the one with the SplinesActor (its DMSplineComponent "CenterSpline",
/// the road line the calls' distances are measured on). Finding them reads the level (seconds): the result is cached
/// per game build.
/// </summary>
public sealed partial class ContentReader
{
    const string TPacenoteTokens = "acr/Content/Data/Pacenote/Config/DT_PacenoteTokens_EA";
    const string TLevels = Db + "Common/DT_Levels", TDataLayers = Db + "Common/DT_DataLayers";

    public static string PacenoteCacheDir(string? buildId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "cache", "pacenotes", buildId ?? "unknown");

    public List<PacenoteToken> ReadPacenoteTokens()
    {
        var list = new List<PacenoteToken>();
        lock (_lock)
            foreach (var (row, r) in Table(_stock.Value, TPacenoteTokens) ?? [])
                list.Add(new PacenoteToken(row,
                    r.TryGetValue(out FName cat, "Category") ? cat.Text : "",
                    r.GetOrDefault<float>("Pause"),
                    r.TryGetValue(out bool br, "BreakingPause") && br));
        return list;
    }

    /// <summary>Where a stage's notes are (cached), then its calls from its table. A mod's stage (<paramref name="source"/>)
    /// is read from the mod's container, with the game's for what the mod doesn't ship. Null with a reason when the
    /// stage has none (Livigno).</summary>
    public StagePacenotes? ReadPacenotes(string variant, out string? problem, Action<string>? progress = null, ContentSource? source = null)
    {
        problem = null;
        var src = FindPacenoteSource(variant, out problem, progress, source);
        if (src == null) return null;
        var calls = ReadPacenoteTable(src.Table, source);
        if (calls == null) { problem = L.F("The pacenote table {0} could not be read.", PacenoteEdits.TableName(src.Table)); return null; }
        return new StagePacenotes(src, calls);
    }

    /// <summary>The game's containers and those of the switched-on stage mods in one, as the game has them: of a package in
    /// several, the last loaded one's (CUE4Parse orders "_96_P" names the way the game does). A mod's stage can be spread
    /// over several mods (its level, patches of it, its notes, its menu rows). Its own, so reading a level holds up nothing else.</summary>
    sealed class StagePaks : IDisposable
    {
        public required DefaultFileProvider P { get; init; }
        public PakHandles Handles { get; } = new();
        public void Dispose() { P.Dispose(); Handles.Dispose(); }
    }

    /// <summary>The mods a mod's stage may be made of: the switched-on ones holding levels or stage tables (the launcher's
    /// merged tables too), what shares a folder with them, the fixes, and the stage's own. Never the launcher's edited notes.</summary>
    List<PakMod> StageMods(ContentSource? source)
    {
        if (source is not { IsStock: false }) return [];
        var paths = ModPaths();
        bool Holds(PakMod m) => paths.GetValueOrDefault(m.Id)?.Any(p => p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) ||
            StageTables.Any(t => p.StartsWith(t + ".", StringComparison.OrdinalIgnoreCase))) == true;
        var on = _allMods.Where(m => m.Enabled && m.Set.IsIoStore && !PacenoteEdits.IsOwn(m)).ToList();
        var first = on.Where(Holds).ToList();
        var folders = first.Select(m => m.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var list = on.Where(m => first.Contains(m) || TableMods.IsOwn(m) || ModFixes.IsFix(m) || folders.Contains(m.Folder)).ToList();
        if (_modsById.GetValueOrDefault(source.ModId!) is { } own && !list.Any(m => m.Id.Equals(own.Id, StringComparison.OrdinalIgnoreCase))) list.Add(own);
        return list;
    }

    static readonly string[] StageTables = [TVariants, TTracks, TLevels, TDataLayers];

    StagePaks OpenStagePaks(ContentSource? source)
    {
        var paks = new StagePaks { P = NewProvider(_game.PaksDir) };
        try
        {
            foreach (var f in Directory.EnumerateFiles(_game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
                if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) paks.P.RegisterVfs(f);
            foreach (var m in StageMods(source))
                foreach (var f in m.Files.Where(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))) paks.Handles.Register(paks.P, f);
            paks.P.SubmitKey(new CUE4Parse.UE4.Objects.Core.Misc.FGuid(), new CUE4Parse.Encryption.Aes.FAesKey(new byte[32]));
            paks.P.PostMount();
            return paks;
        }
        catch { paks.Dispose(); throw; }
    }

    /// <summary>A row of a menu table for a stage: from the table the game uses, else (mods whose tables hide each other, not
    /// merged yet) from the stage's mod, any other switched-on mod that has it, or the game.</summary>
    FStructFallback? StageRow(DefaultFileProvider p, ContentSource? source, string table, string row)
    {
        if (Table(p, table) is { } used && used.TryGetValue(row, out var r)) return r;
        foreach (var m in StageMods(source).OrderByDescending(m => m.Id.Equals(source?.ModId, StringComparison.OrdinalIgnoreCase)).ThenByDescending(m => TableMods.PakOrder(m.Name)))
            if (ModPaths().GetValueOrDefault(m.Id)?.Contains(table + ".uasset") == true && Table(OpenMod(m), table) is { } t && t.TryGetValue(row, out r)) return r;
        return Table(_stock.Value, table)?.GetValueOrDefault(row);
    }

    public List<PacenoteCall>? ReadPacenoteTable(string table, ContentSource? source = null)
    {
        lock (_lock)
        {
            using var paks = source is { IsStock: false } ? OpenStagePaks(source) : null;
            var rows = Table(paks?.P ?? _stock.Value, GamePath(table));
            if (rows == null) return null;
            var calls = new List<PacenoteCall>();
            foreach (var (_, r) in rows)
            {
                var tokens = new List<string>();
                if (Prop(r, "TokenList") is { } tl && tl.TryGetValue(out UScriptArray arr, "Tokens"))
                    foreach (var t in arr.Properties)
                        if (t?.GenericValue is FName n && !n.IsNone) tokens.Add(n.Text);
                calls.Add(new PacenoteCall
                {
                    DistanceM = r.GetOrDefault<float>("SplineDistanceM"),
                    LengthM = r.GetOrDefault<float>("LengthM"),
                    Tokens = tokens,
                    LinkToNext = r.TryGetValue(out bool link, "LinkToNext") && link,
                    Description = r.TryGetValue(out string desc, "Description") ? desc : "",
                });
            }
            return calls;
        }
    }

    /// <summary>/Game/Data/X.Y → acr/Content/Data/X.</summary>
    static string GamePath(string objectPath)
    {
        var p = objectPath.Contains('.') ? objectPath[..objectPath.LastIndexOf('.')] : objectPath;
        return p.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase) ? "acr/Content/" + p["/Game/".Length..] : p.TrimStart('/');
    }

    public StagePacenoteSource? FindPacenoteSource(string variant, out string? problem, Action<string>? progress = null,
        ContentSource? source = null)
    {
        problem = null;
        var mod = source is { IsStock: false } ? _modsById.GetValueOrDefault(source.ModId!) : null;
        if (source is { IsStock: false } && mod == null) { problem = L.F("{0} is not a stage of the game.", variant); return null; }
        var cacheFile = Path.Combine(PacenoteCacheDir(_game.BuildId), (mod == null ? "" : ModStamp(source!) + "_") + variant + ".json");
        try
        {
            if (File.Exists(cacheFile) && JsonSerializer.Deserialize(File.ReadAllText(cacheFile), ContentJson.Default.StagePacenoteSource) is { } cached &&
                !string.IsNullOrEmpty(cached.Table) && !string.IsNullOrEmpty(cached.LevelPath)) // without: kept by an older launcher
                return cached;
        }
        catch (Exception ex) when (ex is IOException or JsonException) { }

        StagePacenoteSource? src;
        lock (_lock) src = ScanLevel(variant, out problem, progress, source);
        if (src != null)
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(cacheFile)!);
                File.WriteAllText(cacheFile, JsonSerializer.Serialize(src, ContentJson.Default.StagePacenoteSource));
            }
            catch (IOException) { }
        return src;
    }

    /// <summary>The stage mods as they are now (names, sizes, times): what was kept of a mod's stage goes stale when one of
    /// them changes. With a level: only the mods that hold a part of it, or share their folder.</summary>
    string ModStamp(ContentSource source, string? level = null)
    {
        var mods = StageMods(source).Where(m => !TableMods.IsOwn(m)).ToList();
        if (level != null)
        {
            var holds = mods.Where(m => ModPaths().GetValueOrDefault(m.Id)?.Any(p => p.StartsWith(level, StringComparison.OrdinalIgnoreCase)) == true).ToList();
            var folders = holds.Select(m => m.Folder).Where(f => f.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
            mods = mods.Where(m => holds.Contains(m) || folders.Contains(m.Folder)).ToList();
        }
        var key = string.Join("\n", mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(m =>
        {
            var fi = new FileInfo(m.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)));
            return $"{m.Name}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        }));
        return "mod-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
    }

    StagePacenoteSource? ScanLevel(string variant, out string? problem, Action<string>? progress, ContentSource? source)
    {
        problem = null;
        var stock = source is not { IsStock: false };
        using var paks = stock ? null : OpenStagePaks(source);
        var p = paks?.P ?? _stock.Value;
        if (StageRow(p, source, TVariants, variant) is not { } v) { problem = L.F("{0} is not a stage of the game.", variant); return null; }
        var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refs = Prop(Prop(v, "DataLayers"), "Common")?.Properties.FirstOrDefault(x => x.Name.Text == "Value")?.Tag?.GenericValue switch
        {
            UScriptSet set => set.Properties,
            UScriptArray arr => arr.Properties,
            _ => [],
        };
        foreach (var e in refs)
            if (Struct(e?.GenericValue) is { } re && re.TryGetValue(out FName row, "Row") &&
                StageRow(p, source, TDataLayers, row.Text) is { } dl && dl.TryGetValue(out FSoftObjectPath sp, "Value"))
                layers.Add(sp.AssetPathName.Text.Split('.')[^1]);
        // the game's own stages keep them in their GameplayActors layer; a mod's level may be one map without layers
        if (stock && !layers.Any(IsGameplayLayer)) { problem = L.T("This stage has no pacenotes in the game."); return null; }

        if (Ref(v, "Track") is not { } track || StageRow(p, source, TTracks, track) is not { } tr || Ref(tr, "Asset") is not { } lvRow ||
            StageRow(p, source, TLevels, lvRow) is not { } lv || !lv.TryGetValue(out FSoftObjectPath lvPath, "Value"))
        { problem = L.T("The stage's level was not found."); return null; }
        var levelPkg = GamePath(lvPath.AssetPathName.Text);
        var level = levelPkg.Split('/')[^1];
        progress?.Invoke(L.F("Reading the level {0}…", level));
        if (!p.TryLoadPackage(levelPkg + ".umap", out var pkg) || pkg == null) { problem = L.F("The level {0} could not be read.", level); return null; }

        var src = new StagePacenoteSource { Variant = variant, Level = level, LevelPath = levelPkg, Layers = [.. layers] };
        bool Look(CUE4Parse.UE4.Assets.IPackage from)
        {
            foreach (var o in ObjectsOf(from, c => c is "PacenoteSetupActor" or "SplinesActor"))
                if (o.ExportType == "PacenoteSetupActor")
                {
                    if (string.IsNullOrEmpty(src.Table) && o.TryGetValue(out FPackageIndex tbl, "PacenoteTable") && !tbl.IsNull) src.Table = TablePath(tbl);
                }
                else if (src.Road == null && o.TryGetValue(out FPackageIndex line, "CenterSpline") && line.Load() is { } spline) src.Road = Road(spline);
            return !string.IsNullOrEmpty(src.Table) && src.Road != null;
        }
        // the cells of the stage's layers, its GameplayActors first; for a mod's stage then the level itself and the cells of no layer
        var cells = CellsOf(pkg);
        var mine = cells.Where(c => c.Layers.Any(layers.Contains)).OrderByDescending(c => c.Layers.Any(l => layers.Contains(l) && IsGameplayLayer(l))).ToList();
        if (stock) mine.RemoveAll(c => !c.Layers.Any(l => layers.Contains(l) && IsGameplayLayer(l)));
        var found = !stock && Look(pkg);
        foreach (var cell in stock ? mine : mine.Concat(cells.Where(c => c.Layers.Count == 0)))
        {
            if (found) break;
            if (p.TryLoadPackage($"{levelPkg}/_Generated_/{cell.Name}.umap", out var cp) && cp != null) found = Look(cp);
        }
        if (string.IsNullOrEmpty(src.Table)) { problem = L.T("This stage has no pacenotes in the game."); return null; }
        return src;
    }

    static bool IsGameplayLayer(string layer) => layer.EndsWith("GameplayActors", StringComparison.OrdinalIgnoreCase) ||
                                                 layer.EndsWith("GamplayActors", StringComparison.OrdinalIgnoreCase); // written so in some mods

    /// <summary>A level's streaming cells, with the names of the data layer assets each belongs to.</summary>
    static List<(string Name, List<string> Layers)> CellsOf(CUE4Parse.UE4.Assets.IPackage level)
    {
        var instances = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cells = new List<(string Name, List<string> Layers)>();
        foreach (var o in ObjectsOf(level, c => c is "DataLayerInstanceWithAsset" or "WorldPartitionRuntimeLevelStreamingCell"))
            if (o.ExportType == "DataLayerInstanceWithAsset")
            {
                if (o.TryGetValue(out FPackageIndex asset, "DataLayerAsset") && !asset.IsNull) instances[o.Name] = asset.Name;
            }
            else
            {
                var names = new List<string>();
                if (o.TryGetValue(out FStructFallback dl, "DataLayers") && dl.TryGetValue(out UScriptArray a, "DataLayers"))
                    foreach (var n in a.Properties) if (n?.GenericValue is FName fn) names.Add(fn.Text);
                cells.Add((o.Name, names));
            }
        return cells.Select(c => (c.Name, c.Layers.Select(n => instances.GetValueOrDefault(n, n)).ToList())).ToList();
    }

    /// <summary>A package's objects of some classes; the others aren't read. One that can't be read is left out.</summary>
    static IEnumerable<UObject> ObjectsOf(CUE4Parse.UE4.Assets.IPackage package, Func<string, bool> type, int from = 0, int to = int.MaxValue)
    {
        var io = package as CUE4Parse.UE4.Assets.IoPackage;
        for (var i = from; i < Math.Min(to, package.ExportsLazy.Length); i++)
        {
            UObject? o = null;
            try
            {
                if (io != null && !type(io.ResolveObjectIndex(io.ExportMap[i].ClassIndex)?.Name.Text ?? "")) continue;
                o = package.ExportsLazy[i].Value;
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { }
            if (o != null && type(o.ExportType)) yield return o;
        }
    }

    /// <summary>The package path of the table an actor points at (/Game/Data/Pacenote/Tables/DT_…).</summary>
    static string TablePath(FPackageIndex idx)
    {
        var o = idx.ResolvedObject;
        var pkg = o?.Package?.Name ?? o?.Outer?.Name.Text;
        if (!string.IsNullOrEmpty(pkg) && pkg.StartsWith('/')) return pkg;
        return "/Game/Data/Pacenote/Tables/" + idx.Name;
    }

    /// <summary>The spline's points (SplineCurves.Position, cm), Hermite-sampled into metres with the distance along it.</summary>
    static StageRoad? Road(UObject spline)
    {
        if (!spline.TryGetValue(out FStructFallback curves, "SplineCurves") || Prop(curves, "Position") is not { } pos ||
            !pos.TryGetValue(out UScriptArray pts, "Points"))
            return SplineFromNative(spline);
        var keys = new List<(FVector P, FVector Arrive, FVector Leave)>();
        foreach (var e in pts.Properties)
            if (Struct(e?.GenericValue) is { } k && k.TryGetValue(out FVector outVal, "OutVal"))
                keys.Add((outVal, k.GetOrDefault<FVector>("ArriveTangent"), k.GetOrDefault<FVector>("LeaveTangent")));
        bool loop = spline.TryGetValue(out bool cl, "bClosedLoop") && cl;
        return Sample(keys, loop);
    }

    /// <summary>CUE4Parse reads some spline structs natively: the same through reflection.</summary>
    static StageRoad? SplineFromNative(UObject spline)
    {
        var curves = spline.Properties.FirstOrDefault(p => p.Name.Text == "SplineCurves")?.Tag?.GenericValue;
        var inner = curves is FScriptStruct ss ? ss.StructType : curves;
        var pos = M(inner, "Position");
        if (M(pos, "Points") is not System.Collections.IEnumerable points) return null;
        var keys = new List<(FVector, FVector, FVector)>();
        foreach (var k in points)
            if (M(k, "OutVal") is FVector o)
                keys.Add((o, M(k, "ArriveTangent") as FVector? ?? default, M(k, "LeaveTangent") as FVector? ?? default));
        return keys.Count < 2 ? null : Sample(keys, false);
    }

    static string Dump(object? o, int depth)
    {
        if (depth > 4) return "…";
        return o switch
        {
            null => "null",
            FStructFallback f => "{" + string.Join(", ", f.Properties.Select(p => p.Name.Text + "=" + Dump(p.Tag?.GenericValue, depth + 1))) + "}",
            FScriptStruct ss => Dump(ss.StructType, depth),
            UScriptArray a => "[" + string.Join(", ", a.Properties.Take(3).Select(p => Dump(p?.GenericValue, depth + 1))) + "]",
            _ => o.GetType().Name + ":" + o,
        };
    }

    static object? M(object? o, string name) => o == null ? null : Member(o, name);

    internal static StageRoad Sample(IReadOnlyList<(FVector P, FVector Arrive, FVector Leave)> keys, bool loop, int steps = 12)
    {
        var road = new StageRoad();
        double dist = 0;
        double px = 0, py = 0, pz = 0;
        void Add(double x, double y, double z, bool first)
        {
            if (!first) dist += Math.Sqrt((x - px) * (x - px) + (y - py) * (y - py) + (z - pz) * (z - pz));
            px = x; py = y; pz = z;
            road.Points.Add([(float)x, (float)y, (float)z, (float)dist]);
        }
        if (keys.Count == 0) return road;
        Add(keys[0].P.X / 100.0, keys[0].P.Y / 100.0, keys[0].P.Z / 100.0, true);
        var segs = loop ? keys.Count : keys.Count - 1;
        for (var i = 0; i < segs; i++)
        {
            var a = keys[i]; var b = keys[(i + 1) % keys.Count];
            for (var s = 1; s <= steps; s++)
            {
                var t = (double)s / steps;
                double t2 = t * t, t3 = t2 * t;
                double h00 = 2 * t3 - 3 * t2 + 1, h10 = t3 - 2 * t2 + t, h01 = -2 * t3 + 3 * t2, h11 = t3 - t2;
                double x = h00 * a.P.X + h10 * a.Leave.X + h01 * b.P.X + h11 * b.Arrive.X;
                double y = h00 * a.P.Y + h10 * a.Leave.Y + h01 * b.P.Y + h11 * b.Arrive.Y;
                double z = h00 * a.P.Z + h10 * a.Leave.Z + h01 * b.P.Z + h11 * b.Arrive.Z;
                Add(x / 100.0, y / 100.0, z / 100.0, false);
            }
        }
        return road;
    }
}
