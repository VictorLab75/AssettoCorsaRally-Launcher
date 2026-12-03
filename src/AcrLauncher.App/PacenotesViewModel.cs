using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>A word of a call, coloured by its category (directions red, warnings and details amber).</summary>
public sealed class TokenChip(string token, string category, ICommand? remove = null)
{
    public string Text => token;
    public string Category => category;
    public ICommand? Remove => remove;
    public bool CanRemove => remove != null;
    public IBrush Back => category switch
    {
        "Directions" => new SolidColorBrush(Color.Parse("#7A1A20")),
        "Warnings" or "TurnDetails" or "RoadDetails" => new SolidColorBrush(Color.Parse("#6B4A12")),
        _ => new SolidColorBrush(Color.Parse("#2A2B30")),
    };
    public IBrush Fore => category switch
    {
        "Directions" => new SolidColorBrush(Color.Parse("#FF8C92")),
        "Warnings" or "TurnDetails" or "RoadDetails" => new SolidColorBrush(Color.Parse("#F5C46A")),
        _ => new SolidColorBrush(Color.Parse("#ECEEF0")),
    };
}

/// <summary>A word of the palette: clicking it adds it to the picked call.</summary>
public sealed record PaletteToken(string Text, ICommand Add);

public sealed class PaletteGroup
{
    public required string Name { get; init; }
    public required IReadOnlyList<PaletteToken> Tokens { get; init; }
}

/// <summary>One row of the call list.</summary>
public sealed class PacenoteRow : Observable
{
    readonly PacenotesViewModel _owner;
    internal PacenoteRow(PacenotesViewModel owner, PacenoteCall call) { _owner = owner; Call = call; }
    public PacenoteCall Call { get; }
    public int Index { get; set { field = value; Raise(); Raise(nameof(Number)); } }
    public string Number => Index.ToString("D4", CultureInfo.InvariantCulture);
    public string At => Call.DistanceM.ToString("0", CultureInfo.CurrentCulture);
    public IReadOnlyList<TokenChip> Chips => Call.Tokens.Select(t => new TokenChip(t, _owner.CategoryOf(t))).ToList();
    public bool Links => Call.LinkToNext;
    public bool IsPicked { get; set { field = value; Raise(); } }
    public ICommand Pick => new Command(() => _owner.Select(this));
    internal void Refresh() { Raise(nameof(At)); Raise(nameof(Chips)); Raise(nameof(Links)); }
}

/// <summary>A stage that can be edited: stock, or a switched-on mod's (Source: where its level and table are read).
/// Livigno's have no pacenotes.</summary>
public sealed record PacenoteStage(string Row, string Name, string Location, ContentSource Source)
{
    public override string ToString() => Name;
}

/// <summary>A stage on the Pacenotes stage picker: its library card (picture), main stage and variant.</summary>
public sealed class PacenoteStageTile(PacenoteStage stage, ContentCard card, ICommand open) : Observable
{
    public PacenoteStage Stage => stage;
    public ContentCard Card => card;
    public string Title => card.Title;
    public string Group => card.Group;
    public string Meta => card.Meta;
    public ICommand Open => open;
    public bool IsCurrent { get; set { field = value; Raise(); } }
}

/// <summary>A main stage on the Pacenotes stage picker (Col de Turini…); picking it shows its variants under the row.</summary>
public sealed class PacenoteTrackTile(string name, IReadOnlyList<PacenoteStageTile> variants) : Observable
{
    public string Name => name;
    public IReadOnlyList<PacenoteStageTile> Variants => variants;
    /// <summary>Its first variant's card, for the picture.</summary>
    public ContentCard Card => variants[0].Card;
    public string CountText => L.N(variants.Count, "{0} variant", "{0} variants");
    public required ICommand Open { get; init; }
    public bool IsPicked { get; set { field = value; Raise(); } }
    public bool IsDim { get; set { field = value; Raise(); Raise(nameof(TileOpacity)); } }
    public double TileOpacity => IsDim ? 0.35 : 1;
}

/// <summary>A rally location on the Pacenotes stage picker; picking it shows its main stages under the row.</summary>
public sealed class PacenoteLocationTile(string row, string name, ContentImage? image, IReadOnlyList<PacenoteTrackTile> tracks) : Observable
{
    public string Row => row;
    public string Name => name;
    public string NameUpper => name.ToUpperInvariant();
    public ContentImage? Image => image;
    public IReadOnlyList<PacenoteTrackTile> Tracks => tracks;
    /// <summary>Every variant of every main stage.</summary>
    public IEnumerable<PacenoteStageTile> Stages => tracks.SelectMany(t => t.Variants);
    public string CountText => $"{L.N(tracks.Count, "{0} stage", "{0} stages")} · {L.N(Stages.Count(), "{0} variant", "{0} variants")}";
    public required ICommand Open { get; init; }
    public Avalonia.Media.Imaging.Bitmap? Bitmap { get; set { field = value; Raise(); } }
    public bool IsPicked { get; set { field = value; Raise(); } }
    /// <summary>Another location is picked: this one is greyed out.</summary>
    public bool IsDim { get; set { field = value; Raise(); Raise(nameof(TileOpacity)); } }
    public double TileOpacity => IsDim ? 0.35 : 1;
}

