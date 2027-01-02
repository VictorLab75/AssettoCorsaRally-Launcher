using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

public enum ModCategory { Car, Stage, Codriver, Misc }

/// <summary>
/// Category from what a mod's container holds (its .utoc file list). Rules come from the paths real mods use:
/// stages ship a level (.umap) and/or the track-selection tables; cars ship acr/Content/Data/Vehicles/&lt;car&gt;/;
/// co-driver packs ship acr/Content/Data/Pacenote/. Mods pick their own top folder (Mods/…, MyStages/…), so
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
    /// <summary>The game's folder as the player chose it; null: found through Steam.</summary>
    public string? GameDir { get; set; }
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

    /// <summary>Pacenotes map: turned along the road and tilted, so the road ahead points up.</summary>
    /// <summary>The Pacenotes map shows the trees, buildings and ground of the stage's level.</summary>
    public bool PacenotesScenery { get; set; } = true;
    /// <summary>Library: how cars are grouped ("Brand", "Class"; null = one list).</summary>
    public string? LibraryCarGroups { get; set; }

    /// <summary>Quick launch: leaving the stage for the main menu closes the game (only for quick launched sessions).</summary>
    public bool QuickLaunchQuitOnExit { get; set; } = true;

    /// <summary>Quick launch: race options picked on Home (option key, e.g. "WeatherPreset" → value). A key that is
    /// missing keeps the game's own setting.</summary>
    public Dictionary<string, string> QuickOptions { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Quick launch: livery row per car row. A car that is missing keeps the game's livery.</summary>
    public Dictionary<string, string> CarLiveries { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pictures picked for car cards and liveries (see <see cref="AcrLauncher.Core.CustomImages"/>):
    /// key → the copy in the launcher's data folder.</summary>
    public Dictionary<string, string> CarImages { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The user's favorite cars and stages (their rows, so a mod moved to another folder keeps its star), and how
    /// the Library and Home's pickers use them: "First", "Only" or null (as any other car or stage).</summary>
    public List<string> FavoriteCars { get; set; } = [];
    public string? FavoriteFilter { get; set; }
    public List<string> FavoriteStages { get; set; } = [];
    public string? FavoriteStageFilter { get; set; }
    /// <summary>Setups page: how the cars are sorted ("Brand", "Name", "Favorites", "Class"; null = the ones with setups
    /// of the player's first, then by name).</summary>
    public string? SetupsSort { get; set; }

    /// <summary>Names the user gave cars, brands, classes, stages, rallies and countries, shown in the launcher only
    /// (keys: <see cref="NameEdits"/>).</summary>
    public Dictionary<string, string> Names { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Rally weekends of your own (Rally page).</summary>
    public List<CustomRally> CustomRallies { get; set; } = [];

    /// <summary>Restart key the quick launch mod listens for in every session (UE4SS key name, e.g. "F5"; null = none),
    /// and its modifiers.</summary>
    public string? RestartKey { get; set; }
    public bool RestartCtrl { get; set; }
    public bool RestartShift { get; set; }
    public bool RestartAlt { get; set; }
    /// <summary>A wheel button that restarts the stage (the launcher reads it while the game runs): the device (VID_PID) and button.</summary>
    public string? RestartDevice { get; set; }
    public int? RestartButton { get; set; }

    /// <summary>The launcher's own add-ons for the game (<see cref="Extras"/>), all off until switched on in Settings.</summary>
    public bool ExtraSkipTitles { get; set; }
    public bool ExtraFreeCamera { get; set; }
    /// <summary>Extras: car select and the race setup screen show each car in its picked livery's picture (the livery pictures of the Cars page).</summary>
    public bool ExtraCarPictures { get; set; }

    /// <summary>Car pictures rendered with the night pods (the extra lamps) on the car.</summary>
    public bool NightPodsOnPictures { get; set; }

    /// <summary>Voice pacenotes: the Whisper model (<see cref="WhisperModels"/> id) and the microphone (its Windows name; null = default).</summary>
    public string? VoiceModel { get; set; }
    public string? VoiceMic { get; set; }

    /// <summary>The launcher's language (see <see cref="L.Languages"/>); null = English. Applies at the next start.</summary>
    public string? Language { get; set; }

    /// <summary>The launcher's text in the game's menu font (Rajdhani) instead of Inter. Applies at the next start.</summary>
    public bool GameFont { get; set; }

    /// <summary>Show the features not yet tried enough in the game (Mod presentation); off by default. Saved under a new
    /// name so settings that kept the old default (on, and for more pages) start with it off.</summary>
    [JsonPropertyName("ShowExperimentalFeatures")]
    public bool ShowExperimental { get; set; }

    /// <summary>Get mods: update the mods the launcher installs itself when a newer vetted version is out (game closed).</summary>
    public bool AutoUpdateMods { get; set; } = true;
    /// <summary>Get mods: the version of each catalog mod installed through the launcher, by catalog id.</summary>
    public Dictionary<string, string> CatalogInstalled { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Mod library: the livery folders each installed livery put in the game (<see cref="LibraryLiveries"/>), by catalog
    /// id; an empty list: not known.</summary>
    public Dictionary<string, List<string>> CatalogLiveries { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Get mods: mods kept at their version (no automatic update), by catalog id.</summary>
    public List<string> CatalogPinned { get; set; } = [];
    /// <summary>Mod library: mods downloaded while the game ran, that go in once it is closed, by catalog id.</summary>
    public List<string> CatalogPending { get; set; } = [];
    /// <summary>Mod library: every mod ever downloaded through it, by catalog id: those the player can rate, removed since or not.</summary>
    public List<string> CatalogDownloaded { get; set; } = [];
    /// <summary>Mod library: the stars (1 to 5) this player gave, by catalog id.</summary>
    public Dictionary<string, int> CatalogVotes { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Mod library: the random number this launcher votes under, drawn at the first vote.</summary>
    public string? CatalogVoter { get; set; }
    /// <summary>Get mods: the version before the last update ("version|archive path"), to go back to, by catalog id.</summary>
    public Dictionary<string, string> CatalogPrevious { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Ask GitHub at start whether a newer launcher is out (nothing is downloaded).</summary>
    public bool CheckForUpdates { get; set; } = true;
    /// <summary>A newer version the player said "not now" to: not shown again until a newer one comes.</summary>
    public string? SkippedUpdate { get; set; }

    /// <summary>The release whose what's-new window was closed: shown once per release.</summary>
    public string? WhatsNewSeen { get; set; }

    /// <summary>Mods installed more than once whose copies the player keeps all (<see cref="ModTwin.Key"/>): not asked about again.</summary>
    public List<string> TwinsKept { get; set; } = [];

    /// <summary>Keep pak mods sorted in ~mods: Cars, Stages, Co-drivers, Misc (<see cref="ModOrganizer"/>).</summary>
    public bool SortModsIntoFolders { get; set; } = true;

    /// <summary>Saved sets of mods (<see cref="AcrLauncher.Core.ModProfiles"/>), and the one last switched to.</summary>
    public List<ModProfile> ModProfiles { get; set; } = [];
    public string? ActiveProfile { get; set; }

    [JsonIgnore] public string? FilePath { get; private set; }

    /// <summary>Why these aren't the player's own settings but the defaults (null: they are the player's, or there were
    /// none yet). Nothing should be changed on the strength of them, such as sorting the mods.</summary>
    [JsonIgnore] public string? LoadProblem { get; private set; }

    public static string DefaultPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "AcrLauncher", "settings.json");

    public static LauncherSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        LauncherSettings? s = null;
        var noSave = false;
        var broken = false;
        string? problem = null;
        for (var attempt = 0; s == null; attempt++)
        {
            try { s = File.Exists(path) ? JsonSerializer.Deserialize(File.ReadAllText(path), SettingsJson.Default.LauncherSettings) ?? new() : new(); }
            catch (JsonException)
            {
                // unreadable file: the copy from the save before it, else start clean (rewritten on the next save), the
                // broken one kept beside it
                broken = true;
                var kept = path + ".bad";
                try { File.Copy(path, kept, overwrite: true); } catch { }
                try { s = JsonSerializer.Deserialize(File.ReadAllText(path + ".prev"), SettingsJson.Default.LauncherSettings); }
                catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException) { }
                if (s != null) continue;
                problem = L.F("Your settings file is damaged: the launcher starts with its default settings. The damaged file is kept as {0}.", Path.GetFileName(kept));
                s = new();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                // held by an antivirus or a sync tool: try again; still held, run on defaults and never overwrite it
                if (attempt < 5) { Thread.Sleep(200); continue; }
                s = new();
                noSave = true;
                problem = L.F("Your settings couldn't be read ({0}). The launcher runs on its default settings and saves no change until it is started again.", e.Message);
            }
        }
        s.Categories = new(s.Categories ?? [], StringComparer.OrdinalIgnoreCase);
        s.Expanded = new(s.Expanded ?? [], StringComparer.OrdinalIgnoreCase);
        s.Names = new(s.Names ?? [], StringComparer.OrdinalIgnoreCase);
        s.FavoriteCars ??= [];
        s.FavoriteStages ??= [];
        s.FilePath = path;
        s.LoadProblem = problem;
        s._noSave = noSave;
        s._broken = broken;
        return s;
    }

    bool _noSave;
    /// <summary>The file on disk is damaged: not to be kept as the last good copy.</summary>
    bool _broken;
    static readonly object SaveLock = new();

    public void Save()
    {
        if (_noSave) return;
        var path = FilePath ?? DefaultPath;
        lock (SaveLock) // the UI and background tool discovery both save
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var tmp = path + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(this, SettingsJson.Default.LauncherSettings));
            // the file saved before stays as settings.json.prev, for a start that finds this one damaged
            if (!_broken && File.Exists(path)) try { File.Copy(path, path + ".prev", overwrite: true); } catch { }
            File.Move(tmp, path, overwrite: true);
            _broken = false;
        }
    }
}
