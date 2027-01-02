using System.Text.Json;
using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>
/// Finds the two files content reading needs, without asking and without downloading (Oodle is downloaded only
/// when the player clicks Download Oodle: <see cref="DownloadOodleAsync"/>):
/// the build's mappings (.usmap) and an Oodle runtime DLL.
/// Every usmap candidate is proven by reading the stock car / stage tables with it (a usmap does not record
/// which game build it was made from). Winners are copied into %LOCALAPPDATA%\AcrLauncher so they keep working
/// when the folder they came from goes away, and the settings are pointed at the copies.
/// </summary>
public static class ToolsLocator
{
    public static string StoreDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");
    public static string MappingsStore => Path.Combine(StoreDir, "mappings");
    public static string OodleStore => Path.Combine(StoreDir, "oodle");

    /// <summary>The runtime's name in the store: what the download brings for this system.</summary>
    internal static string OodleStoreName => OperatingSystem.IsWindows() ? "oodle-data-shared.dll" : "liboodle-data-shared.so";

    static readonly string[] OodleNames = !OperatingSystem.IsWindows() ? ["liboodle-data-shared.so"] : ["oodle-data-shared.dll", "oo2core_9_win64.dll", "oo2core_8_win64.dll", "oo2core_7_win64.dll"];

    public sealed record Result(string? Usmap, string? Oodle, List<string> Log)
    {
        public bool Ok => Usmap != null && Oodle != null;
    }

