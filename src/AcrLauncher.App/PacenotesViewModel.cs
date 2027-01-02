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
public sealed class PacenoteEditItem(PacenotesViewModel owner, PacenoteEdit edit, string name, string stage = "", string also = "") : Observable
{
    /// <summary>The stage's name, over the layout's (the Your notes list).</summary>
    public string Stage => stage;
    public PacenoteEdit Edit => edit;
    /// <summary>The shorter variants that have it too (the board).</summary>
    public string Also => also;
    /// <summary>The layout's name.</summary>
    public string Name => name;
    public string Sub => L.N(edit.Calls.Count, "{0} call", "{0} calls") + " · " + edit.Saved.ToString("g", CultureInfo.CurrentCulture);
    /// <summary>Put in the game: switching one layout on switches the stage's other layouts off.</summary>
    public bool Enabled
    {
        get => edit.Enabled;
        set
        {
            if (value == edit.Enabled) return;
            PacenoteEdits.Switch(edit, value);
            owner.ReloadEdits();
        }
    }
    /// <summary>The layout being edited.</summary>
    public bool IsOpen { get; set { field = value; Raise(); } }
    public ICommand Open => new Command(() => owner.OpenLayout(edit));

    // the menu a click on it opens (the Your notes list)
    public string NewName { get; set { field = value ?? ""; Raise(); } } = name;
    public ICommand Rename => new Command(() => owner.RenameLayout(edit, NewName));
    bool _sure;
    public string DeleteText => _sure ? L.T("Click again to delete") : L.T("Delete");
    public ICommand Delete => new Command(() =>
    {
        if (!_sure) { _sure = true; Raise(nameof(DeleteText)); return; }
        owner.RemoveLayout(edit);
    });
    /// <summary>The menu was opened or closed: start over.</summary>
    public void ResetMenu() { _sure = false; NewName = name; Raise(nameof(DeleteText)); }
}

/// <summary>A location on the Pacenotes start page's board: its picture and how many notes it has; a click unfolds them.</summary>
public sealed class PacenoteBoardTile(string name, PacenoteLocationTile? location, IReadOnlyList<PacenoteEditItem> notes) : Observable
{
    public string Key => location?.Row ?? "";
    public string NameUpper => name.ToUpperInvariant();
    /// <summary>Its tile on the stage picker, whose picture it shows; null for the notes of stages that aren't loaded.</summary>
    public PacenoteLocationTile? Location => location;
    public IReadOnlyList<PacenoteEditItem> Notes => notes;
    public string CountText => L.N(notes.Count, "{0} note", "{0} notes");
    public required ICommand Toggle { get; init; }
    public bool IsUnfolded { get; set { field = value; Raise(); } }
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
    /// <summary>The camera: where "up" on screen points (radians, world axes; -π/2 = north up) and its tilt from straight
    /// down (0 = top view, at most <see cref="StageMapControl.MaxPitch"/>). Kept while stages change.</summary>
    public double Heading { get; set; } = -Math.PI / 2;
    public double Pitch { get; set; }
    /// <summary>The stage's surroundings, when read and switched on; SceneryShown: which of its layer sets this variant has.</summary>
    public StageScenery? Scenery { get; set; }
    public bool[]? SceneryShown { get; set; }
    public bool SceneryOn { get; set; }
    /// <summary>Shown on the map while the scenery is read.</summary>
    public string SceneryNote { get; set; } = "";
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
    /// <summary>The picked stage could not be read yet: the game's files were closed for a moment.</summary>
    bool _waiting;
    CancellationTokenSource? _sceneryCts;
    (StagePacenoteSource Stage, ContentSource Source)? _sceneryFor;

