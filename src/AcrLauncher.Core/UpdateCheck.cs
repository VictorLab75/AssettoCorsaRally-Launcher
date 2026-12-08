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
    }

    public sealed record Found(string Version, string Url, string Title);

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
                best = new Found(v, r.Url, string.IsNullOrWhiteSpace(r.Name) ? "v" + v : r.Name!);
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
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"AcrLauncher/{Current}");
        http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        var json = await http.GetStringAsync($"https://api.github.com/repos/{Repo}/releases?per_page=30", ct);
        var list = JsonSerializer.Deserialize(json, CoreJson.Default.ReleaseArray) ?? [];
        return Newest(list, Current);
    }
}
