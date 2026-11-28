using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;

namespace AcrLauncher.App;

/// <summary>A main stage on the location picker: its loading picture and its variants.</summary>
public sealed class TrackTile : Observable
{
    public required string TrackRow { get; init; }
    public required string Name { get; init; }
    public required string LocationName { get; init; }
    public required string CountryName { get; init; }
    public required IReadOnlyList<ContentCard> Variants { get; init; }
    public required ICommand Open { get; init; }
    public ContentImage? LoadingImage => Variants.Select(v => v.Stage?.Images.FirstOrDefault(i => i.Kind == "Loading")).FirstOrDefault(i => i != null);
    public ContentImage? FlagImage => Variants.Select(v => v.Stage?.Images.FirstOrDefault(i => i.Kind == "Flag")).FirstOrDefault(i => i != null);
    public string CountText => L.N(Variants.Count, "{0} variant", "{0} variants");
    public string SourceText => Variants.Select(v => v.SourceText).Distinct().Count() == 1 ? Variants[0].SourceText : L.T("Stock + mods");
    public bool IsMod => Variants.Any(v => v.IsMod);
    public string Surface => string.Join(" / ", Variants.SelectMany(v => v.SurfaceText.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        .Distinct(StringComparer.OrdinalIgnoreCase));
    public Bitmap? Bitmap { get; set { field = value; Raise(); } }
    public Bitmap? Flag { get; set { field = value; Raise(); } }
    public bool IsPicked { get; set { field = value; Raise(); } }
    /// <summary>On the variant page: the main stage being looked at.</summary>
    public bool IsOpenTrack { get; set { field = value; Raise(); } }
}

/// <summary>A rally location on the location picker (DT_TracksLocations: Alsace, Greece…): its picture, logo and
/// main stages.</summary>
public sealed class LocationTile : Observable
{
    public required string LocationRow { get; init; }
    public required string Name { get; init; }
    public required string CountryName { get; init; }
    public required IReadOnlyList<TrackTile> Tracks { get; init; }
    public required ICommand Open { get; init; }
    IEnumerable<ContentCard> Variants => Tracks.SelectMany(t => t.Variants);
    /// <summary>The rally's own picture; a mod location without one shows its first main stage's loading picture.</summary>
    public ContentImage? Image => Variants.Select(v => v.Stage?.Images.FirstOrDefault(i => i.Kind == "Location")).FirstOrDefault(i => i != null)
                                  ?? Tracks.Select(t => t.LoadingImage).FirstOrDefault(i => i != null);
    public ContentImage? LogoImage => Variants.Select(v => v.Stage?.Images.FirstOrDefault(i => i.Kind == "LocationLogo")).FirstOrDefault(i => i != null);
    public ContentImage? FlagImage => Tracks.Select(t => t.FlagImage).FirstOrDefault(i => i != null);
    public string CountText
    {
        get
        {
            var v = Variants.Count();
            return $"{L.N(Tracks.Count, "{0} stage", "{0} stages")} · {L.N(v, "{0} variant", "{0} variants")}";
        }
    }
    public string StagesText => string.Join(" · ", Tracks.Select(t => t.Name));
    public string NameUpper => Name.ToUpperInvariant();
    public int StageCount => Tracks.Count;
    public int VariantCount => Variants.Count();
    StageEntry? First => Variants.Select(v => v.Stage).FirstOrDefault(st => st != null);
    /// <summary>The game's card text (DT_TracksLocations): description, average difficulty, surface shares.</summary>
    public string Description => First?.LocationDescription ?? "";
    public bool HasDescription => Description != "";
    public string Difficulty => First?.LocationDifficulty is { Length: > 0 } d ? d : "—";
    public string SurfaceShares => First?.LocationSurfaces is { Length: > 0 } s ? s : Surface;
    public string Surface => string.Join(" / ", Tracks.SelectMany(t => t.Surface.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        .Distinct(StringComparer.OrdinalIgnoreCase));
    public bool IsMod => Tracks.Any(t => t.IsMod);
    public Bitmap? Bitmap { get; set { field = value; Raise(); } }
    public Bitmap? Logo { get; set { field = value; Raise(); } }
    public Bitmap? Flag { get; set { field = value; Raise(); } }
    public bool IsPicked { get; set { field = value; Raise(); } }
}

/// <summary>One slot of the weather tile's forecast: its time of day, the game's temperature range for it and the
/// weather icon (none when the weather of that slot isn't known ahead: random start, or dynamic weather after the
/// first slot).</summary>
public sealed class ForecastSlot : Observable
{
    public required string Time { get; init; }
    public required string Temperature { get; init; }
    public string? WeatherType { get; init; }
    public bool Unknown => WeatherType == null;
    public Bitmap? Icon { get; set { field = value; Raise(); } }
}

/// <summary>A livery on a car card's menu: "Game's livery" (no choice) or one of DT_Liveries.</summary>
public sealed class LiveryItem : Observable
{
    public required string? Row { get; init; }
    public required string Name { get; init; }
    public ContentImage? Icon { get; init; }
    public required ICommand Pick { get; init; }
    public Bitmap? Bitmap { get; set { field = value; Raise(); } }
    public bool HasIcon => Icon != null;
    public bool IsPicked { get; set { field = value; Raise(); } }
    /// <summary>A livery that isn't stock (a mod's, or the player's own) can get a picture of the user's.</summary>
    public bool CanCustomize { get; init; }
    /// <summary>Key of its picture in settings (null for "Game's choice").</summary>
    public string? ImageKey { get; init; }
    public bool HasCustom { get; set { field = value; Raise(); } }
    internal CarTile? Tile { get; set; }
}

/// <summary>A car on the car picker, with its liveries.</summary>
public sealed class CarTile : Observable
{
    public required ContentCard Card { get; init; }
    public required IReadOnlyList<LiveryItem> Liveries { get; init; }
    public required ICommand Pick { get; init; }
    public string Title => Card.Title;
    public string Subtitle => Card.Subtitle;
    public Bitmap? Bitmap => Card.Bitmap;
    public bool IsPicked => Card.IsPicked;
    public string LiveryText { get; set { field = value; Raise(); } } = "";
    public bool HasLiveries => Liveries.Count > 1;
    /// <summary>Modded cars only: the user can swap the mod's picture for one of their own.</summary>
    public bool CanChangeImage => Card.IsMod;
    public bool HasCustomImage { get; set { field = value; Raise(); } }
    internal void RaiseCard() { Raise(nameof(Bitmap)); Raise(nameof(IsPicked)); }
}

public sealed class CarClassGroup
{
    public required string Name { get; init; }
    public required IReadOnlyList<CarTile> Cars { get; init; }
}

/// <summary>One value in an option's list: null keeps the game's own setting.</summary>
public sealed record OptionChoiceItem(string? Value, string Label)
{
    public override string ToString() => Label;
}

/// <summary>One of the game's race options on a Home pop-up.</summary>
public sealed class OptionRow : Observable
{
    readonly HomeViewModel _owner;
    public GameOptionDef Def { get; }
    public IReadOnlyList<OptionChoiceItem> Choices { get; }
    public string Label => Def.Label;
    public string Description => Def.Description;

