using System.Security.Cryptography;
using System.Text;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// A fingerprint of how a set of classes is laid out in a build's mappings: every property (name, index, type), the
/// parent classes, every struct and enum they hold, down to the end, and the package versions the mappings give
/// unversioned packages. Two builds with the same fingerprint read a package of those classes the same way
/// (<see cref="AcrLauncher.Core.ModFixes.Entry.Layout"/>).
/// </summary>
public static class UsmapLayouts
{
    /// <summary>Null when a class isn't in the mappings, or comes from a game blueprint (its layout lives in the game's
    /// packages, which every update replaces).</summary>
    public static string? Hash(Usmap u, IEnumerable<string> classes)
    {
        var memo = new Dictionary<string, string?>(StringComparer.Ordinal);
        var sb = new StringBuilder();
        sb.Append(u.FileVersionUE4).Append('|').Append(u.FileVersionUE5).Append('|');
        foreach (var cv in u.CustomVersionContainer ?? []) sb.Append(cv.Key).Append(':').Append(cv.Version).Append(',');
        foreach (var c in classes.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            if (Schema(u, c, memo, []) is not { } s) return null;
            sb.Append('\n').Append(s);
        }
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    static string? Schema(Usmap u, string name, Dictionary<string, string?> memo, HashSet<string> open)
    {
        if (memo.TryGetValue(name, out var done)) return done;
        if (!open.Add(name)) return "@" + name; // a struct that holds itself (through an array): named, not unrolled
        string? r = null;
        if (u.Schemas.TryGetValue(name, out var s) && !s.FromAsset)
        {
            var sb = new StringBuilder(name).Append('{');
            if (!string.IsNullOrEmpty(s.SuperType))
            {
                if (Schema(u, s.SuperType, memo, open) is not { } sup) { open.Remove(name); memo[name] = null; return null; }
                sb.Append(":").Append(sup).Append(';');
            }
            sb.Append(s.PropCount).Append(';');
            foreach (var p in s.Properties.OrderBy(kv => kv.Key).Select(kv => kv.Value))
            {
                sb.Append(p.Name).Append('/').Append(p.SchemaIndex).Append('/').Append(p.ArrayIndex).Append('/').Append(p.ArraySize).Append('=');
                if (Type(u, p.PropertyData, memo, open) is not { } t) { open.Remove(name); memo[name] = null; return null; }
                sb.Append(t).Append(';');
            }
            r = sb.Append('}').ToString();
        }
        open.Remove(name);
        memo[name] = r;
        return r;
    }

    static string? Type(Usmap u, UsmapPropertyData d, Dictionary<string, string?> memo, HashSet<string> open)
    {
        switch (d)
        {
            case UsmapStructData sd:
                return Schema(u, sd.StructType, memo, open) is { } s ? "S(" + s + ")" : null;
            case UsmapArrayData ad:
                return Type(u, ad.InnerType, memo, open) is { } i ? d.Type + "(" + i + ")" : null;
            case UsmapMapData md:
                return Type(u, md.InnerType, memo, open) is { } k && Type(u, md.ValueType, memo, open) is { } v ? "M(" + k + "," + v + ")" : null;
            case UsmapEnumData ed:
                var inner = ed.InnerType != null ? Type(u, ed.InnerType, memo, open) : "";
                var values = u.EnumMap != null && u.EnumMap.TryGetValue(ed.Name, out var en) ? string.Join(",", en.Values.Select(kv => kv.Key + "=" + kv.Value)) : "";
                return $"E({ed.Name}:{inner}:{(ed.Values != null ? string.Join(",", ed.Values) : "")}:{values})";
            default:
                return d.Type.ToString();
        }
    }
}
