using System.Collections.ObjectModel;
using System.Globalization;
using System.Text.RegularExpressions;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Media.Imaging;

namespace AcrLauncher.App;

/// <summary>A car in the setup list, with its saved setups under it.</summary>
public sealed class SetupCarItem : Observable
{
    public required string Row { get; init; }
    public required string Title { get; init; }
    public required string Subtitle { get; init; }
    public string Brand { get; init; } = "";
    public bool HasBrand => Brand != "";
    /// <summary>What the search box looks in: names (the user's and the game's), brand, class, the player's setups.</summary>
    public string SearchText { get; init; } = "";
    public bool IsShown { get; set { field = value; Raise(); } } = true;
    public required IReadOnlyList<SetupItem> Setups { get; init; }
    public string CountText => L.N(Setups.Count, "{0} setup", "{0} setups");
    public Bitmap? Bitmap { get; set { field = value; Raise(); } }
    /// <summary>Its setups are shown (one car at a time).</summary>
    public bool IsOpen { get; set { field = value; Raise(); Raise(nameof(Glyph)); } }
    public string Glyph => IsOpen ? "▾" : "▸";
    public ICommand? Toggle { get; set; }
    /// <summary>What the list can be sorted by.</summary>
    public string Class { get; init; } = "";
    public int ClassOrder { get; init; } = int.MaxValue;
    public bool HasUserSetups { get; init; }
    public bool IsFavorite { get; set { field = value; Raise(); } }
}

public sealed class SetupItem : Observable
{
    public required CarSetup Setup { get; set; }
    public required string StageText { get; init; }
    public required ICommand Select { get; init; }
    /// <summary>The game's default for a surface (built from the game data, not in the save).</summary>
    public bool IsDefault { get; set { field = value; Raise(); Raise(nameof(IsUser)); Raise(nameof(SubText)); } }
    /// <summary>A setup made from a default and not saved yet (dropped on Discard).</summary>
    public bool IsNew { get; set { field = value; Raise(); Raise(nameof(SubText)); } }
    public bool IsUser => !IsDefault;
    public string Name => Setup.Name;
    public string SubText => IsDefault ? L.T("Game default") : IsNew ? L.T("New, not saved yet")
        : string.Join(" · ", new[] { StageText, Setup.Saved?.ToString("d MMM yyyy", CultureInfo.CurrentCulture) ?? "" }.Where(t => t != ""));
    public bool IsSelected { get; set { field = value; Raise(); } }
    public bool IsEdited { get; set { field = value; Raise(); Raise(nameof(HasMark)); } }
    public bool HasMark => IsEdited || IsNew;
    public string MarkText => IsNew ? "● new" : "● edited";
    public double RowOpacity => IsDefault ? 0.8 : 1;
    public void RaiseName()
    {
        foreach (var n in new[] { nameof(Name), nameof(SubText), nameof(HasMark), nameof(MarkText), nameof(RowOpacity) }) Raise(n);
    }
}

/// <summary>One setting line: its name, the value (editable within the game's range) and the game's default for the
/// surface the setup is for.</summary>
public sealed class SetupRow : Observable
{
    static readonly IBrush Normal = Brushes.White, Accent = new SolidColorBrush(Color.Parse("#FF0018")),
        Bad = new SolidColorBrush(Color.Parse("#FF6B6B"));

    public required SetupsViewModel Owner { get; init; }
    public required string Key { get; init; }
    public required string Label { get; init; }
    public string LabelUpper => Label.ToUpper(CultureInfo.CurrentCulture);
    public required SetupValueKind Kind { get; init; }
    public required string Unit { get; init; }
    public string? Tip { get; init; }
    /// <summary>The description pane's lines under the setting's name: its state (changed, out of range, missing), its
    /// range and default, then what it does in the game's words.</summary>
    public string? StateNote => StateTip == Tip ? null : StateTip;
    public string FactsText => string.Join("\n", new[]
    {
        Range is { Min: null, Max: null } or null || !IsNumber ? "" : RangeTip,
        DefaultText == "" ? "" : DefaultRaw == null && DefaultTip is { } why ? why : char.ToUpper(DefaultText[0], CultureInfo.CurrentCulture) + DefaultText[1..],
    }.Where(t => t != ""));
    public string About => (Tip ?? "").Trim();

    // range (null bound = the game data doesn't give one)
    public SetupRange? Range
    {
        get; set
        {
            field = value;
            foreach (var n in new[] { nameof(Minimum), nameof(Maximum), nameof(Increment), nameof(RangeText), nameof(RangeTip), nameof(HasSlider),
                         nameof(SliderMin), nameof(SliderMax), nameof(SliderValue) }) Raise(n);
            RaiseState();
        }
    }
    /// <summary>The game shows some numbers higher than it stores them. Raw, Saved and Range keep the stored ones.</summary>
    int Shift => SetupLabels.ShownFrom(Key);
    string Show(string? raw) => Shift != 0 && Number(raw ?? "") is { } d
        ? Owner.ShowValue((d + Shift).ToString(CultureInfo.InvariantCulture), Unit) : Owner.ShowValue(raw, Unit);
    // The box's bounds always take in the current value: a saved value outside the range must not be pulled in
    // (and so changed) just by showing it. The range itself is enforced when a value is edited (Snap).
    public decimal Minimum => Math.Min(Range?.Min is { } m ? (decimal)m + Shift : -1_000_000_000m, EditValue ?? decimal.MaxValue);
    public decimal Maximum => Math.Max(Range?.Max is { } m ? (decimal)m + Shift : 1_000_000_000m, EditValue ?? decimal.MinValue);
    /// <summary>Arrow step: the game's step; without one, 1 for whole numbers and 0.01 otherwise (typing is free).</summary>
    public decimal Increment => Range?.Step is { } s and > 0 ? (decimal)s : Kind == SetupValueKind.Integer ? 1m : 0.01m;
    public string RangeText => Range is not { Kind: SetupValueKind.Float or SetupValueKind.Integer } r ? ""
        : r.Min == null && r.Max == null ? L.T("no range") : $"{Num(r.Min + Shift) ?? L.T("no min")} – {Num(r.Max + Shift) ?? L.T("no max")}";
    public string RangeTip => Range is not { } r ? ""
        : L.F("The game's range on this surface: {0} to {1}", Num(r.Min + Shift) ?? L.T("no minimum"), Num(r.Max + Shift) ?? L.T("no maximum"))
          + (r.Step is { } s ? L.F(", in steps of {0}", Num(s)) : "")
          + (r.Min == null || r.Max == null ? L.T(". A bound the game data leaves out isn't enforced.") : ".");

    // value
    public string Raw { get; private set; } = "";
    public string Saved { get; set; } = "";
    public bool Editable { get; init; }
    /// <summary>A setting that can be changed: a number, on/off, or a part or gear set with more than one choice.</summary>
    public bool Adjustable => HasChoice || Kind is SetupValueKind.Float or SetupValueKind.Integer or SetupValueKind.Bool
                              && (Raw == "" || Kind == SetupValueKind.Bool || Number(Raw) != null);

    // parts and gears: what the game offers for this car, surface and (calipers, pads) the part they go on
    IReadOnlyList<SetupOption> _options = [];
    bool _settingOptions;
    public IReadOnlyList<SetupOption> Options => _options;
    public IReadOnlyList<string> OptionNames { get; private set; } = [];
    bool HasChoice => Kind == SetupValueKind.List && _options.Count > (Raw == "" ? 0 : 1);
    public bool IsList => Editable && HasChoice;
    /// <summary>The picked option; the box's own resets (its list changed) are not picks.</summary>
    public int OptionIndex
    {
        get => _options.ToList().FindIndex(o => o.Raw.Equals(Raw, StringComparison.OrdinalIgnoreCase));
        set
        {
            if (_settingOptions || value < 0 || value >= _options.Count || value == OptionIndex) return;
            Owner.Pick(this, _options[value]);
        }
    }

