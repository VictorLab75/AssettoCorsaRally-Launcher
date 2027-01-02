using AcrLauncher.Core;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace AcrLauncher.Content;

/// <summary>Where a car or stage comes from: the stock game, or one mod (pak set).</summary>
public sealed record ContentSource(string? ModId, bool Enabled)
{
    public static readonly ContentSource Stock = new(null, true);
    public bool IsStock => ModId == null;
    public override string ToString() => IsStock ? "Stock" : ModId!;
}

/// <summary>A menu image: the texture asset and which container set to read it from.</summary>
public sealed record ContentImage(string Kind, string AssetPath, ContentSource Source);

/// <summary>A livery of a car (DT_Liveries): its row, the game's name and its preview icon. Stock: the row is in
/// the stock DT_Liveries.</summary>
public sealed record LiveryEntry(string Row, string Name, ContentImage? Icon, bool IsStock = true)
{
    /// <summary>A livery of the player's own (Documents\My Games\acr\Liveries): its folder.</summary>
    public string? Folder { get; init; }
    /// <summary>The picture file of the player's own livery (its icon.png), if it has one.</summary>
    public string? IconFile { get; init; }
}

public sealed record CarEntry(string Row, string Name, string Manufacturer, string Class, int? Year,
    ContentSource Source, IReadOnlyList<ContentImage> Images)
{
    public IReadOnlyList<LiveryEntry> Liveries { get; init; } = [];
    /// <summary>The car's folder under Data/Vehicles (its DT_Cars Asset path), if known.</summary>
    public string? VehicleId { get; init; }
    /// <summary>The package its DT_Cars row opens ("acr/Content/Data/Vehicles/…/BC_….uasset"), if known.</summary>
    public string? Package { get; init; }
    /// <summary>The mods that hold <see cref="Package"/>; null when the game has it, or when it can't be told.</summary>
    public IReadOnlyList<string>? FilesIn { get; init; }
    /// <summary>Whether the car's own files are there: a mod can list a car another mod brings, which may be gone.</summary>
    /// <param name="on">whether a mod (its id) is switched on</param>
    public bool Installed(Func<string, bool> on) => FilesIn == null || FilesIn.Any(on);

    /// <summary>The mods holding a car's package; null: the game has it, or it can't be told (no package, a mod whose list of files
    /// can't be read).</summary>
    public static IReadOnlyList<string>? ModsWith(string? package, Func<string, bool> inGame, IReadOnlyDictionary<string, HashSet<string>> paths) =>
        package == null || inGame(package) || paths.Values.Any(p => p.Count == 0) ? null
            : [.. paths.Where(m => m.Value.Contains(package)).Select(m => m.Key)];

    /// <summary>"/Game/X/BC_Y.BC_Y_C" → "acr/Content/X/BC_Y.uasset"; null for anything else.</summary>
    public static string? PackageOf(string? asset) => asset != null && asset.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
        ? "acr/Content/" + asset[6..].Split('.')[0] + ".uasset" : null;

    /// <summary>Its default setups: the DT_CarsPresets row its DT_Cars row names.</summary>
    public string? SetupPresets { get; init; }
    /// <summary>The class as the game names it ("Rally2/R5"; Class is its row, "Rally2").</summary>
    public string ClassName { get; init; } = "";
    /// <summary>The brand as the game names it (DT_Manufacturers; Manufacturer is its row, "AlfaRomeo").</summary>
    public string ManufacturerName { get; init; } = "";
    /// <summary>Position of the class in DT_CarsClasses (the game's order); int.MaxValue when it isn't listed.</summary>
    public int ClassOrder { get; init; } = int.MaxValue;
    /// <summary>The brand's logo (DT_Manufacturers.Logo → DT_Textures), if the game has one.</summary>
    public ContentImage? BrandLogo { get; init; }
}

public sealed record StageEntry(string Row, string Name, string StageName, string TrackRow, string TrackName,
    double? LengthKm, string Surface, ContentSource Source, IReadOnlyList<ContentImage> Images)
{
    /// <summary>The rally the stage belongs to (DT_TracksLocations), e.g. "Alsace", and its country.</summary>
    public string LocationRow { get; init; } = "";
    public string LocationName { get; init; } = "";
    public string CountryName { get; init; } = "";
    /// <summary>The rally's card on the game's Rally Selection (DT_TracksLocations): its text (HistoryAndTrivia), its
    /// average difficulty (DifficultyLevelData.Range → DT_TracksDifficultiesRanges name) and surface shares
    /// (SurfaceTypesData, "Tarmac 100%").</summary>
    public string LocationDescription { get; init; } = "";
    public string LocationDifficulty { get; init; } = "";
    public string LocationSurfaces { get; init; } = "";
    /// <summary><see cref="StageEntry.Surface"/> as the game names it in the launcher's language (DT_SurfaceTypes Name);
    /// Surface itself stays the table's row names ("Tarmac / Gravel"), which setups match on.</summary>
    public string SurfaceText { get; init; } = "";
    /// <summary>Lowest and highest point (m), average road width (m), sector count, difficulty (game scale).</summary>
    public (double Min, double Max)? Elevation { get; init; }
    public double? RoadWidth { get; init; }
    public int Sectors { get; init; }
    public int? Difficulty { get; init; }
    /// <summary>The weather location of its track (DT_Tracks.WeatherTypesDistribution row), e.g. "Alsace".</summary>
    public string WeatherLocation { get; init; } = "";
    /// <summary>The level it is driven on: its DT_Levels row, and the package that row names ("acr/Content/Levels/X", no
    /// extension; the row may be another mod's: one registry pak for several stages).</summary>
    public string? LevelRow { get; init; }
    public string? Level { get; init; }
}

