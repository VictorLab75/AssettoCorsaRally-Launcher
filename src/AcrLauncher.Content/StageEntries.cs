using System.Text.RegularExpressions;
using AcrLauncher.Core;
using Newtonsoft.Json.Linq;

namespace AcrLauncher.Content;

/// <summary>
/// Menu entries for stages whose mod ships none: the rows the game's tables need to list them, added by the table merge
/// (<see cref="TableMerge"/>). What a row says comes from the level (<see cref="StageLevels"/>: routes, length, sectors,
/// heights, road width, surface, place) and its name from the mod's folder. What the level doesn't say is left neutral:
/// the game's blank picture for the map and height profile, its default background, no country, difficulty 0. What the
/// game can't do without (tyres offered, weather, tyre wear) is the game's own stage's on the same surface, the one
/// closest in latitude. They all go in one rally of their own, "Mod stages", except stages imported from WRC Generations
/// (levels named "Wrcg" + country code + stage, "WrcgTkSS2"): those go in a rally per country ("Turkey (WRC Generations)",
/// with the country's flag), named from the level when their folder doesn't name them, and take the logo and background
/// of the game's own rally of the same event where it has one (Monte Carlo, Wales, Greece, Sweden).
/// </summary>
internal sealed class StageEntries
{
    const string Db = "acr/Content/Data/Database/Main/", Sel = Db + "TrackSelection/";
    public const string LevelsTable = Db + "Common/DT_Levels", TracksTable = Sel + "DT_Tracks", VariantsTable = Sel + "DT_TracksVariants";
    const string LayersTable = Db + "Common/DT_DataLayers";
    static readonly string[] Always =
        [LevelsTable, TracksTable, VariantsTable, Sel + "DT_TracksLocations", Sel + "DT_TracksTextures", Sel + "DT_TracksLocationsBackgrounds", Sel + "DT_TracksLocationsLogos"];
    /// <summary>Every table an entry may need a row in.</summary>
    public static readonly string[] AllTables = [.. Always, LayersTable];

    /// <summary>The rally the entries go in, and the rows of the neutral pictures.</summary>
    public const string Location = "AcrLauncherModStages";
    const string Picture = "AcrLauncherPicture", Blank = "AcrLauncherBlank", Plate = "AcrLauncherPlate";
    const string LocationName = "Mod stages";
    const string LocationText = "Stages whose mods have no entry in the game's menu. ACR Launcher made these entries from the stages themselves: " +
                                "length, sectors, heights and surface are measured, and what a stage doesn't say is left out.";
    const string PictureAsset = "/Game/Data/UITextures/Backgrounds/T_DefaultBackground", BlankAsset = "/Game/Data/UITextures/Common/T_EmptyTexture",
                 PlateAsset = "/Game/Data/UITextures/Tracks/T_RallyPlateGeneric";

    sealed record Variant(string Row, string Name, string StageName, StageRoute Route, JObject Like, JObject? LikeTrack);
    sealed record Stage(PakMod Mod, string Row, string Name, StageLevel Level, List<Variant> Variants, string Rally);