/// <summary>A layout of edited notes kept by the launcher (a stage can have several; one at most goes in the game).</summary>
public sealed class PacenoteEditItem(PacenotesViewModel owner, PacenoteEdit edit, string name) : Observable
{
    public PacenoteEdit Edit => edit;
    /// <summary>The stage and the layout's name (in the Your notes list), or the layout's name (in the layouts menu).</summary>
    public string Name => name;
    public string Sub => L.N(edit.Calls.Count, "{0} call", "{0} calls") + " · " + edit.Saved.ToString("g", CultureInfo.CurrentCulture);
    /// <summary>Put in the game: switching one layout on switches the stage's other layouts off.</summary>
    public bool Enabled
    {
        get => edit.Enabled;
        set
        {
            if (value == edit.Enabled) return;
            PacenoteEdits.SetActive(edit.Table, value ? edit.Name : null);
            owner.ReloadEdits();
        }
    }
    /// <summary>The layout being edited.</summary>
    public bool IsOpen { get; set { field = value; Raise(); } }
    public ICommand Open => new Command(() => owner.OpenLayout(edit));
}

/// <summary>Where a copy goes on one variant: a layout by name (new or one of its own), or nowhere.</summary>
public sealed record PacenoteCopyChoice(string Label, string? Name)
{
    public override string ToString() => Label;
}

/// <summary>A variant on the copy panel: how much of the layout lands on it, where the copy goes and whether it goes in
/// the game. By default the copy goes in a layout of the same name (new, or updated when it has one) and in the game
/// only when the source layout is in the game and the variant has no other layout there.</summary>
public sealed class PacenoteCopyTarget : Observable
{
    readonly bool _sourceInGame;
    readonly PacenoteEdit? _active;

    public PacenoteCopyTarget(string name, StagePacenotes pacenotes, int copied, string layoutName, bool sourceInGame, IReadOnlyList<PacenoteEdit> layouts)
    {
        Name = name;
        Pacenotes = pacenotes;
        _sourceInGame = sourceInGame;
        _active = layouts.FirstOrDefault(l => l.Enabled);
        Info = L.N(copied, "{0} call on the same road", "{0} calls on the same road") +
               (layouts.Count == 0 ? "" : " · " + L.N(layouts.Count, "{0} layout of its own", "{0} layouts of its own")) +
               (_active == null ? "" : " · " + L.F("\"{0}\" in game", PacenoteEdits.DisplayName(_active.Name)));
        var same = layouts.FirstOrDefault(l => l.Name.Equals(layoutName, StringComparison.CurrentCultureIgnoreCase));
        var list = new List<PacenoteCopyChoice>();
        if (same == null) list.Add(new(L.F("New layout \"{0}\"", PacenoteEdits.DisplayName(layoutName)), layoutName));
        foreach (var l in layouts)
            list.Add(new(L.F("Update \"{0}\"", PacenoteEdits.DisplayName(l.Name)), l.Name));
        list.Add(new(L.T("Skip this variant"), null));
        Choices = list;
        Choice = list.First(c => c.Name != null && c.Name.Equals(layoutName, StringComparison.CurrentCultureIgnoreCase));
    }

    public string Name { get; }
    public string Info { get; }
    public StagePacenotes Pacenotes { get; }
    public IReadOnlyList<PacenoteCopyChoice> Choices { get; }
    public PacenoteCopyChoice? Choice
    {
        get;
        set
        {
            if (value == null || value == field) return;
            field = value;
            Raise();
            Raise(nameof(IsCopied));
            // in the game by default when the source is, unless that would take another layout of this variant out
            PutInGame = value.Name != null && _sourceInGame &&
                        (_active == null || _active.Name.Equals(value.Name, StringComparison.CurrentCultureIgnoreCase));
        }
    }
    public bool IsCopied => Choice?.Name != null;
    public bool PutInGame { get; set { field = value; Raise(); } }
}

/// <summary>What the map draws, shared with <see cref="StageMapControl"/>: the road, the calls, the picked one, and how
/// far it is zoomed. Changed is raised for every redraw.</summary>
public sealed class PacenoteMapState
{
    public StageRoad? Road { get; set; }
    public IReadOnlyList<PacenoteCall> Calls { get; set; } = [];
    public int Picked { get; set; } = -1;
    /// <summary>Half the width of the view, in metres; null = the whole stage.</summary>
    public double? ViewM { get; set; } = 160;
    /// <summary>Zoomed in, the view turns so the road ahead points up and tilts back in perspective.</summary>
    public bool RoadAhead { get; set; }
    public Func<string, string> Category { get; set; } = _ => "";
    public event Action? Changed;
    public void Raise() => Changed?.Invoke();
    /// <summary>Set by the view model: the map picked a call, or the picked call was dragged to a distance.</summary>
    public Action<int>? PickCall { get; set; }
    public Action<double>? MovePicked { get; set; }
    /// <summary>Set by the view model: a new call at this distance (the road was double-clicked).</summary>
    public Action<double>? AddAt { get; set; }
}

/// <summary>
/// Pacenotes page: a stage's calls (the game's, or yours), the stage map zoomed on the picked call, an editor for it and
/// the words the co-driver knows. Your notes are kept per stage table; "Put in game" writes the switched-on ones as a
/// container in ~mods (game closed).
/// </summary>
public sealed class PacenotesViewModel : Observable
{
    readonly ContentViewModel _content;
    readonly Func<GameInstall?> _game;
    readonly Func<bool> _gameRunning;
    readonly LauncherSettings _settings;
    Dictionary<string, string> _categories = new(StringComparer.OrdinalIgnoreCase);
    HashSet<string> _tokens = new(StringComparer.Ordinal);
    StagePacenotes? _stock;
    /// <summary>The layout being edited (null: the game's notes).</summary>
    PacenoteEdit? _layout;
    /// <summary>A layout to open once its stage is read (from the Your notes list).</summary>
    string? _openLayout;
    List<PacenoteCall> _baseline = [];
    PacenoteRow? _picked;
    int _loadId;

