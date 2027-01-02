using AcrLauncher.Core;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace AcrLauncher.Content;

/// <summary>One drivable route of a level, measured in the level itself.</summary>
/// <param name="Key">its configuration's name in the level ("Munster Full Forward"), "" for a level with one route.</param>
/// <param name="Layers">the data layer assets to load for it ("/Game/…/DL_X"), none for a level without layers.</param>
/// <param name="SectorsKm">length of each timed sector; their sum is the length.</param>
/// <param name="Surfaces">"Gravel" → its share of the route (0…1), largest first.</param>
public sealed record StageRoute(string Key, IReadOnlyList<string> Layers, IReadOnlyList<double> SectorsKm,
    double MinZ, double MaxZ, double StartZ, double? RoadWidth, IReadOnlyList<(string Surface, double Share)> Surfaces)
{
    public double LengthKm => SectorsKm.Sum();
    /// <summary>The road from the start to the finish, in metres (x east, y south, z height), point after point.</summary>
    public IReadOnlyList<double> Line { get; init; } = [];
}

/// <summary>What a stage's level says about itself (<see cref="StageLevels"/>).</summary>
public sealed record StageLevel(string Package, double? Latitude, double? Longitude, IReadOnlyList<StageRoute> Routes);

/// <summary>
/// Reads a stage's level for the menu entry its mod doesn't ship (<see cref="StageEntries"/>): the routes it can be
/// driven on (splines, race sectors, the data layers of each), their length, heights and road width, the surface under
/// them (the baked collision's physical materials) and where the sky puts it on the globe. Only what the level holds:
/// a level without a route, or whose ground can't be read, gives none.
/// </summary>
public sealed class StageLevels : IDisposable
{
    readonly DefaultFileProvider _p;
    readonly PakHandles _handles = new(); // the mods' containers: closed for certain, so their folders can be moved after

    /// <param name="mods">the mods to read from, with the game's own containers (blueprint classes, data layers).</param>
    public StageLevels(GameInstall game, string usmap, IEnumerable<PakMod> mods)
    {
        _p = new DefaultFileProvider(game.PaksDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase)
        {
            MappingsContainer = new FileUsmapTypeMappingsProvider(usmap, StringComparer.OrdinalIgnoreCase),
        };
        try
        {
            foreach (var f in Directory.EnumerateFiles(game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
                if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) _p.RegisterVfs(f);
            foreach (var m in mods)
                foreach (var f in m.Files.Where(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))) _handles.Register(_p, f);
            _p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
            _p.PostMount();
        }
        catch { Dispose(); throw; } // a container that can't be opened: the others aren't left open
    }

    public void Dispose()
    {
        _p.Dispose();
        _handles.Dispose();
    }

    /// <summary>An actor found in the level or in one of its cells, with the data layers its cell belongs to.</summary>
    sealed record Placed(UObject Actor, IReadOnlyList<string> Layers);

