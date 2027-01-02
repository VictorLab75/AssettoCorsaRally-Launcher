using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

/// <summary>One road of a stage, from its first point to its last.</summary>
public sealed class StageRoadLine
{
    /// <summary>x (east), y (south: down on the map) and height of each point, in metres, one after the other.</summary>
    public double[] Xyz { get; set; } = [];
    /// <summary>Where x = y = 0 is on the globe; null when the stage's level is the source.</summary>
    public double? Lat0 { get; set; }
    public double? Lon0 { get; set; }
    /// <summary>False: no heights were found, they are all 0.</summary>
    public bool HasHeights { get; set; } = true;
    /// <summary>Average road width in metres, null when unknown.</summary>
    public double? Width { get; set; }
    /// <summary>True: guessed from the kind of road, as maps hardly ever tell the width.</summary>
    public bool WidthIsGuess { get; set; }
    /// <summary>"Tarmac", "Gravel", "Snow" → share of the road (0…1), largest first.</summary>
    public List<SurfaceShare> Surfaces { get; set; } = [];
    /// <summary>Length of each timed sector, when the level tells.</summary>
    public List<double>? SectorsKm { get; set; }

    [JsonIgnore] public int Count => Xyz.Length / 3;
    public (double X, double Y, double Z) At(int i) => (Xyz[3 * i], Xyz[3 * i + 1], Xyz[3 * i + 2]);

    /// <summary>Distance of each point along the road, in metres.</summary>
    public double[] Along()
    {
        var s = new double[Count];
        for (var i = 1; i < s.Length; i++)
        {
            var (a, b) = (At(i - 1), At(i));
            s[i] = s[i - 1] + Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));
        }
        return s;
    }

    const double Earth = 6371008.8 * Math.PI / 180; // metres per degree
    public GeoPoint? Geo(double x, double y) => Lat0 is { } la && Lon0 is { } lo
        ? new GeoPoint(la - y / Earth, lo + x / Earth / Math.Cos(la * Math.PI / 180)) : null;

    /// <summary>The road as a flat map around its middle, with a point at least every 10 m (heights still 0).</summary>
    public static StageRoadLine FromGeo(IReadOnlyList<GeoPoint> line)
    {
        double la = (line.Min(p => p.Lat) + line.Max(p => p.Lat)) / 2, lo = (line.Min(p => p.Lon) + line.Max(p => p.Lon)) / 2;
        var cos = Math.Cos(la * Math.PI / 180);
        var xy = line.Select(p => (X: (p.Lon - lo) * Earth * cos, Y: (la - p.Lat) * Earth)).ToList();
        var all = new List<double>();
        for (var i = 0; i < xy.Count; i++)
        {
            if (i > 0)
            {
                var (a, b) = (xy[i - 1], xy[i]);
                var d = Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y));
                if (d < 0.01) continue;
                var n = (int)Math.Ceiling(d / 10);
                for (var k = 1; k < n; k++) all.AddRange([a.X + (b.X - a.X) * k / n, a.Y + (b.Y - a.Y) * k / n, 0]);
            }
            all.AddRange([xy[i].X, xy[i].Y, 0]);
        }
        return new StageRoadLine { Xyz = all.ToArray(), Lat0 = la, Lon0 = lo, HasHeights = false };
    }

    /// <summary>Puts the ground's heights on the road, evened out over about 80 m: the ground data is coarser than a
    /// road (it sees the hillside, not the cutting the road runs in).</summary>
    public void SetHeights(double[] z)
    {
        var s = Along();
        const double sigma = 40;
        int lo = 0, n = Count;
        for (var i = 0; i < n; i++)
        {
            while (s[i] - s[lo] > 3 * sigma) lo++;
            double sum = 0, w = 0;
            for (var k = lo; k < n && s[k] - s[i] <= 3 * sigma; k++)
            {
                // each point counts for the road around it: points bunch up in bends
                var part = (s[Math.Min(k + 1, n - 1)] - s[Math.Max(k - 1, 0)]) / 2;
                var g = Math.Exp(-(s[k] - s[i]) * (s[k] - s[i]) / (2 * sigma * sigma)) * Math.Max(part, 1e-6);
                (sum, w) = (sum + g * z[k], w + g);
            }
            Xyz[3 * i + 2] = Math.Round(sum / w, 2);
        }
        HasHeights = true;
    }
}

public sealed class SurfaceShare
{
    public string Name { get; set; } = "";
    public double Share { get; set; }
}

/// <summary>A way the stage is driven: a part of one of its roads, in one direction.</summary>
public sealed class StageVariant
{
    /// <summary>Names its pictures' files; stays when the variant is renamed.</summary>
    public string Id { get; set; } = "";
    /// <summary>The short name of DT_TracksVariants ("Name", 25 characters at most in the game) and the full one ("StageName", 31).</summary>
    public string Name { get; set; } = "";
    public string StageName { get; set; } = "";
    public int Road { get; set; }
    /// <summary>Start and finish along the road, in km in the road's own direction; To 0 = its end.</summary>
    public double FromKm { get; set; }
    public double ToKm { get; set; }
    public bool Reverse { get; set; }