    public static IEnumerable<string> OodleCandidates(GameInstall g, LauncherSettings s)
    {
        if (s.OodleDll != null) yield return s.OodleDll;
        foreach (var dir in new[] { OodleStore, AppContext.BaseDirectory, g.Win64Dir, FModelData() })
            if (dir != null)
                foreach (var n in OodleNames)
                    yield return Path.Combine(dir, n);
        // Many Unreal games ship the runtime next to their exe; look a few levels into each installed game.
        var opts = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true };
        foreach (var lib in GameLocator.SteamLibraries())
        {
            var common = Path.Combine(lib, "steamapps", "common");
            if (!Directory.Exists(common)) continue;
            foreach (var game in SafeDirs(common))
                foreach (var n in OodleNames)
                    foreach (var f in SafeFiles(game, n, opts))
                        yield return f;
        }
    }

    public static IEnumerable<string> UsmapCandidates(GameInstall g, LauncherSettings s)
    {
        var resolved = ContentReader.ResolveUsmap(s.Usmap, g.BuildId);
        if (resolved != null) yield return resolved;
        if (g.BuildId != null) yield return Path.Combine(MappingsStore, g.BuildId + ".usmap");
        var env = ContentReader.ResolveUsmap(Environment.GetEnvironmentVariable("ACR_USMAP"), g.BuildId);
        if (env != null) yield return env;
        if (g.BuildId != null) yield return Path.Combine(MappingsMaker.ToolCache, g.BuildId + ".usmap");

        // Where mapping dumpers put them: UE4SS (game folder), UAssetGUI, FModel. Newest first.
        var dirs = new[]
        {
            g.Ue4ssDir, g.Win64Dir,
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "UAssetGUI", "Mappings"),
            FModelData(),
        };
        foreach (var f in dirs.Where(d => d != null && Directory.Exists(d))
                     .SelectMany(d => SafeFiles(d!, "*.usmap", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 1, IgnoreInaccessible = true }))
                     .OrderByDescending(f => File.GetLastWriteTimeUtc(f)))
            yield return f;
    }

    /// <summary>FModel keeps mappings and its Oodle copy in &lt;Documents&gt;\FModel\Output\.data.</summary>
    static string? FModelData()
    {
        var d = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FModel", "Output", ".data");
        return Directory.Exists(d) ? d : null;
    }

    /// <summary>An Oodle runtime was left out (for the log: a report then says which one).</summary>
    public static event Action<string>? Refused;

    /// <param name="ignoreSettings">Skip the paths already in the settings (a fresh search; the results still go into them).</param>
    public static Result Discover(GameInstall game, LauncherSettings settings, Action<string>? progress = null,
        bool ignoreSettings = false)
    {
        var log = new List<string>();
        void Say(string m) { log.Add(m); progress?.Invoke(m); }
        var search = ignoreSettings ? new LauncherSettings() : settings;

        // 1. Oodle: the first runtime that loads.
        string? oodle = null;
        Say(L.T("Looking for the Oodle runtime…"));
        foreach (var c in OodleCandidates(game, search).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (!File.Exists(c)) continue;
            if (!OodleProbe.Safe(c, game.PaksDir, out var why))
            {
                Say(L.F("Oodle: {0} did not load ({1})", c, why));
                Refused?.Invoke($"Oodle: {c} is left out: {why}");
                continue;
            }
            if (ContentReader.TryInitOodle(c, out var err)) { oodle = c; Say($"Oodle: {c}"); break; }
            Say(L.F("Oodle: {0} did not load ({1})", c, err));
        }
        if (oodle == null) { Say(L.T("No Oodle runtime found.")); return new(null, null, log); }

        // 2. Mappings: the first one that reads this build's stock tables.
        string? usmap = null;
        Say(L.F("Looking for mappings for build {0}…", game.BuildId ?? "?"));
        foreach (var c in UsmapCandidates(game, search).Distinct(StringComparer.OrdinalIgnoreCase).Take(25))
        {
            if (!File.Exists(c)) continue;
            Say($"Trying {c}…");
            using var reader = new ContentReader(game, c, oodle, ContentPaths.ImageCache);
            var (ok, detail) = reader.CheckStock();
            Say($"  {(ok ? "reads this build" : "does not fit")}: {detail}");
            if (ok) { usmap = c; break; }
        }
        if (usmap == null)
        {
            Say(L.T("No mappings read this build. Make them in Settings → Make mappings (or `acrl mappings make`)."));
        }

        // 3. Keep copies and point the settings at them.
        var keptOodle = Keep(oodle, OodleStore, Path.GetFileName(oodle));
        settings.OodleDll = keptOodle;
        string? keptUsmap = null;
        if (usmap != null) keptUsmap = KeepMappings(game, settings, usmap, usmap, save: false);
        try { settings.Save(); } catch (Exception ex) { Say(L.F("Could not save settings: {0}", ex.Message)); }
        return new(keptUsmap, keptOodle, log);
    }

    /// <summary>
    /// Downloads the Oodle runtime from the OodleUE project on GitHub (the build FModel and CUE4Parse use, fetched by
    /// CUE4Parse's own downloader) into the store, proves it loads and points the settings at it.
    /// Only ever called from a button the player clicks: the launcher never downloads it by itself.
    /// </summary>
    /// <param name="game">its files are what the runtime is tried on, in a second process: one built for newer processors crashes
    /// on this PC, and would close the launcher</param>
    public static async Task<(bool ok, string message)> DownloadOodleAsync(LauncherSettings settings, GameInstall? game, CancellationToken ct = default)
    {
        var target = Path.Combine(OodleStore, OodleStoreName);
        var part = target + ".download";
        try
        {
            Directory.CreateDirectory(OodleStore);
            if (File.Exists(part)) File.Delete(part);
            using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(3) };
            http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
            if (!await CUE4Parse.Compression.OodleHelper.DownloadOodleDllFromOodleUEAsync(http, part, ct) || !File.Exists(part))
                return (false, L.T("The Oodle download failed (no connection, or GitHub didn't answer). Try again later."));
            File.Move(part, target, overwrite: true); // nothing loaded it: no runtime worked before this
            if (game != null && await Task.Run(() => TryDownload(target, game), ct) is { } refused) return (false, refused);
            if (!ContentReader.TryInitOodle(target, out var err))
            {
                try { File.Delete(target); } catch { }
                return (false, L.F("The downloaded Oodle runtime did not load ({0}).", err));
            }
            settings.OodleDll = target;
            settings.Save();
            return (true, L.T("Oodle downloaded."));
        }
        catch (OperationCanceledException) { return (false, L.T("Stopped.")); }
        catch (Exception ex) { return (false, L.F("The Oodle download failed: {0}", ex.Message)); }
        finally { try { if (File.Exists(part)) File.Delete(part); } catch { } }
    }

    /// <summary>Tries the downloaded runtime in a second process; one that fails is deleted. Null: it works; else what to say.</summary>
    internal static string? TryDownload(string target, GameInstall game)
    {
        if (OodleProbe.Safe(target, game.PaksDir, out var why)) return null;
        try { File.Delete(target); } catch { }
        Refused?.Invoke($"Oodle: the download is left out: {why} ({ProblemReport.Processor()})");
        return NoAvx2 ? NeedsAvx2() : L.F("The downloaded Oodle runtime did not load ({0}).", why);
    }

    /// <summary>OodleUE builds its whole runtime for processors with AVX2 (its build/data/Build.cmake, every release): on one
    /// without it, it crashes with 0xC000001D, an illegal instruction (player report 2026-12-26).</summary>
    static bool NoAvx2 => System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture == System.Runtime.InteropServices.Architecture.X64
                          && !System.Runtime.Intrinsics.X86.Avx2.IsSupported;

    /// <summary>Other games' older Oodle asks the processor what it can do first.</summary>
    static string NeedsAvx2() => L.T("This PC's processor has no AVX2, which the downloaded Oodle needs: it can't be used here.")
        + (OperatingSystem.IsWindows() ? " " + L.T("An oo2core_9_win64.dll from another game may work: give its path in Settings.") : "");

    /// <summary>
    /// Copies a proven usmap into the store as &lt;buildid&gt;.usmap (+ a sidecar naming its source) and points the
    /// settings at the store folder, so the next build looks for its own file.
    /// </summary>
    public static string KeepMappings(GameInstall game, LauncherSettings settings, string usmap, string source, bool save = true)
    {
        var kept = Keep(usmap, MappingsStore, (game.BuildId ?? "unknown") + ".usmap");
        try
        {
            File.WriteAllText(Path.ChangeExtension(kept, ".json"), JsonFiles.Object([("buildId", game.BuildId), ("source", source), ("checkedAt", DateTime.UtcNow.ToString("O"))]));
        }
        catch (IOException) { /* the sidecar is only a note */ }
        settings.Usmap = MappingsStore;
        if (save) settings.Save();
        return kept;
    }

    /// <summary>Copies a file into the launcher's store (unless it already is the stored copy).</summary>
    static string Keep(string source, string dir, string name)
    {
        var target = Path.Combine(dir, name);
        if (string.Equals(Path.GetFullPath(source), Path.GetFullPath(target), StringComparison.OrdinalIgnoreCase)) return target;
        try
        {
            Directory.CreateDirectory(dir);
            File.Copy(source, target, overwrite: true);
            return target;
        }
        catch (IOException) { return source; } // e.g. the stored DLL is loaded right now: keep using the source
    }

    static IEnumerable<string> SafeDirs(string dir)
    {
        try { return Directory.EnumerateDirectories(dir).ToList(); } catch { return []; }
    }

    static IEnumerable<string> SafeFiles(string dir, string pattern, EnumerationOptions opts)
    {
        try { return Directory.EnumerateFiles(dir, pattern, opts).ToList(); } catch { return []; }
    }
}