    public PacenotesViewModel(ContentViewModel content, Func<GameInstall?> game, Func<bool> gameRunning, LauncherSettings settings)
    {
        _content = content;
        _game = game;
        _gameRunning = gameRunning;
        _settings = settings;
        Voice = new PacenoteVoiceViewModel(this, settings);
        Map.Category = CategoryOf;
        Map.RoadAhead = settings.PacenotesRoadAhead;
        Map.PickCall = i => { if (i >= 0 && i < Rows.Count) Select(Rows[i]); };
        Map.MovePicked = d =>
        {
            if (_picked == null) return;
            _picked.Call.DistanceM = (float)Math.Round(d, 1);
            _picked.Refresh();
            Raise(nameof(PickedAt));
            Changed();
        };
        Map.AddAt = AddCallAt;
        content.Loaded += Rebuild;
        ReloadEdits();
    }

    public PacenoteMapState Map { get; } = new();
    public PacenoteVoiceViewModel Voice { get; }
    public ObservableCollection<PacenoteStage> Stages { get; } = [];
    public ObservableCollection<PacenoteRow> Rows { get; } = [];
    public ObservableCollection<PaletteGroup> Palette { get; } = [];
    public ObservableCollection<PacenoteEditItem> Edits { get; } = [];
    public bool HasEdits => Edits.Count > 0;

    public bool HasData => _content.AllStages.Count > 0;
    public bool NoData => !HasData;
    public bool Loading { get; private set { field = value; Raise(); Raise(nameof(HasStage)); } }
    public bool HasStage => _stock != null && !Loading;
    public string Status { get; private set { field = value; Raise(); } } = "";
    public string Title { get; private set { field = value; Raise(); } } = "";
    public string Info { get; private set { field = value; Raise(); } } = "";

    void Rebuild()
    {
        var keep = Stage?.Row;
        Stages.Clear();
        foreach (var s in EditableCards().Values
                     .OrderBy(s => s.Stage?.LocationName ?? s.Group).ThenBy(s => s.Group).ThenBy(s => s.Title))
            Stages.Add(new PacenoteStage(s.Row, $"{s.Stage?.LocationName ?? ""} · {s.Group} · {s.Title}".Trim(' ', '·'),
                s.Stage?.LocationRow ?? "", s.Source));
        BuildPicker();
        Raise(nameof(HasData)); Raise(nameof(NoData));
        if (_content.Reader is { } r && _tokens.Count == 0)
            _ = Task.Run(r.ReadPacenoteTokens).ContinueWith(t =>
            {
                if (t.IsCompletedSuccessfully) Dispatcher.UIThread.Post(() => SetTokens(t.Result));
            });
        if (OpenWhenLoaded != null && Stages.Any(s => s.Row == OpenWhenLoaded)) { keep = OpenWhenLoaded; OpenWhenLoaded = null; }
        Stage = Stages.FirstOrDefault(s => s.Row == keep);
        RefreshEditNames();
    }

    void SetTokens(List<PacenoteToken> tokens)
    {
        _categories = tokens.ToDictionary(t => t.Row, t => t.Category, StringComparer.OrdinalIgnoreCase);
        _tokens = tokens.Select(t => t.Row).ToHashSet(StringComparer.Ordinal);
        Voice.SetWords(tokens.Select(t => (t.Row, t.Category)));
        BuildPalette();
        foreach (var r in Rows) r.Refresh();
        RaisePicked();
        Map.Raise();
    }

    public string PaletteFilter { get; set { field = value; Raise(); BuildPalette(); } } = "";
    public string PaletteTitle => L.F("WORDS · {0}", _tokens.Count);

    void BuildPalette()
    {
        Palette.Clear();
        var f = PaletteFilter.Trim();
        foreach (var g in _categories.Where(kv => f == "" || kv.Key.Contains(f, StringComparison.OrdinalIgnoreCase))
                     .GroupBy(kv => kv.Value).OrderBy(g => CategoryOrder(g.Key)))
            Palette.Add(new PaletteGroup
            {
                Name = string.IsNullOrEmpty(g.Key) || g.Key == "None" ? L.T("Other") : g.Key,
                Tokens = g.Select(kv => new PaletteToken(kv.Key, new Command(() => AddToken(kv.Key)))).ToList(),
            });
        Raise(nameof(PaletteTitle));
    }

    static readonly string[] Order =
        ["Directions", "Distances", "TurnDetails", "RoadDetails", "Warnings", "Conjunctions", "Landmarks", "RaceInstruction", "Numbers", "Pauses", "Events"];
    static int CategoryOrder(string c) { var i = Array.IndexOf(Order, c); return i < 0 ? Order.Length : i; }

    public string CategoryOf(string token) => _categories.GetValueOrDefault(token) ?? "";

    // --- stage ---
    public PacenoteStage? Stage
    {
        get;
        set { if (value == field) return; field = value; Raise(); _ = LoadAsync(value); }
    }

