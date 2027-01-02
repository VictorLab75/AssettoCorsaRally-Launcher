using System.Globalization;
using System.Text;

namespace AcrLauncher.Core;

/// <summary>What the search boxes go by: every word typed must be in the text, whatever its case and accents
/// ("citroen" finds Citroën).</summary>
public static class TextSearch
{
    public static string Fold(string text)
    {
        var sb = new StringBuilder(text.Length);
        foreach (var c in text.Normalize(NormalizationForm.FormD))
            if (CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    static string[] Words(string query) => Fold(query).Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    /// <summary>True when every word of the query is in the text (an empty query: always).</summary>
    public static bool Matches(string text, string query)
    {
        var words = Words(query);
        if (words.Length == 0) return true;
        var t = Fold(text);
        return words.All(w => t.Contains(w, StringComparison.Ordinal));
    }

    /// <summary>How well a name answers the query, best first: 0 it starts with it, 1 one of its words does, 2 it has it
    /// somewhere, 3 only the rest of the text (<paramref name="more"/>) does; null when the words aren't all there.</summary>
    public static int? Rank(string name, string more, string query)
    {
        if (!Matches(name + " " + more, query)) return null;
        var q = string.Join(' ', Words(query));
        var n = Fold(name);
        return n.StartsWith(q, StringComparison.Ordinal) ? 0 : (" " + n).Contains(" " + q, StringComparison.Ordinal) ? 1
            : Words(query).All(w => n.Contains(w, StringComparison.Ordinal)) ? 2 : 3;
    }
}