    /// <summary>A WRC Generations country: its code in level names, the game's country row, the rally's name, and the
    /// game's own rally of the same event (its logo and background are used), if it has one.</summary>
    internal sealed record WrcgCountry(string Code, string Country, string Name, string? StockRally);
    internal static readonly WrcgCountry[] WrcgCountries =
    [
        new("Ar", "Argentina", "Argentina", null), new("Be", "Belgium", "Belgium", null), new("Cl", "Chile", "Chile", null),
        new("De", "Germany", "Germany", null), new("Ee", "Estonia", "Estonia", null), new("Es", "Spain", "Spain", null),
        new("Fi", "FinlAnd", "Finland", null), new("Fr", "France", "France", null), new("Gb", "Wales", "Wales", "Wales"),
        new("Gr", "Greece", "Greece", "Greece"), new("Hr", "Croatia", "Croatia", null), new("It", "Italy", "Italy", null),
        new("Jp", "Japan", "Japan", null), new("Ke", "Kenya", "Kenya", null), new("Mc", "Monaco", "Monte Carlo", "MonteCarlo"),
        new("Mx", "Mexico", "Mexico", null), new("Nz", "NewZealand", "New Zealand", null), new("Pt", "Portugal", "Portugal", null),
        new("Se", "Sweden", "Sweden", "Sweden"), new("Tk", "Turkey", "Turkey", null),
    ];
    const string WrcgRally = "AcrLauncherWrcg", WrcgSuffix = " (WRC Generations)";
    const string WrcgText = "Stages imported from WRC Generations. ACR Launcher made these entries from the stages themselves: " +
                            "length, sectors, heights and surface are measured, and what a stage doesn't say is left out.";

    /// <summary>A WRC Generations level ("WrcgTkSS2"): its country and the stage's own part of the name ("SS2").</summary>
    internal static (WrcgCountry Country, string Stage)? Wrcg(string levelAsset)
    {
        var m = Regex.Match(levelAsset, "^Wrcg([A-Z][a-z])([A-Z0-9].*)$");
        if (!m.Success || WrcgCountries.FirstOrDefault(c => c.Code == m.Groups[1].Value) is not { } c) return null;
        return (c, m.Groups[2].Value);
    }

