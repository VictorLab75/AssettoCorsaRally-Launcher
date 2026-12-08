using System.Text.RegularExpressions;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class LocTests
{
    static string SrcDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d != null && !File.Exists(Path.Combine(d.FullName, "AcrLauncher.sln"))) d = d.Parent;
        return Path.Combine(d?.FullName ?? throw new DirectoryNotFoundException("AcrLauncher.sln"), "src");
    }

    const string Lit = @"(?<!\$)""((?:\\.|[^""\\])*)""";

    static string Unescape(string s) => Regex.Unescape(s);

    /// <summary>Every key the window ({vm:T '…'}) and the code (L.T / L.F / L.N string literals) look up
    /// (in <paramref name="projects"/> only, when given).</summary>
    static HashSet<string> UsedKeys(params string[] projects)
    {
        var keys = new HashSet<string>();
        void Add(string k) { if (k.Any(char.IsAsciiLetter)) keys.Add(k); }
        var src = SrcDir();
        var dirs = projects.Length == 0 ? [src] : projects.Select(p => Path.Combine(src, p)).ToArray();
        IEnumerable<string> Files(string pattern) => dirs.SelectMany(d => Directory.EnumerateFiles(d, pattern, SearchOption.AllDirectories));
        foreach (var f in Files("*.axaml"))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{vm:T '((?:\\'|[^'])*)'(, Short=True)?\}"))
                Add((m.Groups[1].Value + (m.Groups[2].Success ? " (short)" : "")).Replace("\\'", "'").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\""));
        foreach (var f in Files("*.cs"))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || Path.GetFileName(f).StartsWith("Strings.") || f.EndsWith("Loc.cs")) continue;
            var s = File.ReadAllText(f);
            foreach (Match m in Regex.Matches(s, @"\bL\.(T|F|N)\("))
            {
                int i = m.Index + m.Length, depth = 1;
                while (depth > 0 && i < s.Length)
                {
                    var c = s[i];
                    if (c == '"') { var j = i + 1; while (s[j] != '"') j += s[j] == '\\' ? 2 : 1; i = j; }
                    else if (c == '(') depth++;
                    else if (c == ')') depth--;
                    i++;
                }
                var args = s[(m.Index + m.Length)..(i - 1)];
                foreach (Match seq in Regex.Matches(args, Lit + @"(?:\s*\+\s*" + Lit + ")*"))
                    Add(string.Concat(Regex.Matches(seq.Value, Lit).Select(x => Unescape(x.Groups[1].Value))));
            }
        }
        return keys;
    }

    /// <summary>Every language offered but English.</summary>
    public static TheoryData<string> Translated => new(L.Languages.Select(l => l.Code).Where(c => c != "en"));

    static IReadOnlyDictionary<string, string> Table(string code) => code switch
    {
        "fr" => Strings.French, "de" => Strings.German, "es" => Strings.Spanish, "it" => Strings.Italian,
        "pl" => Strings.Polish, "pt-BR" => Strings.Portuguese, "ru" => Strings.Russian, "ja" => Strings.Japanese,
        "zh-Hans" => Strings.Chinese,
        _ => throw new ArgumentException(code),
    };

    [Theory, MemberData(nameof(Translated))]
    public void Every_text_the_launcher_and_table_merger_show_is_translated(string code)
    {
        var keys = UsedKeys();
        Assert.True(keys.Count > 300, $"only {keys.Count} keys found: is the scan still finding the sources?");
        var missing = keys.Where(k => !Table(code).ContainsKey(k)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, $"No {code} for:\n" + string.Join("\n", missing));
    }

    [Theory, MemberData(nameof(Translated))]
    public void Translations_keep_every_placeholder_of_the_English(string code)
    {
        static List<string> Holes(string s) => Regex.Matches(s, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).OrderBy(x => x).ToList();
        foreach (var (en, t) in Table(code))
            Assert.True(Holes(en).SequenceEqual(Holes(t)), $"placeholders differ: \"{en}\" → \"{t}\"");
    }

    [Fact]
    public void Every_language_is_offered_by_both_apps_and_set_by_its_code()
    {
        Assert.Equal(L.Languages, L.MergerLanguages);
        foreach (var (code, _) in L.Languages)
        {
            L.Set(code);
            Assert.Equal(code, L.Language);
            if (code != "en") Assert.NotEqual("Cars", L.T("Cars"));
        }
        L.Set(null);
    }

    [Fact]
    public void Unknown_languages_fall_back_to_English()
    {
        L.Set("xx");
        Assert.Equal("en", L.Language);
        Assert.Equal("Cars", L.T("Cars"));
        Assert.Equal("3 cars", L.N(3, "{0} car", "{0} cars"));
        Assert.Contains(L.Languages, l => l.Code == "fr");
    }
}
