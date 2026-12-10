using AcrLauncher.Core;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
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
public sealed record LiveryEntry(string Row, string Name, ContentImage? Icon, bool IsStock = true);

public sealed record CarEntry(string Row, string Name, string Manufacturer, string Class, int? Year,
    ContentSource Source, IReadOnlyList<ContentImage> Images)
{
    public IReadOnlyList<LiveryEntry> Liveries { get; init; } = [];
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
    readonly Lazy<DefaultFileProvider> _stock;
    readonly Dictionary<string, DefaultFileProvider> _modProviders = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, PakMod> _modsById = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();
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
        p.MappingsContainer = new FileUsmapTypeMappingsProvider(_usmap, StringComparer.OrdinalIgnoreCase);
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
            var utoc = mod.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var p = NewProvider(Path.GetDirectoryName(utoc)!);
            p.RegisterVfs(Path.Combine(_game.PaksDir, "global.utoc"));
            p.RegisterVfs(utoc);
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
        var list = mods.ToList();
        lock (_lock) { _allMods = list; _modPaths = null; }
        mods = list;
        progress?.Invoke("Reading stock tables…");
        var stock = ReadTables(_stock.Value, null);
        AddEntries(cat, stock, stock, ContentSource.Stock, onlyNew: false);

        var addedBy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            // the launcher's merged tables hold the other mods' rows again: those are listed under their own mod
            if (TableMods.IsOwn(mod)) continue;
            // Only containers that ship a menu table can add cars or stages.
            var paths = IoStoreToc.PathsOf(mod.Set).Select(p => p.Replace("../../../", ""));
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
            }
            catch (Exception ex) { cat.Problems.Add($"{mod.Id}: {ex.Message}"); }
        }
        foreach (var (row, by) in addedBy.Where(kv => kv.Value.Count > 1)) cat.RowConflicts[row] = by;
        return cat;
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
                Liveries = liveries,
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
            });
        }
    }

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
                }
                if (tex == null) continue;
                var (rgba, w, h) = Decode(tex);
                Directory.CreateDirectory(_imageCache);
                var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                Png.Write(tmp, rgba, w, h);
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
            if (_modPaths == null)
            {
                _modPaths = new(StringComparer.OrdinalIgnoreCase);
                foreach (var m in _allMods)
                {
                    try { _modPaths[m.Id] = new(IoStoreToc.PathsOf(m.Set).Select(p => p.Replace("../../../", "")), StringComparer.OrdinalIgnoreCase); }
                    catch { _modPaths[m.Id] = []; }
                }
            }
            if (_modPaths.TryGetValue(img.Source.ModId!, out var own) && own.Contains(file)) return img;
            owner = _allMods.Where(m => !TableMods.IsOwn(m)).OrderBy(m => !m.Enabled)
                .FirstOrDefault(m => _modPaths.TryGetValue(m.Id, out var s) && s.Contains(file));
            if (owner == null) return img;
            _modsById.TryAdd(owner.Id, owner);
        }
        return img with { Source = new ContentSource(owner.Id, owner.Enabled) };
    }

    static (byte[] rgba, int w, int h) Decode(UTexture2D tex)
    {
        var mip = tex.GetFirstMip() ?? throw new InvalidDataException("texture has no mips");
        var data = mip.BulkData?.Data ?? throw new InvalidDataException("texture has no pixel data");
        int w = mip.SizeX, h = mip.SizeY;
        var fmt = tex.Format.ToString();
        if (fmt == "PF_B8G8R8A8") return (Png.BgraToRgba(data[..(w * h * 4)]), w, h);
        if (fmt == "PF_R8G8B8A8") return (data[..(w * h * 4)], w, h);
        var bc = fmt switch
        {
            "PF_DXT1" => CompressionFormat.Bc1,
            "PF_DXT5" => CompressionFormat.Bc3,
            "PF_BC4" => CompressionFormat.Bc4,
            "PF_BC5" => CompressionFormat.Bc5,
            "PF_BC7" => CompressionFormat.Bc7,
            _ => throw new NotSupportedException($"pixel format {fmt}"),
        };
        var px = new BcDecoder().DecodeRaw(data, w, h, bc);
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i++)
        {
            rgba[i * 4] = px[i].r; rgba[i * 4 + 1] = px[i].g; rgba[i * 4 + 2] = px[i].b; rgba[i * 4 + 3] = px[i].a;
        }
        return (rgba, w, h);
    }

    public void Dispose()
    {
        if (_stock.IsValueCreated) _stock.Value.Dispose();
        foreach (var p in _modProviders.Values) p.Dispose();
    }
}
