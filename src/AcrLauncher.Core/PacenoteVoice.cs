using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>A word of the game heard in speech. <see cref="Replaced"/>: what was said was too far from any game word,
/// so the closest one took its place.</summary>
public sealed record VoiceWord(string Token, string Heard, bool Replaced);

/// <summary>Turns spoken text ("left three tightens, one hundred") into the game's pacenote words. Each game word's
/// spoken form comes from its row name (Left3 → "left three", LeftHP → "left hairpin", Dist100 → "one hundred");
/// every part of what was said ends up as the closest game word.</summary>
public sealed partial class PacenoteVoice
{
    /// <summary>Categories that aren't spoken calls: countdown, results, pauses.</summary>
    public static readonly string[] Skipped = ["Pauses", "Events", "None", "Numbers"];

    /// <summary>Above this share of letters changed, a heard word counts as replaced.</summary>
    public const double CloseEnough = 0.2;

    static readonly HashSet<string> Fillers = ["uh", "um", "er", "erm", "ah", "hmm", "mm", "okay", "ok", "so"];

    readonly List<(string Token, string Spoken, string Key, int Words)> _bank = [];
    readonly int _maxWords;

    public PacenoteVoice(IEnumerable<(string Token, string Category)> tokens)
    {
        var seen = new HashSet<string>();
        foreach (var (token, category) in tokens)
        {
            if (Skipped.Contains(category)) continue;
            foreach (var spoken in SpokenForms(token))
            {
                var key = Key(spoken);
                if (key.Length == 0 || !seen.Add(key)) continue; // first row wins (Short before ShortMale)
                _bank.Add((token, spoken, key, spoken.Split(' ').Length));
            }
        }
        _maxWords = _bank.Count == 0 ? 1 : _bank.Max(b => b.Words) + 1;
    }

    public int Count => _bank.Count;

    /// <summary>The spoken form of each game word, for Whisper's prompt and the word list.</summary>
    public IEnumerable<(string Token, string Spoken)> Spoken => _bank.Select(b => (b.Token, b.Spoken));

    /// <summary>A short sample of the game's words, given to Whisper so it leans towards them.</summary>
    public string Prompt()
    {
        var pick = new[] { "Left3", "Right4", "Tightens", "Dist100", "OverCrest", "LeftHP", "DontCut", "Caution", "Into", "Opens", "Dist40", "KeepIn", "Jump", "Bumps", "Square" };
        var words = pick.Select(t => _bank.FirstOrDefault(b => b.Token == t).Spoken).Where(s => s != null);
        return "Rally pacenotes: " + string.Join(", ", words) + ".";
    }

    /// <summary>The spoken forms of a row name: camel case and digits split, digits and HP spelled out.</summary>
    public static IEnumerable<string> SpokenForms(string token)
    {
        var dist = DistRx().Match(token);
        if (dist.Success)
        {
            var n = int.Parse(dist.Groups[1].Value, CultureInfo.InvariantCulture);
            yield return NumberWords(n, false);
            if (n > 100 && n % 100 != 0) yield return NumberWords(n, true);
            yield break;
        }
        var parts = PartRx().Matches(token).Select(m => m.Value).ToList();
        if (parts.Count == 0) yield break;
        if (parts.Count > 1 && parts[^1] == "Male") parts.RemoveAt(parts.Count - 1); // ShortMale: the male voice's "short"
        var words = parts.Select(p =>
            p.All(char.IsDigit) ? NumberWords(int.Parse(p, CultureInfo.InvariantCulture), false) :
            p == "HP" ? "hairpin" : p.ToLowerInvariant());
        yield return string.Join(' ', words);
    }

    /// <summary>Speech text to words: lower case, no punctuation, digits spelled out ("100" → "one hundred").</summary>
    public static List<string> Words(string text)
    {
        var t = text.ToLowerInvariant().Replace("'", "").Replace("’", "");
        t = StopRx().Replace(t, " | "); // a comma or full stop ends a run of words: "tightens to, one hundred"
        t = WordRx().Replace(t, " ");
        t = DigitRx().Replace(t, m => " " + NumberWords(int.Parse(m.Value.Length > 6 ? m.Value[..6] : m.Value, CultureInfo.InvariantCulture), false) + " ");
        var raw = t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(w => !Fillers.Contains(w)).ToList();
        for (var i = 0; i < raw.Count; i++)
        {
            if (raw[i] is "write" or "rite" or "wright") raw[i] = "right";
            // a number after left / right / tighten heard as its sound-alike: "left too", "right for"; not when a
            // number follows ("tightens to three")
            else if (i > 0 && raw[i - 1] is "left" or "right" or "tighten" or "tightens" && SoundAlike.TryGetValue(raw[i], out var n)
                     && !(i + 1 < raw.Count && Array.IndexOf(Ones, raw[i + 1]) > 0))
                raw[i] = n;
        }
        var words = raw.Where(w => w != "|").ToList();
        return words;
    }