    /// <summary>Start and finish as driven, in km along the road; null = at the road's end on that side.</summary>
    public (double? Start, double? Finish) Ends()
    {
        double? a = FromKm > 0 ? FromKm : null, b = ToKm > 0 ? ToKm : null;
        return Reverse ? (b, a) : (a, b);
    }

    /// <summary>Sets one end (null: the road's end); a start beyond the finish means the road is driven the other way.</summary>
    public void SetEnd(bool start, double? km, double length)
    {
        var (s, f) = Ends();
        if (start) s = km; else f = km;
        var back = s is { } x && f is { } y ? x > y
            : s is { } only ? (Reverse ? only > 0.02 : only >= length - 0.02)
            : f is { } last ? (Reverse ? last < length - 0.02 : last <= 0.02) : Reverse;
        double a = (back ? f : s) ?? 0, b = (back ? s : f) ?? length;
        (Reverse, FromKm, ToKm) = (back, a <= 0.02 ? 0 : Math.Round(a, 3), b >= length - 0.02 ? 0 : Math.Round(b, 3));
    }

    public int Sectors { get; set; } = 3;
    /// <summary>The author's choices, "" or 0 until made.</summary>
    public int Difficulty { get; set; }
    public string Weather { get; set; } = "";
    public string TyreWear { get; set; } = "";
    public string Tyres { get; set; } = "";
}

/// <summary>The driven part of a road, in driving order, with what the menu shows about it.</summary>
public sealed record VariantRoute(double[] X, double[] Y, double[] Z, double[] S, bool HasHeights, IReadOnlyList<double> SectorsKm, bool SectorsMeasured, GeoPoint? Start)
{
    public double LengthKm => S[^1] / 1000;
    public double Min => Z.Min();
    public double Max => Z.Max();
}

/// <summary>A mod presentation: what was entered and found for a stage or a car. Its pictures sit next to it.</summary>
public sealed class PresentationProject
{
    public string Name { get; set; } = "";
    public bool IsCar { get; set; }
    /// <summary>The link or points the road came from ("" for a stage mod or a file), and where it was read ("Mapy").</summary>
    public string RoadInput { get; set; } = "";
    public string RoadSource { get; set; } = "";
    public List<StageRoadLine> Roads { get; set; } = [];
    /// <summary>Roads met, longest first.</summary>
    public List<string> RoadNames { get; set; } = [];
    public string From { get; set; } = "";
    public string To { get; set; } = "";
    public string Region { get; set; } = "";
    public string Country { get; set; } = "";
    /// <summary>Of the level, when a stage mod is the source.</summary>
    public double? Latitude { get; set; }
    public double? Longitude { get; set; }
    /// <summary>Typed by the author where it couldn't be read.</summary>
    public double? RoadWidth { get; set; }
    public string Surface { get; set; } = "";
    public List<StageVariant> Variants { get; set; } = [];
    public string Description { get; set; } = "";
    /// <summary>The rally's name as written on the wide sticker ("" = the project's name).</summary>
    public string StickerText { get; set; } = "";
    /// <summary>The pictures the launcher made itself, and when (file time): they may be made again without a copy kept.</summary>
    public Dictionary<string, long> Made { get; set; } = [];
    /// <summary>What one sees along the road, picked by the author from <see cref="StageText.Scenes"/>.</summary>
    public List<string> Landscape { get; set; } = [];

    /// <summary>The rally plate the launcher draws; null until the author tried one.</summary>
    public PlateSettings? Plate { get; set; }

    [JsonIgnore] public string Dir { get; set; } = "";
    [JsonIgnore] public bool FromMap => Roads.Count > 0 && Roads[0].Lat0 != null;

    /// <summary>The surfaces of a variant's road: the author's pick, else what was read.</summary>
    public IReadOnlyList<SurfaceShare> SurfacesOf(StageVariant v) =>
        Surface != "" ? [new SurfaceShare { Name = Surface, Share = 1 }] : v.Road < Roads.Count ? Roads[v.Road].Surfaces : [];

    public double? WidthOf(StageVariant v) => RoadWidth ?? (v.Road < Roads.Count ? Roads[v.Road].Width : null);
    /// <summary>The width is the launcher's guess from the kind of road, not a measure.</summary>
    public bool WidthIsGuess(StageVariant v) => RoadWidth == null && v.Road < Roads.Count && Roads[v.Road].WidthIsGuess;

