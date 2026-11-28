using System.Globalization;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Carries a game update's changes to the stock cars over to a mod car made from one of them. Mod cars start as a
/// copy of a stock car's settings and change some; the update retunes the stock cars (2026-11-19: a new power-steering
/// model, steering mass and damper, FFB scale, diffs, for the new tyre model). So, from <see cref="StockCars"/>:
/// <list type="bullet">
/// <item>the stock car the mod was made from is the one, in the mod's build, with the most settings the same;</item>
/// <item>a setting the update changed on that car (or added, or removed) that the mod has as the stock car had it
/// goes the way the stock car went;</item>
/// <item>a setting the mod has its own value for is kept: the update can't say what the modder would make of it.</item>
/// </list>
/// Nothing is made up: every value set is the stock car's, in the current build.
/// </summary>
internal static class CarUpdate
{
    /// <summary>Share of the settings that must be the same for a stock car to count as the mod's source.</summary>
    public const double MinScore = 0.7;
    /// <summary>The source must stand out from the next stock car by this much, or it is not told apart.</summary>
    public const double MinLead = 0.1;

    public sealed record Source(string Car, double Score, string? Next, double NextScore);

    public static Source? FindSource(Dictionary<string, string> mod, Dictionary<string, Dictionary<string, string>> stock)
    {
        var scores = stock.Select(kv =>
        {
            var same = mod.Count(m => kv.Value.TryGetValue(m.Key, out var v) && v == m.Value);
            var all = mod.Keys.Union(kv.Value.Keys).Count();
            return (Car: kv.Key, Score: all == 0 ? 0 : (double)same / all);
        }).OrderByDescending(x => x.Score).ToList();
        if (scores.Count == 0) return null;
        return new Source(scores[0].Car, scores[0].Score, scores.Count > 1 ? scores[1].Car : null, scores.Count > 1 ? scores[1].Score : 0);
    }

    public static bool Clear(Source s) => s.Score >= MinScore && s.Score - s.NextScore >= MinLead;

    /// <summary>Applies the stock car's changes to one car object (already fitted to the current layout).</summary>
    /// <param name="modOld">the mod's settings as it shipped (old layout).</param>
    /// <returns>how many settings were changed.</returns>
    public static int Apply(UAsset a, NormalExport e, Dictionary<string, string> modOld, Dictionary<string, string> stockOld,
        Dictionary<string, string> stockNew, List<string> notes, List<string> kept)
    {
        int n = 0;
        var type = e.GetExportClassType().ToString();
        foreach (var path in stockOld.Keys.Union(stockNew.Keys).OrderBy(p => p, StringComparer.Ordinal))
        {
            stockOld.TryGetValue(path, out var was);
            stockNew.TryGetValue(path, out var now);
            if (was == now) continue; // the update didn't change it
            modOld.TryGetValue(path, out var mine);
            if (mine != was)
            {
                if (Settable(a, type, path)) kept.Add($"{path} = {mine ?? "(game default)"}: the mod's own (the stock car went {was ?? "(default)"} → {now ?? "(default)"}), kept");
                continue;
            }
            if (path.Contains('[')) { kept.Add($"{path}: in a list, not carried over (the stock car went {was ?? "(default)"} → {now ?? "(default)"})"); continue; }
            if (Set(a, e.Data, type, path.Split('.'), 0, now))
            {
                n++;
                notes.Add($"{path}: {was ?? "(default)"} → {now ?? "(game default)"}, as on the stock car");
            }
            else if (now != null) kept.Add($"{path}: can't be set ({now} on the stock car), left");
        }
        return n;
    }

    static bool Settable(UAsset a, string type, string path)
    {
        if (path.Contains('[')) return false;
        var segs = path.Split('.');
        for (int i = 0; i < segs.Length; i++)
        {
            var sp = ModConvert.Schema(a, type)?.FirstOrDefault(x => x.Name == segs[i]);
            if (sp == null) return false;
            if (i == segs.Length - 1) return true;
            if (sp.PropertyData is not UsmapStructData sd) return false;
            type = sd.StructType;
        }
        return false;
    }

    /// <summary>Sets (or, value null, removes: the game default then) one setting, creating the structs on the way.</summary>
    static bool Set(UAsset a, List<PropertyData> list, string type, string[] segs, int i, string? value)
    {
        var name = segs[i];
        var sp = ModConvert.Schema(a, type)?.FirstOrDefault(x => x.Name == name);
        if (sp == null) return false;
        var have = list.FirstOrDefault(p => p.Name.ToString() == name);
        if (i < segs.Length - 1)
        {
            if (sp.PropertyData is not UsmapStructData sd) return false;
            if (have is not StructPropertyData st)
            {
                if (have != null) return false;
                if (value == null) return true; // the struct isn't set: the member has its default already
                st = new StructPropertyData(Name(a, name), Name(a, sd.StructType)) { Value = [] };
                list.Add(st);
            }
            else if (st.Value.Count == 1 && st.Value[0].Name.ToString() == name) return false; // a native struct: not by member
            return Set(a, st.Value, sd.StructType, segs, i + 1, value);
        }
        if (value == null)
        {
            if (have != null) list.Remove(have);
            return true;
        }
        PropertyData? p = sp.PropertyData.Type switch
        {
            EPropertyType.FloatProperty when float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) => new FloatPropertyData(Name(a, name)) { Value = f },
            EPropertyType.DoubleProperty when double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) => new DoublePropertyData(Name(a, name)) { Value = d },
            EPropertyType.IntProperty when int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) => new IntPropertyData(Name(a, name)) { Value = v },
            EPropertyType.BoolProperty when value is "true" or "false" => new BoolPropertyData(Name(a, name)) { Value = value == "true" },
            EPropertyType.NameProperty => new NamePropertyData(Name(a, name)) { Value = Name(a, value) },
            EPropertyType.StrProperty => new StrPropertyData(Name(a, name)) { Value = new FString(value) },
            _ => null,
        };
        if (p == null) return false;
        if (have != null) list[list.IndexOf(have)] = p; else list.Add(p);
        return true;
    }

    static FName Name(UAsset a, string s)
    {
        a.AddNameReference(new FString(s));
        return new FName(a, s);
    }
}
