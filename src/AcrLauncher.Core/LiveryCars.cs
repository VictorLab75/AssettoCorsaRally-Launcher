using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>Which car a livery is for, from what it is called. <c>Car</c>: the one that fits best (null: none, or several
/// do); <c>Sure</c>: its name is spelled out, else it is a guess to check; <c>Fit</c>: every car the names fit.</summary>
public sealed record CarFound(string? Car, bool Sure, IReadOnlyList<string> Fit)
{
    public static readonly CarFound None = new(null, false, []);
}

/// <summary>
/// Reads the car in the names around a livery ("Skoda Fabia 2024", "delta-s4-evo2-martini.zip"), for the liveries that
/// don't sit in a folder called like one of the game's. A car's words come from its folder's name and its title: its
/// model's (fabia, s4, 206) say which car it is, its brand alone only hints at it, and what many cars have (Rally2, WRC,
/// Evo 2) only tells two that fit as well apart, as a guess.
/// </summary>
public static partial class LiveryCars
{
    static readonly HashSet<string> Common = new(StringComparer.Ordinal)
    {
        "rally", "rallye", "wrc", "gr", "group", "gruppe", "hf", "rs", "gt", "gti", "gtir", "ii", "iii", "iv", "vi", "vii", "viii", "ix",
        "kit", "car", "maxi", "full", "build", "evo", "evolution", "evoluzione", "turbo", "four", "sport", "coupe", "test", "mod",
        "version", "team", "racing", "livery", "stage", "junior", "abarth",
    };

    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")] private static partial Regex Atoms();
    /// <summary>A class or a version: another one than the car's says the livery may be for another car.</summary>
    [GeneratedRegex(@"^(rally[1-5]|wrc|r5|s2000|gr[1-5abns]|evo\d+)$")] private static partial Regex ClassWord();

    static string Plain(string s)
    {
        var b = new StringBuilder(s.Length);
        foreach (var c in s.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) b.Append(c);
        return b.ToString();
    }

    static bool IsNumber(string s) => char.IsAsciiDigit(s[0]);

    /// <summary>A car's own words: "LanciaDeltaS4Evo2" → lancia, delta, s4, evo2.</summary>
    static IEnumerable<string> WordsOf(string name)
    {
        // "Hyundaii20N", the game's own spelling, is a Hyundai i20
        var a = Atoms().Matches(Plain(name).Replace("Hyundaii20", "Hyundai I20")).Select(m => m.Value.ToLowerInvariant()).ToList();
        for (int i = 0; i < a.Count; i++)
        {
            // a short word and the number after it are one: s4, a110, evo2, gta1300; "peugeot 306" are two
            if (!IsNumber(a[i]) && i + 1 < a.Count && IsNumber(a[i + 1]) && (a[i].Length <= 3 || a[i] == "rally" && a[i + 1].Length == 1)) { yield return a[i] + a[i + 1]; i++; }
            else yield return a[i];
        }
    }

    /// <summary>What a name says: its words, and each with the next one ("Evo 2" is also "evo2").</summary>
    static HashSet<string> Read(string name)
    {
        var a = Atoms().Matches(Plain(name)).Select(m => m.Value.ToLowerInvariant()).ToList();
        var all = new HashSet<string>(a, StringComparer.Ordinal);
        for (int i = 0; i + 1 < a.Count; i++) all.Add(a[i] + a[i + 1]);
        return all;
    }

    static bool IsCommon(string w) => w.Length == 1 || Common.Contains(w) || Common.Contains(w.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9')) && !IsNumber(w)
        || ClassWord().IsMatch(w) || IsNumber(w) && w.Length == 4;

    /// <param name="names">from the nearest to the livery (its folder) to the furthest (the archive): the first that names
    /// one car wins, one that fits several is settled by the next ones.</param>
    /// <param name="title">a car folder's name as players know it ("Mitsubishi Lancer Evo VIII").</param>
    public static CarFound Find(IEnumerable<string> names, IReadOnlyList<string> cars, Func<string, string?>? title = null)
    {
        var known = cars.Select(c =>
        {
            var id = WordsOf(c).ToList();
            var t = title?.Invoke(c) is { Length: > 0 } s ? WordsOf(s).ToList() : [];
            var brand = new HashSet<string>(id.Take(1).Concat(t.Take(1)), StringComparer.Ordinal);
            if (id.Count > 1 && id[0] == "alfa") { brand.Add("romeo"); }
            return (Car: c, Brand: brand, Words: id.Concat(t).Distinct().Where(w => !brand.Contains(w)).ToList());
        }).ToList();

        var fit = known.Select(k => k.Car).ToList();
        CarFound found = CarFound.None;
        foreach (var name in names.Where(n => n.Length > 0))
        {
            var said = Read(name);
            var flat = string.Concat(Atoms().Matches(Plain(name)).Select(m => m.Value)).ToLowerInvariant();
            // a long word also counts inside another ("skodafabia.zip")
            bool Says(string w) => said.Contains(w) || w.Length >= 5 && flat.Contains(w, StringComparison.Ordinal);
            var scored = known.Where(k => fit.Contains(k.Car)).Select(k =>
            {
                var hits = k.Words.Where(Says).ToList();
                var own = hits.Where(w => !IsCommon(w)).ToList();
                return (k.Car, Own: own.Count, Brand: k.Brand.Any(Says), Common: hits.Count - own.Count, Long: own.Any(w => w.Length >= 4), k.Words);
            }).Where(x => x.Own > 0 || x.Brand).ToList();
            if (scored.Count == 0) continue;
            // the most of the model's words, then the brand
            var top = scored.Max(x => (x.Own, x.Brand));
            var best = scored.Where(x => (x.Own, x.Brand) == top).ToList();
            var all = best.Select(x => x.Car).ToList();
            if (best.Count > 1)
            {
                // told apart by what many cars have (Evo 2): a guess
                var most = best.Max(x => x.Common);
                var one = best.Where(x => x.Common == most).ToList();
                fit = all;
                found = new CarFound(one.Count == 1 ? one[0].Car : found.Car is { } was && all.Contains(was) ? was : null, false, all);
                continue;
            }
            var b = best[0];
            var otherClass = said.Any(w => ClassWord().IsMatch(w) && !b.Words.Any(x => x.StartsWith(w, StringComparison.Ordinal)));
            return new CarFound(b.Car, b.Own > 0 && (b.Brand || b.Long) && !otherClass, all);
        }
        return found;
    }

    /// <summary>The car folder of one of the game's livery templates: they aren't always spelled the same
    /// ("LanciaDeltaS4GroupB" → "LanciaDeltaS4", "Peugeot306IIMaxi" → "Peugeot306IIMaxiKitCar").</summary>
    public static string? OfTemplate(string template, IReadOnlyList<string> cars) =>
        Liveries.MatchCar(template, cars)
        ?? cars.Where(c => c.StartsWith(template, StringComparison.OrdinalIgnoreCase) || template.StartsWith(c, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(c => c.Length).FirstOrDefault();
}
