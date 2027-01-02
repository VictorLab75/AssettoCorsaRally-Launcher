using System.Globalization;

namespace AcrLauncher.Core;

/// <summary>A race option for the mod to write in the game: where (Target: "WeatherOptions", "RaceOptions",
/// "HardCoreOptions", "RacePenaltyOptions" on the Single Stage settings, or "DrivingAids"), the field path inside it
/// ("CarDamage.Wear"), its kind ("Bool", "Enum", "Weather", "Time", "Percent") and the value (number, 0/1, seconds, "random",
/// a level from 0 to 1).</summary>
public sealed record QuickOption(string Target, string Path, string Kind, string Value);

/// <summary>A game mode other than Single Stage: "timeattack" (car + stage), or "rally" (a rally weekend: a stock preset
/// row, and for a calendar of your own its stages, built on that preset in game).</summary>
public sealed record QuickMode(string Name, string? RallyPreset = null, string? RallyName = null, IReadOnlyList<RallyStage>? RallyStages = null)
{
    public static QuickMode TimeAttack => new("timeattack");
    public static QuickMode Rally(string preset, string? name = null, IReadOnlyList<RallyStage>? stages = null) => new("rally", preset, name, stages);
}

/// <summary>
/// Quick launch: the bundled UE4SS mod AcrQuickLaunch waits for the game's main menu, fires its own "QuickGoToTrack"
/// trigger (Single Stage, setup screens skipped) and sets the car and stage asked for here, or opens one of the
/// game's events. The request is a small key=value file the mod reads once and deletes.
/// </summary>
public static class QuickLaunch
{
    public const string ModName = "AcrQuickLaunch";

    /// <summary>%LOCALAPPDATA%\AcrLauncher as the mod sees it (on Linux in the game's Proton prefix).</summary>
    static string Dir => Path.Combine(GameFolders.LocalAppData, "AcrLauncher");
    public static string RequestPath => Path.Combine(Dir, "quicklaunch.txt");
    /// <summary>What the mod did, step by step (it appends; the launcher clears it before each quick launch).</summary>
    public static string LogPath => Path.Combine(Dir, "quicklaunch.log");
    /// <summary>Written by the mod: the game's own defaults of the options it was asked about ("Target|Path|Value"
    /// lines, read from the class defaults of the Single Stage settings and the driving aids).</summary>
    public static string DefaultsPath => Path.Combine(Dir, "gamedefaults.txt");

    /// <summary>"Target|Path" → value from <see cref="DefaultsPath"/>.</summary>
    public static Dictionary<string, string> ReadGameDefaults(string? path = null)
    {
        var res = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        path ??= DefaultsPath;
        if (!File.Exists(path)) return res;
        foreach (var line in File.ReadAllLines(path))
        {
            var parts = line.Split('|');
            if (parts.Length == 3 && parts.All(p => p.Length > 0)) res[parts[0] + "|" + parts[1]] = parts[2];
        }
        return res;
    }

    /// <summary>The mod as shipped with the launcher: <c>ue4ss\AcrQuickLaunch</c> next to the exe.
    /// (A dev build run from the source tree also finds the repo's <c>ue4ss\AcrQuickLaunch</c> above it.)</summary>
    public static string BundledModDir => BundledDir(ModName);

