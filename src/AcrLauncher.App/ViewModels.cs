using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? n = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value; Raise(n); return true;
    }
}

public sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? p) => true;
    public void Execute(object? p) => run();
}

/// <summary>
/// One row of the pak-mod list: a category header, a group (folder with 2+ mods) or a mod.
/// Headers and groups fold; rows under a folded one are left out of the visible list.
/// </summary>
public sealed class ModRowItem : Observable
{
    readonly MainViewModel _owner;
    readonly string? _groupName;
    readonly int _depth;

    ModRowItem(MainViewModel owner, int depth, string? groupName)
    { _owner = owner; _depth = depth; _groupName = groupName; Fold = new Command(() => owner.ToggleFold(this)); }

    public static ModRowItem Header(MainViewModel owner, ModCategory cat, IReadOnlyList<ModNode> nodes) =>
        new(owner, 0, null) { HeaderCategory = cat, HeaderNodes = nodes };

    public static ModRowItem ForNode(MainViewModel owner, ModNode node, int depth, string? groupName, ModCategory cat) =>
        new(owner, depth, groupName) { Node = node, NodeCategory = cat };

    public ModNode? Node { get; private init; }
    public ModCategory? HeaderCategory { get; private init; }
    IReadOnlyList<ModNode> HeaderNodes { get; init; } = [];
    ModCategory NodeCategory { get; init; }

    public bool IsHeader => HeaderCategory != null;
    public bool IsNode => Node != null;
    public bool IsGroup => Node?.IsGroup == true;
    public bool IsTopLevel => IsNode && _depth == 0;
    public bool IsChild => _depth > 0;
    public int Depth => _depth;
    public Avalonia.Thickness Indent => new(_depth * 28, 0, 0, 0);

    /// <summary>Fold key, saved in settings.</summary>
    public string FoldKey => IsHeader ? $"cat:{HeaderCategory}" : $"group:{Node!.Path}";
    public bool CanFold => IsHeader || IsGroup;
    public bool Expanded { get; set { field = value; Raise(); Raise(nameof(FoldGlyph)); } }
    public string FoldGlyph => Expanded ? "▾" : "▸";
    public ICommand Fold { get; }

    public string Name => IsHeader ? CategoryTitle(HeaderCategory!.Value) : Node!.Name;
    public string Size => Format.Size(IsHeader ? HeaderNodes.Sum(n => n.SizeBytes) : Node!.SizeBytes);
    public string Detail
    {
        get
        {
            if (IsHeader)
            {
                var mods = HeaderNodes.SelectMany(n => n.AllMods).ToList();
                return $"{HeaderNodes.Count} entr{(HeaderNodes.Count == 1 ? "y" : "ies")} · {mods.Count(m => m.Enabled)} of {mods.Count} mods on";
            }
            if (IsGroup)
                return $"Group · {Node!.AllMods.Count(m => m.Enabled)} of {Node.AllMods.Count()} mods on · switches all of them";
            return (IsChild ? $"Part of {_groupName} · {NodeCategory} · " : "") + Node!.Mod!.Set.BaseName;
        }
    }
    public string Warnings => IsHeader ? "" : string.Join("\n", Node!.Warnings);
    public bool HasWarnings => !IsHeader && Node!.Warnings.Any();
    public bool NotBusy => !_owner.Busy;
    internal void RaiseBusy() => Raise(nameof(NotBusy));

    /// <summary>Bound to the checkbox (null = some mods of the group on). A click moves the files; the list then reloads.</summary>
    public bool? Enabled
    {
        get => Node?.Enabled;
        set
        {
            if (Node == null) return;
            var target = value ?? true; // clicking a mixed group switches all on
            if (_owner.Busy || Node.Enabled == target) { Raise(); return; }
            _ = _owner.ToggleAsync(this, target);
        }
    }

    public static IReadOnlyList<ModCategory> AllCategories { get; } = Enum.GetValues<ModCategory>();

    /// <summary>Category picker on top-level rows; a change is saved as the user's choice for this path.</summary>
    public ModCategory Category
    {
        get => NodeCategory;
        set { if (Node != null && value != NodeCategory) _owner.SetCategory(Node.Path, value); }
    }

