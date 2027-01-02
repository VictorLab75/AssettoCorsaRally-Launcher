using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

/// <summary>
/// Is there a newer launcher? Asks GitHub for the repository's releases (one anonymous request, nothing about the PC is
/// sent but the launcher's version in the User-Agent) and compares versions. Nothing is downloaded: the launcher only
/// shows the release page.
/// </summary>
public static class UpdateCheck
{
    public const string Repo = "VictorLab75/AssettoCorsaRally-Launcher";
    public static string RepoPage => $"https://github.com/{Repo}";
    public static string ReleasesPage => $"https://github.com/{Repo}/releases";
    public static string NewIssuePage => $"https://github.com/{Repo}/issues/new/choose";
    public const string DiscordInvite = "https://discord.gg/EdbkwwVtxc";
    public const string PatreonPage = "https://www.patreon.com/ACRLauncher";
    public static string DiscussionsPage => $"https://github.com/{Repo}/discussions";

    /// <summary>The launcher's version as built ("0.1.0-beta.1"; Directory.Build.props), without the commit suffix.</summary>
    public static string Current { get; } = ReadCurrent();

    static string ReadCurrent()
    {
        var asm = Assembly.GetEntryAssembly() ?? typeof(UpdateCheck).Assembly;
        var info = asm.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info)) return asm.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
        var plus = info.IndexOf('+');
        return plus >= 0 ? info[..plus] : info;
    }

    /// <summary>A pre-release build ("-beta…", "-rc…").</summary>
    public static bool IsPrerelease(string version) => version.Contains('-');

    /// <summary>One release as GitHub's API lists it.</summary>
    public sealed class Release
    {
        [JsonPropertyName("tag_name")] public string Tag { get; set; } = "";
        [JsonPropertyName("name")] public string? Name { get; set; }
        [JsonPropertyName("html_url")] public string Url { get; set; } = "";
        [JsonPropertyName("draft")] public bool Draft { get; set; }
        [JsonPropertyName("prerelease")] public bool Prerelease { get; set; }
        /// <summary>The release notes (GitHub markdown), shown in the launcher's update window.</summary>
        [JsonPropertyName("body")] public string? Body { get; set; }
        [JsonPropertyName("assets")] public Asset[]? Assets { get; set; }
    }

    /// <summary>A file of a release. GitHub works out the digest itself ("sha256:…").</summary>
    public sealed class Asset
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("browser_download_url")] public string Url { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("digest")] public string? Digest { get; set; }
    }

    public sealed record Found(string Version, string Url, string Title, string Notes = "")
    {
        /// <summary>The file for this system, or null: then the update is on the release's page only.</summary>
        public LauncherUpdate.Package? File { get; init; }
    }

    public enum NoteKind { Heading, Bullet, Text }
    public sealed record NoteLine(NoteKind Kind, string Text);

    /// <summary>
    /// The release notes as plain lines for the update window: headings, bullets and text, without the markdown marks
    /// (bold, code, links keep their text). The install steps and the checksum are for the GitHub page (they say
    /// "below"), so their sections and the SHA-256 line are left out.
    /// </summary>
    public static List<NoteLine> ParseNotes(string? markdown)
    {
        var lines = new List<NoteLine>();
        if (string.IsNullOrWhiteSpace(markdown)) return lines;
        static string Plain(string s)
        {
            s = System.Text.RegularExpressions.Regex.Replace(s, @"\[([^\]]*)\]\([^)]*\)", "$1");
            return s.Replace("**", "").Replace("__", "").Replace("`", "").Trim();
        }
        var skip = false;
        foreach (var raw in markdown.Replace("\r", "").Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0) continue;
            if (line.StartsWith('#'))
            {
                var h = Plain(line.TrimStart('#'));
                skip = h.Equals("Install", StringComparison.OrdinalIgnoreCase) || h.Equals("Update", StringComparison.OrdinalIgnoreCase)
                       || h.Equals("Installation", StringComparison.OrdinalIgnoreCase) || h.Equals("How to update", StringComparison.OrdinalIgnoreCase);
                if (!skip && h.Length > 0) lines.Add(new(NoteKind.Heading, h));
                continue;
            }
            if (skip || line.Contains("SHA-256", StringComparison.OrdinalIgnoreCase)) continue;
            var m = System.Text.RegularExpressions.Regex.Match(line, @"^(?:[-*+]|\d+[.)])\s+(.*)$");
            var text = Plain(m.Success ? m.Groups[1].Value : line);
            if (text.Length > 0) lines.Add(new(m.Success ? NoteKind.Bullet : NoteKind.Text, text));
        }
        return lines;
    }

    /// <summary>
    /// The newest release newer than <paramref name="current"/>, or null. Pre-releases count only for a pre-release
    /// launcher (a beta tester hears of the next beta; a release user only of releases).
    /// </summary>
    public static Found? Newest(IEnumerable<Release> releases, string current)
    {
        var pre = IsPrerelease(current);
        Found? best = null;
        foreach (var r in releases)
        {
            if (r.Draft || (r.Prerelease && !pre)) continue;
            var v = r.Tag.TrimStart('v', 'V');
            // tags of the repository's other tools ("tablemerger-0.1.1") aren't the launcher's
            if (v.Length == 0 || !char.IsAsciiDigit(v[0])) continue;
            if (Compare(v, current) <= 0) continue;
            if (best == null || Compare(v, best.Version) > 0)
                best = new Found(v, r.Url, string.IsNullOrWhiteSpace(r.Name) ? "v" + v : r.Name!, r.Body ?? "")
                    { File = LauncherUpdate.PackageOf(r.Assets, v, OperatingSystem.IsWindows()) };
        }
        return best;
    }

    /// <summary>Semantic-version order: 0.1.0-beta.2 &lt; 0.1.0-rc.1 &lt; 0.1.0 &lt; 0.1.1.</summary>
    public static int Compare(string a, string b)
    {
        static (int[] Core, string[] Pre) Parse(string v)
        {
            v = v.Split('+')[0];
            var dash = v.IndexOf('-');
            var core = (dash >= 0 ? v[..dash] : v).Split('.').Select(p => int.TryParse(p, out var n) ? n : 0).ToArray();
            return (core, dash >= 0 ? v[(dash + 1)..].Split('.') : []);
        }
        var (ca, pa) = Parse(a);
        var (cb, pb) = Parse(b);
        for (int i = 0; i < Math.Max(ca.Length, cb.Length); i++)
        {
            var x = i < ca.Length ? ca[i] : 0;
            var y = i < cb.Length ? cb[i] : 0;
            if (x != y) return x.CompareTo(y);
        }
        if (pa.Length == 0 || pb.Length == 0) return pb.Length.CompareTo(pa.Length); // a release is newer than its pre-releases
        for (int i = 0; i < Math.Min(pa.Length, pb.Length); i++)
        {
            var na = int.TryParse(pa[i], out var x);
            var nb = int.TryParse(pb[i], out var y);
            var c = na && nb ? x.CompareTo(y) : na ? -1 : nb ? 1 : string.CompareOrdinal(pa[i], pb[i]);
            if (c != 0) return c;
        }
        return pa.Length.CompareTo(pb.Length);
    }

    /// <summary>Asks GitHub (10 s at most). Null when there is nothing newer; throws when GitHub can't be reached.</summary>
    public static async Task<Found?> CheckAsync(CancellationToken ct = default)
    {
#if DEBUG
        // a whole update tried on this PC: a file like GitHub's answer, its downloads on a local server
        if (Environment.GetEnvironmentVariable("ACRL_UPDATE_FEED") is { Length: > 0 } feed)
        {
            var test = JsonSerializer.Deserialize(await File.ReadAllTextAsync(feed, ct), CoreJson.Default.ReleaseArray) ?? [];
            return Newest(test, Current) is not { } n ? null
                : n with { File = LauncherUpdate.PackageOf(test.First(r => r.Tag.TrimStart('v') == n.Version).Assets, n.Version, OperatingSystem.IsWindows(), "http://127.0.0.1:") };
        }
#endif
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"AcrLauncher/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", ct);
        var list = JsonSerializer.Deserialize(json, CoreJson.Default.ReleaseArray) ?? [];
        return Newest(list, Current);
    }
}
