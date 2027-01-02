using System.Text.RegularExpressions;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>How an option is set: on/off, one value of an enum, a weather type (or random), a start time, a level from 0 to 100 %
/// (written as 0–1).</summary>
public enum OptionKind { Bool, Enum, Weather, Time, Percent }

/// <summary>One value of an option: what the quick launch mod writes (an enum number, 0/1, seconds, "random")
/// and the game's name for it.</summary>
/// <summary>A value of an option: its number and label (in the launcher's language), and the game's English label.</summary>
public sealed record OptionChoice(string Value, string Label, string? English = null);

/// <summary>
/// One of the game's race options, read from its option asset (DA_&lt;Key&gt;Option): the label, the help text,
/// which struct field it sets and its values with the game's names. <see cref="Target"/> says where the quick
/// launch mod writes it: the Single Stage settings ("WeatherOptions", "RaceOptions", "HardCoreOptions",
/// "RacePenaltyOptions") or the player's driving aids ("DrivingAids").
/// </summary>
public sealed record GameOptionDef(string Key, string Page, string Label, string Description, string Target,
    string Path, OptionKind Kind, IReadOnlyList<OptionChoice> Choices)
{
    /// <summary>The heading the game shows the option under on its page ("Event Start Time"…), or "".</summary>
    public string Section { get; init; } = "";
    /// <summary>The game's default value (one of <see cref="Choices"/>), when the game data has it: the weather
    /// options from the default Single Stage (DT_RaceEventConfigurations "DefaultSingleStage"). Null otherwise.</summary>
    public string? Default { get; init; }
    /// <summary>A driving aid: the player's own choice in the game, for every race. It has no default here, so it is
    /// left as set in the game until one is picked in the launcher.</summary>
    public bool IsPlayerChoice => Target == "DrivingAids";
    /// <summary>The default its row starts at: the game data's, else the one the mod read in game (Target|Path);
    /// null (unknown, or a <see cref="IsPlayerChoice"/>) starts it at "Game setting".</summary>
    public string? StartValue(IReadOnlyDictionary<string, string> readInGame) =>
        IsPlayerChoice ? null : Default ?? readInGame.GetValueOrDefault(Target + "|" + Path);
    /// <summary>When the game locks this option (other options' values), in the asset's order: the first that
    /// holds applies.</summary>
    public IReadOnlyList<OptionLock> Locks { get; init; } = [];
    /// <summary>The lowest level the game allows while a weather is the starting one (EWeatherType number → 0–1): the road
    /// is never dry at the start in the rain. Empty for every other option.</summary>
    public IReadOnlyDictionary<string, double> MinByWeather { get; init; } = new Dictionary<string, double>();
}

public sealed partial class ContentReader
{
    const string OptionsDir = "acr/Content/Data/Options/UIConfigurations/";
    const string TStringIds = Db + "Options/DT_StringIds", TWeatherTypes = Db + "Common/DT_WeatherTypes";
    const string StOptions = "acr/Content/Data/Localization/Options/ST_Options";
    const string StMenu = "acr/Content/Data/Localization/Menu/ST_Menu";
    const string TOptions = Db + "Options/DT_Options", TOptionsGroups = Db + "Options/DT_OptionsGroups";
    const string OptionHandlers = "acr/Content/Data/Options/SubsystemConfiguration/DA_OptionHandlersConfigurationDataAsset";
    const string TRaceEventConfigs = Db + "Common/DT_RaceEventConfigurations";

    /// <summary>Home's pages as the game builds them: option groups of DT_OptionsGroups in order, each under the
    /// game's heading (ST_Menu key; the race and assist pages have none).</summary>
    static readonly (string Page, string Group, string? Heading)[] OptionGroups =
    [
        ("Weather", "WeatherTimeOfDayOptions", "WEATHER_START_TIME_TITLE"),
        ("Weather", "WeatherSetupOptions", "WEATHER_FORECAST_TITLE"),
        ("Weather", "WeatherTrackConditionOptions", "WEATHER_TRACKCONDITION_TITLE"),
        ("Race", "RaceOptions", null),
        ("Assists", "DrivingAidsOptions", null),
    ];

    /// <summary>Fallback when the option groups can't be read: the options shown on Home's pop-ups, by page, in
    /// the game's order.</summary>
    static readonly (string Page, string[] Keys)[] OptionPages =
    [
        ("Weather", ["WeatherStartingTime", "WeatherTimeSpeed", "WeatherPreset", "DynamicWeather", "TargetWeatherPreset",
                     "TargetWeatherProbability", "WeatherPersistency", "StartingWetness", "StartingSnow", "StartingGrip"]),
        ("Race", ["ManualRespawn", "HardCore", "CarDamages", "CarDamagesGraphical", "CarDamagesCollisions", "CarDamagesWear",
                  "CarDamagesMechanicalFailures", "RacePenalty"]),
        ("Assists", ["Transmission", "AbsLevel", "TCLevel", "HandbrakeStartingHelp", "AutomaticClutch", "CarIgnition",
                     "StartSequenceType", "GearDownProtection"]),
    ];