    public VariantRoute? Route(StageVariant v)
    {
        if (v.Road < 0 || v.Road >= Roads.Count || Roads[v.Road].Count < 2) return null;
        var road = Roads[v.Road];
        var s = road.Along();
        double a = Math.Clamp(v.FromKm * 1000, 0, s[^1]), b = v.ToKm <= 0 ? s[^1] : Math.Clamp(v.ToKm * 1000, 0, s[^1]);
        if (b - a < 10) return null;
        (double X, double Y, double Z) At(double d)
        {
            var i = Array.BinarySearch(s, d);
            if (i < 0) i = ~i;
            if (i <= 0) return road.At(0);
            if (i >= s.Length) return road.At(s.Length - 1);
            var (p, q) = (road.At(i - 1), road.At(i));
            var t = s[i] > s[i - 1] ? (d - s[i - 1]) / (s[i] - s[i - 1]) : 1;
            return (p.X + (q.X - p.X) * t, p.Y + (q.Y - p.Y) * t, p.Z + (q.Z - p.Z) * t);
        }
        var pts = new List<(double X, double Y, double Z, double S)>();
        void Add((double X, double Y, double Z) p, double d) => pts.Add((p.X, p.Y, p.Z, d - a));
        Add(At(a), a);
        for (var i = 0; i < s.Length; i++) if (s[i] > a + 0.01 && s[i] < b - 0.01) Add(road.At(i), s[i]);
        Add(At(b), b);
        var whole = a == 0 && b == s[^1];
        var measured = whole && road.SectorsKm is { Count: > 0 };
        var n = Math.Clamp(v.Sectors, 1, 9);
        var sectors = measured ? road.SectorsKm!.ToList() : Enumerable.Repeat((b - a) / 1000 / n, n).ToList();
        if (v.Reverse)
        {
            pts.Reverse();
            pts = pts.Select(p => p with { S = b - a - p.S }).ToList();
            sectors.Reverse();
        }
        return new VariantRoute(pts.Select(p => p.X).ToArray(), pts.Select(p => p.Y).ToArray(), pts.Select(p => p.Z).ToArray(), pts.Select(p => p.S).ToArray(),
            road.HasHeights, sectors, measured, road.Geo(pts[0].X, pts[0].Y) ?? (Latitude is { } la && Longitude is { } lo ? new GeoPoint(la, lo) : null));
    }

