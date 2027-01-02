using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

/// <summary>
/// The mod repo: a list of vetted community mods, kept as catalog/mods.json in the launcher's own GitHub repository and
/// read when the player opens the Mod library page (an anonymous request, and one for the ratings: <see cref="ModLibraryService"/>;
/// nothing about the PC is sent). A mod whose author
/// allowed it carries a direct download (address, size, SHA-256): the launcher fetches it, keeps it only when both match,
/// and installs it (<see cref="ModInstaller"/>). The others only open their page; the player
/// downloads there and drops the file on the launcher. Layout of the file: docs/MOD_CATALOG.md.
/// </summary>
public static class ModCatalog
{
    public static string Url => $"https://raw.githubusercontent.com/{UpdateCheck.Repo}/main/catalog/mods.json";

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");
    /// <summary>The last list read, shown when GitHub can't be reached.</summary>
    public static string CachePath => Path.Combine(Dir, "catalog.json");
    /// <summary>Where direct downloads go before they are installed.</summary>
    public static string DownloadDir => Path.Combine(Dir, "downloads");

    public sealed class Catalog
    {
        [JsonPropertyName("version")] public int Version { get; set; } = 1;
        [JsonPropertyName("updated")] public string? Updated { get; set; }
        /// <summary>The address of the library's server (<see cref="ModLibraryService"/>), for the ratings.</summary>
        [JsonPropertyName("service")] public string? Service { get; set; }
        /// <summary>Where "Submit your mod" goes; left out, the launcher's Discord (<see cref="UpdateCheck.DiscordInvite"/>).</summary>
        [JsonPropertyName("submit")] public string? Submit { get; set; }
        [JsonPropertyName("mods")] public List<Entry> Mods { get; set; } = [];
    }

    public sealed class Entry
    {
        /// <summary>Stable id, lower case (e.g. "rallyracc-stages").</summary>
        [JsonPropertyName("id")] public string Id { get; set; } = "";
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("author")] public string Author { get; set; } = "";
        /// <summary>The author's website or profile, opened by a click on their name.</summary>
        [JsonPropertyName("author_url")] public string? AuthorUrl { get; set; }
        /// <summary>A mod made by several people: each one's name and page. "author" and "author_url" stay beside it, for
        /// the launchers that don't know this and for the search.</summary>
        [JsonPropertyName("authors")] public List<Person> Authors { get; set; } = [];
        /// <summary>Who made it, each with their page: "authors", else the one author.</summary>
        [JsonIgnore] public IReadOnlyList<Person> Makers => Authors?.Where(a => !string.IsNullOrWhiteSpace(a?.Name)).ToList() is { Count: > 0 } all ? all
            : Author.Length > 0 ? [new Person { Name = Author, Url = AuthorUrl }] : [];
        /// <summary>car, stage, livery, sound, app, other.</summary>
        [JsonPropertyName("kind")] public string Kind { get; set; } = "other";
        [JsonPropertyName("version")] public string? ModVersion { get; set; }
        [JsonPropertyName("description")] public string? Description { get; set; }
        /// <summary>Preview picture: a file next to the list ("images/x.jpg"), or an https address.</summary>
        [JsonPropertyName("image")] public string? Image { get; set; }
        /// <summary>The mod's own page (OverTake, GitHub…).</summary>
        [JsonPropertyName("page")] public string Page { get; set; } = "";
        /// <summary>Pak base names it installs, to tell when it is already in (e.g. "RallyRACC_P").</summary>
        [JsonPropertyName("paks")] public List<string> Paks { get; set; } = [];
        /// <summary>Only when the author allowed direct downloads.</summary>
        [JsonPropertyName("download")] public Download? Download { get; set; }
        /// <summary>Mods downloaded from their page: the file that was checked (name, size, SHA-256; no url), so the
        /// launcher can tell the player's download is that exact version.</summary>
        [JsonPropertyName("checked_file")] public Download? CheckedFile { get; set; }