    /// <param name="path">"acr/Content/Levels/X" (no extension).</param>
    public StageLevel Read(string path, CancellationToken ct = default)
    {
        var main = Exports(_p.LoadPackage(path + ".umap"), t => IsWanted(t) || t is "DataLayerInstanceWithAsset" or "WorldPartitionRuntimeLevelStreamingCell").ToList();
        var layerAssets = main.Where(e => e.ExportType == "DataLayerInstanceWithAsset")
            .Select(e => (e.Name, Asset: PackageOf(e.GetOrDefault<FPackageIndex>("DataLayerAsset")))).Where(x => x.Asset != null)
            .GroupBy(x => x.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Asset!, StringComparer.OrdinalIgnoreCase);

        var placed = main.Where(e => IsWanted(e.ExportType)).Select(e => new Placed(e, [])).ToList();
        if (!placed.Any(x => x.Actor.ExportType == "SplinesActor"))
        {
            // a partitioned level: the route's actors sit in cells; those always loaded first, the streamed ones if need be
            var cells = main.Where(e => e.ExportType == "WorldPartitionRuntimeLevelStreamingCell").ToList();
            foreach (var group in cells.GroupBy(c => c.GetOrDefault("bIsSpatiallyLoaded", true)).OrderBy(g => g.Key))
            {
                foreach (var cell in group)
                {
                    ct.ThrowIfCancellationRequested();
                    if (!_p.TryLoadPackage($"{path}/_Generated_/{cell.Name}.umap", out var pkg) || pkg == null) continue;
                    var layers = CellLayers(cell).Select(n => layerAssets.GetValueOrDefault(n)).OfType<string>().ToList();
                    placed.AddRange(Exports(pkg, IsWanted).Select(e => new Placed(e, layers)));
                }
                if (placed.Any(x => x.Actor.ExportType == "SplinesActor")) break;
            }
        }

        ModConvert.Mark("  its actors");
        var ground = Ground.Load(_p, placed.Select(x => x.Actor));
        ModConvert.Mark("  its ground");
        var routes = new List<StageRoute>();
        foreach (var (key, layers) in Candidates(main, placed, layerAssets.Values))
        {
            ct.ThrowIfCancellationRequested();
            bool Mine(Placed x) => x.Layers.Count == 0 || x.Layers.Any(l => layers.Contains(l, StringComparer.OrdinalIgnoreCase));
            var splines = placed.FirstOrDefault(x => x.Actor.ExportType == "SplinesActor" && Mine(x))?.Actor;
            var sectors = placed.Where(x => x.Actor.ExportType == "RaceSector" && Mine(x)).Select(x => x.Actor).ToList();
            if (splines != null && Measure(key, layers, splines, sectors, ground) is { } r) routes.Add(r);
        }
        double? lat = null, lon = null;
        var sky = placed.Select(x => x.Actor).FirstOrDefault(a => a.TryGetValue(out double _, "Latitude") && a.TryGetValue(out double _, "Longitude"));
        if (sky != null) { lat = sky.GetOrDefault<double>("Latitude"); lon = sky.GetOrDefault<double>("Longitude"); }
        return new StageLevel("/Game/" + path["acr/Content/".Length..], lat, lon, routes);
    }

    static bool IsWanted(string type) => type is "SplinesActor" or "RaceSector" or "GameConfigurator" ||
        type.StartsWith("BC_TrackAvatar", StringComparison.Ordinal) || type.Contains("DMSky", StringComparison.Ordinal);

    /// <summary>A package's objects of some classes: only those are read (a level holds far more than its route).</summary>
    static IEnumerable<UObject> Exports(IPackage package, Func<string, bool> type)
    {
        if (package is not IoPackage p) return package.GetExports().Where(e => type(e.ExportType));
        return Enumerable.Range(0, p.ExportMap.Length)
            .Where(i => type(p.ResolveObjectIndex(p.ExportMap[i].ClassIndex)?.Name.Text ?? "")).Select(i => p.ExportsLazy[i].Value);
    }

    static IEnumerable<string> CellLayers(UObject cell)
    {
        if (!cell.TryGetValue(out FStructFallback set, "DataLayers") || !set.TryGetValue(out FName[] names, "DataLayers")) return [];
        return names.Select(n => n.Text);
    }

    /// <summary>The package of an object a property points at: "/Game/…/DL_X".</summary>
    static string? PackageOf(FPackageIndex? i)
    {
        if (i == null || i.IsNull) return null;
        var full = i.ResolvedObject?.GetPathName(); // "/Game/…/DL_X.DL_X"
        return full == null ? null : full.Split('.')[0];
    }

    /// <summary>
    /// The routes a level may have: its GameConfigurator's configurations, else its layers paired by name
    /// ("DL_XForwardGameplayActors" + "DL_XForwardRallyProps"), else the level as it is. Layers nothing sits in (left
    /// from the level a mod started from) don't make a route: the line must be in the route's own layers.
    /// </summary>
    static IEnumerable<(string Key, IReadOnlyList<string> Layers)> Candidates(List<UObject> main, List<Placed> placed, IEnumerable<string> layers)
    {
        var lines = placed.Where(x => x.Actor.ExportType == "SplinesActor").ToList();
        if (lines.Count == 0) yield break;
        if (lines.Any(x => x.Layers.Count == 0)) { yield return ("", []); yield break; }
        var used = lines.SelectMany(x => x.Layers).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var any = false;
        foreach (var gc in main.Where(e => e.ExportType == "GameConfigurator"))
        {
            if (!gc.TryGetValue(out UScriptMap map, "Configurations")) continue;
            foreach (var (k, v) in map.Properties)
            {
                if ((v?.GenericValue as FScriptStruct)?.StructType is not FStructFallback cfg || !cfg.TryGetValue(out FSoftObjectPath[] load, "DataLayersToLoad")) continue;
                var mine = load.Select(l => l.AssetPathName.Text.Split('.')[0]).Where(l => l.Length > 0 && l != "None").ToList();
                if (!mine.Any(used.Contains)) continue;
                any = true;
                yield return (k?.GenericValue?.ToString() ?? "", mine);
            }
        }
        if (any) yield break;
        foreach (var g in layers.GroupBy(LayerStem, StringComparer.OrdinalIgnoreCase).Where(g => g.Any(used.Contains)))
            yield return (g.Key, g.ToList());
    }

