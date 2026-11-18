using System.Reflection;
using System.Text.RegularExpressions;
using AcrLauncher.Core;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

public sealed record ChallengeCategory(string Row, string Name, int Index);

public sealed record ChallengeGroup(string Row, string Category, int Index, string Name, string LongName,
    string Description, int RequiredMedals, ContentImage? Tile, ContentImage? Background, IReadOnlyList<string> Challenges);

/// <summary>One fixed challenge (the game's "events"): a time attack against medal times, or a stage against AI
/// with medal positions.</summary>
public sealed record Challenge(string Row, string Group, int Index, string Name, string LongName, string Description,
    string EventType, string EventTypeName, string TrackRow, string? CarRow, string Weather, double StartSeconds,
    IReadOnlyDictionary<Medal, double> MedalSeconds, IReadOnlyDictionary<Medal, int> MedalPositions,
    IReadOnlyList<string> Required)
{
    public bool ByTime => MedalSeconds.Count > 0;

    /// <summary>Medal a result earns: the game's own medal from the save wins; this is for "next medal" hints.</summary>
    public Medal MedalFor(double? seconds, int? position)
    {
        foreach (var m in new[] { Medal.Gold, Medal.Silver, Medal.Bronze })
        {
            if (seconds is { } s && MedalSeconds.TryGetValue(m, out var t) && s <= t) return m;
            if (position is { } p && MedalPositions.TryGetValue(m, out var q) && p <= q) return m;
        }
        return Medal.None;
    }
}

public sealed class ChallengeCatalog
{
    public List<ChallengeCategory> Categories { get; } = [];
    public List<ChallengeGroup> Groups { get; } = [];
    public Dictionary<string, Challenge> Challenges { get; } = new(StringComparer.OrdinalIgnoreCase);
}

public sealed partial class ContentReader
{
    const string TChallenges = Db + "Challenges/DT_FixedChallenges", TGroups = Db + "Challenges/DT_FixedChallengesGroups",
        TCategories = Db + "Challenges/DT_FixedChallengesGroupsCategories", TChallengeTex = Db + "Challenges/DT_ChallengesTextures",
        TAvailableCars = Db + "Common/DT_AvailableCars", TEventTypes = Db + "Common/DT_RaceEventTypes";

    /// <summary>The game's fixed challenges (Events menu), from the stock tables.</summary>
    public ChallengeCatalog ReadChallenges()
    {
        var cat = new ChallengeCatalog();
        Dictionary<string, FStructFallback> T(string path) => Table(_stock.Value, path) ?? [];
        lock (_lock)
        {
            var tex = T(TChallengeTex);
            var avail = T(TAvailableCars);
            var types = T(TEventTypes);

            foreach (var (row, r) in T(TCategories))
                cat.Categories.Add(new ChallengeCategory(row, Text(r, "Name") ?? row, r.GetOrDefault<int>("Index")));
            cat.Categories.Sort((a, b) => a.Index.CompareTo(b.Index));

            foreach (var (row, r) in T(TGroups))
            {
                var tiles = new List<ContentImage>();
                AddImage(tiles, "Tile", Ref(r, "Image"), tex, ContentSource.Stock);
                var bgs = new List<ContentImage>();
                AddImage(bgs, "Background", Ref(r, "BackgroundGroupImage"), tex, ContentSource.Stock);
                cat.Groups.Add(new ChallengeGroup(row, Ref(r, "Category") ?? "", r.GetOrDefault<int>("Index"),
                    Text(r, "Name") ?? row, Text(r, "NameLong") ?? "", Plain(Text(r, "Description")),
                    r.GetOrDefault<int>("RequiredMedals"), tiles.FirstOrDefault(), bgs.FirstOrDefault(), RefList(r, "Challenges")));
            }

            foreach (var (row, r) in T(TChallenges))
            {
                var config = Prop(r, "Configuration");
                var type = config != null ? Ref(config, "Type") ?? "" : "";
                var value = Prop(config, "Value");
                string track = "", weather = "";
                string? car = null;
                double start = 0;
                if (value != null)
                {
                    track = Ref(value, "Track") ?? "";
                    if (Ref(value, "EligibleCars") is { } ac && avail.TryGetValue(ac, out var acRow)) car = FirstCar(acRow);
                    if (Prop(value, "WeatherOptions") is { } wo)
                    {
                        if (Prop(wo, "Preset") is { } preset && preset.TryGetValue(out FName wt, "WeatherType")) weather = wt.Text;
                        if (Prop(wo, "StartingTime") is { } st) start = st.GetOrDefault<float>("TimeSeconds");
                    }
                }
                var secs = new Dictionary<Medal, double>();
                var pos = new Dictionary<Medal, int>();
                if (Prop(r, "MedalCriteria") is { } crit)
                {
                    foreach (var (k, val) in MapEntries(crit, "Times"))
                        if (Ticks(val) is { } t) secs[k] = t / 1e7;
                    foreach (var (k, val) in MapEntries(crit, "Positions"))
                        if (val is int p) pos[k] = p;
                }
                var typeName = types.TryGetValue(type, out var tr) ? Text(tr, "RaceEventTypeName") ?? type : type;
                cat.Challenges[row] = new Challenge(row, Ref(r, "Group") ?? "", r.GetOrDefault<int>("Index"),
                    Text(r, "Name") ?? row, Text(r, "NameLong") ?? "", Plain(Text(r, "Description")), type, typeName,
                    track, car, weather, start, secs, pos, RefList(r, "RequiredChallenges"));
            }
        }
        cat.Groups.Sort((a, b) => (a.Category, a.Index).CompareTo((b.Category, b.Index)));
        return cat;
    }

