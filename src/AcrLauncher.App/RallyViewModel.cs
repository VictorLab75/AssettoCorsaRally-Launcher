using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>A weather choice of a rally stage: an EWeatherType number, "random", or the preset's own (null).</summary>
public sealed record WeatherChoice(string? Value, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A stage a rally stage row can pick: a variant of the rally's location.</summary>
public sealed record StageChoice(string Row, string Name)
{
    public override string ToString() => Name;
}

/// <summary>A rally to start from: a game preset or one of yours.</summary>
public sealed class RallyPickItem(RallyViewModel owner, string name, string sub, RallyPreset? preset, CustomRally? custom) : Observable
{
    public string Name => name;
    public string Sub => sub;
    public RallyPreset? Preset => preset;
    public CustomRally? Custom => custom;
    public bool IsCustom => custom != null;
    public bool IsPicked { get; set { field = value; Raise(); } }
    public ICommand Pick => new Command(() => owner.Load(this));
}

/// <summary>One location's presets (Short / Medium / Long).</summary>
public sealed class RallyLocationGroup
{
    public required string Name { get; init; }
    public required IReadOnlyList<RallyPickItem> Items { get; init; }
}

/// <summary>A stage of the rally being edited.</summary>
public sealed class RallyStageRow : Observable
{
    readonly RallyViewModel _owner;
    internal RallyStageRow(RallyViewModel owner, RallyStage stage)
    {
        _owner = owner;
        Stage = stage;
    }

    public RallyStage Stage { get; }
    public int Number { get; set { field = value; Raise(); } }
    public bool IsDayStart { get; set { field = value; Raise(); } }
    public string DayTitle => L.F("Day {0}", Stage.Day);
    internal void RaiseDay() => Raise(nameof(DayTitle));

    public IReadOnlyList<StageChoice> StageChoices => _owner.StageChoices;
    public StageChoice? Track
    {
        get => _owner.StageChoices.FirstOrDefault(c => c.Row == Stage.Track);
        set { if (value == null || value.Row == Stage.Track) return; Stage.Track = value.Row; Raise(); _owner.Changed(); }
    }
    public IReadOnlyList<WeatherChoice> WeatherChoices => RallyViewModel.Weathers;
    public WeatherChoice? Weather
    {
        get => RallyViewModel.Weathers.FirstOrDefault(w => w.Value == Stage.Weather) ?? RallyViewModel.Weathers[0];
        set { if (value == null || value.Value == Stage.Weather) return; Stage.Weather = value.Value; Raise(); _owner.Changed(); }
    }
    public bool ServicePark
    {
        get => Stage.ServicePark;
        set { if (value == Stage.ServicePark) return; Stage.ServicePark = value; Raise(); _owner.Changed(); }
    }
    /// <summary>Start time "HH:MM" (empty = the preset's own); a wrong entry is refused.</summary>
    public string StartText
    {
        get => Stage.StartSeconds is { } s ? $"{s / 3600:00}:{s % 3600 / 60:00}" : "";
        set
        {
            var v = (value ?? "").Trim();
            int? secs = null;
            if (v != "")
            {
                var parts = v.Split(':');
                if (parts.Length != 2 || !int.TryParse(parts[0], out var h) || !int.TryParse(parts[1], out var m) || h is < 0 or > 23 || m is < 0 or > 59)
                { Raise(); return; }
                secs = h * 3600 + m * 60;
            }
            if (secs == Stage.StartSeconds) return;
            Stage.StartSeconds = secs; Raise(); _owner.Changed();
        }
    }
    public ICommand Remove => new Command(() => _owner.RemoveStage(this));
    public ICommand Up => new Command(() => _owner.MoveStage(this, -1));
    public ICommand Down => new Command(() => _owner.MoveStage(this, +1));
    public ICommand EarlierDay => new Command(() => _owner.ShiftDay(this, -1));
    public ICommand LaterDay => new Command(() => _owner.ShiftDay(this, +1));
}

/// <summary>
/// Rally page: a rally weekend (the game's presets, edited or not, and rallies of your own) and time attack, both
/// started through the quick launch mod; and the restart key that mod listens for in every session.
/// </summary>
public sealed class RallyViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly LauncherSettings _settings;
    readonly Action<QuickMode, string?, string> _start;
    RallyCatalog? _catalog;
    RallyPickItem? _picked;

    public static readonly IReadOnlyList<WeatherChoice> Weathers =
    [
        new(null, L.T("Preset's weather")), new("random", L.T("Random")),
        new("0", L.T("Clear")), new("1", L.T("Light clouds")), new("2", L.T("Heavy clouds")), new("3", L.T("Light fog")),
        new("4", L.T("Heavy fog")), new("5", L.T("Light rain")), new("6", L.T("Heavy rain")), new("7", L.T("Storm")),
        new("8", L.T("Light snow")), new("9", L.T("Heavy snow")), new("10", L.T("Blizzard")),
    ];

    public RallyViewModel(ContentViewModel content, LauncherSettings settings, Action<QuickMode, string?, string> start)
    {
        _content = content;
        _settings = settings;
        _start = start;
        content.RalliesLoaded += c => { _catalog = c; Rebuild(); };
        content.Loaded += Rebuild; // stage names, mods switched on or off
        content.NamesChanged += () => { if (!Edited) Rebuild(); else Raise(nameof(CarText)); }; // a calendar being edited stays
        content.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ContentViewModel.HomeCar)) Raise(nameof(CarText)); };
    }

    // --- mode ---
    public bool IsRally { get; private set { field = value; Raise(); Raise(nameof(IsTimeAttack)); Raise(nameof(RallyOn)); Raise(nameof(TimeAttackOn)); } } = true;
    public bool IsTimeAttack => !IsRally;
    public bool RallyOn { get => IsRally; set { if (value) IsRally = true; else Raise(); } }
    public bool TimeAttackOn { get => !IsRally; set { if (value) IsRally = false; else Raise(); } }

    public bool HasData => _catalog != null;
    public bool NoData => _catalog == null;
    public string CarText => _content.HomeCar is { } c ? L.F("Car: {0} (picked on Home)", c.Title) : L.T("Pick a car on Home first.");

    // --- presets ---
    public ObservableCollection<RallyLocationGroup> Locations { get; } = [];
    public ObservableCollection<RallyPickItem> Customs { get; } = [];
    public bool HasCustoms => Customs.Count > 0;

    void Rebuild()
    {
        Locations.Clear();
        Customs.Clear();
        if (_catalog == null) { RaiseAll(); return; }
        var stages = _content.AllStages.Where(s => s.Source.IsStock || s.Source.Enabled).ToList();
        string LocName(string row) => stages.FirstOrDefault(s => s.Stage?.LocationRow == row)?.Stage?.LocationName is { Length: > 0 } n ? n : row;
        foreach (var g in _catalog.Presets.GroupBy(p => p.Location))
            Locations.Add(new RallyLocationGroup
            {
                Name = LocName(g.Key),
                Items = g.Select(p => new RallyPickItem(this, L.N(p.Days, "{0} day", "{0} days"), L.N(p.Stages.Count, "{0} stage", "{0} stages"), p, null)).ToList(),
            });
        foreach (var c in _settings.CustomRallies)
            Customs.Add(new RallyPickItem(this, c.Name, $"{LocName(c.Location)} · " + L.N(c.Stages.Count, "{0} stage", "{0} stages"), null, c));
        var keep = TimeAttackStage?.Row; // read first: the drop-down list lets go of its choice when its list changes
        TimeAttackStages = stages.Where(s => s.Source.Enabled).OrderBy(s => s.Stage?.LocationName).ThenBy(s => s.Title)
            .Select(s => new StageChoice(s.Row, $"{s.Stage?.LocationName} · {s.Title}")).ToList();
        Raise(nameof(TimeAttackStages));
        Raise(nameof(TimeAttackText));
        TimeAttackStage = TimeAttackStages.FirstOrDefault(s => s.Row == keep)
            ?? TimeAttackStages.FirstOrDefault(s => s.Row == _catalog.TimeAttack?.Track) ?? TimeAttackStages.FirstOrDefault();
        var again = _picked?.Custom is { } pc ? Customs.FirstOrDefault(i => i.Custom == pc)
            : Locations.SelectMany(l => l.Items).FirstOrDefault(i => i.Preset?.Row == _picked?.Preset?.Row);
        if (Edited) KeepEdited(again);
        else Load(again ?? Locations.FirstOrDefault()?.Items.FirstOrDefault());
        RaiseAll();
    }

    /// <summary>A calendar being edited stays through a reload of the content: only the stages it can pick follow.</summary>
    void KeepEdited(RallyPickItem? again)
    {
        if (again != null) { _picked = again; again.IsPicked = true; }
        var choices = ChoicesAt(_location);
        if (choices.SequenceEqual(StageChoices)) return;
        StageChoices = choices;
        Raise(nameof(StageChoices));
        // rows made again: their drop-down lists let go of their choice when the list changes
        var stages = Stages.Select(s => s.Stage).ToList();
        Stages.Clear();
        foreach (var s in stages) Stages.Add(new RallyStageRow(this, s));
        Renumber();
    }

    List<StageChoice> ChoicesAt(string location) =>
        _content.AllStages.Where(s => s.Stage?.LocationRow == location && (s.Source.IsStock || s.Source.Enabled))
            .Select(s => new StageChoice(s.Row, s.Title)).ToList();

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(HasData), nameof(NoData), nameof(HasCustoms), nameof(TimeAttackStages), nameof(CarText) }) Raise(p);
    }

    // --- the calendar being edited ---
    public ObservableCollection<RallyStageRow> Stages { get; } = [];
    public IReadOnlyList<StageChoice> StageChoices { get; private set; } = [];
    string _basePreset = "";
    string _location = "";
    public string RallyName { get; set { field = value; Raise(); } } = "";
    public string BaseText { get; private set { field = value; Raise(); } } = "";
    /// <summary>Changed from the preset (or the saved rally) since it was picked.</summary>
    public bool Edited { get; private set { field = value; Raise(); Raise(nameof(EditedText)); } }
    public string EditedText => Edited ? L.T("edited") : "";
    public string Problem { get; private set { field = value; Raise(); Raise(nameof(HasProblem)); } } = "";
    public bool HasProblem => Problem != "";
    public bool CanDelete => _picked?.IsCustom == true;

    internal void Load(RallyPickItem? item)
    {
        foreach (var i in Locations.SelectMany(l => l.Items).Concat(Customs)) i.IsPicked = i == item;
        _picked = item;
        Stages.Clear();
        if (item == null) return;
        var preset = item.Preset ?? _catalog?.Presets.FirstOrDefault(p => p.Row == item.Custom!.BasePreset);
        _basePreset = item.Preset?.Row ?? item.Custom!.BasePreset;
        _location = item.Preset?.Location ?? item.Custom!.Location;
        StageChoices = ChoicesAt(_location);
        Raise(nameof(StageChoices));
        var list = item.Custom?.Stages ?? preset?.Stages ?? [];
        foreach (var s in list) Stages.Add(new RallyStageRow(this, s.Copy()));
        RallyName = item.Custom?.Name ?? preset?.Name ?? "";
        BaseText = item.IsCustom ? L.F("Yours, made from {0}", preset?.Name ?? _basePreset) : L.T("The game's preset");
        Edited = false;
        Renumber();
        Raise(nameof(CanDelete));
    }

    internal void Changed()
    {
        Edited = true;
        Renumber();
    }

    void Renumber()
    {
        for (var i = 0; i < Stages.Count; i++)
        {
            Stages[i].Number = i + 1;
            Stages[i].IsDayStart = i == 0 || Stages[i].Stage.Day != Stages[i - 1].Stage.Day;
            Stages[i].RaiseDay();
        }
        Problem = RallyLimits.Problem(Stages.Select(s => s.Stage).ToList()) ?? "";
        Raise(nameof(DaysText));
    }

    public string DaysText => Stages.Count == 0 ? "" :
        L.N(Stages.Select(s => s.Stage.Day).Distinct().Count(), "{0} day", "{0} days") + " · " + L.N(Stages.Count, "{0} stage", "{0} stages");

    public ICommand AddStage => new Command(() =>
    {
        var last = Stages.LastOrDefault()?.Stage;
        var s = new RallyStage
        {
            Day = last?.Day ?? 1, Track = StageChoices.FirstOrDefault()?.Row ?? "", ServicePark = false,
            Weather = last?.Weather, StartSeconds = last?.StartSeconds is { } t ? Math.Min(t + 3600, 23 * 3600) : 9 * 3600,
        };
        Stages.Add(new RallyStageRow(this, s));
        Changed();
    });

    public ICommand AddDay => new Command(() =>
    {
        var day = (Stages.LastOrDefault()?.Stage.Day ?? 0) + 1;
        Stages.Add(new RallyStageRow(this, new RallyStage
        {
            Day = day, Track = StageChoices.FirstOrDefault()?.Row ?? "", ServicePark = true,
            Weather = Stages.LastOrDefault()?.Stage.Weather, StartSeconds = 8 * 3600,
        }));
        Changed();
    });

    internal void RemoveStage(RallyStageRow row)
    {
        var i = Stages.IndexOf(row);
        if (i < 0) return;
        Stages.RemoveAt(i);
        // a day left empty: the later days move up
        var days = Stages.Select(s => s.Stage.Day).Distinct().OrderBy(d => d).ToList();
        foreach (var s in Stages) s.Stage.Day = days.IndexOf(s.Stage.Day) + 1;
        Changed();
    }

    internal void MoveStage(RallyStageRow row, int by)
    {
        var i = Stages.IndexOf(row);
        var j = i + by;
        if (i < 0 || j < 0 || j >= Stages.Count) return;
        var other = Stages[j];
        if (other.Stage.Day != row.Stage.Day) { ShiftDay(row, by); return; } // past the day's edge: to the next/previous day
        Stages.Move(i, j);
        Changed();
    }

    internal void ShiftDay(RallyStageRow row, int by)
    {
        var day = row.Stage.Day + by;
        if (day < 1 || day > RallyLimits.MaxDays) return;
        row.Stage.Day = day;
        // keep day order: the row goes to the end of its new day (or the start, when moved to an earlier one)
        var rest = Stages.Where(s => s != row).ToList();
        var at = by > 0 ? rest.FindLastIndex(s => s.Stage.Day <= day) + 1 : rest.FindIndex(s => s.Stage.Day >= day);
        if (at < 0) at = rest.Count;
        rest.Insert(at, row);
        var days = rest.Select(s => s.Stage.Day).Distinct().OrderBy(d => d).ToList();
        foreach (var s in rest) s.Stage.Day = days.IndexOf(s.Stage.Day) + 1;
        Stages.Clear();
        foreach (var s in rest) Stages.Add(s);
        Changed();
    }

    public ICommand Revert => new Command(() => Load(_picked));

    public string SaveStatus { get; private set { field = value; Raise(); } } = "";

    public ICommand SaveCustom => new Command(() =>
    {
        var name = RallyName.Trim();
        if (name == "") { SaveStatus = L.T("Give the rally a name first."); return; }
        if (Problem != "") { SaveStatus = Problem; return; }
        var existing = _settings.CustomRallies.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var rally = existing ?? new CustomRally();
        rally.Name = name;
        rally.BasePreset = _basePreset;
        rally.Location = _location;
        rally.Stages = Stages.Select(s => s.Stage.Copy()).ToList();
        if (existing == null) _settings.CustomRallies.Add(rally);
        try { _settings.Save(); SaveStatus = L.F("Saved as \"{0}\".", name); }
        catch (Exception ex) { SaveStatus = L.F("Could not save settings: {0}", ex.Message); }
        _picked = new RallyPickItem(this, rally.Name, "", null, rally);
        Edited = false; // saved: shown as it is now
        Rebuild();
    });

    public ICommand DeleteCustom => new Command(() =>
    {
        if (_picked?.Custom is not { } c) return;
        _settings.CustomRallies.Remove(c);
        try { _settings.Save(); SaveStatus = L.F("\"{0}\" deleted.", c.Name); }
        catch (Exception ex) { SaveStatus = L.F("Could not save settings: {0}", ex.Message); }
        _picked = null;
        Edited = false;
        Rebuild();
    });

    public ICommand DriveRally => new Command(() =>
    {
        if (Problem != "") { SaveStatus = Problem; return; }
        if (_basePreset == "") return;
        // the game's preset as it is: only its row; otherwise the stages are built on it in game
        var custom = Edited || _picked?.IsCustom == true;
        var mode = QuickMode.Rally(_basePreset, custom ? RallyName.Trim() : null, custom ? Stages.Select(s => s.Stage.Copy()).ToList() : null);
        _start(mode, null, RallyName);
    });

    // --- time attack ---
    public IReadOnlyList<StageChoice> TimeAttackStages { get; private set; } = [];
    public StageChoice? TimeAttackStage { get; set { field = value; Raise(); } }
    public string TimeAttackText => _catalog?.TimeAttack is { } t
        ? (t.FixedWeather ? L.T("The stage sets the weather and time, as in the game's Time Attack.") : "") +
          (t.MaxDurationSeconds > 0 ? " " + L.F("Time limit {0} min.", Math.Round(t.MaxDurationSeconds / 60)) : "")
        : "";

    public ICommand DriveTimeAttack => new Command(() =>
    {
        if (TimeAttackStage is not { } s) return;
        _start(QuickMode.TimeAttack, s.Row, s.Name);
    });

    // --- restart key ---
    public IReadOnlyList<string> RestartKeys { get; } = [L.T("None"), .. RestartKey.Keys];
    public string RestartKeyChoice
    {
        get => _settings.RestartKey is { Length: > 0 } k && RestartKey.Keys.Contains(k) ? k : RestartKeys[0];
        set { _settings.RestartKey = value == RestartKeys[0] ? null : value; SaveRestart(); Raise(); }
    }
    public bool RestartCtrl { get => _settings.RestartCtrl; set { _settings.RestartCtrl = value; SaveRestart(); Raise(); } }
    public bool RestartShift { get => _settings.RestartShift; set { _settings.RestartShift = value; SaveRestart(); Raise(); } }
    public bool RestartAlt { get => _settings.RestartAlt; set { _settings.RestartAlt = value; SaveRestart(); Raise(); } }
    public string RestartStatus { get; private set { field = value; Raise(); } } = "";

    /// <summary>Set by the main view model: puts the mod in the game (the key works in every session).</summary>
    public Func<string>? InstallMod { get; set; }

    void SaveRestart()
    {
        try
        {
            _settings.Save();
            RestartKey.WriteConfig(_settings.RestartKey, _settings.RestartCtrl, _settings.RestartShift, _settings.RestartAlt);
            var done = _settings.RestartKey != null ? InstallMod?.Invoke() ?? "" : "";
            RestartStatus = (_settings.RestartKey == null ? L.T("No restart key.") : L.T("Used from the next game start.")) +
                            (done != "" ? " " + char.ToUpper(done[0], CultureInfo.CurrentCulture) + done[1..] + "." : "");
        }
        catch (Exception ex) { RestartStatus = ex.Message; }
    }
}