    public PacenotesViewModel(ContentViewModel content, Func<GameInstall?> game, Func<bool> gameRunning, LauncherSettings settings)
    {
        _content = content;
        _game = game;
        _gameRunning = gameRunning;
        _settings = settings;
        Voice = new PacenoteVoiceViewModel(this, settings);
        Map.Category = CategoryOf;
        Map.SceneryOn = settings.PacenotesScenery;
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
        content.PictureChanged += c => { if (!c.IsCar) { foreach (var l in PickerLocations) l.Bitmap = null; LoadBoardImages(); } }; // the picker's are read again when it opens
        content.NamesChanged += () => { if (!Dirty) Rebuild(); }; // notes being edited stay: the names follow at the next read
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
        // variants in the game's order (as the home page shows them), not by name
        var order = new Dictionary<ContentCard, int>();
        foreach (var c in _content.AllStages) order.TryAdd(c, order.Count);
        foreach (var s in EditableCards().Values
                     .OrderBy(s => s.Stage?.LocationName ?? s.Group).ThenBy(s => s.Group).ThenBy(s => order.GetValueOrDefault(s, int.MaxValue)))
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
        if (_waiting && Stage != null) _ = LoadAsync(Stage); // picked while the game's files were being opened again
        ReloadEdits(); // the stages' names are known now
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
        set
        {
            if (value == field) return;
            if (Dirty)
            {
                // the same stage from a list read again: the notes being edited stay. Another one waits for Save or Undo
                if (value != null && value.Row == field?.Row) field = value;
                else if (value != null) Status = L.T("Save or undo your changes first.");
                Raise();
                return;
            }
            field = value;
            Raise();
            Raise(nameof(HasOpenStage));
            Raise(nameof(AtStart));
            _ = LoadAsync(value);
        }
    }

    /// <summary>A stage is open (or being read): Close goes back to the start.</summary>
    public bool HasOpenStage => Stage != null;
    /// <summary>No stage is open: the start page, with the board of your notes.</summary>
    public bool AtStart => Stage == null;

    /// <summary>Closes the stage; with changes not saved, asks first.</summary>
    public ICommand CloseStage => new Command(() => { PickerOpen = false; CloseCopy.Execute(null); if (Dirty) LeaveOpen = true; else CloseNow(); });
    public bool LeaveOpen { get; private set { field = value; Raise(); } }
    public ICommand LeaveCancel => new Command(() => LeaveOpen = false);
    public ICommand LeaveDiscard => new Command(CloseNow);
    public ICommand LeaveSave => new Command(() =>
    {
        LeaveOpen = false;
        Save.Execute(null);
        if (!Dirty) CloseNow(); // else what stopped the save is shown over the map
    });
    void CloseNow()
    {
        LeaveOpen = false;
        Dirty = false;
        Stage = null;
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
        _ = LoadImagesAsync(PickerLocations.ToList());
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
                || (tiles[0].Card.GameStage?.LocationName ?? "").Contains("Livigno", StringComparison.OrdinalIgnoreCase)) continue;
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

    async Task LoadImagesAsync(IReadOnlyList<PacenoteLocationTile> locations)
    {
        foreach (var l in locations)
            if (l.Bitmap == null)
                l.Bitmap = LocationTile.OwnPicture(l.Row, l.Stages.Select(t => t.Card), _content.CustomImageFor) is { } own
                    ? await ContentViewModel.LoadFileAsync(own, 640) : l.Image is { } img ? await _content.LoadImageAsync(img, 640) : null;
    }

    // --- the start page's board: your notes by location, one location unfolded at a time ---
    public ObservableCollection<PacenoteBoardTile> Board { get; } = [];
    /// <summary>The unfolded location.</summary>
    public PacenoteBoardTile? BoardOpen { get; private set { field = value; Raise(); Raise(nameof(HasBoardOpen)); } }
    public bool HasBoardOpen => BoardOpen != null;
    bool _boardShown;

    /// <summary>The page is on screen: the board's pictures are read from now on.</summary>
    public void ShowBoard() { _boardShown = true; LoadBoardImages(); }

    void LoadBoardImages()
    {
        if (_boardShown) _ = LoadImagesAsync(Board.Select(b => b.Location).OfType<PacenoteLocationTile>().ToList());
    }

