using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

static class Medals
{
    public static readonly IBrush Gold = new SolidColorBrush(Color.Parse("#E9B949"));
    public static readonly IBrush Silver = new SolidColorBrush(Color.Parse("#C3C8D0"));
    public static readonly IBrush Bronze = new SolidColorBrush(Color.Parse("#C98544"));
    public static readonly IBrush None = new SolidColorBrush(Color.Parse("#3A3D42"));
    public static IBrush Brush(Medal m) => m switch { Medal.Gold => Gold, Medal.Silver => Silver, Medal.Bronze => Bronze, _ => None };

    public static string Weather(string w) => w.Split(':')[^1] switch
    {
        "WT_CLEAR" => L.T("Clear"),
        "WT_HEAVY_RAIN" => L.T("Heavy rain"),
        "WT_LIGHT_RAIN" => L.T("Light rain"),
        "WT_LIGHT_SNOW" => L.T("Light snow"),
        "WT_HEAVY_SNOW" => L.T("Heavy snow"),
        "" => "",
        var x => CultureInfo.InvariantCulture.TextInfo.ToTitleCase(x.Replace("WT_", "").Replace('_', ' ').ToLowerInvariant()),
    };
}

/// <summary>A category segment (Locations, Cars, Rally, FIA Esport).</summary>
public sealed class EventCategoryItem(EventsViewModel owner, ChallengeCategory cat) : Observable
{
    public string Row => cat.Row;
    public string Name => cat.Name;
    public bool IsOn
    {
        get => owner.Category == cat.Row;
        set { if (value) owner.Category = cat.Row; else Raise(); }
    }
    internal void RaiseOn() => Raise(nameof(IsOn));
}

public sealed class EventGroupItem : Observable
{
    public required ChallengeGroup Group { get; init; }
    public required ICommand Select { get; init; }
    public string Name => Group.Name;
    public string LongName => string.IsNullOrEmpty(Group.LongName) ? Group.Name : Group.LongName;
    public string Description => Group.Description;
    public int Total { get; set; }
    public int Won { get; set; }
    public int Gold { get; set; }
    public int Silver { get; set; }
    public int Bronze { get; set; }
    public string CountText => $"{Won} / {Total}";
    public double Progress => Total == 0 ? 0 : 100.0 * Won / Total;
    public bool Locked { get; set; }
    public string LockText => Locked ? L.F("Unlocks at {0} medals", Group.RequiredMedals) : "";
    public double RowOpacity => Locked ? 0.6 : 1;
    public Bitmap? Tile { get; set { field = value; Raise(); } }
    public bool IsSelected { get; set { field = value; Raise(); } }
    internal void RaiseAll()
    {
        foreach (var p in new[] { nameof(CountText), nameof(Progress), nameof(Gold), nameof(Silver), nameof(Bronze),
                     nameof(Locked), nameof(LockText), nameof(RowOpacity) }) Raise(p);
    }
}

public sealed class EventItem : Observable
{
    public required Challenge Challenge { get; init; }
    public required string StageText { get; init; }
    public required string CarText { get; init; }
    public required ICommand Drive { get; init; }
    public required ICommand Leaderboard { get; init; }
    public required ICommand Assists { get; init; }
    public required bool CanDrive { get; init; }
    public ChallengeResult? Result { get; set; }

    public string Name => Challenge.Name;
    public string TypeText => Challenge.EventTypeName;
    public string Conditions => $"{Medals.Weather(Challenge.Weather)} · {TimeSpan.FromSeconds(Challenge.StartSeconds):hh\\:mm}";
    string Target(Medal m) => Challenge.ByTime
        ? Challenge.MedalSeconds.TryGetValue(m, out var s) ? RaceTime.Format(s) : "—"
        : Challenge.MedalPositions.TryGetValue(m, out var p) ? $"P{p}" : "—";
    public string GoldTarget => Target(Medal.Gold);
    public string SilverTarget => Target(Medal.Silver);
    public string BronzeTarget => Target(Medal.Bronze);