    /// <summary>A name with letters and digits only, for files and the game's rows ("Col de Turini" → "ColDeTurini").</summary>
    public static string Token(string s)
    {
        var flat = string.Concat(s.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark));
        return string.Concat(flat.Split(flat.Where(c => !char.IsAsciiLetterOrDigit(c)).Distinct().ToArray(), StringSplitOptions.RemoveEmptyEntries)
            .Select(w => char.ToUpperInvariant(w[0]) + w[1..]));
    }

    /// <summary>The stem of the project's file names: from its folder, which never changes.</summary>
    [JsonIgnore] public string Stem => Token(Path.GetFileName(Dir)) is { Length: > 0 } t ? t : "Stage";

    /// <summary>A new variant like one that exists, with an id of its own.</summary>
    public StageVariant AddVariant(StageVariant? like)
    {
        var n = Variants.Count + 1;
        while (Variants.Any(v => v.Id == "Variant" + n)) n++;
        var v = new StageVariant { Id = "Variant" + n, Name = "Variant " + n, StageName = Name + " - Variant " + n };
        if (like != null) (v.Road, v.Sectors, v.Weather, v.TyreWear, v.Tyres, v.Difficulty) = (like.Road, like.Sectors, like.Weather, like.TyreWear, like.Tyres, like.Difficulty);
        Variants.Add(v);
        return v;
    }

    /// <summary>Puts the measured routes of a stage mod in the project: one road and one variant each, in their order. What the
    /// author chose stays: a variant is known again by its id, else by where it starts, passes and finishes. One that is
    /// none of the routes is kept after them.</summary>
    /// <param name="names">what sets each route apart ("Cut 1 Forward"; "" for an only one).</param>
    public void TakeRoutes(List<StageRoadLine> roads, IReadOnlyList<string> names, string stage)
    {
        var left = Variants.ToList();
        var were = left.ToDictionary(v => v, v => Trace(Roads, Route(v)));
        var found = new StageVariant?[roads.Count];
        string Title(int i) => names[i].Length > 0 ? names[i] : "Full";
        for (var i = 0; i < found.Length; i++)
            if (left.FirstOrDefault(v => v.Id == Token(Title(i))) is { } same) { found[i] = same; left.Remove(same); }

        Roads = roads;
        var are = roads.Select((_, i) => Trace(roads, Route(new StageVariant { Road = i }))).ToList();
        var near = from v in left.ToList()
                   from i in Enumerable.Range(0, found.Length)
                   where found[i] == null
                   let far = Apart(were[v], are[i])
                   where far < StageDrawing.MapSize / 8.0
                   orderby far
                   select (v, i);
        foreach (var (v, i) in near.ToList())
            if (found[i] == null && left.Remove(v)) found[i] = v;

        var all = new List<StageVariant>();
        for (var i = 0; i < found.Length; i++)
        {
            var v = found[i];
            if (v == null)
            {
                // the id names the variant's pictures: never one that is in use
                var id = Token(Title(i)) is { Length: > 0 } t ? t : "Route";
                var free = id;
                for (var n = 2; all.Concat(left).Concat(found.OfType<StageVariant>()).Any(o => o.Id == free); n++) free = id + n;
                v = new StageVariant { Id = free, Name = Title(i), StageName = names[i].Length > 0 ? $"{stage} - {names[i]}" : stage };
            }
            (v.Road, v.FromKm, v.ToKm, v.Reverse) = (i, 0, 0, false); // each route is drawn the way it is driven
            all.Add(v);
        }
        foreach (var v in left)
        {
            if (v.Road < 0 || v.Road >= roads.Count) v.Road = 0;
            var max = Math.Round(roads[v.Road].Along()[^1] / 1000, 3);
            if (v.FromKm >= max) v.FromKm = 0;
            if (v.ToKm > max) v.ToKm = 0;
            all.Add(v);
        }
        Variants = all; // in one go: the page may be looking at the list
    }

    /// <summary>Five points of a route on its stage's map (800 pixels wide, north up), start to finish: a road read from a map
    /// and the same one read from a level have other zero points, but look alike there.</summary>
    static List<(double X, double Y)>? Trace(List<StageRoadLine> roads, VariantRoute? r)
    {
        if (r == null) return null;
        var f = StageDrawing.Frame(roads);
        return Enumerable.Range(0, 5).Select(k =>
        {
            var i = Array.BinarySearch(r.S, r.S[^1] * k / 4);
            i = Math.Min(i < 0 ? ~i : i, r.S.Length - 1);
            return (r.X[i] * f.K + f.X, r.Y[i] * f.K + f.Y);
        }).ToList();
    }

    /// <summary>The farthest two traces are from each other: the same road driven the other way is far from itself.</summary>
    static double Apart(List<(double X, double Y)>? a, List<(double X, double Y)>? b) => a == null || b == null ? double.MaxValue
        : a.Zip(b, (p, q) => Math.Sqrt((p.X - q.X) * (p.X - q.X) + (p.Y - q.Y) * (p.Y - q.Y))).Max();

    /// <summary>The menu photos the stage needs: file name (no extension), size, what it is.</summary>
    public List<(string File, int W, int H, string What)> Photos() =>
        Variants.Select(v => ($"T_{Stem}_{v.Id}", 1720, 448, "banner of the variant " + v.Name))
            .Concat([($"T_{Stem}_Background", 1325, 922, "background of the stage"), ($"T_{Stem}_Location", 406, 737, "portrait of the location (only for a new location)"),
                ($"T_{Stem}_Loading", 7680, 2160, "loading screen")]).ToList();

    /// <summary>shots.txt of the photo mod, for this stage.</summary>
    public string ShotsFile() => "# written by the ACR Launcher (Mod presentation): name | width x height | note shown on screen\n" +
        string.Concat(Photos().Select(p => $"{p.File} | {p.W} x {p.H} | {string.Concat(p.What.Where(c => c is not ('|' or '\n' or '\r')))}\n"));

    // --- on disk: Documents\ACR Launcher\Mod presentations\<name>\project.json ---

    public const string FileName = "project.json";
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ACR Launcher", "Mod presentations");

    public static List<PresentationProject> All(string root)
    {
        if (!Directory.Exists(root)) return [];
        return Directory.EnumerateDirectories(root).Select(Load).OfType<PresentationProject>().OrderBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static PresentationProject? Load(string dir)
    {
        var f = Path.Combine(dir, FileName);
        if (!File.Exists(f)) return null;
        try
        {
            var p = JsonSerializer.Deserialize(File.ReadAllText(f), PresentationJson.Default.PresentationProject);
            if (p != null) p.Dir = dir;
            return p;
        }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>A new project in a folder of its own (a number is added when the name is taken).</summary>
    public static PresentationProject Create(string root, string name, bool car)
    {
        name = name.Trim();
        var safe = string.Concat(name.Select(c => FileNames.Invalid.Contains(c) ? '_' : c)).Trim(' ', '.');
        if (safe.Length == 0) safe = car ? "Car" : "Stage";
        if (safe.Length > 60) safe = safe[..60].Trim(' ', '.');
        var dir = Path.Combine(root, safe);
        for (var i = 2; Directory.Exists(dir) || File.Exists(dir); i++) dir = Path.Combine(root, $"{safe} {i}");
        Directory.CreateDirectory(dir);
        var p = new PresentationProject { Name = name.Length > 0 ? name : safe, IsCar = car, Dir = dir };
        p.Save();
        return p;
    }

    public void Save()
    {
        Directory.CreateDirectory(Dir);
        var f = Path.Combine(Dir, FileName);
        File.WriteAllText(f + ".tmp", JsonSerializer.Serialize(this, PresentationJson.Default.PresentationProject));
        File.Move(f + ".tmp", f, overwrite: true);
    }

    // --- texts ---

    /// <summary>What the game's own rally texts measure (characters).</summary>
    public const int MinDescription = 165, MaxDescription = 207;
    public const int MaxName = 25, MaxStageName = 31;

    static string F(FormattableString s) => FormattableString.Invariant(s);

    internal StageVariant? Longest => Variants.Select(v => (v, r: Route(v))).Where(x => x.r != null).OrderByDescending(x => x.r!.LengthKm).Select(x => x.v).FirstOrDefault();

    /// <summary>A menu text in the manner of the game's own, from what is known of the stage ("" without a road).
    /// Each number gives another wording.</summary>
    public string Draft(int turn = 0) => Longest is { } v && Route(v) is { } r ? StageText.Write(this, v, r, turn) : "";

    /// <summary>The data sheet: every value with the table field it goes in.</summary>
    public string DataSheet()
    {
        var sb = new StringBuilder();
        void L(string s = "") => sb.Append(s).Append('\n');
        static string Or(string? s) => string.IsNullOrEmpty(s) ? "(to choose)" : s;
        L("# " + Name); L();
        L("Made with the ACR Launcher. The road was read from: " + (RoadSource != "" ? RoadSource : "(nothing yet)") + "."); L();
        L("## Location: `DT_TracksLocations` (only for a new one)"); L();
        L("| Field | Value |"); L("|---|---|");
        L("| `Country` | " + Or(Country) + " |");
        L("| `HistoryAndTrivia` | " + Or(Description.ReplaceLineEndings(" ")) + " |");
        var diffs = Variants.Where(v => v.Difficulty > 0).Select(v => v.Difficulty).ToList();
        var avg = diffs.Count == 0 ? 0 : (int)Math.Round(diffs.Average(), MidpointRounding.AwayFromZero);
        L("| `DifficultyLevelData.Value` | " + (avg == 0 ? "(to choose)" : avg + " (average of the variants)") + " |");
        L("| `DifficultyLevelData.Range` | " + (avg == 0 ? "(to choose)" : avg <= 3 ? "Easy" : avg <= 7 ? "Medium" : "Hard") + " |"); L();
        foreach (var v in Variants)
        {
            L($"## {Or(v.StageName != "" ? v.StageName : v.Name)}: `DT_TracksVariants`"); L();
            L("| Field | Value |"); L("|---|---|");
            L("| `Name` | " + Or(v.Name) + " |");
            L("| `StageName` | " + Or(v.StageName) + " |");
            if (Route(v) is { } r)
            {
                L(F($"| `Length` (km) | {r.LengthKm:0.0} |"));
                if (r.HasHeights)
                {
                    L(F($"| `Elevation` X / Y (m) | {r.Min:0} / {r.Max:0} |"));
                    L(F($"| `ElevationAtStart` (m) | {r.Z[0]:0.0} |"));
                }
                L("| `Sectors[].Length` (km) | " + string.Join(" / ", r.SectorsKm.Select(k => k.ToString("0.0", CultureInfo.InvariantCulture))) +
                  (r.SectorsMeasured ? "" : " (the length split evenly: use the sectors of your level)") + " |");
                if (r.Start is { } g)
                    L(F($"| `StartLocation` Latitude / Longitude | {Math.Round(g.Lat * 360000):0} / {Math.Round(g.Lon * 360000):0} ({g.Lat:0.00000}, {g.Lon:0.00000} x 360,000) |"));
            }
            L("| `AverageRoadWidness` (m) | " + (WidthOf(v) is { } w ? w.ToString("0.0", CultureInfo.InvariantCulture) + (WidthIsGuess(v) ? " (a guess from the kind of road: measure your level)" : "") : "(to measure)") + " |");
            var sf = SurfacesOf(v);
            L("| `SurfaceTypes` (percent) | " + (sf.Count == 0 ? "(to choose)" : string.Join(", ", sf.Select(s => F($"{s.Name} {s.Share * 100:0}")))) + " |");
            L("| `CarSetupDefaultSurfaceType`, `Sectors[].SurfaceType` | " + Or(sf.FirstOrDefault()?.Name) + " |");
            L("| `DegradationLevel` (tyre wear) | " + Or(v.TyreWear) + " |");
            L("| `TireCompounds` | " + Or(v.Tyres) + " |");
            L("| `DifficultyLevel` | " + (v.Difficulty > 0 ? v.Difficulty.ToString(CultureInfo.InvariantCulture) : "(to choose)") + " |");
            L("| `WeatherConfig` | " + Or(v.Weather) + " |"); L();
        }
        if (RoadNames.Count > 0) { L("Roads: " + string.Join(", ", RoadNames)); L(); }
        if (FromMap)
        {
            L("Length, heights and surface come from map data of the real road: measure your level again before you release it.");
            L();
            L(MapServices.Credit);
        }
        return sb.ToString();
    }

    /// <summary>The question for an AI assistant, with everything known about the stage.</summary>
    public string Prompt() =>
        $"""
        You write the menu text of a rally stage mod for Assetto Corsa Rally. The data sheet is below. Use only facts from the
        sheet and from what I tell you. If you need something that is not there, ask me; do not invent history, places, corners
        or numbers.

        Write it like a game menu introduces a rally: one or two flowing sentences in English, {MinDescription} to {MaxDescription} characters
        with spaces (the length of the game's own texts). Open with the rally's name and what sets it apart, go on with the
        surface and the landscape, and close with what it demands of the driver. Give the character of the road, not a list
        of figures: at most one number. No emoji, no sponsor or championship names. Give 3 versions with the character
        count of each.

        What you see and what makes it hard (I correct and complete this):
        - Landscape: {(Landscape.Count > 0 ? string.Join(", ", Landscape) : "[forest, fields, villages, mountains, lakes]")}
        - Road: {(Longest is { } v && Route(v) is { } r ? string.Join(", ", StageText.Road(r)) : "[fast or twisty, crests, jumps, hairpins]")} [crests, jumps, narrow passages]

        {DataSheet()}
        """;

    // --- the choices the game knows ---

    public static readonly string[] Surfaces = ["Tarmac", "Gravel", "Snow"];
    public static readonly string[] WeatherNames = ["Alsace", "MonteCarlo", "Wales", "Livigno", "Greece", "Sweden"];
    public static readonly string[] WearLevels = ["Low", "Medium", "High"];
    public static readonly string[] TyreChoices = ["GravelOnly", "TarmacOnly", "TarmacSnow", "FullSnow", "All"];
}

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(PresentationProject))]
internal partial class PresentationJson : JsonSerializerContext;