    /// <summary>The game's choices. A value outside them (a mod's own part) stays listed, first.</summary>
    public void SetOptions(IReadOnlyList<SetupOption> options)
    {
        if (options.Count > 0 && Raw != "" && !options.Any(o => o.Raw.Equals(Raw, StringComparison.OrdinalIgnoreCase)))
            options = [new SetupOption(Raw, Owner.ShowValue(Raw, "")), .. options];
        if (_options.SequenceEqual(options)) return;
        _settingOptions = true;
        _options = options;
        OptionNames = options.Select(o => o.Name).ToList();
        foreach (var n in new[] { nameof(Options), nameof(OptionNames), nameof(IsList), nameof(IsText), nameof(DefaultText), nameof(HasArrows) }) Raise(n);
        _settingOptions = false;
        Raise(nameof(OptionIndex)); Raise(nameof(CanLess)); Raise(nameof(CanMore));
    }

    // the game's default on the surface picked under "Setup for" (null = the game data doesn't give one)
    public string? DefaultRaw { get; set { field = value; Raise(nameof(DefaultText)); Raise(nameof(DefaultTip)); } }
    public string DefaultSurface { get; set { field = value; Raise(nameof(DefaultTip)); } } = "";
    static bool RawIsOn(string raw) => raw.Trim() is "1" or "true" or "True";
    public string DefaultText => !Adjustable ? "" : DefaultRaw == null ? L.T("no default")
        : L.F("default {0}", Kind == SetupValueKind.Bool ? (RawIsOn(DefaultRaw) ? L.T("on") : L.T("off")) : Show(DefaultRaw));
    public string? DefaultTip => DefaultRaw == null
        ? L.F("The game data has no {0} default for this (worked out while the game runs).", DefaultSurface)
        : null; // "default x" says it

    // slider: only when the game gives both bounds (its bounds also take in the current value, like the box's)
    public bool HasSlider => IsNumber && Range is { Min: { } lo, Max: { } hi } && hi > lo;
    public double SliderMin => (double)Minimum;
    public double SliderMax => (double)Maximum;
    public double SliderValue => EditValue is { } v ? (double)v : Range?.Min + Shift ?? 0;
    /// <summary>A slider move (already on the game's step).</summary>
    public void Slide(double v) => Owner.Edit(this, v - Shift);
    public bool IsNumber => Editable && Kind is SetupValueKind.Float or SetupValueKind.Integer && (Raw == "" || Number(Raw) != null);
    public bool IsBool => Editable && Kind == SetupValueKind.Bool;
    public bool HasUnit => IsNumber && Unit != "";
    public bool IsValue => IsNumber || IsBool;
    public bool IsText => !IsValue && !IsList;
    public string Text => Raw == "" ? L.T("not in the game data") : Show(Raw);
    public bool Missing => Raw == "";
    /// <summary>Set when the game data has no value and it was taken from one of the player's setups.</summary>
    public string FilledFrom { get; init; } = "";
    public string FormatString => Kind == SetupValueKind.Integer ? "0" : "0.######";

    public decimal? EditValue
    {
        get => Number(Raw) is { } d ? (decimal)d + Shift : null;
        set { if (value is { } v) Owner.Edit(this, (double)v - Shift, byHand: true); }
    }
    public bool IsOn
    {
        get => Raw.Trim() is "1" or "true" or "True";
        set => Owner.Edit(this, value ? 1 : 0);
    }

    // the arrows either side of the value, as in the game: the step before or after; none left = no arrow
    public bool HasArrows => IsNumber || IsBool || IsList;
    public string OnText => L.T(IsOn ? "on" : "off") is { Length: > 0 } t ? char.ToUpper(t[0], CultureInfo.CurrentCulture) + t[1..] : "";
    public bool CanLess => IsList ? OptionIndex > 0 : IsBool ? IsOn : IsNumber && (Range?.Min is not { } m || Number(Raw) is not { } d || d > m + 1e-9);
    public bool CanMore => IsList ? OptionIndex < _options.Count - 1 : IsBool ? !IsOn : IsNumber && (Range?.Max is not { } m || Number(Raw) is not { } d || d < m - 1e-9);
    public ICommand Less => field ??= new Command(() => Step(-1));
    public ICommand More => field ??= new Command(() => Step(1));
    void Step(int by)
    {
        if (by < 0 ? !CanLess : !CanMore) return;
        if (IsList) OptionIndex += by;
        else if (IsBool) IsOn = by > 0;
        else Owner.Edit(this, (Number(Raw) ?? Range?.Min ?? 0) + by * (double)Increment);
    }

    public bool Changed => Raw != Saved;
    public bool OutOfRange => Range != null && Number(Raw) is { } d && (d < Range.Min - 1e-9 || d > Range.Max + 1e-9);
    public IBrush ValueBrush => OutOfRange || Missing ? Bad : Changed ? Accent : Normal;
    public string? StateTip => Missing ? L.T("The game data has no value for this (the game works it out while running).") + (IsText ? "" : L.T(" Set one to save this setup."))
        : OutOfRange ? L.F("Outside the game's range for this car ({0}).", RangeText)
        : Changed ? L.F("Changed (was {0}).", Show(Saved))
        : FilledFrom != "" ? L.F("Not in the game data: taken from your setup \"{0}\".", FilledFrom) : Tip;

    public void SetRaw(string raw)
    {
        Raw = raw;
        foreach (var n in new[] { nameof(Raw), nameof(Minimum), nameof(Maximum), nameof(EditValue), nameof(IsOn), nameof(Text), nameof(OptionIndex),
                     nameof(SliderMin), nameof(SliderMax), nameof(SliderValue) }) Raise(n);
        RaiseState();
    }

    void RaiseState()
    {
        Raise(nameof(Changed)); Raise(nameof(OutOfRange)); Raise(nameof(ValueBrush)); Raise(nameof(StateTip));
        Raise(nameof(Missing)); Raise(nameof(OnText)); Raise(nameof(CanLess)); Raise(nameof(CanMore));
        Raise(nameof(StateNote)); Raise(nameof(FactsText));
    }

    static double? Number(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    static string? Num(double? d) => d?.ToString("0.######", CultureInfo.CurrentCulture);
}

/// <summary>A box of settings on a tab (Front Left, Gears…).</summary>
public sealed class SetupBox
{
    public required string Title { get; init; }
    public string TitleUpper => Title.ToUpper(CultureInfo.CurrentCulture);
    public required IReadOnlyList<SetupRow> Rows { get; init; }
}

/// <summary>A tab of the setup, laid out as the game's page: its boxes around the car (seen from above, or from the side).</summary>
public sealed class SetupTab(string id, string title, bool top, Action<SetupTab> pick) : Observable
{
    public string Id => id;
    public string Title => title;
    public string TitleUpper => title.ToUpper(CultureInfo.CurrentCulture);
    /// <summary>What the tab is about, in the game's words: shown while no setting is pointed at.</summary>
    public string About { get; init; } = "";
    /// <summary>The car is seen from above; else from the side.</summary>
    public bool CarFromAbove => top;
    /// <summary>Where its picture goes: between the boxes, beside them (Gearbox) or under them.</summary>
    public bool CarInMiddle => top || id == "Brakes";
    public bool CarBeside => id == "Gearbox";
    public bool CarBelow => !CarInMiddle && !CarBeside;
    public IReadOnlyList<SetupBox> Left { get; init; } = [];
    public IReadOnlyList<SetupBox> Middle { get; init; } = [];
    public IReadOnlyList<SetupBox> Right { get; init; } = [];
    public bool IsEmpty => Left.Count + Middle.Count + Right.Count == 0;
    public string EmptyText { get; init; } = "";
    /// <summary>A value on it was changed and isn't saved.</summary>
    public bool HasChanges { get; set { field = value; Raise(); } }
    public bool IsOn { get; set { field = value; Raise(); } }
    public ICommand Pick => new Command(() => pick(this));
}

/// <summary>A surface, weather or tag that can be ticked on a setup.</summary>
public sealed class SetupMark(string label, Func<bool> isOn, Action<bool> set) : Observable
{
    public string Label => label;
    public bool IsOn { get => isOn(); set { if (value != isOn()) set(value); Raise(); } }
}

public sealed partial class SetupsViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly Func<bool> _gameRunning;
    readonly LauncherSettings _settings;
    SetupLabels? _labels;
    CarSetupFile? _file;
    /// <summary>Setups with edits not written yet → themselves as last saved.</summary>
    readonly Dictionary<CarSetup, CarSetup> _unsaved = [];
    /// <summary>A new setup → the name of the game default it was started from (its surfaces can be changed since).</summary>
    readonly Dictionary<CarSetup, string> _startedFrom = [];
    /// <summary>Setups made from a game default this session and not saved yet.</summary>
    readonly HashSet<CarSetup> _new = [];
    (string car, string name)? _reselect;
    /// <summary>Default setup → setting → the player's setup a value missing from the game data was taken from.</summary>
    readonly Dictionary<CarSetup, Dictionary<string, string>> _filled = [];
    Dictionary<string, SetupRow> _rows = [];