    public Medal Medal => Result?.Medal ?? Medal.None;
    public IBrush MedalBrush => Medals.Brush(Medal);
    public bool HasResult => Result != null;
    public string RecordText => Result switch
    {
        { Seconds: { } s } => RaceTime.Format(s),
        { Position: { } p } => $"P{p}",
        _ => "—",
    };
    /// <summary>"0:17.807 to gold": how far the best time is from the next medal up.</summary>
    public string NextText
    {
        get
        {
            if (Medal == Medal.Gold) return "";
            var next = Medal switch { Medal.Silver => Medal.Gold, Medal.Bronze => Medal.Silver, _ => Medal.Bronze };
            if (Result?.Seconds is { } s && Challenge.MedalSeconds.TryGetValue(next, out var t) && s > t)
                return L.F("−{0:0.000} s to {1}", s - t, L.T(next.ToString().ToLowerInvariant()));
            if (Result == null) return L.T("not driven");
            return "";
        }
    }
    public string DriveTip => L.T("Quick launch: starts the game straight into this event, through to the service park (the event's own car, stage and conditions; your driving assists)");
    internal void RaiseResult()
    {
        foreach (var p in new[] { nameof(Medal), nameof(MedalBrush), nameof(HasResult), nameof(RecordText), nameof(NextText) }) Raise(p);
    }
}

