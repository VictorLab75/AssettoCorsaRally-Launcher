using System.Globalization;

namespace AcrLauncher.Core;

/// <summary>One stage of a rally weekend: the day it's driven on (1 = first), the stage (DT_TracksVariants row),
/// a service park before it or not, the weather (EWeatherType number, "random", or null = the preset's own) and the
/// start time in seconds of the day (null = the preset's own).</summary>
public sealed class RallyStage
{
    public int Day { get; set; } = 1;
    public string Track { get; set; } = "";
    public bool ServicePark { get; set; } = true;
    public string? Weather { get; set; }
    public int? StartSeconds { get; set; }

    public RallyStage Copy() => (RallyStage)MemberwiseClone();
}

/// <summary>A rally weekend of your own, kept in the launcher's settings: a name, the stock preset it was made from
/// (DT_RallyWeekendCalendarPreset row, which also fixes the rally location) and its stages in driving order.</summary>
public sealed class CustomRally
{
    public string Name { get; set; } = "";
    public string BasePreset { get; set; } = "";
    public string Location { get; set; } = "";
    public List<RallyStage> Stages { get; set; } = [];
}

/// <summary>The game's limits for a rally weekend calendar (DefaultRally: MaxCalendarDays, MaxSubEventsPerDay).</summary>
public static class RallyLimits
{
    public const int MaxDays = 4;
    /// <summary>The menu's own limit per day (the stock Alsace 2-day preset has 5 on its first day, so not enforced).</summary>
    public const int MaxStagesPerDay = 4;

    /// <summary>What's wrong with a calendar for the game, or null when it's fine.</summary>
    public static string? Problem(IReadOnlyList<RallyStage> stages)
    {
        if (stages.Count == 0) return L.T("Add at least one stage.");
        if (stages.Any(s => string.IsNullOrEmpty(s.Track))) return L.T("Every stage needs a stage picked.");
        var days = stages.Select(s => s.Day).ToList();
        if (days.Any(d => d < 1 || d > MaxDays)) return L.F("A rally has at most {0} days.", MaxDays);
        for (var i = 1; i < days.Count; i++)
            if (days[i] < days[i - 1]) return L.T("Stages must be in day order.");
        var distinct = days.Distinct().OrderBy(d => d).ToList();
        for (var i = 0; i < distinct.Count; i++)
            if (distinct[i] != i + 1) return L.T("Days must follow each other (no empty day).");
        return null;
    }

    /// <summary>The request's rstage lines (see the mod): day|track|service park|weather|start.</summary>
    public static IEnumerable<string> RequestLines(IEnumerable<RallyStage> stages) =>
        stages.Select(s => string.Join('|', s.Day.ToString(CultureInfo.InvariantCulture), s.Track, s.ServicePark ? "1" : "0",
            s.Weather ?? "", s.StartSeconds?.ToString(CultureInfo.InvariantCulture) ?? ""))
            .Where(l => !l.Contains('\n') && l.Split('|').Length == 5);
}

/// <summary>
/// The restart key the launcher's UE4SS mod listens for in every session (the game has no restart input; the mod walks
/// the pause menu's Restart): restart.txt next to the quick launch request, read when the game starts. A wheel or pedal
/// button is read by the launcher itself, which writes restart.flag while the game runs.
/// </summary>
public static class RestartKey
{
    static string Dir => Path.GetDirectoryName(QuickLaunch.RequestPath)!;
    public static string ConfigPath => Path.Combine(Dir, "restart.txt");
    public static string FlagPath => Path.Combine(Dir, "restart.flag");

    /// <summary>UE4SS key names offered (its Key table).</summary>
    public static readonly string[] Keys =
    [
        "F1", "F2", "F3", "F4", "F5", "F6", "F7", "F8", "F9", "F10", "F11", "F12",
        "R", "T", "Y", "U", "I", "O", "P", "BACKSPACE", "INS", "DEL", "HOME", "END", "PAGE_UP", "PAGE_DOWN",
        "NUM_ZERO", "NUM_ONE", "NUM_TWO", "NUM_THREE", "NUM_FOUR", "NUM_FIVE", "NUM_SIX", "NUM_SEVEN", "NUM_EIGHT", "NUM_NINE",
    ];

    public static IReadOnlyList<string> ConfigLines(string? key, bool ctrl, bool shift, bool alt) =>
        string.IsNullOrEmpty(key) || !Keys.Contains(key)
            ? []
            : [$"key={key}", $"ctrl={(ctrl ? 1 : 0)}", $"shift={(shift ? 1 : 0)}", $"alt={(alt ? 1 : 0)}"];

    /// <summary>Writes restart.txt (or removes it when no key is set). Read by the game at its next start.</summary>
    public static void WriteConfig(string? key, bool ctrl, bool shift, bool alt, string? path = null)
    {
        path ??= ConfigPath;
        var lines = ConfigLines(key, ctrl, shift, alt);
        if (lines.Count == 0) { try { File.Delete(path); } catch (IOException) { } return; }
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllLines(path, lines);
    }

    /// <summary>Asks the running game for a restart (the mod picks it up within a quarter of a second).</summary>
    public static void Signal(string? path = null)
    {
        path ??= FlagPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
    }
}