    public SetupsViewModel(ContentViewModel content, Func<bool> gameRunning, LauncherSettings settings)
    {
        _content = content;
        _gameRunning = gameRunning;
        _settings = settings;
        content.SetupLabelsLoaded += l => { _labels = l; Fill(Selected?.Setup); };
        content.Loaded += () => { _carOf = null; Fill(Selected?.Setup); }; // car and stage names arrived
        content.NamesChanged += () => Fill(Selected?.Setup);
        content.FavoritesChanged += cars => { if (cars) OnFavorites(); };
    }

    public ObservableCollection<SetupCarItem> Cars { get; } = [];
    public SetupItem? Selected { get; private set; }
    public bool HasSetups => Cars.Count > 0;
    public bool NoSetups => Cars.Count == 0;
    public bool HasSelected => Selected != null;
    public string Status { get; set { field = value; Raise(); } } = "";
    public string PathText => L.F("Stored in {0}", CarSetupFile.DefaultPath);
    public string CountText => _file == null ? "" :
        L.F("{0} saved", _file.Setups.Count - _new.Count) + (_labels is { Defaults.Count: > 0 } l ? L.F(" · game defaults for {0} cars", l.Defaults.Count) : "");
    public string ReadOnlyText => _file is { CanWrite: false }
        ? L.T("This save has a layout the launcher doesn't fully understand: setups are shown but can't be changed here.") : "";

    // --- the selected setup ---
    public string SelName => Selected?.Setup.Name ?? "";
    public string SelCarUpper => SelCar.ToUpper(CultureInfo.CurrentCulture);
    public string SelCar => Selected == null ? "" : CarName(Selected.Setup.Car);
    public string SelStage => Selected == null ? "" : StageName(Selected.Setup.Track);
    public bool SelIsUser => Selected is { IsDefault: false };
    public bool SelIsDefault => Selected is { IsDefault: true };
    public string SelMeta => Selected == null ? "" : Selected.IsDefault
        ? L.F("The game's default {0} setup for this car, from its presets. Change a value to start a new setup from it.", Selected.Setup.Surfaces.FirstOrDefault() is { } fs ? _content.SurfaceName(fs) : "")
        : Selected.IsNew ? L.T("Made from a game default. Not in the game's save until you press Save.")
        : string.Join("  ·  ", new[]
    {
        Selected.Setup.Author != "" ? L.F("by {0}", Selected.Setup.Author) : "",
        Selected.Setup.Saved?.ToString("d MMM yyyy, HH:mm", CultureInfo.CurrentCulture) ?? "",
        Selected.Setup.GameVersion != "" ? L.F("game {0}", Selected.Setup.GameVersion) : "",
    }.Where(t => t != ""));
    public string SelSurfaces => Selected == null ? "" : List(Selected.Setup.Surfaces.Select(_content.SurfaceName));
    public string SelWeathers => Selected == null ? "" : List(Selected.Setup.Weathers.Select(WeatherName));
    public string SelTags => Selected == null ? "" : List(Selected.Setup.Tags.Select(TagName));

    // --- surfaces, weather and tags: ticked as on the game's "save new preset" box (at most 5 of each) ---
    const int MostMarks = 5;
    static readonly string[] Surfaces = ["Gravel", "Tarmac", "Snow"]; // DT_SurfaceTypes
    static readonly string[] Weathers = // DT_WeatherTypes
        ["Clear", "LightClouds", "HeavyClouds", "LightRain", "HeavyRain", "Storm", "LightFog", "HeavyFog", "LightSnow", "HeavySnow", "Blizzard"];
    public IReadOnlyList<SetupMark> SurfaceMarks { get; private set; } = [];
    public IReadOnlyList<SetupMark> WeatherMarks { get; private set; } = [];
    public IReadOnlyList<SetupMark> TagMarks { get; private set; } = [];
    public bool CanMark => Selected != null && _file is { CanWrite: true };

    void BuildMarks()
    {
        SurfaceMarks = Marks(Surfaces, _content.SurfaceName, s => s.Surfaces);
        WeatherMarks = Marks(Weathers, WeatherName, s => s.Weathers);
        TagMarks = Marks(_labels?.Tags.Select(t => t.Key) ?? [], TagName, s => s.Tags);
        foreach (var n in new[] { nameof(SurfaceMarks), nameof(WeatherMarks), nameof(TagMarks), nameof(CanMark) }) Raise(n);
    }

    /// <summary>The game's choices, then any the setup has that the game doesn't list.</summary>
    IReadOnlyList<SetupMark> Marks(IEnumerable<string> known, Func<string, string> name, Func<CarSetup, List<string>> of)
    {
        if (Selected == null) return [];
        var all = known.ToList();
        all.AddRange(of(Selected.Setup).Where(x => !all.Contains(x, StringComparer.OrdinalIgnoreCase)));
        return all.Select(k => new SetupMark(name(k), () => Selected != null && of(Selected.Setup).Contains(k, StringComparer.OrdinalIgnoreCase),
            on => Mark(of, k, all, on))).ToList();
    }

    void Mark(Func<CarSetup, List<string>> of, string key, List<string> order, bool on)
    {
        if (Selected == null) return;
        if (on && of(Selected.Setup).Count >= MostMarks) { Status = L.F("The game takes {0} of these at most.", MostMarks); return; }
        if (StartEdit() is not { } s) return;
        var list = of(s);
        if (on) list.Add(key); else list.RemoveAll(x => x.Equals(key, StringComparison.OrdinalIgnoreCase));
        list.Sort((a, b) => order.FindIndex(o => o.Equals(a, StringComparison.OrdinalIgnoreCase)) - order.FindIndex(o => o.Equals(b, StringComparison.OrdinalIgnoreCase)));
        EndEdit(s);
        foreach (var n in new[] { nameof(SelSurfaces), nameof(SelWeathers), nameof(SelTags) }) Raise(n);
    }

    static string WeatherName(string row) => row switch
    {
        "Clear" => L.T("Clear"), "LightClouds" => L.T("Light clouds"), "HeavyClouds" => L.T("Heavy clouds"),
        "LightRain" => L.T("Light rain"), "HeavyRain" => L.T("Heavy rain"), "Storm" => L.T("Storm"),
        "LightFog" => L.T("Light fog"), "HeavyFog" => L.T("Heavy fog"), "LightSnow" => L.T("Light snow"),
        "HeavySnow" => L.T("Heavy snow"), "Blizzard" => L.T("Blizzard"), _ => Split(row),
    };
    string TagName(string row) => _labels?.Tags.FirstOrDefault(t => t.Key.Equals(row, StringComparison.OrdinalIgnoreCase)).Value ?? Split(row.Replace("_Tag", ""));