    // --- look ---
    public string HeaderLabel => Name.ToUpperInvariant();
    public ModCategory ShownCategory => HeaderCategory ?? NodeCategory;
    public IBrush CategoryBrush => CategoryColor(ShownCategory);
    public string CategoryName => ShownCategory.ToString();
    /// <summary>Left margin of a child row; the thin line shows which folder it belongs to.</summary>
    public Avalonia.Thickness ThreadMargin => new(Math.Max(0, _depth - 1) * 22 + 10, 0, 0, 0);
    public IBrush NameBrush => Node?.Enabled == false ? new SolidColorBrush(Color.Parse("#B4B7BD")) : new SolidColorBrush(Color.Parse("#ECEEF0"));

    // --- inspector (the selected row) ---
    public string InspectorTitle => IsGroup ? "FOLDER" : "MOD";
    public string AddsCars => Added.cars.ToString();
    public string AddsStages => Added.stages.ToString();
    public Bitmap? AddedImage => Added.image;
    public bool HasAddedImage => Added.image != null;
    (int cars, int stages, Bitmap? image) Added =>
        Node == null ? (0, 0, null) : _owner.Content.AddedBy(Node.AllMods.Select(m => m.Id));
    internal void RaiseContent() { Raise(nameof(AddsCars)); Raise(nameof(AddsStages)); Raise(nameof(AddedImage)); Raise(nameof(HasAddedImage)); }
    public string ToggleText => Node?.Enabled == true ? (IsGroup ? "Turn all off" : "Turn off") : (IsGroup ? "Turn all on" : "Turn on");
    public bool ToggleIsAccent => Node?.Enabled != true;
    public bool ToggleIsSoft => Node?.Enabled == true;
    public ICommand Toggle => new Command(() => { if (Node != null && !_owner.Busy) _ = _owner.ToggleAsync(this, Node.Enabled != true); });
    public ICommand OpenFolder => new Command(() =>
    {
        var dir = Node?.AllMods.FirstOrDefault()?.Directory;
        if (dir != null && System.IO.Directory.Exists(dir))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dir) { UseShellExecute = true });
    });

    public static IBrush CategoryColor(ModCategory c) => new SolidColorBrush(Color.Parse(c switch
    {
        ModCategory.Car => "#5B9CF5",
        ModCategory.Stage => "#F2A53A",
        ModCategory.Codriver => "#B58CF0",
        _ => "#9A9DA4",
    }));

    public static string CategoryTitle(ModCategory c) => c switch
    {
        ModCategory.Car => "Cars",
        ModCategory.Stage => "Stages",
        ModCategory.Codriver => "Co-drivers",
        _ => "Misc",
    };
}

public sealed class Ue4ssItem(MainViewModel owner, Ue4ssMod mod) : Observable
{
    bool _enabled = mod.Enabled;
    public string Name => mod.Name;
    public string Note => (mod.InModsTxt ? "" : "not in mods.txt ") + (mod.HasEnabledTxt ? "(enabled.txt)" : "");
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            if (owner.SetUe4ss(mod.Name, value)) _enabled = value;
            Raise();
        }
    }
}

/// <summary>A category filter pill over the mod list ("All" when Category is null).</summary>
public sealed class FilterPill(MainViewModel owner, ModCategory? cat, string label) : Observable
{
    public ModCategory? Category => cat;
    public string Label => label;
    public string Count { get; set { field = value; Raise(); } } = "";
    public bool IsOn
    {
        get => owner.CategoryFilter == cat;
        set { if (value) owner.CategoryFilter = cat; else Raise(); }
    }
    internal void RaiseOn() => Raise(nameof(IsOn));
}

public sealed class MainViewModel : Observable
{
    // --- pages ---
    public string Page
    {
        get;
        set
        {
            field = value;
            foreach (var p in new[] { nameof(IsHome), nameof(IsEvents), nameof(IsSetups), nameof(IsLibrary), nameof(IsMods), nameof(IsUe4ss), nameof(IsSettings), nameof(NotHome), nameof(IsLibCars), nameof(IsLibStages) })
                Raise(p);
        }
    } = "home";
    public bool IsHome => Page == "home";
    public bool NotHome => !IsHome;
    public bool IsLibrary => Page == "library";
    public bool IsLibCars => IsLibrary && Content.ShowCars;
    public bool IsLibStages => IsLibrary && !Content.ShowCars;
    public bool IsEvents => Page == "events";
    public bool IsSetups => Page == "setups";
    public bool IsMods => Page == "mods";
    public bool IsUe4ss => Page == "ue4ss";
    public bool IsSettings => Page == "settings";