    /// <summary>"&lt;StyleBold&gt;Saverne&lt;/&gt;" → "Saverne".</summary>
    static string Plain(string? s) => s == null ? "" : Regex.Replace(s, "<[^>]*>", "").Replace("\r\n", "\n").Trim();

    /// <summary>A struct property, unwrapped (plain, script or instanced struct).</summary>
    static FStructFallback? Prop(FStructFallback? r, string name) =>
        Struct(r?.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue);

    static FStructFallback? Struct(object? v) => v switch
    {
        FStructFallback s => s,
        FScriptStruct ss => Struct(ss.StructType),
        null => null,
        _ => Member(v, "NonConstStruct") as FStructFallback, // FInstancedStruct
    };

    static object? Member(object o, string name)
    {
        var t = o.GetType();
        return t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o)
               ?? t.GetField(name, BindingFlags.Public | BindingFlags.Instance)?.GetValue(o);
    }

    /// <summary>Timespan / DateTime value (however the reader wraps it) → ticks.</summary>
    static long? Ticks(object? v) => v switch
    {
        null => null,
        long l => l,
        FScriptStruct ss => Ticks(ss.StructType),
        FStructFallback s => s.TryGetValue(out long t, "Ticks") ? t : null,
        _ => Member(v, "Ticks") is { } t ? Convert.ToInt64(t) : null,
    };

    static IEnumerable<(Medal medal, object? value)> MapEntries(FStructFallback r, string name)
    {
        if (r.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue is not UScriptMap map) yield break;
        foreach (var (k, v) in map.Properties)
        {
            var key = k?.GenericValue?.ToString() ?? "";
            var medal = key.EndsWith("Gold") ? Medal.Gold : key.EndsWith("Silver") ? Medal.Silver
                : key.EndsWith("Bronze") ? Medal.Bronze : Medal.None;
            if (medal != Medal.None) yield return (medal, v?.GenericValue);
        }
    }

    static List<string> RefList(FStructFallback r, string name)
    {
        // DBReference lists are TArray or TSet depending on the table.
        var list = new List<string>();
        var items = r.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue switch
        {
            UScriptArray a => a.Properties,
            UScriptSet s => s.Properties,
            _ => null,
        };
        foreach (var p in items ?? [])
            if (Struct(p?.GenericValue) is { } s && s.TryGetValue(out FName row, "Row") && !row.IsNone) list.Add(row.Text);
        return list;
    }

    /// <summary>AvailableCars row → the first car it names (CarClasses: { class → { Cars: [ref] } }).</summary>
    static string? FirstCar(FStructFallback r)
    {
        if (!r.TryGetValue(out UScriptMap map, "CarClasses")) return null;
        foreach (var (_, v) in map.Properties)
            if (Struct(v?.GenericValue) is { } s && RefList(s, "Cars").FirstOrDefault() is { } car) return car;
        return null;
    }
}
