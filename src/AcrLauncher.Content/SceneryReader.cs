using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using AcrLauncher.Core;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Component.StaticMesh;
using CUE4Parse.UE4.Assets.Exports.StaticMesh;
using CUE4Parse.UE4.Objects.Core.Math;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>Reads the scenery of the Pacenotes map from a stage's level (<see cref="StageScenery"/>).</summary>
public sealed partial class ContentReader
{
    public static string SceneryCacheDir(string? buildId) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "cache", "scenery", buildId ?? "unknown");

    /// <summary>The scenery of a stage's level: from its file, else read from the level (10 to 40 s) and kept. Null when the
    /// level holds none. Nothing else waits meanwhile: the containers are opened apart.</summary>
    public StageScenery? ReadScenery(StagePacenoteSource stage, ContentSource? source, Action<double>? progress = null, CancellationToken ct = default, bool fresh = false)
    {
        if (stage.LevelPath.Length == 0) return null;
        string stamp;
        var dir = SceneryCacheDir(_game.BuildId);
        lock (_lock) stamp = source is { IsStock: false } ? ModStamp(source, stage.LevelPath) : "stock";
        var file = Path.Combine(dir, $"{stage.Level}_{stamp}.scenery");
        if (!fresh && File.Exists(file) && StageScenery.Load(file) is { } kept) return kept;
        // once started, a level is read to the end and kept, whoever stops waiting for it (another stage was picked)
        var job = _sceneryJobs.GetOrAdd(file, _ => new SceneryJob());
        Task<StageScenery?> task;
        lock (job) task = job.Task ??= Task.Run(() => MakeScenery(job, stage, source, dir, file));
        job.Progress += progress;
        try { return task.WaitAsync(ct).GetAwaiter().GetResult(); }
        finally { job.Progress -= progress; }

        StageScenery? MakeScenery(SceneryJob job, StagePacenoteSource stage, ContentSource? source, string dir, string file)
        {
            StagePaks? paks = null;
            StageScenery? made;
            SceneryGate.Wait(); // one level at a time: each takes a few GB while it is read
            try
            {
                lock (_lock) paks = OpenStagePaks(source);
                made = SceneryBuilder.Build(paks.P, stage, f => job.Progress?.Invoke(f), CancellationToken.None);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { made = null; }
            finally
            {
                paks?.Dispose();
                SceneryGate.Release();
                // a level's meshes: a few GB read through, given back now rather than when the collector gets round to it
                GC.Collect(2, GCCollectionMode.Aggressive, true, true);
                _sceneryJobs.TryRemove(file, out _);
            }
            if (made == null) return null;
            try
            {
                made.Save(file);
                // what an older version of the mod left
                foreach (var old in Directory.EnumerateFiles(dir, stage.Level + "_mod-*.scenery"))
                    if (!old.Equals(file, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // read again next time
            return made;
        }
    }

    sealed class SceneryJob
    {
        public Task<StageScenery?>? Task;
        public Action<double>? Progress;
    }
    static readonly ConcurrentDictionary<string, SceneryJob> _sceneryJobs = new(StringComparer.OrdinalIgnoreCase);
    static readonly SemaphoreSlim SceneryGate = new(1, 1);

    /// <summary>Makes a <see cref="StageScenery"/> of a level's map and streaming cells.</summary>
    static partial class SceneryBuilder
    {
        const double Reach = 400;      // metres from the road
        const double NearReach = 25;   // the finest tiles
        const int Cell = 64;           // of the corridor, metres; also a finest tile
        /// <summary>Packages read at once: a third of the cores, 2 to 8 (each holds a map or a mesh in memory).</summary>
        static int Readers => Math.Clamp(Environment.ProcessorCount / 3, 2, 8);

        // what a mesh is, by its name: the game's and the mods'
        [GeneratedRegex("spruce|larch|pine|cypress|fir_|_fir|conifer|juniper", RegexOptions.IgnoreCase)] private static partial Regex Conifers();
        [GeneratedRegex("birch|beech|maple|smoketree|baretree|willow_|willow\\d|olivetree|hazel|_oak|poplar|chestnut|platan|_ash_|alder|_tree|tree_|arbre", RegexOptions.IgnoreCase)] private static partial Regex Trees();
        [GeneratedRegex("boxthorn|hedge|bush|rosemary|shrub|broomcreeper|haie", RegexOptions.IgnoreCase)] private static partial Regex Bushes();
        [GeneratedRegex("house|barn|garage|warehouse|cabin|bungalow|shed|church|chapel|building|bridge|maison|eglise|hangar", RegexOptions.IgnoreCase)] private static partial Regex Buildings();
        [GeneratedRegex("fenc|wall|barrier|guardrail|retainer|gate|_mur|cloture", RegexOptions.IgnoreCase)] private static partial Regex Fences();
        [GeneratedRegex("hatchback|sedan|van(crew|passenger)|truck|tractor|digger|_suv|bus_|caravan", RegexOptions.IgnoreCase)] private static partial Regex Cars();
        [GeneratedRegex("chicane", RegexOptions.IgnoreCase)] private static partial Regex Bales();
        [GeneratedRegex("gantry", RegexOptions.IgnoreCase)] private static partial Regex Gantries();
        [GeneratedRegex("grass|leaves|treeline|collision|lod_|hlod|flower|pebble|stones|scree|cliff|rock|tyre|tent|pallet|cone|banner|sign|plant|crop|fern|ivy|debris|deforestation|embankment|decal|cable|pylon|lines|light|lamp", RegexOptions.IgnoreCase)] private static partial Regex Small();
        [GeneratedRegex("terrain|_road|road_|roadside|track\\d|_track|ground|landscape|asphalt|ocean|_water|water_|lake|river", RegexOptions.IgnoreCase)] private static partial Regex GroundMesh();
        [GeneratedRegex("ocean|water|lake|river", RegexOptions.IgnoreCase)] private static partial Regex WaterName();
        [GeneratedRegex("side|shoulder|verge", RegexOptions.IgnoreCase)] private static partial Regex SideName();
        [GeneratedRegex("_road_|road(?!side)|asphalt|tarmac|gravel|crossroad|goudron|enrobe", RegexOptions.IgnoreCase)] private static partial Regex RoadName();

        // only names and places: an object of a map would keep the whole map loaded
        sealed record GroundPart(string Mesh, string Path, List<FTransform> At);
        sealed record Shape(FVector Centre, FVector Half);
        sealed class MapParts
        {
            public readonly List<SceneryObject> Objects = [];
            public readonly List<GroundPart> Ground = [];
            public readonly List<StageRoad> Lines = [];
            public readonly List<string> Baked = [];
        }

        public static StageScenery? Build(DefaultFileProvider p, StagePacenoteSource stage, Action<double>? progress, CancellationToken ct)
        {
            if (!p.TryLoadPackage(stage.LevelPath + ".umap", out var main) || main == null) return null;
            var sets = new List<string[]> { Array.Empty<string>() };
            var maps = new List<(string Path, byte Set)> { ("", 0) };
            foreach (var (name, layers) in CellsOf(main))
            {
                var set = layers.Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
                var i = sets.FindIndex(s => s.SequenceEqual(set, StringComparer.OrdinalIgnoreCase));
                if (i < 0) { i = sets.Count < 255 ? sets.Count : 0; if (i > 0) sets.Add(set); }
                maps.Add(($"{stage.LevelPath}/_Generated_/{name}.umap", (byte)i));
            }

            // 1. what the level and its cells hold
            var opt = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Readers };
            var shapes = new ConcurrentDictionary<string, Lazy<Shape?>>(StringComparer.OrdinalIgnoreCase);
            var parts = new MapParts[maps.Count];
            var done = 0;
            Parallel.For(0, maps.Count, opt, i =>
            {
                parts[i] = new();
                var pkg = i == 0 ? main : p.TryLoadPackage(maps[i].Path, out var c) ? c : null;
                if (pkg != null) Scan(p, pkg, maps[i].Set, shapes, parts[i]);
                progress?.Invoke(0.75 * Interlocked.Increment(ref done) / maps.Count);
            });

            // 2. the corridor along every route of the level (one scenery for all its variants)
            var lines = parts.SelectMany(m => m.Lines).Append(stage.Road).OfType<StageRoad>().Where(r => r.Points.Count > 1).ToList();
            if (lines.Count == 0) return null;
            var spots = new Dictionary<(int, int), List<(float X, float Y)>>();
            foreach (var r in lines)
            {
                var last = double.NegativeInfinity;
                foreach (var q in r.Points)
                {
                    if (q[3] - last < 4) continue;
                    last = q[3];
                    var k = Square(q[0], q[1]);
                    if (!spots.TryGetValue(k, out var l)) spots[k] = l = [];
                    l.Add((q[0], q[1]));
                }
            }
            double FromRoad(double x, double y) // up to 20 m
            {
                var (cx, cy) = Square(x, y);
                var best = 400.0;
                for (var a = cx - 1; a <= cx + 1; a++)
                    for (var b = cy - 1; b <= cy + 1; b++)
                        if (spots.TryGetValue((a, b), out var l))
                            foreach (var (sx, sy) in l) best = Math.Min(best, (sx - x) * (sx - x) + (sy - y) * (sy - y));
                return Math.Sqrt(best);
            }
            HashSet<(int, int)> corridor = [], near = [];
            var reach = (int)Math.Ceiling(Reach / Cell);
            foreach (var ((x, y), l) in spots)
            {
                for (var a = -reach; a <= reach; a++)
                    for (var b = -reach; b <= reach; b++)
                        if ((a * a + b * b) * Cell * Cell <= Reach * Reach) corridor.Add((x + a, y + b));
                foreach (var (sx, sy) in l)
                    for (var a = -1; a <= 1; a++)
                        for (var b = -1; b <= 1; b++)
                            near.Add(Square(sx + a * NearReach, sy + b * NearReach));
            }

            // 3. the objects in it, once each (the same tree can sit in two cells), square by square
            var objects = parts.SelectMany(m => m.Objects)
                .Where(o => corridor.Contains(Square(o.X, o.Y)))
                // a variant's own bale or gantry stays in each variant that has it at the same spot
                .GroupBy(o => (o.Kind, (int)Math.Round(o.X * 5), (int)Math.Round(o.Y * 5), (int)Math.Round(o.Height), o.Kind >= SceneryKind.Bale ? o.Layers : 0))
                .Select(g => g.MinBy(o => o.Layers))
                .Select(o => o.Kind switch
                {
                    SceneryKind.Tree or SceneryKind.Conifer => o with { OverRoad = FromRoad(o.X, o.Y) < o.HalfX * 0.8 + 3.5 },
                    SceneryKind.Building or SceneryKind.Block => o with { OverRoad = FromRoad(o.X, o.Y) < Math.Min(o.HalfX, o.HalfY) + 1 },
                    _ => o,
                })
                .OrderBy(o => Square(o.X, o.Y)).ThenBy(o => o.Kind).ThenBy(o => o.X).ThenBy(o => o.Y).ToArray();

            // 4. the ground from above
            var painter = new Painter(corridor, near);
            // the baked collision (only for the road's surface) is read meanwhile
            var baked = parts.SelectMany(m => m.Baked).ToList();
            var bk = Task.Run(() => StageLevels.Ground.Load(p, baked), ct);
            PaintGround(p, painter, parts.SelectMany(m => m.Ground), bk, lines, ct, f => progress?.Invoke(0.75 + 0.2 * f));
            var tiles = painter.Finish(ct);
            progress?.Invoke(1);
            return objects.Length == 0 && tiles.All(t => t.Count == 0) ? null : new StageScenery { LayerSets = sets, Objects = objects, Tiles = tiles };
        }

        static UStaticMesh? Mesh(DefaultFileProvider p, string path) => p.TryLoadPackageObject<UStaticMesh>(path, out var m) ? m : null;

        static (int, int) Square(double x, double y) => ((int)Math.Floor(x / Cell), (int)Math.Floor(y / Cell));

        static void Scan(DefaultFileProvider p, CUE4Parse.UE4.Assets.IPackage pkg, byte set, ConcurrentDictionary<string, Lazy<Shape?>> shapes, MapParts into)
        {
            // a big map (a converted level keeps everything in its main one) in pieces side by side, put together in order
            const int Piece = 400;
            var n = pkg.ExportsLazy.Length;
            if (n <= Piece * 2) { Scan(p, pkg, set, shapes, into, 0, n); return; }
            var pieces = new MapParts[(n + Piece - 1) / Piece];
            Parallel.For(0, pieces.Length, new ParallelOptions { MaxDegreeOfParallelism = Readers }, k => Scan(p, pkg, set, shapes, pieces[k] = new(), k * Piece, (k + 1) * Piece));
            foreach (var m in pieces)
            {
                into.Objects.AddRange(m.Objects); into.Ground.AddRange(m.Ground); into.Lines.AddRange(m.Lines); into.Baked.AddRange(m.Baked);
            }
        }

        static void Scan(DefaultFileProvider p, CUE4Parse.UE4.Assets.IPackage pkg, byte set, ConcurrentDictionary<string, Lazy<Shape?>> shapes, MapParts into, int from, int to)
        {
            foreach (var o in ObjectsOf(pkg, c => c == "SplinesActor" || c.StartsWith("BC_TrackAvatar", StringComparison.Ordinal) ||
                         !c.Contains("HLOD", StringComparison.Ordinal) && !c.Contains("Grass", StringComparison.Ordinal) &&
                         (c.EndsWith("StaticMeshComponent", StringComparison.Ordinal) || c.Contains("ISM", StringComparison.Ordinal)), from, to))
            {
                try
                {
                    if (o.ExportType == "SplinesActor")
                    {
                        if (o.TryGetValue(out FPackageIndex line, "CenterSpline") && line.Load() is { } s && ContentReader.Road(s) is { } r) into.Lines.Add(r);
                        continue;
                    }
                    if (o.ExportType.StartsWith("BC_TrackAvatar", StringComparison.Ordinal)) { if (StageLevels.Ground.BakedOf(o) is { } baked) into.Baked.Add(baked); continue; }
                    if (!o.GetOrDefault("bVisible", true) || o.GetOrDefault("bHiddenInGame", false)) continue;
                    // a start/finish gantry: its main beam only (the root, whose mesh may be the blueprint's own), not
                    // the legs its construction script adds
                    var gantry = (o.Outer?.Class?.GetPathName() ?? "").Contains("/Gantries/", StringComparison.OrdinalIgnoreCase);
                    if (gantry && o.TryGetValue(out UObject _, "AttachParent")) continue;
                    if (!o.TryGetValue(out FPackageIndex mi, "StaticMesh") || mi.IsNull)
                    {
                        // the blueprint's default, or its parent blueprint's
                        if (!gantry) continue;
                        var tpl = o.Template?.Load();
                        for (var i = 0; i < 4 && tpl != null && !(tpl.TryGetValue(out mi, "StaticMesh") && !mi.IsNull); i++) tpl = tpl.Template?.Load();
                        if (mi == null || mi.IsNull) continue;
                    }
                    var name = mi.Name;
                    if (gantry && !Gantries().IsMatch(name)) name = "Gantry " + name;
                    if (name.Contains("HLOD", StringComparison.OrdinalIgnoreCase)) continue;
                    var path = mi.ResolvedObject?.GetPathName();
                    if (string.IsNullOrEmpty(path)) continue;
                    var isGround = GroundMesh().IsMatch(name) || path.Contains("GeneratedSplits", StringComparison.OrdinalIgnoreCase);
                    if (!isGround && Small().IsMatch(name)) continue;
                    if (isGround)
                    {
                        // read once, when the ground is painted (a level's terrain is its heaviest meshes)
                        var spots = At(o);
                        if (spots.Count <= 64) into.Ground.Add(new(name, path, spots));
                        continue;
                    }
                    var shape = shapes.GetOrAdd(path, _ => new(() =>
                    {
                        try { return Mesh(p, path)?.RenderData?.Bounds is { } b ? new Shape(b.Origin, b.BoxExtent) : null; } catch (Exception ex) when (ex is not OutOfMemoryException) { return null; }
                    })).Value;
                    if (shape == null) continue;
                    var at = At(o);
                    // a sheet tens of metres wide is ground whatever its name (a mod's converted level)
                    if (Math.Max(shape.Half.X, shape.Half.Y) * Math.Abs(at[0].Scale3D.X) > 4500)
                    {
                        if (at.Count <= 64) into.Ground.Add(new(name, path, at));
                        continue;
                    }
                    foreach (var t in at)
                        if (Make(name, shape, t, set) is { } made) into.Objects.Add(made);
                }
                catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException)) { } // one unreadable object: the others still show
            }
        }

        /// <summary>Where a component's mesh stands in the world: once, or per instance.</summary>
        static List<FTransform> At(UObject o)
        {
            static FTransform Rel(UObject c) => new(c.GetOrDefault<FRotator>("RelativeRotation"), c.GetOrDefault<FVector>("RelativeLocation"), c.GetOrDefault("RelativeScale3D", new FVector(1, 1, 1)));
            var w = Rel(o);
            var c = o;
            for (var i = 0; i < 8 && c.TryGetValue(out UObject parent, "AttachParent") && parent != null; i++) { w = w * Rel(parent); c = parent; }
            return o is UInstancedStaticMeshComponent { PerInstanceSMData: { Length: > 0 } list } ? list.Select(i => i.TransformData * w).ToList() : [w];
        }

        static SceneryObject? Make(string name, Shape shape, FTransform t, byte set)
        {
            var s = t.Scale3D;
            double hx = Math.Abs(shape.Half.X * s.X) / 100, hy = Math.Abs(shape.Half.Y * s.Y) / 100, h = Math.Abs(shape.Half.Z * s.Z) / 50;
            if (name.Contains("collision", StringComparison.OrdinalIgnoreCase)) return null;
            if (Gantries().IsMatch(name) || Bales().IsMatch(name))
            {
                // drawn up to their top: a gantry's beam is metres above its pivot
                var top = Math.Max(0.3, (shape.Centre.Z + shape.Half.Z) * Math.Abs(s.Z) / 100);
                var mid = t.TransformPosition(shape.Centre);
                return new SceneryObject(Gantries().IsMatch(name) ? SceneryKind.Gantry : SceneryKind.Bale, set, false, (float)(mid.X / 100), (float)(mid.Y / 100),
                    (float)Math.Max(hx, 0.15), (float)Math.Max(hy, 0.15), (float)top, (float)(t.Rotation.Rotator().Yaw * Math.PI / 180));
            }
            SceneryKind? kind =
                Conifers().IsMatch(name) ? h > 1.8 ? SceneryKind.Conifer : h > 0.8 ? SceneryKind.Bush : null
                : Bushes().IsMatch(name) ? h > 0.8 ? SceneryKind.Bush : null
                : Trees().IsMatch(name) ? h > 1.8 ? SceneryKind.Tree : h > 0.8 ? SceneryKind.Bush : null
                : Buildings().IsMatch(name) ? hx * hy > 2 && h > 1.5 ? SceneryKind.Building : null
                : Fences().IsMatch(name) ? Math.Max(hx, hy) > 0.4 && h > 0.4 ? SceneryKind.Fence : null
                : Cars().IsMatch(name) ? Math.Max(hx, hy) > 1.2 ? SceneryKind.Car : null
                : h > 2.5 && hx > 2 && hy > 2 ? SceneryKind.Block : null; // big, of a name that says nothing
            if (kind is not { } k) return null;
            var plant = k is SceneryKind.Conifer or SceneryKind.Tree or SceneryKind.Bush;
            var c = plant ? t.Translation : t.TransformPosition(shape.Centre); // a plant stands on its trunk
            if (plant) hx = hy = Math.Max(hx, hy) * 0.8;                        // the box of a crown is wider than it looks
            return new(k, set, false, (float)(c.X / 100), (float)(c.Y / 100), (float)hx, (float)hy, (float)h, (float)(t.Rotation.Rotator().Yaw * Math.PI / 180));
        }

        // --- the ground from above ---

        static void PaintGround(DefaultFileProvider p, Painter painter, IEnumerable<GroundPart> parts, Task<StageLevels.Ground?> bakedTask, List<StageRoad> lines, CancellationToken ct, Action<double> progress)
        {
            // which surface a road mesh has: what the car drives on there (the names can say asphalt on gravel)
            var roads = new List<List<float[]>>();
            var ground = parts.DistinctBy(g => (g.Path, (int)g.At[0].Translation.X, (int)g.At[0].Translation.Y, (int)g.At[0].Translation.Z)).ToList();
            // read side by side a few at a time, painted in their order (the same picture every time)
            var opt = new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Readers };
            for (var from = 0; from < ground.Count; from += Readers * 2)
            {
                ct.ThrowIfCancellationRequested();
                progress(0.8 * from / ground.Count);
                var batch = new List<(List<float[]> Tris, SceneryGround Kind, float Lift)>[Math.Min(Readers * 2, ground.Count - from)];
                Parallel.For(0, batch.Length, opt, k => batch[k] = Triangles(p, painter, ground[from + k]));
                foreach (var mesh in batch)
                    foreach (var (tris, kind, lift) in mesh)
                        if (kind == SceneryGround.Tarmac) roads.Add(tris);
                        else foreach (var q in tris) painter.Triangle(q, kind, lift);
            }
            var baked = bakedTask.Result;
            // the surface under a few spots of each road mesh, all asked at once
            var ask = roads.Select(r => Enumerable.Range(0, Math.Min(24, r.Count)).Select(i => r[(int)((long)i * r.Count / Math.Min(24, r.Count))])
                .Select(q => (X: (q[0] + q[3] + q[6]) / 3, Y: (q[1] + q[4] + q[7]) / 3, Z: (q[2] + q[5] + q[8]) / 3)).ToList()).ToList();
            var said = baked?.At(ask.SelectMany(a => a).ToList());
            static string? Most(IEnumerable<string?>? s) => s?.OfType<string>().GroupBy(x => x).MaxBy(g => g.Count())?.Key;
            var usual = Most(said);
            for (int i = 0, from = 0; i < roads.Count; from += ask[i++].Count)
            {
                var kind = SurfaceKind(Most(said?.Skip(from).Take(ask[i].Count)) ?? usual);
                foreach (var q in roads[i]) painter.Triangle(q, kind, 0.6f);
            }
            progress(0.9);
            // a level whose names don't tell its road (a converted one): the surfaces its baked collision gives
            var on = lines.SelectMany(l => l.Points.Where((_, i) => i % 40 == 0)).Select(q => painter.At(q[0], q[1])).ToList();
            if (baked != null && on.Count(k => k is SceneryGround.Gravel or SceneryGround.Tarmac or SceneryGround.Snow) < on.Count * 0.6)
                foreach (var m in baked.Meshes)
                    for (var i = 0; i + 2 < m.Idx.Length; i += 3)
                    {
                        int a = m.Idx[i] * 3, b = m.Idx[i + 1] * 3, c = m.Idx[i + 2] * 3;
                        painter.Triangle([m.Pos[a], m.Pos[a + 2], m.Pos[a + 1], m.Pos[b], m.Pos[b + 2], m.Pos[b + 1], m.Pos[c], m.Pos[c + 2], m.Pos[c + 1]], SurfaceKind(m.Surface), 0.6f);
                    }
        }

        /// <summary>A ground mesh's triangles in the corridor (metres), by part: its kind and how much it is lifted.</summary>
        static List<(List<float[]> Tris, SceneryGround Kind, float Lift)> Triangles(DefaultFileProvider p, Painter painter, GroundPart f)
        {
            var parts = new List<(List<float[]> Tris, SceneryGround Kind, float Lift)>();
            UStaticMesh? mesh;
            try { mesh = Mesh(p, f.Path); } catch (Exception ex) when (ex is not OutOfMemoryException) { return parts; }
            var lods = mesh?.RenderData?.LODs?.Where(l => l.PositionVertexBuffer != null && l.IndexBuffer is { Length: > 0 }).ToList();
            if (mesh == null || lods is not { Count: > 0 }) return parts;
            SceneryGround KindOf(int material)
            {
                var slot = mesh.StaticMaterials is { } sm && material < sm.Length ? sm[material].MaterialSlotName.Text + " " + sm[material].MaterialInterface?.Name : "";
                if (WaterName().IsMatch(slot) || WaterName().IsMatch(f.Mesh)) return SceneryGround.Water;
                // the slot tells the parts of a mesh apart; one that says nothing takes the mesh's name
                if (SideName().IsMatch(slot)) return SceneryGround.Roadside;
                return RoadName().IsMatch(slot) || RoadName().IsMatch(f.Mesh) && !slot.Contains("terrain", StringComparison.OrdinalIgnoreCase) ? SceneryGround.Tarmac : SceneryGround.Terrain;
            }
            var hasRoad = lods[0].Sections.Any(s => KindOf(s.MaterialIndex) is SceneryGround.Tarmac or SceneryGround.Roadside);
            var lod = hasRoad ? lods[Math.Min(1, lods.Count - 1)] : lods[^1];
            // a backdrop kilometres wide lies under the real ground
            var far = mesh.RenderData!.Bounds is { } b0 && Math.Max(b0.BoxExtent.X, b0.BoxExtent.Y) > 50000;
            var idx = lod.IndexBuffer!;
            foreach (var t in f.At)
            {
                var v = lod.PositionVertexBuffer!.Verts.Select(x => { var w = t.TransformPosition(x); return new FVector(w.X / 100, w.Y / 100, w.Z / 100); }).ToArray();
                foreach (var s in lod.Sections)
                {
                    var kind = KindOf(s.MaterialIndex);
                    var lift = kind == SceneryGround.Roadside ? 0.3f : far && kind != SceneryGround.Water ? -4f : 0;
                    var tris = new List<float[]>();
                    for (long k = s.FirstIndex, end = Math.Min(s.FirstIndex + s.NumTriangles * 3L, idx.Length); k + 2 < end; k += 3)
                    {
                        FVector a = v[(int)idx[(int)k]], b = v[(int)idx[(int)k + 1]], c = v[(int)idx[(int)k + 2]];
                        if (!painter.Wants(a, b, c)) continue;
                        tris.Add([(float)a.X, (float)a.Y, (float)a.Z, (float)b.X, (float)b.Y, (float)b.Z, (float)c.X, (float)c.Y, (float)c.Z]);
                    }
                    if (tris.Count > 0) parts.Add((tris, kind, lift));
                }
            }
            return parts;
        }

        static SceneryGround SurfaceKind(string? surface) => surface switch { "Gravel" => SceneryGround.Gravel, "Snow" => SceneryGround.Snow, _ => SceneryGround.Tarmac };

        /// <summary>Paints triangles from above into the tiles; of two at a spot the higher shows (a road a little lifted,
        /// so the ground's coarser mesh doesn't cut through it).</summary>
        sealed class Painter(HashSet<(int, int)> corridor, HashSet<(int, int)> near)
        {
            const int N = StageScenery.TilePx;
            sealed class Tile
            {
                public readonly byte[] Px = new byte[N * N];
                public readonly Half[] Z = new Half[N * N];
                public Tile() => Array.Fill(Z, Half.NegativeInfinity);
            }
            readonly Dictionary<(int X, int Y), Tile>[] _tiles = [[], []];
            float _z0 = float.NaN;

            /// <summary>Whether a triangle (metres) touches the corridor.</summary>
            public bool Wants(FVector a, FVector b, FVector c)
            {
                var (x0, y0) = Square(Math.Min(a.X, Math.Min(b.X, c.X)), Math.Min(a.Y, Math.Min(b.Y, c.Y)));
                var (x1, y1) = Square(Math.Max(a.X, Math.Max(b.X, c.X)), Math.Max(a.Y, Math.Max(b.Y, c.Y)));
                if ((long)(x1 - x0 + 1) * (y1 - y0 + 1) > corridor.Count) return true;
                for (var x = x0; x <= x1; x++) for (var y = y0; y <= y1; y++) if (corridor.Contains((x, y))) return true;
                return false;
            }

            public SceneryGround At(double x, double y)
            {
                Flush();
                int ix = (int)Math.Floor(x / StageScenery.MPerPx[1]), iy = (int)Math.Floor(y / StageScenery.MPerPx[1]);
                return _tiles[1].TryGetValue((ix >> 8, iy >> 8), out var t) ? (SceneryGround)(t.Px[(iy & 255) * N + (ix & 255)] >> 5) : SceneryGround.None;
            }

            public void Triangle(float[] q, SceneryGround kind, float lift)
            {
                float ux = q[3] - q[0], uy = q[4] - q[1], uz = q[5] - q[2], vx = q[6] - q[0], vy = q[7] - q[1], vz = q[8] - q[2];
                float nx = uy * vz - uz * vy, ny = uz * vx - ux * vz, nz = ux * vy - uy * vx, len = MathF.Sqrt(nx * nx + ny * ny + nz * nz);
                if (len < 1e-9f || Math.Abs(nz) / len < 0.02f) return; // on its edge: nothing from above
                if (nz < 0) len = -len;
                var shade = 0.62 - 0.45 * (nx / len) - 0.5 * (ny / len) + 0.38 * (nz / len); // light from the map's top left
                var px = StageScenery.Pixel(kind, kind == SceneryGround.Water ? 1 : shade);
                if (float.IsNaN(_z0)) _z0 = q[2];
                _queue.Add((q, px, lift));
                if (_queue.Count >= 50000) Flush();
            }

            readonly List<(float[] Q, byte Px, float Lift)> _queue = [];

            /// <summary>Paints the queued triangles: the two finenesses side by side, each in the triangles' order.</summary>
            void Flush()
            {
                if (_queue.Count == 0) return;
                Parallel.For(0, 2, level => { foreach (var (q, px, lift) in _queue) Fill(q, px, lift, level); });
                _queue.Clear();
            }

            void Fill(float[] q, byte px, float lift, int level)
            {
                var s = 1 / StageScenery.MPerPx[level];
                double ax = q[0] * s, ay = q[1] * s, bx = q[3] * s, by = q[4] * s, cx = q[6] * s, cy = q[7] * s;
                var den = (by - cy) * (ax - cx) + (cx - bx) * (ay - cy);
                if (Math.Abs(den) < 1e-9) return;
                int x0 = (int)Math.Ceiling(Math.Min(ax, Math.Min(bx, cx)) - 0.5), x1 = (int)Math.Floor(Math.Max(ax, Math.Max(bx, cx)) - 0.5);
                int y0 = (int)Math.Ceiling(Math.Min(ay, Math.Min(by, cy)) - 0.5), y1 = (int)Math.Floor(Math.Max(ay, Math.Max(by, cy)) - 0.5);
                if (x1 < x0 || y1 < y0) return;
                for (var ty = y0 >> 8; ty <= y1 >> 8; ty++)
                    for (var tx = x0 >> 8; tx <= x1 >> 8; tx++)
                    {
                        if (level == 0 ? !near.Contains((tx, ty)) : !AnyCorridor(tx, ty)) continue;
                        Tile? tile = null;
                        for (var y = Math.Max(y0, ty * N); y <= Math.Min(y1, ty * N + N - 1); y++)
                            for (var x = Math.Max(x0, tx * N); x <= Math.Min(x1, tx * N + N - 1); x++)
                            {
                                double dx = x + 0.5 - cx, dy = y + 0.5 - cy;
                                double u = ((by - cy) * dx + (cx - bx) * dy) / den, v = ((cy - ay) * dx + (ax - cx) * dy) / den;
                                if (u < -1e-6 || v < -1e-6 || u + v > 1.000001) continue;
                                if (level == 1 && !corridor.Contains((x >> 6, y >> 6))) continue;
                                if (tile == null && !_tiles[level].TryGetValue((tx, ty), out tile)) _tiles[level][(tx, ty)] = tile = new Tile();
                                var z = (Half)(u * q[2] + v * q[5] + (1 - u - v) * q[8] + lift - _z0);
                                var at = (y & 255) * N + (x & 255);
                                if (z < tile.Z[at]) continue;
                                tile.Z[at] = z;
                                tile.Px[at] = px;
                            }
                    }
            }

            bool AnyCorridor(int tx, int ty)
            {
                for (var a = 0; a < 4; a++) for (var b = 0; b < 4; b++) if (corridor.Contains((tx * 4 + a, ty * 4 + b))) return true;
                return false;
            }

            public Dictionary<(int X, int Y), byte[]>[] Finish(CancellationToken ct)
            {
                Flush();
                // the overview: the commonest ground of each 4 × 4, a road winning over the rest
                var wide = new Dictionary<(int X, int Y), byte[]>();
                Span<int> count = stackalloc int[8], light = stackalloc int[8];
                foreach (var ((tx, ty), t) in _tiles[1])
                {
                    var k = (tx >> 2, ty >> 2);
                    if (!wide.TryGetValue(k, out var w)) wide[k] = w = new byte[N * N];
                    int ox = (tx & 3) * 64, oy = (ty & 3) * 64;
                    for (var y = 0; y < 64; y++)
                        for (var x = 0; x < 64; x++)
                        {
                            count.Clear(); light.Clear();
                            for (var i = 0; i < 16; i++) { var v = t.Px[(y * 4 + i / 4) * N + x * 4 + i % 4]; count[v >> 5]++; light[v >> 5] += v & 31; }
                            int best = 0, votes = 0;
                            for (var g = 1; g < 7; g++)
                            {
                                var c = g is (int)SceneryGround.Gravel or (int)SceneryGround.Tarmac or (int)SceneryGround.Snow ? count[g] * 4 : count[g];
                                if (c > votes) (best, votes) = (g, c);
                            }
                            if (best > 0) w[(oy + y) * N + ox + x] = (byte)(best << 5 | light[best] / count[best]);
                        }
                }
                Dictionary<(int X, int Y), byte[]> PackAll(IEnumerable<((int X, int Y) At, byte[] Px)> tiles)
                {
                    var d = new ConcurrentDictionary<(int X, int Y), byte[]>();
                    Parallel.ForEach(tiles, new ParallelOptions { CancellationToken = ct, MaxDegreeOfParallelism = Readers }, t => d[t.At] = StageScenery.Pack(t.Px));
                    return new(d);
                }
                return [PackAll(_tiles[0].Select(t => (t.Key, t.Value.Px))), PackAll(_tiles[1].Select(t => (t.Key, t.Value.Px))), PackAll(wide.Select(t => (t.Key, t.Value)))];
            }
        }
    }
}
