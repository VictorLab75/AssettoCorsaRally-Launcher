using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>Air temperature bounds (°C) the game draws from, from <see cref="StartSeconds"/> (time of day) on.</summary>
public sealed record TemperatureRange(double StartSeconds, double Min, double Max);

/// <summary>
/// What the game's stage forecast is built from (Home's weather tile shows it):
/// the icon per weather type (DT_WeatherInfo), the slot length (DA_WeatherForecastConfig.SlotSeconds), the slot
/// count of the main-stage forecast widget (WB_MainStageWeatherForecast has four WeatherForecastElement) and, per
/// rally (DT_Tracks.WeatherTypesDistribution row = DT_WeatherConfigurations row), the day temperature ranges per
/// weather (WeatherConfig → LocationConfig → DayTemperatures → PerWeatherStateRanges).
/// The game then picks a temperature inside the range and adjusts it by time of day, weather and elevation at run
/// time; those adjustments are not reproduced here, so the launcher shows the range.
/// </summary>
public sealed class WeatherForecastData
{
    /// <summary>Forecast slots the game's main-stage forecast shows (WB_MainStageWeatherForecast).</summary>
    public const int MainStageSlots = 4;
    public int SlotSeconds { get; init; }
    /// <summary>Icon per weather type, keyed "WT_CLEAR"…</summary>
    public Dictionary<string, ContentImage> Icons { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Weather location ("Alsace") → weather type ("WT_CLEAR") → ranges by start time.</summary>
    public Dictionary<string, Dictionary<string, List<TemperatureRange>>> Temperatures { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Weather location → the game allows snow there (LocationConfig.bSnowAllowed: every rally but Greece).</summary>
    public Dictionary<string, bool> SnowAllowed { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>True as well for a location the game data doesn't know (a mod's own).</summary>
    public bool AllowsSnow(string location) => !SnowAllowed.TryGetValue(location, out var ok) || ok;

    /// <summary>The range in force at a time of day (seconds since midnight), or null when the data lacks it.</summary>
    public TemperatureRange? TemperatureAt(string location, string weatherType, double seconds)
    {
        if (!Temperatures.TryGetValue(location, out var byType) || !byType.TryGetValue(weatherType, out var ranges) || ranges.Count == 0)
            return null;
        seconds = ((seconds % 86400) + 86400) % 86400;
        return ranges.LastOrDefault(r => r.StartSeconds <= seconds) ?? ranges[^1];
    }
}

public sealed partial class ContentReader
{
    const string TWeatherInfo = "acr/Content/Data/UI/Datatable/DT_WeatherInfo";
    const string TWeatherConfigs = Db + "Common/DT_WeatherConfigurations";
    const string ForecastConfig = "acr/Content/Data/Weather/DA_WeatherForecastConfig";

    public WeatherForecastData? ReadWeatherForecast(List<string>? problems = null)
    {
        lock (_lock)
        {
            var p = _stock.Value;
            try
            {
                var slot = 0;
                if (p.TryLoadPackage(ForecastConfig + ".uasset", out var fpkg) && fpkg != null)
                    slot = fpkg.GetExports().Select(e => e.GetOrDefault<int>("SlotSeconds")).FirstOrDefault(s => s > 0);
                var data = new WeatherForecastData { SlotSeconds = slot };

                foreach (var (row, r) in Table(p, TWeatherInfo) ?? [])
                {
                    var path = r.GetOrDefault<FSoftObjectPath>("WeatherTexutre").AssetPathName.Text; // sic, the game's name
                    if (!string.IsNullOrEmpty(path) && path != "None")
                        data.Icons[TypeName(row)] = new ContentImage("Weather", path, ContentSource.Stock);
                }

                // DT_WeatherTypes rows are the state tag names: "Clear" ↔ Weather.State.Clear ↔ WT_CLEAR.
                var tagToType = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (row, r) in Table(p, TWeatherTypes) ?? [])
                    if (r.TryGetValue(out FName v, "Value")) tagToType["Weather.State." + row] = TypeName(v.Text);

                foreach (var (loc, r) in Table(p, TWeatherConfigs) ?? [])
                {
                    var cfgPath = r.GetOrDefault<FSoftObjectPath>("Config").AssetPathName.Text;
                    var cfg = LoadObject(p, cfgPath);
                    var locCfg = Follow(cfg, "LocationConfig");
                    if (locCfg != null) data.SnowAllowed[loc] = locCfg.GetOrDefault<bool>("bSnowAllowed");
                    var day = Follow(locCfg, "DayTemperatures");
                    if (day == null || !day.TryGetValue(out UScriptMap per, "PerWeatherStateRanges")) continue;
                    var byType = new Dictionary<string, List<TemperatureRange>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in per.Properties)
                    {
                        var tag = Tag(k?.GenericValue);
                        if (tag == null || !tagToType.TryGetValue(tag, out var type)) continue;
                        if (v?.GenericValue is not FPackageIndex ri) continue;
                        UObject? ranges = null;
                        try { ranges = ri.Load(); } catch { }
                        if (ranges == null || !ranges.TryGetValue(out UScriptArray list, "Ranges")) continue;
                        var items = new List<TemperatureRange>();
                        foreach (var x in list.Properties)
                        {
                            if (x.GetValue(typeof(FStructFallback)) is not FStructFallback rr) continue;
                            var start = Prop(rr, "RangeStartTime")?.GetOrDefault<float>("TimeSeconds") ?? 0;
                            items.Add(new TemperatureRange(start, rr.GetOrDefault<float>("Min"), rr.GetOrDefault<float>("Max")));
                        }
                        if (items.Count > 0) byType[type] = items.OrderBy(i => i.StartSeconds).ToList();
                    }
                    if (byType.Count > 0) data.Temperatures[loc] = byType;
                }
                return data;
            }
            catch (Exception ex)
            {
                problems?.Add($"weather forecast: {ex.Message}");
                return null;
            }
        }
    }

    /// <summary>"EWeatherType::WT_CLEAR" → "WT_CLEAR".</summary>
    static string TypeName(string s) => s.Contains("::") ? s[(s.LastIndexOf("::", StringComparison.Ordinal) + 2)..] : s;

    static UObject? LoadObject(CUE4Parse.FileProvider.DefaultFileProvider p, string assetPath)
    {
        if (string.IsNullOrEmpty(assetPath) || assetPath == "None") return null;
        var pkgPath = assetPath.Contains('.') ? assetPath[..assetPath.LastIndexOf('.')] : assetPath;
        return p.TryLoadPackage(pkgPath, out var pkg) && pkg != null ? pkg.GetExports().FirstOrDefault() : null;
    }

    static UObject? Follow(UObject? o, string name)
    {
        if (o == null || !o.TryGetValue(out FPackageIndex idx, name)) return null;
        try { return idx.Load(); } catch { return null; }
    }

    /// <summary>A gameplay tag map key ({ TagName }) as text.</summary>
    static string? Tag(object? v)
    {
        var s = Struct(v);
        if (s != null && s.TryGetValue(out FName n, "TagName")) return n.Text;
        var inner = v is FScriptStruct ss ? ss.StructType : v;
        var t = inner?.GetType().GetProperty("TagName")?.GetValue(inner);
        return t?.ToString();
    }
}

public sealed partial class ContentReader
{
    /// <summary>The raw bytes of a stock package (debugging the option locks).</summary>
    public byte[]? RawPackage(string path)
    {
        lock (_lock) return _stock.Value.TrySaveAsset(path, out var data) ? data : null;
    }
}