    public void Go(string page)
    {
        switch (page)
        {
            case "cars": Content.SetKind(true); Page = "library"; break;
            case "stages": Content.SetKind(false); Page = "library"; break;
            case "events": Events.ReloadSave(); Page = page; break; // a session may have added medals
            case "setups": Setups.ReloadSave(); Page = page; break;
            default: Page = page; break;
        }
    }

    // --- mod list filters + inspector ---
    public ObservableCollection<FilterPill> Filters { get; } = [];
    public ModCategory? CategoryFilter
    {
        get;
        set { field = value; foreach (var f in Filters) f.RaiseOn(); Rebuild(); }
    }
    public string ModSearch { get; set { field = value; Raise(); Rebuild(); } } = "";
    public ModRowItem? SelectedRow
    {
        get;
        set
        {
            if (value?.IsHeader == true) { Raise(); return; } // headers fold, they don't select
            field = value; Raise(); Raise(nameof(HasSelection)); Raise(nameof(NoSelection));
            value?.RaiseContent();
        }
    }
    public bool HasSelection => SelectedRow != null;
    public bool NoSelection => SelectedRow == null;
    public string ModsOnText => $"{_allMods.Count(m => m.Enabled)} mods on";
    public string ModsTitle => $"{_allMods.Count} mods";
    public string ModsSubtitle => $"· {_allMods.Count(m => m.Enabled)} on · {Format.Size(_totalBytes)}";
    long _totalBytes;

    readonly string? _gameArg;
    readonly LauncherSettings _settings = LauncherSettings.Load();
    GameInstall? _game;
    string _status = "";
    bool _gameRunning;
    bool _busy;
    List<PakMod> _allMods = [];
    /// <summary>Every row, folded or not, in display order.</summary>
    List<ModRowItem> _rows = [];

    /// <summary>The rows shown: those not under a folded header or group.</summary>
    public ObservableCollection<ModRowItem> PakMods { get; } = [];
    public ObservableCollection<Ue4ssItem> Ue4ss { get; } = [];