    static readonly Dictionary<string, string> SoundAlike = new()
    {
        ["won"] = "one", ["to"] = "two", ["too"] = "two", ["tu"] = "two", ["free"] = "three", ["tree"] = "three",
        ["for"] = "four", ["fore"] = "four", ["fife"] = "five", ["sicks"] = "six", ["sex"] = "six",
    };

    /// <summary>The game words for what was said. Every word heard is used: a far-off one is replaced by the closest
    /// game word (<see cref="VoiceWord.Replaced"/>).</summary>
    public List<VoiceWord> Match(string text)
    {
        var words = Words(text);
        var n = words.Count;
        var result = new List<VoiceWord>();
        if (n == 0 || _bank.Count == 0) return result;
        // best[i]: the cheapest way to read words[0..i); a word read costs its letter changes plus 1 per game word, so
        // "over crest" is one word (OverCrest), not Over + Crest
        var best = new double[n + 1];
        var from = new int[n + 1];
        var pick = new int[n + 1];
        Array.Fill(best, double.MaxValue);
        best[0] = 0;
        for (var i = 0; i < n; i++)
        {
            if (best[i] == double.MaxValue) continue;
            for (var len = 1; len <= _maxWords && i + len <= n; len++)
            {
                var heard = string.Concat(words.Skip(i).Take(len));
                var (b, d) = Closest(heard);
                // more words heard than the game word has costs extra, so a stray word isn't swallowed by its neighbour;
                // a far-off reading costs a lot per word, so the words that were said right stay as they are
                var far = d > CloseEnough * Math.Max(heard.Length, _bank[b].Key.Length);
                var cost = best[i] + d + 1 + 2 * Math.Max(0, len - _bank[b].Words) + (far ? 10 * len : 0);
                if (cost < best[i + len]) { best[i + len] = cost; from[i + len] = i; pick[i + len] = b; }
            }
        }
        for (var at = n; at > 0; at = from[at])
        {
            var b = _bank[pick[at]];
            var heard = string.Join(' ', words.Skip(from[at]).Take(at - from[at]));
            var key = Key(heard);
            var d = Distance(key, b.Key);
            result.Add(new VoiceWord(b.Token, heard, d > CloseEnough * Math.Max(key.Length, b.Key.Length)));
        }
        result.Reverse();
        return result;
    }

    (int Index, int Distance) Closest(string heard)
    {
        int bi = 0, bd = int.MaxValue;
        for (var i = 0; i < _bank.Count; i++)
        {
            var key = _bank[i].Key;
            if (Math.Abs(key.Length - heard.Length) >= bd) continue;
            var d = Distance(heard, key, bd);
            if (d < bd) { bd = d; bi = i; if (d == 0) break; }
        }
        return (bi, bd);
    }

    static string Key(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) if (char.IsLetter(c)) sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    /// <summary>Letters added, removed or changed between two words (Levenshtein), stopping early above <paramref name="cap"/>.</summary>
    internal static int Distance(string a, string b, int cap = int.MaxValue)
    {
        var prev = new int[b.Length + 1];
        var cur = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;
        for (var i = 1; i <= a.Length; i++)
        {
            cur[0] = i;
            var low = cur[0];
            for (var j = 1; j <= b.Length; j++)
            {
                cur[j] = Math.Min(Math.Min(prev[j] + 1, cur[j - 1] + 1), prev[j - 1] + (a[i - 1] == b[j - 1] ? 0 : 1));
                if (cur[j] < low) low = cur[j];
            }
            if (low >= cap) return cap;
            (prev, cur) = (cur, prev);
        }
        return prev[b.Length];
    }

    static readonly string[] Ones = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen"];
    static readonly string[] Tens = ["", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety"];

    /// <summary>A number in English words; <paramref name="and"/> puts "and" after the hundreds (one hundred and fifty).</summary>
    public static string NumberWords(int n, bool and)
    {
        if (n < 20) return Ones[n];
        if (n < 100) return Tens[n / 10] + (n % 10 == 0 ? "" : " " + Ones[n % 10]);
        if (n < 1000)
            return Ones[n / 100] + " hundred" + (n % 100 == 0 ? "" : (and ? " and " : " ") + NumberWords(n % 100, false));
        return NumberWords(n / 1000, false) + " thousand" + (n % 1000 == 0 ? "" : " " + NumberWords(n % 1000, and));
    }

    [GeneratedRegex(@"^Dist(\d+)$")] private static partial Regex DistRx();
    [GeneratedRegex(@"[A-Z]+(?![a-z])|[A-Z]?[a-z]+|\d+")] private static partial Regex PartRx();
    [GeneratedRegex(@"[^a-z0-9|]+")] private static partial Regex WordRx();
    [GeneratedRegex(@"[,.;:!?]+")] private static partial Regex StopRx();
    [GeneratedRegex(@"\d+")] private static partial Regex DigitRx();
}
