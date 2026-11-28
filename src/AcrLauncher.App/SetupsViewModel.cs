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
    public required IReadOnlyList<SetupItem> Setups { get; init; }
    public string CountText => L.N(Setups.Count, "{0} setup", "{0} setups");
    public Bitmap? Bitmap { get; set { field = value; Raise(); } }
    /// <summary>Its setups are shown (one car at a time).</summary>
    public bool IsOpen { get; set { field = value; Raise(); Raise(nameof(Glyph)); } }
    public string Glyph => IsOpen ? "▾" : "▸";
    public ICommand? Toggle { get; set; }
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
    public required SetupValueKind Kind { get; init; }
    public required string Unit { get; init; }
    public string? Tip { get; init; }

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
    // The box's bounds always take in the current value: a saved value outside the range must not be pulled in
    // (and so changed) just by showing it. The range itself is enforced when a value is edited (Snap).
    public decimal Minimum => Math.Min(Range?.Min is { } m ? (decimal)m : -1_000_000_000m, EditValue ?? decimal.MaxValue);
    public decimal Maximum => Math.Max(Range?.Max is { } m ? (decimal)m : 1_000_000_000m, EditValue ?? decimal.MinValue);
    /// <summary>Arrow step: the game's step; without one, 1 for whole numbers and 0.01 otherwise (typing is free).</summary>
    public decimal Increment => Range?.Step is { } s and > 0 ? (decimal)s : Kind == SetupValueKind.Integer ? 1m : 0.01m;
    public string RangeText => Range is not { Kind: SetupValueKind.Float or SetupValueKind.Integer } r ? ""
        : r.Min == null && r.Max == null ? L.T("no range") : $"{Num(r.Min) ?? L.T("no min")} – {Num(r.Max) ?? L.T("no max")}";
    public string RangeTip => Range is not { } r ? ""
        : L.F("The game's range on this surface: {0} to {1}", Num(r.Min) ?? L.T("no minimum"), Num(r.Max) ?? L.T("no maximum"))
          + (r.Step is { } s ? L.F(", in steps of {0}", Num(s)) : "")
          + (r.Min == null || r.Max == null ? L.T(". A bound the game data leaves out isn't enforced.") : ".");

    // value
    public string Raw { get; private set; } = "";
    public string Saved { get; set; } = "";
    public bool Editable { get; init; }
    /// <summary>A number or on/off setting (the kind that can be changed); parts and gear sets are fixed here.</summary>
    public bool Adjustable => Kind is SetupValueKind.Float or SetupValueKind.Integer or SetupValueKind.Bool
                              && (Raw == "" || Kind == SetupValueKind.Bool || Number(Raw) != null);

    // the game's default on the surface picked under "Setup for" (null = the game data doesn't give one)
    public string? DefaultRaw { get; set { field = value; Raise(nameof(DefaultText)); Raise(nameof(DefaultTip)); } }
    public string DefaultSurface { get; set { field = value; Raise(nameof(DefaultTip)); } } = "";
    static bool RawIsOn(string raw) => raw.Trim() is "1" or "true" or "True";
    public string DefaultText => !Adjustable ? "" : DefaultRaw == null ? L.T("no default")
        : L.F("default {0}", Kind == SetupValueKind.Bool ? (RawIsOn(DefaultRaw) ? L.T("on") : L.T("off")) : Owner.ShowValue(DefaultRaw, Unit));
    public string? DefaultTip => DefaultRaw == null
        ? L.F("The game data has no {0} default for this (worked out while the game runs).", DefaultSurface)
        : null; // "default x" says it

    // slider: only when the game gives both bounds (its bounds also take in the current value, like the box's)
    public bool HasSlider => IsNumber && Range is { Min: { } lo, Max: { } hi } && hi > lo;
    public double SliderMin => (double)Minimum;
    public double SliderMax => (double)Maximum;
    public double SliderValue => EditValue is { } v ? (double)v : Range?.Min ?? 0;
    /// <summary>A slider move (already on the game's step).</summary>
    public void Slide(double v) => Owner.Edit(this, v);
    public bool IsNumber => Editable && Kind is SetupValueKind.Float or SetupValueKind.Integer && (Raw == "" || Number(Raw) != null);
    public bool IsBool => Editable && Kind == SetupValueKind.Bool;
    public bool IsText => !IsNumber && !IsBool;
    public string Text => Raw == "" ? L.T("not in the game data") : Owner.ShowValue(Raw, Unit);
    public bool Missing => Raw == "";
    /// <summary>Set when the game data has no value and it was taken from one of the player's setups.</summary>
    public string FilledFrom { get; init; } = "";
    public string FormatString => Kind == SetupValueKind.Integer ? "0" : "0.######";

    public decimal? EditValue
    {
        get => Number(Raw) is { } d ? (decimal)d : null;
        set { if (value is { } v) Owner.Edit(this, (double)v, byHand: true); }
    }
    public bool IsOn
    {
        get => Raw.Trim() is "1" or "true" or "True";
        set => Owner.Edit(this, value ? 1 : 0);
    }

    public bool Changed => Raw != Saved;
    public bool OutOfRange => Range != null && Number(Raw) is { } d && (d < Range.Min - 1e-9 || d > Range.Max + 1e-9);
    public IBrush ValueBrush => OutOfRange || Missing ? Bad : Changed ? Accent : Normal;
    public string? StateTip => Missing ? L.T("The game data has no value for this (the game works it out while running).") + (IsText ? "" : L.T(" Set one to save this setup."))
        : OutOfRange ? L.F("Outside the game's range for this car ({0}).", RangeText)
        : Changed ? L.F("Changed (was {0}).", Owner.ShowValue(Saved, Unit))
        : FilledFrom != "" ? L.F("Not in the game data: taken from your setup \"{0}\".", FilledFrom) : Tip;

    public void SetRaw(string raw)
    {
        Raw = raw;
        foreach (var n in new[] { nameof(Raw), nameof(Minimum), nameof(Maximum), nameof(EditValue), nameof(IsOn), nameof(Text),
                     nameof(SliderMin), nameof(SliderMax), nameof(SliderValue) }) Raise(n);
        RaiseState();
    }

    void RaiseState()
    {
        Raise(nameof(Changed)); Raise(nameof(OutOfRange)); Raise(nameof(ValueBrush)); Raise(nameof(StateTip));
        Raise(nameof(Missing));
    }

    static double? Number(string s) =>
        double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) ? d : null;
    static string? Num(double? d) => d?.ToString("0.######", CultureInfo.CurrentCulture);
}

