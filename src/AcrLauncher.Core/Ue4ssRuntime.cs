namespace AcrLauncher.Core;

/// <summary>
/// UE4SS itself, shipped with the launcher (<c>ue4ss\UE4SS-runtime</c> next to the exe: the official v3.0.1 Experimental
/// files, MIT licence, its LICENSE goes along). A feature that needs UE4SS (quick launch, the photo mod, the extras,
/// a UE4SS mod being installed) puts it into the game by itself when the game has none. A UE4SS the player installed,
/// in either layout (<c>Win64\ue4ss\UE4SS.dll</c> or the older flat <c>Win64\UE4SS.dll</c>), is used as it is and never
/// touched. What the launcher put in is listed in <see cref="MarkerName"/>, so <see cref="Remove"/> takes out only that.
/// </summary>
public static class Ue4ssRuntime
{
    public const string Version = "3.0.1 Experimental";
    /// <summary>In Win64\ue4ss: the files the launcher installed, one relative path (to Win64) per line.</summary>
    public const string MarkerName = "acrlauncher-installed.txt";
    const string Loader = "dwmapi.dll";

    /// <summary>The files as shipped: the folder that holds <c>dwmapi.dll</c> and <c>ue4ss\UE4SS.dll</c>.
    /// (A dev build run from the source tree finds the repo's <c>ue4ss\UE4SS-runtime</c> above it.)</summary>
    public static string BundledDir
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var dir = Path.Combine(d.FullName, "ue4ss", "UE4SS-runtime");
                if (File.Exists(Path.Combine(dir, "ue4ss", "UE4SS.dll"))) return dir;
            }
            return Path.Combine(AppContext.BaseDirectory, "ue4ss", "UE4SS-runtime");
        }
    }

    /// <summary>UE4SS is in the game, in either layout (whoever put it there).</summary>
    public static bool Present(GameInstall g) =>
        File.Exists(Path.Combine(g.Win64Dir, "ue4ss", "UE4SS.dll")) || File.Exists(Path.Combine(g.Win64Dir, "UE4SS.dll"));

    static string Marker(GameInstall g) => Path.Combine(g.Win64Dir, "ue4ss", MarkerName);

    /// <summary>The UE4SS in the game is the one the launcher installed.</summary>
    public static bool InstalledByLauncher(GameInstall g) => File.Exists(Marker(g)) && Present(g);

    /// <summary>Installs UE4SS when the game has none. Returns what was done ("" when it was there already).
    /// Throws, saying why, when it can't (files missing next to the launcher, a dwmapi.dll of something else in the way).</summary>
    public static string Ensure(GameInstall g, string? bundledDir = null)
    {
        if (Present(g)) return "";
        var src = bundledDir ?? BundledDir;
        if (!File.Exists(Path.Combine(src, "ue4ss", "UE4SS.dll")) || !File.Exists(Path.Combine(src, Loader)))
            throw new FileNotFoundException(L.T("UE4SS isn't in the game, and its files aren't next to the launcher either: reinstall the launcher."),
                Path.Combine(src, "ue4ss", "UE4SS.dll"));
        if (!Directory.Exists(g.Win64Dir)) throw new DirectoryNotFoundException(g.Win64Dir);
        // another tool's dwmapi.dll (some loaders use the same name): replacing it would break that tool
        var loaderDst = Path.Combine(g.Win64Dir, Loader);
        if (File.Exists(loaderDst) && !Same(loaderDst, Path.Combine(src, Loader)))
            throw new InvalidOperationException(L.T("The game folder already has a dwmapi.dll from another tool: UE4SS wasn't installed, so that tool keeps working. Install UE4SS yourself, or remove that file."));

        var put = new List<string>();
        foreach (var file in Directory.EnumerateFiles(src, "*", SearchOption.AllDirectories))
        {
            var rel = Path.GetRelativePath(src, file);
            if (rel.Equals("SOURCE.txt", StringComparison.OrdinalIgnoreCase)) continue; // the repo's note, not UE4SS's
            var dst = Path.Combine(g.Win64Dir, rel);
            if (File.Exists(dst)) continue; // the player's own (a UEHelpers they changed, settings left from an old install)
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(file, dst);
            put.Add(rel);
        }
        Directory.CreateDirectory(g.Ue4ssModsDir);
        if (!File.Exists(Ue4ssMods.ModsTxt(g))) File.WriteAllText(Ue4ssMods.ModsTxt(g), "");
        var old = File.Exists(Marker(g)) ? File.ReadAllLines(Marker(g)).Where(l => l.Length > 0 && !l.StartsWith('#')) : [];
        File.WriteAllLines(Marker(g), new[] { $"# ACR Launcher installed UE4SS {Version}: these files (relative to Win64). Settings → Remove UE4SS takes them out." }
            .Concat(old.Concat(put).Distinct(StringComparer.OrdinalIgnoreCase)));
        return L.F("UE4SS {0} installed in the game", Version);
    }

    /// <summary>Takes out the UE4SS files the launcher installed (the player's mods in Mods\ stay). False: it wasn't the
    /// launcher's, or ACR Daily's game mod runs in it (<see cref="AcrDaily.UsesUe4ss"/>), which wouldn't put it back.</summary>
    public static bool Remove(GameInstall g)
    {
        if (!File.Exists(Marker(g)) || AcrDaily.UsesUe4ss(g)) return false;
        foreach (var rel in File.ReadAllLines(Marker(g)).Where(l => l.Length > 0 && !l.StartsWith('#')))
        {
            var path = Path.GetFullPath(Path.Combine(g.Win64Dir, rel));
            if (!path.StartsWith(Path.GetFullPath(g.Win64Dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) continue;
            try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        File.Delete(Marker(g));
        // folders the install made that are empty now (UEHelpers, shared); Mods and ue4ss stay when they hold anything
        foreach (var dir in new[] { Path.Combine(g.Ue4ssModsDir, "shared", "UEHelpers"), Path.Combine(g.Ue4ssModsDir, "shared") })
            try { if (Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any()) Directory.Delete(dir); } catch (IOException) { }
        return true;
    }

    static bool Same(string a, string b) => new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));
}
