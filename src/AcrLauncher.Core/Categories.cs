using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

public enum ModCategory { Car, Stage, Codriver, Misc }

/// <summary>
/// Category from what a mod's container holds (its .utoc file list). Rules come from the paths real mods use:
/// stages ship a level (.umap) and/or the track-selection tables; cars ship acr/Content/Data/Vehicles/&lt;car&gt;/;
/// co-driver packs ship acr/Content/Data/Pacenote/. Mods pick their own top folder (Mods/…, EawrcStages/…), so
/// those folder names are not used.
/// </summary>
public static class ModCategories
{
    public static ModCategory Detect(IEnumerable<string> packagePaths)
    {
        bool stage = false, car = false, codriver = false;
        foreach (var raw in packagePaths)
        {
            var p = raw.Replace('\\', '/');
            if (p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) ||
                p.Contains("/Content/Data/Database/Main/TrackSelection/", StringComparison.OrdinalIgnoreCase)) stage = true;
            else if (p.Contains("/Content/Data/Vehicles/", StringComparison.OrdinalIgnoreCase)) car = true;
            else if (p.Contains("/Content/Data/Pacenote/", StringComparison.OrdinalIgnoreCase)) codriver = true;
            if (stage) break;
        }
        return stage ? ModCategory.Stage : car ? ModCategory.Car : codriver ? ModCategory.Codriver : ModCategory.Misc;
    }

    static readonly ConcurrentDictionary<(string, long, DateTime), ModCategory> Cache = new();

    /// <summary>Detected category of one set (cached by .utoc path, size and time).</summary>
    public static ModCategory Detect(PakMod mod)
    {
        var utoc = mod.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return ModCategory.Misc;
        var fi = new FileInfo(utoc);
        return Cache.GetOrAdd((fi.FullName, fi.Length, fi.LastWriteTimeUtc), _ => Detect(IoStoreToc.PathsOf(mod.Set)));
    }

    /// <summary>
    /// Category of a tree node: the user's choice for its path if any, else detected. A group takes the category
    /// most of its mods share, Misc only when nothing else is present.
    /// </summary>
    public static ModCategory Of(ModNode node, IReadOnlyDictionary<string, ModCategory>? overrides = null,
        Func<PakMod, ModCategory>? detect = null)
    {
        detect ??= Detect;
        if (overrides != null && overrides.TryGetValue(node.Path, out var chosen)) return chosen;
        if (node.Mod != null) return detect(node.Mod);
        var counts = node.Children.Select(c => Of(c, overrides, detect)).Where(c => c != ModCategory.Misc)
            .GroupBy(c => c).OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
        return counts.Count > 0 ? counts[0].Key : ModCategory.Misc;
    }
}

/// <summary>Launcher settings kept in %APPDATA%\AcrLauncher\settings.json.</summary>
public sealed class LauncherSettings
{
    /// <summary>Category chosen by the user, keyed by tree path (mod id or group folder).</summary>
    public Dictionary<string, ModCategory> Categories { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Fold state by key ("cat:Stage", "group:Repacked"); missing = default.</summary>
    public Dictionary<string, bool> Expanded { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>
    /// CUE4Parse mappings (.usmap) for reading the game's tables. A file, or a folder holding &lt;buildid&gt;.usmap
    /// (e.g. acr-mappings' work/mappings), so a game update picks the matching file.
    /// </summary>
    public string? Usmap { get; set; }
    /// <summary>Oodle runtime DLL (oodle-data-shared.dll) used to decompress the game's containers.</summary>
    public string? OodleDll { get; set; }

    /// <summary>acr-mappings.exe, which makes the usmap from the running game (found automatically when unset).</summary>
    public string? MappingsTool { get; set; }
    /// <summary>After a game update, make the new build's mappings by itself once ACR is closed (with a countdown).</summary>
    public bool AutoMakeMappings { get; set; } = true;
    /// <summary>Last build the automatic make was tried for: it runs once per build, never in a loop.</summary>
    public string? AutoMappingsTriedBuild { get; set; }

    /// <summary>Car and stage shown on the Home page, as "row@source" keys (source = mod id or "stock").</summary>
    public string? HomeCar { get; set; }
    public string? HomeStage { get; set; }
    /// <summary>Stages picked lately, newest first (same keys).</summary>
    public List<string> RecentStages { get; set; } = [];

    /// <summary>Setups page: show only the settings that can be changed.</summary>
    public bool SetupsHideFixed { get; set; }

    /// <summary>Quick launch: leaving the stage for the main menu closes the game (only for quick launched sessions).</summary>
    public bool QuickLaunchQuitOnExit { get; set; } = true;

    [JsonIgnore] public string? FilePath { get; private set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AcrLauncher", "settings.json");

    static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static LauncherSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        LauncherSettings s;
        try { s = File.Exists(path) ? JsonSerializer.Deserialize<LauncherSettings>(File.ReadAllText(path), Json) ?? new() : new(); }
        catch (JsonException) { s = new(); } // unreadable file: start clean, it is rewritten on the next save
        s.Categories = new(s.Categories, StringComparer.OrdinalIgnoreCase);
        s.Expanded = new(s.Expanded, StringComparer.OrdinalIgnoreCase);
        s.FilePath = path;
        return s;
    }

    public void Save()
    {
        var path = FilePath ?? DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(this, Json));
        File.Move(tmp, path, overwrite: true);
    }
}