    void BuildBoard(IReadOnlyList<PacenoteEdit> all, IReadOnlyList<PacenoteEdit> listed)
    {
        var unfolded = BoardOpen?.Key;
        Board.Clear();
        BoardOpen = null;
        if (!HasData) return; // the stages aren't known yet
        var groups = listed.GroupBy(e => PickerLocations.FirstOrDefault(l => l.Stages.Any(t => t.Stage.Row.Equals(e.Variant, StringComparison.OrdinalIgnoreCase))))
            .OrderBy(g => g.Key == null).ThenBy(g => g.Key?.Name, StringComparer.CurrentCulture);
        foreach (var g in groups)
        {
            string Short(string variant)
            {
                var n = StageName(variant);
                return g.Key is { } l && n.StartsWith(l.Name + " · ", StringComparison.Ordinal) ? n[(l.Name.Length + 3)..] : n;
            }
            var notes = g.Select(e =>
            {
                var also = all.Where(p => PacenoteVariants.Follows(p, e)).Select(p => StageName(p.Variant).Split(" · ")[^1]).ToList();
                return new PacenoteEditItem(this, e, PacenoteEdits.DisplayName(e.Name), Short(e.Variant),
                    also.Count == 0 ? "" : L.F("Also on: {0}", string.Join(", ", also)));
            }).ToList();
            PacenoteBoardTile? tile = null;
            tile = new PacenoteBoardTile(g.Key?.Name ?? L.T("Other"), g.Key, notes) { Toggle = new Command(() => Unfold(BoardOpen == tile ? null : tile)) };
            Board.Add(tile);
        }
        if (unfolded != null) Unfold(Board.FirstOrDefault(b => b.Key == unfolded));
        LoadBoardImages();
    }

    void Unfold(PacenoteBoardTile? tile)
    {
        BoardOpen = tile;
        foreach (var b in Board) b.IsUnfolded = b == tile;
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
        if (!Stages.Any(s => s.Row == edit.Variant)) { Status = L.T("This stage isn't loaded: its mod may be switched off."); return; }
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
        _waiting = false;
        _stock = null;
        _layout = null;
        LayoutName = "";
        Layouts.Clear();
        Raise(nameof(HasLayouts));
        Raise(nameof(HasLayout));
        Rows.Clear();
        _picked = null;
        _baseline = [];
        Dirty = false; // nothing is on screen any more, and the next stage may not be readable
        Problem = "";
        RaisePicked();
        Map.Road = null; Map.Calls = []; Map.Picked = -1;
        _sceneryCts?.Cancel(); _sceneryFor = null;
        Map.Scenery = null; Map.SceneryShown = null; Map.SceneryNote = "";
        Map.Raise();
        Title = stage?.Name ?? ""; Info = "";
        if (stage == null) { Status = ""; Loading = false; return; }
        if (_content.Reader is not { } reader) { _waiting = true; Status = L.T("Cars and stages aren't loaded yet."); return; }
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
        _sceneryFor = (pn.Source, stage.Source);
        _ = LoadSceneryAsync();
        var want = _openLayout;
        _openLayout = null;
        if (want == null && PacenoteVariants.FullOf(stage.Row) is { } full && PacenoteEdits.Layouts(pn.Source.Table).Count == 0
            && PacenoteEdits.All().FirstOrDefault(e => e.Enabled && e.Variant.Equals(full, StringComparison.OrdinalIgnoreCase)) is { } fullNotes)
        {
            // the full version's notes are on: this part of it has them too
            Loading = true;
            await ApplyToParts(fullNotes, null, stage.Row);
            if (id != _loadId) return;
            Loading = false;
            ReloadEdits();
        }
        ShowLayout(want != null ? PacenoteEdits.Load(pn.Source.Table, want) : PacenoteEdits.Active(pn.Source.Table));
        Raise(nameof(HasStage));
    }

