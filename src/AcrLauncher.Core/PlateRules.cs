namespace AcrLauncher.Core;

/// <summary>The three colours of a rally plate ("#RRGGBB"): its ground, a second one beside it, and the one of the small text and lines.</summary>
public sealed record PlateColours(string Main, string Second, string Accent)
{
    public static bool IsColour(string? s) => s is { Length: 7 } && s[0] == '#' && s[1..].All(char.IsAsciiHexDigit);
    static double Bright(string c) => 0.299 * Convert.ToInt32(c[1..3], 16) + 0.587 * Convert.ToInt32(c[3..5], 16) + 0.114 * Convert.ToInt32(c[5..7], 16);
    /// <summary>How far apart two colours are in brightness (0…255): small text needs about 60.</summary>
    public static double Apart(string a, string b) => Math.Abs(Bright(a) - Bright(b));
}

/// <summary>How the author wants the plate the launcher draws. Kept in the project.</summary>
public sealed class PlateSettings
{
    /// <summary>One of <see cref="PlateRules.Designs"/>; "" = the one that suits the stage best.</summary>
    public string Design { get; set; } = "";
    /// <summary>null: not typed, the project's own name.</summary>
    public string? Name { get; set; }
    public string? Top { get; set; }
    /// <summary>null: the location's.</summary>
    public PlateColours? Colours { get; set; }
    /// <summary>A picture in the project's folder to put on the plate.</summary>
    public bool Picture { get; set; }
}

/// <summary>What a plate can show of a stage: only what its road, its place and the ticked landscapes tell.</summary>
public sealed class PlateFacts
{
    public string Country { get; init; } = "";
    public string Region { get; init; } = "";
    public string Surface { get; init; } = "";
    /// <summary>savanna, desert, winter, nordic, green, alpine, coast, dry or tropic: the colours of the land.</summary>
    public string Land { get; init; } = "green";
    /// <summary>fir, round, cypress, pine, acacia, cactus, palm, vines or none.</summary>
    public string Trees { get; init; } = "round";
    public bool Mountains { get; init; }
    public bool Hills { get; init; }
    public bool Coast { get; init; }
    public bool Lakes { get; init; }
    public bool Forest { get; init; }
    public bool Snow { get; init; }
    /// <summary>Snow lies on the peaks.</summary>
    public bool SnowCaps { get; init; }
    public bool HasRoad { get; init; }
    public bool HasHeights { get; init; }
    public int Hairpins { get; init; }
    public double? Lat { get; init; }
    /// <summary>The same stage always gives the same number: for the scatter of trees, waves and stars.</summary>
    public int Seed { get; init; }
    /// <summary>The road's heights and its bends beside the straight line from start to finish, both 0…1 over its length; made up without a road.</summary>
    public double[] Heights { get; init; } = [];
    public double[] Bends { get; init; } = [];
    /// <summary>The road on the map with its heights (0…1), for contour lines.</summary>
    public (double X, double Y, double Z)[] Map { get; init; } = [];
}

/// <summary>Which colours, landscape and designs go with a rally's location.</summary>
public static class PlateRules
{
    /// <summary>The designs, by key, with the name the page shows.</summary>
    public static readonly (string Key, string Name)[] Designs =
    [
        ("peaks", "Mountains"), ("road", "Road"), ("arch", "Arched name"), ("land", "Landscape"), ("flag", "Flag"), ("sun", "Sunburst"), ("waves", "Waves"),
        ("contours", "Map contours"), ("lake", "Forest and lake"), ("badge", "Badge"), ("greek", "Greek key"), ("hairpins", "Hairpins"),
        ("lights", "Northern lights"), ("split", "Two halves"), ("picture", "Your picture"),
    ];

    const string W = "#E9E8E8";