public sealed class SetupSection
{
    public required string Title { get; init; }
    public required IReadOnlyList<SetupRow> Rows { get; init; }
}

public sealed partial class SetupsViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly Func<bool> _gameRunning;
    readonly LauncherSettings _settings;
    SetupLabels? _labels;
    CarSetupFile? _file;
    /// <summary>Setups with value edits not written yet → their values as last saved.</summary>
    readonly Dictionary<CarSetup, List<KeyValuePair<string, string>>> _unsaved = [];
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
        content.Loaded += () => Fill(Selected?.Setup); // car and stage names arrived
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
    public string SelCar => Selected == null ? "" : CarName(Selected.Setup.Car);
    public string SelStage => Selected == null ? "" : StageName(Selected.Setup.Track);
    public bool SelIsUser => Selected is { IsDefault: false };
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
    public string SelWeathers => Selected == null ? "" : List(Selected.Setup.Weathers.Select(Split));
    public string SelTags => Selected == null ? "" : List(Selected.Setup.Tags.Select(t => Split(t.Replace("_Tag", ""))));
    public IReadOnlyList<SetupSection> Sections { get; private set; } = [];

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

    /// <summary>Show only the settings that can be changed (parts and gear sets hidden). Kept in the launcher settings.</summary>
    public bool HideFixed
    {
        get => _settings.SetupsHideFixed;
        set
        {
            if (_settings.SetupsHideFixed == value) return;
            _settings.SetupsHideFixed = value;
            try { _settings.Save(); } catch { /* still applies this run */ }
            Raise();
            BuildSections();
        }
    }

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
                    Setups = items, Bitmap = card?.Bitmap,
                };
                car.Toggle = new Command(() => OpenCar(car.IsOpen ? null : car));
                Cars.Add(car);
                if (car.Bitmap == null && card?.Image is { } img)
                    _ = _content.LoadImageAsync(img, 160).ContinueWith(t => Avalonia.Threading.Dispatcher.UIThread.Post(() => car.Bitmap = t.Result),
                        TaskContinuationOptions.OnlyOnRanToCompletion);
            }
        }
        if (_reselect is { } re)
        {
            pick = Cars.Where(c => string.Equals(c.Row, re.car, StringComparison.OrdinalIgnoreCase))
                .SelectMany(c => c.Setups).FirstOrDefault(i => i.IsDefault && i.Setup.Name == re.name) ?? pick;
            _reselect = null;
        }
        Raise(nameof(HasSetups)); Raise(nameof(NoSetups)); Raise(nameof(CountText)); Raise(nameof(ReadOnlyText));
        RaiseUnsaved();
        SelectItem(pick ?? Cars.FirstOrDefault()?.Setups.FirstOrDefault());
    }

    /// <summary>Unfolds one car's setups and folds the others (null: folds them all).</summary>
    void OpenCar(SetupCarItem? car)
    {
        foreach (var c in Cars) c.IsOpen = c == car;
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

        foreach (var p in new[] { nameof(Selected), nameof(HasSelected), nameof(SelName), nameof(SelCar), nameof(SelStage),
                     nameof(SelMeta), nameof(SelSurfaces), nameof(SelWeathers), nameof(SelTags), nameof(SelIsUser) })
            Raise(p);
        BuildSections();
        RangeIndex = Math.Max(0, start);
        _selecting = false;
        if (RangeSurfaces.Count == 0) Raise(nameof(OutOfRangeText));
    }

    void BuildSections()
    {
        var s = Selected?.Setup;
        var defs = DefaultsFor(RangeSurface);
        var list = new List<SetupSection>();
        var rows = new Dictionary<string, SetupRow>();
        var saved = s != null && _unsaved.TryGetValue(s, out var orig) ? orig : null;
        var editable = _file is { CanWrite: true };
        var filled = s != null ? _filled.GetValueOrDefault(s) : null;
        if (s != null)
        {
            var keys = s.Values.Select(v => v.Key).ToList();
            foreach (var g in keys.GroupBy(k => k.Split('.')[0]))
            {
                var sectionRows = g.Select(k =>
                {
                    var parts = k.Split('.');
                    var leaf = parts[^1];
                    var lab = _labels?.Values.GetValueOrDefault(leaf);
                    var where = parts.Length > 2 ? GroupName(parts[1]) : "";
                    if (parts.Length > 2 && parts[1].EndsWith("Main", StringComparison.Ordinal)) where = "";
                    var name = lab?.Name ?? Split(leaf);
                    var range = CarRanges?.For(k, RangeSurface);
                    var kind = lab?.Kind is { } lk and not SetupValueKind.Unknown ? lk : range?.Kind ?? SetupValueKind.Unknown;
                    var value = s.Get(k);
                    var row = new SetupRow
                    {
                        Owner = this, Key = k, Label = where != "" ? $"{where} · {name}" : name, Kind = kind, Unit = lab?.Unit ?? "",
                        Tip = lab?.Description is { Length: > 0 } d ? d : null,
                        Editable = editable && value != null,
                        FilledFrom = filled?.GetValueOrDefault(k) ?? "",
                        Range = range,
                        Saved = saved?.FirstOrDefault(v => v.Key == k).Value ?? value ?? "",
                        DefaultSurface = RangeSurface is { } ds ? _content.SurfaceName(ds) : "",
                    };
                    row.SetRaw(value ?? "");
                    row.DefaultRaw = defs?.GetValueOrDefault(k);
                    rows[k] = row;
                    return row;
                }).ToList();
                var shown = HideFixed ? sectionRows.Where(r => r.Adjustable).ToList() : sectionRows;
                if (shown.Count > 0) list.Add(new SetupSection { Title = GroupName(g.Key), Rows = shown });
            }
        }
        _rows = rows;
        Sections = list;
        Raise(nameof(Sections)); Raise(nameof(OutOfRangeText));
    }

    // --- value edits (kept in memory until Save) ---

    /// <summary>A row's new value: snapped to the game's step, kept inside the known bounds, and copied to the other
    /// side when sides are linked. A value typed by hand outside the range is refused.</summary>
    public void Edit(SetupRow row, double v, bool byHand = false)
    {
        if (Selected?.Setup is not { } s || !row.Editable) return;
        if (byHand && row.Range is { } rg && (v < rg.Min - 1e-9 || v > rg.Max + 1e-9))
        {
            Status = L.F("{0} is outside the range for {1} ({2}): not changed.", v.ToString("0.######", CultureInfo.CurrentCulture), row.Label, row.RangeText);
            Avalonia.Threading.Dispatcher.UIThread.Post(() => row.SetRaw(row.Raw)); // put the box back
            return;
        }
        var text = Format(row, Snap(row.Range, v, row.Kind));
        if (text == row.Raw) return;
        if (Selected.IsDefault)
        {
            if (StartFromDefault(Selected) is not { } draft) { row.SetRaw(row.Raw); return; }
            s = draft;
        }
        if (!_unsaved.ContainsKey(s)) _unsaved[s] = [.. s.Values];
        Apply(s, row, text);
        if (LinkSides && _labels?.Partner(row.Key) is { } pk && _rows.TryGetValue(pk, out var partner) && partner.Editable)
            Apply(s, partner, Format(partner, Snap(partner.Range, v, partner.Kind)));
        if (!_new.Contains(s) && _unsaved[s].SequenceEqual(s.Values)) _unsaved.Remove(s); // edited back to what's saved
        Selected.IsEdited = _unsaved.ContainsKey(s);
        RaiseUnsaved();
        Raise(nameof(OutOfRangeText));
    }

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
        _unsaved[draft] = [.. draft.Values];
        it.Setup = draft;
        it.IsDefault = false;
        it.IsNew = true;
        it.RaiseName();
        RenameText = draft.Name;
        foreach (var p in new[] { nameof(SelName), nameof(SelMeta), nameof(SelIsUser) }) Raise(p);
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
        foreach (var (s, values) in _unsaved) { s.Values.Clear(); s.Values.AddRange(values); }
        // a discarded new setup goes back to the default it came from
        if (Selected is { IsNew: true } sel) _reselect = (sel.Setup.Car, DefaultName(sel.Setup.Surfaces.FirstOrDefault() ?? ""));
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
    bool Write(CarSetupFile file, string done, bool isSave = false)
    {
        var withEdits = (_unsaved.Count > 0 || _new.Count > 0) && !isSave;
        if (MissingInNew() is { Count: > 0 } missing)
        {
            Status = L.F("Not saved: the game data has no value for {0}. Set them (number and on/off settings), or discard the new setup. Parts and gears can't be picked here yet.",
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
        _unsaved.Remove(it.Setup);
        _new.Remove(it.Setup);
        if (Write(file, L.F("Deleted \"{0}\".", name))) Fill(null);
        else file.Setups.Insert(at, it.Setup);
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
