using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>A car or stage card. The image is decoded (and cached) in the background when the list loads.</summary>
public sealed class ContentCard : Observable
{
    public required bool IsCar { get; init; }
    public required string Row { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public required string Details { get; init; }
    public required ContentSource Source { get; init; }
    public ContentImage? Image { get; init; }
    public required ICommand Pick { get; init; }
    /// <summary>Stages: the main stage (track) this variant belongs to.</summary>
    public string Group { get; init; } = "";
    /// <summary>Stages: the track row of the main stage.</summary>
    public string TrackRow { get; init; } = "";
    /// <summary>Stages: the surface rows ("Tarmac / Gravel"), which setups match on.</summary>
    public string Surface { get; init; } = "";
    /// <summary>Stages: the surface as the game names it in the launcher's language.</summary>
    public string SurfaceText => Stage?.SurfaceText is { Length: > 0 } t ? t : Surface;
    /// <summary>Stages: length and surface only (the main stage is shown above it).</summary>
    public string Meta { get; init; } = "";
    /// <summary>Everything the reader knows about the stage or car (locations, pictures, liveries…).</summary>
    public StageEntry? Stage { get; init; }
    public CarEntry? Car { get; init; }
    public string SearchText => $"{Title} {Subtitle} {Details} {Source}";
    /// <summary>Saved in settings to find the same card again: "row@mod id" ("row@stock").</summary>
    public string Key => $"{Row}@{Source.ModId ?? "stock"}";

    /// <summary>The card's badge: Stock or Mod (which mod is in <see cref="SourceTip"/>, the badge's tooltip).</summary>
    public string SourceText => Source.IsStock ? L.T("Stock") : L.T("Mod");
    public string? SourceTip => Source.IsStock ? null :
        Source.Enabled ? L.F("From mod {0}", Source.ModId) : L.F("From mod {0} (disabled: not in the game right now)", Source.ModId);
    public bool IsMod => !Source.IsStock;
    public bool IsDisabled => !Source.Enabled;
    public double CardOpacity => Source.Enabled ? 1.0 : 0.55;
    public IBrush BadgeBrush => IsMod ? new SolidColorBrush(Color.Parse("#FF0018")) : new SolidColorBrush(Color.Parse("#99000000"));
    public IBrush BadgeText => IsMod ? new SolidColorBrush(Color.Parse("#FFFFFF")) : new SolidColorBrush(Color.Parse("#D6D8DC"));
    public Stretch ImageStretch => IsCar ? Stretch.Uniform : Stretch.UniformToFill;

    /// <summary>The user's picture shown instead of the game's (a modded car's picture or its livery's), if any.</summary>
    public string? CustomPath { get; set; }
    public Bitmap? Bitmap { get; set { field = value; Raise(); Raise(nameof(NoImage)); } }
    public bool NoImage => Bitmap == null;
    public bool IsPicked { get; set { field = value; Raise(); } }
    /// <summary>Cars: the livery and picture controls (made by Home), shared by the car picker and the Library.</summary>
    public CarTile? Tile { get; set { field = value; Raise(); Raise(nameof(HasTile)); } }
    public bool HasTile => Tile != null;
}

/// <summary>Library: cars of one brand or class.</summary>
public sealed class CardGroup : Observable
{
    public required string Name { get; init; }
    public required IReadOnlyList<ContentCard> Cards { get; init; }
    public string CountText => L.N(Cards.Count, "{0} car", "{0} cars");
    /// <summary>Brands: the game's logo, once loaded.</summary>
    public Bitmap? Logo { get; set { field = value; Raise(); Raise(nameof(HasLogo)); } }
    public bool HasLogo => Logo != null;
    /// <summary>Brands the game has no logo for: a bundled one-colour logo (<see cref="BrandLogos"/>), drawn in white.</summary>
    public Geometry? VectorLogo { get; set { field = value; Raise(); Raise(nameof(HasVectorLogo)); } }
    public bool HasVectorLogo => VectorLogo != null && Logo == null;
}

/// <summary>A main stage (track) and its variants, folded in the Home picker.</summary>
public sealed class StageGroup : Observable
{
    public required string Name { get; init; }
    public required IReadOnlyList<ContentCard> Variants { get; init; }
    public ContentCard First => Variants[0];
    public string CountText => L.N(Variants.Count, "{0} variant", "{0} variants");
    public string SourceText => Variants.Select(v => v.SourceText).Distinct().Count() == 1 ? First.SourceText : L.T("Stock + mods");
    public bool IsOpen { get; set { field = value; Raise(); Raise(nameof(Glyph)); } }
    public string Glyph => IsOpen ? "▾" : "▸";
    public ICommand Toggle => new Command(() => IsOpen = !IsOpen);
    public bool HasPicked => Variants.Any(v => v.IsPicked);
}

public sealed class ContentViewModel : Observable
{
    readonly Func<GameInstall?> _game;
    readonly LauncherSettings _settings;
    ContentReader? _reader;
    /// <summary>The reader of the last load (null until cars and stages loaded).</summary>
    public ContentReader? Reader => _reader;
    List<ContentCard> _cars = [], _stages = [];
    CancellationTokenSource? _imagesCts;
    Task _imagesTask = Task.CompletedTask;