    // --- stage picker: the locations in a row, the picked one's main stages under it, then that stage's variants ---
    public ObservableCollection<PacenoteLocationTile> PickerLocations { get; } = [];
    public PacenoteLocationTile? PickerLocation { get; private set { field = value; Raise(); Raise(nameof(HasPickerLocation)); } }
    public bool HasPickerLocation => PickerLocation != null;
    public PacenoteTrackTile? PickerTrack { get; private set { field = value; Raise(); Raise(nameof(HasPickerTrack)); } }
    public bool HasPickerTrack => PickerTrack != null;
    public bool PickerOpen { get; private set { field = value; Raise(); } }
    public ICommand TogglePicker => new Command(() =>
    {
        PickerOpen = !PickerOpen;
        if (!PickerOpen) return;
        foreach (var t in PickerLocations.SelectMany(l => l.Stages)) t.IsCurrent = t.Stage == Stage;
        ShowLocation(PickerLocations.FirstOrDefault(l => l.Stages.Any(t => t.Stage == Stage)));
        _ = LoadPickerImagesAsync();
    });
    public ICommand ClosePicker => new Command(() => PickerOpen = false);

    void BuildPicker()
    {
        PickerLocations.Clear();
        PickerLocation = null;
        var cards = EditableCards();
        foreach (var g in Stages.GroupBy(s => s.Location))
        {
            var tiles = g.Where(s => cards.ContainsKey(s.Row))
                .Select(s => new PacenoteStageTile(s, cards[s.Row], new Command(() => { Stage = s; PickerOpen = false; }))).ToList();
            if (tiles.Count == 0) continue;
            var first = tiles[0].Card.Stage;
            // Livigno's circuit stages have no pacenotes: left out of the picker
            if (g.Key.Contains("Livigno", StringComparison.OrdinalIgnoreCase)
                || (first?.LocationName ?? "").Contains("Livigno", StringComparison.OrdinalIgnoreCase)) continue;
            var tracks = new List<PacenoteTrackTile>();
            foreach (var tg in tiles.GroupBy(t => t.Card.TrackRow is { Length: > 0 } tr ? tr : t.Group))
            {
                PacenoteTrackTile? track = null;
                track = new PacenoteTrackTile(tg.First().Group, tg.ToList()) { Open = new Command(() => ShowTrack(track)) };
                tracks.Add(track);
            }
            var image = tiles.Select(t => t.Card.Stage?.Images.FirstOrDefault(i => i.Kind == "Location")).FirstOrDefault(i => i != null)
                        ?? tiles.Select(t => t.Card.Stage?.Images.FirstOrDefault(i => i.Kind == "Loading")).FirstOrDefault(i => i != null);
            PacenoteLocationTile? loc = null;
            loc = new PacenoteLocationTile(g.Key, first?.LocationName is { Length: > 0 } n ? n : tiles[0].Group, image, tracks)
            {
                Open = new Command(() => ShowLocation(loc)),
            };
            PickerLocations.Add(loc);
        }
    }

    /// <summary>The stages the editor offers, one card per row: the game's, then those switched-on mods add (as the
    /// rest of the launcher lists them). A row in several mods is the first mod's; a stock row stays the game's.</summary>
    Dictionary<string, ContentCard> EditableCards() =>
        _content.AllStages.Where(c => c.Source.IsStock || c.Source.Enabled)
            .OrderBy(c => c.Source.IsStock ? 0 : 1)
            .GroupBy(c => c.Row, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);

    void ShowLocation(PacenoteLocationTile? loc)
    {
        PickerLocation = loc;
        foreach (var l in PickerLocations) { l.IsPicked = l == loc; l.IsDim = loc != null && l != loc; }
        // the main stage of the stage being edited, when it is here
        ShowTrack(loc?.Tracks.FirstOrDefault(t => t.Variants.Any(v => v.Stage == Stage)));
    }

    void ShowTrack(PacenoteTrackTile? track)
    {
        PickerTrack = track;
        foreach (var t in PickerLocation?.Tracks ?? []) { t.IsPicked = t == track; t.IsDim = track != null && t != track; }
    }

    async Task LoadPickerImagesAsync()
    {
        foreach (var l in PickerLocations.ToList())
            if (l.Bitmap == null && l.Image is { } img) l.Bitmap = await _content.LoadImageAsync(img, 640);
    }

    /// <summary>A stage to open once the stages are loaded (the --stage start argument).</summary>
    public string? OpenWhenLoaded { get; set; }

    public void OpenVariant(string variant)
    {
        if (Stages.FirstOrDefault(s => s.Row == variant) is { } s) Stage = s;
    }

    /// <summary>Opens a layout: on its stage (read first when it's another stage).</summary>
    public void OpenLayout(PacenoteEdit edit)
    {
        if (Dirty) { Status = L.T("Save or undo your changes first."); return; }
        LayoutMenuOpen = false;
        if (_stock != null && _stock.Source.Table.Equals(edit.Table, StringComparison.OrdinalIgnoreCase))
        {
            ShowLayout(PacenoteEdits.Load(edit.Table, edit.Name));
            return;
        }
        _openLayout = edit.Name;
        OpenVariant(edit.Variant);
    }

    void ShowLayout(PacenoteEdit? layout)
    {
        _layout = layout;
        LayoutName = layout == null ? "" : PacenoteEdits.DisplayName(layout.Name);
        Fill(layout?.Calls ?? _stock?.Calls ?? []);
        RefreshLayouts();
        Status = "";
    }

    // --- layouts of the open stage ---
    public ObservableCollection<PacenoteEditItem> Layouts { get; } = [];
    public bool HasLayouts => Layouts.Count > 0;
    public bool HasLayout => _layout != null;
    /// <summary>The name the notes are saved under: the open layout's, or a new one typed in.</summary>
    public string LayoutName { get; set { field = value ?? ""; Raise(); Raise(nameof(CanSave)); } } = "";
    /// <summary>Save: changes, or the calls on screen under a new name.</summary>
    public bool CanSave => _stock != null && (Dirty || _layout == null ||
                                              !TypedLayoutName().Equals(_layout.Name, StringComparison.CurrentCultureIgnoreCase));
    public bool LayoutMenuOpen { get; set { field = value; Raise(); } }