/// <summary>Reads a road for a project: link, file or typed points, then its surface, heights and places.</summary>
public static class RoadFinder
{
    /// <summary>What the link, file or text holds; short links and My Maps are fetched.</summary>
    public static async Task<MapRoad> OpenAsync(MapServices maps, string input, CancellationToken ct)
    {
        var text = MapLinks.Clean(input);
        if (MapLinks.MyMapsKml(text) is { } kml) return MapLinks.ReadFile(await maps.MyMapsAsync(kml, ct), ".kml") with { Source = "Google My Maps" };
        if (MapLinks.IsShort(text))
        {
            text = await maps.FollowAsync(text, ct);
            if (MapLinks.MyMapsKml(text) is { } shared) return MapLinks.ReadFile(await maps.MyMapsAsync(shared, ct), ".kml") with { Source = "Google My Maps" };
        }
        return MapLinks.Read(text);
    }

    public const double MaxKm = 150;

    /// <summary>Fills the project's road. Returns what couldn't be found (for the status line).</summary>
    /// <param name="line">the line to take when the source draws several.</param>
    public static async Task<List<string>> FillAsync(PresentationProject p, MapServices maps, MapRoad road, int line, Action<string> say, CancellationToken ct)
    {
        var notes = new List<string>();
        List<GeoPoint> geo;
        var byCar = true;
        if (road.IsDrawn) geo = road.Lines[Math.Clamp(line, 0, road.Lines.Count - 1)].Points.ToList();
        else
        {
            var stops = new List<GeoPoint>();
            foreach (var s in road.Stops)
            {
                if (s.At is { } at) { stops.Add(at); continue; }
                say(L.F("Looking up {0}…", s.Name));
                stops.Add(await maps.FindAsync(s.Name, ct) ?? throw new MapLinkException(L.F("The place \"{0}\" wasn't found. Use its coordinates instead.", s.Name)));
            }
            say(L.T("Finding the road…"));
            (geo, byCar) = await maps.RouteAsync(stops, ct);
            if (!byCar) notes.Add(L.T("part of this road is closed to cars on the map, so footpaths were allowed: check the line"));
        }
        var found = StageRoadLine.FromGeo(geo);
        if (found.Count < 2) throw new MapLinkException(L.T("No road was found in this file."));
        if (found.Along()[^1] > MaxKm * 1000) throw new MapLinkException(L.F("This road is longer than {0} km: that is no rally stage. Check the start and the finish.", MaxKm));

        // a file's line may have a point every metre: the road under it is asked for with fewer
        say(L.T("Reading the surface…"));
        List<RoadEdge> edges = [];
        try { edges = await maps.EdgesAsync(road.IsDrawn ? Thin(geo) : geo, byCar, ct); } catch (Exception e) when (NoAnswer(e, ct)) { }
        var km = edges.Select(e => (Surface: MapServices.GameSurface(e.Surface), e.Km)).Where(e => e.Surface != "").GroupBy(e => e.Surface)
            .Select(g => (Name: g.Key, Km: g.Sum(e => e.Km))).OrderByDescending(x => x.Km).ToList();
        var all = km.Sum(x => x.Km);
        if (all > 0) found.Surfaces = km.Select(x => new SurfaceShare { Name = x.Name, Share = Math.Round(x.Km / all, 3) }).Where(s => s.Share >= 0.01).ToList();
        else notes.Add(L.T("the surface wasn't found: choose it below"));
        if (GuessWidth(edges) is { } wide) (found.Width, found.WidthIsGuess) = (wide, true);

        say(L.T("Reading the heights…"));
        try
        {
            var points = Enumerable.Range(0, found.Count).Select(i => found.Geo(found.Xyz[3 * i], found.Xyz[3 * i + 1])!.Value).ToList();
            if (await maps.HeightsAsync(points, ct) is { } z) found.SetHeights(z);
        }
        catch (Exception e) when (NoAnswer(e, ct) || e is InvalidDataException) { }
        if (!found.HasHeights) notes.Add(L.T("the heights weren't found: there is no elevation graph"));

        say(L.T("Reading the places…"));
        PlaceInfo? from = null, to = null;
        try { from = await maps.PlaceAsync(geo[0], ct); to = await maps.PlaceAsync(geo[^1], ct); }
        catch (Exception e) when (NoAnswer(e, ct)) { notes.Add(L.T("the place names weren't found")); }

        // all read: now, and only now, the project's old road goes
        p.Roads = [found];
        p.RoadSource = road.Source;
        p.RoadNames = edges.Where(e => e.Name != "").GroupBy(e => e.Name).OrderByDescending(g => g.Sum(e => e.Km)).Take(4).Select(g => g.Key).ToList();
        // places that weren't found leave what is there: the author may have typed them
        if (from != null) (p.From, p.Region, p.Country) = (from.Place, from.Region, from.Country);
        if (to != null) p.To = to.Place;
        (p.Latitude, p.Longitude) = (null, null);
        var max = Math.Round(found.Along()[^1] / 1000, 3);
        if (p.Variants.Count == 0)
        {
            var names = p.From != "" && p.To != "" && p.From != p.To ? (p.From, p.To) : ("Forward", "Reverse");
            p.Variants.Add(new StageVariant { Id = "Forward", Name = names.Item1, StageName = names.Item1 == "Forward" ? p.Name + " - Forward" : $"{p.From} - {p.To}" });
            p.Variants.Add(new StageVariant { Id = "Reverse", Name = names.Item2, StageName = names.Item1 == "Forward" ? p.Name + " - Reverse" : $"{p.To} - {p.From}", Reverse = true });
        }
        else // the variants made before are kept where they fit the new road
            foreach (var v in p.Variants)
            {
                v.Road = 0;
                if (v.FromKm >= max) v.FromKm = 0;
                if (v.ToKm > max) v.ToKm = 0;
            }
        return notes;
    }

