using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// Updates the launcher from within: the release's own file is downloaded from GitHub, compared with the SHA-256 GitHub
/// lists for it, and installed. On Windows the downloaded setup does it (<c>/update</c>: asks nothing, waits for this
/// launcher to close, opens the new one); on Linux the archive is unpacked over this launcher's folder.
/// </summary>
public static class LauncherUpdate
{
    /// <summary>The file of a release for this system.</summary>
    public sealed record Package(string Name, string Url, long Size, string Sha256);

    const string DownloadRoot = $"https://github.com/{UpdateCheck.Repo}/releases/download/";
    /// <summary>What the setup lists its files in (and <see cref="Unpack"/> on Linux).</summary>
    const string Manifest = "installed-files.txt";
    /// <summary>The folder everything is in, inside the Linux archive.</summary>
    const string ArchiveRoot = "ACR Launcher/";

    public static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "update");

    public static string FileName(string version, bool windows) =>
        windows ? $"AcrLauncher-Setup-{version}.exe" : $"AcrLauncher-Linux-{version}.tar.gz";

    /// <summary>The release's file for this system, or null when it has none that can be checked.</summary>
    public static Package? PackageOf(IEnumerable<UpdateCheck.Asset>? assets, string version, bool windows, string root = DownloadRoot)
    {
        var name = FileName(version, windows);
        var a = assets?.FirstOrDefault(x => x.Name == name);
        if (a == null || a.Size <= 0 || !a.Url.StartsWith(root, StringComparison.Ordinal)) return null;
        return Regex.Match(a.Digest ?? "", "^sha256:([0-9a-fA-F]{64})$") is { Success: true } m
            ? new Package(name, a.Url, a.Size, m.Groups[1].Value.ToLowerInvariant()) : null;
    }

    /// <summary>This launcher was put here by its setup or from the Linux archive (not a build folder), and its files can be replaced.</summary>
    public static bool CanInstall(string dir)
    {
        if (!File.Exists(Path.Combine(dir, OperatingSystem.IsWindows() ? Manifest : "README-Linux.md"))) return false;
        try
        {
            using var f = new FileStream(Path.Combine(dir, $".write-{Guid.NewGuid():N}"), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose);
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    /// <summary>Downloads the file, unless it is already there and right. Returns an error, or null.</summary>
    public static async Task<string?> DownloadAsync(Package p, IProgress<(long Done, long Total)>? progress, CancellationToken ct,
        string? folder = null, HttpMessageHandler? handler = null)
    {
        var to = Path.Combine(folder ?? Folder, p.Name);
        try
        {
            if (File.Exists(to) && new FileInfo(to).Length == p.Size)
            {
                await using var f = File.OpenRead(to);
                if (Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct)) == p.Sha256) return null;
            }
        }
        catch (OperationCanceledException) { return Downloads.Cancelled; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return await Downloads.GetAsync(p.Url, to, p.Size, p.Sha256, progress, ct, handler);
    }

    /// <summary>Starts the downloaded setup: it waits for this launcher to close. Throws when Windows doesn't let it run.</summary>
    public static void StartSetup(Package p, string dir)
    {
        var psi = new ProcessStartInfo(Path.Combine(Folder, p.Name)) { UseShellExecute = false, WorkingDirectory = Folder };
        foreach (var a in new[] { "/update", "/dir", dir.TrimEnd('\\') }) psi.ArgumentList.Add(a);
#if DEBUG
        // a try-out that leaves the PC's own install alone: "/noregistry /noshortcuts /noue4ss"
        foreach (var a in (Environment.GetEnvironmentVariable("ACRL_UPDATE_ARGS") ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries)) psi.ArgumentList.Add(a);
#endif
        using var _ = Process.Start(psi);
    }

    /// <summary>Unpacks the Linux archive over the launcher's folder. All of it is unpacked beside first, so that a full disk
    /// or a damaged archive changes nothing; then each file takes its place in one step (a running program keeps its old one).
    /// Files that didn't change stay as they are (acr-mappings keeps the permission given to it), and so do the player's own.</summary>
    public static void Unpack(string archive, string dir)
    {
        var stage = Path.Combine(dir, ".update");
        if (Directory.Exists(stage)) Directory.Delete(stage, true);
        try
        {
            var files = new List<string>();
            var root = Path.GetFullPath(stage) + Path.DirectorySeparatorChar;
            using (var gz = new GZipStream(File.OpenRead(archive), CompressionMode.Decompress))
            using (var tar = new TarReader(gz))
                while (tar.GetNextEntry() is { } e)
                {
                    if (e.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile)) continue;
                    if (!e.Name.StartsWith(ArchiveRoot, StringComparison.Ordinal)) throw new InvalidDataException("unexpected file: " + e.Name);
                    var rel = e.Name[ArchiveRoot.Length..];
                    var to = Path.GetFullPath(Path.Combine(stage, rel));
                    if (!to.StartsWith(root, StringComparison.Ordinal)) throw new InvalidDataException("unexpected file: " + e.Name);
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    e.ExtractToFile(to, true); // with its executable bit
                    files.Add(rel);
                }
            if (!files.Contains("AcrLauncher")) throw new InvalidDataException("the archive has no launcher in it");

            var list = Path.Combine(dir, Manifest);
            var before = File.Exists(list) ? File.ReadAllLines(list).Where(l => l.Length > 0).ToList() : [];
            foreach (var rel in files)
            {
                string from = Path.Combine(stage, rel), to = Path.Combine(dir, rel);
                if (Same(from, to)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(from, to, true);
            }
            foreach (var rel in before.Except(files))
            {
                var old = Path.GetFullPath(Path.Combine(dir, rel));
                if (old.StartsWith(Path.GetFullPath(dir).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    try { File.Delete(old); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            File.WriteAllLines(list, files);
        }
        finally { try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } }
    }

    static bool Same(string a, string b)
    {
        if (!File.Exists(b) || new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return SHA256.HashData(x).AsSpan().SequenceEqual(SHA256.HashData(y));
    }

    /// <summary>Deletes the downloads of versions this launcher has reached; one stopped halfway stays, to carry on from.</summary>
    public static void CleanUp(string? folder = null, string? current = null)
    {
        folder ??= Folder;
        if (!Directory.Exists(folder)) return;
        foreach (var f in Directory.EnumerateFiles(folder).ToList())
            if (Regex.Match(Path.GetFileName(f), @"^AcrLauncher-(?:Setup|Linux)-(.+?)\.(?:exe|tar\.gz)(?:\.part)?$") is { Success: true } m &&
                UpdateCheck.Compare(m.Groups[1].Value, current ?? UpdateCheck.Current) <= 0)
                try { File.Delete(f); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