    void RefreshLayouts()
    {
        Layouts.Clear();
        if (_stock != null)
            foreach (var e in PacenoteEdits.Layouts(_stock.Source.Table))
                Layouts.Add(new PacenoteEditItem(this, e, PacenoteEdits.DisplayName(e.Name))
                {
                    IsOpen = _layout != null && e.Name.Equals(_layout.Name, StringComparison.CurrentCultureIgnoreCase),
                });
        Raise(nameof(HasLayouts));
        Raise(nameof(HasLayout));
        Raise(nameof(IsMine));
    }

    /// <summary>A new layout: the box is emptied to type its name; Save keeps the calls on screen under it.</summary>
    public ICommand NewLayout => new Command(() =>
    {
        LayoutMenuOpen = false;
        LayoutName = "";
        Status = L.T("Type a name for the new notes layout, then save.");
    });

    /// <summary>The layout name typed in, as stored ("My notes" is the unnamed layout).</summary>
    string TypedLayoutName()
    {
        var n = LayoutName.Trim();
        if (n.Length == 0) return _layout?.Name ?? "";
        return n.Equals(PacenoteEdits.DisplayName(""), StringComparison.CurrentCultureIgnoreCase) ? "" : n;
    }

    async Task LoadAsync(PacenoteStage? stage)
    {
        var id = ++_loadId;
        _stock = null;
        _layout = null;
        LayoutName = "";
        Layouts.Clear();
        Raise(nameof(HasLayouts));
        Raise(nameof(HasLayout));
        Rows.Clear();
        _picked = null;
        RaisePicked();
        Map.Road = null; Map.Calls = []; Map.Picked = -1; Map.Raise();
        Title = stage?.Name ?? ""; Info = "";
        if (stage == null) { Status = ""; Loading = false; return; }
        if (_content.Reader is not { } reader) { Status = L.T("Cars and stages aren't loaded yet."); return; }
        Loading = true;
        Status = L.T("Reading the stage (the first time takes a few seconds)…");
        string? why = null;
        StagePacenotes? pn = null;
        try { pn = await Task.Run(() => reader.ReadPacenotes(stage.Row, out why, null, stage.Source)); }
        catch (Exception ex) { why = ex.Message; }
        if (id != _loadId) return;
        Loading = false;
        if (pn == null) { Status = why ?? L.T("This stage has no pacenotes in the game."); return; }
        _stock = pn;
        var want = _openLayout;
        _openLayout = null;
        ShowLayout(want != null ? PacenoteEdits.Load(pn.Source.Table, want) : PacenoteEdits.Active(pn.Source.Table));
        Raise(nameof(HasStage));
    }

    void Fill(IReadOnlyList<PacenoteCall> calls)
    {
        _baseline = calls.Select(c => c.Copy()).ToList();
        Rows.Clear();
        foreach (var c in calls.Select(c => c.Copy())) Rows.Add(new PacenoteRow(this, c));
        Renumber();
        Map.Road = _stock?.Source.Road;
        Map.Calls = Rows.Select(r => r.Call).ToList();
        Select(Rows.FirstOrDefault());
        Changed();
    }

    void Renumber()
    {
        for (var i = 0; i < Rows.Count; i++) Rows[i].Index = i;
        Map.Calls = Rows.Select(r => r.Call).ToList();
    }

    // --- picked call ---
    public void Select(PacenoteRow? row)
    {
        if (_picked != null) _picked.IsPicked = false;
        _picked = row;
        if (row != null) row.IsPicked = true;
        Map.Picked = row?.Index ?? -1;
        RaisePicked();
        Map.Raise();
    }

    void RaisePicked()
    {
        foreach (var p in new[] { nameof(HasPicked), nameof(PickedTitle), nameof(PickedChips), nameof(PickedAt), nameof(PickedLength),
                     nameof(PickedLink), nameof(PickedDescription), nameof(PickedRow), nameof(ZoomText) })
            Raise(p);
        Voice.PickedChanged();
    }

    public PacenoteRow? PickedRow { get => _picked; set { if (value != null && value != _picked) Select(value); } }
    public bool HasPicked => _picked != null;
    public string PickedTitle => _picked == null ? "" : L.F("CALL {0}", _picked.Number);
    public IReadOnlyList<TokenChip> PickedChips => _picked == null ? [] :
        _picked.Call.Tokens.Select((t, i) => new TokenChip(t, CategoryOf(t), new Command(() => RemoveToken(i)))).ToList();

