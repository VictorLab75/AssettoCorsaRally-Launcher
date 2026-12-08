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

    /// <summary>The providers a stage's data is read from, the mod's first: a mod's table copies win over the game's.</summary>
    IEnumerable<DefaultFileProvider> PacenoteProviders(ContentSource? source)
    {
        if (source is { IsStock: false } && _modsById.ContainsKey(source.ModId!)) yield return ProviderFor(source);
        yield return _stock.Value;
    }

    Dictionary<string, FStructFallback>? FirstTable(ContentSource? source, string path) =>
        PacenoteProviders(source).Select(p => Table(p, path)).FirstOrDefault(t => t != null);

    public List<PacenoteCall>? ReadPacenoteTable(string table, ContentSource? source = null)
    {
        lock (_lock)
        {
            var rows = FirstTable(source, GamePath(table));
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
        var cacheFile = Path.Combine(PacenoteCacheDir(_game.BuildId), (mod == null ? "" : ModStamp(mod) + "_") + variant + ".json");
        try
        {
            if (File.Exists(cacheFile) && JsonSerializer.Deserialize(File.ReadAllText(cacheFile), ContentJson.Default.StagePacenoteSource) is { } cached &&
                !string.IsNullOrEmpty(cached.Table))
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

    /// <summary>A mod's container as it is now (name, size, time): its cached pacenote source goes stale when it changes.</summary>
    static string ModStamp(PakMod mod)
    {
        var utoc = mod.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        var fi = new FileInfo(utoc);
        var key = $"{mod.Name}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
        return "mod-" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(key)))[..12].ToLowerInvariant();
    }

    StagePacenoteSource? ScanLevel(string variant, out string? problem, Action<string>? progress, ContentSource? source)
    {
        problem = null;
        var variants = FirstTable(source, TVariants) ?? [];
        if (!variants.TryGetValue(variant, out var v)) { problem = L.F("{0} is not a stage of the game.", variant); return null; }
        // the level and its cells: the mod's container holds its own stage's level
        var p = PacenoteProviders(source).First();
        var dlTable = FirstTable(source, TDataLayers) ?? [];
        var layers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var refs = Prop(Prop(v, "DataLayers"), "Common")?.Properties.FirstOrDefault(x => x.Name.Text == "Value")?.Tag?.GenericValue switch
        {
            UScriptSet set => set.Properties,
            UScriptArray arr => arr.Properties,
            _ => [],
        };
        foreach (var e in refs)
                if (Struct(e?.GenericValue) is { } re && re.TryGetValue(out FName row, "Row") &&
                    dlTable.TryGetValue(row.Text, out var dl) && dl.TryGetValue(out FSoftObjectPath sp, "Value"))
                    layers.Add(sp.AssetPathName.Text.Split('.')[^1]);
        layers.RemoveWhere(l => !l.EndsWith("GameplayActors", StringComparison.OrdinalIgnoreCase));
        if (layers.Count == 0) { problem = L.T("This stage has no pacenotes in the game."); return null; }

        var track = Ref(v, "Track");
        var tracks = FirstTable(source, TTracks) ?? [];
        var levels = FirstTable(source, TLevels) ?? [];
        if (track == null || !tracks.TryGetValue(track, out var tr) || Ref(tr, "Asset") is not { } lvRow ||
            !levels.TryGetValue(lvRow, out var lv) || !lv.TryGetValue(out FSoftObjectPath lvPath, "Value"))
        { problem = L.T("The stage's level was not found."); return null; }
        var levelPkg = GamePath(lvPath.AssetPathName.Text);
        var level = levelPkg.Split('/')[^1];
        progress?.Invoke(L.F("Reading the level {0}…", level));
        // a mod's variant can also sit on a level of the game
        CUE4Parse.UE4.Assets.IPackage? pkg = null;
        foreach (var lp in PacenoteProviders(source))
            if (lp.TryLoadPackage(levelPkg + ".umap", out pkg) && pkg != null) { p = lp; break; }
        if (pkg == null) { problem = L.F("The level {0} could not be read.", level); return null; }

        // data layer instance → its asset's name; streaming cell → its data layers
        var instances = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var cells = new List<(string Cell, List<string> Layers)>();
        foreach (var lazy in pkg.ExportsLazy)
        {
            UObject o;
            try { o = lazy.Value; } catch { continue; }
            var cls = o.Class?.Name ?? o.ExportType;
            if (cls == "DataLayerInstanceWithAsset" && o.TryGetValue(out FPackageIndex asset, "DataLayerAsset") && !asset.IsNull)
                instances[o.Name] = asset.Name;
            else if (cls == "WorldPartitionRuntimeLevelStreamingCell")
            {
                var names = new List<string>();
                if (o.TryGetValue(out FStructFallback dl, "DataLayers") && dl.TryGetValue(out UScriptArray a, "DataLayers"))
                    foreach (var n in a.Properties) if (n?.GenericValue is FName fn) names.Add(fn.Text);
                cells.Add((o.Name, names));
            }
        }
        var src = new StagePacenoteSource { Variant = variant, Level = level };
        var dir = levelPkg + "/_Generated_/";
        foreach (var (cell, cellLayers) in cells)
        {
            var assets = cellLayers.Select(n => instances.GetValueOrDefault(n, n)).ToList();
            if (!assets.Any(layers.Contains)) continue;
            if (!p.TryLoadPackage(dir + cell + ".umap", out var cp) || cp == null) continue;
            foreach (var lazy in cp.ExportsLazy)
            {
                UObject o;
                try { o = lazy.Value; } catch { continue; }
                var cls = o.Class?.Name ?? o.ExportType;
                if (cls == "PacenoteSetupActor" && o.TryGetValue(out FPackageIndex tbl, "PacenoteTable") && !tbl.IsNull &&
                    string.IsNullOrEmpty(src.Table))
                    src.Table = TablePath(tbl);
                else if (cls == "DMSplineComponent" && o.Name == "CenterSpline" && src.Road == null)
                    src.Road = Road(o);
            }
            if (!string.IsNullOrEmpty(src.Table) && src.Road != null) break;
        }
        if (string.IsNullOrEmpty(src.Table)) { problem = L.T("This stage has no pacenotes in the game."); return null; }
        return src;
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