    static string LayerStem(string asset)
    {
        var n = asset[(asset.LastIndexOf('/') + 1)..];
        if (n.StartsWith("DL_", StringComparison.OrdinalIgnoreCase)) n = n[3..];
        foreach (var s in new[] { "GameplayActors", "GamplayActors", "RallyProps" })
            if (n.EndsWith(s, StringComparison.OrdinalIgnoreCase)) return n[..^s.Length];
        return n;
    }

    // --- measuring ---

    static StageRoute? Measure(string key, IReadOnlyList<string> layers, UObject splines, List<UObject> sectors, Ground? ground)
    {
        var origin = RootLocation(splines);
        var line = Points(Component(splines, "CenterSpline"), origin);
        if (line.Count < 2) line = Points(Component(splines, "IdealSpline"), origin);
        if (line.Count < 2 || ground == null) return null;

        var gates = sectors.OrderBy(s => s.GetOrDefault<int>("Index")).Select(RootLocation).ToList();
        var (along, cuts) = Cut(line, gates);
        var (from, to) = (cuts[0], cuts[^1]);
        var timed = along.Line.GetRange(from, to - from + 1);
        var surfaces = ground.Under(timed);
        if (surfaces.Count == 0) return null; // no ground below the line: a route left from the level the mod started from
        var km = new List<double>();
        for (var i = 1; i < cuts.Count; i++) km.Add((along.At[cuts[i]] - along.At[cuts[i - 1]]) / 100000);
        return new StageRoute(key, layers, km, timed.Min(v => v.Z) / 100, timed.Max(v => v.Z) / 100, timed[0].Z / 100,
            Width(timed, Points(Component(splines, "LeftBorderSpline"), origin), Points(Component(splines, "RightBorderSpline"), origin)), surfaces)
        { Line = timed.SelectMany(v => new double[] { v.X / 100, v.Y / 100, v.Z / 100 }).ToList() };
    }

    /// <summary>
    /// Where the sector gates cross the line, as indexes into it, in order. Turned round when the gates run against it.
    /// On a loop the start and the finish are both close to both ends: the first gate takes the earliest spot near it, the
    /// last one the latest. Without gates: the whole line as one sector.
    /// </summary>
    internal static ((List<FVector> Line, double[] At) Along, List<int> Cuts) Cut(List<FVector> line, IReadOnlyList<FVector> gates)
    {
        if (gates.Count < 2) return ((line, Lengths(line)), [0, line.Count - 1]);
        int Nearest(FVector g, int from, int pick)
        {
            var best = double.MaxValue;
            for (var i = from; i < line.Count; i++) best = Math.Min(best, Flat(line[i], g));
            var limit = best + 1000; // 10 m
            var last = from;
            double lastD = double.MaxValue;
            for (var i = from; i < line.Count; i++)
            {
                var d = Flat(line[i], g);
                if (pick == 0) { if (d <= best + 1) return i; continue; }
                if (d > limit) { if (pick < 0 && lastD < double.MaxValue) return last; if (pick > 0) lastD = double.MaxValue; continue; }
                if (d < lastD) { lastD = d; last = i; }
            }
            return last;
        }
        if (Nearest(gates[0], 0, 0) > Nearest(gates[^1], 0, 0) && Flat(gates[0], gates[^1]) > 5000) line.Reverse();
        var cuts = new List<int> { Nearest(gates[0], 0, -1) };
        for (var i = 1; i < gates.Count; i++)
        {
            var at = Nearest(gates[i], cuts[^1], i == gates.Count - 1 ? 1 : 0);
            if (at > cuts[^1]) cuts.Add(at);
        }
        return cuts.Count < 2 ? ((line, Lengths(line)), [0, line.Count - 1]) : ((line, Lengths(line)), cuts);
    }

    static double Flat(FVector a, FVector b) => Math.Sqrt(Math.Pow(a.X - b.X, 2) + Math.Pow(a.Y - b.Y, 2));

    static double[] Lengths(List<FVector> line)
    {
        var at = new double[line.Count];
        for (var i = 1; i < line.Count; i++) at[i] = at[i - 1] + (line[i] - line[i - 1]).Size();
        return at;
    }