    /// <summary>The settings a Single Stage has. Not FreePracticeRaceOptions (Free Drive): the game's race page lists it, but
    /// only a free practice has it, and a quick launch always starts a Single Stage (report FNERLE, 2026-12-27).</summary>
    static readonly HashSet<string> Targets = ["WeatherOptions", "RaceOptions", "HardCoreOptions", "RacePenaltyOptions"];

    /// <summary>Defaults the game's own menus show on a fresh Single Stage (Race Settings page,
    /// in-game screenshots 2026-11-18), by option key → the game's label for the value. The game data has no table
    /// for them; used when the data gives no default.</summary>
    static readonly Dictionary<string, string> MenuDefaults = new(StringComparer.OrdinalIgnoreCase)
    {
        ["ManualRespawn"] = "On", ["HardCore"] = "Off", ["CarDamages"] = "Off",
        ["CarDamagesGraphical"] = "On", ["CarDamagesCollisions"] = "Light", ["CarDamagesWear"] = "Light",
        ["CarDamagesMechanicalFailures"] = "Light", ["RacePenalty"] = "Light",
    };

    public List<GameOptionDef> ReadGameOptions(List<string>? problems = null)
    {
        var list = new List<GameOptionDef>();
        lock (_lock)
        {
            var p = _stock.Value;
            var ids = Table(p, TStringIds) ?? [];
            var st = StringTable(p, StOptions);
            var weather = Table(p, TWeatherTypes) ?? [];
            var enums = p.MappingsContainer?.MappingsForGame?.Enums;

            string Label(string id)
            {
                if (ids.TryGetValue(id, out var r) && Text(r, "StringId") is { } t) return t;
                return st.TryGetValue(id, out var s) ? s.Text : id;
            }
            string English(string id)
            {
                if (ids.TryGetValue(id, out var r) && r.TryGetValue(out FText t, "StringId")) return SourceText(t);
                return st.TryGetValue(id, out var s) ? s.Source : id;
            }
            OptionChoice Choice(string value, string id) => new(value, Label(id), English(id));
            List<OptionChoice> EnumChoices(string enumName, ICollection<string>? excluded = null)
            {
                var res = new List<OptionChoice>();
                if (enums == null || !enums.TryGetValue(enumName, out var values)) return res;
                foreach (var (num, name) in values.OrderBy(kv => kv.Key))
                {
                    var full = $"{enumName}::{name}";
                    if (name.EndsWith("_MAX") || name == "Count" || excluded?.Contains(full) == true) continue;
                    res.Add(Choice(num.ToString(), full));
                }
                return res;
            }

            var menu = StringTable(p, StMenu);
            // The default Single Stage: its weather options are the game's defaults for the weather page.
            FStructFallback? defaultWeather = null;
            try
            {
                if (Table(p, TRaceEventConfigs) is { } cfgs && cfgs.TryGetValue("DefaultSingleStage", out var ss))
                    defaultWeather = Prop(Prop(Prop(ss, "Value"), "Value"), "WeatherOptions");
            }
            catch (Exception ex) { problems?.Add("default Single Stage: " + ex.Message); }

            string? EnumNumber(string full) // "EWeatherSpeed::WT_SPEEDREALISTIC" -> its number
            {
                var i = full.IndexOf("::", StringComparison.Ordinal);
                if (i < 0 || enums == null || !enums.TryGetValue(full[..i], out var vals)) return null;
                var name = full[(i + 2)..];
                foreach (var (num, n) in vals) if (n == name) return num.ToString();
                return null;
            }
            string? DefaultOf(FStructFallback root, IReadOnlyList<string> path, OptionKind kind)
            {
                var st = root;
                for (var i = 0; i < path.Count - 1; i++)
                    if (Prop(st, path[i]) is not { } next) return null; else st = next;
                var last = path[^1];
                switch (kind)
                {
                    case OptionKind.Bool:
                        return st.TryGetValue(out bool b, last) ? (b ? "1" : "0") : null;
                    case OptionKind.Enum:
                        return st.TryGetValue(out FName e, last) ? EnumNumber(e.Text) : null;
                    case OptionKind.Time:
                        return Prop(st, last) is { } t && t.TryGetValue(out float sec, "TimeSeconds")
                            ? ((int)Math.Round(sec)).ToString() : null;
                    case OptionKind.Weather:
                        if (Prop(st, last) is not { } wp) return null;
                        if (wp.TryGetValue(out bool rnd, "bRandom") && rnd) return "random";
                        return wp.TryGetValue(out FName wt, "WeatherType") ? EnumNumber(wt.Text) : null;
                    case OptionKind.Percent:
                        return Level(st.GetOrDefault<float>(last));
                }
                return null;
            }
            // the lowest starting wetness (and snow, should the game get one) per starting weather
            Dictionary<string, double> MinLevels(string handler)
            {
                var res = new Dictionary<string, double>();
                if (!p.TryLoadPackage(OptionHandlers + ".uasset", out var hp) || hp == null) return res;
                var h = hp.GetExports().FirstOrDefault(e => e.ExportType == handler);
                if (h == null || !h.TryGetValue(out UScriptMap per, "PerWeatherTypeMin")) return res;
                foreach (var (k, v) in per.Properties)
                    if (EnumNumber(k?.GenericValue?.ToString() ?? "") is { } num && v?.GenericValue is float min) res[num] = min;
                return res;
            }
            var groups = Table(p, TOptionsGroups);
            var optionRows = Table(p, TOptions);
            // (page, section, DA key) in the game's order; options the launcher can't set drop out below.
            var wanted = new List<(string Page, string Section, string Key)>();
            if (groups != null && optionRows != null)
            {
                foreach (var (page, group, heading) in OptionGroups)
                {
                    if (!groups.TryGetValue(group, out var g) || !g.TryGetValue(out UScriptArray values, "Values")) continue;
                    var section = heading != null && menu.TryGetValue(heading, out var h) ? h.Text : "";
                    foreach (var v in values.Properties)
                    {
                        if (v.GetValue(typeof(FStructFallback)) is not FStructFallback rf || !rf.TryGetValue(out FName row, "Row")) continue;
                        if (!optionRows.TryGetValue(row.Text, out var orow)) continue;
                        var asset = orow.GetOrDefault<FSoftObjectPath>("Value").AssetPathName.Text; // /Game/…/DA_XOption.DA_XOption
                        var m = Regex.Match(asset, @"/DA_(\w+)Option\.");
                        if (m.Success) wanted.Add((page, section, m.Groups[1].Value));
                    }
                }
            }
            if (wanted.Count == 0)
                foreach (var (page, keys) in OptionPages) foreach (var key in keys) wanted.Add((page, "", key));

            foreach (var (page, section, key) in wanted)
            {
                try
                {
                    if (!p.TryLoadPackage(OptionsDir + "DA_" + key + "Option.uasset", out var pkg) || pkg == null) continue;
                    var exports = pkg.GetExports().ToList();
                    var main = exports.FirstOrDefault(e => e.TryGetValue(out FStructFallback _, "PropertyReference"));
                    if (main == null) continue;
                    var pr = main.GetOrDefault<FStructFallback>("PropertyReference");
                    var structName = pr.GetOrDefault<FPackageIndex>("Struct")?.Name ?? "";
                    var path = pr.GetOrDefault<FName[]>("Path")?.Select(n => n.Text).ToList() ?? [];
                    string target;
                    if (Targets.Contains(structName)) target = structName;
                    else if (structName == "GameOptions" && path.Count > 1 && path[0] == "DrivingAids") { target = "DrivingAids"; path.RemoveAt(0); }
                    else continue;

                    var label = main.TryGetValue(out FText ot, "OptionText") ? ot.Text : key;
                    var desc = Plain(main.TryGetValue(out FText dt, "OptionDescriptionText") ? dt.Text : null);
                    var types = exports.Select(e => e.ExportType).ToList();
                    OptionKind kind;
                    List<OptionChoice> choices;
                    if (types.Contains("SettingValueProviderWeatherTime"))
                    {
                        kind = OptionKind.Time;
                        choices = Enumerable.Range(0, 48).Select(i => new OptionChoice((i * 1800).ToString(), $"{i / 2:00}:{(i % 2) * 30:00}")).ToList();
                    }
                    else if (types.Contains("SettingValueProviderWeatherPreset"))
                    {
                        kind = OptionKind.Weather;
                        choices = [];
                        var en = enums != null && enums.TryGetValue("EWeatherType", out var ev) ? ev : null;
                        foreach (var (_, wr) in weather)
                        {
                            var v = wr.GetOrDefault<FName>("Value").Text; // "EWeatherType::WT_CLEAR"
                            var name = v.Contains("::") ? v[(v.IndexOf("::", StringComparison.Ordinal) + 2)..] : v;
                            var num = en?.FirstOrDefault(kv => kv.Value == name).Key;
                            if (en == null || !en.Values.Contains(name)) continue;
                            choices.Add(Choice(num!.Value.ToString(), "EWeatherType::" + name));
                        }
                        var random = exports.FirstOrDefault(e => e.ExportType == "SettingValueProviderWeatherPreset")
                            ?.GetOrDefault<FName>("RandomPresetKey").Text;
                        if (!string.IsNullOrEmpty(random) && random != "None") choices.Add(Choice("random", random));
                    }
                    else if (exports.FirstOrDefault(e => e.ExportType == "SettingDiscreteValueProviderEnum") is { } ep)
                    {
                        kind = OptionKind.Enum;
                        var er = ep.GetOrDefault<FStructFallback>("EnumReference");
                        var enumName = er?.GetOrDefault<FPackageIndex>("Value")?.Name ?? "";
                        var excluded = ep.GetOrDefault<FName[]>("ExcludedElements")?.Select(n => n.Text).ToHashSet() ?? [];
                        choices = EnumChoices(enumName, excluded);
                    }
                    else if (types.Contains("SettingDiscreteValueProviderFloatRange") && target == "WeatherOptions")
                    {
                        // the class defaults, read in game (quick launch log, 2026-12-16): 0 to 1 in steps of 0.01
                        kind = OptionKind.Percent;
                        choices = Enumerable.Range(0, 101).Select(i => new OptionChoice(Level(i / 100.0), i + "%")).ToList();
                    }
                    else if (types.Contains("TransmissionProvider"))
                    {
                        kind = OptionKind.Enum;
                        choices = EnumChoices("ETransmission");
                    }
                    else if (exports.FirstOrDefault(e => e.ExportType == "SettingTextProviderBool") is { } bp)
                    {
                        kind = OptionKind.Bool;
                        string Id(string n) => bp.TryGetValue(out FName f, n) ? f.Text : bp.TryGetValue(out string? s, n) ? s ?? "" : "";
                        choices = [Choice("0", Id("FalseId")), Choice("1", Id("TrueId"))];
                    }
                    else continue;
                    if (choices.Count == 0) continue;
                    var def = target == "WeatherOptions" && defaultWeather != null ? DefaultOf(defaultWeather, path, kind) : null;
                    if (def != null && choices.All(c => c.Value != def)) def = null;
                    if (def == null && MenuDefaults.TryGetValue(key, out var menuLabel))
                        def = choices.FirstOrDefault(c => string.Equals(c.English ?? c.Label, menuLabel, StringComparison.OrdinalIgnoreCase))?.Value;
                    list.Add(new GameOptionDef(key, page, label, desc, target, string.Join(".", path), kind, choices)
                    {
                        Section = section, Default = def,
                        MinByWeather = kind != OptionKind.Percent ? new Dictionary<string, double>()
                            : MinLevels(path[^1] == "StartingWetness" ? "OptionHandlerStartingTrackWetness" : "OptionHandlerStartingTrackAccumulatedSnow"),
                        Locks = ReadLocks(p, OptionsDir + "DA_" + key + "Option.uasset", main, problems, key),
                    });
                }
                catch (Exception ex) { problems?.Add($"option {key}: {ex.Message}"); }
            }
        }
        return list;
    }