    // --- the tabs ---
    public IReadOnlyList<SetupTab> Tabs { get; private set; } = [];
    public SetupTab? Tab { get; private set; }
    string _tabId = "Gearbox";
    /// <summary>The setting under the mouse (or being typed in): the description pane shows it.</summary>
    public SetupRow? Hovered { get; set { if (field == value) return; field = value; Raise(); Raise(nameof(HasHovered)); } }
    public bool HasHovered => Hovered != null;

    // the car between the boxes: the game's own pictures of it, from above and from the side
    Bitmap? _carTop, _carSide;
    int _carRun;
    string? _carOf;
    public Bitmap? CarPicture => Tab is { CarFromAbove: true } ? _carTop ?? _carSide : _carSide ?? _carTop;
    /// <summary>The car from the side, blurred: behind the page, as the game has the car itself there.</summary>
    public Bitmap? CarBlur { get; private set { field = value; Raise(); } }
    async Task LoadCarAsync(string? row)
    {
        var card = row == null ? null : _content.AllCars.FirstOrDefault(c => string.Equals(c.Row, row, StringComparison.OrdinalIgnoreCase));
        if (_carOf != null && _carOf == row) return;
        var run = ++_carRun;
        _carOf = card == null ? null : row;
        _carTop = _carSide = null;
        CarBlur = null;
        Raise(nameof(CarPicture));
        if (card?.Car is not { } car) return;
        ContentImage? Of(string kind) => car.Images.FirstOrDefault(i => i.Kind.EndsWith(kind, StringComparison.OrdinalIgnoreCase));
        var side = (Of("Left") ?? Of("Car")) is { } l ? await _content.LoadImageAsync(l, 640) : null;
        var top = Of("Top") is { } t ? await _content.LoadImageAsync(t, 640) : null;
        if (run != _carRun) return;
        (_carTop, _carSide) = (top, side);
        Raise(nameof(CarPicture));
        if ((side ?? top) is not { } sharp) return;
        Bitmap? blur = null;
        try { blur = await Task.Run(() => ContentViewModel.Blurred(sharp)); }
        catch (Exception ex) { App.LogError(ex); } // no backdrop then
        if (run == _carRun) CarBlur = blur;
    }

    /// <summary>The tab last opened; it changes only when another one is, not when the tabs are built again.</summary>
    public string OpenedTab => _tabId;
    void ShowTab(SetupTab? tab)
    {
        Tab = tab;
        if (tab != null && tab.Id != _tabId) { _tabId = tab.Id; Raise(nameof(OpenedTab)); }
        foreach (var t in Tabs) t.IsOn = t == tab;
        Hovered = null;
        Raise(nameof(Tab)); Raise(nameof(CarPicture));
    }

    /// <summary>The game's setup page (DA_CarSetup, WB_…Layout): its tabs in order, whether the car is seen from above, and
    /// the boxes left of it, in the middle and right of it, from the top down.</summary>
    static readonly (string Id, bool Top, string[] Left, string[] Middle, string[] Right)[] Layout =
    [
        ("Gearbox", false, ["GearboxMain", "GearboxGears"], [], []),
        ("Suspensions", true, ["FrontLeft", "RearLeft"], [], ["FrontRight", "RearRight"]),
        ("Dampers", true, ["FrontLeft", "RearLeft"], [], ["FrontRight", "RearRight"]),
        ("Axles", false, ["Front"], [], ["Rear"]),
        ("Differentials", false, ["Front"], ["Centre"], ["Rear"]),
        ("Wheels", true, ["FrontLeft", "RearLeft"], ["Steering"], ["FrontRight", "RearRight"]),
        ("Brakes", false, ["FrontLeft", "RearLeft"], ["BrakesMain"], ["FrontRight", "RearRight"]),
        ("Other", false, ["Lights"], ["Aerodynamic"], ["Electronic"]),
    ];

    // --- "Setup for": the surface whose ranges (the car's base ranges with that surface's overrides) and defaults apply ---
    CarSetupRanges? CarRanges => Selected == null ? null : _labels?.Ranges.GetValueOrDefault(Selected.Setup.Car);
    public IReadOnlyList<string> RangeSurfaces { get; private set; } = [];
    public IReadOnlyList<string> RangeSurfaceNames => RangeSurfaces.Select(s => s == "Base" ? L.T("Base") : _content.SurfaceName(s)).ToList();
    public int RangeIndex
    {
        get;
        set
        {
            if (field == value) return;
            field = value; Raise();
            var surf = RangeSurface;
            // a game default is for one surface: picking another shows that surface's default instead
            if (!_selecting && surf != null && Selected is { IsDefault: true } d && !d.Setup.Surfaces.Contains(surf)
                && Cars.SelectMany(c => c.Setups).FirstOrDefault(i => i.IsDefault && i.Setup.Car == d.Setup.Car
                    && i.Setup.Surfaces.Contains(surf)) is { } other)
            {
                Avalonia.Threading.Dispatcher.UIThread.Post(() => SelectItem(other));
                return;
            }
            var defs = DefaultsFor(surf);
            foreach (var r in _rows.Values)
            {
                r.Range = CarRanges?.For(r.Key, surf);
                r.DefaultSurface = surf == null ? "" : _content.SurfaceName(surf);
                r.DefaultRaw = defs?.GetValueOrDefault(r.Key);
            }
            UpdateOptions();
            Raise(nameof(OutOfRangeText));
        }
    }
    bool _selecting;