    static UObject? Component(UObject actor, string name) => actor.GetOrDefault<FPackageIndex>(name)?.Load();

    static FVector RootLocation(UObject actor) => Component(actor, "RootComponent")?.GetOrDefault<FVector>("RelativeLocation") ?? new FVector(0, 0, 0);

    /// <summary>The spline as points about a metre or two apart (its curve between the control points followed).</summary>
    static List<FVector> Points(UObject? spline, FVector origin)
    {
        var list = new List<FVector>();
        if (spline == null || !spline.TryGetValue(out FStructFallback curves, "SplineCurves") ||
            !curves.TryGetValue(out FStructFallback pos, "Position") || !pos.TryGetValue(out FStructFallback[] pts, "Points")) return list;
        FVector V(FStructFallback p, string n) => p.GetOrDefault<FVector>(n);
        for (var i = 0; i < pts.Length; i++)
        {
            var a = V(pts[i], "OutVal");
            list.Add(a + origin);
            if (i == pts.Length - 1) break;
            var b = V(pts[i + 1], "OutVal");
            var straight = pts[i].GetOrDefault<FName>("InterpMode").Text.Contains("Linear");
            if (straight) continue;
            FVector t0 = V(pts[i], "LeaveTangent"), t1 = V(pts[i + 1], "ArriveTangent");
            var n = (int)Math.Clamp((b - a).Size() / 200, 1, 400);
            for (var k = 1; k < n; k++)
            {
                float t = (float)k / n, t2 = t * t, t3 = t2 * t;
                list.Add(a * (2 * t3 - 3 * t2 + 1) + t0 * (t3 - 2 * t2 + t) + b * (3 * t2 - 2 * t3) + t1 * (t3 - t2) + origin);
            }
        }
        return list;
    }

    /// <summary>Average distance between the road's two border lines along the route, in metres.</summary>
    static double? Width(List<FVector> line, List<FVector> left, List<FVector> right)
    {
        if (left.Count < 2 || right.Count < 2) return null;
        var step = Math.Max(1, line.Count / 200);
        double sum = 0;
        var n = 0;
        for (var i = 0; i < line.Count; i += step, n++) sum += left.Min(p => Flat(p, line[i])) + right.Min(p => Flat(p, line[i]));
        return sum / n / 100;
    }

    /// <summary>The baked ground collision of a level: what surface lies under a line.</summary>
    internal sealed class Ground
    {
        /// <summary>A mesh of the baked collision: positions in metres, height in the middle.</summary>
        internal sealed record Mesh(string Surface, float[] Pos, int[] Idx);
        readonly List<Mesh> _meshes = [];
        internal Ground(IEnumerable<Mesh> meshes) => _meshes.AddRange(meshes);
        internal IReadOnlyList<Mesh> Meshes => _meshes;

        /// <summary>DT_SurfaceTypes' row for a physical material ("PM_SurfaceGravelFine" → Gravel); null: no road surface.</summary>
        internal static string? SurfaceOf(string material)
        {
            bool Has(string s) => material.Contains(s, StringComparison.OrdinalIgnoreCase);
            if (!Has("Surface")) return null;
            return Has("Tarmac") || Has("Asphalt") || Has("Cobble") || Has("Concrete") ? "Tarmac" : Has("Snow") || Has("Ice") ? "Snow" : Has("Gravel") || Has("Dirt") || Has("Sand") ? "Gravel" : null;
        }

        public static Ground? Load(DefaultFileProvider p, IEnumerable<UObject> actors) =>
            Load(p, actors.Where(a => a.ExportType.StartsWith("BC_TrackAvatar", StringComparison.Ordinal)).Select(BakedOf).OfType<string>());

        /// <summary>The package of a track avatar's baked collision, or null.</summary>
        internal static string? BakedOf(UObject avatar) =>
            avatar.GetOrDefault<FSoftObjectPath>("BakedData").AssetPathName.Text?.Split('.')[0] is { Length: > 0 } path && path != "None" ? path : null;

        internal static Ground? Load(DefaultFileProvider p, IEnumerable<string> baked)
        {
            var meshes = new List<Mesh>();
            foreach (var path in baked.Distinct(StringComparer.OrdinalIgnoreCase))
            {
                if (!p.TryLoadPackage(path, out var pkg) || pkg == null) continue;
                foreach (var o in pkg.GetExports().Where(e => e.ExportType == "BakedDataContainer"))
                {
                    if (!o.TryGetValue(out UScriptArray list, "BakedMeshCollisionData")) continue;
                    foreach (var item in list.Properties)
                        if ((item.GenericValue as FScriptStruct)?.StructType is FStructFallback s && MeshOf(s) is { } m) meshes.Add(m);
                }
            }
            return meshes.Count == 0 ? null : new Ground(meshes);
        }

