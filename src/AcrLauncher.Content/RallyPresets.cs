using AcrLauncher.Core;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>One of the game's rally weekends (DT_RallyWeekendCalendarPreset): its name ("Rally Monte Carlo - 2 days"),
/// rally location (DT_TracksLocations row) and stages in driving order.</summary>
public sealed record RallyPreset(string Row, string Name, string Description, string Location, IReadOnlyList<RallyStage> Stages)
{
    public int Days => Stages.Count == 0 ? 0 : Stages.Max(s => s.Day);
}

/// <summary>The game's own time attack (DT_RaceEventConfigurations DefaultTimeAttack).</summary>
public sealed record TimeAttackDefaults(string Track, string EligibleCars, bool FixedWeather, double MaxDurationSeconds);

public sealed record RallyCatalog(IReadOnlyList<RallyPreset> Presets, TimeAttackDefaults? TimeAttack);

public sealed partial class ContentReader
{
    const string TRallyPresets = Db + "Common/DT_RallyWeekendCalendarPreset";

    /// <summary>EWeatherType::WT_CLEAR → its number (the order of the game's enum, as the mod writes it).</summary>
    static readonly string[] WeatherTypes =
    [
        "WT_CLEAR", "WT_LIGHT_CLOUDS", "WT_HEAVY_CLOUDS", "WT_LIGHT_FOG", "WT_HEAVY_FOG",
        "WT_LIGHT_RAIN", "WT_HEAVY_RAIN", "WT_STORM", "WT_LIGHT_SNOW", "WT_HEAVY_SNOW", "WT_BLIZZARD",
    ];

    public static string? WeatherNumber(string enumName)
    {
        var i = Array.IndexOf(WeatherTypes, enumName.Split(':')[^1]);
        return i < 0 ? null : i.ToString(System.Globalization.CultureInfo.InvariantCulture);
    }

    public static string WeatherEnum(string number) =>
        int.TryParse(number, out var i) && i >= 0 && i < WeatherTypes.Length ? WeatherTypes[i] : "";

    /// <summary>The rally weekend presets (stock tables; challenge-only calendars left out) and the time attack defaults.</summary>
    public RallyCatalog ReadRallies()
    {
        var presets = new List<RallyPreset>();
        TimeAttackDefaults? ta = null;
        lock (_lock)
        {
            foreach (var (row, r) in Table(_stock.Value, TRallyPresets) ?? [])
            {
                if (r.TryGetValue(out bool challenge, "bChallengeCalendar") && challenge) continue;
                var stages = new List<RallyStage>();
                var day = 0;
                foreach (var d in Items(r, "CalendarDays"))
                {
                    day++;
                    if (Struct(d) is not { } ds) continue;
                    foreach (var e in Items(ds, "Entries"))
                    {
                        if (Struct(e) is not { } es || Ref(es, "Track") is not { } track) continue;
                        string? weather = null;
                        int? start = null;
                        if (Prop(es, "WeatherOptions") is { } wo)
                        {
                            if (Prop(wo, "Preset") is { } p)
                                weather = p.TryGetValue(out bool random, "bRandom") && random ? "random"
                                    : p.TryGetValue(out FName wt, "WeatherType") ? WeatherNumber(wt.Text) : null;
                            if (Prop(wo, "StartingTime") is { } st) start = (int)Math.Round(st.GetOrDefault<float>("TimeSeconds"));
                        }
                        stages.Add(new RallyStage
                        {
                            Day = day, Track = track, Weather = weather, StartSeconds = start,
                            ServicePark = !string.Equals(Ref(es, "PreRaceZone"), "NoZone", StringComparison.OrdinalIgnoreCase),
                        });
                    }
                }
                presets.Add(new RallyPreset(row, Text(r, "Name") ?? row, Text(r, "PresetDescription") ?? "", Ref(r, "Location") ?? "", stages));
            }
            if ((Table(_stock.Value, TRaceEventConfigs) ?? []).TryGetValue("DefaultTimeAttack", out var cfg) &&
                Prop(cfg, "Value") is { } v && InstancedValue(v) is { } inst)
            {
                ta = new TimeAttackDefaults(Ref(inst, "Track") ?? "", Ref(inst, "EligibleCars") ?? "",
                    inst.TryGetValue(out bool fixedWeather, "bRequiresTrackFixedWeatherOptions") && fixedWeather,
                    inst.GetOrDefault<float>("RaceSessionMaxDuration"));
            }
        }
        return new RallyCatalog(presets, ta);
    }

    static IEnumerable<object?> Items(FStructFallback r, string name) =>
        r.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue switch
        {
            UScriptArray a => a.Properties.Select(p => p?.GenericValue),
            _ => [],
        };

    /// <summary>The payload of an InstancedStruct { Type, Value } (RaceEventConfiguration.Value), when CUE4Parse read it.</summary>
    static FStructFallback? InstancedValue(FStructFallback outer)
    {
        foreach (var p in outer.Properties)
            if (p.Name.Text == "Value" && Struct(p.Tag?.GenericValue) is { } s) return s;
        return outer.Properties.Any(p => p.Name.Text == "Track") ? outer : null;
    }
}