    /// <summary>A server that refuses, can't be reached, answers nonsense or stays silent until the time is up (which looks
    /// like a stop, but nobody pressed Stop): what it would have told is left out, the road is kept.</summary>
    static bool NoAnswer(Exception e, CancellationToken ct) =>
        e is HttpRequestException or JsonException || e is OperationCanceledException && !ct.IsCancellationRequested;

    /// <summary>What all the game's own stages have, until the author chooses: medium tyre wear, and the tyres of the surface.</summary>
    public static void Usual(StageVariant v, string? surface)
    {
        if (v.TyreWear == "") v.TyreWear = "Medium";
        if (v.Tyres == "") v.Tyres = surface switch { "Tarmac" => "TarmacSnow", "Gravel" => "GravelOnly", "Snow" => "FullSnow", _ => "" };
    }

    /// <summary>Usual widths of Europe's country roads by their class on the map. The game's own stages, all on real
    /// roads, go from 4.3 m (a forest road) to 8 m.</summary>
    static double? GuessWidth(List<RoadEdge> edges)
    {
        static double Of(string c) => c switch
        {
            "motorway" or "trunk" or "primary" => 7.5, "secondary" => 6.5, "tertiary" => 5.5, "unclassified" or "residential" => 4.5, "service_other" => 4, _ => 0,
        };
        var known = edges.Where(e => Of(e.Class) > 0).ToList();
        var km = known.Sum(e => e.Km);
        return km > 0 ? Math.Round(known.Sum(e => e.Km * Of(e.Class)) / km, 1) : null;
    }