        /// <summary>The site a mod without direct download comes from ("overtake.gg").</summary>
        [JsonIgnore] public string Host => Uri.TryCreate(Page, UriKind.Absolute, out var u)
            ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : "";
    }

    public sealed class Person
    {
        [JsonPropertyName("name")] public string Name { get; set; } = "";
        [JsonPropertyName("url")] public string? Url { get; set; }
    }

    public sealed class Download
    {
        [JsonPropertyName("url")] public string Url { get; set; } = "";
        [JsonPropertyName("file")] public string File { get; set; } = "";
        [JsonPropertyName("size")] public long Size { get; set; }
        [JsonPropertyName("sha256")] public string Sha256 { get; set; } = "";
    }

    /// <summary>A direct download the launcher accepts: https, a plain file name, a size and a full SHA-256.</summary>
    public static bool Usable(Download? d) => d != null && d.Size > 0 && d.Sha256.Length == 64
        && Uri.TryCreate(d.Url, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps
        && d.File.Length > 0 && d.File == Path.GetFileName(d.File) && d.File.IndexOfAny(FileNames.Invalid) < 0;

    /// <summary>Whether a file is the one that was checked (size, then SHA-256). Null: there is nothing to check against.</summary>
    public static bool? IsCheckedFile(string path, Download? d)
    {
        if (d == null || d.Size <= 0 || d.Sha256.Length != 64) return null;
        var info = new FileInfo(path);
        if (!info.Exists || info.Length != d.Size) return false;
        using var f = System.IO.File.OpenRead(path);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(f)).Equals(d.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    public static Catalog Parse(string json) =>
        JsonSerializer.Deserialize(json, CoreJson.Default.ModCatalogCatalog) ?? new Catalog();

    /// <summary>Reads the list from GitHub (and keeps a copy); falls back to the copy. Returns the list and an error.</summary>
    public static async Task<(Catalog? List, string? Error, bool FromCache)> FetchAsync(CancellationToken ct, HttpMessageHandler? handler = null)
    {
        string? error;
        if (LocalList() is { } local)
            try { return (Parse(System.IO.File.ReadAllText(local)), null, false); }
            catch (Exception e) { return (null, e.Message, false); }
        try
        {
            using var http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(20);
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
            var json = await http.GetStringAsync(Url, ct);
            var list = Parse(json);
            try { Directory.CreateDirectory(Dir); System.IO.File.WriteAllText(CachePath, json); } catch { }
            return (list, null, false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { error = e is HttpRequestException h && h.StatusCode is { } s ? $"{(int)s} {s}" : e.Message; }
        try { if (System.IO.File.Exists(CachePath)) return (Parse(System.IO.File.ReadAllText(CachePath)), error, true); }
        catch { }
        return (null, error, false);
    }

    /// <summary>
    /// Vetting: a list on this PC shown instead of the one on GitHub, to check an entry before it is pushed:
    /// ACRL_CATALOG=&lt;a mods.json&gt;, or for a Debug build the one of the source folder it was built in.
    /// </summary>
    static string? LocalList()
    {
        if (Environment.GetEnvironmentVariable("ACRL_CATALOG") is { Length: > 0 } set && System.IO.File.Exists(set)) return System.IO.Path.GetFullPath(set);
#if DEBUG
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (System.IO.File.Exists(System.IO.Path.Combine(d.FullName, "AcrLauncher.sln")) || Directory.Exists(System.IO.Path.Combine(d.FullName, ".git")))
                return System.IO.Path.Combine(d.FullName, "catalog", "mods.json") is var p && System.IO.File.Exists(p) ? p : null;
#endif
        return null;
    }

    /// <summary>A web address of the list that may be opened in the browser (http or https), or null.</summary>
    public static Uri? WebLink(string? url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp) ? u : null;

    /// <summary>The car a livery is for: its name starts with it ("Skoda Fabia RS Rally2 - Taylor Gill"). Null without one.</summary>
    public static string? CarOf(Entry e) =>
        e.Kind == "livery" && e.Name.IndexOf(" - ", StringComparison.Ordinal) is var i and > 0 ? e.Name[..i].Trim() : null;

    /// <summary>Every word typed is in the mod's name, author or description; accents and capitals don't matter.</summary>
    public static bool Matches(Entry e, string? search)
    {
        const System.Globalization.CompareOptions loose =
            System.Globalization.CompareOptions.IgnoreCase | System.Globalization.CompareOptions.IgnoreNonSpace;
        var text = $"{e.Name}\n{e.Author}\n{e.Description}";
        return (search ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .All(w => System.Globalization.CultureInfo.InvariantCulture.CompareInfo.IndexOf(text, w, loose) >= 0);
    }

    const int MaxImage = 4 << 20;

    /// <summary>Where a picture named in the list is: its full https address (null: not one the launcher reads).</summary>
    public static Uri? ImageUrl(string? image) =>
        !string.IsNullOrWhiteSpace(image) && Uri.TryCreate(new Uri(Url), image, out var u) && u.Scheme == Uri.UriSchemeHttps ? u : null;

    /// <summary>An entry's preview picture as a file on this PC (downloaded once, then kept), or null.</summary>
    public static async Task<string?> ImageAsync(Entry e, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        if (ImageUrl(e.Image) is not { } url) return null;
        try
        {
            if (LocalList() is { } list && !Uri.TryCreate(e.Image, UriKind.Absolute, out _))
            {
                var dir = System.IO.Path.GetDirectoryName(list)!;
                var near = System.IO.Path.GetFullPath(System.IO.Path.Combine(dir, e.Image!));
                return near.StartsWith(dir + System.IO.Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && System.IO.File.Exists(near) ? near : null;
            }
            // a new version of the mod may bring a new picture under the same name
            var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(url + "|" + e.ModVersion)))[..24];
            var to = System.IO.Path.Combine(Dir, "catalog-images", key + ".img");
            if (System.IO.File.Exists(to)) return to;
            using var http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = TimeSpan.FromSeconds(20);
            http.MaxResponseContentBufferSize = MaxImage;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
            var bytes = await http.GetByteArrayAsync(url, ct);
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(to)!);
            await System.IO.File.WriteAllBytesAsync(to, bytes, ct);
            return to;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch { return null; }
    }

    /// <summary>The entry's file, already downloaded whole (checked when it came in); null when it isn't there.</summary>
    public static string? Downloaded(Entry e) => Usable(e.Download)
        && System.IO.Path.Combine(DownloadDir, e.Download!.File) is var p && System.IO.File.Exists(p) && new FileInfo(p).Length == e.Download.Size ? p : null;

    /// <summary>How many bytes are missing on the downloads' drive for this entry (0: there is room).</summary>
    public static long MissingRoom(Entry e)
    {
        if (!Usable(e.Download) || Downloaded(e) != null) return 0;
        try
        {
            var part = System.IO.Path.Combine(DownloadDir, e.Download!.File + ".part");
            var need = e.Download.Size - (System.IO.File.Exists(part) ? new FileInfo(part).Length : 0) + (200L << 20);
            return Math.Max(0, need - Drives.Of(DownloadDir).AvailableFreeSpace);
        }
        catch { return 0; }
    }

    /// <summary>Downloads an entry's file (checked) and returns its path, or an error.</summary>
    public static async Task<(string? Path, string? Error)> DownloadAsync(Entry e, IProgress<(long Done, long Total)>? progress, CancellationToken ct)
    {
        if (!Usable(e.Download)) return (null, "no direct download");
        var d = e.Download!;
        var to = System.IO.Path.Combine(DownloadDir, d.File);
        if (Downloaded(e) is { } have) return (have, null);
        var err = await Downloads.GetAsync(d.Url, to, d.Size, d.Sha256, progress, ct);
        return err == null ? (to, null) : (null, err);
    }
}