    // country (as OpenStreetMap writes it in English), main, second, accent: the flag's colours, deep enough for a name on them
    static readonly Dictionary<string, PlateColours> Countries = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Argentina"] = new("#3C82BE", "#285F96", "#FCC83C"), ["Australia"] = new("#004632", "#003224", "#FFCD00"), ["Austria"] = new("#C8102E", "#8C0A1E", W),
        ["Andorra"] = new("#10069F", "#D50032", "#FEDD00"), ["Belgium"] = new("#18181C", "#C8102E", "#FDDA24"), ["Bolivia"] = new("#007A33", "#D52B1E", "#F9E300"),
        ["Bosnia and Herzegovina"] = new("#002F6C", "#001F48", "#FECB00"), ["Brazil"] = new("#007A33", "#012169", "#FFDF00"), ["Bulgaria"] = new("#00785A", "#D62612", W),
        ["Canada"] = new("#C8102E", "#8C0A1E", W), ["Chile"] = new("#003296", "#D52B1E", W), ["China"] = new("#C8101E", "#8C0A14", "#FFDE00"), ["Colombia"] = new("#003087", "#C8102E", "#FFCD00"),
        ["Costa Rica"] = new("#00205B", "#DA291C", W), ["Croatia"] = new("#003282", "#D21428", W), ["Cyprus"] = new("#465C26", "#32441A", "#EC8C14"),
        ["Czechia"] = new("#11457E", "#D7141A", W), ["Czech Republic"] = new("#11457E", "#D7141A", W), ["Denmark"] = new("#C8102E", "#8C0A1E", W), ["Ecuador"] = new("#034EA2", "#ED1C24", "#FFDD00"),
        ["Egypt"] = new("#C8102E", "#18181C", W), ["Estonia"] = new("#0068B4", "#16181E", W), ["Finland"] = new("#002F6C", "#5A8CC8", W), ["France"] = new("#18346E", "#C8182A", W),
        ["Georgia"] = new("#DA291C", "#96180F", W), ["Germany"] = new("#18181C", "#C8101E", "#FFCE00"), ["Greece"] = new("#0D5EAF", "#084280", W), ["Hungary"] = new("#477050", "#C8102E", W),
        ["Iceland"] = new("#02529C", "#DC1E35", W), ["India"] = new("#046A38", "#06038D", "#FF9933"), ["Indonesia"] = new("#C81026", "#8C0A1A", W), ["Ireland"] = new("#006E46", "#005032", "#FF883E"),
        ["Israel"] = new("#0038B8", "#002880", W), ["Italy"] = new("#00783E", "#C8202C", W), ["Japan"] = new("#BC002D", "#82001E", W), ["Jordan"] = new("#006E38", "#18181C", W),
        ["Kenya"] = new("#005C34", "#BE1A24", W), ["Latvia"] = new("#8C1C2C", "#6E1422", W), ["Lebanon"] = new("#C8102E", "#00853E", W), ["Lithuania"] = new("#046A38", "#BE3A34", "#FFB81C"),
        ["Luxembourg"] = new("#C8102E", "#00A3E0", W), ["Mexico"] = new("#006040", "#C81226", W), ["Monaco"] = new("#C8102E", "#8C0A1E", W), ["Morocco"] = new("#B01E2A", "#006233", W),
        ["Netherlands"] = new("#1E4785", "#C8102E", "#FF7F1E"), ["New Zealand"] = new("#00205B", "#C8102E", W), ["Norway"] = new("#BA0C2F", "#00205B", W), ["Oman"] = new("#C8102E", "#009A44", W),
        ["Paraguay"] = new("#0038A8", "#D52B1E", W), ["Peru"] = new("#C8102E", "#8C0A1E", W), ["Poland"] = new("#CC1434", "#960E26", W), ["Portugal"] = new("#005A32", "#BE141E", "#FFD600"),
        ["Qatar"] = new("#7A1535", "#560E25", W), ["Romania"] = new("#002870", "#C81026", "#FCD116"), ["Russia"] = new("#0033A0", "#DA291C", W), ["Rwanda"] = new("#00664A", "#0084B8", "#FAD201"),
        ["San Marino"] = new("#2878B4", "#1C5682", W), ["Saudi Arabia"] = new("#00603A", "#00432A", W), ["Serbia"] = new("#0C4076", "#C6363C", W), ["Slovakia"] = new("#0B4EA2", "#EE1C25", W),
        ["Slovenia"] = new("#005DA4", "#C8102E", W), ["South Africa"] = new("#006A44", "#001489", "#FFB81C"), ["South Korea"] = new("#0F3F8C", "#C8102E", W), ["Spain"] = new("#AA151B", "#780C12", "#F1BF00"),
        ["Sweden"] = new("#005293", "#003C6E", "#FECC02"), ["Switzerland"] = new("#D0101C", "#960A14", W), ["Thailand"] = new("#241D4F", "#A51931", W), ["Turkey"] = new("#C8101E", "#8C0A14", W),
        ["Türkiye"] = new("#C8101E", "#8C0A14", W), ["Tanzania"] = new("#14803A", "#0084B8", "#FCD116"), ["Uganda"] = new("#18181C", "#C8102E", "#FCDC04"), ["Ukraine"] = new("#0057B7", "#003F86", "#FFD700"),
        ["United Arab Emirates"] = new("#00602F", "#C8102E", W), ["United Kingdom"] = new("#012169", "#C8102E", W), ["United States"] = new("#0A3161", "#B31942", W), ["Uruguay"] = new("#0038A8", "#00287A", "#FCD116"),
        ["Zambia"] = new("#146E28", "#18181C", "#EF7D00"), ["Zimbabwe"] = new("#006400", "#C8102E", "#FFD200"),
    };

    // regions with colours people know them by (a part of the region's name)
    static readonly (string Part, PlateColours Colours)[] Regions =
    [
        ("Corsica", new("#181A20", "#5A5E68", W)), ("Corse", new("#181A20", "#5A5E68", W)), ("Canary", new("#0A2C5C", "#0068B4", "#FFCC00")), ("Canarias", new("#0A2C5C", "#0068B4", "#FFCC00")),
        ("Asturias", new("#005CAA", "#003C70", "#FACE1E")), ("Galicia", new("#1464A0", "#0E466F", W)), ("Catalonia", new("#C8101E", "#8C0A14", "#FCD116")), ("Catalunya", new("#C8101E", "#8C0A14", "#FCD116")),
        ("Basque", new("#A01420", "#00783E", W)), ("Balearic", new("#5A1E5A", "#AA151B", "#FCD116")), ("Andalusia", new("#00643C", "#00462A", W)), ("Sardinia", new("#C81028", "#181A20", W)), ("Sardegna", new("#C81028", "#181A20", W)),
        ("Sicily", new("#BE1424", "#8C0A18", "#FCD116")), ("Sicilia", new("#BE1424", "#8C0A18", "#FCD116")), ("Provence", new("#A81420", "#18346E", "#F7C420")), ("Brittany", new("#181A20", "#5A5E68", W)), ("Bretagne", new("#181A20", "#5A5E68", W)),
        ("Occitan", new("#B4141E", "#780C14", "#FACE1E")), ("Scotland", new("#0050A0", "#003876", W)), ("Wales", new("#00702C", "#C8102E", W)), ("Tyrol", new("#C8102E", "#8C0A1E", W)), ("Tirol", new("#C8102E", "#8C0A1E", W)),
        ("Bavaria", new("#0078B4", "#00567F", W)), ("Madeira", new("#003087", "#C8102E", "#FFCD00")), ("Azores", new("#003399", "#00246B", "#FFCC00")), ("Crete", new("#0D5EAF", "#084280", W)), ("Flanders", new("#18181C", "#5A5E68", "#FFD200")),
        ("Wallonia", new("#A81020", "#780A16", "#FFD200")), ("Northern Ireland", new("#006E46", "#005032", W)),
    ];

    /// <summary>Colours that go with a place, the best first: its region's, its country's, then turns of them.</summary>
    public static List<PlateColours> ColoursFor(string country, string region)
    {
        var list = new List<PlateColours>();
        void Add(PlateColours c) { if (!list.Contains(c)) list.Add(c); }
        foreach (var (part, c) in Regions) if (region.Contains(part, StringComparison.OrdinalIgnoreCase)) Add(c);
        if (Countries.TryGetValue(country.Trim(), out var own)) Add(own);
        if (list.Count == 0) Add(new("#1B3A66", "#C8102E", W)); // place not known: the author picks
        var first = list[0];
        Add(new(first.Second, first.Main, PlateColours.Apart(first.Accent, first.Second) >= 60 ? first.Accent : W));
        if (first.Accent != W) Add(new(first.Main, first.Second, W));
        Add(new("#17191F", first.Main, PlateColours.Apart(first.Accent, "#17191F") >= 60 ? first.Accent : W));
        Add(new(W, first.Main, first.Main));
        return list;
    }

    /// <summary>A flag simple enough to be the plate itself: its pattern and its colours, or null.</summary>
    public static (string Kind, string[] Colours)? FlagOf(string country) => country.Trim().ToLowerInvariant() switch
    {
        "norway" => ("cross", ["#BA0C2F", "#E9E8E8", "#00205B"]), "iceland" => ("cross", ["#02529C", "#E9E8E8", "#DC1E35"]), "sweden" => ("cross", ["#005293", "#FECC02"]),
        "finland" => ("cross", ["#E9E8E8", "#002F6C"]), "denmark" => ("cross", ["#C8102E", "#E9E8E8"]),
        "france" => ("v", ["#18346E", "#E9E8E8", "#D21E32"]), "italy" => ("v", ["#00783E", "#E9E8E8", "#C8202C"]), "belgium" => ("v", ["#18181C", "#FDDA24", "#D2142E"]), "ireland" => ("v", ["#007A4C", "#E9E8E8", "#F5803C"]), "romania" => ("v", ["#002870", "#FCD116", "#C81026"]),
        "germany" => ("h", ["#18181C", "#D21420", "#FFCE00"]), "austria" => ("h", ["#C8102E", "#E9E8E8", "#C8102E"]), "netherlands" => ("h", ["#AE1C28", "#E9E8E8", "#1E4785"]), "estonia" => ("h", ["#0068B4", "#18181C", "#E9E8E8"]),
        "latvia" => ("h", ["#8C1C2C", "#E9E8E8", "#8C1C2C"]), "lithuania" => ("h", ["#FFB81C", "#046A38", "#BE3A34"]), "hungary" => ("h", ["#C8102E", "#E9E8E8", "#477050"]), "bulgaria" => ("h", ["#E9E8E8", "#00785A", "#D62612"]), "luxembourg" => ("h", ["#D2142E", "#E9E8E8", "#00A3E0"]),
        "poland" => ("h", ["#E9E8E8", "#CC1434"]), "indonesia" or "monaco" => ("h", ["#C81026", "#E9E8E8"]), "ukraine" => ("h", ["#0057B7", "#FFD700"]),
        "japan" => ("disc", ["#E9E8E8", "#BC002D"]), _ => null,
    };

    static readonly HashSet<string> Dry = new(StringComparer.OrdinalIgnoreCase) { "Spain", "Portugal", "Italy", "Greece", "Cyprus", "Turkey", "Türkiye", "Israel", "Lebanon", "San Marino", "Argentina", "Australia" },
        Desert = new(StringComparer.OrdinalIgnoreCase) { "Morocco", "Egypt", "Jordan", "Saudi Arabia", "Oman", "Qatar", "United Arab Emirates", "Algeria", "Tunisia", "Libya", "Iraq", "Iran", "Kuwait", "Bahrain", "Mexico", "Namibia" },
        Savanna = new(StringComparer.OrdinalIgnoreCase) { "Kenya", "Tanzania", "Uganda", "Rwanda", "Zambia", "Zimbabwe", "Botswana", "South Africa", "Ethiopia", "Malawi", "Mozambique" };

    /// <summary>What is known of a project's stage, for its plate.</summary>
    public static PlateFacts FactsOf(PresentationProject p)
    {
        var v = p.Longest;
        var r = v == null ? null : p.Route(v);
        var seed = p.Name.Aggregate(17, (h, c) => unchecked(h * 31 + c)) & 0x7fffffff;
        bool On(string s) => p.Landscape.Contains(s);
        var (country, region) = (p.Country.Trim(), p.Region.Trim());
        double? lat = p.Roads.Count > 0 && p.Roads[0].Lat0 is { } la ? la : p.Latitude, lon = p.Roads.Count > 0 && p.Roads[0].Lon0 is { } lo ? lo : p.Longitude;
        var surface = v == null ? p.Surface : p.SurfacesOf(v).FirstOrDefault()?.Name ?? p.Surface;
        bool snow = surface == "Snow", heights = r is { HasHeights: true };
        double relief = heights ? r!.Max - r.Min : 0, top = heights ? r!.Max : 0;
        var mountains = On("Mountains") || relief >= 350 || top >= 1000 && relief >= 200;
        var hills = On("Hills") || relief >= 120;
        var north = Math.Abs(lat ?? 0);
        // the land's climate: the country's, set right by the latitude where one country has several
        var spanishNorth = country.Equals("Spain", StringComparison.OrdinalIgnoreCase) && (lat > 42.5 && lon < -1.5 || region.Contains("Asturias") || region.Contains("Galicia") || region.Contains("Basque") || region.Contains("Cantabria"));
        var island = region.Contains("Canary") || region.Contains("Canarias") || region.Contains("Madeira");
        var alpine = top >= 1200 && north is >= 42 and < 60 && !spanishNorth;
        var land = snow ? "winter" : Savanna.Contains(country) ? "savanna" : Desert.Contains(country) || country.Equals("United States", StringComparison.OrdinalIgnoreCase) && lat < 38 && lon < -103 ? "desert"
            : alpine ? "alpine" : spanishNorth ? "green" : Dry.Contains(country) || country.Equals("France", StringComparison.OrdinalIgnoreCase) && lat < 44.6 || region.Contains("Cors") ? "dry"
            : lat != null && north < 23.5 ? "tropic" : north >= 57 ? "nordic" : "green";
        if (land is "green" or "dry" && On("Coast")) land = "coast";
        var trees = On("Vineyards") && land is not ("winter" or "savanna" or "desert") ? "vines" : land switch
        {
            "winter" or "nordic" or "alpine" => "fir", "savanna" => "acacia", "tropic" => "palm",
            "desert" => country is "Mexico" or "United States" ? "cactus" : On("Rocks") && !On("Villages") ? "none" : "palm",
            _ when island => "palm",
            _ when country is "Italy" or "Greece" => "cypress",
            _ when Dry.Contains(country) && !spanishNorth || region.Contains("Cors") || country == "France" && lat < 44.6 => "pine",
            _ => On("Forest") && (mountains || north > 49) ? "fir" : "round",
        };
        var (h, b, map) = Lines(r, seed, mountains, hills);
        return new PlateFacts
        {
            Country = country, Region = region, Surface = surface, Land = land, Trees = trees, Mountains = mountains, Hills = hills, Coast = On("Coast"), Lakes = On("Lakes"), Forest = On("Forest"),
            Snow = snow, SnowCaps = snow || top >= 2200 || alpine && top >= 1500, HasRoad = r != null, HasHeights = heights && relief >= 15, Hairpins = r == null ? 0 : StageText.Hairpins(r), Lat = lat, Seed = seed,
            Heights = h, Bends = b, Map = map,
        };
    }

    const int N = 300;

    /// <summary>The road as a plate uses it: heights and bends over its length. Without a road (or its heights), gentle made-up ones.</summary>
    static (double[] Heights, double[] Bends, (double, double, double)[] Map) Lines(VariantRoute? r, int seed, bool mountains, bool hills)
    {
        var rnd = new Random(seed);
        double[] Made(int waves, double fall)
        {
            var a = new double[N];
            for (var k = 1; k < waves; k++)
            {
                double size = (rnd.NextDouble() - 0.5) / Math.Pow(k, fall), at = rnd.NextDouble() * 6.28;
                for (var i = 0; i < N; i++) a[i] += size * Math.Sin(2 * Math.PI * k * i / N * 0.8 + at);
            }
            return Unit(a);
        }
        if (r == null) return (Made(mountains ? 13 : hills ? 8 : 4, mountains ? 1.05 : 1.6), Made(12, 1.15), []);
        double[] x = new double[N], y = new double[N], z = new double[N];
        for (int i = 0, k = 1; i < N; i++)
        {
            var d = r.S[^1] * i / (N - 1);
            while (k < r.S.Length - 1 && r.S[k] < d) k++;
            var t = r.S[k] > r.S[k - 1] ? Math.Clamp((d - r.S[k - 1]) / (r.S[k] - r.S[k - 1]), 0, 1) : 0;
            (x[i], y[i], z[i]) = (r.X[k - 1] + (r.X[k] - r.X[k - 1]) * t, r.Y[k - 1] + (r.Y[k] - r.Y[k - 1]) * t, r.Z[k - 1] + (r.Z[k] - r.Z[k - 1]) * t);
        }
        var h = r.HasHeights && r.Max - r.Min >= 5 ? Unit(z) : Made(hills ? 8 : 4, 1.6);
        // how far the road is beside the line from its start to its finish (a loop: beside its long axis)
        double dx = x[^1] - x[0], dy = y[^1] - y[0], len = Math.Sqrt(dx * dx + dy * dy), w = x.Max() - x.Min(), v = y.Max() - y.Min();
        if (len < 0.25 * Math.Max(w, v)) { (dx, dy) = w > v ? (1.0, 0.0) : (0.0, 1.0); len = 1; }
        var b = new double[N];
        for (var i = 0; i < N; i++) b[i] = ((x[i] - x[0]) * -dy + (y[i] - y[0]) * dx) / len;
        var (b0, b1) = (b[0], b[^1]);
        for (var i = 0; i < N; i++) b[i] -= b0 + (b1 - b0) * i / (N - 1);
        return (h, Unit(b), Enumerable.Range(0, N).Select(i => (x[i], y[i], h[i])).ToArray());
    }

    static double[] Unit(double[] a)
    {
        double lo = a.Min(), hi = a.Max();
        return hi - lo < 1e-9 ? a.Select(_ => 0.5).ToArray() : a.Select(v => (v - lo) / (hi - lo)).ToArray();
    }

    /// <summary>The designs that can say something about this stage, the best first.</summary>
    public static List<string> DesignsFor(PlateFacts f, bool picture = false)
    {
        var north = Math.Abs(f.Lat ?? 0);
        var score = new Dictionary<string, double>
        {
            ["picture"] = picture ? 200 : 0,
            ["greek"] = f.Country.Equals("Greece", StringComparison.OrdinalIgnoreCase) ? 92 : 0,
            ["lights"] = north >= 62 || f.Snow && north >= 58 ? 94 : 0,
            ["waves"] = f.Coast ? 90 : 0,
            ["lake"] = f.Lakes ? 91 : f.Trees == "fir" && !f.Mountains && (f.Forest || f.Land == "nordic") ? 78 : f.Forest && f.Trees == "fir" ? 56 : 0,
            ["hairpins"] = f.Mountains && f.Hairpins >= 4 ? 88 : f.Mountains ? 64 : 0,
            ["sun"] = !f.Mountains ? 0 : f.Land is "dry" or "desert" or "savanna" ? 87 : 57,
            ["peaks"] = f.Mountains ? 76 : 0,
            ["contours"] = f.HasHeights ? 73 : 0,
            ["land"] = 69, ["road"] = f.HasRoad ? 66 : 48, ["flag"] = FlagOf(f.Country) != null ? 62 : 0, ["badge"] = 60, ["arch"] = 55, ["split"] = 53,
        };
        // two stages alike don't have to start with the same design
        return score.Where(s => s.Value > 0).OrderByDescending(s => s.Value + (f.Seed / 7 + s.Key.Sum(c => c) * 13) % 9).Select(s => s.Key).ToList();
    }
}