    /// <summary>The game's defaults for the selected car on a surface, straight from the game data (no gaps filled).</summary>
    Dictionary<string, string?>? DefaultsFor(string? surface) =>
        Selected == null || surface == null ? null
        : _labels?.Defaults.GetValueOrDefault(Selected.Setup.Car)?.GetValueOrDefault(surface) is { } l
            ? l.GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase)
            : null;
    string? RangeSurface => RangeIndex >= 0 && RangeIndex < RangeSurfaces.Count ? RangeSurfaces[RangeIndex] : null;
    public bool HasRanges => RangeSurfaces.Count > 0;
    public string RangeNote => Selected == null ? "" : _labels == null ? L.T("Ranges load with cars and stages.")
        : CarRanges == null ? L.T("The game data has no ranges for this car (a mod car?): values can be changed without limits.")
        : "";
    public string OutOfRangeText
    {
        get
        {
            var n = _rows.Values.Count(r => r.OutOfRange);
            return n == 0 ? "" : L.F(n == 1 ? "{0} value is outside the game's range for {1}" : "{0} values are outside the game's range for {1}", n, RangeSurface is { } rs ? _content.SurfaceName(rs) : L.T("this car"));
        }
    }

    /// <summary>Edit left and right together (the pairs the game lists as symmetrical).</summary>
    public bool LinkSides { get; set { field = value; Raise(); } } = true;

    // --- unsaved value edits ---
    public bool HasUnsaved => _unsaved.Count > 0 || _new.Count > 0;
    public string UnsavedText
    {
        get
        {
            var changed = _unsaved.Keys.Count(k => !_new.Contains(k));
            var parts = new List<string>();
            if (_new.Count > 0) parts.Add(L.N(_new.Count, "{0} new setup", "{0} new setups"));
            if (changed > 0) parts.Add(L.N(changed, "changes in {0} setup", "changes in {0} setups"));
            return parts.Count == 0 ? "" : L.F("Unsaved: {0} — nothing is written until you press Save.", string.Join(", ", parts));
        }
    }
    public ICommand SaveEdits => new Command(DoSaveEdits);
    public ICommand DiscardEdits => new Command(DoDiscardEdits);

    public string RenameText { get; set { field = value; Raise(); } } = "";
    public bool ConfirmDelete { get; set { field = value; Raise(); Raise(nameof(DeleteText)); } }
    public string DeleteText => ConfirmDelete ? L.T("Click again to delete") : L.T("Delete");

    public ICommand Reload => new Command(() =>
    {
        if (HasUnsaved) { Status = L.T("Save or discard your changes first."); return; }
        ReloadSave(); Status = _file == null ? Status : L.T("Read again.");
    });
    public ICommand Rename => new Command(DoRename);
    public ICommand Duplicate => new Command(DoDuplicate);
    public ICommand Delete => new Command(DoDelete);
    public ICommand OpenFolder => new Command(() =>
    {
        var dir = Path.GetDirectoryName(CarSetupFile.DefaultPath)!;
        if (Directory.Exists(dir))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
    });

    /// <summary>Reads the setup save again (page opened, game closed, refresh). Unsaved edits are kept: then the file
    /// isn't re-read (Save refuses if the game changed it meanwhile).</summary>
    public void ReloadSave()
    {
        if (HasUnsaved)
        {
            if (_gameRunning() || (_file?.FilePath is { } p && File.Exists(p) && File.GetLastWriteTimeUtc(p) != _file.WrittenUtc))
                Status = L.T("The setup save changed on disk while you have unsaved edits: Save will refuse; Discard reads the new file.");
            return;
        }
        _file = CarSetupFile.TryLoad(CarSetupFile.DefaultPath, out var err);
        if (_file == null) Status = err ?? "";
        Fill(Selected?.Setup);
    }

    void Fill(CarSetup? keep)
    {
        var keepCar = keep?.Car;
        var keepName = keep?.Name;
        Cars.Clear();
        var pictures = new List<(SetupCarItem Car, ContentImage Image)>();
        SetupItem? pick = null;
        _filled.Clear();
        var userCars = _file?.Setups.Select(s => s.Car).Distinct(StringComparer.OrdinalIgnoreCase).ToList() ?? [];
        var allCars = userCars.Concat((_labels?.Defaults.Keys ?? Enumerable.Empty<string>()).Where(c => !userCars.Contains(c, StringComparer.OrdinalIgnoreCase)))
            .OrderBy(c => userCars.Contains(c, StringComparer.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(c => CarName(c), StringComparer.CurrentCultureIgnoreCase).ToList();
        if (_file != null || allCars.Count > 0)
        {
            foreach (var carRow in allCars)
            {
                var items = new List<SetupItem>();
                foreach (var s in (_file?.ForCar(carRow) ?? []).OrderBy(s => s.Name, StringComparer.CurrentCultureIgnoreCase))
                {
                    SetupItem? it = null;
                    it = new SetupItem { Setup = s, StageText = StageName(s.Track), Select = new Command(() => SelectItem(it!)),
                        IsEdited = _unsaved.ContainsKey(s), IsNew = _new.Contains(s) };
                    items.Add(it);
                    if (s == keep || (pick == null && string.Equals(s.Car, keepCar, StringComparison.OrdinalIgnoreCase) && s.Name == keepName)) pick = it;
                }
                foreach (var surface in _labels?.Defaults.GetValueOrDefault(carRow)?.Keys ?? Enumerable.Empty<string>())
                {
                    var d = BuildDefault(carRow, surface);
                    SetupItem? it = null;
                    it = new SetupItem { Setup = d, StageText = "", Select = new Command(() => SelectItem(it!)), IsDefault = true };
                    items.Add(it);
                    if (keep != null && keep.Ticks == 0 && !(_file?.Setups.Contains(keep) ?? false)
                        && string.Equals(keep.Car, carRow, StringComparison.OrdinalIgnoreCase) && keep.Name == d.Name) pick = it;
                }
                var card = _content.AllCars.FirstOrDefault(c => string.Equals(c.Row, carRow, StringComparison.OrdinalIgnoreCase));
                var car = new SetupCarItem
                {
                    Row = carRow, Title = CarName(carRow), Subtitle = card?.Subtitle ?? (card == null ? L.T("Car not in the game's list") : ""),
                    Brand = card?.Car?.ManufacturerName ?? "",
                    Class = card?.Car?.ClassName ?? "", ClassOrder = card?.Car?.ClassOrder ?? int.MaxValue,
                    HasUserSetups = userCars.Contains(carRow, StringComparer.OrdinalIgnoreCase), IsFavorite = card?.IsFavorite == true,
                    SearchText = $"{card?.SearchText} {CarName(carRow)} {carRow} {string.Join(" ", items.Where(i => i.IsUser).Select(i => i.Name))}",
                    Setups = items, Bitmap = card?.Bitmap,
                };
                car.Toggle = new Command(() => OpenCar(car.IsOpen ? null : car));
                Cars.Add(car);
                if (car.Bitmap == null && card?.Image is { } img) pictures.Add((car, img));
            }
        }
        _ = LoadPicturesAsync(pictures);
        if (_reselect is { } re)
        {
            pick = Cars.Where(c => string.Equals(c.Row, re.car, StringComparison.OrdinalIgnoreCase))
                .SelectMany(c => c.Setups).FirstOrDefault(i => i.IsDefault && i.Setup.Name == re.name) ?? pick;
            _reselect = null;
        }
        ApplySort();
        ApplySearch();
        Raise(nameof(HasSetups)); Raise(nameof(NoSetups)); Raise(nameof(CountText)); Raise(nameof(ReadOnlyText));
        RaiseUnsaved();
        SelectItem(pick ?? Cars.FirstOrDefault()?.Setups.FirstOrDefault());
    }

    int _pictureRun;
    /// <summary>The cars' small pictures, one after another (asked for all at once, they were all decoded at the same time).</summary>
    async Task LoadPicturesAsync(List<(SetupCarItem Car, ContentImage Image)> pictures)
    {
        var run = ++_pictureRun;
        foreach (var (car, image) in pictures)
        {
            var bmp = await _content.LoadImageAsync(image, 160);
            if (run != _pictureRun) return; // the list was filled again
            car.Bitmap = bmp;
        }
    }

    // --- how the cars are sorted (saved): the player's setups first, or by manufacturer, name, favorites, class ---
    public IReadOnlyList<ChoiceItem> SortChoices => field ??=
    [
        Sort(L.T("Your setups first"), null), Sort(L.T("Manufacturer"), "Brand"), Sort(L.T("Name"), "Name"),
        Sort(L.T("Favorites"), "Favorites"), Sort(L.T("Class"), "Class"),
    ];
    public string SortTip => L.F("Sorted by: {0}", SortChoices.FirstOrDefault(c => c.IsOn)?.Label ?? SortChoices[0].Label);

    ChoiceItem Sort(string label, string? by) => new(label, () => _settings.SetupsSort == by, () =>
    {
        _settings.SetupsSort = by;
        try { _settings.Save(); } catch { }
        foreach (var c in SortChoices) c.RaiseOn();
        Raise(nameof(SortTip));
        ApplySort();
    });

    void ApplySort()
    {
        var name = StringComparer.CurrentCultureIgnoreCase;
        var sorted = (_settings.SetupsSort switch
        {
            "Brand" => Cars.OrderBy(c => c.Brand == "").ThenBy(c => c.Brand, name),
            "Name" => Cars.OrderBy(c => 0),
            "Favorites" => Cars.OrderBy(c => !c.IsFavorite),
            "Class" => Cars.OrderBy(c => c.Class == "").ThenBy(c => c.ClassOrder).ThenBy(c => c.Class, name),
            _ => Cars.OrderBy(c => !c.HasUserSetups),
        }).ThenBy(c => c.Title, name).ToList();
        for (var i = 0; i < sorted.Count; i++)
            if (Cars[i] != sorted[i]) Cars.Move(Cars.IndexOf(sorted[i]), i);
    }

    void OnFavorites()
    {
        foreach (var c in Cars) c.IsFavorite = _settings.FavoriteCars.Contains(c.Row, StringComparer.OrdinalIgnoreCase);
        if (_settings.SetupsSort == "Favorites") ApplySort();
    }

    /// <summary>The search box over the cars: every word typed must be in the car's names, brand, class or setups.</summary>
    public string CarSearch { get; set { field = value ?? ""; Raise(); ApplySearch(); } } = "";
    public bool NothingFound => Cars.Count > 0 && Cars.All(c => !c.IsShown);
    void ApplySearch()
    {
        foreach (var c in Cars) c.IsShown = TextSearch.Matches(c.SearchText, CarSearch);
        Raise(nameof(NothingFound));
    }

    /// <summary>Unfolds one car's setups and folds the others (null: folds them all).</summary>
    void OpenCar(SetupCarItem? car)
    {
        foreach (var c in Cars) c.IsOpen = c == car;
    }

    /// <summary>Opens a setup of the player's (the global search).</summary>
    public void Show(string car, string name)
    {
        CarSearch = "";
        if (Cars.Where(c => c.Row.Equals(car, StringComparison.OrdinalIgnoreCase)).SelectMany(c => c.Setups)
                .FirstOrDefault(i => i.IsUser && i.Name == name) is { } it) SelectItem(it);
    }

    void SelectItem(SetupItem? it)
    {
        if (it != null && Cars.FirstOrDefault(c => c.Setups.Contains(it)) is { IsOpen: false } owner) OpenCar(owner);
        if (Selected != null) Selected.IsSelected = false;
        Selected = it;
        if (it != null) it.IsSelected = true;
        ConfirmDelete = false;
        RenameText = it?.Setup.Name ?? "";
        _selecting = true;

        // Setup for: the surfaces the game has presets for; start on the stage's surface, else the setup's first.
        RangeSurfaces = it == null || CarRanges == null ? [] :
            (_labels!.PresetSurfaces.GetValueOrDefault(it.Setup.Car) ?? []).ToList() is { Count: > 0 } l ? l : ["Base"];
        var stageSurface = it == null ? "" : StageSurface(it.Setup.Track);
        var start = RangeSurfaces.ToList().FindIndex(s => stageSurface.Contains(s, StringComparison.OrdinalIgnoreCase));
        if (start < 0 && it != null) start = RangeSurfaces.ToList().FindIndex(s => it.Setup.Surfaces.Contains(s, StringComparer.OrdinalIgnoreCase));
        RangeIndex = -1; // force the setter below to run (the box resets its index when its list changes: set it after)
        Raise(nameof(RangeSurfaces)); Raise(nameof(RangeSurfaceNames)); Raise(nameof(HasRanges)); Raise(nameof(RangeNote));

        foreach (var p in new[] { nameof(Selected), nameof(HasSelected), nameof(SelName), nameof(SelCar), nameof(SelCarUpper), nameof(SelStage),
                     nameof(SelMeta), nameof(SelSurfaces), nameof(SelWeathers), nameof(SelTags), nameof(SelIsUser), nameof(SelIsDefault) })
            Raise(p);
        BuildMarks();
        BuildSections();
        _ = LoadCarAsync(it?.Setup.Car);
        RangeIndex = Math.Max(0, start);
        _selecting = false;
        if (RangeSurfaces.Count == 0) Raise(nameof(OutOfRangeText));
    }

    void BuildSections()
    {
        var s = Selected?.Setup;
        var defs = DefaultsFor(RangeSurface);
        var tabs = new List<SetupTab>();
        var rows = new Dictionary<string, SetupRow>();
        var saved = s != null && _unsaved.TryGetValue(s, out var orig) ? orig : null;
        var editable = _file is { CanWrite: true };
        var filled = s != null ? _filled.GetValueOrDefault(s) : null;
        if (s != null)
        {
            var keys = s.Values.Select(v => v.Key).ToList();
            var groups = keys.GroupBy(k => k.Split('.')[0], StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);
            // the game's tabs, then any part of a setup it has no tab for
            foreach (var (id, top, left, middle, right) in Layout.Concat(groups.Keys.Where(k => !Layout.Any(l => l.Id.Equals(k, StringComparison.OrdinalIgnoreCase)))
                         .Select(k => (Id: k, Top: false, Left: Array.Empty<string>(), Middle: Array.Empty<string>(), Right: Array.Empty<string>()))))
            {
                var tabRows = (groups.GetValueOrDefault(id) ?? []).Select(k =>
                {
                    var parts = k.Split('.');
                    var leaf = parts[^1];
                    var lab = _labels?.Values.GetValueOrDefault(leaf);
                    var name = lab?.Name ?? Split(leaf);
                    var range = CarRanges?.For(k, RangeSurface);
                    var kind = lab?.Kind is { } lk and not SetupValueKind.Unknown ? lk : range?.Kind ?? SetupValueKind.Unknown;
                    var value = s.Get(k);
                    var row = new SetupRow
                    {
                        Owner = this, Key = k, Label = name, Kind = kind, Unit = lab?.Unit ?? "",
                        Tip = lab?.Description is { Length: > 0 } d ? d : null,
                        Editable = editable && value != null,
                        FilledFrom = filled?.GetValueOrDefault(k) ?? "",
                        Range = range,
                        Saved = saved?.Get(k) ?? value ?? "",
                        DefaultSurface = RangeSurface is { } ds ? _content.SurfaceName(ds) : "",
                    };
                    row.SetRaw(value ?? "");
                    if (kind == SetupValueKind.List) row.SetOptions(_labels?.OptionsFor(s.Car, k, RangeSurface, s.Get) ?? []);
                    row.DefaultRaw = defs?.GetValueOrDefault(k);
                    rows[k] = row;
                    return row;
                }).ToList();
                static string BoxOf(SetupRow r) => r.Key.Split('.') is { Length: > 2 } p ? p[1] : "";
                IReadOnlyList<SetupBox> Boxes(IEnumerable<string> ids) => ids
                    .Select(b => new SetupBox { Title = b == "" ? GroupName(id) : GroupName(b), Rows = tabRows.Where(r => BoxOf(r).Equals(b, StringComparison.OrdinalIgnoreCase)).ToList() })
                    .Where(b => b.Rows.Count > 0).ToList();
                // boxes the game's page has no place for go on the left, under the others
                var rest = tabRows.Select(BoxOf).Distinct(StringComparer.OrdinalIgnoreCase)
                    .Where(b => !left.Concat(middle).Concat(right).Contains(b, StringComparer.OrdinalIgnoreCase));
                tabs.Add(new SetupTab(id, GroupName(id), top, ShowTab)
                {
                    About = _labels?.GroupTexts.GetValueOrDefault(id) is { Length: > 0 } about ? about : L.T("Point at a setting to see what it does."),
                    Left = Boxes(left.Concat(rest)), Middle = Boxes(middle), Right = Boxes(right),
                    EmptyText = L.T("Not available for this car"),
                });
            }
        }
        _rows = rows;
        Tabs = tabs;
        Raise(nameof(Tabs)); Raise(nameof(OutOfRangeText));
        MarkTabs();
        ShowTab(tabs.FirstOrDefault(t => t.Id == _tabId) ?? tabs.FirstOrDefault());
    }

    /// <summary>A dot on the tabs with a changed value.</summary>
    void MarkTabs()
    {
        foreach (var t in Tabs) t.HasChanges = _rows.Values.Any(r => r.Changed && r.Key.StartsWith(t.Id + ".", StringComparison.OrdinalIgnoreCase));
    }

    // --- value edits (kept in memory until Save) ---

    /// <summary>A row's new value: snapped to the game's step, kept inside the known bounds, and copied to the other
    /// side when sides are linked. A value typed by hand outside the range is refused.</summary>
    public void Edit(SetupRow row, double v, bool byHand = false)
    {
        if (Selected == null || !row.Editable) return;
        if (byHand && row.Range is { } rg && (v < rg.Min - 1e-9 || v > rg.Max + 1e-9))
        {
            Status = L.F("{0} is outside the range for {1} ({2}): not changed.", (v + SetupLabels.ShownFrom(row.Key)).ToString("0.######", CultureInfo.CurrentCulture), row.Label, row.RangeText);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => row.SetRaw(row.Raw)); // put the box back
            return;
        }
        var text = Format(row, Snap(row.Range, v, row.Kind));
        if (text == row.Raw) return;
        if (StartEdit() is not { } setup) { row.SetRaw(row.Raw); return; }
        Apply(setup, row, text);
        if (PartnerOf(row) is { } partner)
            Apply(setup, partner, Format(partner, Snap(partner.Range, v, partner.Kind)));
        EndEdit(setup);
    }

    /// <summary>A part or gear picked. A new disc or caliper takes along what goes on it when that no longer fits.</summary>
    public void Pick(SetupRow row, SetupOption option)
    {
        if (Selected == null || !row.Editable || option.Raw == row.Raw) return;
        if (StartEdit() is not { } s) { row.SetRaw(row.Raw); return; }
        Set(row);
        if (PartnerOf(row) is { } partner && partner.Options.Any(o => o.Raw == option.Raw)) Set(partner);
        UpdateOptions();
        EndEdit(s);

        void Set(SetupRow r)
        {
            var follow = _labels?.Follow(r.Key, option.Raw, s.Get) ?? [];
            Apply(s, r, option.Raw);
            foreach (var (key, raw) in follow)
                if (_rows.TryGetValue(key, out var on)) Apply(s, on, raw);
        }
    }

    void UpdateOptions()
    {
        if (Selected?.Setup is not { } s || _labels == null) return;
        foreach (var r in _rows.Values.Where(r => r.Kind == SetupValueKind.List)) r.SetOptions(_labels.OptionsFor(s.Car, r.Key, RangeSurface, s.Get));
    }

    /// <summary>The other side's row, when sides change together.</summary>
    SetupRow? PartnerOf(SetupRow row) =>
        LinkSides && _labels?.Partner(row.Key) is { } pk && _rows.TryGetValue(pk, out var partner) && partner.Editable ? partner : null;

    /// <summary>The setup an edit goes to (a game default becomes a new setup first); null when it can't be edited.</summary>
    CarSetup? StartEdit()
    {
        var s = Selected!.Setup;
        if (Selected.IsDefault)
        {
            if (StartFromDefault(Selected) is not { } draft) return null;
            s = draft;
        }
        if (!_unsaved.ContainsKey(s)) _unsaved[s] = s.Clone();
        return s;
    }

    void EndEdit(CarSetup s)
    {
        if (!_new.Contains(s) && SameEdits(_unsaved[s], s)) _unsaved.Remove(s); // edited back to what's saved
        Selected!.IsEdited = _unsaved.ContainsKey(s);
        RaiseUnsaved();
        MarkTabs();
        Raise(nameof(OutOfRangeText));
    }

    static bool SameEdits(CarSetup a, CarSetup b) => a.Values.SequenceEqual(b.Values) && a.Surfaces.SequenceEqual(b.Surfaces)
        && a.Weathers.SequenceEqual(b.Weathers) && a.Tags.SequenceEqual(b.Tags);

    static void Apply(CarSetup s, SetupRow row, string text)
    {
        var i = s.Values.FindIndex(x => x.Key == row.Key);
        if (i >= 0) s.Values[i] = new(row.Key, text);
        row.SetRaw(text);
    }

    static double Snap(SetupRange? r, double v, SetupValueKind kind) =>
        SetupValue.Snap(v, r?.Min, r?.Max, r?.Step, kind == SetupValueKind.Integer);

    /// <summary>Whole numbers (and on/off, and values the game stored without decimals) stay whole.</summary>
    static string Format(SetupRow row, double v) => SetupValue.Format(v,
        row.Kind is SetupValueKind.Integer or SetupValueKind.Bool || (row.Raw.Length > 0 && !row.Raw.Contains('.')));

    void RaiseUnsaved() { Raise(nameof(HasUnsaved)); Raise(nameof(UnsavedText)); Raise(nameof(CountText)); }

    static string DefaultName(string surface) => $"{surface} default";

    /// <summary>The game's default for a surface. Values the game data doesn't give are taken from the player's most
    /// recent setup of the car when there is one (and noted), else left empty.</summary>
    CarSetup BuildDefault(string car, string surface)
    {
        var d = new CarSetup { Car = car, Name = DefaultName(surface), Surfaces = [surface] };
        var mine = _file?.ForCar(car).Where(x => !_new.Contains(x)).OrderByDescending(x => x.Ticks).ToList() ?? [];
        var from = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in _labels!.Defaults[car][surface])
        {
            var val = v;
            if (val == null && mine.FirstOrDefault(x => !string.IsNullOrEmpty(x.Get(k))) is { } src)
            {
                val = src.Get(k);
                from[k] = src.Name;
            }
            d.Values.Add(new(k, val ?? ""));
        }
        if (from.Count > 0) _filled[d] = from;
        return d;
    }

    /// <summary>First change to a game default: a new setup (in memory, dropped on Discard) takes its place.</summary>
    CarSetup? StartFromDefault(SetupItem it)
    {
        if (_file == null) { Status = L.T("There is no setup save yet: save one setup in the game first, then new setups can be added here."); return null; }
        if (!_file.CanWrite) { Status = ReadOnlyText; return null; }
        var latest = _file.Setups.Where(x => !_new.Contains(x)).OrderByDescending(x => x.Ticks).FirstOrDefault();
        var d = it.Setup.Clone();
        d.Name = $"{d.Surfaces.FirstOrDefault() ?? "Game"} from default"; // Add() makes it unique per car
        d.Ticks = DateTime.Now.Ticks;
        // Fields the game writes that the launcher can't work out: copied from the newest setup the game saved.
        d.GameVersion = latest?.GameVersion ?? "";
        if (latest != null) { d.Unknown1 = latest.Unknown1; d.Unknown2 = latest.Unknown2; d.Unknown3 = latest.Unknown3; }
        var draft = _file.Add(d);
        if (_filled.TryGetValue(it.Setup, out var f)) _filled[draft] = f;
        _new.Add(draft);
        _startedFrom[draft] = it.Setup.Name;
        _unsaved[draft] = draft.Clone();
        it.Setup = draft;
        it.IsDefault = false;
        it.IsNew = true;
        it.RaiseName();
        RenameText = draft.Name;
        foreach (var p in new[] { nameof(SelName), nameof(SelMeta), nameof(SelIsUser), nameof(SelIsDefault) }) Raise(p);
        return draft;
    }

    /// <summary>New setups can't go to the game with a value missing: the settings still empty, by name.</summary>
    List<string> MissingInNew() =>
        _new.SelectMany(n => n.Values.Where(v => v.Value == "").Select(v => $"{n.Name}: {RowLabel(v.Key)}")).ToList();

    string RowLabel(string key)
    {
        var parts = key.Split('.');
        var name = _labels?.Values.GetValueOrDefault(parts[^1])?.Name ?? Split(parts[^1]);
        return parts.Length > 2 && !parts[1].EndsWith("Main", StringComparison.Ordinal) ? $"{GroupName(parts[1])} {name}" : name;
    }

    void DoSaveEdits()
    {
        if (!HasUnsaved || !CanChange(out var file)) return;
        var n = _unsaved.Keys.Union(_new).Count();
        if (Write(file, L.N(n, "Saved {0} setup.", "Saved {0} setups."), isSave: true))
            Fill(Selected?.Setup);
    }

    void DoDiscardEdits()
    {
        foreach (var (s, was) in _unsaved)
        {
            s.Values.Clear(); s.Values.AddRange(was.Values);
            s.Surfaces = [.. was.Surfaces]; s.Weathers = [.. was.Weathers]; s.Tags = [.. was.Tags];
        }
        // a discarded new setup goes back to the default it came from
        if (Selected is { IsNew: true } sel) _reselect = (sel.Setup.Car, _startedFrom.GetValueOrDefault(sel.Setup) ?? "");
        foreach (var n in _new) _file?.Setups.Remove(n);
        _unsaved.Clear();
        _new.Clear();
        Status = L.T("Changes discarded.");
        ReloadSave();
    }

    // --- changes written at once (only while the game is closed) ---

    bool CanChange(out CarSetupFile file)
    {
        file = _file!;
        if (_file == null) { Status = L.T("No setup save read."); return false; }
        if (_gameRunning()) { Status = L.T("Close the game first: it keeps its setups in memory and would write over the change."); return false; }
        if (!_file.CanWrite) { Status = ReadOnlyText; return false; }
        return true;
    }

    /// <param name="isSave">Save itself (its message already says the edits were saved).</param>
    /// <param name="deleted">a setup this write takes out: its own edits aren't saved</param>
    bool Write(CarSetupFile file, string done, bool isSave = false, CarSetup? deleted = null)
    {
        var withEdits = _unsaved.Keys.Union(_new).Any(s => s != deleted) && !isSave;
        if (MissingInNew() is { Count: > 0 } missing)
        {
            Status = L.F("Not saved: the game data has no value for {0}. Set them, or discard the new setup.",
                         string.Join(", ", missing.Take(6)) + (missing.Count > 6 ? "…" : ""));
            return false;
        }
        try
        {
            file.Save();
            _unsaved.Clear();
            _new.Clear();
            Status = done + (withEdits ? L.T(" Your unsaved value changes were saved with it.") : "") +
                     L.T(" The save from before is kept as CarSetupsDataSaveSlot.sav.launcher.prev.");
            RaiseUnsaved();
            return true;
        }
        catch (Exception ex)
        {
            Status = L.F("Not saved: {0}", ex.Message);
            if (!HasUnsaved) ReloadSave(); // drop the in-memory change; with value edits pending, keep them
            return false;
        }
    }

    void DoRename()
    {
        if (Selected is not { IsDefault: false } it || !CanChange(out var file)) return;
        var name = RenameText.Trim();
        if (name == "" || name == it.Setup.Name) { RenameText = it.Setup.Name; return; }
        if (file.Find(it.Setup.Car, name) is { } other && other != it.Setup) { Status = L.F("This car already has a setup called \"{0}\".", name); return; }
        var old = it.Setup.Name;
        it.Setup.Name = name;
        if (Write(file, L.F("Renamed \"{0}\" to \"{1}\".", old, name))) Fill(it.Setup);
        else it.Setup.Name = old;
    }

    void DoDuplicate()
    {
        if (Selected is not { IsDefault: false } it || !CanChange(out var file)) return;
        var copy = file.Add(it.Setup);
        if (Write(file, L.F("Copied to \"{0}\".", copy.Name))) Fill(copy);
        else file.Setups.Remove(copy);
    }

    void DoDelete()
    {
        if (Selected is not { IsDefault: false } it || !CanChange(out var file)) return;
        if (!ConfirmDelete) { ConfirmDelete = true; return; }
        var name = it.Setup.Name;
        var at = file.Setups.IndexOf(it.Setup);
        file.Setups.Remove(it.Setup);
        // a new setup's missing values don't hold back its own deletion; its edits stay listed until the write worked
        var wasNew = _new.Remove(it.Setup);
        if (Write(file, L.F("Deleted \"{0}\".", name), deleted: it.Setup)) Fill(null);
        else
        {
            file.Setups.Insert(at, it.Setup);
            if (wasNew) _new.Add(it.Setup);
            RaiseUnsaved();
        }
    }

    /// <summary>Writes the selected setup (as shown, unsaved changes included) to a shareable .acrsetup file.</summary>
    public void Export(string path)
    {
        if (Selected is not { } it) return;
        if (it.Setup.Values.Any(v => v.Value == "")) { Status = L.T("Not exported: some values aren't in the game data."); return; }
        try
        {
            File.WriteAllText(path, CarSetupFile.ToShareJson(it.Setup));
            Status = L.F("Exported \"{0}\" to {1}.", it.Setup.Name, path);
        }
        catch (Exception ex) { Status = L.F("Export failed: {0}", ex.Message); }
    }

    public string ExportFileName => Selected == null ? "setup" + CarSetupFile.ShareExtension : CarSetupFile.ShareFileName(Selected.Setup);

    /// <summary>Adds setups from .acrsetup files to the game's save (a taken name gets " (2)").</summary>
    public void Import(IReadOnlyList<string> paths)
    {
        if (paths.Count == 0 || !CanChange(out var file)) return;
        var added = new List<CarSetup>();
        var problems = new List<string>();
        foreach (var p in paths)
        {
            try { added.Add(file.Add(CarSetupFile.FromShareJson(File.ReadAllText(p)))); }
            catch (Exception ex) { problems.Add($"{Path.GetFileName(p)}: {ex.Message}"); }
        }
        if (added.Count == 0) { Status = L.T("Nothing imported.") + " " + string.Join("; ", problems); return; }
        var unknown = added.Where(s => !_content.AllCars.Any(c => string.Equals(c.Row, s.Car, StringComparison.OrdinalIgnoreCase)))
            .Select(s => s.Car).Distinct().ToList();
        var msg = L.F("Imported {0}.", string.Join(", ", added.Select(s => "\"" + s.Name + "\""))) +
                  (unknown.Count > 0 ? L.F(" Not a car in the game's list right now: {0}.", string.Join(", ", unknown)) : "") +
                  (problems.Count > 0 ? L.F(" Skipped {0}", string.Join("; ", problems)) : "");
        if (Write(file, msg)) Fill(added[^1]);
        else foreach (var a in added) file.Setups.Remove(a);
    }

    // --- names ---

    string CarName(string row) =>
        _content.AllCars.FirstOrDefault(c => string.Equals(c.Row, row, StringComparison.OrdinalIgnoreCase))?.Title ?? Split(row);

    ContentCard? Stage(string row) =>
        _content.AllStages.FirstOrDefault(c => string.Equals(c.Row, row, StringComparison.OrdinalIgnoreCase))
        ?? _content.AllStages.FirstOrDefault(c => string.Equals(c.TrackRow, row, StringComparison.OrdinalIgnoreCase));

    string StageName(string row)
    {
        if (row == "") return "";
        if (_content.AllStages.FirstOrDefault(c => string.Equals(c.Row, row, StringComparison.OrdinalIgnoreCase)) is { } v)
            return v.Group != "" && v.Group != v.Title ? $"{v.Group} · {v.Title}" : v.Title;
        if (_content.AllStages.FirstOrDefault(c => string.Equals(c.TrackRow, row, StringComparison.OrdinalIgnoreCase)) is { } t)
            return t.Group;
        return Split(row);
    }

    string StageSurface(string row) => row == "" ? "" : Stage(row)?.Surface ?? "";

    string GroupName(string key) => _labels?.Groups.GetValueOrDefault(key) ?? Split(key);

    static string List(IEnumerable<string> items) { var l = items.ToList(); return l.Count == 0 ? L.T("none set") : string.Join(", ", l); }

    /// <summary>"-3.300000" → "-3.3 °"; "(Discs:Skoda_300mm_…)" → "Skoda 300mm …".</summary>
    public string ShowValue(string? v, string? unit)
    {
        if (v == null) return "—";
        if (_labels?.PartNames.GetValueOrDefault(v) is { } part) return part;
        var m = DbRef().Match(v);
        if (m.Success) return m.Groups[2].Value.Replace('_', ' ');
        if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d))
        {
            var t = d.ToString("0.######", CultureInfo.CurrentCulture);
            return string.IsNullOrEmpty(unit) ? t : $"{t} {unit}";
        }
        return v;
    }

    /// <summary>"FrontLeft" → "Front Left", "LSDPreload" → "LSD Preload".</summary>
    static string Split(string s) => Camel().Replace(s, " ").Trim();

    [GeneratedRegex(@"^\((\w+):(.*)\)$")] private static partial Regex DbRef();
    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")] private static partial Regex Camel();
}