    /// <summary>The cards on screen in the library (cars or stages, filtered).</summary>
    public ObservableCollection<ContentCard> Items { get; } = [];
    public IReadOnlyList<ContentCard> AllCars => _cars;
    /// <summary>A surface row key (Tarmac, Gravel…) as the game names it in the launcher's language.</summary>
    public string SurfaceName(string key) => _surfaceNames.GetValueOrDefault(key) ?? key;
    IReadOnlyDictionary<string, string> _surfaceNames = new Dictionary<string, string>();
    public IReadOnlyList<ContentCard> AllStages => _stages;
    public ObservableCollection<ContentCard> RecentStages { get; } = [];

    // Home only offers what is in the game right now: cars and stages of turned-off mods are left out.
    public IReadOnlyList<ContentCard> DriveCars => _cars.Where(c => c.Source.Enabled).ToList();
    public IReadOnlyList<StageGroup> DriveStageGroups { get; private set; } = [];
    /// <summary>Library, stages view: the filtered stages under their main stage.</summary>
    public ObservableCollection<StageGroup> LibraryStageGroups { get; } = [];
    public ObservableCollection<CardGroup> LibraryCarGroups { get; } = [];

    static List<StageGroup> GroupStages(IEnumerable<ContentCard> stages) =>
        stages.GroupBy(s => s.Group).Select(g => new StageGroup { Name = g.Key, Variants = g.ToList() }).ToList();

    void RebuildDriveGroups()
    {
        DriveStageGroups = GroupStages(_stages.Where(s => s.Source.Enabled));
        foreach (var g in DriveStageGroups) g.IsOpen = g.HasPicked; // open on the stage that is picked
        Raise(nameof(DriveStageGroups)); Raise(nameof(DriveCars));
    }

    /// <summary>Raised on the UI thread when a load finished (cards may now be counted per mod).</summary>
    public event Action? Loaded;
    /// <summary>Raised on the UI thread with the game's events after cars and stages loaded.</summary>
    public event Action<ChallengeCatalog>? ChallengesLoaded;
    /// <summary>The game's rally weekend presets and time attack defaults (Rally page).</summary>
    public event Action<RallyCatalog>? RalliesLoaded;
    /// <summary>Raised on the UI thread with the game's setup labels after the events.</summary>
    public event Action<SetupLabels>? SetupLabelsLoaded;
    /// <summary>Raised on the UI thread with the game's race options (weather, race settings, driving aids).</summary>
    public event Action<List<GameOptionDef>>? OptionsLoaded;
    /// <summary>Raised on the UI thread with what the game builds its weather forecast from.</summary>
    public event Action<WeatherForecastData>? ForecastLoaded;

    /// <summary>A menu image as a PNG file (the content cache's copy); null when it can't be read now. Off the UI thread.</summary>
    public string? PngOf(ContentImage img)
    {
        try { return _reader?.GetPng(img, out _); } catch { return null; }
    }

    /// <summary>Any menu image (e.g. an event tile), decoded to a width; null when it can't be read now.</summary>
    public async Task<Bitmap?> LoadImageAsync(ContentImage img, int width)
    {
        if (_reader is not { } r) return null;
        return await Task.Run(() =>
        {
            try
            {
                var (slot, version) = r.CacheKey(img);
                return Thumb(slot, version, width, () => r.GetPng(img, out _));
            }
            catch { return null; }
        });
    }

    /// <summary>
    /// A picture at the width it is shown, from the cache of small copies (<see cref="ContentPaths.ThumbCache"/>):
    /// decoding the game's full-size pictures (stage backdrops are 7680 px wide) is what made them slow to show. Made
    /// from <paramref name="source"/> (a PNG or the user's picture) the first time, and again when the picture's
    /// version changes; the slot's earlier copy is deleted then. Call off the UI thread.
    /// </summary>
    static Bitmap? Thumb(string slot, string version, int width, Func<string?> source)
    {
        var dir = ContentPaths.ThumbCache(width);
        var file = Path.Combine(dir, slot + "_" + version + ".png");
        if (File.Exists(file))
            try { using var cached = File.OpenRead(file); return new Bitmap(cached); } catch { /* made again below */ }
        if (source() is not { } src) return null;
        Bitmap bmp;
        using (var fs = File.OpenRead(src)) bmp = Bitmap.DecodeToWidth(fs, width);
        try
        {
            Directory.CreateDirectory(dir);
            var tmp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            bmp.Save(tmp);
            File.Move(tmp, file, overwrite: true);
            ImageCacheFiles.DropOlder(dir, slot, file);
        }
        catch { /* shown anyway, cached next time */ }
        return bmp;
    }

    /// <summary><see cref="Thumb"/> for a picture file of the user's (its slot: the path; its version: size and time).</summary>
    static Bitmap? FileThumb(string path, int width)
    {
        var fi = new FileInfo(path);
        if (!fi.Exists) return null;
        return Thumb(ImageCacheFiles.Hash("file|" + fi.FullName.ToLowerInvariant()), ImageCacheFiles.Hash($"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}"), width, () => path);
    }

    /// <summary><see cref="Thumb"/> for a card's picture: the user's when set, else the game's.</summary>
    static Bitmap? CardThumb(ContentReader r, ContentCard card, int width)
    {
        if (card.CustomPath is { } custom) return FileThumb(custom, width);
        if (card.Image is not { } img) return null;
        var (slot, version) = r.CacheKey(img);
        return Thumb(slot, version, width, () => r.GetPng(img, out _));
    }

    public string Status { get; set { field = value; Raise(); } } = "Not loaded yet.";
    public bool Loading { get; set { field = value; Raise(); Raise(nameof(NotLoading)); } }
    public bool NotLoading => !Loading;
    public bool NeedsSetup { get; set { field = value; Raise(); Raise(nameof(SetupPromptVisible)); } }