        static Mesh? MeshOf(FStructFallback s)
        {
            if (s.GetOrDefault<FPackageIndex>("PhysMaterial")?.Name is not { } mat || SurfaceOf(mat) is not { } surface) return null;
            var pos = s.GetOrDefault<float[]>("Positions");
            var idx = s.GetOrDefault<UScriptArray>("Indices")?.Properties.Select(x => Convert.ToInt32(x.GenericValue)).ToArray();
            if (pos is not { Length: > 8 } || idx is not { Length: > 2 }) return null;
            if (s.TryGetValue(out FTransform t, "Transform"))
                for (var i = 0; i + 2 < pos.Length; i += 3)
                {
                    var v = t.TransformPosition(new FVector(pos[i], pos[i + 1], pos[i + 2]));
                    (pos[i], pos[i + 1], pos[i + 2]) = (v.X, v.Y, v.Z);
                }
            return new Mesh(surface, pos, idx);
        }

        /// <summary>Surface → share of the line lying on it, largest first; empty when no ground is below it.</summary>
        public IReadOnlyList<(string Surface, double Share)> Under(IReadOnlyList<FVector> line)
        {
            var step = Math.Max(1, line.Count / 400);
            var points = new List<(float X, float Y, float Z)>();
            for (var i = 0; i < line.Count; i += step) points.Add((line[i].X / 100f, line[i].Y / 100f, line[i].Z / 100f));
            var hits = At(points).OfType<string>().GroupBy(s => s).ToDictionary(g => g.Key, g => g.Count());
            double all = hits.Values.Sum();
            // a line with road under less than four fifths of it isn't a route of this ground
            if (all < points.Count * 0.8) return [];
            return hits.Select(h => (h.Key, h.Value / all)).OrderByDescending(h => h.Item2).ToList();
        }

        /// <summary>The surface at each spot (metres): the closest in height, within 3 m; null without one.</summary>
        internal string?[] At(IReadOnlyList<(float X, float Y, float Z)> points)
        {
            // the points by 10 m square: each triangle is then only held against those it may be under
            static int Cell(float m) => (int)MathF.Floor(m / 10);
            var cells = points.Select((p, i) => (Key: (Cell(p.X), Cell(p.Y)), i)).GroupBy(x => x.Key, x => x.i).ToDictionary(g => g.Key, g => g.ToArray());
            var best = new string?[points.Count];
            var near = Enumerable.Repeat(3f, points.Count).ToArray(); // the surface closest in height to the line, within 3 m
            foreach (var m in _meshes)
                for (var i = 0; i + 2 < m.Idx.Length; i += 3)
                {
                    int a = m.Idx[i] * 3, b = m.Idx[i + 1] * 3, c = m.Idx[i + 2] * 3;
                    float ax = m.Pos[a], ay = m.Pos[a + 2], bx = m.Pos[b], by = m.Pos[b + 2], cx = m.Pos[c], cy = m.Pos[c + 2];
                    var den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
                    if (den == 0) continue;
                    int x1 = Cell(Math.Max(ax, Math.Max(bx, cx))), y0 = Cell(Math.Min(ay, Math.Min(by, cy))), y1 = Cell(Math.Max(ay, Math.Max(by, cy)));
                    for (var x = Cell(Math.Min(ax, Math.Min(bx, cx))); x <= x1; x++)
                        for (var y = y0; y <= y1; y++)
                        {
                            if (!cells.TryGetValue((x, y), out var here)) continue;
                            foreach (var n in here)
                            {
                                var p = points[n];
                                var u = ((by - cy) * (p.X - cx) + (cx - bx) * (p.Y - cy)) / den;
                                var v = ((cy - ay) * (p.X - cx) + (ax - cx) * (p.Y - cy)) / den;
                                if (u < 0 || v < 0 || u + v > 1) continue;
                                var d = Math.Abs(u * m.Pos[a + 1] + v * m.Pos[b + 1] + (1 - u - v) * m.Pos[c + 1] - p.Z);
                                if (d < near[n]) { near[n] = d; best[n] = m.Surface; }
                            }
                        }
                }
            return best;
        }
    }
}