    /// <summary>The scenery of the stage on screen, read in the background (the first time a level is opened: 10 to 40 s,
    /// then from its file). The calls can be edited meanwhile.</summary>
    async Task LoadSceneryAsync()
    {
        if (!Map.SceneryOn || Map.Scenery != null || _sceneryFor is not { } want || _content.Reader is not { } reader) return;
        _sceneryCts?.Cancel();
        var cts = _sceneryCts = new CancellationTokenSource();
        var shown = 0.0;
        void Note(double f)
        {
            if (f - shown < 0.02 && f < 1) return;
            shown = f;
            Avalonia.Threading.Dispatcher.UIThread.Post(() =>
            {
                if (cts.IsCancellationRequested) return;
                Map.SceneryNote = L.F("Reading the scenery… {0}%", (int)(f * 100));
                Map.Raise();
            });
        }
        Map.SceneryNote = L.F("Reading the scenery… {0}%", 0);
        Map.Raise();
        StageScenery? sc = null;
        try { sc = await Task.Run(() => reader.ReadScenery(want.Stage, want.Source, Note, cts.Token), cts.Token); }
        catch (OperationCanceledException) { return; }
        catch (Exception ex) when (ex is not OutOfMemoryException) { } // no scenery: the map as before
        if (cts.IsCancellationRequested || _sceneryFor != want) return;
        Map.Scenery = sc;
        Map.SceneryShown = sc?.LayerSets.Select(set => set.Length == 0 || set.Any(want.Stage.Layers.Contains) ||
            !set.Any(l => l.Contains("GameplayActors", StringComparison.OrdinalIgnoreCase) || l.Contains("GamplayActors", StringComparison.OrdinalIgnoreCase) ||
                          l.Contains("RallyProps", StringComparison.OrdinalIgnoreCase))).ToArray(); // the other variants' own objects stay hidden
        Map.SceneryNote = "";
        Map.Raise();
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

    /// <summary>Metres as typed: "12.5" and "12,5" are the same whatever Windows' language is.</summary>
    static float? Metres(string? text) =>
        float.TryParse(text?.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && float.IsFinite(d) && d >= 0 ? d : null;

    public string PickedAt
    {
        get => _picked?.Call.DistanceM.ToString("0.0", CultureInfo.CurrentCulture) ?? "";
        set
        {
            if (_picked == null || Metres(value) is not { } d) { Raise(); return; }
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
            if (_picked == null || Metres(value) is not { } d) { Raise(); return; }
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

    /// <summary>Moves a word of the picked call to another place in it (the chips are dragged).</summary>
    public void MoveToken(int from, int to)
    {
        if (_picked == null) return;
        var t = _picked.Call.Tokens;
        if (from == to || from < 0 || to < 0 || from >= t.Count || to >= t.Count) return;
        var word = t[from];
        t.RemoveAt(from);
        t.Insert(to, word);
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
    public bool TakesArrows => HasStage && !PickerOpen && !CopyOpen && !LayoutMenuOpen && !LeaveOpen;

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
    /// <summary>Back to looking straight down (the turn stays).</summary>
    public ICommand TopView => new Command(() => { Map.Pitch = 0; Map.Raise(); });
    public bool Scenery
    {
        get => Map.SceneryOn;
        set
        {
            Map.SceneryOn = value; _settings.PacenotesScenery = value; _settings.Save();
            if (value) _ = LoadSceneryAsync();
            else { _sceneryCts?.Cancel(); Map.SceneryNote = ""; }
            Map.Raise(); Raise();
        }
    }
    /// <summary>The tick next to Scenery.</summary>
    public bool HideScenery { get => !Scenery; set { Scenery = !value; Raise(); } }
    public ICommand FitStage => new Command(() => { Map.ViewM = null; Map.Pitch = 0; Map.Raise(); Raise(nameof(ZoomText)); });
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
                   (Dirty ? L.T("unsaved changes") : _layout != null ? PacenoteEdits.DisplayName(_layout.Name) : L.T("the game's notes")) +
                   (!Dirty && _layout is { Own: false, Full.Length: > 0 } ? " · " + L.T("from the full version") : "");
        }
        Raise(nameof(IsMine));
    }

    public ICommand Save => new Command(async () =>
    {
        if (_stock == null || Busy) return;
        if (!string.IsNullOrEmpty(Problem)) { Status = Problem; return; }
        var calls = Rows.Select(r => r.Call.Copy()).ToList();
        var name = TypedLayoutName();
        var table = _stock.Source.Table;
        if (PacenoteEdits.InTheWay(table, name, _layout?.Name) is { } other)
        {
            Status = L.F("There is already a layout called \"{0}\". Type another name, or open that one to change it.", PacenoteEdits.DisplayName(other.Name));
            return;
        }
        var edit = PacenoteEdits.Load(table, name) ?? new PacenoteEdit { Table = table, Variant = _stock.Source.Variant, Name = name };
        edit.Calls = calls;
        edit.BuildId = _game()?.BuildId ?? "";
        edit.Own = PacenoteVariants.FullOf(_stock.Source.Variant) != null;
        edit.Full = "";
        var stock = _stock;
        PacenoteEdits.Save(edit);
        PacenoteEdits.SetActive(table, name); // the saved layout is the one the game gets
        edit.Enabled = true;
        _layout = PacenoteEdits.Load(table, name);
        LayoutName = PacenoteEdits.DisplayName(name);
        _baseline = calls.Select(c => c.Copy()).ToList();
        ReloadEdits();
        Changed();
        var saved = L.F("Saved as \"{0}\" and switched on for this stage. Put in game to hear it (game closed).", PacenoteEdits.DisplayName(name));
        Status = saved;
        if (!Stages.Any(s => edit.Variant.Equals(PacenoteVariants.FullOf(s.Row), StringComparison.OrdinalIgnoreCase))) return;
        // the full version: its shorter variants driven the same way get the same notes
        Busy = true;
        Status = saved + " " + L.T("Applying it to the shorter variants…");
        try
        {
            var (done, kept, failed) = await ApplyToParts(edit, stock);
            Status = saved
                + (done.Count == 0 ? "" : " " + L.F("Also applied to: {0}.", string.Join(", ", done)))
                + (kept.Count == 0 ? "" : " " + L.F("Edited on their own, left as they are: {0}.", string.Join(", ", kept)))
                + (failed.Count == 0 ? "" : " " + L.F("Not copied (the calls would not fit): {0}.", string.Join(", ", failed)));
        }
        finally { Busy = false; ReloadEdits(); }
    });

    /// <summary>Copies a full version's layout onto its shorter variants driven the same way, under the same name and
    /// switched on like it. Notes edited by hand on a variant stay. Game: the full version's own notes (read when not given).</summary>
    /// <param name="only">this variant only</param>
    /// <param name="missingOnly">the variants that don't have it yet only</param>
    async Task<(List<string> Done, List<string> Kept, List<string> Failed)> ApplyToParts(PacenoteEdit full, StagePacenotes? game, string? only = null, bool missingOnly = false)
    {
        List<string> done = [], kept = [], failed = [];
        if (_content.Reader is not { } reader) return (done, kept, failed);
        var all = PacenoteEdits.All();
        bool Has(string row) => all.Any(e => e.Variant.Equals(row, StringComparison.OrdinalIgnoreCase)
            && (e.Name.Equals(full.Name, StringComparison.CurrentCultureIgnoreCase) || e is { Own: true, Enabled: true }));
        var parts = Stages.Where(s => full.Variant.Equals(PacenoteVariants.FullOf(s.Row), StringComparison.OrdinalIgnoreCase)
                                      && (only == null || s.Row == only) && !(missingOnly && Has(s.Row))).ToList();
        if (parts.Count == 0) return (done, kept, failed);
        if (game == null && Stages.FirstOrDefault(s => s.Row.Equals(full.Variant, StringComparison.OrdinalIgnoreCase)) is { } fs)
            try { game = await Task.Run(() => reader.ReadPacenotes(fs.Row, out _, null, fs.Source)); }
            catch (Exception) { /* no road: nothing to go by */ }
        if (game?.Source.Road is not { } road) return (done, kept, failed);
        foreach (var s in parts)
        {
            var name = s.Name.Split(" · ")[^1];
            try
            {
                var pn = await Task.Run(() => reader.ReadPacenotes(s.Row, out _, null, s.Source));
                if (pn?.Source.Road is not { } to || pn.Source.Table.Equals(full.Table, StringComparison.OrdinalIgnoreCase)) continue;
                var table = pn.Source.Table;
                var has = PacenoteEdits.Load(table, full.Name);
                if (has is { Own: true }) { kept.Add(name); continue; }
                if (PacenoteEdits.InTheWay(table, full.Name, full.Name) != null) { failed.Add(name); continue; }
                var calls = await Task.Run(() => PacenoteCopy.Apply(road, full.Calls, game.Calls, to, has?.Calls ?? pn.Calls, pn.Calls, out _));
                if (calls == null) continue; // drives another road
                if (_tokens.Count > 0 && PacenoteEdits.Problem(calls, _tokens, to.LengthM) != null) { failed.Add(name); continue; }
                if (has is { Full: "" }) PacenoteEdits.Backup(table, full.Name); // maybe edited by hand in an older launcher
                var e = has ?? new PacenoteEdit { Table = table, Variant = pn.Source.Variant, Name = full.Name, Enabled = false };
                e.Calls = calls;
                e.Full = full.Variant;
                e.BuildId = _game()?.BuildId ?? "";
                PacenoteEdits.Save(e);
                var active = PacenoteEdits.Active(table);
                if (full.Enabled && active is not { Own: true }) PacenoteEdits.SetActive(table, full.Name);
                else if (!full.Enabled && active?.Name.Equals(full.Name, StringComparison.CurrentCultureIgnoreCase) == true) PacenoteEdits.SetActive(table, null);
                done.Add(name);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException) { failed.Add(name); }
        }
        return (done, kept, failed);
    }

    /// <summary>Your notes: another name for a layout (and for the shorter variants' that go with it).</summary>
    internal void RenameLayout(PacenoteEdit edit, string name)
    {
        name = name.Trim();
        if (name.Equals(PacenoteEdits.DisplayName(""), StringComparison.CurrentCultureIgnoreCase)) name = "";
        else if (name == "") { Status = L.T("Type a name first."); return; }
        if (name == edit.Name || Busy) return;
        var open = _layout != null && _layout.Table.Equals(edit.Table, StringComparison.OrdinalIgnoreCase) && _layout.Name.Equals(edit.Name, StringComparison.CurrentCultureIgnoreCase);
        var old = PacenoteEdits.DisplayName(edit.Name);
        try
        {
            if (PacenoteEdits.Rename(edit, name) is { } other)
            {
                Status = L.F("There is already a layout called \"{0}\". Type another name, or open that one to change it.", PacenoteEdits.DisplayName(other.Name));
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { Status = L.F("Not saved: {0}", ex.Message); ReloadEdits(); return; }
        if (open) { _layout = edit; LayoutName = PacenoteEdits.DisplayName(name); }
        ReloadEdits();
        Changed();
        Status = L.F("Renamed \"{0}\" to \"{1}\".", old, PacenoteEdits.DisplayName(name));
    }

    /// <summary>Your notes: deletes a layout (and the shorter variants' that go with it).</summary>
    internal void RemoveLayout(PacenoteEdit edit)
    {
        if (Busy) return;
        var open = _stock != null && _layout != null && _layout.Table.Equals(edit.Table, StringComparison.OrdinalIgnoreCase) && _layout.Name.Equals(edit.Name, StringComparison.CurrentCultureIgnoreCase);
        if (open && Dirty) { Status = L.T("Save or undo your changes first."); return; }
        PacenoteEdits.DeleteWithParts(edit);
        if (open) _layout = null;
        ReloadEdits();
        if (open) ShowLayout(PacenoteEdits.Active(_stock!.Source.Table));
        Status = L.F("\"{0}\" was deleted.", PacenoteEdits.DisplayName(edit.Name));
    }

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
        if (PacenoteEdits.Active(_stock.Source.Table) is { } on) PacenoteEdits.Switch(on, false);
        _layout = null;
        ReloadEdits();
        ShowLayout(null);
        Status = L.T("Your layouts for this stage are kept and switched off. Put in game again to take them out of the game.");
    });

    /// <summary>Deletes the open layout; the stage goes back to its switched-on layout, or the game's notes.</summary>
    public ICommand DeleteLayout => new Command(() =>
    {
        if (_stock == null || _layout == null) return;
        LayoutMenuOpen = false;
        RemoveLayout(_layout);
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
    StagePacenotes? _copyFrom;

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
        var from = _stock;
        _copyFrom = from;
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
                var result = await Task.Run(() => PacenoteCopy.Apply(road, layout.Calls, from.Calls, targetRoad, pn.Calls, pn.Calls, out copied));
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
        if (_copyLayout is not { } layout || _copyFrom is not { Source.Road: { } road } from || Busy) return;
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
                if (PacenoteEdits.InTheWay(table, name, name) != null) { failed.Add(t.Name); continue; } // another layout's file
                var result = await Task.Run(() => PacenoteCopy.Apply(road, layout.Calls, from.Calls, pn.Source.Road!, existing?.Calls ?? pn.Calls, pn.Calls, out _));
                if (result == null || PacenoteEdits.Problem(result, _tokens, pn.Source.Road!.LengthM) != null) { failed.Add(t.Name); continue; }
                var edit = existing ?? new PacenoteEdit { Table = table, Variant = pn.Source.Variant, Name = name, Enabled = false };
                edit.Calls = result;
                edit.BuildId = _game()?.BuildId ?? "";
                // copied from its full version, it goes with it from now on; from another variant, it is its own
                edit.Full = layout.Variant.Equals(PacenoteVariants.FullOf(edit.Variant), StringComparison.OrdinalIgnoreCase) ? layout.Variant : "";
                edit.Own = edit.Full == "" && PacenoteVariants.FullOf(edit.Variant) != null;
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
        var all = PacenoteEdits.All();
        var listed = PacenoteVariants.Listed(all);
        BuildBoard(all, listed);
        foreach (var e in listed)
            Edits.Add(new PacenoteEditItem(this, e, PacenoteEdits.DisplayName(e.Name), StageName(e.Variant)));
        Raise(nameof(HasEdits));
        EditsChanged();
        if (_stock != null)
        {
            if (_layout != null) _layout = PacenoteEdits.Load(_stock.Source.Table, _layout.Name) ?? _layout;
            RefreshLayouts();
        }
    }

    string StageName(string variant) => Stages.FirstOrDefault(s => s.Row == variant)?.Name ?? variant;

    internal void EditsChanged()
    {
        var game = _game();
        var installed = game != null && Directory.Exists(PacenoteEdits.ModDir(game));
        var all = PacenoteEdits.All();
        var on = PacenoteEdits.ForGame(all).Count;
        var stale = all.Where(e => e.Enabled && game?.BuildId != null && e.BuildId != "" && e.BuildId != game.BuildId).ToList();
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
            // full versions saved before their shorter variants followed them
            foreach (var full in PacenoteEdits.All().Where(e => e.Enabled && PacenoteVariants.FullOf(e.Variant) == null))
            {
                Status = L.T("Applying it to the shorter variants…");
                await ApplyToParts(full, null, missingOnly: true);
            }
            ReloadEdits();
            var r = await PacenoteBuild.RunAsync(game, usmap, retoc, PacenoteEdits.All(), s => Dispatcher.UIThread.Post(() => Status = s));
            Status = r.Summary;
        }
        finally { Busy = false; EditsChanged(); }
    });
}
