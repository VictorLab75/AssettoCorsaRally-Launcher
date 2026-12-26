using System.Diagnostics;
using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>
/// Makes the build's mappings (.usmap) with acr-mappings: the tool starts ACR through Steam (or attaches to a running
/// game), reads the engine's type data from outside the process (read-only, nothing is injected or written to the
/// game), writes the usmap and closes the game again. The launcher then proves the file on the stock tables and keeps
/// it in its own store, like a found one.
/// </summary>
public static class MappingsMaker
{
    public static string ToolExe => OperatingSystem.IsWindows() ? "acr-mappings.exe" : "acr-mappings";

    static readonly string[] ToolNames = OperatingSystem.IsWindows()
        ? [ToolExe]
        : [ToolExe, "acr-mappings.exe"];

    /// <summary>Where acr-mappings keeps its own cache (usmap + its sidecar); kept apart from the launcher's store.</summary>
    public static string ToolCache => Path.Combine(ToolsLocator.StoreDir, "acr-mappings");

    public static IEnumerable<string> ToolCandidates(LauncherSettings s)
    {
        if (!string.IsNullOrWhiteSpace(s.MappingsTool)) yield return s.MappingsTool;
        if (Environment.GetEnvironmentVariable("ACR_MAPPINGS_TOOL") is { Length: > 0 } env) yield return env;
        var app = AppContext.BaseDirectory;
        foreach (var name in ToolNames)
        {
            yield return Path.Combine(app, name);
            yield return Path.Combine(app, "tools", name);
            yield return Path.Combine(app, "tools", "acr-mappings", name);
            yield return Path.Combine(BundledTools.StoreToolsDir, name); // where the bundled copy goes if tools\ is read-only
        }
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0)
                foreach (var name in ToolNames)
                    yield return Path.Combine(dir.Trim('"'), name);
    }

    public static string? FindTool(LauncherSettings s)
    {
        BundledTools.EnsurePlaced(); // the copy carried inside the launcher, written next to it once
        return ToolCandidates(s).FirstOrDefault(p => { try { return File.Exists(p); } catch { return false; } });
    }

    public sealed record Result(bool Ok, string? Usmap, string Message);

    /// <summary>
    /// Whether to make mappings by itself now (called when ACR has just closed): only when no mappings read the
    /// installed build, the user hasn't turned it off, a tool is there, and it hasn't been tried for this build yet
    /// (so a failure, or the game start/stop the tool itself causes, never starts a loop).
    /// </summary>
    public static bool ShouldAutoMake(LauncherSettings s, string? buildId, bool mappingsFit, bool toolFound) =>
        s.AutoMakeMappings && buildId != null && !mappingsFit && toolFound && s.AutoMappingsTriedBuild != buildId;

    /// <param name="cacheDir">acr-mappings' cache (default <see cref="ToolCache"/>). A cached file for the build is
    /// returned without starting the game.</param>
    /// <param name="force">Make a new file even if the cache has one for this build.</param>
    public static async Task<Result> MakeAsync(GameInstall game, LauncherSettings settings, string tool,
        Action<string>? progress = null, string? cacheDir = null, bool force = false, bool allowBuildMismatch = false,
        CancellationToken ct = default)
    {
        void Say(string m) => progress?.Invoke(m);
        if (!File.Exists(tool)) return new(false, null, L.F("{0} not found at {1}", ToolExe, tool));
        if (game.BuildId == null) return new(false, null, L.T("The game's build id is unknown (no appmanifest_3917090.acf)."));
        cacheDir ??= ToolCache;
        Directory.CreateDirectory(cacheDir);

        var args = new List<string> { "dump", "--game", game.Root, "--cache-dir", cacheDir };
        if (force) args.Add("--force");
        // The tool's signatures are pinned to one game build; after an update it refuses unless told to try.
        // Safe to try: the result is proven on the stock tables below before anything uses it.
        if (allowBuildMismatch) args.Add("--allow-build-mismatch");
        var psi = new ProcessStartInfo(tool)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);

        Say(!force && File.Exists(Path.Combine(cacheDir, game.BuildId + ".usmap"))
            ? L.T("Using acr-mappings' cached file for this build…")
            : GameProcess.IsRunning()
            ? L.T("ACR is running: reading its data layout from it (it stays open)…")
            : L.T("Starting ACR to read its data layout (read-only, about a minute); it closes again by itself…"));
        var last = "";
        int code;
        try
        {
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + tool);
            void Line(string? l) { if (!string.IsNullOrWhiteSpace(l)) { last = l.Trim(); Say(last); } }
            p.OutputDataReceived += (_, e) => Line(e.Data);
            p.ErrorDataReceived += (_, e) => Line(e.Data);
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            try { await p.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            code = p.ExitCode;
        }
        catch (OperationCanceledException) { return new(false, null, L.T("Cancelled.")); }
        catch (Exception ex) { return new(false, null, L.F("{0} failed to run: {1}", ToolExe, ex.Message)); }

        var made = Path.Combine(cacheDir, game.BuildId + ".usmap");
        if (code != 0 || !File.Exists(made))
            return new(false, null, L.F("{0} stopped (exit {1}): {2}", ToolExe, code, last) +
                (!allowBuildMismatch && last.Contains("is not the build the signatures were verified on")
                    ? "  " + L.T("Tick \"Try with signatures from another build\" to try anyway.") : ""));

        // Prove it like any found file before the launcher relies on it.
        Say(L.T("Checking the new mappings on the stock car and stage tables…"));
        var oodle = settings.OodleDll;
        if (oodle == null || !File.Exists(oodle))
        {
            var found = ToolsLocator.Discover(game, settings, progress);
            oodle = found.Oodle;
            if (oodle == null) return new(false, made, L.T("Mappings made, but no Oodle runtime was found to check them."));
        }
        var (ok, detail) = await Task.Run(() =>
        {
            using var r = new ContentReader(game, made, oodle, ContentPaths.ImageCache);
            return r.CheckStock();
        }, ct);
        if (!ok) return new(false, made, L.F("The new mappings do not read the stock tables: {0}", detail));

        var kept = ToolsLocator.KeepMappings(game, settings, made, $"{ToolExe} dump");
        return new(true, kept, L.F("Mappings for build {0} made and checked ({1}).", game.BuildId, detail));
    }
}
