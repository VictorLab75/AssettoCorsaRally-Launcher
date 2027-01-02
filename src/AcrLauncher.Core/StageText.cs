namespace AcrLauncher.Core;

/// <summary>
/// Menu texts in the manner of the game's own ("… features …, demanding …"): one or two sentences, the road's character
/// instead of its figures. Only what the road's line, heights and surface show, and the landscape the author ticked, is
/// told; no history, weather or fame is made up.
/// </summary>
public static class StageText
{
    /// <summary>The landscapes to tick, and how a text says them.</summary>
    public static readonly (string Name, string Text)[] Scenes =
    [
        ("Forest", "dense forests"), ("Fields", "open farmland"), ("Vineyards", "vineyards"), ("Mountains", "rugged mountains"), ("Hills", "rolling hills"),
        ("Villages", "small villages"), ("Lakes", "lakes"), ("Coast", "coastal scenery"), ("Rocks", "dry, rocky terrain"),
    ];

    sealed record Shape(double TurnPerKm, int Hairpins, double Climb, double Drop, double Steep);

    /// <summary>Measures the line every 20 m: how much it turns, its hairpins, its climbs.</summary>
    static Shape Measure(VariantRoute r)
    {
        const double step = 20;
        var n = Math.Max(3, (int)(r.S[^1] / step) + 1);
        double[] x = new double[n], y = new double[n], z = new double[n];
        for (int i = 0, k = 1; i < n; i++)
        {
            var d = Math.Min(i * step, r.S[^1]);
            while (k < r.S.Length - 1 && r.S[k] < d) k++;
            var t = r.S[k] > r.S[k - 1] ? Math.Clamp((d - r.S[k - 1]) / (r.S[k] - r.S[k - 1]), 0, 1) : 0;
            (x[i], y[i], z[i]) = (r.X[k - 1] + (r.X[k] - r.X[k - 1]) * t, r.Y[k - 1] + (r.Y[k] - r.Y[k - 1]) * t, r.Z[k - 1] + (r.Z[k] - r.Z[k - 1]) * t);
        }
        var turn = new double[n];
        for (var i = 1; i < n - 1; i++)
            turn[i] = Math.IEEERemainder(Math.Atan2(y[i + 1] - y[i], x[i + 1] - x[i]) - Math.Atan2(y[i] - y[i - 1], x[i] - x[i - 1]), 2 * Math.PI) * 180 / Math.PI;
        var pins = 0;
        for (var i = 1; i + 4 < n; i++)
            if (Math.Abs(turn[i] + turn[i + 1] + turn[i + 2] + turn[i + 3]) > 130) { pins++; i += 5; }
        double up = 0, down = 0;
        for (var i = 1; i < n; i++) { var d = z[i] - z[i - 1]; if (d > 0) up += d; else down -= d; }
        return new Shape(turn.Sum(Math.Abs) / Math.Max(r.LengthKm, 0.1), pins, up, down, (up + down) / Math.Max(r.S[^1], 1));
    }

    static List<string> Features(VariantRoute r, Shape m)
    {
        var f = new List<string>();
        if (m.Hairpins >= 4) f.Add("tight hairpins");
        if (r.HasHeights)
        {
            var rise = r.Z[^1] - r.Z[0];
            if (Math.Abs(rise) >= 250) f.Add(rise > 0 ? "a long climb" : "a long descent");
            else if (m.Climb >= 150 && m.Drop >= 150) f.Add("constant changes in elevation");
            if (m.Steep >= 0.06) f.Add("steep gradients");
            if (r.Max >= 1000) f.Add(FormattableString.Invariant($"a summit at {Math.Round(r.Max / 10) * 10:0} metres"));
        }
        return f;
    }

    static string Pace(Shape m) => m.TurnPerKm >= 700 ? "twisting" : m.TurnPerKm >= 350 ? "winding" : "fast, flowing";

    /// <summary>The road's character in a few words.</summary>
    public static List<string> Road(VariantRoute r) { var m = Measure(r); return [Pace(m), .. Features(r, m)]; }