    static List<GeoPoint> Thin(List<GeoPoint> line)
    {
        var step = Math.Max(1, line.Count / 4000);
        return line.Where((_, i) => i % step == 0 || i == line.Count - 1).ToList();
    }
}

/// <summary>The stock look of the menu's maps and height graphs, as numbers: where each line and mark goes.</summary>
public static class StageDrawing
{
    public const int MapSize = 800, GraphWidth = 306, GraphHeight = 142;
    public const double RoadPx = 8.5, ProfilePx = 4.5;
    const double Margin = 16; // room for the start and finish discs

    /// <summary>From metres to the map's pixels: one frame for all the roads of a stage.</summary>
    public static (double K, double X, double Y) Frame(IEnumerable<StageRoadLine> roads)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        foreach (var r in roads)
            for (var i = 0; i < r.Count; i++)
            {
                var p = r.At(i);
                (x0, x1, y0, y1) = (Math.Min(x0, p.X), Math.Max(x1, p.X), Math.Min(y0, p.Y), Math.Max(y1, p.Y));
            }
        var k = (MapSize - 2 * Margin) / Math.Max(Math.Max(x1 - x0, y1 - y0), 1e-6);
        return (k, MapSize / 2.0 - (x0 + x1) / 2 * k, MapSize / 2.0 - (y0 + y1) / 2 * k);
    }

    /// <summary>How far from the start the road says where it is going, for the arrow: a road may leave its start the wrong way.</summary>
    public const double Heading = 1000;

    /// <summary>The point the arrow aims at: the middle of the road's first kilometre (of its first quarter, on a short one).</summary>
    public static (double X, double Y) Ahead(IReadOnlyList<(double X, double Y)> part, IReadOnlyList<double> s, double far = Heading)
    {
        var d = Math.Min(far, s[^1] / 4);
        double x = 0, y = 0, w = 0;
        for (var i = 1; i < part.Count && (i == 1 || s[i - 1] < d); i++)
        {
            var l = Math.Max(s[i] - s[i - 1], 1e-6);
            (x, y, w) = (x + l * (part[i].X + part[i - 1].X) / 2, y + l * (part[i].Y + part[i - 1].Y) / 2, w + l);
        }
        return (x / w, y / w);
    }

    /// <summary>The point of a road nearest to a place on the map (pixels): how far along it is, in km, and where.</summary>
    public static (double Km, double X, double Y) Nearest(StageRoadLine road, (double K, double X, double Y) f, double x, double y)
    {
        var s = road.Along();
        var best = (D: double.MaxValue, Km: 0.0, X: 0.0, Y: 0.0);
        for (var i = 1; i < road.Count; i++)
        {
            var (a, b) = (road.At(i - 1), road.At(i));
            double ax = a.X * f.K + f.X, ay = a.Y * f.K + f.Y, dx = (b.X - a.X) * f.K, dy = (b.Y - a.Y) * f.K;
            var t = Math.Clamp(((x - ax) * dx + (y - ay) * dy) / Math.Max(dx * dx + dy * dy, 1e-12), 0, 1);
            double px = ax + t * dx, py = ay + t * dy, d = (px - x) * (px - x) + (py - y) * (py - y);
            if (d < best.D) best = (d, (s[i - 1] + t * (s[i] - s[i - 1])) / 1000, px, py);
        }
        return (best.Km, best.X, best.Y);
    }

    public sealed record Marks((double X, double Y) Start, (double X, double Y) Finish, (double X, double Y) Arrow, double ArrowAngle, (double X, double Y) Flag);

    /// <summary>Start, finish, arrow and flag; arrow and flag keep clear of the roads.</summary>
    public static Marks MarksOf(IReadOnlyList<(double X, double Y)> part, IReadOnlyList<(double X, double Y)> near, (double X, double Y) ahead)
    {
        bool Clear((double X, double Y) c, double need) => c.X >= need && c.Y >= need && c.X <= MapSize - need && c.Y <= MapSize - need
            && near.All(p => (p.X - c.X) * (p.X - c.X) + (p.Y - c.Y) * (p.Y - c.Y) >= need * need);
        var (st, fi) = (part[0], part[^1]);
        double ux = ahead.X - st.X, uy = ahead.Y - st.Y, n = Math.Max(Math.Sqrt(ux * ux + uy * uy), 1e-9);
        (ux, uy) = (ux / n, uy / n);
        // beside the start; then, for a start at the map's edge, a little further on or back
        var arrow = new[] { (36.0, 0.0), (-36, 0), (36, 30), (-36, 30), (36, -30), (-36, -30), (45, 60), (-45, 60), (0, -40) }
            .Select(o => (X: st.X + uy * o.Item1 + ux * o.Item2, Y: st.Y - ux * o.Item1 + uy * o.Item2)).ToList();
        (double X, double Y) Inside((double X, double Y) c) => (Math.Clamp(c.X, 24, MapSize - 24), Math.Clamp(c.Y, 24, MapSize - 24));
        var flags = new[] { (25.0, 33.0), (-25, 33), (25, -33), (-25, -33), (45, 0), (-45, 0) }.Select(o => (X: fi.X + o.Item1, Y: fi.Y + o.Item2)).ToList();
        return new Marks(st, fi, arrow.Where(c => Clear(c, 20)).DefaultIfEmpty(Inside(arrow[0])).First(), Math.Atan2(uy, ux),
            flags.Where(c => Clear(c, 22)).DefaultIfEmpty(Inside(flags[0])).First());
    }

    /// <summary>The height graph's line: evened out, then a few straight pieces like the game's own, between y 47 and 112.</summary>
    public static List<(double X, double Y)> Profile(VariantRoute r)
    {
        const int n = 1500;
        const double w = GraphWidth, sig = 3.0 * n / GraphWidth;
        var z = new double[n];
        for (int i = 0, k = 1; i < n; i++)
        {
            var d = r.S[^1] * i / (n - 1);
            while (k < r.S.Length - 1 && r.S[k] < d) k++;
            var t = r.S[k] > r.S[k - 1] ? Math.Clamp((d - r.S[k - 1]) / (r.S[k] - r.S[k - 1]), 0, 1) : 0;
            z[i] = r.Z[k - 1] + (r.Z[k] - r.Z[k - 1]) * t;
        }
        var half = (int)(4 * sig);
        var even = new double[n];
        for (var i = 0; i < n; i++)
        {
            double sum = 0, ws = 0;
            for (var k = -half; k <= half; k++)
            {
                var g = Math.Exp(-0.5 * (k / sig) * (k / sig));
                (sum, ws) = (sum + g * z[Math.Clamp(i + k, 0, n - 1)], ws + g);
            }
            even[i] = sum / ws;
        }
        double lo = even.Min(), hi = even.Max();
        var flat = r.Max - r.Min < 0.5;
        var pts = even.Select((v, i) => (X: i * w / (n - 1), Y: flat ? 79.5 : 112 - (v - lo) / (hi - lo) * 65)).ToList();
        return Simplify(pts, 3);
    }

    internal static List<(double X, double Y)> Simplify(List<(double X, double Y)> p, double eps)
    {
        var keep = new bool[p.Count];
        keep[0] = keep[^1] = true;
        var todo = new Stack<(int, int)>([(0, p.Count - 1)]);
        while (todo.TryPop(out var t))
        {
            var (a, b) = t;
            double vx = p[b].X - p[a].X, vy = p[b].Y - p[a].Y, len = Math.Max(Math.Sqrt(vx * vx + vy * vy), 1e-9), far = eps;
            var at = -1;
            for (var i = a + 1; i < b; i++)
            {
                var d = Math.Abs(vx * (p[i].Y - p[a].Y) - vy * (p[i].X - p[a].X)) / len;
                if (d > far) (far, at) = (d, i);
            }
            if (at < 0) continue;
            keep[at] = true;
            todo.Push((a, at)); todo.Push((at, b));
        }
        return p.Where((_, i) => keep[i]).ToList();
    }
}
