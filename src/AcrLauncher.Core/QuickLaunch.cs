using System.Globalization;

namespace AcrLauncher.Core;

/// <summary>
/// Quick launch: the bundled UE4SS mod AcrQuickLaunch waits for the game's main menu, fires its own "QuickGoToTrack"
/// trigger (Single Stage, setup screens skipped) and sets the car and stage asked for here. The request is a small
/// key=value file the mod reads once and deletes.
/// </summary>
public static class QuickLaunch
{
    public const string ModName = "AcrQuickLaunch";

    static string Dir => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");
    public static string RequestPath => Path.Combine(Dir, "quicklaunch.txt");
    /// <summary>What the mod did, step by step (it appends; the launcher clears it before each quick launch).</summary>
    public static string LogPath => Path.Combine(Dir, "quicklaunch.log");

    /// <summary>The mod as shipped with the launcher: <c>ue4ss\AcrQuickLaunch</c> next to the exe.
    /// (A dev build run from the source tree also finds the repo's <c>ue4ss\AcrQuickLaunch</c> above it.)</summary>
    public static string BundledModDir
    {
        get
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            {
                var dir = Path.Combine(d.FullName, "ue4ss", ModName);
                if (File.Exists(Path.Combine(dir, "Scripts", "main.lua"))) return dir;
            }
            return Path.Combine(AppContext.BaseDirectory, "ue4ss", ModName);
        }
    }

    /// <summary>Copies the bundled mod into the game's UE4SS Mods folder (when missing or different) and switches it on
    /// in mods.txt. Returns what was done, for the status line.</summary>
    public static string InstallMod(GameInstall g, string? bundledDir = null)
    {
        if (!Ue4ssMods.Installed(g)) throw new InvalidOperationException("UE4SS isn't installed in the game: quick launch needs it to run its mod.");
        var src = bundledDir ?? BundledModDir;
        var srcLua = Path.Combine(src, "Scripts", "main.lua");
        if (!File.Exists(srcLua)) throw new FileNotFoundException("The quick launch mod isn't next to the launcher.", srcLua);
        var dst = Path.Combine(g.Ue4ssModsDir, ModName, "Scripts", "main.lua");
        var copied = !File.Exists(dst) || !File.ReadAllBytes(dst).AsSpan().SequenceEqual(File.ReadAllBytes(srcLua));
        if (copied)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(srcLua, dst, overwrite: true);
        }
        var on = Ue4ssMods.ReadModsTxt(Ue4ssMods.ModsTxt(g)).TryGetValue(ModName, out var enabled) && enabled;
        if (!on) Ue4ssMods.SetEnabled(g, ModName, true);
        return copied ? "quick launch mod installed" : on ? "" : "quick launch mod switched on";
    }

    /// <summary>Writes the one-shot request (car = DT_Cars row, stage = DT_TracksVariants row) and clears the old log.</summary>
    public static void WriteRequest(string? car, string? stage, bool skipSplash = true, bool quitOnExit = true)
    {
        Directory.CreateDirectory(Dir);
        var created = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture);
        File.WriteAllLines(RequestPath, [$"car={car ?? ""}", $"stage={stage ?? ""}", $"skip_splash={(skipSplash ? 1 : 0)}", $"quit_on_exit={(quitOnExit ? 1 : 0)}", $"created={created}"]);
        try { File.Delete(LogPath); } catch (IOException) { }
    }

    /// <summary>Drops a request the game never picked up (so a later normal start doesn't use it).</summary>
    public static void CancelRequest()
    {
        try { File.Delete(RequestPath); } catch (IOException) { }
    }

    public static bool RequestPending => File.Exists(RequestPath);

    public static string[] ReadLog() => File.Exists(LogPath) ? File.ReadAllLines(LogPath) : [];
}