/// <summary>
/// The game's events (fixed challenges) with medal targets from the game tables and the player's results from the
/// save. Read-only: the launcher shows them; the game is where they are driven.
/// </summary>
public sealed class EventsViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly Action<string> _go;
    ChallengeCatalog? _catalog;
    PlayerSave? _save;
    List<EventGroupItem> _groups = [];

    public ObservableCollection<EventCategoryItem> Categories { get; } = [];
    public ObservableCollection<EventGroupItem> Groups { get; } = [];
    public ObservableCollection<EventItem> Events { get; } = [];

    public string Status { get; private set { field = value; Raise(); } } = "Events load with cars and stages.";
    public bool HasEvents => _catalog != null;
    public bool NoEvents => _catalog == null;

    public string MedalsText { get; private set { field = value; Raise(); } } = "";
    public int GoldCount { get; private set { field = value; Raise(); } }
    public int SilverCount { get; private set { field = value; Raise(); } }
    public int BronzeCount { get; private set { field = value; Raise(); } }
    public string DriverText { get; private set { field = value; Raise(); } } = "";
    public string CoDriverText { get; private set { field = value; Raise(); } } = "";
    public bool HasCrew => DriverText.Length > 0;
    public string SaveText { get; private set { field = value; Raise(); } } = "";

    public string? Category
    {
        get;
        set { field = value; foreach (var c in Categories) c.RaiseOn(); FillGroups(); }
    }

    public EventGroupItem? Selected
    {
        get;
        set
        {
            if (field != null) field.IsSelected = false;
            field = value;
            if (value != null) value.IsSelected = true;
            Raise(); Raise(nameof(HasSelected));
            FillEvents();
        }
    }
    public bool HasSelected => Selected != null;

    public ICommand Reload => new Command(() => ReloadSave());

    readonly Action<Challenge> _quickLaunch;
    readonly Action<Challenge> _leaderboard;
    readonly Action _assists;

    public EventsViewModel(ContentViewModel content, Action<string> go, Action<Challenge> quickLaunch,
        Action<Challenge> leaderboard, Action assists)
    {
        _content = content;
        _go = go;
        _quickLaunch = quickLaunch;
        _leaderboard = leaderboard;
        _assists = assists;
        _content.ChallengesLoaded += OnCatalog;
        ReloadSave();
    }

    void OnCatalog(ChallengeCatalog cat)
    {
        _catalog = cat;
        Raise(nameof(HasEvents)); Raise(nameof(NoEvents));
        Categories.Clear();
        foreach (var c in cat.Categories) Categories.Add(new EventCategoryItem(this, c));
        _groups = cat.Groups.Select(g =>
        {
            EventGroupItem? item = null;
            item = new EventGroupItem { Group = g, Select = new Command(() => Selected = item) };
            return item;
        }).ToList();
        Score();
        var keep = Category;
        Category = cat.Categories.Any(c => c.Row == keep) ? keep : cat.Categories.FirstOrDefault()?.Row;
        Status = L.F("{0} events in {1} groups.", cat.Challenges.Count, cat.Groups.Count);
        _ = LoadTilesAsync();
    }

    /// <summary>Reads the save again (after a session, or on demand). Cheap: one file, parsed in memory.</summary>
    public void ReloadSave()
    {
        var save = PlayerSave.TryLoad(null, out var err);
        if (save == null) { SaveText = L.F("Save not read: {0}", err); return; }
        _save = save;
        SaveText = L.F("Results from the save of {0:g}", save.WrittenUtc.ToLocalTime());
        DriverText = save.Driver is { } d ? $"{d.Name}{(d.Country is { } c ? " · " + c : "")}" : "";
        CoDriverText = save.CoDriver is { } cd ? $"{cd.Name}{(cd.Country is { } c2 ? " · " + c2 : "")}" : "";
        Raise(nameof(HasCrew));
        Score();
        foreach (var e in Events) { e.Result = _save.Results.GetValueOrDefault(e.Challenge.Row); e.RaiseResult(); }
    }

    void Score()
    {
        var results = _save?.Results ?? new Dictionary<string, ChallengeResult>();
        Medal M(string id) => results.TryGetValue(id, out var r) ? r.Medal : Medal.None;
        var ids = _catalog?.Challenges.Keys.ToList() ?? [];
        var won = ids.Count(i => M(i) != Medal.None);
        GoldCount = ids.Count(i => M(i) == Medal.Gold);
        SilverCount = ids.Count(i => M(i) == Medal.Silver);
        BronzeCount = ids.Count(i => M(i) == Medal.Bronze);
        MedalsText = _catalog == null ? "" : $"{won} / {ids.Count}";
        foreach (var g in _groups)
        {
            var cs = g.Group.Challenges;
            g.Total = cs.Count;
            g.Won = cs.Count(i => M(i) != Medal.None);
            g.Gold = cs.Count(i => M(i) == Medal.Gold);
            g.Silver = cs.Count(i => M(i) == Medal.Silver);
            g.Bronze = cs.Count(i => M(i) == Medal.Bronze);
            g.Locked = g.Group.RequiredMedals > won;
            g.RaiseAll();
        }
    }

    void FillGroups()
    {
        Groups.Clear();
        foreach (var g in _groups.Where(g => g.Group.Category == Category)) Groups.Add(g);
        Selected = Groups.Contains(Selected!) ? Selected : Groups.FirstOrDefault();
    }

    void FillEvents()
    {
        Events.Clear();
        if (Selected == null || _catalog == null) return;
        foreach (var id in Selected.Group.Challenges)
        {
            if (!_catalog.Challenges.TryGetValue(id, out var ch)) continue;
            var stage = _content.AllStages.FirstOrDefault(s => s.Source.IsStock && s.Row == ch.TrackRow);
            var car = ch.CarRow == null ? null : _content.AllCars.FirstOrDefault(c => c.Source.IsStock && c.Row == ch.CarRow);
            Events.Add(new EventItem
            {
                Challenge = ch,
                StageText = stage != null ? $"{stage.Group} · {stage.Title}" : ch.TrackRow,
                CarText = car?.Title ?? ch.CarRow ?? "",
                CanDrive = true,
                Drive = new Command(() => _quickLaunch(ch)),
                Leaderboard = new Command(() => _leaderboard(ch)),
                Assists = new Command(_assists),
                Result = _save?.Results.GetValueOrDefault(id),
            });
        }
    }

    async Task LoadTilesAsync()
    {
        foreach (var g in _groups.ToList())
        {
            if (g.Group.Tile is not { } img || g.Tile != null) continue;
            g.Tile = await _content.LoadImageAsync(img, 320);
        }
    }
}

/// <summary>Display keys of the game's GameUserSettings.ini, edited while the game is closed.</summary>
public sealed class VideoViewModel : Observable
{
    readonly Func<bool> _gameRunning;
    readonly LauncherSettings _settings;
    public static IReadOnlyList<string> Modes => VideoSettings.ModeNames.Select(m => m switch
    {
        "Fullscreen" => L.T("Fullscreen"), "Borderless window" => L.T("Borderless window"), _ => L.T("Windowed"),
    }).ToList();