    /// <summary>The game's default value, when known (game data, or read in game by the mod). Unknown: the row
    /// offers "Game setting" (leave the game's value alone) first.</summary>
    public string? Default { get; }

    public OptionRow(HomeViewModel owner, GameOptionDef def, string? current, string? gameDefault)
    {
        _owner = owner;
        Def = def;
        var values = def.Choices.Select(c => new OptionChoiceItem(c.Value, c.Label)).ToList();
        Default = values.Any(c => c.Value == gameDefault) ? gameDefault : null;
        Choices = Default != null ? values : [new OptionChoiceItem(null, L.T("Game setting")), .. values];
        _selected = Choices.FirstOrDefault(c => c.Value == current) ?? DefaultChoice;
    }
    OptionChoiceItem DefaultChoice => Choices.FirstOrDefault(c => c.Value == Default) ?? Choices[0];

    OptionChoiceItem _selected;
    public OptionChoiceItem Selected
    {
        get => _selected;
        set
        {
            if (value == null || value == _selected) return;
            _selected = value;
            Raise(); Raise(nameof(IsSet)); Raise(nameof(IsGameSetting)); Raise(nameof(Shown));
            _owner.OptionChanged(this);
        }
    }
    /// <summary>Changed from the game's default (or, default unknown, set at all).</summary>
    public bool IsSet => Selected.Value != null && Selected.Value != Default;
    public void Reset() => Selected = DefaultChoice;
    /// <summary>"Game setting": nothing set (shown dim).</summary>
    public bool IsGameSetting => Selected.Value == null;

    /// <summary>The game's heading above this row ("Event Start Time"…): set on the first row of each section.</summary>
    public string Heading { get; init; } = "";
    public bool HasHeading => Heading != "";
    /// <summary>The arrows: step through the values, "Game setting" included, like the game's arrows.</summary>
    public ICommand Prev => new Command(() => { if (!IsLocked) Selected = Choices[(Index + Choices.Count - 1) % Choices.Count]; });
    public ICommand Next => new Command(() => { if (!IsLocked) Selected = Choices[(Index + 1) % Choices.Count]; });

    /// <summary>The game's lock in force (another option's value locks this one), or null.</summary>
    public OptionLock? ActiveLock
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Raise(); Raise(nameof(IsLocked)); Raise(nameof(Shown));
        }
    }
    public bool IsLocked => ActiveLock != null;
    /// <summary>What the row shows and quick launch sends: the lock's value when the lock has one, else the pick.</summary>
    public OptionChoiceItem Shown => ActiveLock?.LockedValue is { } v && Choices.FirstOrDefault(c => c.Value == v) is { } c ? c : Selected;
    int Index => Math.Max(0, Choices.ToList().IndexOf(Selected));
    /// <summary>The row the help panel describes (pointer over it).</summary>
    public bool IsFocused { get; set { field = value; Raise(); } }
}

/// <summary>One run on the personal leaderboard of the Home stage.</summary>
public sealed record LeaderRow(int Pos, string Car, string Class, string Date, string Weather, string Penalty, string Time, string Gap, bool IsCurrentCar);