    // --- the prompt over the whole window while the game can't be read (first launch, or after an update) ---
    bool _setupPromptClosed; // "Later" or "Go to mappings": not again until the launcher starts again
    public bool SetupPromptVisible => NeedsSetup && !_setupPromptClosed && !MakingMappings && !NoticeVisible;
    public string SetupPromptText => OodleMissing
        ? L.T("To show cars and stages and handle mods, the launcher reads the game's files. It needs two things for that: " +
              "the Oodle runtime the files are compressed with, and the mappings of this game build. Download Oodle first, " +
              "then make the mappings in Settings: ACR starts briefly (about a minute) and closes again.")
        : L.T("To show cars and stages and handle mods, the launcher reads the game's files, and for that it needs the " +
              "mappings of this game build. Make them in Settings: ACR starts briefly (about a minute) and closes again.");
    public void CloseSetupPrompt() { _setupPromptClosed = true; Raise(nameof(SetupPromptVisible)); }
    public ICommand SetupPromptLaterCommand => new Command(CloseSetupPrompt);

    public string UsmapSetting { get; set { field = value; Raise(); } }
    public string OodleSetting { get; set { field = value; Raise(); } }

    public string Search { get; set { field = value; Raise(); ApplyFilter(); } } = "";

    // Cars | Stages
    public bool ShowCars { get; private set; } = true;
    public bool CarsOn { get => ShowCars; set { if (value) SetKind(true); else Raise(); } }
    public bool StagesOn { get => !ShowCars; set { if (value) SetKind(false); else Raise(); } }
    public void SetKind(bool cars)
    {
        ShowCars = cars;
        Raise(nameof(CarsOn)); Raise(nameof(StagesOn)); Raise(nameof(KindTitle)); Raise(nameof(SearchHint));
        ApplyFilter();
    }
    public string KindTitle => ShowCars ? "Cars" : "Stages";
    public string SearchHint => ShowCars ? L.T("Search cars") : L.T("Search stages");
    public string CountText => L.F("{0} shown", Items.Count);

    // cars: one list | by brand | by class (saved)
    string _carGroups = "";
    public bool GroupNone { get => _carGroups == ""; set => SetCarGroups("", value); }
    public bool GroupBrand { get => _carGroups == "Brand"; set => SetCarGroups("Brand", value); }
    public bool GroupClass { get => _carGroups == "Class"; set => SetCarGroups("Class", value); }
    void SetCarGroups(string g, bool on)
    {
        if (on && g != _carGroups)
        {
            _carGroups = g;
            _settings.LibraryCarGroups = g == "" ? null : g;
            try { _settings.Save(); } catch { }
        }
        Raise(nameof(GroupNone)); Raise(nameof(GroupBrand)); Raise(nameof(GroupClass));
        ApplyFilter();
    }
    /// <summary>Cars shown as one list (no grouping) / under brand or class headings.</summary>
    public bool CarsFlat => ShowCars && _carGroups == "";
    public bool CarsGrouped => ShowCars && _carGroups != "";

    /// <summary>Modded cars or stages of disabled mods: not shown (they aren't in the game right now), only counted.</summary>
    public string DisabledText
    {
        get
        {
            var n = (ShowCars ? _cars : _stages).Count(c => c.IsMod && !c.Source.Enabled);
            return n == 0 ? "" : ShowCars
                ? L.N(n, "You have {0} modded car disabled", "You have {0} modded cars disabled")
                : L.N(n, "You have {0} modded stage disabled", "You have {0} modded stages disabled");
        }
    }
    public bool HasDisabled => DisabledText != "";

    // All | Stock | Mods
    string _source = "All";
    public bool SrcAll { get => _source == "All"; set => SetSource("All", value); }
    public bool SrcStock { get => _source == "Stock"; set => SetSource("Stock", value); }
    public bool SrcMods { get => _source == "Mods"; set => SetSource("Mods", value); }
    void SetSource(string s, bool on)
    {
        if (on) _source = s;
        Raise(nameof(SrcAll)); Raise(nameof(SrcStock)); Raise(nameof(SrcMods));
        ApplyFilter();
    }

    // Home picks
    public ContentCard? HomeCar { get; private set { field = value; Raise(); Raise(nameof(HasHomeStage)); } }
    public ContentCard? HomeStage { get; private set { field = value; Raise(); Raise(nameof(HasHomeStage)); Raise(nameof(NoHomeStage)); } }
    public bool HasHomeStage => HomeStage != null;
    public bool NoHomeStage => HomeStage == null;
    public Bitmap? HomeBackdrop { get; private set { field = value; Raise(); } }
    public Bitmap? HomeCarImage { get; private set { field = value; Raise(); } }

    public ContentViewModel(Func<GameInstall?> game, LauncherSettings settings)
    {
        _game = game;
        _settings = settings;
        UsmapSetting = settings.Usmap ?? "";
        OodleSetting = settings.OodleDll ?? "";
        MappingsToolSetting = settings.MappingsTool ?? "";
        _carGroups = settings.LibraryCarGroups is "Brand" or "Class" ? settings.LibraryCarGroups : "";
    }