    /// <summary>A WRC Generations stage's name from its level: "SS2" → "Turkey SS2", "TKShort01" → "Turkey Short 1",
    /// "SS1Night" → "Japan SS1 Night", "FernetBranca" → "Argentina Fernet Branca".</summary>
    internal static string WrcgName(WrcgCountry c, string stage)
    {
        var s = Regex.Replace(stage, "^" + c.Code.ToUpperInvariant() + @"\d*(?=Short)", "");
        s = Regex.Replace(s, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])|(?<=[a-z])(?=[0-9])", " ");
        s = Regex.Replace(s, @"\b0+(?=\d)", "");
        return $"{c.Name} {s.Trim()}";
    }

    readonly List<Stage> _stages = [];
    readonly JObject _stockVariants, _stockTracks;
    /// <summary>Data layer asset → its row, known once DT_DataLayers is merged (it comes before the variants).</summary>
    readonly Dictionary<string, string> _layerRows = new(StringComparer.OrdinalIgnoreCase);

    public bool Any => _stages.Count > 0;
    /// <summary>The tables these entries add rows to.</summary>
    public IReadOnlyList<string> Tables => !Any ? [] : _stages.Any(s => s.Variants.Any(v => v.Route.Layers.Count > 0)) ? AllTables : Always;
    public IEnumerable<string> Names => _stages.Select(s => s.Name);
    /// <summary>Variant row → the mod the stage is from.</summary>
    public Dictionary<string, string> Rows => _stages.SelectMany(s => s.Variants.Select(v => (v.Row, s.Mod.Id)))
        .ToDictionary(x => x.Row, x => x.Id, StringComparer.OrdinalIgnoreCase);

    /// <param name="stockVariants">the game's DT_TracksVariants and DT_Tracks (UAssetAPI JSON).</param>
    public StageEntries(JObject stockVariants, JObject stockTracks) { _stockVariants = stockVariants; _stockTracks = stockTracks; }

    /// <summary>Adds a stage.</summary>
    /// <param name="several">the mod has more than one level without an entry: the level's name is added to the mod's.</param>
    /// <param name="taken">row names in use (levels, tracks, variants).</param>
    /// <returns>false when no stage of the game is driven on the same surface (nothing to take tyres and weather from).</returns>
    public bool Add(PakMod mod, StageLevel level, bool several, Func<string, bool> taken)
    {
        var asset = level.Package[(level.Package.LastIndexOf('/') + 1)..];
        var mine = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool Used(string r) => taken(r) || mine.Contains(r) ||
            _stages.Any(s => s.Row.Equals(r, StringComparison.OrdinalIgnoreCase) || s.Variants.Any(v => v.Row.Equals(r, StringComparison.OrdinalIgnoreCase)));
        string Free(string r) { var n = r; for (var i = 2; Used(n); i++) n = r + i; mine.Add(n); return n; }
        var row = Free(asset);
        var folder = TableMods.StageName(mod.Id);
        var wrcg = Wrcg(asset);
        // a WRCG stage keeps its folder's name when that names it (one level, not the pak's own name)
        var name = wrcg is { } w
            ? several || folder.Contains("Wrcg", StringComparison.OrdinalIgnoreCase) ? WrcgName(w.Country, w.Stage) : folder
            : folder + (several ? " - " + asset : "");
        var names = RouteNames(level.Routes.Select(r => r.Key).ToList());
        var stage = new Stage(mod, row, name, level, [], wrcg is { } x ? WrcgRally + x.Country.Code : Location);
        for (var i = 0; i < level.Routes.Count; i++)
        {
            var route = level.Routes[i];
            if (Like(route.Surfaces[0].Surface, level.Latitude) is not { } like) continue;
            var track = RowsOf(_stockTracks).FirstOrDefault(t => Name(t) == RefRow(Prop(like, "Track")));
            var id = Free(row + (names[i].Length > 0 ? Regex.Replace(names[i], "[^A-Za-z0-9]", "") : "Full"));
            stage.Variants.Add(new Variant(id, names[i].Length > 0 ? names[i] : name, names[i].Length > 0 ? $"{name} - {names[i]}" : name, route, like, track));
        }
        if (stage.Variants.Count == 0) return false;
        _stages.Add(stage);
        return true;
    }

    /// <summary>A line for the report per route added.</summary>
    public IEnumerable<string> Describe() => _stages.SelectMany(s => s.Variants.Select(v =>
        FormattableString.Invariant($"{v.StageName} ← {s.Mod.Name}: menu entry made from the level, in {RallyName(s.Rally)} ({v.Route.LengthKm:0.0} km, {v.Route.SectorsKm.Count} sector(s), ") +
        string.Join(" + ", v.Route.Surfaces.Select(x => x.Surface)) + $"); tyres, weather and tyre wear as {Name(v.Like)}"));

    /// <summary>
    /// Names for a level's routes: one route needs none; of several, what sets them apart ("Munster Full Forward",
    /// "Munster Cut 1 Forward" → "Full Forward", "Cut 1 Forward"; "LoutrakiFullForward" is split in words first).
    /// </summary>
    internal static List<string> RouteNames(IReadOnlyList<string> keys)
    {
        if (keys.Count == 0) return [];
        if (keys.Count == 1) return [""];
        var words = keys.Select(k => Regex.Replace(Regex.Replace(k, "(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Za-z])(?=[0-9])", " "), @"[\s_]+", " ").Trim().Split(' ')).ToList();
        var common = 0;
        while (words.All(w => w.Length > common + 1 && w[common].Equals(words[0][common], StringComparison.OrdinalIgnoreCase))) common++;
        var names = words.Select(w => string.Join(' ', w[common..])).ToList();
        return names.Select((n, i) => n.Length == 0 || names.IndexOf(n) != i ? $"{n} {i + 1}".Trim() : n).ToList();
    }

    /// <summary>The game's variant on this surface closest in latitude (the first one when the level has no place).</summary>
    JObject? Like(string surface, double? latitude)
    {
        static double Lat(JObject v) => (double?)Prop(Prop(v, "StartLocation"), "Latitude")?["Value"] / 360000 ?? 0; // hundredths of an arc second
        var same = RowsOf(_stockVariants).Where(v => SurfaceOf(v) == surface && Prop(v, "Sectors")?["Value"] is JArray { Count: > 0 }).ToList();
        return latitude is { } l ? same.MinBy(v => Math.Abs(Lat(v) - l)) : same.FirstOrDefault();
    }

    static string? SurfaceOf(JObject variant) =>
        Prop(variant, "SurfaceTypes")?["Value"] is JArray { Count: > 0 } map ? RefRow(map[0][0] as JObject) : null;

    // --- the rows ---

    /// <summary>Adds the rows to a merged table ("DT_Tracks"); the other tables are left alone.</summary>
    public void Apply(string table, JObject doc)
    {
        var rows = RowArray(doc);
        void Put(JObject row)
        {
            foreach (var old in rows.Where(r => Name(r) == Name(row)).ToList()) old.Remove();
            rows.Add(row);
        }
        switch (table)
        {
            case "DT_Levels": foreach (var s in _stages) Put(AssetRow(rows, s.Row, s.Level.Package)); break;
            case "DT_DataLayers":
                foreach (var layer in _stages.SelectMany(s => s.Variants).SelectMany(v => v.Route.Layers).Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    if (RowOfAsset(rows, layer) is { } have) { _layerRows[layer] = have; continue; }
                    var asset = layer[(layer.LastIndexOf('/') + 1)..];
                    var name = asset.StartsWith("DL_", StringComparison.OrdinalIgnoreCase) ? asset[3..] : asset;
                    var free = name;
                    for (var i = 2; rows.Any(r => Name(r).Equals(free, StringComparison.OrdinalIgnoreCase)); i++) free = name + i;
                    rows.Add(AssetRow(rows, free, layer));
                    _layerRows[layer] = free;
                }
                break;
            case "DT_TracksTextures": Put(AssetRow(rows, Picture, PictureAsset)); Put(AssetRow(rows, Blank, BlankAsset)); break;
            case "DT_TracksLocationsBackgrounds": Put(AssetRow(rows, Picture, PictureAsset)); break;
            case "DT_TracksLocationsLogos": Put(AssetRow(rows, Plate, PlateAsset)); break;
            case "DT_Tracks": foreach (var s in _stages) Put(TrackRow(s)); break;
            case "DT_TracksVariants": foreach (var s in _stages) foreach (var v in s.Variants) Put(VariantRow(s, v)); break;
            case "DT_TracksLocations":
                // a stock rally to copy from is picked before any row is added (and a merge run twice finds its own)
                var stock = rows.OfType<JObject>().First(r => Prop(r, "SurfaceTypesData")?["Value"] is JArray { Count: > 0 } && !Made(Name(r)));
                var made = _stages.GroupBy(s => s.Rally).Select(g => LocationRow(rows, stock, g.Key, g.ToList())).ToList();
                foreach (var row in made) Put(row);
                break;
        }
    }

    static string? RowOfAsset(JArray rows, string asset) =>
        rows.OfType<JObject>().FirstOrDefault(r => string.Equals((string?)SoftPath(r)?["PackageName"], asset, StringComparison.OrdinalIgnoreCase)) is { } row ? Name(row) : null;

    JObject TrackRow(Stage s)
    {
        var row = Copy(s.Variants[0].LikeTrack ?? RowsOf(_stockTracks).First(), s.Row);
        SetText(row, "Name", s.Name);
        foreach (var p in new[] { "TrackImage", "LobbyTrackImage" }) SetRef(Prop(row, p), Picture);
        SetRef(Prop(row, "Map"), Blank);
        SetRef(Prop(row, "Asset"), s.Row);
        SetRef(Prop(row, "Location"), s.Rally);
        SetRefs(row, "Variants", "TracksVariants", s.Variants.Select(v => v.Row), Prop(row, "Asset")!);
        // an empty set offers the stage in every event; whether the level has what the others need isn't known
        SetRefs(row, "RaceEventTypes", "RaceEventTypes", ["FreePractice"], Prop(row, "Asset")!);
        return row;
    }

    JObject VariantRow(Stage s, Variant v)
    {
        var r = v.Route;
        var row = Copy(v.Like, v.Row);
        SetText(row, "Name", v.Name);
        SetText(row, "StageName", v.StageName);
        SetRef(Prop(row, "Track"), s.Row);
        var map = (JArray)Prop(row, "SurfaceTypes")!["Value"]!;
        var pair = map[0].DeepClone();
        map.Clear();
        foreach (var (surface, share) in r.Surfaces.Where(x => x.Share >= 0.01))
        {
            var p = pair.DeepClone();
            SetRef(p[0] as JObject, surface);
            SetValue(p[1] as JObject, Math.Round(share * 100));
            map.Add(p);
        }
        SetValue(Prop(row, "Length"), Math.Round(r.LengthKm, 2));
        if (Prop(row, "Elevation")?.Descendants().OfType<JObject>().FirstOrDefault(o => o["X"] != null && o["Y"] != null) is { } xy)
        {
            xy["X"] = Math.Round(r.MinZ, 1);
            xy["Y"] = Math.Round(r.MaxZ, 1);
        }
        if (Prop(row, "ElevationAtStart")?["Value"] is JObject start) SetValue(start, Math.Round(r.StartZ, 1));
        if (r.RoadWidth is { } w) SetValue(Prop(row, "AverageRoadWidness"), Math.Round(w, 1));
        if (Prop(row, "StartLocation") is { } at)
        {
            SetValue(Prop(at, "Latitude"), (long)Math.Round((s.Level.Latitude ?? 0) * 360000));
            SetValue(Prop(at, "Longitude"), (long)Math.Round((s.Level.Longitude ?? 0) * 360000));
        }
        foreach (var p in new[] { "VariantImage", "LobbyVariantImage" }) SetRef(Prop(row, p), Picture);
        foreach (var p in new[] { "MapSmall", "ElevationMap" }) SetRef(Prop(row, p), Blank);
        SetValue(Prop(row, "DifficultyLevel"), 0);
        var layers = Prop(row, "DataLayers");
        SetRefs(Prop(layers, "Common"), "Value", "DataLayers", r.Layers.Select(l => _layerRows[l]), Prop(row, "Track")!);
        SetValue(Prop(layers, "RaceEventTypes"), new JArray()); // the other stage's own layers, if it has any there
        var sectors = (JArray)Prop(row, "Sectors")!["Value"]!;
        var one = (JObject)sectors[0];
        sectors.Clear();
        foreach (var km in r.SectorsKm)
        {
            var sector = (JObject)one.DeepClone();
            sector["Name"] = sectors.Count.ToString(); // elements are named by their place
            SetValue(Prop(sector, "Length"), Math.Round(km, 2));
            SetRef(Prop(sector, "SurfaceType"), r.Surfaces[0].Surface);
            sectors.Add(sector);
        }
        return row;
    }

    static string RallyName(string rally) =>
        WrcgCountries.FirstOrDefault(c => WrcgRally + c.Code == rally) is { } c ? c.Name + WrcgSuffix : LocationName;

    /// <summary>A rally row the launcher makes ("Mod stages" or a WRC Generations country).</summary>
    internal static bool Made(string row) => row == Location || row.StartsWith(WrcgRally, StringComparison.Ordinal);

    JObject LocationRow(JArray rows, JObject stock, string rally, List<Stage> stages)
    {
        var row = Copy(stock, rally);
        var country = WrcgCountries.FirstOrDefault(c => WrcgRally + c.Code == rally);
        SetText(row, "Name", country != null ? country.Name + WrcgSuffix : LocationName);
        SetText(row, "HistoryAndTrivia", country != null ? WrcgText : LocationText);
        // the game's own rally of the same event lends its logo and background (rows its tables already have)
        var same = country?.StockRally is { } sr ? rows.OfType<JObject>().FirstOrDefault(r => Name(r) == sr) : null;
        SetRef(Prop(row, "Logo"), RefRow(Prop(same, "Logo")) ?? Plate);
        SetRef(Prop(row, "BackgroundImage"), RefRow(Prop(same, "BackgroundImage")) ?? Picture);
        SetRef(Prop(row, "Country"), country?.Country ?? "Other");
        stages = [.. stages.OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase)];
        SetRefs(row, "Tracks", "Tracks", stages.Select(s => s.Row), Prop(row, "Country")!);
        SetRef(Prop(row, "DefaultVariant"), stages[0].Variants[0].Row);
        SetValue(Prop(Prop(row, "DifficultyLevelData"), "Value"), 0);
        var shares = (JArray)Prop(row, "SurfaceTypesData")!["Value"]!;
        var one = (JObject)shares[0];
        shares.Clear();
        var all = stages.SelectMany(s => s.Variants).ToList();
        foreach (var g in all.SelectMany(v => v.Route.Surfaces).GroupBy(x => x.Surface).OrderByDescending(g => g.Sum(x => x.Share)))
        {
            var e = (JObject)one.DeepClone();
            e["Name"] = shares.Count.ToString();
            SetRef(Prop(e, "SurfaceType"), g.Key);
            SetValue(Prop(e, "Percentage"), Math.Round(g.Sum(x => x.Share) / all.Count, 2));
            shares.Add(e);
        }
        return row;
    }

    /// <summary>A row of a table of soft paths (levels, textures, layers), pointing at a package's asset.</summary>
    static JObject AssetRow(JArray rows, string name, string package)
    {
        var row = Copy(rows.OfType<JObject>().First(r => SoftPath(r) != null), name);
        var sp = SoftPath(row)!;
        sp["PackageName"] = package;
        sp["AssetName"] = package[(package.LastIndexOf('/') + 1)..];
        return row;
    }

    // --- UAssetAPI JSON ---

    static JObject? SoftPath(JObject t) => t.DescendantsAndSelf().OfType<JObject>().FirstOrDefault(o => ((string?)o["$type"] ?? "").Contains("FTopLevelAssetPath"));
    static JArray RowArray(JObject doc) => ((JArray)doc["Exports"]!).Select(e => e["Table"]?["Data"]).OfType<JArray>().First();
    static IEnumerable<JObject> RowsOf(JObject doc) => RowArray(doc).OfType<JObject>();
    static string Name(JToken row) => (string?)row["Name"] ?? "";
    static JObject Copy(JObject row, string name) { var c = (JObject)row.DeepClone(); c["Name"] = name; return c; }
    static JObject? Prop(JObject? of, string name) => (of?["Value"] as JArray)?.OfType<JObject>().FirstOrDefault(p => Name(p) == name);
    static string? RefRow(JObject? reference) => (string?)Prop(reference, "Row")?["Value"];
    static void SetRef(JObject? reference, string row) => SetValue(Prop(reference, "Row"), row);
    static void SetValue(JObject? p, JToken value) { if (p != null) { p["Value"] = value; p["IsZero"] = false; } }

    /// <summary>A text shown as it is in every language (no key in the game's string tables).</summary>
    static void SetText(JObject row, string name, string text)
    {
        if (Prop(row, name) is not { } p) return;
        p["HistoryType"] = "None";
        p.Remove("TableId");
        p["CultureInvariantString"] = text;
        p["Value"] = null;
        p["IsZero"] = false;
    }

    /// <summary>Fills a set of references; its elements are copies of <paramref name="like"/>, a reference property.</summary>
    static void SetRefs(JObject? of, string prop, string table, IEnumerable<string> rows, JObject like)
    {
        if (Prop(of, prop) is not { } p) return;
        p["Value"] = new JArray(rows.Select((r, i) =>
        {
            var e = Copy(like, i.ToString());
            SetValue(Prop(e, "Table"), table);
            SetRef(e, r);
            return e;
        }));
        p["IsZero"] = false;
    }
}