/// <summary>
/// The Home page: the stage, the car, weather and the race options for quick launch, each opening a pop-up. The
/// pickers set Home's car and stage (as before); the options are kept by the launcher and written by the quick
/// launch mod in the game. A plain Launch leaves the game's own settings alone.
/// </summary>
public sealed class HomeViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly LauncherSettings _settings;
    PlayerSave? _save;
    List<GameOptionDef> _defs = [];

    public HomeViewModel(ContentViewModel content, LauncherSettings settings)
    {
        _content = content;
        _settings = settings;
        content.Loaded += Rebuild;
        content.OptionsLoaded += defs => { _defs = defs; BuildOptions(); };
        content.ForecastLoaded += fc => { _forecast = fc; BuildForecast(); };
        content.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ContentViewModel.HomeStage)) { RaiseStage(); BuildForecast(); FillLeaderboard(); _ = LoadStageImagesAsync(); }
            if (e.PropertyName == nameof(ContentViewModel.HomeCar)) { RaiseCar(); FillLeaderboard(); }
        };
    }

    // --- pop-ups ---
    public string Overlay
    {
        get => field;
        set
        {
            field = value;
            foreach (var p in new[] { nameof(IsOverlay), nameof(IsLocation), nameof(IsCars), nameof(IsWeather), nameof(IsLeaderboard),
                                      nameof(IsAssists), nameof(IsRace), nameof(OverlayTitle), nameof(IsOptions),
                                      nameof(PageRows), nameof(HelpTitle), nameof(HelpText) }) Raise(p);
        }
    } = "";
    public bool IsOverlay => Overlay != "";
    public bool IsLocation => Overlay == "location";
    public bool IsCars => Overlay == "cars";
    public bool IsWeather => Overlay == "weather";
    public bool IsLeaderboard => Overlay == "leaderboard";
    public bool IsAssists => Overlay == "assists";
    public bool IsRace => Overlay == "race";
    public bool IsOptions => IsWeather || IsAssists || IsRace;
    public string OverlayTitle => Overlay switch
    {
        "location" => OpenTrack == null ? L.T("Rally locations") : OpenTrack.LocationName,
        "cars" => L.T("Cars"),
        "weather" => L.T("Weather & time"),
        "leaderboard" => L.T("Personal times"),
        "assists" => L.T("Driving assists"),
        "race" => L.T("Race settings"),
        _ => "",
    };
    public void Open(string what)
    {
        if (what == "location") { OpenTrack = null; ShowTrackOf(_content.HomeStage); }
        if (what == "leaderboard") { _boardStage = null; _boardCar = null; EventName = ""; ReloadSave(); _ = LoadBoardFlagAsync(); }
        if (what is "weather" or "assists" or "race") Help = null;
        Overlay = what;
    }
    public ICommand Close => new Command(() => { if (IsLocation && OpenTrack != null && _openedFromList) { OpenTrack = null; Raise(nameof(OverlayTitle)); } else Overlay = ""; });
    public ICommand CloseAll => new Command(() => Overlay = "");

    // --- the Home tiles ---
    public ContentCard? Stage => _content.HomeStage;
    public ContentCard? Car => _content.HomeCar;
    public string StageLocation => Stage?.Stage?.LocationName is { Length: > 0 } l ? l : Stage?.Group ?? "";
    public string StageTitle => Stage?.Title ?? L.T("Pick a stage");
    public string StageMeta
    {
        get
        {
            if (Stage == null) return "";
            var parts = new List<string> { Stage.Group };
            if (Stage.Stage?.LengthKm is { } k) parts.Add($"{k:0.0} km");
            if (Stage.SurfaceText != "") parts.Add(Stage.SurfaceText);
            return string.Join(" · ", parts.Where(p => p != ""));
        }
    }
    public Bitmap? StageFlag { get; private set { field = value; Raise(); } }
    public string CarTitle => Car?.Title ?? L.T("Pick a car");
    public string CarMeta => Car?.Subtitle ?? "";
    public string CarLivery
    {
        get
        {
            if (Car?.Car is not { } c) return "";
            return _settings.CarLiveries.TryGetValue(c.Row, out var row) && c.Liveries.FirstOrDefault(l => l.Row == row) is { } l
                ? L.F("Livery: {0}", LiveryName(l)) : L.T("Livery: game's choice");
        }
    }
    void RaiseStage()
    {
        foreach (var p in new[] { nameof(Stage), nameof(StageLocation), nameof(StageTitle), nameof(StageMeta) }) Raise(p);
        foreach (var t in Tracks) t.IsPicked = t.Variants.Contains(Stage!);
        foreach (var l in Locations) l.IsPicked = l.Tracks.Any(t => t.IsPicked);
    }
    void RaiseCar()
    {
        foreach (var p in new[] { nameof(Car), nameof(CarTitle), nameof(CarMeta), nameof(CarLivery) }) Raise(p);
        foreach (var g in CarGroups) foreach (var c in g.Cars) c.RaiseCard();
    }

    async Task LoadStageImagesAsync()
    {
        StageFlag = null;
        if (Stage?.Stage?.Images.FirstOrDefault(i => i.Kind == "Flag") is { } f) StageFlag = await _content.LoadImageAsync(f, 64);
    }

    // --- location picker: main stages, then the variants of one ---
    public ObservableCollection<TrackTile> Tracks { get; } = [];
    public TrackTile? OpenTrack
    {
        get => field;
        private set
        {
            field = value;
            foreach (var t in Tracks) t.IsOpenTrack = t == value;
            SameLocation.Clear();
            if (value != null) foreach (var t in Tracks.Where(t => t.LocationName == value.LocationName)) SameLocation.Add(t);
            Raise(); Raise(nameof(ShowTrackList)); Raise(nameof(ShowVariants));
        }
    }
    bool _openedFromList;
    public bool ShowTrackList => OpenTrack == null;
    public bool ShowVariants => OpenTrack != null;
    public ObservableCollection<TrackTile> SameLocation { get; } = [];
    public int VariantIndex
    {
        get => field;
        private set { field = value; RaiseVariant(); _ = LoadVariantImagesAsync(); }
    }
    public ContentCard? Variant => OpenTrack is { } t && VariantIndex >= 0 && VariantIndex < t.Variants.Count ? t.Variants[VariantIndex] : null;
    public string VariantCounter => OpenTrack is { } t ? L.F("Variant {0}/{1}", VariantIndex + 1, t.Variants.Count) : "";
    public string VariantLength => Variant?.Stage?.LengthKm is { } k ? $"{k:0.0} km" : "—";
    public string VariantElevation => Variant?.Stage?.Elevation is { } e ? $"{e.Min:0} m – {e.Max:0} m" : "—";
    public string VariantWidth => Variant?.Stage?.RoadWidth is { } w ? $"{w:0.0} m" : "—";
    public string VariantSectors => Variant?.Stage?.Sectors is > 0 and var s ? s.ToString() : "—";
    public string VariantSurface => Variant?.SurfaceText is { Length: > 0 } s ? s : "—";
    public double VariantDifficulty => Variant?.Stage?.Difficulty ?? 0;
    public string VariantDifficultyText => Variant?.Stage?.Difficulty is { } d ? $"{d} / 10" : "—";
    public bool VariantIsPicked => Variant != null && Variant == Stage;
    public string? VariantSource => Variant?.SourceTip;
    public Bitmap? VariantImage { get; private set { field = value; Raise(); } }
    public Bitmap? VariantMap { get; private set { field = value; Raise(); } }
    public Bitmap? VariantElevationMap { get; private set { field = value; Raise(); } }
    void RaiseVariant()
    {
        foreach (var p in new[] { nameof(Variant), nameof(VariantCounter), nameof(VariantLength), nameof(VariantElevation), nameof(VariantWidth),
                                  nameof(VariantSectors), nameof(VariantSurface), nameof(VariantDifficulty), nameof(VariantDifficultyText),
                                  nameof(VariantIsPicked), nameof(VariantSource) }) Raise(p);
    }
    async Task LoadVariantImagesAsync()
    {
        var v = Variant;
        VariantImage = v?.Bitmap; VariantMap = null; VariantElevationMap = null;
        if (v?.Stage is not { } st) return;
        var img = st.Images.FirstOrDefault(i => i.Kind == "Variant") ?? st.Images.FirstOrDefault(i => i.Kind == "Lobby");
        if (img != null && await _content.LoadImageAsync(img, 1400) is { } b && Variant == v) VariantImage = b;
        if (st.Images.FirstOrDefault(i => i.Kind == "Map") is { } m && await _content.LoadImageAsync(m, 700) is { } mb && Variant == v) VariantMap = mb;
        if (st.Images.FirstOrDefault(i => i.Kind == "Elevation") is { } el && await _content.LoadImageAsync(el, 700) is { } eb && Variant == v) VariantElevationMap = eb;
    }
    public ICommand PrevVariant => new Command(() => { if (OpenTrack is { } t) VariantIndex = (VariantIndex + t.Variants.Count - 1) % t.Variants.Count; });
    public ICommand NextVariant => new Command(() => { if (OpenTrack is { } t) VariantIndex = (VariantIndex + 1) % t.Variants.Count; });
    public ICommand SelectVariant => new Command(() =>
    {
        if (Variant is not { } v) return;
        _content.Pick(v);
        Overlay = "";
    });
    public ICommand BackToLocations => new Command(() => { OpenTrack = null; Raise(nameof(OverlayTitle)); });

    void OpenTrackTile(TrackTile t, ContentCard? variant = null, bool fromList = true)
    {
        _openedFromList = fromList || OpenTrack != null && _openedFromList;
        OpenTrack = t;
        var i = variant != null ? t.Variants.ToList().IndexOf(variant) : t.Variants.ToList().FindIndex(v => v == Stage);
        VariantIndex = Math.Max(0, i);
        Raise(nameof(OverlayTitle));
    }
    void ShowTrackOf(ContentCard? stage)
    {
        // Opens on the list; the picked stage's location and main stage are marked there.
        foreach (var t in Tracks) t.IsPicked = stage != null && t.Variants.Contains(stage);
        foreach (var l in Locations) l.IsPicked = l.Tracks.Any(t => t.IsPicked);
    }

    // --- location picker, first page: the rally locations ---
    public ObservableCollection<LocationTile> Locations { get; } = [];
    void OpenLocation(LocationTile l)
    {
        var track = l.Tracks.FirstOrDefault(t => Stage != null && t.Variants.Contains(Stage)) ?? l.Tracks[0];
        OpenTrackTile(track);
    }

    // --- car picker ---
    public ObservableCollection<CarClassGroup> CarGroups { get; } = [];

    static string LiveryName(LiveryEntry l) => l.Name;

    CarTile MakeCarTile(ContentCard card)
    {
        CarTile? tile = null;
        var items = new List<LiveryItem>();
        void SetLivery(string? row)
        {
            if (row == null) _settings.CarLiveries.Remove(card.Row); else _settings.CarLiveries[card.Row] = row;
            try { _settings.Save(); } catch { }
            foreach (var i in items) i.IsPicked = i.Row == row;
            tile!.LiveryText = items.First(i => i.Row == row).Name;
            Raise(nameof(CarLivery));
            _ = RefreshTile(); // the livery may have a picture of the user's
        }
        async Task RefreshTile() { await _content.RefreshCardImageAsync(card); tile!.RaiseCard(); }
        items.Add(new LiveryItem { Row = null, Name = L.T("Game's choice"), Pick = new Command(() => SetLivery(null)) });
        foreach (var l in card.Car?.Liveries ?? [])
        {
            var key = CustomImages.LiveryKey(card.Key, l.Row);
            items.Add(new LiveryItem
            {
                Row = l.Row, Name = LiveryName(l), Icon = l.Icon, Pick = new Command(() => SetLivery(l.Row)),
                CanCustomize = !l.IsStock, ImageKey = key, HasCustom = !l.IsStock && _settings.CarImages.ContainsKey(key),
            });
        }
        var current = _settings.CarLiveries.GetValueOrDefault(card.Row);
        foreach (var i in items) i.IsPicked = i.Row == current;
        tile = new CarTile
        {
            Card = card, Liveries = items,
            Pick = new Command(() => { _content.Pick(card); Overlay = ""; }),
            LiveryText = (items.FirstOrDefault(i => i.Row == current) ?? items[0]).Name,
            HasCustomImage = card.IsMod && _settings.CarImages.ContainsKey(CustomImages.CarKey(card.Key)),
        };
        foreach (var i in items) i.Tile = tile;
        return tile;
    }

    /// <summary>Livery icons load when a car's livery menu opens (the user's picture first, for non-stock liveries).</summary>
    public async Task LoadLiveryIconsAsync(CarTile tile)
    {
        foreach (var l in tile.Liveries)
            if (l.Bitmap == null) await LoadLiveryIconAsync(l);
    }

    async Task LoadLiveryIconAsync(LiveryItem l)
    {
        if (l.CanCustomize && l.ImageKey != null && _settings.CarImages.TryGetValue(l.ImageKey, out var p) && File.Exists(p))
            l.Bitmap = await ContentViewModel.LoadFileAsync(p, 240);
        else l.Bitmap = l.Icon != null ? await _content.LoadImageAsync(l.Icon, 240) : null;
    }

    /// <summary>A modded car's picture: the user's file, or null to go back to the mod's own.</summary>
    public async Task SetCarImageAsync(CarTile tile, string? file)
    {
        if (!tile.CanChangeImage) return;
        var err = await _content.SetCustomImageAsync(CustomImages.CarKey(tile.Card.Key), file, tile.Card);
        if (err != null) { _content.ShowProblem(L.T("Car picture"), err); return; }
        tile.HasCustomImage = file != null;
        tile.RaiseCard();
    }

    /// <summary>A non-stock livery's picture: the user's file, or null to go back to the game's icon.</summary>
    public async Task SetLiveryImageAsync(LiveryItem item, string? file)
    {
        if (!item.CanCustomize || item.ImageKey == null || item.Tile is not { } tile) return;
        var err = await _content.SetCustomImageAsync(item.ImageKey, file, tile.Card);
        if (err != null) { _content.ShowProblem(L.T("Livery picture"), err); return; }
        item.HasCustom = file != null;
        await LoadLiveryIconAsync(item);
        tile.RaiseCard();
    }

    void Rebuild()
    {
        Tracks.Clear();
        var stages = _content.AllStages.Where(s => s.Source.Enabled).ToList();
        foreach (var g in stages.GroupBy(s => s.TrackRow).OrderBy(g => g.First().Stage?.LocationName).ThenBy(g => g.First().Group))
        {
            var first = g.First();
            TrackTile? tile = null;
            tile = new TrackTile
            {
                TrackRow = g.Key, Name = first.Group, LocationName = first.Stage?.LocationName is { Length: > 0 } l ? l : first.Group,
                CountryName = first.Stage?.CountryName ?? "", Variants = g.ToList(),
                Open = new Command(() => OpenTrackTile(tile!)),
            };
            Tracks.Add(tile);
        }
        Locations.Clear();
        foreach (var g in Tracks.GroupBy(t => t.Variants[0].Stage?.LocationRow is { Length: > 0 } r ? r : t.LocationName))
        {
            LocationTile? loc = null;
            loc = new LocationTile
            {
                LocationRow = g.Key, Name = g.First().LocationName, CountryName = g.First().CountryName, Tracks = g.ToList(),
                Open = new Command(() => OpenLocation(loc!)),
            };
            Locations.Add(loc);
        }
        CarGroups.Clear();
        // One tile per car, also for the Library's cards (disabled mods included), so both show the same livery and picture.
        foreach (var c in _content.AllCars) c.Tile = MakeCarTile(c);
        foreach (var g in _content.DriveCars.GroupBy(c => c.Car?.ClassName is { Length: > 0 } n ? n : c.Car?.Class ?? "").OrderBy(g => g.Key))
            CarGroups.Add(new CarClassGroup { Name = g.Key == "" ? "Other" : g.Key, Cars = g.OrderBy(c => c.Title).Select(c => c.Tile!).ToList() });
        RaiseStage(); RaiseCar();
        _ = LoadTrackImagesAsync();
        _ = LoadStageImagesAsync();
        FillLeaderboard();
        // Car pictures decode in the background in ContentViewModel: refresh the tiles as they come.
        foreach (var c in _content.AllCars) c.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ContentCard.Bitmap)) RefreshCarTile(c); };
    }

    void RefreshCarTile(ContentCard c)
    {
        foreach (var g in CarGroups) foreach (var t in g.Cars) if (t.Card == c) t.RaiseCard();
    }

    async Task LoadTrackImagesAsync()
    {
        foreach (var l in Locations.ToList())
        {
            if (l.Image is { } img && l.Bitmap == null) l.Bitmap = await _content.LoadImageAsync(img, 640);
            if (l.LogoImage is { } lg && l.Logo == null) l.Logo = await _content.LoadImageAsync(lg, 200);
            if (l.FlagImage is { } f && l.Flag == null) l.Flag = await _content.LoadImageAsync(f, 48);
        }
        foreach (var t in Tracks.ToList())
        {
            if (t.LoadingImage is { } img && t.Bitmap == null) t.Bitmap = await _content.LoadImageAsync(img, 520);
            if (t.FlagImage is { } f && t.Flag == null) t.Flag = await _content.LoadImageAsync(f, 48);
        }
    }

    // --- race options ---
    public ObservableCollection<OptionRow> WeatherRows { get; } = [];
    public ObservableCollection<OptionRow> RaceRows { get; } = [];
    public ObservableCollection<OptionRow> AssistRows { get; } = [];
    public IEnumerable<OptionRow> PageRows => Overlay switch { "weather" => WeatherRows, "assists" => AssistRows, "race" => RaceRows, _ => [] };
    public OptionRow? Help
    {
        get;
        set
        {
            if (field != null) field.IsFocused = false;
            field = value;
            if (value != null) value.IsFocused = true;
            Raise(); Raise(nameof(HelpTitle)); Raise(nameof(HelpText));
        }
    }
    public string HelpTitle => Help?.Label ?? OverlayTitle;
    public string HelpText => Help?.Description ?? Overlay switch
    {
        "assists" => L.T("Quick launch sets these in the game's own options, as its Driving Aids menu does, so they stay after the session. " +
                     "Each starts at the game's default, as its Driving Aids menu shows it (a dot marks a changed one)."),
        _ => L.T("Quick launch sets these on the Single Stage it starts; the game then keeps them as your Single Stage settings. " +
             "Each starts at the game's default (a dot marks a changed one). Launch doesn't change anything."),
    };

    void BuildOptions()
    {
        WeatherRows.Clear(); RaceRows.Clear(); AssistRows.Clear();
        var lastSection = new Dictionary<string, string>();
        var gameDefaults = QuickLaunch.ReadGameDefaults();
        foreach (var d in _defs)
        {
            var first = !lastSection.TryGetValue(d.Page, out var prev) || prev != d.Section;
            lastSection[d.Page] = d.Section;
            var row = new OptionRow(this, d, _settings.QuickOptions.GetValueOrDefault(d.Key),
                d.Default ?? gameDefaults.GetValueOrDefault(d.Target + "|" + d.Path)) { Heading = first ? d.Section : "" };
            (d.Page switch { "Weather" => WeatherRows, "Race" => RaceRows, _ => AssistRows }).Add(row);
        }
        UpdateLocks();
        RaiseSummaries();
    }

    internal void OptionChanged(OptionRow row)
    {
        if (!row.IsSet) _settings.QuickOptions.Remove(row.Def.Key); // the default (or "Game setting") isn't stored
        else _settings.QuickOptions[row.Def.Key] = row.Selected.Value;
        try { _settings.Save(); } catch { }
        UpdateLocks();
        RaiseSummaries();
    }

    public ICommand ResetPage => new Command(() => { foreach (var r in PageRows.ToList()) r.Reset(); });

    /// <summary>Applies the game's locks (DA_*Option conditional configurations): a row is locked by the first of
    /// its locks whose requirements all hold on the values shown. Locks chain (Hardcore locks Car Damage on, which
    /// unlocks the damage intensities), so this repeats until nothing changes.</summary>
    void UpdateLocks()
    {
        var rows = WeatherRows.Concat(RaceRows).Concat(AssistRows).ToList();
        var byPath = rows.GroupBy(r => r.Def.Target + "|" + r.Def.Path).ToDictionary(g => g.Key, g => g.First());
        for (var pass = 0; pass < 4; pass++)
        {
            var changed = false;
            foreach (var r in rows)
            {
                var l = r.Def.Locks.FirstOrDefault(k => k.Requirements.All(q =>
                    byPath.TryGetValue(q.Target + "|" + q.Path, out var other) && other.Shown.Value == q.Value));
                if (l != r.ActiveLock) { r.ActiveLock = l; changed = true; }
            }
            if (!changed) break;
        }
    }

    OptionRow? Row(string key) => WeatherRows.Concat(RaceRows).Concat(AssistRows).FirstOrDefault(r => r.Def.Key == key);
    public string WeatherTime => Row("WeatherStartingTime") is { Shown.Value: not null } r ? r.Shown.Label : L.T("Game's time");
    public string WeatherKind => Row("WeatherPreset") is { Shown.Value: not null } r ? r.Shown.Label : L.T("Weather as in your last Single Stage");
    public string WeatherExtra
    {
        get
        {
            var parts = new[] { "DynamicWeather", "StartingGrip" }.Select(Row).Where(r => r?.IsSet == true)
                .Select(r => $"{r!.Label}: {r.Shown.Label}").ToList();
            return parts.Count > 0 ? string.Join(" · ", parts) : "";
        }
    }
    public string AssistsText => Count(AssistRows);
    public string RaceText => Count(RaceRows);
    static string Count(IEnumerable<OptionRow> rows) => rows.Count(r => r.IsSet) is var n && n > 0 ? L.F("{0} changed", n) : L.T("Game defaults");
    void RaiseSummaries()
    {
        foreach (var p in new[] { nameof(WeatherTime), nameof(WeatherKind), nameof(WeatherExtra), nameof(WeatherSpeed), nameof(AssistsText), nameof(RaceText) }) Raise(p);
        BuildForecast();
    }

    // --- the weather tile's forecast, built like the game's main-stage forecast ---
    WeatherForecastData? _forecast;
    readonly Dictionary<string, Bitmap?> _weatherIcons = new(StringComparer.OrdinalIgnoreCase);
    public ObservableCollection<ForecastSlot> Forecast { get; } = [];
    public bool HasForecast => Forecast.Count > 0;
    public string WeatherSpeed => Row("WeatherTimeSpeed") is { Shown.Value: not null } r ? r.Shown.Label : L.T("Game setting");

    /// <summary>Four slots, SlotSeconds apart from the start time. The weather is the starting weather while dynamic
    /// weather is off; with it on only the first slot is known. Temperatures are the game's range for the rally,
    /// weather and time of day (it draws the exact value in game).</summary>
    void BuildForecast()
    {
        Forecast.Clear();
        if (_forecast is not { SlotSeconds: > 0 } fc || Row("WeatherStartingTime") is not { Shown.Value: { } startText }
            || !double.TryParse(startText, System.Globalization.CultureInfo.InvariantCulture, out var start))
        { Raise(nameof(HasForecast)); return; }
        var preset = Row("WeatherPreset")?.Shown.Value;
        string? type = preset != null && preset != "random" ? EnumName(preset) : null;
        var dynamic = Row("DynamicWeather")?.Shown.Value == "1";
        var loc = Stage?.Stage?.WeatherLocation ?? "";
        for (var i = 0; i < WeatherForecastData.MainStageSlots; i++)
        {
            var t = start + i * fc.SlotSeconds;
            var slotType = i == 0 || !dynamic ? type : null;
            var range = slotType != null ? fc.TemperatureAt(loc, slotType, t) : null;
            var tod = TimeSpan.FromSeconds(((t % 86400) + 86400) % 86400);
            var slot = new ForecastSlot
            {
                Time = $"{(int)tod.TotalHours:00}:{tod.Minutes:00}",
                Temperature = range == null ? "" : range.Min == range.Max ? $"{range.Min:0}°" : $"{range.Min:0}–{range.Max:0}°",
                WeatherType = slotType,
            };
            Forecast.Add(slot);
            if (slotType != null) _ = LoadWeatherIconAsync(slot, fc);
        }
        Raise(nameof(HasForecast));
    }

    async Task LoadWeatherIconAsync(ForecastSlot slot, WeatherForecastData fc)
    {
        var type = slot.WeatherType!;
        if (!_weatherIcons.TryGetValue(type, out var bmp))
        {
            bmp = fc.Icons.TryGetValue(type, out var img) ? await _content.LoadImageAsync(img, 96) : null;
            _weatherIcons[type] = bmp;
        }
        slot.Icon = bmp;
    }

    /// <summary>The options to hand the quick launch mod: every value shown (defaults included), so the game drives
    /// with what the pages show; "Game setting" rows are left out.</summary>
    public List<QuickOption> QuickOptions() =>
        WeatherRows.Concat(RaceRows).Concat(AssistRows).Where(r => r.Shown.Value != null)
            .Select(r => new QuickOption(r.Def.Target, r.Def.Path, r.Def.Kind.ToString(), r.Shown.Value!)).ToList();

    /// <summary>Options whose game default isn't known yet: the mod reads them in game for next time.</summary>
    public List<QuickOption> DefaultAsks() =>
        WeatherRows.Concat(RaceRows).Concat(AssistRows).Where(r => r.Default == null)
            .Select(r => new QuickOption(r.Def.Target, r.Def.Path, r.Def.Kind.ToString(), "")).ToList();

    /// <summary>After a game session: the mod may have read more defaults.</summary>
    public void ReloadDefaults() { if (_defs.Count > 0) BuildOptions(); }

    public string? QuickLivery() => Car is { } c && _settings.CarLiveries.TryGetValue(c.Row, out var l)
        && !AcrLauncher.Content.ContentReader.IsUserLiverySlot(l) ? l : null; // a pick from before the slot was left out

    // --- personal leaderboard of the Home stage ---
    public ObservableCollection<LeaderRow> Leaders { get; } = [];
    public IReadOnlyList<string> LeaderFilters => ["All classes", "This car's class", "This car"];
    int _leaderFilter;
    public int LeaderFilter { get => _leaderFilter; set { _leaderFilter = value; Raise(); FillLeaderboard(); } }
    public string LeaderText { get; private set { field = value; Raise(); } } = "";
    public string BestText { get; private set { field = value; Raise(); } } = "";

    // Shown stage/car: Home's, or an event's (Events page → its leaderboard icon).
    ContentCard? _boardStage, _boardCar;
    ContentCard? BoardStage => _boardStage ?? Stage;
    ContentCard? BoardCar => _boardCar ?? Car;
    public string BoardLocation => BoardStage?.Stage?.LocationName is { Length: > 0 } l ? l : BoardStage?.Group ?? "";
    public string BoardTitle => BoardStage?.Title ?? "";
    public string BoardCarText => _boardCar != null ? L.F("Event car: {0}", _boardCar.Title) : "";
    /// <summary>An event's own record (its result in the save): event runs are not in the stage times below.</summary>
    public string EventName { get; private set { field = value; Raise(); Raise(nameof(IsEventBoard)); } } = "";
    public bool IsEventBoard => EventName != "";
    public string EventRecord { get; private set { field = value; Raise(); } } = "";
    public string EventRecordMeta { get; private set { field = value; Raise(); } } = "";
    public Avalonia.Media.IBrush EventMedal { get; private set { field = value; Raise(); } } = Medals.None;
    public Bitmap? BoardFlag { get; private set { field = value; Raise(); } }
    async Task LoadBoardFlagAsync()
    {
        BoardFlag = null;
        if (BoardStage?.Stage?.Images.FirstOrDefault(i => i.Kind == "Flag") is { } f) BoardFlag = await _content.LoadImageAsync(f, 64);
    }

    /// <summary>The personal times on an event's stage (from the Events page); an event with its own car opens on it.</summary>
    public void OpenEventBoard(Challenge ch)
    {
        _boardStage = _content.AllStages.FirstOrDefault(s => string.Equals(s.Row, ch.TrackRow, StringComparison.OrdinalIgnoreCase));
        _boardCar = ch.CarRow == null ? null : _content.AllCars.FirstOrDefault(c => string.Equals(c.Row, ch.CarRow, StringComparison.OrdinalIgnoreCase));
        _save = PlayerSave.TryLoad(null, out _);
        var result = _save?.Results.GetValueOrDefault(ch.Row);
        EventName = ch.Name;
        EventRecord = result switch
        {
            { Seconds: { } sec } => RaceTime.Format(sec),
            { Position: { } pos } => $"P{pos}",
            _ => L.T("Not driven yet"),
        };
        EventRecordMeta = result == null ? "" : string.Join(" · ", new[]
        {
            result.Medal != Medal.None ? result.Medal.ToString() : "",
            result.When?.ToString("yyyy/MM/dd · HH:mm") ?? "",
        }.Where(x => x != ""));
        EventMedal = Medals.Brush(result?.Medal ?? Medal.None);
        _leaderFilter = _boardCar != null ? 2 : 0;
        Raise(nameof(LeaderFilter));
        FillLeaderboard();
        _ = LoadBoardFlagAsync();
        Overlay = "leaderboard";
    }

    public void ReloadSave()
    {
        _save = PlayerSave.TryLoad(null, out _);
        FillLeaderboard();
    }

    void FillLeaderboard()
    {
        _save ??= PlayerSave.TryLoad(null, out _);
        Leaders.Clear();
        foreach (var p in new[] { nameof(BoardLocation), nameof(BoardTitle), nameof(BoardCarText) }) Raise(p);
        // The Home tile's best: Home's stage and car.
        var home = Stage == null ? [] : _save?.Leaderboards.GetValueOrDefault(Stage.Row) ?? [];
        var mine = Car == null ? null : home.FirstOrDefault(r => string.Equals(r.Car, Car.Row, StringComparison.OrdinalIgnoreCase));
        BestText = Stage == null ? "" : mine != null ? L.F("Best with this car {0}", RaceTime.Format(mine.TimeMs / 1000.0))
                 : home.Count > 0 ? L.F("Best {0}", RaceTime.Format(home[0].TimeMs / 1000.0)) : L.T("No times yet");
        var stage = BoardStage;
        var car = BoardCar;
        if (stage == null) { LeaderText = ""; Raise(nameof(HasLeaders)); return; }
        var runs = _save?.Leaderboards.GetValueOrDefault(stage.Row) ?? [];
        var carClass = car?.Car?.Class;
        var shown = LeaderFilter switch
        {
            1 when carClass != null => runs.Where(r => string.Equals(r.CarClass, carClass, StringComparison.OrdinalIgnoreCase)).ToList(),
            2 when car != null => runs.Where(r => string.Equals(r.Car, car.Row, StringComparison.OrdinalIgnoreCase)).ToList(),
            _ => runs,
        };
        var cars = _content.AllCars.GroupBy(c => c.Row, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
        var weather = _defs.FirstOrDefault(d => d.Key == "WeatherPreset");
        var i = 0;
        foreach (var r in shown)
        {
            i++;
            var card = cars.GetValueOrDefault(r.Car);
            var w = r.Weather.Replace("EWeatherType::", "");
            var wLabel = weather?.Choices.FirstOrDefault(c => EnumName(c.Value) == w)?.Label ?? Medals.Weather(w);
            Leaders.Add(new LeaderRow(i, card?.Title ?? r.Car, card?.Car?.ClassName is { Length: > 0 } cn ? cn : r.CarClass,
                r.When?.ToString("yyyy/MM/dd · HH:mm") ?? "", wLabel,
                r.PenaltyMs > 0 ? RaceTime.Format(r.PenaltyMs / 1000.0) : "—", RaceTime.Format(r.TimeMs / 1000.0),
                i == 1 ? "" : "+" + RaceTime.Format((r.TimeMs - shown[0].TimeMs) / 1000.0),
                car != null && string.Equals(r.Car, car.Row, StringComparison.OrdinalIgnoreCase)));
        }
        LeaderText = runs.Count == 0 ? L.T("No times on this stage yet.") : shown.Count == 0 ? L.T("No times for this filter.") : "";
        Raise(nameof(HasLeaders));
    }
    public bool HasLeaders => Leaders.Count > 0;

    string EnumName(string value) => int.TryParse(value, out var n) && WeatherNames.TryGetValue(n, out var name) ? name : value;
    /// <summary>EWeatherType values (UHT header order).</summary>
    static readonly Dictionary<int, string> WeatherNames = new()
    {
        [0] = "WT_CLEAR", [1] = "WT_LIGHT_CLOUDS", [2] = "WT_HEAVY_CLOUDS", [3] = "WT_LIGHT_FOG", [4] = "WT_HEAVY_FOG",
        [5] = "WT_LIGHT_RAIN", [6] = "WT_HEAVY_RAIN", [7] = "WT_STORM", [8] = "WT_LIGHT_SNOW", [9] = "WT_HEAVY_SNOW", [10] = "WT_BLIZZARD",
    };
}
