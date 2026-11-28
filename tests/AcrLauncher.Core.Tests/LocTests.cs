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

    /// <summary>Every key the window ({vm:T '…'}) and the code (L.T / L.F / L.N string literals) look up.</summary>
    static HashSet<string> UsedKeys()
    {
        var keys = new HashSet<string>();
        void Add(string k) { if (k.Any(char.IsAsciiLetter)) keys.Add(k); }
        var src = SrcDir();
        foreach (var f in Directory.EnumerateFiles(src, "*.axaml", SearchOption.AllDirectories))
            foreach (Match m in Regex.Matches(File.ReadAllText(f), @"\{vm:T '((?:\\'|[^'])*)'(, Short=True)?\}"))
                Add((m.Groups[1].Value + (m.Groups[2].Success ? " (short)" : "")).Replace("\\'", "'").Replace("&amp;", "&").Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\""));
        foreach (var f in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
        {
            if (f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") || f.EndsWith("Strings.fr.cs") || f.EndsWith("Loc.cs")) continue;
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

    [Fact]
    public void Every_text_the_launcher_shows_has_a_French_translation()
    {
        var keys = UsedKeys();
        Assert.True(keys.Count > 300, $"only {keys.Count} keys found: is the scan still finding the sources?");
        var missing = keys.Where(k => !Strings.French.ContainsKey(k)).OrderBy(k => k).ToList();
        Assert.True(missing.Count == 0, "No French for:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void French_keeps_every_placeholder_of_the_English()
    {
        static List<string> Holes(string s) => Regex.Matches(s, @"\{\d+(:[^}]*)?\}").Select(m => m.Value).OrderBy(x => x).ToList();
        foreach (var (en, fr) in Strings.French)
            Assert.True(Holes(en).SequenceEqual(Holes(fr)), $"placeholders differ: \"{en}\" → \"{fr}\"");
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
