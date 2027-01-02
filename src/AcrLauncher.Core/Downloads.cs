using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AcrLauncher.Core;

/// <summary>Downloads a file of a known size and SHA-256 from a fixed address; kept only when both match.</summary>
public static class Downloads
{
    public const string Cancelled = "download cancelled";
    /// <summary>The address sends on to one that doesn't exist: the mod's page is broken, not the player's connection.</summary>
    public const string BadAddress = "the download's address leads nowhere";

    /// <summary>A stopped download carries on from its .part file. Returns an error, or null.</summary>
    public static async Task<string?> GetAsync(string url, string final, long size, string sha256,
        IProgress<(long Done, long Total)>? progress, CancellationToken ct, HttpMessageHandler? handler = null)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(final)!);
        var part = final + ".part";
        try
        {
            using var http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = Timeout.InfiniteTimeSpan;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > size) { File.Delete(part); have = 0; }
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have == size) { }
            else
            {
                if (!resp.IsSuccessStatusCode) return $"download failed: {(int)resp.StatusCode} {resp.ReasonPhrase}";
                var resume = have > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
                if (!resume) have = 0;
                await using var src = await resp.Content.ReadAsStreamAsync(ct);
                await using (var dst = new FileStream(part, resume ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16, true))
                {
                    var buf = new byte[1 << 16];
                    int n;
                    var last = Environment.TickCount64;
                    while ((n = await src.ReadAsync(buf, ct)) > 0)
                    {
                        await dst.WriteAsync(buf.AsMemory(0, n), ct);
                        have += n;
                        if (have > size) return "download failed: the file is bigger than expected";
                        if (Environment.TickCount64 - last > 100) { progress?.Report((have, size)); last = Environment.TickCount64; }
                    }
                }
                progress?.Report((have, size));
            }
            if (new FileInfo(part).Length != size) return "download stopped before the end; press Download again to carry on";
            string hash;
            await using (var f = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
            if (hash != sha256)
            {
                File.Delete(part);
                return "the downloaded file doesn't match its checksum, so it was deleted";
            }
            File.Move(part, final, true);
            return null;
        }
        catch (OperationCanceledException) { return Cancelled; }
        catch (HttpRequestException e) when (e.HttpRequestError == HttpRequestError.NameResolutionError
                                             && !e.Message.Contains(new Uri(url).Host, StringComparison.OrdinalIgnoreCase)) { return BadAddress; }
        catch (Exception e) { return "download failed: " + e.Message; }
    }
}