    /// <summary>A 0–1 level as the request writes it: two decimals at most, with a dot.</summary>
    public static string Level(double v) => v.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The game's English text of an FText (its source string), whatever language it reads in.</summary>
    static string SourceText(FText t) =>
        t.TextHistory switch
        {
            CUE4Parse.UE4.Objects.Core.i18N.FTextHistory.Base b when !string.IsNullOrEmpty(b.SourceString) => b.SourceString,
            CUE4Parse.UE4.Objects.Core.i18N.FTextHistory.StringTableEntry e when !string.IsNullOrEmpty(e.SourceString) => e.SourceString,
            _ => t.Text,
        };

    /// <summary>Key → text of a string table (ST_Options holds "On", "Off", "Manual"…): the game's English and the
    /// text in the launcher's language (the provider's loaded translation; the English when there is none).</summary>
    static Dictionary<string, (string Source, string Text)> StringTable(DefaultFileProvider p, string path)
    {
        var res = new Dictionary<string, (string, string)>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (!p.TryLoadPackage(path + ".uasset", out var pkg) || pkg == null) return res;
            foreach (var e in pkg.GetExports())
            {
                if (e is not CUE4Parse.UE4.Assets.Exports.Internationalization.UStringTable t) continue;
                var ns = t.StringTable.TableNamespace ?? "";
                foreach (var (k, v) in t.StringTable.KeysToEntries)
                    res[k.ToString()] = (v.ToString(), p.GetLocalizedString(ns, k.ToString(), v.ToString()) ?? v.ToString());
            }
        }
        catch { /* labels fall back to the ids */ }
        return res;
    }
}
