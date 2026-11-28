using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;

namespace AcrLauncher.Core;

/// <summary>A Whisper speech model the launcher can download (whisper.cpp's ggml files, MIT).</summary>
public sealed record WhisperModel(string Id, string File, long Size, string Sha256, string Label)
{
    public string SizeText => $"{Size / 1048576.0:0} MB";
}

/// <summary>The speech models for voice pacenotes. Downloaded only when the user presses the button, from fixed addresses,
/// and kept only if the SHA-256 matches. Stored in %LOCALAPPDATA%\AcrLauncher\whisper.</summary>
public static class WhisperModels
{
    // sizes and SHA-256 from huggingface.co/api/models/ggerganov/whisper.cpp/tree/main (read 2026-11-21)
    public static readonly WhisperModel[] All =
    [
        new("tiny", "ggml-tiny.en-q5_1.bin", 32166155, "c77c5766f1cef09b6b7d47f21b546cbddd4157886b3b5d6d4f709e91e66c7c2b", "Tiny (fastest)"),
        new("base", "ggml-base.en-q5_1.bin", 59721011, "4baf70dd0d7c4247ba2b81fafd9c01005ac77c2f9ef064e00dcf195d0e2fdd2f", "Base (recommended)"),
        new("small", "ggml-small.en-q5_1.bin", 190098681, "bfdff4894dcb76bbf647d56263ea2a96645423f1669176f4844a1bf8e478ad30", "Small (most accurate)"),
    ];

    public const string BaseUrl = "https://huggingface.co/ggerganov/whisper.cpp/resolve/main/";

    public static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "whisper");

    public static WhisperModel? Find(string? id) => All.FirstOrDefault(m => m.Id == id);

    public static string PathOf(WhisperModel m, string? dir = null) => Path.Combine(dir ?? Dir, m.File);

    /// <summary>Downloaded and complete (the checksum was checked when it was downloaded; the size is checked here).</summary>
    public static bool IsInstalled(WhisperModel m, string? dir = null)
    {
        var f = new FileInfo(PathOf(m, dir));
        return f.Exists && f.Length == m.Size;
    }

    public static void Delete(WhisperModel m, string? dir = null)
    {
        foreach (var p in new[] { PathOf(m, dir), PathOf(m, dir) + ".part" })
            if (File.Exists(p)) File.Delete(p);
    }

    /// <summary>Downloads the model; a stopped download carries on from its .part file. Returns an error, or null.</summary>
    public static async Task<string?> DownloadAsync(WhisperModel m, IProgress<(long Done, long Total)>? progress, CancellationToken ct,
        string? dir = null, HttpMessageHandler? handler = null, string? url = null)
    {
        dir ??= Dir;
        Directory.CreateDirectory(dir);
        var final = PathOf(m, dir);
        var part = final + ".part";
        try
        {
            using var http = handler == null ? new HttpClient() : new HttpClient(handler);
            http.Timeout = Timeout.InfiniteTimeSpan;
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
            long have = File.Exists(part) ? new FileInfo(part).Length : 0;
            if (have > m.Size) { File.Delete(part); have = 0; }
            using var req = new HttpRequestMessage(HttpMethod.Get, url ?? BaseUrl + m.File);
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            using var resp = await http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
            if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && have == m.Size) { }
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
                        if (have > m.Size) return "download failed: the file is bigger than expected";
                        if (Environment.TickCount64 - last > 100) { progress?.Report((have, m.Size)); last = Environment.TickCount64; }
                    }
                }
                progress?.Report((have, m.Size));
            }
            if (new FileInfo(part).Length != m.Size) return "download stopped before the end; press Download again to carry on";
            string hash;
            await using (var f = File.OpenRead(part))
                hash = Convert.ToHexString(await SHA256.HashDataAsync(f, ct)).ToLowerInvariant();
            if (hash != m.Sha256)
            {
                File.Delete(part);
                return "the downloaded file doesn't match its checksum, so it was deleted";
            }
            File.Move(part, final, true);
            return null;
        }
        catch (OperationCanceledException) { return "download cancelled"; }
        catch (Exception e) { return "download failed: " + e.Message; }
    }
}