    internal static int Hairpins(VariantRoute r) => Measure(r).Hairpins;

    static string And(IReadOnlyList<string> x) => x.Count < 2 ? string.Concat(x) : string.Join(", ", x.Take(x.Count - 1)) + " and " + x[^1];

    internal static string Write(PresentationProject p, StageVariant v, VariantRoute r, int turn)
    {
        var m = Measure(r);
        var main = p.SurfacesOf(v).FirstOrDefault()?.Name;
        var surface = main switch { "Tarmac" => "asphalt ", "Gravel" => "gravel ", "Snow" => "snow-covered ", _ => "" };
        var mixed = p.SurfacesOf(v) is { Count: > 1 } two && two[1].Share >= 0.1;
        var pace = Pace(m);
        var narrow = !p.WidthIsGuess(v) && p.WidthOf(v) is { } w && w <= 4.6 ? "narrow, " : "";
        if (pace == "fast, flowing") narrow = "";
        var land = Scenes.Where(s => p.Landscape.Contains(s.Name)).Select(s => s.Text).Take(2).ToList();
        var features = Features(r, m);
        var name = p.Name.Trim();
        var where = p.Region != "" && p.Region != p.Country && p.Country != "" ? $"{p.Region}, {p.Country}" : p.Country;

        string[] skills = main switch
        {
            "Tarmac" => ["precise driving and careful braking", "precision, smooth lines and well-judged braking", "clean lines and absolute precision"],
            "Gravel" => ["precise car control and quick reactions", "confident driving and constant attention to grip", "commitment and fine car control"],
            "Snow" => ["extremely precise driving and patience on the throttle", "smooth inputs and full control of every slide", "delicate car control"],
            _ => ["precise driving skills", "concentration from start to finish", "commitment and precision"],
        };
        var roads = $"{narrow}{pace} {surface}" + "{0}" + (mixed ? " with changing surfaces" : "");
        string Roads(string noun) => string.Format(roads, noun);
        var through = land.Count > 0 ? " through " + And(land) : "";
        var all = new List<string>();
        // with all, some or none of the road's features and of its place, to come out at the game's length
        foreach (var skill in skills)
            for (var take = features.Count; take >= 0; take--)
                foreach (var place in where != "" ? new[] { " in " + where, "" } : [""])
                {
                    var f = features.Take(take).ToList();
                    all.Add($"{name} features {Roads("stages")}{place}{(through != "" ? "," + through.Replace(" through ", " running through ") : "")}{(f.Count > 0 ? (through != "" ? ", with " : " with ") + And(f) : "")}, demanding {skill}.");
                    all.Add($"{name} stands out for its {Roads("roads")}{through}{place}. {(f.Count > 0 ? Upper(And(f)) + (f.Count == 1 && !f[0].EndsWith('s') ? " demands " : " demand ") : "It demands ")}{skill}.");
                    if (place != "") all.Add($"Set{place}, {name} offers {Roads("roads")}{through}{(f.Count > 0 ? (through != "" ? ", with " : " with ") + And(f) : "")}, where {skill} {(skill.Contains(" and ") ? "are" : "is")} essential.");
                    if (land.Count > 0) all.Add($"{Upper(And(land))} surround the {Roads("roads")} of {name}{place}{(f.Count > 0 ? ", with " + And(f) : "")}, a challenge that calls for {skill}.");
                }
        all = all.Distinct().ToList();
        var fit = all.Where(t => t.Length is >= PresentationProject.MinDescription and <= PresentationProject.MaxDescription).ToList();
        if (fit.Count == 0) return all.OrderBy(t => Math.Max(PresentationProject.MinDescription - t.Length, t.Length - PresentationProject.MaxDescription)).First();
        // neighbours in the list are alike: step through it so that the next one reads differently
        var step = 7;
        while (Gcd(step, fit.Count) != 1) step++;
        return fit[(int)((long)turn * step % fit.Count)];
    }

    static int Gcd(int a, int b) => b == 0 ? a : Gcd(b, a % b);
    static string Upper(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];
}