    internal static string BundledDir(string mod)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        {
            var dir = Path.Combine(d.FullName, "ue4ss", mod);
            if (File.Exists(Path.Combine(dir, "Scripts", "main.lua"))) return dir;
        }
        return Path.Combine(AppContext.BaseDirectory, "ue4ss", mod);
    }

    /// <summary>Copies the bundled mod into the game's UE4SS Mods folder (when missing or different) and switches it on
    /// in mods.txt; UE4SS itself first, when the game has none (<see cref="Ue4ssRuntime.Ensure"/>). Returns what was
    /// done, for the status line.</summary>
    public static string InstallMod(GameInstall g, string? bundledDir = null, string? ue4ssDir = null)
    {
        var ue4ss = Ue4ssRuntime.Ensure(g, ue4ssDir);
        var mod = InstallModOnly(g, bundledDir);
        return string.Join(", ", new[] { ue4ss, mod }.Where(s => s != ""));
    }

    static string InstallModOnly(GameInstall g, string? bundledDir)
    {
        var src = bundledDir ?? BundledModDir;
        var srcLua = Path.Combine(src, "Scripts", "main.lua");
        if (!File.Exists(srcLua)) throw new FileNotFoundException(L.T("The quick launch mod isn't next to the launcher."), srcLua);
        var dst = Path.Combine(g.Ue4ssModsDir, ModName, "Scripts", "main.lua");
        var copied = !File.Exists(dst) || !File.ReadAllBytes(dst).AsSpan().SequenceEqual(File.ReadAllBytes(srcLua));
        if (copied)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(srcLua, dst, overwrite: true);
        }
        var on = Ue4ssMods.IsOn(g, ModName);
        if (!on) Ue4ssMods.SetEnabled(g, ModName, true);
        return copied ? L.T("quick launch mod installed") : on ? "" : L.T("quick launch mod switched on");
    }

    /// <summary>The request's lines. A Single Stage takes car (DT_Cars row) + stage (DT_TracksVariants row), with an
    /// optional livery (DT_Liveries row) and options; an event (DT_FixedChallenges row) brings its own car and stage.</summary>
    public static IReadOnlyList<string> RequestLines(string? car, string? stage, bool skipSplash = true, bool quitOnExit = true,
        IEnumerable<QuickOption>? options = null, string? livery = null, string? eventId = null, long? created = null,
        IEnumerable<QuickOption>? asks = null, QuickMode? mode = null)
    {
        var lines = new List<string>();
        if (!string.IsNullOrEmpty(eventId)) lines.Add($"event={eventId}");
        if (mode is { } m)
        {
            lines.Add($"mode={m.Name}");
            if (!string.IsNullOrEmpty(m.RallyPreset)) lines.Add($"rally_preset={m.RallyPreset}");
            if (!string.IsNullOrEmpty(m.RallyName) && !m.RallyName.Contains('\n')) lines.Add($"rally_name={m.RallyName}");
            foreach (var l in RallyLimits.RequestLines(m.RallyStages ?? [])) lines.Add("rstage=" + l);
        }
        lines.Add($"car={car ?? ""}");
        lines.Add($"stage={stage ?? ""}");
        if (!string.IsNullOrEmpty(livery)) lines.Add($"livery={livery}");
        lines.Add($"skip_splash={(skipSplash ? 1 : 0)}");
        lines.Add($"quit_on_exit={(quitOnExit ? 1 : 0)}");
        foreach (var o in options ?? [])
        {
            if (new[] { o.Target, o.Path, o.Kind, o.Value }.Any(v => v.Contains('|') || v.Contains('\n'))) continue;
            lines.Add($"opt={o.Target}|{o.Path}|{o.Kind}|{o.Value}");
        }
        // Options whose game default the launcher doesn't know: the mod reads them in game (Value unused).
        foreach (var o in asks ?? [])
        {
            if (new[] { o.Target, o.Path, o.Kind }.Any(v => v.Contains('|') || v.Contains('\n'))) continue;
            lines.Add($"ask={o.Target}|{o.Path}|{o.Kind}");
        }
        lines.Add($"created={(created ?? DateTimeOffset.UtcNow.ToUnixTimeSeconds()).ToString(CultureInfo.InvariantCulture)}");
        return lines;
    }

    /// <summary>Writes the one-shot request and clears the old log.</summary>
    public static void WriteRequest(string? car, string? stage, bool skipSplash = true, bool quitOnExit = true,
        IEnumerable<QuickOption>? options = null, string? livery = null, string? eventId = null, IEnumerable<QuickOption>? asks = null,
        QuickMode? mode = null)
    {
        if (!GameFolders.Ready) throw new InvalidOperationException(L.T("Start the game once with Launch first: Proton makes the game's Windows folders on its first start."));
        Directory.CreateDirectory(Dir);
        File.WriteAllLines(RequestPath, RequestLines(car, stage, skipSplash, quitOnExit, options, livery, eventId, asks: asks, mode: mode));
        try { File.Delete(LogPath); } catch (IOException) { }
    }

    /// <summary>Drops a request the game never picked up (so a later normal start doesn't use it).</summary>
    public static void CancelRequest()
    {
        try { File.Delete(RequestPath); } catch (IOException) { } // also when its folder isn't there yet
    }

    public static bool RequestPending => File.Exists(RequestPath);

    /// <summary>The settings the mod's own check found missing or different once the stage started ("NOT SET WeatherOptions.Preset …").</summary>
    public static IReadOnlyList<string> NotSet(IEnumerable<string> log) =>
        log.Select(l => System.Text.RegularExpressions.Regex.Match(l, @"NOT SET (\S+)")).Where(m => m.Success).Select(m => m.Groups[1].Value).Distinct().ToList();

    public static string[] ReadLog() => File.Exists(LogPath) ? File.ReadAllLines(LogPath) : [];
}