public sealed class ContentCatalog
{
    public List<CarEntry> Cars { get; } = [];
    public List<StageEntry> Stages { get; } = [];
    /// <summary>Rows added by more than one mod: the game sees only the copy of the table that loads last.</summary>
    public Dictionary<string, List<string>> RowConflicts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Problems { get; } = [];
    /// <summary>Surface row ("Tarmac") → the game's name for it in the launcher's language ("Asphalte").</summary>
    public Dictionary<string, string> SurfaceNames { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The game's countries (DT_Countries), by the name it shows, with their flags.</summary>
    public Dictionary<string, ContentImage> CountryFlags { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Mod id → what it should bring, checked (car and stage mods only).</summary>
    public Dictionary<string, ModCheck> Checks { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// Reads cars and stages (with their menu images) from the stock containers and from each mod on its own.
/// Mods ship a full copy of the menu tables (stock rows + theirs), so a mod's entries are the rows that stock
/// lacks. Each mod is opened alone (with the engine's global.utoc), enabled or disabled, so its rows are its own.
/// </summary>
public sealed partial class ContentReader : IDisposable
{
    const string Db = "acr/Content/Data/Database/Main/";
    const string TCars = Db + "CarSelection/DT_Cars", TCarsTex = Db + "CarSelection/DT_CarsTextures";
    const string TVariants = Db + "TrackSelection/DT_TracksVariants", TTracks = Db + "TrackSelection/DT_Tracks",
                 TTracksTex = Db + "TrackSelection/DT_TracksTextures";
    const string TLocations = Db + "TrackSelection/DT_TracksLocations", TCountries = Db + "Common/DT_Countries",
                 TFlags = Db + "Common/DT_CountryFlags", TLiveries = Db + "Customization/DT_Liveries",
                 TClasses = Db + "CarSelection/DT_CarsClasses", TManufacturers = Db + "Common/DT_Manufacturers",
                 TTextures = Db + "Common/DT_Textures",
                 TLocationBkg = Db + "TrackSelection/DT_TracksLocationsBackgrounds",
                 TLocationLogos = Db + "TrackSelection/DT_TracksLocationsLogos";
    /// <summary>The stage loading pictures: not in a table, matched to the main stage by file name.</summary>
    const string LoadingBkgDir = "acr/Content/Data/UITextures/MenuImages/TrackLoadingBkg/";
    static readonly string[] MenuTables = [TCars, TCarsTex, TVariants, TTracks, TTracksTex];

    readonly GameInstall _game;
    readonly string _usmap;
    readonly string _imageCache;
    /// <summary>The build's mappings, read once: a copy per open mod was some 25 MB each (over 1 GB with 46 mods open).</summary>
    readonly Lazy<FileUsmapTypeMappingsProvider> _mappings;
    /// <summary>The game's own containers, opened when first needed and again after <see cref="LetGoOfStock"/>.</summary>
    volatile Lazy<DefaultFileProvider> _stock;
    readonly Dictionary<string, DefaultFileProvider> _modProviders = new(StringComparer.OrdinalIgnoreCase);
    readonly PakHandles _modHandles = new();
    readonly System.Collections.Concurrent.ConcurrentDictionary<string, PakMod> _modsById = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();
    bool _disposed;
    static bool _oodleReady;
    /// <summary>Every mod the last <see cref="Read"/> was given, and (built on first need) the packages each holds.</summary>
    List<PakMod> _allMods = [];
    Dictionary<string, HashSet<string>>? _modPaths;

    public ContentReader(GameInstall game, string usmap, string oodleDll, string imageCacheDir)
    {
        _game = game;
        _usmap = usmap;
        _imageCache = imageCacheDir;
        InitOodle(oodleDll);
        _mappings = new(() => new FileUsmapTypeMappingsProvider(_usmap, StringComparer.OrdinalIgnoreCase));
        _stock = new(OpenStock);
    }

    static void InitOodle(string dll)
    {
        if (!TryInitOodle(dll, out var err)) throw new FileNotFoundException(err, dll);
    }

    /// <summary>Loads an Oodle runtime (oodle-data-shared.dll or oo2core_N_win64.dll). Once one loads, it stays.</summary>
    public static bool TryInitOodle(string dll, out string? error)
    {
        error = null;
        if (_oodleReady) return true;
        if (!File.Exists(dll)) { error = "Oodle runtime not found"; return false; }
        try
        {
            ActionLog.Add("Oodle " + dll);
            OodleHelper.Initialize(dll);
            _oodleReady = true;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>
    /// Checks that the mappings read this build: the stock car and stage tables must load with names and
    /// lengths filled in (a wrong usmap fails to load them or yields empty fields). Also proves Oodle works.
    /// </summary>
    public (bool ok, string detail) CheckStock()
    {
        try
        {
            var t = ReadTables(_stock.Value, null);
            int cars = t.Cars.Count, named = t.Cars.Values.Count(r => !string.IsNullOrEmpty(Text(r, "Name")));
            int stages = t.Variants.Count, sized = t.Variants.Values.Count(r => r.GetOrDefault<float>("Length") > 0);
            var ok = cars > 0 && stages > 0 && named == cars && sized == stages;
            return (ok, $"{cars} cars ({named} named), {stages} stages ({sized} with a length)");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Finds the usmap: a file, or &lt;buildid&gt;.usmap in a folder.</summary>
    public static string? ResolveUsmap(string? setting, string? buildId)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;
        if (File.Exists(setting)) return setting;
        if (Directory.Exists(setting) && buildId != null)
        {
            var f = Path.Combine(setting, buildId + ".usmap");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    DefaultFileProvider NewProvider(string dir)
    {
        var p = new DefaultFileProvider(dir, SearchOption.TopDirectoryOnly,
            new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        p.MappingsContainer = _mappings.Value;
        return p;
    }

    /// <summary>The stock containers only: Paks top level, never ~mods or the Paks-root mods.</summary>
    DefaultFileProvider OpenStock()
    {
        var p = NewProvider(_game.PaksDir);
        foreach (var f in Directory.EnumerateFiles(_game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (ModScanner.IsStock(name)) p.RegisterVfs(f);
        }
        AddLanguagePak(p);
        p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        p.PostMount();
        LoadLanguage(p);
        return p;
    }

    /// <summary>The container with the game's translations (Localization/Game/&lt;code&gt;/Game.locres; it holds
    /// fonts, icons and config, no game assets).</summary>
    const string LocalizationPak = "pakchunk0-Windows.pak";

    /// <summary>For a language other than English, registers the game's translations with the provider; then
    /// <see cref="LoadLanguage"/> loads the launcher's language, so every text the game translates reads in it.</summary>
    void AddLanguagePak(DefaultFileProvider p)
    {
        var pak = Path.Combine(_game.PaksDir, LocalizationPak);
        if (L.Language != "en" && L.GameLanguages.Contains(L.Language) && File.Exists(pak)) p.RegisterVfs(pak);
    }

    /// <summary>After mounting (with <see cref="AddLanguagePak"/> registered before).</summary>
    void LoadLanguage(DefaultFileProvider p)
    {
        if (L.Language == "en" || !L.GameLanguages.Contains(L.Language)) return; // a language the game lacks: its English
        try { p.LoadLocalization(L.Language); }
        catch { /* the game's English text stays */ }
    }

    /// <summary>One mod's container with the engine's global.utoc (script objects), nothing else.</summary>
    DefaultFileProvider OpenMod(PakMod mod)
    {
        lock (_lock)
        {
            if (_modProviders.TryGetValue(mod.Id, out var have)) return have;
            ObjectDisposedException.ThrowIf(_disposed, this);   // a picture still being read must not open the mod again
            var utoc = mod.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var p = NewProvider(Path.GetDirectoryName(utoc)!);
            p.RegisterVfs(Path.Combine(_game.PaksDir, "global.utoc"));
            _modHandles.Register(p, utoc);
            AddLanguagePak(p);
            p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
            p.PostMount();
            LoadLanguage(p); // a mod's copies of stock rows keep the game's keys: they read translated too
            _modProviders[mod.Id] = p;
            _modsById[mod.Id] = mod;
            return p;
        }
    }

    DefaultFileProvider ProviderFor(ContentSource s) =>
        s.IsStock ? _stock.Value : OpenMod(_modsById[s.ModId!]);

    static Dictionary<string, FStructFallback>? Table(DefaultFileProvider p, string path)
    {
        if (!p.TryLoadPackage(path + ".uasset", out var pkg) || pkg == null) return null;
        var dt = pkg.GetExports().OfType<UDataTable>().FirstOrDefault();
        return dt?.RowMap.ToDictionary(kv => kv.Key.Text, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    sealed record Tables(
        Dictionary<string, FStructFallback> Cars, Dictionary<string, FStructFallback> CarsTex,
        Dictionary<string, FStructFallback> Variants, Dictionary<string, FStructFallback> Tracks,
        Dictionary<string, FStructFallback> TracksTex)
    {
        public Dictionary<string, FStructFallback> Locations { get; init; } = [];
        public Dictionary<string, FStructFallback> Countries { get; init; } = [];
        public Dictionary<string, FStructFallback> Flags { get; init; } = [];
        public Dictionary<string, FStructFallback> Liveries { get; init; } = [];
        public Dictionary<string, FStructFallback> Classes { get; init; } = [];
        public Dictionary<string, FStructFallback> Manufacturers { get; init; } = [];
        public Dictionary<string, FStructFallback> Textures { get; init; } = [];
        public Dictionary<string, FStructFallback> LocationBkg { get; init; } = [];
        public Dictionary<string, FStructFallback> LocationLogos { get; init; } = [];
        public Dictionary<string, FStructFallback> Difficulties { get; init; } = [];
        public Dictionary<string, FStructFallback> Surfaces { get; init; } = [];
        public Dictionary<string, FStructFallback> Levels { get; init; } = [];
        /// <summary>Loading picture per main stage row (stock pictures).</summary>
        public Dictionary<string, string> LoadingBkg { get; init; } = new(StringComparer.OrdinalIgnoreCase);
    }

    static Tables ReadTables(DefaultFileProvider p, Tables? fallback)
    {
        var tracks = Table(p, TTracks) ?? fallback?.Tracks ?? [];
        return new(
            Table(p, TCars) ?? fallback?.Cars ?? [],
            Table(p, TCarsTex) ?? fallback?.CarsTex ?? [],
            Table(p, TVariants) ?? fallback?.Variants ?? [],
            tracks,
            Table(p, TTracksTex) ?? fallback?.TracksTex ?? [])
        {
            Locations = Table(p, TLocations) ?? fallback?.Locations ?? [],
            Countries = Table(p, TCountries) ?? fallback?.Countries ?? [],
            Flags = Table(p, TFlags) ?? fallback?.Flags ?? [],
            Liveries = Table(p, TLiveries) ?? fallback?.Liveries ?? [],
            Classes = Table(p, TClasses) ?? fallback?.Classes ?? [],
            Manufacturers = Table(p, TManufacturers) ?? fallback?.Manufacturers ?? [],
            Textures = Table(p, TTextures) ?? fallback?.Textures ?? [],
            LocationBkg = Table(p, TLocationBkg) ?? fallback?.LocationBkg ?? [],
            LocationLogos = Table(p, TLocationLogos) ?? fallback?.LocationLogos ?? [],
            Difficulties = Table(p, Db + "TrackSelection/DT_TracksDifficultiesRanges") ?? fallback?.Difficulties ?? [],
            Surfaces = Table(p, Db + "Common/DT_SurfaceTypes") ?? fallback?.Surfaces ?? [],
            Levels = Table(p, TLevels) ?? fallback?.Levels ?? [],
            LoadingBkg = fallback?.LoadingBkg ?? LoadingPictures(p, tracks),
        };
    }

    /// <summary>
    /// TrackLoadingBkg holds one picture per main stage, named after it ("T_SaverneTrackBkgWide", "GreeceS3Elatia",
    /// "T_LaBolleneTrackBkgWide" for MonteCarloS1Bollene). A track row matches when it equals or contains the name.
    /// </summary>
    internal static Dictionary<string, string> LoadingPictures(IEnumerable<string> files, IEnumerable<string> trackRows)
    {
        var tracks = trackRows.ToList();
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in files.Where(k => k.StartsWith(LoadingBkgDir, StringComparison.OrdinalIgnoreCase) &&
                                           k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase)).OrderBy(k => k))
        {
            var file = Path.GetFileNameWithoutExtension(f);
            var key = file;
            if (key.StartsWith("T_", StringComparison.OrdinalIgnoreCase)) key = key[2..];
            foreach (var suffix in new[] { "TrackBkgWide", "TrackBkg", "Bkg" })
                if (key.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)) { key = key[..^suffix.Length]; break; }
            var keys = new List<string> { key };
            if (key.StartsWith("La", StringComparison.Ordinal) && key.Length > 2 && char.IsUpper(key[2])) keys.Add(key[2..]);
            var track = tracks.FirstOrDefault(t => keys.Any(k => t.Equals(k, StringComparison.OrdinalIgnoreCase)))
                        ?? tracks.FirstOrDefault(t => keys.Any(k => t.Contains(k, StringComparison.OrdinalIgnoreCase)));
            if (track != null && !map.ContainsKey(track))
                map[track] = "/Game/" + f["acr/Content/".Length..^".uasset".Length] + "." + file;
        }
        return map;
    }

    static Dictionary<string, string> LoadingPictures(DefaultFileProvider p, Dictionary<string, FStructFallback> tracks) =>
        LoadingPictures(p.Files.Keys, tracks.Keys);

    public ContentCatalog Read(IEnumerable<PakMod> mods, Action<string>? progress = null)
    {
        var cat = new ContentCatalog();
        var list = ModScanner.OnePerId(mods); // everything below goes by id
        lock (_lock) { _allMods = list; _modPaths = null; }
        mods = list;
        progress?.Invoke("Reading stock tables…");
        var stock = ReadTables(_stock.Value, null);
        AddEntries(cat, stock, stock, ContentSource.Stock, onlyNew: false);
        foreach (var (row, c) in stock.Countries)
        {
            var flag = new List<ContentImage>();
            AddImage(flag, "Flag", Ref(c, "Icon"), stock.Flags, ContentSource.Stock);
            if (flag.Count > 0) cat.CountryFlags.TryAdd(Text(c, "Name") ?? row, flag[0]);
        }

        var addedBy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        var levelRows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            // the launcher's merged tables hold the other mods' rows again: those are listed under their own mod
            if (TableMods.IsOwn(mod)) continue;
            // Only containers that ship a menu table can add cars or stages.
            var paths = ModPaths().GetValueOrDefault(mod.Id) ?? [];
            if (!paths.Any(p => MenuTables.Any(t => p.StartsWith(t + ".", StringComparison.OrdinalIgnoreCase)))) continue;
            progress?.Invoke($"Reading {mod.Id}…");
            try
            {
                var t = ReadTables(OpenMod(mod), stock);
                var src = new ContentSource(mod.Id, mod.Enabled);
                foreach (var row in t.Cars.Keys.Where(k => !stock.Cars.ContainsKey(k)).Select(k => "car:" + k)
                             .Concat(t.Variants.Keys.Where(k => !stock.Variants.ContainsKey(k)).Select(k => "stage:" + k)))
                    (addedBy.TryGetValue(row, out var l) ? l : addedBy[row] = []).Add(mod.Id);
                AddEntries(cat, t, stock, src, onlyNew: true);
                if (!ReferenceEquals(t.Levels, stock.Levels))
                    foreach (var row in t.Levels.Keys.Where(k => !stock.Levels.ContainsKey(k)))
                        if (LevelOf(t, row) is { } level) levelRows.TryAdd(row, level);
            }
            catch (Exception ex) { cat.Problems.Add($"{mod.Id}: {ex.Message}"); }
        }
        // the same car or stage from several mods (or a mod's older and newer tables): the one the game uses, the last loaded
        var order = list.OrderBy(m => m.Enabled).ThenBy(m => TableMods.PakOrder(m.Name)).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select((m, i) => (m.Id, i)).ToDictionary(x => x.Id, x => x.i, StringComparer.OrdinalIgnoreCase);
        int Order(ContentSource s) => s.IsStock ? -1 : order.GetValueOrDefault(s.ModId!);
        var stages = cat.Stages.GroupBy(s => s.Row, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(s => Order(s.Source))).ToHashSet();
        cat.Stages.RemoveAll(s => !stages.Contains(s));
        // mods that each add a rally of the same name: one rally, the last loaded one's, as the merged tables have it
        foreach (var g in cat.Stages.Where(s => !s.Source.IsStock && s.LocationName.Length > 0 && !stock.Locations.ContainsKey(s.LocationRow))
                     .GroupBy(s => (s.LocationName.Trim().ToUpperInvariant(), s.CountryName)).Where(g => g.Select(s => s.LocationRow).Distinct().Count() > 1).ToList())
        {
            var keep = g.MaxBy(s => Order(s.Source))!;
            var pictures = keep.Images.Where(i => i.Kind is "Location" or "LocationLogo").ToList();
            foreach (var s in g.Where(s => s.LocationRow != keep.LocationRow))
                cat.Stages[cat.Stages.IndexOf(s)] = s with
                {
                    LocationRow = keep.LocationRow, LocationDescription = keep.LocationDescription,
                    LocationDifficulty = keep.LocationDifficulty, LocationSurfaces = keep.LocationSurfaces,
                    Images = [.. s.Images.Where(i => i.Kind is not ("Location" or "LocationLogo")), .. pictures],
                };
        }
        for (var i = 0; i < cat.Stages.Count; i++)
            if (cat.Stages[i] is { Level: null, LevelRow: { } lr } s && levelRows.TryGetValue(lr, out var level)) cat.Stages[i] = s with { Level = level };
        var cars = cat.Cars.GroupBy(c => c.Row, StringComparer.OrdinalIgnoreCase).Select(g => g.MaxBy(c => Order(c.Source))).ToHashSet();
        cat.Cars.RemoveAll(c => !cars.Contains(c));
        for (var i = 0; i < cat.Cars.Count; i++)
            if (cat.Cars[i] is { Source.IsStock: false, Package: { } package } c)
                cat.Cars[i] = c with { FilesIn = CarEntry.ModsWith(package, _stock.Value.Files.ContainsKey, ModPaths()) };
        AddMadeEntries(cat, list, stock);
        foreach (var (row, by) in addedBy.Where(kv => kv.Value.Count > 1)) cat.RowConflicts[row] = by;
        try
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            cat.Checks = ModCheckCache.Get(ModCheckCache.KeyOf(_game, _usmap, list), () => new ModChecks
            {
                Catalog = cat, Mods = list, Paths = ModPaths(), InGame = _stock.Value.Files.ContainsKey, NamesIn = NamesIn, Links = Links,
                Rows = addedBy.SelectMany(kv => kv.Value.Select(id => (id, row: kv.Key))).ToLookup(x => x.id, x => x.row, StringComparer.OrdinalIgnoreCase),
                BankInstalled = ModChecks.InstalledBanks(_game, list),
                LevelLinks = LevelLinks, Mentions = Mentions, Textures = Textures, SizeOf = SizeOf, Verdict = Verdicts(list),
                WeatherRows = AllRows(list, TWeatherConfigs, null).Keys.ToHashSet(StringComparer.OrdinalIgnoreCase),
                Presets = AllRows(list, Db + "Customization/DT_CarsPresets", "Value"), Gears = AllRows(list, Db + "Customization/DT_GearsSets", "Data"),
            }.Run());
            if (Environment.GetEnvironmentVariable("ACRL_TIMING") == "1") Console.Error.WriteLine($"mod check {timer.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) { cat.Problems.Add(L.F("mod check: {0}", ex.Message)); }
        finally { lock (_lock) _imports.Clear(); }
        return cat;
    }

    /// <summary>The names a package of a mod holds (its imports' package paths among them); null if it can't be read.</summary>
    IReadOnlyCollection<string>? NamesIn(PakMod mod, string package)
    {
        lock (_lock)
        {
            try
            {
                return OpenMod(mod).TryLoadPackage(package, out var p) && p is CUE4Parse.UE4.Assets.IoPackage io
                    ? [.. io.NameMap.Select(n => n.Name).OfType<string>()] : null;
            }
            catch { return null; }
        }
    }

    /// <summary>The import lists reached from a package through a mod's own packages. They are in the container's header: no
    /// package is read.</summary>
    IReadOnlyList<(string From, string To)> Links(PakMod mod, string package)
    {
        lock (_lock)
        {
            try
            {
                var imports = Imports(mod);
                var links = new List<(string, string)>();
                var start = FPackageId.FromName("/Game/" + package["acr/Content/".Length..^".uasset".Length]);
                var seen = new HashSet<FPackageId> { start };
                var todo = new Stack<FPackageId>([start]);
                while (todo.TryPop(out var id))
                {
                    if (!imports.TryGetValue(id, out var e)) continue;
                    foreach (var to in e.Imported)
                    {
                        if (imports.TryGetValue(to, out var mine)) links.Add((e.Path, mine.Path));
                        else if (_stock.Value.FilesById.TryGetValue(to, out var game)) links.Add((e.Path, game.Path));
                        if (seen.Add(to)) todo.Push(to);
                    }
                }
                return links;
            }
            catch { return []; }
        }
    }

    /// <summary>The import list of every package of a mod, kept while the mods are checked.</summary>
    Dictionary<FPackageId, (string Path, FPackageId[] Imported)> Imports(PakMod mod)
    {
        if (_imports.TryGetValue(mod.Id, out var all)) return all;
        all = [];
        foreach (var io in OpenMod(mod).MountedVfs.OfType<CUE4Parse.UE4.IO.IoStoreReader>())
            if (io.ContainerHeader is { } h)
                for (var i = 0; i < Math.Min(h.PackageIds.Length, h.StoreEntries.Length); i++)
                    if (io.PackageIdIndex.TryGetValue(h.PackageIds[i], out var f)) all[h.PackageIds[i]] = (f.Path, h.StoreEntries[i].ImportedPackages);
        return _imports[mod.Id] = all;
    }

    readonly Dictionary<string, Dictionary<FPackageId, (string Path, FPackageId[] Imported)>> _imports = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a level and its streamed cells import, as far as this mod holds them.</summary>
    IReadOnlyList<(string From, string To)> LevelLinks(PakMod mod, string level)
    {
        var (map, cells) = (level + ".umap", level + "/_Generated_/");
        // most mods hold nothing of it: told from the file list, without opening them
        if (ModPaths().GetValueOrDefault(mod.Id) is not { } held || !held.Contains(map) && !held.Any(p => p.StartsWith(cells, StringComparison.OrdinalIgnoreCase))) return [];
        lock (_lock)
        {
            try
            {
                var imports = Imports(mod);
                var links = new List<(string, string)>();
                foreach (var (path, to) in imports.Values)
                    if (path.Equals(map, StringComparison.OrdinalIgnoreCase) || path.StartsWith(cells, StringComparison.OrdinalIgnoreCase))
                        foreach (var id in to.Distinct())
                            if (imports.TryGetValue(id, out var mine)) links.Add((path, mine.Path));
                            else if (_stock.Value.FilesById.TryGetValue(id, out var game)) links.Add((path, game.Path));
                return links;
            }
            catch { return []; }
        }
    }

    /// <summary>Whether a package's name list holds a name: it is at the start, so a level cell of 100 MB isn't unpacked for it.</summary>
    bool Mentions(PakMod mod, string package, string name)
    {
        lock (_lock)
        {
            try
            {
                if (!OpenMod(mod).Files.TryGetValue(package, out var f) || f is not CUE4Parse.UE4.IO.Objects.FIoStoreEntry e) return false;
                var start = e.IoStoreReader.Extract(e, new FByteBulkDataHeader(EBulkDataFlags.BULKDATA_None, 0, (uint)Math.Min(e.Size, 2 << 20), 0, default));
                return start.AsSpan().IndexOf(System.Text.Encoding.ASCII.GetBytes(name)) >= 0;
            }
            catch { return false; }
        }
    }

    long SizeOf(PakMod mod, string package)
    {
        lock (_lock)
        {
            try { return OpenMod(mod).MountedVfs.Select(v => v.Files.TryGetValue(package, out var f) ? f.Size : -1).DefaultIfEmpty(-1).Max(); }
            catch { return -1; }
        }
    }

    /// <summary>The streamed part of a mod's large textures ("T_X.ubulk"), by size.</summary>
    IReadOnlyList<(string Name, long Size)> Textures(PakMod mod)
    {
        // a texture that large makes the container that large
        if (mod.Files.Where(f => f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)).Sum(f => File.Exists(f) ? new FileInfo(f).Length : 0) < 1 << 20) return [];
        lock (_lock)
        {
            try
            {
                return [.. OpenMod(mod).MountedVfs.OfType<CUE4Parse.UE4.IO.IoStoreReader>().SelectMany(v => v.Files.Values)
                    .Where(f => f.Size >= ModChecks.Oversized && f.Path.EndsWith(".ubulk", StringComparison.OrdinalIgnoreCase) && f.Name.StartsWith("T_", StringComparison.OrdinalIgnoreCase))
                    .Select(f => (f.NameWithoutExtension, f.Size))];
            }
            catch { return []; }
        }
    }

    /// <summary>A table's rows over the game and every mod, with the package a soft path of theirs names ("" without one).</summary>
    Dictionary<string, string> AllRows(IEnumerable<PakMod> mods, string table, string? field)
    {
        var rows = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(Dictionary<string, FStructFallback>? t)
        {
            foreach (var (row, r) in t ?? [])
                rows.TryAdd(row, field != null && r.TryGetValue(out FSoftObjectPath path, field) && path.AssetPathName.Text is { } name && name.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
                    ? "acr/Content/" + name["/Game/".Length..].Split('.')[0] + ".uasset" : "");
        }
        lock (_lock)
        {
            Add(Table(_stock.Value, table));
            foreach (var m in mods)
                if (ModPaths().GetValueOrDefault(m.Id)?.Contains(table + ".uasset") == true)
                    try { Add(Table(OpenMod(m), table)); } catch { } // not read: its rows count as missing
        }
        return rows;
    }

    /// <summary>What the mod update check recorded for this build of the game and these very files.</summary>
    Func<PakMod, ModFixes.Verdict?> Verdicts(IReadOnlyList<PakMod> mods)
    {
        var state = ModFixes.LoadState();
        if (state == null || state.BuildId != (_game.BuildId ?? "")) return _ => null;
        return m => ModFixes.Find(state, m, mods) is { } e && e.Fingerprint == ModFixes.Fingerprint(m) ? e.Verdict : null;
    }

    /// <summary>The packages each mod of the last read holds (built on first need).</summary>
    Dictionary<string, HashSet<string>> ModPaths()
    {
        lock (_lock)
        {
            if (_modPaths != null) return _modPaths;
            var all = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in _allMods)
            {
                try { all[m.Id] = new(IoStoreToc.PathsOf(m.Set).Select(p => p.Replace("../../../", "")), StringComparer.OrdinalIgnoreCase); }
                catch { all[m.Id] = []; }
            }
            return _modPaths = all;
        }
    }

    /// <summary>The menu entries the table merge made for stages whose mod has none (<see cref="StageEntries"/>): read from
    /// the merged pak, listed under the stage's own mod.</summary>
    void AddMadeEntries(ContentCatalog cat, List<PakMod> mods, Tables stock)
    {
        if (mods.Where(m => TableMods.IsOwn(m) && m.Enabled && m.Set.IsComplete).OrderByDescending(TableMods.IsStagePak).FirstOrDefault() is not { } own || TableMods.LoadState() is not { Stages.Count: > 0 } state) return;
        var listed = cat.Stages.Select(s => s.Row).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            var t = ReadTables(OpenMod(own), stock);
            foreach (var g in state.Stages.Where(kv => !listed.Contains(kv.Key)).GroupBy(kv => kv.Value, StringComparer.OrdinalIgnoreCase))
            {
                if (mods.FirstOrDefault(m => m.Id.Equals(g.Key, StringComparison.OrdinalIgnoreCase)) is not { } mod) continue;
                var mine = g.Where(kv => t.Variants.ContainsKey(kv.Key)).ToDictionary(kv => kv.Key, kv => t.Variants[kv.Key], StringComparer.OrdinalIgnoreCase);
                lock (_lock) _modsById.TryAdd(mod.Id, mod); // its pictures are asked of the stage's mod, then found in the game's
                AddEntries(cat, t with { Cars = [], Variants = mine }, stock, new ContentSource(mod.Id, mod.Enabled), onlyNew: true);
            }
        }
        catch (Exception ex) { cat.Problems.Add($"{own.Id}: {ex.Message}"); }
    }

    public static bool IsUserLiverySlot(string liveryRow) => liveryRow.EndsWith("_UserLivery", StringComparison.OrdinalIgnoreCase);

    static void AddEntries(ContentCatalog cat, Tables t, Tables stock, ContentSource src, bool onlyNew)
    {
        foreach (var (row, r) in t.Cars)
        {
            if (onlyNew && stock.Cars.ContainsKey(row)) continue;
            var images = new List<ContentImage>();
            AddImage(images, "Car", Ref(r, "CarTexture"), t.CarsTex, src);
            foreach (var (persp, rowRef) in RefMap(r, "CarPerspectiveTextureMap"))
                AddImage(images, persp, rowRef, t.CarsTex, src);
            var liveries = new List<LiveryEntry>();
            foreach (var lr in RefList(r, "Liveries"))
            {
                if (!t.Liveries.TryGetValue(lr, out var l)) continue;
                // every car lists a "<Car>_UserLivery" slot, but the game has no way to make one: left out
                if (IsUserLiverySlot(lr)) continue;
                var icon = l.TryGetValue(out FSoftObjectPath ip, "Icon") && ip.AssetPathName.Text is { Length: > 0 } ipath && ipath != "None"
                    ? new ContentImage("Livery", ipath, src) : null;
                var isStock = stock.Liveries.ContainsKey(lr);
                liveries.Add(new LiveryEntry(lr, Text(l, "DisplayName") ?? lr, icon, isStock));
            }
            cat.Cars.Add(new CarEntry(row, Text(r, "Name") ?? row, Ref(r, "Manufacturer") ?? "", Ref(r, "Class") ?? "",
                r.GetOrDefault<int>("ModelYear") is var y && y > 0 ? y : null, src, images)
            {
                Liveries = liveries, SetupPresets = Ref(r, "SetupPresets"),
                VehicleId = r.TryGetValue(out FSoftObjectPath asset, "Asset") ? VehicleFolder(asset.AssetPathName.Text) : null,
                Package = CarEntry.PackageOf(asset.AssetPathName.Text),
                ClassName = Ref(r, "Class") is { } cr && t.Classes.TryGetValue(cr, out var cl) ? Text(cl, "Name") ?? cr : Ref(r, "Class") ?? "",
                BrandLogo = BrandLogo(t, Ref(r, "Manufacturer"), src),
                ClassOrder = Ref(r, "Class") is { } co && t.Classes.Keys.ToList().IndexOf(co) is var ci and >= 0 ? ci : int.MaxValue,
                ManufacturerName = Ref(r, "Manufacturer") is { } mr && t.Manufacturers.TryGetValue(mr, out var mf)
                    ? Text(mf, "Name") ?? Text(mf, "DisplayName") ?? mr : Ref(r, "Manufacturer") ?? "",
            });
        }
        foreach (var (row, r) in t.Variants)
        {
            if (onlyNew && stock.Variants.ContainsKey(row)) continue;
            var images = new List<ContentImage>();
            AddImage(images, "Variant", Ref(r, "VariantImage"), t.TracksTex, src);
            AddImage(images, "Lobby", Ref(r, "LobbyVariantImage"), t.TracksTex, src);
            AddImage(images, "Map", Ref(r, "MapSmall"), t.TracksTex, src);
            AddImage(images, "Elevation", Ref(r, "ElevationMap"), t.TracksTex, src);
            var trackRow = Ref(r, "Track") ?? "";
            t.Tracks.TryGetValue(trackRow, out var tr);
            var trackName = tr != null ? Text(tr, "Name") ?? trackRow : trackRow;
            // Loading picture of the main stage; a mod's own main stage falls back to its track picture.
            if (t.LoadingBkg.TryGetValue(trackRow, out var bkg)) images.Add(new ContentImage("Loading", bkg, ContentSource.Stock));
            else if (tr != null) AddImage(images, "Loading", Ref(tr, "TrackImage"), t.TracksTex, src);
            var locRow = tr != null ? Ref(tr, "Location") ?? "" : "";
            string locName = "", country = "", locDesc = "", locDiff = "", locSurf = "";
            if (t.Locations.TryGetValue(locRow, out var loc))
            {
                locName = Text(loc, "Name") ?? locRow;
                locDesc = Text(loc, "HistoryAndTrivia") ?? "";
                if (loc.TryGetValue(out FStructFallback dd, "DifficultyLevelData") && Ref(dd, "Range") is { } dr
                    && t.Difficulties.TryGetValue(dr, out var drow)) locDiff = Text(drow, "Name") ?? dr;
                if (loc.TryGetValue(out UScriptArray sts, "SurfaceTypesData"))
                    locSurf = string.Join(" · ", sts.Properties.Select(x => x.GetValue(typeof(FStructFallback)) as FStructFallback)
                        .Where(x => x != null && Ref(x, "SurfaceType") != null)
                        .Select(x => $"{SurfaceName(t, Ref(x!, "SurfaceType")!)} {x!.GetOrDefault<float>("Percentage") * 100:0}%"));
                // The rally's own picture and logo (location picker). From the stage's source: a mod location's
                // pictures are in the mod (GetPng tries the mod first, then the game, so a stock one is found too).
                AddImage(images, "Location", Ref(loc, "BackgroundImage"), t.LocationBkg, src);
                AddImage(images, "LocationLogo", Ref(loc, "Logo"), t.LocationLogos, src);
                var cRow = Ref(loc, "Country");
                if (cRow != null && t.Countries.TryGetValue(cRow, out var c))
                {
                    country = Text(c, "Name") ?? cRow;
                    if (Ref(c, "Icon") is { } flagRow) AddImage(images, "Flag", flagRow, t.Flags, src);
                }
            }
            var surface = string.Join(" / ", SurfaceNames(r));
            var surfaceText = string.Join(" / ", SurfaceNames(r).Select(sr => SurfaceName(t, sr)));
            foreach (var sr in SurfaceNames(r)) cat.SurfaceNames.TryAdd(sr, SurfaceName(t, sr));
            var len = r.GetOrDefault<float>("Length");
            var width = r.GetOrDefault<float>("AverageRoadWidness");
            var sectors = r.TryGetValue(out UScriptArray sa, "Sectors") ? sa.Properties.Count : 0;
            var diff = r.GetOrDefault<int>("DifficultyLevel");
            cat.Stages.Add(new StageEntry(row, Text(r, "Name") ?? row, Text(r, "StageName") ?? row, trackRow, trackName,
                len > 0 ? Math.Round(len, 2) : null, surface, src, images)
            {
                LocationRow = locRow, LocationName = locName, CountryName = country, LocationDescription = locDesc,
                LocationDifficulty = locDiff, LocationSurfaces = locSurf, Elevation = ElevationOf(r), SurfaceText = surfaceText,
                RoadWidth = width > 0 ? Math.Round(width, 1) : null, Sectors = sectors, Difficulty = diff > 0 ? diff : null,
                WeatherLocation = tr != null ? Ref(tr, "WeatherTypesDistribution") ?? "" : "",
                LevelRow = tr != null ? Ref(tr, "Asset") : null, Level = tr != null ? LevelOf(t, Ref(tr, "Asset")) : null,
            });
        }
    }

    static string? LevelOf(Tables t, string? row) =>
        row != null && t.Levels.TryGetValue(row, out var lv) && lv.TryGetValue(out FSoftObjectPath path, "Value")
        && path.AssetPathName.Text is { } name && name.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)
            ? "acr/Content/" + name["/Game/".Length..].Split('.')[0] : null;

    /// <summary>Elevation { X = lowest, Y = highest } in metres.</summary>
    static (double, double)? ElevationOf(FStructFallback r)
    {
        if (!r.TryGetValue(out FScriptStruct s, "Elevation") || s.StructType is not CUE4Parse.UE4.Objects.Core.Math.FVector2D v) return null;
        return v.X > 0 || v.Y > 0 ? (Math.Round(v.X), Math.Round(v.Y)) : null;
    }

    static ContentImage? BrandLogo(Tables t, string? manufacturer, ContentSource src)
    {
        if (manufacturer == null || !t.Manufacturers.TryGetValue(manufacturer, out var m)) return null;
        var list = new List<ContentImage>();
        AddImage(list, "BrandLogo", Ref(m, "Logo") ?? Ref(m, "Icon"), t.Textures, src);
        // the game's stand-in picture for a brand without a logo of its own: no logo
        return list.FirstOrDefault(i => !i.AssetPath.Contains("/T_Sostitution", StringComparison.OrdinalIgnoreCase));
    }

    static void AddImage(List<ContentImage> list, string kind, string? texRow,
        Dictionary<string, FStructFallback> texTable, ContentSource src)
    {
        if (texRow == null || !texTable.TryGetValue(texRow, out var tr)) return;
        var path = tr.GetOrDefault<FSoftObjectPath>("Value").AssetPathName.Text;
        if (!string.IsNullOrEmpty(path) && path != "None") list.Add(new ContentImage(kind, path, src));
    }

    static string? Text(FStructFallback r, string name) =>
        r.TryGetValue(out FText t, name) ? t.Text : null;

    /// <summary>Row name of a DBReference { Table, Row } property.</summary>
    static string? Ref(FStructFallback r, string name) =>
        r.TryGetValue(out FStructFallback s, name) && s.TryGetValue(out FName row, "Row") && !row.IsNone ? row.Text : null;

    static IEnumerable<(string key, string row)> RefMap(FStructFallback r, string name)
    {
        if (!r.TryGetValue(out UScriptMap map, name)) yield break;
        foreach (var (k, v) in map.Properties)
        {
            var key = k?.GenericValue?.ToString() ?? "";
            key = key.Contains("::") ? key[(key.LastIndexOf("::", StringComparison.Ordinal) + 2)..] : key;
            if (v?.GenericValue is FScriptStruct { StructType: FStructFallback s } &&
                s.TryGetValue(out FName row, "Row") && !row.IsNone)
                yield return (key, row.Text);
        }
    }

    static string SurfaceName(Tables t, string row) =>
        t.Surfaces.TryGetValue(row, out var s) && Text(s, "Name") is { Length: > 0 } n ? n : row;

    static IEnumerable<string> SurfaceNames(FStructFallback r)
    {
        if (!r.TryGetValue(out UScriptMap map, "SurfaceTypes")) yield break;
        foreach (var (k, _) in map.Properties)
            if (k?.GenericValue is FScriptStruct { StructType: FStructFallback s } && s.TryGetValue(out FName row, "Row"))
                yield return row.Text;
    }

    /// <summary>
    /// PNG of an image, decoded on first use and cached as "slot_version.png": the slot is the picture (where it
    /// comes from + asset path), the version its container's size and time (stock: the game build). A new version
    /// replaces the slot's earlier file. Looks in the entry's own container first, then stock (mods may point at
    /// stock images). A picture the entry's mod doesn't hold is read from the mod that does: a registry pak (one mod
    /// adding the menu rows of several stages) points at textures shipped in each stage's own container.
    /// </summary>
    public string? GetPng(ContentImage img, out string? error)
    {
        error = null;
        img = Holder(img);
        var (slot, version) = CacheKey(img);
        var file = Path.Combine(_imageCache, slot + "_" + version + ".png");
        if (File.Exists(file)) return file;

        Decoding.Wait();
        try { return File.Exists(file) ? file : Make(img, slot, file, ref error); } // another page may have made it meanwhile
        finally { Decoding.Release(); }
    }

    /// <summary>One picture at a time per 6 GB of memory, 4 at most: the pages ask for all of theirs at once the first time, and a stage backdrop is
    /// 200 MB while it's made (6 GB for 611 pictures, 2026-12-17).</summary>
    static readonly SemaphoreSlim Decoding = new((int)Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (6L << 30), 1, 4));

    string? Make(ContentImage img, string slot, string file, ref string? error)
    {
        var pkgPath = img.AssetPath.Contains('.') ? img.AssetPath[..img.AssetPath.LastIndexOf('.')] : img.AssetPath;
        var sources = img.Source.IsStock ? [ContentSource.Stock] : new[] { img.Source, ContentSource.Stock };
        foreach (var src in sources)
        {
            try
            {
                UTexture2D? tex;
                lock (_lock)
                {
                    var p = ProviderFor(src);
                    tex = p.TryLoadPackage(pkgPath, out var pkg) ? pkg?.GetExports().OfType<UTexture2D>().FirstOrDefault() : null;
                    _ = tex?.GetFirstMip()?.BulkData?.Data; // read now: the container may be closed while it is decoded (CloseMods)
                }
                if (tex == null) continue;
                Directory.CreateDirectory(_imageCache);
                var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                ActionLog.Add($"picture {img.AssetPath} ({tex.Format})");
                WritePng(tex, tmp);
                File.Move(tmp, file, overwrite: true);
                ImageCacheFiles.DropOlder(_imageCache, slot, file);
                return file;
            }
            catch (Exception ex) { error = ex.Message; }
        }
        error ??= $"texture {img.AssetPath} not found";
        return null;
    }

    /// <summary>
    /// A picture's cache key: <c>Slot</c> names the picture (where it comes from + asset path) and stays the same
    /// when it changes; <c>Version</c> changes with its container (stock: the game build; a mod: its .utoc's size and time).
    /// </summary>
    public (string Slot, string Version) CacheKey(ContentImage img)
    {
        img = Holder(img);
        string basis;
        if (img.Source.IsStock) basis = _game.BuildId ?? "nobuild";
        else
        {
            var utoc = _modsById.TryGetValue(img.Source.ModId!, out var m)
                ? m.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) : "";
            var fi = new FileInfo(utoc);
            basis = fi.Exists ? $"{fi.Name}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : img.Source.ModId!;
        }
        return (ImageCacheFiles.Hash((img.Source.IsStock ? "stock" : img.Source.ModId!) + "|" + img.AssetPath), ImageCacheFiles.Hash(basis));
    }

    /// <summary>
    /// The image with its source set to the container that holds the texture: the entry's own mod when it has it,
    /// else another mod that does (enabled ones first), else unchanged (stock, or missing everywhere).
    /// </summary>
    ContentImage Holder(ContentImage img)
    {
        if (img.Source.IsStock) return img;
        var pkg = img.AssetPath.Contains('.') ? img.AssetPath[..img.AssetPath.LastIndexOf('.')] : img.AssetPath;
        if (!pkg.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)) return img;
        var file = "acr/Content/" + pkg["/Game/".Length..] + ".uasset";
        PakMod? owner;
        lock (_lock)
        {
            var modPaths = ModPaths();
            if (modPaths.TryGetValue(img.Source.ModId!, out var own) && own.Contains(file)) return img;
            owner = _allMods.Where(m => !TableMods.IsOwn(m)).OrderBy(m => !m.Enabled)
                .FirstOrDefault(m => modPaths.TryGetValue(m.Id, out var s) && s.Contains(file));
            if (owner == null) return img;
            _modsById.TryAdd(owner.Id, owner);
        }
        return img with { Source = new ContentSource(owner.Id, owner.Enabled) };
    }

    /// <summary>Decoded and written a strip at a time: a stage backdrop whole was 200 MB, and the first start makes hundreds of
    /// pictures (3 GB at its peak, 2026-12-17).</summary>
    static void WritePng(UTexture2D tex, string file)
    {
        var mip = tex.GetFirstMip() ?? throw new InvalidDataException("texture has no mips");
        var data = mip.BulkData?.Data ?? throw new InvalidDataException("texture has no pixel data");
        int w = mip.SizeX, h = mip.SizeY;
        var fmt = tex.Format.ToString();
        if (fmt == "PF_B8G8R8A8") { Png.Write(file, Png.BgraToRgba(data[..(w * h * 4)]), w, h); return; }
        if (fmt == "PF_R8G8B8A8") { Png.Write(file, data.AsSpan(0, w * h * 4), w, h); return; }
        var bc = fmt switch
        {
            "PF_DXT1" => CompressionFormat.Bc1,
            "PF_DXT5" => CompressionFormat.Bc3,
            "PF_BC4" => CompressionFormat.Bc4,
            "PF_BC5" => CompressionFormat.Bc5,
            "PF_BC7" => CompressionFormat.Bc7,
            _ => throw new NotSupportedException($"pixel format {fmt}"),
        };
        var decoder = new BcDecoder();
        var blockRow = (w + 3) / 4 * (bc is CompressionFormat.Bc1 or CompressionFormat.Bc4 ? 8 : 16); // the bytes of 4 rows of pixels
        Png.Write(file, w, h, Math.Max(1, 80_000 / (w * 16)) * 4, (y, rows) => // strips under 85 KB: no large array, the memory is used again at once
        {
            var px = decoder.DecodeRaw(data.AsSpan(y / 4 * blockRow, (rows + 3) / 4 * blockRow).ToArray(), w, rows, bc);
            return System.Runtime.InteropServices.MemoryMarshal.AsBytes(px.AsSpan()); // ColorRgba32 is r, g, b, a
        });
    }

    /// <summary>Closes the mods' containers (some 8 MB each, 46 of them here); one that is needed again opens again.</summary>
    public void CloseMods()
    {
        lock (_lock)
        {
            foreach (var p in _modProviders.Values) p.Dispose();
            _modProviders.Clear();
            _modHandles.Dispose();
        }
    }

    /// <summary>Lets go of the game's own file list and what was read of it (some 30 MB); what still reads keeps it until it is
    /// done, and the next need opens it again (0.1 s).</summary>
    public void LetGoOfStock() { if (!_disposed) _stock = new(OpenStock); }

    public void Dispose()
    {
        lock (_lock)
        {
            _disposed = true;
            if (_stock.IsValueCreated) _stock.Value.Dispose();
            foreach (var p in _modProviders.Values) p.Dispose();
            _modProviders.Clear();
            _modHandles.Dispose();
        }
    }
}
