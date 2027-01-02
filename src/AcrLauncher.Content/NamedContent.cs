using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>Puts the user's names (<see cref="NameEdits"/>) on the cars and stages the reader found. The rows stay the
/// game's, so setups, quick launch and results still match.</summary>
public static class NamedContent
{
    public static string BrandOf(CarEntry c) => c.ManufacturerName != "" ? c.ManufacturerName : c.Manufacturer;
    public static string ClassOf(CarEntry c) => c.ClassName != "" ? c.ClassName : c.Class;

    /// <summary>A car's name with its manufacturer in front ("206 WRC" → "Peugeot 206 WRC"). A name that has it already
    /// stays ("LF Toyota GR Yaris"), as one that starts with another manufacturer's (a mod filed under the wrong one).</summary>
    public static string FullName(string name, string brand, IEnumerable<string>? brands = null)
    {
        static string Key(string s) => " " + string.Join(' ', TextSearch.Fold(s).Split([' ', '-'], StringSplitOptions.RemoveEmptyEntries)) + " ";
        if (brand.Trim() == "" || name.Trim() == "") return name;
        var n = Key(name);
        if (n.Contains(Key(brand), StringComparison.Ordinal)) return name;
        if ((brands ?? []).Any(b => b.Trim() != "" && n.StartsWith(Key(b), StringComparison.Ordinal))) return name;
        if (Key(brand) == " volkswagen " && n.StartsWith(" vw ", StringComparison.Ordinal)) return brand + name.Trim()[2..];
        return brand + " " + name;
    }

    /// <summary>The rally row the launcher puts stages without a menu entry in ("Mod stages").</summary>
    public const string MadeRally = StageEntries.Location;

    /// <summary>What a stage's rally name and country are kept under: its rally, else (a mod stage without one) its main stage.</summary>
    public static string RallyKey(StageEntry s) => s.LocationRow != "" ? s.LocationRow : s.TrackRow;

    public static List<CarEntry> Cars(IEnumerable<CarEntry> cars, IReadOnlyDictionary<string, string> names)
    {
        var list = cars.Select(c => c with
        {
            Name = NameEdits.Get(names, NameEdits.Car(c.Row), c.Name),
            ManufacturerName = NameEdits.Get(names, NameEdits.CarBrand(c.Row), NameEdits.Get(names, NameEdits.Brand(c.Manufacturer), BrandOf(c))),
            ClassName = NameEdits.Get(names, NameEdits.CarClass(c.Row), NameEdits.Get(names, NameEdits.Class(c.Class), ClassOf(c))),
        }).ToList();
        // a car moved to another class sorts with that class
        bool Moved(CarEntry c) => names.ContainsKey(NameEdits.CarClass(c.Row));
        var order = list.Where(c => !Moved(c)).GroupBy(c => c.ClassName, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Min(c => c.ClassOrder), StringComparer.OrdinalIgnoreCase);
        return list.Select(c => Moved(c) && order.TryGetValue(c.ClassName, out var o) ? c with { ClassOrder = o } : c).ToList();
    }

    /// <param name="flags">The game's countries by name, with their flags: a country typed by the user gets its flag
    /// when the game has it, and none otherwise (never the old country's).</param>
    public static StageEntry Stage(StageEntry s, IReadOnlyDictionary<string, string> names, IReadOnlyDictionary<string, ContentImage> flags)
    {
        var key = RallyKey(s);
        var country = NameEdits.Get(names, NameEdits.Country(key), s.CountryName);
        var images = s.Images;
        if (country != s.CountryName)
        {
            var l = s.Images.Where(i => i.Kind != "Flag").ToList();
            if (flags.TryGetValue(country, out var flag)) l.Add(flag);
            images = l;
        }
        return s with
        {
            StageName = NameEdits.Get(names, NameEdits.Stage(s.Row), s.StageName),
            TrackName = NameEdits.Get(names, NameEdits.Track(s.TrackRow), s.TrackName),
            LocationName = NameEdits.Get(names, NameEdits.Rally(key), s.LocationName),
            CountryName = country,
            Images = images,
        };
    }
}
