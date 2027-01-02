using System.Formats.Tar;
using System.IO.Compression;

namespace AcrLauncher.Core;

/// <summary>
/// Car Studio, the optional download: the packaged Unreal runtime that draws car pictures from the player's own game files
/// (it holds no game files itself). One solid tar + Brotli file on the launcher's GitHub releases, under a tag of its own
/// (the launcher's update check only reads tags that are versions). tools\pack-carstudio.ps1 makes the file and writes its
/// size and checksum to CarStudioPackage.Current.cs. Unpacked to %LOCALAPPDATA%\AcrLauncher\CarStudio, outside the
/// launcher's folder, so launcher updates leave it alone.
/// </summary>
public sealed partial record CarStudioPackage(string Id, long Size, string Sha256, long Unpacked)
{
    public string File => $"CarStudio-{Id}.tar.br";
    public string Url => $"https://github.com/{UpdateCheck.Repo}/releases/download/carstudio-{Id}/{File}";

    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "CarStudio");

    const string Mark = "carstudio-version.txt";

    /// <summary>A folder Car Studio can run from.</summary>
    public static bool IsStudio(string? dir) => !string.IsNullOrEmpty(dir)
        && System.IO.File.Exists(Path.Combine(dir, "carstudio_rt.exe")) && System.IO.File.Exists(Path.Combine(dir, "studio_data.json"));

    /// <summary>Which download is installed (its <see cref="Id"/>), or null.</summary>
    public static string? InstalledId(string? dir = null)
    {
        dir ??= DefaultDir;
        try { return IsStudio(dir) ? System.IO.File.ReadAllText(Path.Combine(dir, Mark)).Trim() : null; }
        catch { return null; }
    }

    /// <summary>Downloads and unpacks it. <paramref name="progress"/>: 0..1 and true while it unpacks. Returns an error, or null.</summary>
    public async Task<string?> InstallAsync(IProgress<(double Done, bool Unpacking)>? progress, CancellationToken ct,
        string? dir = null, HttpMessageHandler? handler = null)
    {
        dir ??= DefaultDir;
        var archive = dir.TrimEnd('\\', '/') + ".download";
        // a finished download whose unpacking was stopped (it was checked before it got this name) is used as it is
        var err = System.IO.File.Exists(archive) && new FileInfo(archive).Length == Size ? null : await Downloads.GetAsync(Url, archive, Size, Sha256,
            new Direct(p => progress?.Report((p.Done / (double)p.Total, false))), ct, handler);
        if (err != null) return err.Contains("failed: 404") ? "it isn't online right now (404); try again later" : err;
        try
        {
            await Task.Run(() => Unpack(archive, dir, f => progress?.Report((f, true)), ct), ct);
            System.IO.File.Delete(archive);
            return null;
        }
        catch (OperationCanceledException) { return Downloads.Cancelled; } // the checked download stays: the next try only unpacks
        catch (Exception e)
        {
            if (e is InvalidDataException) try { System.IO.File.Delete(archive); } catch { }
            return e.Message;
        }
    }

    /// <summary>Unpacks beside the final folder, then puts it in place: a stop half way never leaves a broken studio.</summary>
    internal void Unpack(string archive, string dir, Action<double>? say, CancellationToken ct)
    {
        var tmp = Path.GetFullPath(dir.TrimEnd('\\', '/') + ".new");
        Clear(tmp);
        try
        {
            Directory.CreateDirectory(tmp);
            long done = 0;
            using (var file = System.IO.File.OpenRead(archive))
            using (var brotli = new BrotliStream(file, CompressionMode.Decompress))
            using (var tar = new TarReader(brotli))
                while (tar.GetNextEntry() is { } e)
                {
                    ct.ThrowIfCancellationRequested();
                    if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile) || e.DataStream == null) continue;
                    var to = Path.GetFullPath(Path.Combine(tmp, e.Name));
                    if (!to.StartsWith(tmp + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue; // never outside the folder
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    using var f = System.IO.File.Create(to);
                    var buf = new byte[1 << 20];
                    for (int n; (n = e.DataStream.Read(buf)) > 0;)
                    {
                        ct.ThrowIfCancellationRequested();
                        f.Write(buf, 0, n);
                        done += n;
                        say?.Invoke(Math.Min(1, done / (double)Math.Max(1, Unpacked)));
                    }
                }
            if (!IsStudio(tmp)) throw new InvalidDataException("Car Studio is missing from the downloaded file.");
            System.IO.File.WriteAllText(Path.Combine(tmp, Mark), Id);
            Clear(dir);
            Directory.Move(tmp, dir);
        }
        catch { try { Clear(tmp); } catch { } throw; }
    }

    /// <summary>Removes the downloaded Car Studio (its own folder and any unfinished download).</summary>
    public static void Uninstall(string? dir = null)
    {
        dir ??= DefaultDir;
        Clear(dir);
        Clear(dir + ".new");
        foreach (var f in new[] { dir + ".download", dir + ".download.part" })
            if (System.IO.File.Exists(f)) System.IO.File.Delete(f);
    }

    static void Clear(string dir) { if (Directory.Exists(dir)) Directory.Delete(dir, true); }

    sealed class Direct(Action<(long Done, long Total)> f) : IProgress<(long Done, long Total)> { public void Report((long Done, long Total) v) => f(v); }
}
