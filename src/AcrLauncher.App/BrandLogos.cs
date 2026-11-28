using System.Text.RegularExpressions;
using Avalonia.Media;
using Avalonia.Platform;

namespace AcrLauncher.App;

/// <summary>
/// Logos for brands the game has no logo of its own for (Assets/BrandLogos: Simple Icons, CC0, one 24×24 path each).
/// Matched on the brand's name or row, letters and digits only ("SEAT" → seat, "Mitsubishi" → mitsubishi).
/// </summary>
public static partial class BrandLogos
{
    static readonly Dictionary<string, Geometry?> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static Geometry? Find(string brand)
    {
        var slug = Slug(brand);
        if (slug == "") return null;
        lock (Cache)
        {
            if (Cache.TryGetValue(slug, out var g)) return g;
            return Cache[slug] = Load(slug);
        }
    }

    static string Slug(string s) => new(s.Where(char.IsAsciiLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    static Geometry? Load(string slug)
    {
        try
        {
            var uri = new Uri($"avares://AcrLauncher/Assets/BrandLogos/{slug}.svg");
            if (!AssetLoader.Exists(uri)) return null;
            using var r = new StreamReader(AssetLoader.Open(uri));
            return PathData().Match(r.ReadToEnd()) is { Success: true } m ? Geometry.Parse(Spaced(m.Groups[1].Value)) : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// SVG path data with every number and flag on its own: minified paths pack arc flags ("a1 1 0 011 1": large-arc 0,
    /// sweep 1, then x 1) and numbers ("1.5.5", "2-3"), which a strict parser misreads.
    /// </summary>
    internal static string Spaced(string d)
    {
        var o = new System.Text.StringBuilder();
        char cmd = ' ';
        int arg = 0, i = 0;
        while (i < d.Length)
        {
            var c = d[i];
            if (char.IsWhiteSpace(c) || c == ',') { i++; continue; }
            if (char.IsAsciiLetter(c) && c is not ('e' or 'E')) { cmd = c; arg = 0; o.Append(c).Append(' '); i++; continue; }
            // arcs: 7 values per segment, the 4th and 5th are one-digit flags
            if (cmd is 'a' or 'A' && arg % 7 is 3 or 4) { o.Append(c).Append(' '); arg++; i++; continue; }
            var start = i;
            if (d[i] is '+' or '-') i++;
            bool dot = false, exp = false;
            while (i < d.Length)
            {
                var ch = d[i];
                if (char.IsAsciiDigit(ch)) i++;
                else if (ch == '.' && !dot && !exp) { dot = true; i++; }
                else if (ch is 'e' or 'E' && !exp) { exp = true; i++; if (i < d.Length && d[i] is '+' or '-') i++; }
                else break;
            }
            if (i == start) { i++; continue; } // a stray character: skipped
            o.Append(d, start, i - start).Append(' ');
            arg++;
        }
        return o.ToString().TrimEnd();
    }

    [GeneratedRegex(@"<path[^>]*\sd=""([^""]+)""")]
    private static partial Regex PathData();
}