    public bool Busy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) foreach (var r in _rows) r.RaiseBusy(); }
    }

    public string GameText => _game == null ? "Assetto Corsa Rally not found (start with --game <folder>)" : _game.Root;
    public string BuildText => _game?.BuildId is { } b ? $"build {b}" : "";
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool GameRunning
    {
        get => _gameRunning;
        set
        {
            var wasRunning = _gameRunning;
            if (!Set(ref _gameRunning, value)) return;
            Raise(nameof(RunningText));
            if (wasRunning && !value) OnGameClosed();
        }
    }

    /// <summary>ACR just closed: Steam may have updated it, so re-read the build; mappings follow if they no longer fit.</summary>
    void OnGameClosed()
    {
        if (GameLocator.Find(_gameArg) is { } g && g.BuildId != _game?.BuildId)
        {
            _game = g;
            Raise(nameof(GameText)); Raise(nameof(BuildText));
        }
        _ = Content.OnGameClosedAsync();
        Events.ReloadSave(); // new results / medals from the session that just ended
        Setups.ReloadSave(); // setups saved in that session
        if (_quickPending)
        {
            _quickPending = false;
            if (AcrLauncher.Core.QuickLaunch.RequestPending)
            {
                AcrLauncher.Core.QuickLaunch.CancelRequest(); // never read: don't let a later normal start use it
                Status = "Quick launch: the game never read the request (is UE4SS loading its mods?). Request dropped.";
            }
            else if (AcrLauncher.Core.QuickLaunch.ReadLog() is { Length: > 0 } log)
                Status = "Quick launch, last step: " + log[^1];
        }
    }
    bool _quickPending;
    public string RunningText => GameRunning ? "Game running — mod changes locked" : "Game not running";
    public string PakSummary => $"{_allMods.Count(m => m.Enabled)} on / {_allMods.Count} pak mods";

    public ContentViewModel Content { get; }
    public EventsViewModel Events { get; }
    public VideoViewModel Video { get; }
    public SetupsViewModel Setups { get; }

    public MainViewModel(string? gameArg = null)
    {
        _gameArg = gameArg;
        // Put the bundled acr-mappings.exe next to the launcher on first start (no-op afterwards).
        _ = Task.Run(AcrLauncher.Content.BundledTools.EnsurePlaced);
        Content = new ContentViewModel(() => _game, _settings);
        Content.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ContentViewModel.CarsOn)) { Raise(nameof(IsLibCars)); Raise(nameof(IsLibStages)); }
        };
        Content.Loaded += () => SelectedRow?.RaiseContent();
        Events = new EventsViewModel(Content, Go);
        Video = new VideoViewModel(() => GameRunning);
        Setups = new SetupsViewModel(Content, () => GameRunning, _settings);
        Filters.Add(new FilterPill(this, null, "All"));
        foreach (var c in Enum.GetValues<ModCategory>()) Filters.Add(new FilterPill(this, c, c.ToString()));
        Refresh();
        _ = Content.LoadAsync();
        DispatcherTimer.Run(() => { GameRunning = GameProcess.IsRunning(); return true; }, TimeSpan.FromSeconds(2));
    }

    public void Refresh()
    {
        _game = GameLocator.Find(_gameArg);
        Raise(nameof(GameText)); Raise(nameof(BuildText));
        _rows = []; PakMods.Clear(); Ue4ss.Clear(); _allMods = [];
        if (_game == null) { Status = "Game not found."; return; }

        _allMods = ModScanner.ScanAll(_game);
        var overrides = _settings.Categories;
        var top = ModTree.Build(_allMods).Select(n => (node: n, cat: ModCategories.Of(n, overrides))).ToList();
        foreach (var cat in Enum.GetValues<ModCategory>())
        {
            var inCat = top.Where(t => t.cat == cat).Select(t => t.node).ToList();
            if (inCat.Count == 0) continue;
            _rows.Add(WithFold(ModRowItem.Header(this, cat, inCat), defaultExpanded: true));
            foreach (var n in inCat) AddNode(n, 0, null, cat);
        }
        _totalBytes = top.Sum(t => t.node.SizeBytes);
        foreach (var f in Filters)
            f.Count = _rows.Count(r => r.IsNode && !r.IsGroup && (f.Category == null || r.ShownCategory == f.Category)).ToString();
        var keepSel = SelectedRow?.Node?.Path;
        Rebuild();
        SelectedRow = _rows.FirstOrDefault(r => r.IsNode && r.Node!.Path == keepSel);

        foreach (var m in Ue4ssMods.List(_game)) Ue4ss.Add(new Ue4ssItem(this, m));
        GameRunning = GameProcess.IsRunning();
        Raise(nameof(PakSummary)); Raise(nameof(ModsOnText)); Raise(nameof(ModsTitle)); Raise(nameof(ModsSubtitle));
        Status = $"Loaded {_allMods.Count} pak mods, {Ue4ss.Count} UE4SS mods.";

        void AddNode(ModNode node, int depth, string? parent, ModCategory cat)
        {
            var own = depth == 0 ? cat : ModCategories.Of(node, overrides);
            _rows.Add(WithFold(ModRowItem.ForNode(this, node, depth, parent, own), defaultExpanded: false));
            foreach (var c in node.Children) AddNode(c, depth + 1, node.Name, cat);
        }
    }

    ModRowItem WithFold(ModRowItem row, bool defaultExpanded)
    {
        row.Expanded = !row.CanFold || (_settings.Expanded.TryGetValue(row.FoldKey, out var e) ? e : defaultExpanded);
        return row;
    }

    /// <summary>Recomputes the visible rows from the fold state.</summary>
    void Rebuild()
    {
        var sel = SelectedRow;
        RebuildRows();
        // Clearing the list drops the ListBox selection; keep the inspector on the same row when it is still shown.
        if (sel != null && PakMods.Contains(sel)) SelectedRow = sel;
    }

    void RebuildRows()
    {
        PakMods.Clear();
        var search = ModSearch.Trim();
        if (search.Length > 0)
        {
            // Searching: every matching mod or folder, with its category header, folds ignored.
            foreach (var g in _rows.Where(r => r.IsNode && r.Name.Contains(search, StringComparison.OrdinalIgnoreCase)
                                               && (CategoryFilter == null || r.ShownCategory == CategoryFilter))
                         .GroupBy(r => r.ShownCategory))
            {
                if (_rows.FirstOrDefault(r => r.IsHeader && r.HeaderCategory == g.Key) is { } h) PakMods.Add(h);
                foreach (var r in g) PakMods.Add(r);
            }
            return;
        }
        // Rows deeper than a folded row are hidden until the next row at its level or above (headers are level -1).
        var hideDeeperThan = int.MaxValue;
        var inFilter = true;
        foreach (var r in _rows)
        {
            if (r.IsHeader) { hideDeeperThan = int.MaxValue; inFilter = CategoryFilter == null || r.HeaderCategory == CategoryFilter; }
            if (!inFilter) continue;
            var level = r.IsHeader ? -1 : r.Depth;
            if (level > hideDeeperThan) continue;
            hideDeeperThan = r.CanFold && !r.Expanded ? level : int.MaxValue;
            PakMods.Add(r);
        }
    }

    internal void ToggleFold(ModRowItem row)
    {
        if (!row.CanFold) return;
        row.Expanded = !row.Expanded;
        _settings.Expanded[row.FoldKey] = row.Expanded;
        SaveSettings();
        Rebuild();
    }

    internal void SetCategory(string path, ModCategory cat)
    {
        _settings.Categories[path] = cat;
        SaveSettings();
        // Called from the ComboBox binding; rebuild the list after the binding has finished.
        Dispatcher.UIThread.Post(() =>
        {
            Refresh();
            Status = $"{path} → {ModRowItem.CategoryTitle(cat)} (your choice, saved)";
        });
    }

    void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) { Status = "Could not save settings: " + ex.Message; }
    }

    internal async Task ToggleAsync(ModRowItem row, bool enable)
    {
        if (_game == null || row.Node == null) return;
        var game = _game;
        var mods = row.Node.AllMods.ToList();
        var what = row.IsGroup ? $"group {row.Name} ({mods.Count} mods)" : row.Name;
        Busy = true;
        Status = $"{(enable ? "Enabling" : "Disabling")} {what}…";
        try
        {
            await Content.ReleaseFilesAsync(); // the content reader keeps containers open
            await Task.Run(() => ModStore.SetEnabled(game, mods, enable));
            Status = $"{(enable ? "Enabled" : "Disabled")} {what}.";
        }
        catch (ModOperationException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = "Error: " + ex.Message; }
        finally { Busy = false; }
        var keep = Status;
        Refresh(); // re-read folders so every row (and its group) matches the disk
        Status = keep;
        _ = Content.LoadAsync(); // files moved: reopen them at their new place
    }

    internal bool SetUe4ss(string name, bool enable)
    {
        if (_game == null) return false;
        try
        {
            Ue4ssMods.SetEnabled(_game, name, enable);
            Status = $"UE4SS {name}: {(enable ? "on" : "off")}" + (GameRunning ? " (applies at next game start)" : "");
            return true;
        }
        catch (Exception ex) { Status = "Error: " + ex.Message; return false; }
    }

    /// <summary>Quick launch option: going back to the main menu from the stage closes the game.</summary>
    public bool QuickQuitOnExit
    {
        get => _settings.QuickLaunchQuitOnExit;
        set { _settings.QuickLaunchQuitOnExit = value; try { _settings.Save(); } catch { } Raise(); }
    }

    /// <summary>Starts the game straight into a Single Stage with the Home car and stage (UE4SS mod AcrQuickLaunch).</summary>
    public void QuickStart()
    {
        if (GameRunning) { Status = "The game is already running."; return; }
        if (_game == null) return;
        if (Content.HomeCar is not { } car || Content.HomeStage is not { } stage) { Status = "Pick a car and a stage first."; return; }
        if (!car.Source.Enabled || !stage.Source.Enabled) { Status = "The car or stage comes from a mod that is switched off."; return; }
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            AcrLauncher.Core.QuickLaunch.WriteRequest(car.Row, stage.Row, quitOnExit: QuickQuitOnExit);
            GameProcess.LaunchViaSteam();
            _quickPending = true;
            Status = $"Starting the game: from the main menu it goes straight to {stage.Title} with the {car.Title} " +
                     "(Single Stage; weather and options as in your last one)" + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { Status = "Quick launch: " + ex.Message; }
    }

    public void Launch()
    {
        if (GameRunning) { Status = "The game is already running."; return; }
        GameProcess.LaunchViaSteam();
        Status = "Starting Assetto Corsa Rally through Steam…";
    }

    public void OpenModsFolder()
    {
        if (_game == null) return;
        System.IO.Directory.CreateDirectory(_game.ModsDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_game.ModsDir) { UseShellExecute = true });
    }
}

static class Format
{
    public static string Size(long b) => b switch
    {
        >= 1L << 30 => $"{b / (double)(1L << 30):0.00} GB",
        >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
        >= 1L << 10 => $"{b / 1024.0:0} KB",
        _ => $"{b} B",
    };
}