    public string PickedAt
    {
        get => _picked?.Call.DistanceM.ToString("0.0", CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (_picked == null || !float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) || d < 0) { Raise(); return; }
            if (d.Equals(_picked.Call.DistanceM)) return;
            _picked.Call.DistanceM = d;
            Resort();
        }
    }

    public string PickedLength
    {
        get => _picked?.Call.LengthM.ToString("0.0", CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (_picked == null || !float.TryParse(value, NumberStyles.Float, CultureInfo.CurrentCulture, out var d) || d < 0) { Raise(); return; }
            if (d.Equals(_picked.Call.LengthM)) return;
            _picked.Call.LengthM = d;
            Changed();
        }
    }

    public bool PickedLink
    {
        get => _picked?.Call.LinkToNext ?? false;
        set { if (_picked == null || value == _picked.Call.LinkToNext) return; _picked.Call.LinkToNext = value; _picked.Refresh(); Changed(); }
    }

    public string PickedDescription
    {
        get => _picked?.Call.Description ?? "";
        set { if (_picked == null || (value ?? "") == _picked.Call.Description) return; _picked.Call.Description = value ?? ""; Changed(); }
    }

    /// <summary>A call moved past its neighbours: the list stays in road order, the call stays picked.</summary>
    void Resort()
    {
        var p = _picked;
        var sorted = Rows.OrderBy(r => r.Call.DistanceM).ToList();
        if (!sorted.SequenceEqual(Rows))
        {
            Rows.Clear();
            foreach (var r in sorted) Rows.Add(r);
        }
        Renumber();
        Select(p);
        p?.Refresh();
        Changed();
    }

    void AddToken(string token)
    {
        if (_picked == null) return;
        _picked.Call.Tokens.Add(token);
        _picked.Refresh();
        Raise(nameof(PickedChips));
        Changed();
    }

    void RemoveToken(int i)
    {
        if (_picked == null || i < 0 || i >= _picked.Call.Tokens.Count) return;
        _picked.Call.Tokens.RemoveAt(i);
        _picked.Refresh();
        Raise(nameof(PickedChips));
        Changed();
    }

    public ICommand AddCall => new Command(() =>
    {
        if (_stock == null) return;
        var after = _picked?.Call;
        var d = after == null ? 0 : after.DistanceM + Math.Max(after.LengthM, 20);
        var next = after == null ? null : Rows.Select(r => r.Call).FirstOrDefault(c => c.DistanceM > after.DistanceM);
        if (next != null && d >= next.DistanceM) d = (after!.DistanceM + next.DistanceM) / 2;
        var row = new PacenoteRow(this, new PacenoteCall { DistanceM = (float)Math.Round(d, 1), LengthM = 20 });
        var at = _picked == null ? Rows.Count : Rows.IndexOf(_picked) + 1;
        Rows.Insert(at, row);
        Renumber();
        Select(row);
        Changed();
    });

    /// <summary>The map: a new call at a distance along the road, in its place among the calls (20 m, or up to the next).</summary>
    void AddCallAt(double d)
    {
        if (_stock == null) return;
        var at = Rows.TakeWhile(r => r.Call.DistanceM <= d).Count();
        var len = at < Rows.Count ? Math.Min(20, Math.Max(1, Rows[at].Call.DistanceM - d - 0.5)) : 20;
        var row = new PacenoteRow(this, new PacenoteCall { DistanceM = (float)Math.Round(d, 1), LengthM = (float)Math.Round(len, 1) });
        Rows.Insert(at, row);
        Renumber();
        Select(row);
        Changed();
    }

    /// <summary>The arrow keys: the call before (-1) or after (+1) the picked one; the first when none is picked.</summary>
    public void Step(int by)
    {
        if (Rows.Count == 0) return;
        if (_picked == null) { Select(Rows[0]); return; }
        var i = Math.Clamp(_picked.Index + by, 0, Rows.Count - 1);
        if (i != _picked.Index) Select(Rows[i]);
    }

    /// <summary>Nothing over the page that takes the arrow keys itself (the stage picker, the copy panel, the layouts menu).</summary>
    public bool TakesArrows => HasStage && !PickerOpen && !CopyOpen && !LayoutMenuOpen;

    /// <summary>Voice: the picked call now says these words.</summary>
    internal void SetPickedTokens(IEnumerable<string> tokens)
    {
        if (_picked == null) return;
        _picked.Call.Tokens = [.. tokens];
        _picked.Refresh();
        Raise(nameof(PickedChips));
        Changed();
    }

    /// <summary>Voice: a new call after the picked one, saying these words.</summary>
    internal void AddCallWith(IEnumerable<string> tokens)
    {
        if (_stock == null) return;
        AddCall.Execute(null);
        SetPickedTokens(tokens);
    }

    public ICommand DeleteCall => new Command(() =>
    {
        if (_picked == null) return;
        var i = Rows.IndexOf(_picked);
        Rows.RemoveAt(i);
        Renumber();
        Select(Rows.Count == 0 ? null : Rows[Math.Min(i, Rows.Count - 1)]);
        Changed();
    });

    public ICommand Previous => new Command(() => { if (_picked != null && _picked.Index > 0) Select(Rows[_picked.Index - 1]); });
    public ICommand Next => new Command(() => { if (_picked != null && _picked.Index < Rows.Count - 1) Select(Rows[_picked.Index + 1]); });

    // --- zoom ---
    public ICommand ZoomIn => new Command(() => { Map.ViewM = Math.Max(40, (Map.ViewM ?? 2000) / 1.6); Map.Raise(); Raise(nameof(ZoomText)); });
    public ICommand ZoomOut => new Command(() => { Map.ViewM = Math.Min(4000, (Map.ViewM ?? 2000) * 1.6); Map.Raise(); Raise(nameof(ZoomText)); });
    public bool RoadAhead
    {
        get => Map.RoadAhead;
        set { Map.RoadAhead = value; _settings.PacenotesRoadAhead = value; _settings.Save(); Map.Raise(); Raise(); }
    }
    public ICommand FitStage => new Command(() => { Map.ViewM = null; Map.Raise(); Raise(nameof(ZoomText)); });
    public string ZoomText => _picked == null ? "" : Map.ViewM is { } v
        ? L.F("Zoomed on call {0} · {1}–{2} m", _picked.Number, Math.Max(0, _picked.Call.DistanceM - v).ToString("0", CultureInfo.CurrentCulture),
            (_picked.Call.DistanceM + v).ToString("0", CultureInfo.CurrentCulture))
        : L.T("Whole stage");

    // --- changes, save ---
    public bool Dirty { get; private set { field = value; Raise(); Raise(nameof(CanSave)); } }
    public string Problem { get; private set { field = value; Raise(); } } = "";
    public bool IsMine => _stock != null && _layout != null;

    internal void Changed()
    {
        var calls = Rows.Select(r => r.Call).ToList();
        Dirty = calls.Count != _baseline.Count || calls.Where((c, i) => !c.SameAs(_baseline[i])).Any();
        Problem = _tokens.Count == 0 ? "" : PacenoteEdits.Problem(calls, _tokens, _stock?.Source.Road?.LengthM) ?? "";
        Map.Calls = calls;
        Map.Raise();
        Raise(nameof(ZoomText));
        if (_stock != null)
        {
            var km = calls.Count == 0 ? 0 : (calls[^1].DistanceM - calls[0].DistanceM) / 1000.0;
            Info = L.N(calls.Count, "{0} call", "{0} calls") + " · " + L.F("{0:0.0} km of calls", km) + " · " +
                   (Dirty ? L.T("unsaved changes") : _layout != null ? PacenoteEdits.DisplayName(_layout.Name) : L.T("the game's notes"));
        }
        Raise(nameof(IsMine));
    }

    public ICommand Save => new Command(() =>
    {
        if (_stock == null) return;
        if (!string.IsNullOrEmpty(Problem)) { Status = Problem; return; }
        var calls = Rows.Select(r => r.Call.Copy()).ToList();
        var name = TypedLayoutName();
        var table = _stock.Source.Table;
        var edit = PacenoteEdits.Load(table, name) ?? new PacenoteEdit { Table = table, Variant = _stock.Source.Variant, Name = name };
        edit.Calls = calls;
        edit.BuildId = _game()?.BuildId ?? "";
        PacenoteEdits.Save(edit);
        PacenoteEdits.SetActive(table, name); // the saved layout is the one the game gets
        _layout = PacenoteEdits.Load(table, name);
        LayoutName = PacenoteEdits.DisplayName(name);
        _baseline = calls.Select(c => c.Copy()).ToList();
        ReloadEdits();
        Changed();
        Status = L.F("Saved as \"{0}\" and switched on for this stage. Put in game to hear it (game closed).", PacenoteEdits.DisplayName(name));
    });

    public ICommand Revert => new Command(() =>
    {
        if (_stock == null) return;
        var name = _layout?.Name;
        ShowLayout(name == null ? null : PacenoteEdits.Load(_stock.Source.Table, name));
    });

    /// <summary>Back to the game's notes: this stage's layouts are kept, all switched off (the container keeps them
    /// until the next Put in game).</summary>
    public ICommand UseGameNotes => new Command(() =>
    {
        if (_stock == null) return;
        PacenoteEdits.SetActive(_stock.Source.Table, null);
        _layout = null;
        ReloadEdits();
        ShowLayout(null);
        Status = L.T("Your layouts for this stage are kept and switched off. Put in game again to take them out of the game.");
    });

    /// <summary>Deletes the open layout; the stage goes back to its switched-on layout, or the game's notes.</summary>
    public ICommand DeleteLayout => new Command(() =>
    {
        if (_stock == null || _layout == null) return;
        var gone = PacenoteEdits.DisplayName(_layout.Name);
        PacenoteEdits.Delete(_stock.Source.Table, _layout.Name);
        _layout = null;
        ReloadEdits();
        ShowLayout(PacenoteEdits.Active(_stock.Source.Table));
        Status = L.F("\"{0}\" was deleted.", gone);
    });

    // --- copy to the other variants on the same road ---
    /// <summary>The copy panel: the variants that drive over this layout's road the same way, each with where the copy
    /// goes (a new layout, one of its layouts, or skipped) and whether it goes in the game.</summary>
    public ObservableCollection<PacenoteCopyTarget> CopyTargets { get; } = [];
    public bool CopyOpen { get; private set { field = value; Raise(); } }
    public bool CopyScanning { get; private set { field = value; Raise(); Raise(nameof(CopyEmpty)); } }
    public bool CopyEmpty => !CopyScanning && CopyTargets.Count == 0;
    public string CopyTitle { get; private set { field = value; Raise(); } } = "";
    PacenoteEdit? _copyLayout;
    StageRoad? _copyRoad;

    /// <summary>Finds the variants sharing the road (forward never goes on reverse) and opens the copy panel.</summary>
    public ICommand CopyToVariants => new Command(async () =>
    {
        if (_stock?.Source.Road is not { } road || _layout == null || Busy) return;
        if (Dirty) { Status = L.T("Save your changes first."); return; }
        if (_content.Reader is not { } reader || Stage == null) return;
        Busy = true;
        var source = _stock.Source;
        var layout = _layout;
        _copyLayout = layout;
        _copyRoad = road;
        CopyTargets.Clear();
        CopyTitle = L.F("COPY \"{0}\" TO OTHER VARIANTS", PacenoteEdits.DisplayName(layout.Name).ToUpper(CultureInfo.CurrentCulture));
        CopyScanning = true;
        CopyOpen = true;
        try
        {
            foreach (var other in Stages.Where(s => s.Location == Stage.Location && s.Row != source.Variant).ToList())
            {
                if (!CopyOpen) break;
                Status = L.F("Looking at {0}…", other.Name);
                StagePacenotes? pn;
                try { pn = await Task.Run(() => reader.ReadPacenotes(other.Row, out _, null, other.Source)); }
                catch (Exception) { continue; }
                if (pn?.Source.Road is not { } targetRoad || pn.Source.Table.Equals(source.Table, StringComparison.OrdinalIgnoreCase)) continue;
                var copied = 0;
                var result = await Task.Run(() => PacenoteCopy.Apply(road, layout.Calls, targetRoad, pn.Calls, pn.Calls, out copied));
                if (result == null) continue;
                CopyTargets.Add(new PacenoteCopyTarget(other.Name, pn, copied, layout.Name, layout.Enabled,
                    PacenoteEdits.Layouts(pn.Source.Table)));
            }
        }
        finally
        {
            Busy = false;
            CopyScanning = false;
            Status = "";
        }
    });

    public ICommand CloseCopy => new Command(() => CopyOpen = false);

    /// <summary>Copies to the variants as set in the panel.</summary>
    public ICommand ApplyCopy => new Command(async () =>
    {
        if (_copyLayout is not { } layout || _copyRoad is not { } road || Busy) return;
        Busy = true;
        var done = new List<string>();
        var failed = new List<string>();
        try
        {
            foreach (var t in CopyTargets.Where(t => t.Choice?.Name != null).ToList())
            {
                var pn = t.Pacenotes;
                var name = t.Choice!.Name!;
                var table = pn.Source.Table;
                var existing = PacenoteEdits.Load(table, name);
                var result = await Task.Run(() => PacenoteCopy.Apply(road, layout.Calls, pn.Source.Road!, existing?.Calls ?? pn.Calls, pn.Calls, out _));
                if (result == null || PacenoteEdits.Problem(result, _tokens, pn.Source.Road!.LengthM) != null) { failed.Add(t.Name); continue; }
                var edit = existing ?? new PacenoteEdit { Table = table, Variant = pn.Source.Variant, Name = name, Enabled = false };
                edit.Calls = result;
                edit.BuildId = _game()?.BuildId ?? "";
                PacenoteEdits.Save(edit);
                // the tick is what it ends up as: on puts it in the game (the variant's other layouts off); off takes it out
                if (t.PutInGame) PacenoteEdits.SetActive(table, name);
                else if (PacenoteEdits.Active(table)?.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase) == true) PacenoteEdits.SetActive(table, null);
                done.Add($"{t.Name.Split(" · ")[^1]} ({PacenoteEdits.DisplayName(name)})");
            }
        }
        finally
        {
            Busy = false;
            CopyOpen = false;
            ReloadEdits();
        }
        Status = (done.Count == 0 ? L.T("Nothing was copied.")
                     : L.F("\"{0}\" copied to {1}: {2}.", PacenoteEdits.DisplayName(layout.Name),
                         L.N(done.Count, "{0} variant", "{0} variants"), string.Join(", ", done)))
                 + (failed.Count == 0 ? "" : " " + L.F("Not copied (the calls would not fit): {0}.", string.Join(", ", failed)));
    });

    internal void ReloadEdits()
    {
        Edits.Clear();
        foreach (var e in PacenoteEdits.All())
            Edits.Add(new PacenoteEditItem(this, e, StageName(e.Variant) + " · " + PacenoteEdits.DisplayName(e.Name)));
        Raise(nameof(HasEdits));
        EditsChanged();
        if (_stock != null)
        {
            if (_layout != null) _layout = PacenoteEdits.Load(_stock.Source.Table, _layout.Name) ?? _layout;
            RefreshLayouts();
        }
    }

    void RefreshEditNames()
    {
        if (Edits.Any(e => e.Name.StartsWith(e.Edit.Variant + " · ", StringComparison.Ordinal))) ReloadEdits();
    }

    string StageName(string variant) => Stages.FirstOrDefault(s => s.Row == variant)?.Name ?? variant;

    internal void EditsChanged()
    {
        var game = _game();
        var installed = game != null && Directory.Exists(PacenoteEdits.ModDir(game));
        var on = PacenoteEdits.ForGame(Edits.Select(e => e.Edit)).Count;
        var stale = Edits.Where(e => e.Enabled && game?.BuildId != null && e.Edit.BuildId != "" && e.Edit.BuildId != game.BuildId).ToList();
        InGameText = (on == 0 ? L.T("No notes of yours switched on.") : L.N(on, "{0} stage switched on.", "{0} stages switched on.")) + " " +
                     (installed ? L.T("The game has a pacenotes pak from the launcher.") : L.T("Nothing from the launcher in the game yet.")) +
                     (stale.Count > 0 ? " " + L.T("Some were made on an older game build: check them, the game's own notes may have changed.") : "");
    }

    public string InGameText { get; private set { field = value; Raise(); } } = "";
    public bool Busy { get; private set { field = value; Raise(); } }

    public ICommand PutInGame => new Command(async () =>
    {
        var game = _game();
        if (game == null || Busy) return;
        if (_gameRunning()) { Status = L.T("Close the game first: the pacenotes are written into its mods folder."); return; }
        if (Dirty) { Status = L.T("Save your changes first."); return; }
        var usmap = ContentReader.ResolveUsmap(_settings.Usmap, game.BuildId);
        var retoc = TableMerge.FindRetoc();
        if (usmap == null || retoc == null) { Status = L.T("The game's mappings or retoc are missing (Settings)."); return; }
        Busy = true;
        try
        {
            var r = await PacenoteBuild.RunAsync(game, usmap, retoc, PacenoteEdits.All(), s => Dispatcher.UIThread.Post(() => Status = s));
            Status = r.Summary;
        }
        finally { Busy = false; EditsChanged(); }
    });
}