    // --- make mappings with acr-mappings ---
    public string MappingsToolSetting { get; set { field = value; Raise(); Raise(nameof(ToolFoundText)); } } = "";
    public string ToolFoundText
    {
        get
        {
            var probe = new LauncherSettings { MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null };
            return MappingsMaker.FindTool(probe) is { } f ? L.F("Using {0}", f) : L.T("acr-mappings.exe not found: set its path above.");
        }
    }
    public bool AllowBuildMismatch { get; set { field = value; Raise(); } } = true; // safe: the made file is still checked on the stock tables
    public bool AutoMake
    {
        get => _settings.AutoMakeMappings;
        set { _settings.AutoMakeMappings = value; try { _settings.Save(); } catch { } Raise(); }
    }
    public bool ConfirmMake { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); } }
    public bool MakingMappings { get; set { field = value; Raise(); Raise(nameof(ShowMakeButton)); Raise(nameof(SetupPromptVisible)); } }
    public bool ShowMakeButton => !ConfirmMake && !MakingMappings;
    public string MakeLog { get; set { field = value; Raise(); } } = "";
    CancellationTokenSource? _makeCts;

    public void AskMake() => ConfirmMake = true;
    public void CancelMake() { ConfirmMake = false; _makeCts?.Cancel(); }
    public ICommand AskMakeCommand => new Command(AskMake);
    public ICommand CancelMakeCommand => new Command(CancelMake);
    public ICommand MakeCommand => new Command(() => _ = MakeMappingsAsync());

    // --- automatic make after a game update ---
    /// <summary>The last load found no mappings for the build (Oodle was fine).</summary>
    public bool MappingsMissing { get; private set { field = value; Raise(); } }
    string? _loadedBuild;
    CancellationTokenSource? _autoCts;

    // One banner over every page: an offer, a countdown, progress, or the result.
    public bool NoticeVisible { get; private set { field = value; Raise(); Raise(nameof(SetupPromptVisible)); } }
    public string NoticeTitle { get; private set { field = value; Raise(); } } = "";
    public string NoticeText { get; private set { field = value; Raise(); } } = "";
    public bool NoticeOffer { get; private set { field = value; Raise(); } }   // Make now / Not now
    public bool NoticeBusy { get; private set { field = value; Raise(); } }    // progress bar
    public bool NoticeDone { get; private set { field = value; Raise(); } }    // Dismiss
    void Notice(string title, string text, bool offer = false, bool busy = false, bool done = false)
    {
        NoticeTitle = title; NoticeText = text; NoticeOffer = offer; NoticeBusy = busy; NoticeDone = done; NoticeVisible = true;
    }
    public ICommand MakeNowCommand => new Command(() =>
    {
        if (_autoCts != null) { _autoCts.Cancel(); _makeNow = true; } // ends the countdown and goes ahead
        else _ = AutoMakeAsync(countdown: false);
    });
    public ICommand NotNowCommand => new Command(() =>
    {
        _autoCts?.Cancel(); _makeNow = false;
        MarkTried(); // not again for this build; Settings → Make mappings still works
        NoticeVisible = false;
    });
    public ICommand DismissCommand => new Command(() => NoticeVisible = false);
    bool _makeNow;

    void MarkTried()
    {
        if (_game()?.BuildId is { } b) { _settings.AutoMappingsTriedBuild = b; try { _settings.Save(); } catch { } }
    }

    bool ToolFound => MappingsMaker.FindTool(_settings) != null;

    /// <summary>
    /// Called when ACR has just closed. After an update the build changes, so the content is read again; if no
    /// mappings fit the new build, they are made after a short countdown the user can stop.
    /// </summary>
    public async Task OnGameClosedAsync()
    {
        var game = _game();
        if (game == null || MakingMappings || _autoCts != null) return;
        if (game.BuildId != _loadedBuild || NeedsSetup) await LoadAsync();
        if (MappingsMaker.ShouldAutoMake(_settings, game.BuildId, mappingsFit: !MappingsMissing, ToolFound))
            await AutoMakeAsync(countdown: true);
    }

    /// <summary>At start: if mappings are missing for this build, offer to make them (no countdown: ACR isn't
    /// something to start unasked when the launcher opens).</summary>
    void OfferAfterLoad()
    {
        var game = _game();
        if (!MappingsMissing || game == null || MakingMappings || _autoCts != null || GameProcess.IsRunning()) return;
        if (SetupPromptVisible) return; // the prompt over the window already asks
        if (!_settings.AutoMakeMappings || _settings.AutoMappingsTriedBuild == game.BuildId) return; // asked once per build
        if (!ToolFound) return; // Settings explains what is needed
        Notice(L.T("No mappings for this game build"), L.F("ACR build {0} has no mappings yet, so cars and stages can't be read. " +
               "Make them now? ACR starts briefly (about a minute) and closes again.", game.BuildId), offer: true);
    }

    async Task AutoMakeAsync(bool countdown)
    {
        var build = _game()?.BuildId;
        if (countdown)
        {
            _autoCts = new CancellationTokenSource();
            _makeNow = true;
            try
            {
                for (var s = 20; s > 0; s--)
                {
                    Notice(L.T("ACR was updated"), L.F("No mappings fit build {0} yet. Making them in {1} s: ACR starts briefly " +
                           "(about a minute) and closes again. Don't start a game meanwhile.", build, s), offer: true);
                    await Task.Delay(1000, _autoCts.Token);
                }
            }
            catch (OperationCanceledException) { }
            finally { _autoCts = null; }
            if (!_makeNow) return; // "Not now"
        }
        MarkTried(); // once per build, whatever the outcome
        // After an update the tool's signatures are usually for the previous build: try anyway, the result is checked.
        await MakeMappingsAsync(allowMismatch: true);
    }

    public async Task MakeMappingsAsync(bool? allowMismatch = null)
    {
        ConfirmMake = false;
        var game = _game();
        if (game == null || MakingMappings) return;
        _settings.MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null;
        var tool = MappingsMaker.FindTool(_settings);
        if (tool == null) { MakeLog = L.T("acr-mappings.exe not found: set its path above."); return; }
        MarkTried(); // saves the settings too; no automatic retry for this build after this
        try { _settings.Save(); } catch { /* the path is still used for this run */ }

        MakingMappings = true;
        _makeCts = new CancellationTokenSource();
        MappingsMaker.Result? r = null;
        Notice(L.T("Making mappings"), L.T("Starting…"), busy: true);
        try
        {
            await ReleaseFilesAsync(); // reopened by the reload below
            r = await MappingsMaker.MakeAsync(game, _settings, tool,
                m => Dispatcher.UIThread.Post(() => { MakeLog = m; if (NoticeBusy) NoticeText = m; }), force: true,
                allowBuildMismatch: allowMismatch ?? AllowBuildMismatch, ct: _makeCts.Token);
            MakeLog = r.Message;
            UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
        }
        // the notice must not keep its progress bar, and the content must come back, whatever went wrong
        catch (OperationCanceledException) { MakeLog = L.T("Stopped."); }
        catch (Exception ex) { MakeLog = L.F("Error: {0}", ex.Message); r = null; }
        finally { MakingMappings = false; }
        Notice(r?.Ok == true ? L.T("Mappings ready") : L.T("Mappings not made"), r?.Message ?? MakeLog, done: true);
        await LoadAsync();
    }

    /// <summary>"Find again": forget the saved paths and search this PC again.</summary>
    public void FindAgain()
    {
        _settings.Usmap = null;
        _settings.OodleDll = null;
        _ = LoadAsync();
    }

    // --- Oodle download: only on the player's click ---
    /// <summary>The last load found no Oodle runtime on this PC (not even in another game's folder).</summary>
    public bool OodleMissing { get; private set { field = value; Raise(); Raise(nameof(ShowOodleDownload)); Raise(nameof(SetupPromptText)); } }
    public bool DownloadingOodle { get; private set { field = value; Raise(); Raise(nameof(ShowOodleDownload)); } }
    public bool ShowOodleDownload => OodleMissing && !DownloadingOodle;
    public string OodleLog { get; private set { field = value; Raise(); } } = "";
    public ICommand DownloadOodleCommand => new Command(() => _ = DownloadOodleAsync());

    public async Task DownloadOodleAsync()
    {
        if (DownloadingOodle) return;
        DownloadingOodle = true;
        OodleLog = Status = L.T("Downloading Oodle from the OodleUE project on GitHub…");
        try
        {
            var (ok, message) = await ToolsLocator.DownloadOodleAsync(_settings);
            OodleLog = Status = message;
            if (!ok) return;
            OodleSetting = _settings.OodleDll ?? "";
            OodleMissing = false;
        }
        finally { DownloadingOodle = false; }
        await LoadAsync();
    }

    public void SaveSetup()
    {
        _settings.Usmap = string.IsNullOrWhiteSpace(UsmapSetting) ? null : UsmapSetting.Trim().Trim('"');
        _settings.OodleDll = string.IsNullOrWhiteSpace(OodleSetting) ? null : OodleSetting.Trim().Trim('"');
        try { _settings.Save(); } catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); return; }
        _ = LoadAsync();
    }

    static bool _cacheTidied;

    /// <summary>Reads stock + every mod (enabled or not). Safe to call again after mods change.</summary>
    public async Task LoadAsync()
    {
        if (Loading) return;
        var game = _game();
        if (game == null) { Status = L.T("Game not found."); return; }
        Loading = true;
        if (!_cacheTidied) { _cacheTidied = true; _ = Task.Run(() => ImageCacheFiles.Tidy(ContentPaths.ImageCache)); }
        var done = _loadDone = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            await ReleaseCoreAsync();
            void Report(string m) => Dispatcher.UIThread.Post(() => Status = m);

            // Use the saved mappings + Oodle if they still read this build; otherwise find them on this PC.
            var usmap = ContentReader.ResolveUsmap(_settings.Usmap, game.BuildId);
            var oodle = _settings.OodleDll;
            ContentReader? reader = null;
            if (usmap != null && oodle != null && File.Exists(oodle))
            {
                var r = new ContentReader(game, usmap, oodle, ContentPaths.ImageCache);
                if ((await Task.Run(r.CheckStock)).ok) reader = r;
                else { r.Dispose(); Report(L.T("Saved mappings do not read this build (game updated?); searching…")); }
            }
            if (reader == null)
            {
                var found = await Task.Run(() => ToolsLocator.Discover(game, _settings, Report, ignoreSettings: usmap != null));
                UsmapSetting = _settings.Usmap ?? ""; OodleSetting = _settings.OodleDll ?? "";
                if (!found.Ok)
                {
                    NeedsSetup = true;
                    MappingsMissing = found.Oodle != null; // Oodle is there: only the build's mappings are missing
                    OodleMissing = found.Oodle == null;
                    _loadedBuild = game.BuildId;
                    Status = found.Log.LastOrDefault() ?? L.T("Mappings / Oodle not found.");
                    Dispatcher.UIThread.Post(OfferAfterLoad);
                    return;
                }
                reader = new ContentReader(game, found.Usmap!, found.Oodle!, ContentPaths.ImageCache);
            }
            NeedsSetup = false;
            MappingsMissing = false;
            OodleMissing = false;
            _loadedBuild = game.BuildId;
            _reader = reader;
            StartupLog.Mark("mappings checked");
            var mods = ModScanner.ScanAll(game);
            var cat = await Task.Run(() => reader.Read(mods, Report));
            StartupLog.Mark("cars and stages read");
            _surfaceNames = new Dictionary<string, string>(cat.SurfaceNames, StringComparer.OrdinalIgnoreCase);

            _cars = cat.Cars.Select(c => Card(true, c.Row, c.Name,
                $"{(c.ManufacturerName != "" ? c.ManufacturerName : c.Manufacturer)} · {(c.ClassName != "" ? c.ClassName : c.Class)}{(c.Year is { } y ? $" · {y}" : "")}", "", c.Row, c.Source,
                c.Images.FirstOrDefault(i => i.Kind == "Car") ?? c.Images.FirstOrDefault(), car: c)).ToList();
            _stages = cat.Stages.Select(s => Card(false, s.Row, s.StageName,
                $"{s.TrackName}{(s.LengthKm is { } k ? $" · {k:0.0} km" : "")}{(s.SurfaceText != "" ? " · " + s.SurfaceText : "")}",
                $"{(s.LengthKm is { } k2 ? $"{k2:0.0} km" : "")}{(s.SurfaceText != "" ? " · " + s.SurfaceText : "")}".TrimStart(' ', '·'),
                s.Row, s.Source,
                s.Images.FirstOrDefault(i => i.Kind == "Variant") ?? s.Images.FirstOrDefault(i => i.Kind == "Lobby"),
                s.TrackName, s.TrackRow, s.Surface, stage: s)).ToList();
            Raise(nameof(AllCars)); Raise(nameof(AllStages));
            RestoreHome();
            RebuildDriveGroups();
            ApplyFilter();

            var notes = cat.RowConflicts.Select(kv => L.F("{0} added by {1}", kv.Key, string.Join(L.T(" and "), kv.Value)))
                .Concat(cat.Problems).ToList();
            Status = L.F("{0} cars ({1} from mods), {2} stages ({3} from mods).", _cars.Count, _cars.Count(c => c.IsMod), _stages.Count, _stages.Count(c => c.IsMod)) +
                     (notes.Count > 0 ? "  ! " + string.Join("; ", notes) : "");
            Loaded?.Invoke();
            StartupLog.Mark("cars and stages shown");

            // The pictures, Home's first (from the small copies once cached: no wait for the reads below, which share
            // the reader's lock with a picture decoded the first time).
            var order = new[] { HomeStage, HomeCar }.OfType<ContentCard>()
                .Concat(_cars).Concat(_stages).Distinct().ToList();
            _imagesCts = new CancellationTokenSource();
            _imagesTask = LoadImagesAsync(reader, order, _imagesCts.Token);

            // The game's events (challenges + medal targets) come from the same stock containers.
            try { ChallengesLoaded?.Invoke(await Task.Run(reader.ReadChallenges)); }
            catch (Exception ex) { Status += "  ! " + L.F("events: {0}", ex.Message); }
            try { RalliesLoaded?.Invoke(await Task.Run(reader.ReadRallies)); }
            catch (Exception ex) { Status += "  ! " + L.F("rallies: {0}", ex.Message); }
            // Setup names, units and help text (DA_CarSetupDefinition).
            try { SetupLabelsLoaded?.Invoke(await Task.Run(() => reader.ReadSetupLabels(mods))); }
            catch (Exception ex) { Status += "  ! " + L.F("setup labels: {0}", ex.Message); }
            // Race options for Home's pop-ups (DA_*Option assets).
            try { OptionsLoaded?.Invoke(await Task.Run(() => reader.ReadGameOptions())); }
            catch (Exception ex) { Status += "  ! " + L.F("race options: {0}", ex.Message); }
            // Weather icons, forecast slots and temperature ranges for Home's weather tile.
            try { if (await Task.Run(() => reader.ReadWeatherForecast()) is { } fc) ForecastLoaded?.Invoke(fc); }
            catch (Exception ex) { Status += "  ! " + L.F("weather forecast: {0}", ex.Message); }

        }
        catch (Exception ex) { Status = L.F("Could not read content: {0}", ex.Message); }
        finally
        {
            Loading = false; done.TrySetResult();
            StartupLog.Mark("content read");
            StartupLog.Save();
        }
    }

    ContentCard Card(bool isCar, string row, string title, string sub, string meta, string details, ContentSource src,
        ContentImage? img, string group = "", string trackRow = "", string surface = "", StageEntry? stage = null, CarEntry? car = null)
    {
        ContentCard? card = null;
        card = new ContentCard
        {
            IsCar = isCar, Row = row, Title = title, Subtitle = sub, Meta = meta, Details = details, Source = src, Image = img,
            Group = group, TrackRow = trackRow, Surface = surface, Stage = stage, Car = car,
            Pick = new Command(() => Pick(card!)),
        };
        return card;
    }

    async Task LoadImagesAsync(ContentReader reader, List<ContentCard> cards, CancellationToken ct)
    {
        foreach (var card in cards)
        {
            if (ct.IsCancellationRequested) return;
            card.CustomPath = CustomImageFor(card);
            if (card.Image == null && card.CustomPath == null) continue;
            var bmp = await Task.Run(() => CardThumb(reader, card, 360), ct)
                .ContinueWith(t => t.IsCompletedSuccessfully ? t.Result : null);
            if (ct.IsCancellationRequested) return;
            card.Bitmap = bmp;
            if (card == HomeStage || card == HomeCar) await LoadHomeImageAsync(card);
        }
    }

    /// <summary>Home shows the stage's loading picture (tile and blurred backdrop) and the car larger than the cards.</summary>
    async Task LoadHomeImageAsync(ContentCard card)
    {
        if (!card.IsCar && card.Stage?.Images.FirstOrDefault(i => i.Kind == "Loading") is { } loading)
        {
            var big = await LoadImageAsync(loading, 1920);
            if (big != null)
            {
                if (card == HomeStage) HomeBackdrop = big;
                return;
            }
        }
        if (_reader is not { } r) return;
        var bmp = await Task.Run(() => { try { return CardThumb(r, card, card.IsCar ? 1000 : 1920); } catch { return null; } });
        if (card.IsCar && card == HomeCar) HomeCarImage = bmp;
        if (!card.IsCar && card == HomeStage) HomeBackdrop = bmp;
    }

    /// <summary>The user's picture for a car card: its picked livery's picture when there is one, else (modded cars
    /// only) the car's own. Stock cars keep the game's picture; null when nothing is set or the copy is gone.</summary>
    public string? CustomImageFor(ContentCard card)
    {
        if (!card.IsCar) return null;
        if (_settings.CarLiveries.TryGetValue(card.Row, out var livery)
            && _settings.CarImages.TryGetValue(CustomImages.LiveryKey(card.Key, livery), out var lp) && File.Exists(lp))
            return lp;
        return card.IsMod && _settings.CarImages.TryGetValue(CustomImages.CarKey(card.Key), out var cp) && File.Exists(cp) ? cp : null;
    }

    /// <summary>Stores (or with null, removes) the user's picture for a key and shows it again where it is used.
    /// Returns an error, or null when it worked.</summary>
    public async Task<string?> SetCustomImageAsync(string key, string? source, ContentCard card)
    {
        try
        {
            if (source != null)
            {
                // Must decode here, or the card would silently keep the game's picture.
                await Task.Run(() => { using var fs = File.OpenRead(source); using var _ = Bitmap.DecodeToWidth(fs, 64); });
                _settings.CarImages[key] = CustomImages.Store(CustomImages.DefaultDir, source, key);
            }
            else if (_settings.CarImages.Remove(key, out var old)) CustomImages.Remove(CustomImages.DefaultDir, old);
            _settings.Save();
        }
        catch (Exception ex) { return source == null ? ex.Message : L.F("{0} can't be used: {1}", Path.GetFileName(source), ex.Message); }
        await RefreshCardImageAsync(card);
        return null;
    }

    /// <summary>Decodes a card's picture again (its livery or picture override changed).</summary>
    public async Task RefreshCardImageAsync(ContentCard card)
    {
        card.CustomPath = CustomImageFor(card);
        Bitmap? bmp = null;
        if (_reader is { } r) bmp = await Task.Run(() => { try { return CardThumb(r, card, 360); } catch { return null; } });
        else if (card.CustomPath is { } custom) bmp = await LoadFileAsync(custom, 360);
        card.Bitmap = bmp;
        if (card == HomeCar) { HomeCarImage = null; await LoadHomeImageAsync(card); }
    }

    /// <summary>Any picture file decoded to a width (livery pictures the user picked); null when it can't be read.</summary>
    public static Task<Bitmap?> LoadFileAsync(string path, int width) => Task.Run(() =>
    {
        try { return FileThumb(path, width); }
        catch { return null; }
    });

    /// <summary>Shows a problem in the notice bar.</summary>
    public void ShowProblem(string title, string text) => Notice(title, text, done: true);

    /// <summary>Puts a car or stage on Home (and remembers it).</summary>
    public void Pick(ContentCard card)
    {
        if (card.IsCar)
        {
            if (HomeCar != null) HomeCar.IsPicked = false;
            HomeCar = card; HomeCarImage = null;
            _settings.HomeCar = card.Key;
        }
        else
        {
            if (HomeStage != null) HomeStage.IsPicked = false;
            HomeStage = card; HomeBackdrop = null;
            _settings.HomeStage = card.Key;
            _settings.RecentStages.RemoveAll(k => k == card.Key);
            _settings.RecentStages.Insert(0, card.Key);
            if (_settings.RecentStages.Count > 6) _settings.RecentStages.RemoveRange(6, _settings.RecentStages.Count - 6);
            FillRecents();
        }
        card.IsPicked = true;
        try { _settings.Save(); } catch { /* not worth interrupting a pick */ }
        _ = LoadHomeImageAsync(card);
    }

    void RestoreHome()
    {
        // A pick from a mod that is turned off now falls back to stock: Home only shows what the game has.
        HomeCar = _cars.FirstOrDefault(c => c.Key == _settings.HomeCar && c.Source.Enabled)
                  ?? _cars.FirstOrDefault(c => c.Source.IsStock && c.Image != null) ?? _cars.FirstOrDefault(c => c.Source.Enabled);
        HomeStage = _stages.FirstOrDefault(c => c.Key == _settings.HomeStage && c.Source.Enabled)
                    ?? _stages.FirstOrDefault(c => c.Source.IsStock && c.Image?.Kind == "Variant") ?? _stages.FirstOrDefault(c => c.Source.Enabled);
        HomeBackdrop = null; HomeCarImage = null;
        if (HomeCar != null) HomeCar.IsPicked = true;
        if (HomeStage != null) HomeStage.IsPicked = true;
        FillRecents();
    }

    void FillRecents()
    {
        RecentStages.Clear();
        var keys = _settings.RecentStages.ToList();
        if (HomeStage != null && !keys.Contains(HomeStage.Key)) keys.Insert(0, HomeStage.Key);
        foreach (var k in keys)
            if (_stages.FirstOrDefault(s => s.Key == k && s.Source.Enabled) is { } s) RecentStages.Add(s);
        // Fill up with stock stages so the row is never empty on a first start.
        foreach (var s in _stages.Where(s => s.Source.IsStock && s.Image?.Kind == "Variant"))
        {
            if (RecentStages.Count >= 6) break;
            if (!RecentStages.Contains(s)) RecentStages.Add(s);
        }
    }

    /// <summary>What a set of mods adds to the menus (for the mod inspector).</summary>
    public (int cars, int stages, Bitmap? image) AddedBy(IEnumerable<string> modIds)
    {
        var ids = modIds.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool Of(ContentCard c) => c.Source.ModId != null && ids.Contains(c.Source.ModId);
        var img = _stages.Where(Of).Concat(_cars.Where(Of)).Select(c => c.Bitmap).FirstOrDefault(b => b != null);
        return (_cars.Count(Of), _stages.Count(Of), img);
    }

    /// <summary>
    /// Closes every container the reader holds open. Must run before mod files are moved: Windows will not
    /// move a file that is open.
    /// </summary>
    public async Task ReleaseFilesAsync()
    {
        // a load in progress keeps using its reader: let it finish first, or its reading fails half way and
        // the containers it opens after this are never closed
        if (Loading && _loadDone is { } loading) await loading.Task;
        await ReleaseCoreAsync();
    }

    TaskCompletionSource? _loadDone;

    async Task ReleaseCoreAsync()
    {
        _imagesCts?.Cancel();
        try { await _imagesTask; } catch { /* cancelled */ }
        _reader?.Dispose();
        _reader = null;
    }

    /// <summary>Brand logos by brand name, loaded once (null: the game has none, or it didn't decode).</summary>
    readonly Dictionary<string, Bitmap?> _brandLogos = new(StringComparer.OrdinalIgnoreCase);

    async Task LoadBrandLogoAsync(CardGroup group)
    {
        if (_brandLogos.TryGetValue(group.Name, out var have))
        {
            group.Logo = have;
            if (have == null) group.VectorLogo = BrandLogos.Find(group.Name) ?? BrandLogos.Find(group.Cards.FirstOrDefault()?.Car?.Manufacturer ?? "");
            return;
        }
        // stock cars first: their logo is read from the game's own containers
        foreach (var img in group.Cards.OrderBy(c => c.IsMod).Select(c => c.Car?.BrandLogo).OfType<ContentImage>().DistinctBy(i => i.AssetPath))
        {
            if (await LoadImageAsync(img, 96) is not { } bmp) continue;
            _brandLogos[group.Name] = group.Logo = bmp;
            return;
        }
        _brandLogos[group.Name] = null;
        var car = group.Cards.FirstOrDefault()?.Car;
        group.VectorLogo = BrandLogos.Find(group.Name) ?? (car != null ? BrandLogos.Find(car.Manufacturer) : null);
    }

    void ApplyFilter()
    {
        bool Keep(ContentCard c) =>
            c.Source.Enabled &&
            (_source == "All" || (_source == "Mods") == c.IsMod) &&
            (Search.Length == 0 || c.SearchText.Contains(Search, StringComparison.OrdinalIgnoreCase));
        Items.Clear();
        foreach (var c in (ShowCars ? _cars : _stages).Where(Keep)) Items.Add(c);
        LibraryStageGroups.Clear();
        if (!ShowCars) foreach (var g in GroupStages(Items)) LibraryStageGroups.Add(g);
        LibraryCarGroups.Clear();
        if (ShowCars && _carGroups == "Brand")
            foreach (var g in Items.GroupBy(c => c.Car?.ManufacturerName is { Length: > 0 } b ? b : c.Car?.Manufacturer ?? "")
                         .OrderBy(g => g.Key, StringComparer.CurrentCultureIgnoreCase))
            {
                var group = new CardGroup { Name = g.Key == "" ? L.T("Other") : g.Key, Cards = g.OrderBy(c => c.Title).ToList() };
                LibraryCarGroups.Add(group);
                _ = LoadBrandLogoAsync(group);
            }
        else if (ShowCars && _carGroups == "Class")
            // the game's class order (DT_CarsClasses); a mod's own classes after, by name
            foreach (var g in Items.GroupBy(c => c.Car?.ClassName is { Length: > 0 } n ? n : c.Car?.Class ?? "")
                         .OrderBy(g => g.Min(c => c.Car?.ClassOrder ?? int.MaxValue)).ThenBy(g => g.Key))
                LibraryCarGroups.Add(new CardGroup { Name = g.Key == "" ? L.T("Other") : g.Key, Cards = g.OrderBy(c => c.Title).ToList() });
        Raise(nameof(CountText)); Raise(nameof(DisabledText)); Raise(nameof(HasDisabled));
        Raise(nameof(CarsFlat)); Raise(nameof(CarsGrouped));
    }
}
