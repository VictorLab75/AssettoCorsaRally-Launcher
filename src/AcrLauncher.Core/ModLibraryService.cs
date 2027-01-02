using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace AcrLauncher.Core;

/// <summary>
/// The Mod library's own small server, which keeps the players' ratings. Its
/// address comes with the mod list (<see cref="ModCatalog.Catalog.Service"/>). It also runs the "Submit your mod" form on
/// Discord, which the launcher only opens.
/// </summary>
public static class ModLibraryService
{
    public sealed class Vote
    {
        [JsonPropertyName("mod")] public string Mod { get; set; } = "";
        /// <summary>A random number of this launcher's (<see cref="NewVoter"/>): one vote each, that can be changed.</summary>
        [JsonPropertyName("voter")] public string Voter { get; set; } = "";
        [JsonPropertyName("stars")] public int Stars { get; set; }
    }

    public sealed class Rating
    {
        [JsonPropertyName("average")] public double Average { get; set; }
        [JsonPropertyName("votes")] public int Votes { get; set; }
    }

    public sealed class RatingList
    {
        [JsonPropertyName("ratings")] public Dictionary<string, Rating> Ratings { get; set; } = [];
    }

    /// <summary>Drawn at random: it says nothing about the player or the PC.</summary>
    public static string NewVoter() => Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16));

    /// <summary>The server's address when it is one the launcher talks to: https (or this PC, to try it out).</summary>
    public static Uri? Address(string? service, string path) =>
        Uri.TryCreate(service?.TrimEnd('/') + "/", UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp && u.IsLoopback)
            ? new Uri(u, path) : null;

    /// <summary>Every rating by mod id; null when the server isn't there or can't be reached.</summary>
    public static async Task<IReadOnlyDictionary<string, Rating>?> RatingsAsync(string? service, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        if (Address(service, "v1/ratings") is not { } url) return null;
        try
        {
            using var http = Client(handler);
            var list = JsonSerializer.Deserialize(await http.GetStringAsync(url, ct), CoreJson.Default.RatingList);
            return list == null ? null : new Dictionary<string, Rating>(list.Ratings, StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or TaskCanceledException && !ct.IsCancellationRequested) { return null; }
    }

    /// <summary>Gives the mod's new rating, or why it wasn't taken.</summary>
    public static async Task<(Rating? Rating, string? Error)> VoteAsync(string? service, Vote vote, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        var (body, error) = await PostAsync(service, "v1/vote", vote, CoreJson.Default.Vote, ct, handler);
        if (body == null) return (null, error);
        try { return (JsonSerializer.Deserialize(body, CoreJson.Default.Rating), null); }
        catch (JsonException e) { return (null, e.Message); }
    }

    static async Task<(string? Body, string? Error)> PostAsync<T>(string? service, string path, T what, JsonTypeInfo<T> type, CancellationToken ct, HttpMessageHandler? handler)
    {
        if (Address(service, path) is not { } url) return (null, L.T("Ratings aren't open yet."));
        try
        {
            using var http = Client(handler);
            using var content = new ByteArrayContent(JsonSerializer.SerializeToUtf8Bytes(what, type));
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            using var r = await http.PostAsync(url, content, ct);
            if (r.StatusCode == HttpStatusCode.TooManyRequests) return (null, L.T("Too many requests: try again later."));
            return r.IsSuccessStatusCode ? (await r.Content.ReadAsStringAsync(ct), null) : (null, $"{(int)r.StatusCode} {r.StatusCode}");
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested) { return (null, e.Message); }
    }

    internal static HttpClient Client(HttpMessageHandler? handler)
    {
        var http = handler == null ? new HttpClient() : new HttpClient(handler, false);
        http.Timeout = TimeSpan.FromSeconds(20);
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
        return http;
    }
}
