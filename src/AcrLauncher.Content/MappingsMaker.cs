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
    /// <summary>On Linux the tool's own Linux build, which reads the game running under Proton.</summary>
    public static readonly string ToolExe = OperatingSystem.IsWindows() ? "acr-mappings.exe" : "acr-mappings";

    /// <summary>Where acr-mappings keeps its own cache (usmap + its sidecar); kept apart from the launcher's store.</summary>
    public static string ToolCache => Path.Combine(ToolsLocator.StoreDir, "acr-mappings");

    public static IEnumerable<string> ToolCandidates(LauncherSettings s)
    {
        if (!string.IsNullOrWhiteSpace(s.MappingsTool)) yield return s.MappingsTool;
        if (Environment.GetEnvironmentVariable("ACR_MAPPINGS_TOOL") is { Length: > 0 } env) yield return env;
        var app = AppContext.BaseDirectory;
        yield return Path.Combine(app, ToolExe);
        yield return Path.Combine(app, "tools", ToolExe);
        yield return Path.Combine(app, "tools", "acr-mappings", ToolExe);
        yield return Path.Combine(BundledTools.StoreToolsDir, ToolExe); // where the bundled copy goes if tools\ is read-only
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            if (dir.Length > 0) yield return Path.Combine(dir.Trim('"'), ToolExe);
    }

    public static string? FindTool(LauncherSettings s)
    {
        BundledTools.EnsurePlaced(); // the copy carried inside the launcher, written next to it once
        return ToolCandidates(s).FirstOrDefault(p => { try { return File.Exists(p); } catch { return false; } });
    }

    /// <param name="Denied">Windows refused to open the game's process: mostly Steam or the game runs as administrator.</param>
    public sealed record Result(bool Ok, string? Usmap, string Message, bool Denied = false);

    /// <summary>acr-mappings' own words when OpenProcess is refused (E_ACCESSDENIED, in every Windows language).</summary>
    internal static bool IsDenied(string line) => line.Contains("OpenProcess", StringComparison.OrdinalIgnoreCase) && line.Contains("0x80070005", StringComparison.OrdinalIgnoreCase);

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
    /// <param name="asAdmin">Run the tool as administrator (Windows asks the player). The game is started from here
    /// when it isn't running, so that Steam never becomes an administrator's through the tool, and stays open.</param>
    public static async Task<Result> MakeAsync(GameInstall game, LauncherSettings settings, string tool,
        Action<string>? progress = null, string? cacheDir = null, bool force = false, bool allowBuildMismatch = false,
        CancellationToken ct = default, bool asAdmin = false)
    {
        void Say(string m) => progress?.Invoke(m);
        if (!File.Exists(tool)) return new(false, null, L.F("{0} not found at {1}", ToolExe, tool));
        if (game.BuildId == null) return new(false, null, L.T("The game's build id is unknown (no appmanifest_3917090.acf)."));
        using var log = ActionLog.During("making mappings");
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
        if (asAdmin)
        {
            args.AddRange(["--exe-wait", "--timeout", "180"]);
            // Windows gives no output of a program started this way: only its exit code and its file
            psi = new ProcessStartInfo(tool) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        }
        foreach (var a in args) psi.ArgumentList.Add(a);

        Say(asAdmin ? L.T("Windows asks whether acr-mappings may run as administrator. Leave ACR open…")
            : !force && File.Exists(Path.Combine(cacheDir, game.BuildId + ".usmap"))
            ? L.T("Using acr-mappings' cached file for this build…")
            : GameProcess.IsRunning()
            ? L.T("ACR is running: reading its data layout from it (it stays open)…")
            : L.T("Starting ACR to read its data layout (read-only, about a minute); it closes again by itself…"));
        var last = "";
        int code;
        try
        {
            if (asAdmin && !GameProcess.IsRunning()) GameProcess.LaunchViaSteam();
            using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + tool);
            void Line(string? l) { if (!string.IsNullOrWhiteSpace(l)) { last = l.Trim(); Say(last); } }
            p.OutputDataReceived += (_, e) => Line(e.Data);
            p.ErrorDataReceived += (_, e) => Line(e.Data);
            if (!asAdmin) { p.BeginOutputReadLine(); p.BeginErrorReadLine(); }
            try { await p.WaitForExitAsync(ct); }
            catch (OperationCanceledException) { try { p.Kill(true); } catch { } throw; }
            code = p.ExitCode;
        }
        catch (OperationCanceledException) { return new(false, null, L.T("Cancelled.")); }
        catch (System.ComponentModel.Win32Exception ex) when (asAdmin && ex.NativeErrorCode == 1223) { return new(false, null, L.T("Cancelled."), Denied: true); } // "No" to Windows' question
        catch (Exception ex) { return new(false, null, L.F("{0} failed to run: {1}", ToolExe, ex.Message)); }

        var made = Path.Combine(cacheDir, game.BuildId + ".usmap");
        if (asAdmin && (code != 0 || !File.Exists(made)))
            return new(false, null, L.F("It didn't work as administrator either (exit {0}). An antivirus may be blocking acr-mappings.exe.", code));
        if (code != 0 && IsDenied(last))
            return new(false, null, L.T("Windows didn't let the launcher read the game. Steam or the game probably runs as administrator. Leave ACR open and click Try as administrator, or close ACR and Steam, start Steam normally and make the mappings again."), Denied: true);
        if (code != 0 || !File.Exists(made))
            return new(false, null, L.F("{0} stopped (exit {1}): {2}", ToolExe, code, last) +
                (!allowBuildMismatch && last.Contains("is not the build the signatures were verified on")
                    ? "  " + L.T("Switch on \"Try with signatures from another build\" to try anyway.") : ""));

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
        return new(true, kept, L.F("Mappings for build {0} made and checked ({1}).", game.BuildId, detail) + (asAdmin ? " " + L.T("You can close ACR now.") : ""));
    }
}