    /// <summary>A resolution on the list; 0 × 0 is Automatic (the main screen's own resolution).</summary>
    public sealed record Resolution(int Width, int Height, string Label)
    {
        public bool IsAutomatic => Width == 0;
        public override string ToString() => Label;
    }

    /// <summary>Automatic first, then what the main screen offers (plus the file's own size if it's not one of them).</summary>
    public List<Resolution> Resolutions { get; private set { field = value; Raise(); } } = [];
    public int ResolutionIndex { get; set { field = value; Raise(); } }
    public int Mode { get; set { field = value; Raise(); } }
    public bool VSync { get; set { field = value; Raise(); } }
    public bool Hdr { get; set { field = value; Raise(); } }
    public string FrameLimit { get; set { field = value; Raise(); } } = "";
    public string Status { get; set { field = value; Raise(); } } = "";
    public string PathText => GameIni.UserSettingsPath;

    public ICommand Save => new Command(DoSave);
    public ICommand Load => new Command(DoLoad);

    public VideoViewModel(Func<bool> gameRunning, LauncherSettings settings) { _gameRunning = gameRunning; _settings = settings; DoLoad(); }

    static string Size(int w, int h) => $"{w} × {h}";

    void DoLoad()
    {
        try
        {
            var v = new VideoSettings(GameIni.Load(GameIni.UserSettingsPath));
            var screen = DisplayModes.Current();
            var list = new List<Resolution>
            {
                new(0, 0, screen is { } s ? L.F("Automatic ({0}, this screen's)", Size(s.Width, s.Height)) : L.T("Automatic (the game's file as it is)")),
            };
            list.AddRange(DisplayModes.All().Select(r => new Resolution(r.Width, r.Height, Size(r.Width, r.Height))));
            if (!list.Any(r => r.Width == v.Width && r.Height == v.Height))
                list.Add(new(v.Width, v.Height, L.F("{0} (in the game's file)", Size(v.Width, v.Height))));
            Resolutions = list;
            // Automatic unless a size was picked here before
            var picked = _settings.GameResolution?.Split('x');
            ResolutionIndex = picked is [var pw, var ph] && int.TryParse(pw, out var w) && int.TryParse(ph, out var h)
                ? Math.Max(0, list.FindIndex(r => r.Width == w && r.Height == h)) : 0;
            Mode = v.WindowMode; VSync = v.VSync; Hdr = v.Hdr;
            FrameLimit = v.FrameRateLimit == 0 ? "0" : v.FrameRateLimit.ToString("0.##", CultureInfo.InvariantCulture);
            Status = File.Exists(GameIni.UserSettingsPath) ? "" : L.T("The game hasn't written this file yet; saving creates it.");
        }
        catch (Exception ex) { Status = L.F("Could not read: {0}", ex.Message); }
    }

    void DoSave()
    {
        if (_gameRunning()) { Status = L.T("Close the game first: it rewrites this file when it exits."); return; }
        if (!double.TryParse(FrameLimit, NumberStyles.Float, CultureInfo.InvariantCulture, out var fps) || fps < 0)
        { Status = L.T("Frame limit: a number (0 = no limit)."); return; }
        var res = ResolutionIndex >= 0 && ResolutionIndex < Resolutions.Count ? Resolutions[ResolutionIndex] : null;
        try
        {
            var ini = GameIni.Load(GameIni.UserSettingsPath);
            var v = new VideoSettings(ini) { WindowMode = Math.Clamp(Mode, 0, 2), VSync = VSync, Hdr = Hdr, FrameRateLimit = fps };
            if (res is { IsAutomatic: false }) (v.Width, v.Height) = (res.Width, res.Height);
            else if (DisplayModes.Current() is { } s) (v.Width, v.Height) = s; // Automatic: the screen's own size
            v.Apply(ini);                                                         // (no screen size: the file's stays)
            ini.Save();
            _settings.GameResolution = res is { IsAutomatic: false } ? $"{res.Width}x{res.Height}" : null;
            _settings.Save();
            Status = L.T("Saved. The original is kept as GameUserSettings.ini.launcher.bak.");
        }
        catch (Exception ex) { Status = L.F("Could not save: {0}", ex.Message); }
    }
}
