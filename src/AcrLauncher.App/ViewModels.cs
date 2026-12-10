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
                return $"{L.N(HeaderNodes.Count, "{0} entry", "{0} entries")} · {L.F("{0} of {1} mods on", mods.Count(m => m.Enabled), mods.Count)}";
            }
            if (IsGroup)
                return L.F("Group · {0} of {1} mods on · switches all of them", Node!.AllMods.Count(m => m.Enabled), Node.AllMods.Count());
            return (IsChild ? L.F("Part of {0} · {1} · ", _groupName, NodeCategory) : "") + Node!.Mod!.Set.BaseName;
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
    public string ToggleText => L.T(Node?.Enabled == true ? (IsGroup ? "Turn all off" : "Turn off") : (IsGroup ? "Turn all on" : "Turn on"));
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

    public static string PillLabel(ModCategory c) => c switch
    {
        ModCategory.Car => L.T("Car"),
        ModCategory.Stage => L.T("Stage"),
        ModCategory.Codriver => L.T("Co-driver"),
        _ => L.T("Misc"),
    };

    public static string CategoryTitle(ModCategory c) => c switch
    {
        ModCategory.Car => L.T("Cars"),
        ModCategory.Stage => L.T("Stages"),
        ModCategory.Codriver => L.T("Co-drivers"),
        _ => L.T("Misc"),
    };
}

public sealed class Ue4ssItem(MainViewModel owner, Ue4ssMod mod) : Observable
{
    public Ue4ssMod Mod => mod;
    /// <summary>The mod's remappable keys (its keys.txt), or null.</summary>
    public ModKeys? Keys { get; } = Try(() => ModKeys.Load(mod.Directory, mod.Name));
    public bool HasKeys => Keys != null;
    static ModKeys? Try(Func<ModKeys?> f) { try { return f(); } catch { return null; } }
    bool _enabled = mod.Enabled;
    public string Name => mod.Name;
    public string Note => (mod.InModsTxt ? "" : L.T("not in mods.txt") + " ") + (mod.HasEnabledTxt ? "(enabled.txt)" : "");
    public bool Enabled
    {
        get => _enabled;
        set
        {
            if (value == _enabled) return;
            if (owner.SetUe4ss(mod.Name, value)) _enabled = value;
            Raise();
            owner.Ue4ssKeys?.Check(); // another mod on or off: its keys count, or not, in the clash check
        }
    }

    /// <summary>The launcher's folder for it ("Debug/Probes"; "" = none).</summary>
    public string Folder => mod.Folder;
    /// <summary>Folder depth, for the indent under its folder header.</summary>
    public int Depth => mod.Folder.Length == 0 ? 0 : mod.Folder.Split('/').Length;
    public Avalonia.Thickness Indent => new(Depth * 22, 0, 0, 0);

    /// <summary>A probe ACR Launcher Prototype ships: what it does (null for other mods, and outside the prototype).</summary>
    public BundledProbe? Probe { get; } = Flavor.IsPrototype ? ProbeMods.Find(mod.Name) : null;
    public bool IsProbe => Probe != null;
    public string ProbeSummary => Probe?.Summary ?? "";
    public string ProbeDescription => Probe?.Description ?? "";
    /// <summary>The installed script differs from the one the prototype ships.</summary>
    public bool ProbeDiffers { get; private set; } = Flavor.IsPrototype && ProbeMods.Find(mod.Name) != null && owner.ProbeState(mod.Name) == ProbeMods.State.Differs;
    public System.Windows.Input.ICommand UpdateProbe => new Command(() =>
    {
        if (owner.UpdateProbe(mod.Name)) { ProbeDiffers = false; Raise(nameof(ProbeDiffers)); }
    });
}

/// <summary>A folder header in the UE4SS list (launcher-only: UE4SS loads every mod from Mods\); folds like the pak groups.</summary>
public sealed class Ue4ssFolderRow(MainViewModel owner, string path, int depth, int mods, int on) : Observable
{
    public string Path => path;
    public string Name => path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
    public Avalonia.Thickness Indent => new(depth * 22, 0, 0, 0);
    public string Detail => L.F("{0} mods, {1} on", mods, on);
    public bool Expanded => owner.Ue4ssFolderExpanded(path);
    public string FoldGlyph => Expanded ? "▾" : "▸";
    public ICommand Fold => new Command(() => owner.ToggleUe4ssFolder(path));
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
            foreach (var p in new[] { nameof(IsHome), nameof(IsEvents), nameof(IsRally), nameof(IsPacenotes), nameof(IsDevices), nameof(IsSetups), nameof(IsLibrary), nameof(IsMods), nameof(IsUe4ss), nameof(IsLiveries), nameof(IsModsManager), nameof(PakTabOn), nameof(Ue4ssTabOn), nameof(LiveriesTabOn), nameof(IsSettings), nameof(NotHome), nameof(IsLibCars), nameof(IsLibStages), nameof(IsTuner) })
                Raise(p);
            if (Devices != null) Devices.Active = value == "devices";
            if (Pacenotes != null) Pacenotes.Voice.PageActive = value == "pacenotes";
        }
    } = "home";
    public bool IsHome => Page == "home";
    public bool NotHome => !IsHome;
    public bool IsLibrary => Page == "library";
    public bool IsLibCars => IsLibrary && Content.ShowCars;
    public bool IsLibStages => IsLibrary && !Content.ShowCars;
    public bool IsEvents => Page == "events";
    public bool IsRally => Page == "rally";
    public bool IsPacenotes => Page == "pacenotes";
    public bool IsDevices => Page == "devices";
    public bool IsSetups => Page == "setups";
    public bool IsMods => Page == "mods";
    public bool IsUe4ss => Page == "ue4ss";
    public bool IsLiveries => Page == "liveries";
    /// <summary>Mods manager: pak mods, UE4SS mods and your liveries, a tab each.</summary>
    public bool IsModsManager => IsMods || IsUe4ss || IsLiveries;
    public bool PakTabOn { get => IsMods; set { if (value) Go("mods"); else Raise(); } }
    public bool Ue4ssTabOn { get => IsUe4ss; set { if (value) Go("ue4ss"); else Raise(); } }
    public bool LiveriesTabOn { get => IsLiveries; set { if (value) Go("liveries"); else Raise(); } }
    public bool IsSettings => Page == "settings";
    /// <summary>Car Tuner (ACR Launcher Prototype only).</summary>
    public bool IsTuner => Page == "tuner";
    /// <summary>ACR Launcher Prototype: the launcher plus test versions of future features (title bar chip, Car Tuner,
    /// bundled UE4SS probes).</summary>
    public bool IsPrototype => Flavor.IsPrototype;
    /// <summary>The Car Tuner page's view (null outside the prototype).</summary>
    public object? TunerView { get; private set; }
#if PROTOTYPE
    Prototype.TunerPage? _tuner;
#endif

    public void Go(string page)
    {
        switch (page)
        {
            case "cars": Content.SetKind(true); Page = "library"; break;
            case "stages": Content.SetKind(false); Page = "library"; break;
            case "events": Events.ReloadSave(); Page = page; break; // a session may have added medals
            case "setups": Setups.ReloadSave(); Page = page; break;
            case "liveries": Liveries.Reload(); Page = page; break;
            case "rally" or "pacenotes" or "devices" when !ShowExperimental: Page = "home"; break;
#if PROTOTYPE
            case "tuner": _tuner?.Shown(); Page = page; break;
#else
            case "tuner": Page = "home"; break;
#endif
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
    public string ModsOnText => L.F("{0} mods on", _allMods.Count(m => m.Enabled));
    public string ModsTitle => L.F("{0} mods", _allMods.Count);
    public string ModsSubtitle => "· " + L.F("{0} on", _allMods.Count(m => m.Enabled)) + $" · {Format.Size(_totalBytes)}";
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

    /// <summary>The UE4SS mod clicked in the list; one with a keys.txt opens the Keys panel beside it.</summary>
    public Ue4ssItem? SelectedUe4ss
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            Raise();
            Ue4ssKeys = value?.Keys is { } k
                ? new Ue4ssKeysViewModel(k, () => Ue4ss.Where(u => u != value && u.Enabled && u.Keys != null).Select(u => u.Keys!), RestartCombo)
                : null;
            Raise(nameof(Ue4ssKeys));
            Raise(nameof(HasUe4ssKeys));
        }
    }
    public Ue4ssKeysViewModel? Ue4ssKeys { get; private set; }
    public bool HasUe4ssKeys => Ue4ssKeys != null;
    public bool HasUe4ssSelection => SelectedUe4ss != null;

    /// <summary>The UE4SS list as shown: folder headers (<see cref="Ue4ssFolderRow"/>) and the mods under the open ones.</summary>
    public ObservableCollection<object> Ue4ssRows { get; } = [];

    /// <summary>The row clicked: a mod opens its panel; a folder header just folds or unfolds.</summary>
    public object? SelectedUe4ssRow
    {
        get => SelectedUe4ss;
        set
        {
            if (value is Ue4ssFolderRow f) { ToggleUe4ssFolder(f.Path); return; }
            SelectedUe4ss = value as Ue4ssItem;
            Ue4ssFolderText = SelectedUe4ss?.Folder ?? "";
            Raise();
            Raise(nameof(HasUe4ssSelection));
        }
    }

    /// <summary>The folder box of the selected mod (typed, or picked from the folders in use).</summary>
    public string Ue4ssFolderText { get; set { field = value; Raise(); } } = "";
    public IReadOnlyList<string> Ue4ssFolders =>
        Ue4ss.Select(u => u.Folder).Where(f => f.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToList();
    public ICommand ApplyUe4ssFolder => new Command(() =>
    {
        if (_game == null || SelectedUe4ss is not { } sel) return;
        try
        {
            Ue4ssMods.SetFolder(_game, sel.Name, Ue4ssFolderText);
            var folder = Ue4ssMods.CleanFolder(Ue4ssFolderText);
            if (folder.Length > 0) _settings.Expanded["ue4ss:" + folder] = true;
            ReloadUe4ss(sel.Name);
            Status = folder.Length > 0 ? L.F("{0} is in the folder {1}.", sel.Name, folder) : L.F("{0} is in no folder.", sel.Name);
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
    });

    internal ProbeMods.State ProbeState(string name) => _game == null ? ProbeMods.State.NotBundled : ProbeMods.StateOf(_game, name);

    /// <summary>Copies the prototype's copy of a probe's script over the installed one (its own files stay).</summary>
    internal bool UpdateProbe(string name)
    {
        if (_game == null) return false;
        if (GameRunning) { Status = L.T("Close the game first."); return false; }
        try { ProbeMods.Install(_game, name); Status = L.F("{0} updated to the copy in the launcher.", name); return true; }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); return false; }
    }

    internal bool Ue4ssFolderExpanded(string path) => !_settings.Expanded.TryGetValue("ue4ss:" + path, out var open) || open;

    internal void ToggleUe4ssFolder(string path)
    {
        _settings.Expanded["ue4ss:" + path] = !Ue4ssFolderExpanded(path);
        try { _settings.Save(); } catch { }
        RebuildUe4ssRows();
    }

    /// <summary>Reads the UE4SS mods again (after a folder change) and keeps the selection.</summary>
    void ReloadUe4ss(string? select)
    {
        if (_game == null) return;
        Ue4ss.Clear();
        foreach (var m in Ue4ssMods.List(_game)) Ue4ss.Add(new Ue4ssItem(this, m));
        RebuildUe4ssRows();
        SelectedUe4ssRow = Ue4ss.FirstOrDefault(u => u.Name == select);
        Raise(nameof(Ue4ssFolders));
    }

    /// <summary>Folders first (sub-folders before their mods, all by name), then the mods in no folder; a folded folder hides
    /// what's under it.</summary>
    void RebuildUe4ssRows()
    {
        var keep = SelectedUe4ss;
        Ue4ssRows.Clear();
        var folders = Ue4ss.Select(u => u.Folder).Where(f => f.Length > 0)
            .SelectMany(f => { var s = f.Split('/'); return Enumerable.Range(1, s.Length).Select(n => string.Join("/", s[..n])); })
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        void Add(string parent, int depth)
        {
            var subs = folders.Where(f => parent.Length == 0 ? !f.Contains('/') : f.StartsWith(parent + "/", StringComparison.OrdinalIgnoreCase) && f.Count(c => c == '/') == depth)
                .Order(StringComparer.OrdinalIgnoreCase);
            foreach (var f in subs)
            {
                var inside = Ue4ss.Where(u => u.Folder.Equals(f, StringComparison.OrdinalIgnoreCase) || u.Folder.StartsWith(f + "/", StringComparison.OrdinalIgnoreCase)).ToList();
                Ue4ssRows.Add(new Ue4ssFolderRow(this, f, depth, inside.Count, inside.Count(u => u.Enabled)));
                if (Ue4ssFolderExpanded(f)) Add(f, depth + 1);
            }
            foreach (var u in Ue4ss.Where(u => u.Folder.Equals(parent, StringComparison.OrdinalIgnoreCase)).OrderBy(u => u.Name, StringComparer.OrdinalIgnoreCase))
                Ue4ssRows.Add(u);
        }
        Add("", 0);
        SelectedUe4ssRow = keep != null && Ue4ssRows.Contains(keep) ? keep : null;
    }

    /// <summary>The quick launch restart key, when one is set and the mod that reads it is on.</summary>
    KeyCombo? RestartCombo() =>
        Ue4ss.Any(u => u.Enabled && u.Name.Equals("AcrQuickLaunch", StringComparison.OrdinalIgnoreCase))
            ? Core.Ue4ssKeys.RestartCombo(_settings.RestartKey, _settings.RestartCtrl, _settings.RestartShift, _settings.RestartAlt)
            : null;

    public bool Busy
    {
        get => _busy;
        private set { if (Set(ref _busy, value)) foreach (var r in _rows) r.RaiseBusy(); }
    }

    // --- language: saved now, used from the next start (every text is read once, at start) ---
    public IReadOnlyList<string> LanguageNames { get; } = L.Languages.Select(l => l.Name).ToList();
    public int LanguageIndex
    {
        get => Math.Max(0, L.Languages.ToList().FindIndex(l => l.Code == (_settings.Language ?? L.Language)));
        set
        {
            if (value < 0 || value >= L.Languages.Count) return;
            var code = L.Languages[value].Code;
            _settings.Language = code == "en" ? null : code;
            try { _settings.Save(); } catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); }
            Raise(); Raise(nameof(LanguageRestartNeeded));
        }
    }
    /// <summary>The picked language differs from the one this run shows.</summary>
    public bool LanguageRestartNeeded => L.Resolve(_settings.Language) != L.Language; // ACR Table Merger may save one the launcher lacks

    /// <summary>Starts the launcher again (same arguments, but no one-off --lang) and closes this one.</summary>
    public void RestartLauncher()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        var li = args.IndexOf("--lang");
        if (li >= 0) args.RemoveRange(li, Math.Min(2, args.Count - li));
        if (Environment.ProcessPath is not { } exe) return;
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
    }

    public string GameText => _game == null ? L.T("Assetto Corsa Rally not found (start with --game <folder>)") : _game.Root;
    /// <summary>The launcher's own version (Directory.Build.props), e.g. "v0.0.5".</summary>
    public string VersionText { get; } = "v" + (typeof(MainViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?");
    public string BuildText => _game?.BuildId is { } b ? L.F("build {0}", b) : "";
    public string Status { get => _status; set => Set(ref _status, value); }
    public bool GameRunning
    {
        get => _gameRunning;
        set
        {
            var wasRunning = _gameRunning;
            if (!Set(ref _gameRunning, value)) return;
            if (value) _startedAt = DateTime.MinValue; // it showed up: a later start is a new one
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
        Home.ReloadSave();   // new stage times
        Home.ReloadDefaults(); // option defaults the mod read in game
        _ = Tables.CheckAsync(_allMods); // an update while it ran makes the mods' table copies stale
        _ = Fixes.CheckAsync(_allMods);  // and mods made for the old version need their fixes
        if (_quickPending)
        {
            _quickPending = false;
            if (AcrLauncher.Core.QuickLaunch.RequestPending)
            {
                AcrLauncher.Core.QuickLaunch.CancelRequest(); // never read: don't let a later normal start use it
                Status = L.T("Quick launch: the game never read the request (is UE4SS loading its mods?). Request dropped.");
            }
            else if (AcrLauncher.Core.QuickLaunch.ReadLog() is { Length: > 0 } log)
                Status = L.F("Quick launch, last step: {0}", log[^1]);
        }
    }
    bool _quickPending;
    // Steam takes a few seconds to start the game, and GameRunning only polls every 2 s: a second click in that gap
    // would start the game (and write a request) twice. Clicks are ignored until the game shows up, or 60 s pass.
    DateTime _startedAt = DateTime.MinValue;
    bool Starting => !GameRunning && DateTime.UtcNow - _startedAt < TimeSpan.FromSeconds(60);
    public string RunningText => GameRunning ? L.T("Game running — mod changes locked") : L.T("Game not running");
    public string PakSummary => L.F("{0} on / {1} pak mods", _allMods.Count(m => m.Enabled), _allMods.Count);

    public ContentViewModel Content { get; }
    public HomeViewModel Home { get; }
    public EventsViewModel Events { get; }
    public RallyViewModel Rally { get; }
    public PacenotesViewModel Pacenotes { get; }
    public DevicesViewModel Devices { get; }
    readonly RestartWatcher _restartWatcher;
    public VideoViewModel Video { get; }
    public SetupsViewModel Setups { get; }
    public TablesViewModel Tables { get; }
    public ModFixesViewModel Fixes { get; }
    public InstallViewModel Install { get; }
    public ProfilesViewModel Profiles { get; }
    public LiveriesViewModel Liveries { get; }
    public UpdateViewModel Update { get; }

    // --- beta ---

    /// <summary>A pre-release build ("0.1.0-beta.1"): the title bar says BETA.</summary>
    public bool IsBeta { get; } = UpdateCheck.IsPrerelease(UpdateCheck.Current);

    /// <summary>The pages not yet tried in the game (Rally, Pacenotes, Devices): shown unless switched off in Settings.</summary>
    public bool ShowExperimental
    {
        get => _settings.ShowExperimental;
        set
        {
            _settings.ShowExperimental = value;
            SaveSettings();
            Raise();
            if (!value && Page is "rally" or "pacenotes" or "devices") Page = "home";
        }
    }

    /// <summary>Keep pak mods sorted into Cars / Stages / Co-drivers / Misc folders in ~mods.</summary>
    public bool SortModsIntoFolders
    {
        get => _settings.SortModsIntoFolders;
        set { _settings.SortModsIntoFolders = value; SaveSettings(); Raise(); if (value) _ = OrganizeAsync(); }
    }

    public ICommand ReportProblemCommand => new Command(() => _ = ReportProblemAsync());
    public ICommand OpenRepoCommand => new Command(() => Shell.Open(UpdateCheck.RepoPage));
    public ICommand OpenDiscussionsCommand => new Command(() => Shell.Open(UpdateCheck.DiscussionsPage));
    public ICommand OpenReportsFolderCommand => new Command(() => { System.IO.Directory.CreateDirectory(ProblemReport.Dir); Shell.Open(ProblemReport.Dir); });

    /// <summary>The report zip (logs, mod lists, versions; user name taken out), shown in Explorer, and GitHub's new-issue page opened.</summary>
    async Task ReportProblemAsync()
    {
        Status = L.T("Making the report…");
        try
        {
            var game = _game;
            var zip = await Task.Run(() => ProblemReport.Make(game, _settings));
            Shell.Reveal(zip);
            Shell.Open(UpdateCheck.NewIssuePage);
            Status = L.F("Report made: {0}. Attach it to the issue page that opened in your browser.", Path.GetFileName(zip));
        }
        catch (Exception ex) { Status = L.F("The report couldn't be made: {0}", ex.Message); }
    }

    // --- sorting ~mods ---

    /// <summary>Moves that failed this session (a file in use…): not tried again until the launcher starts again.</summary>
    readonly HashSet<string> _sortFailed = new(StringComparer.OrdinalIgnoreCase);
    bool _sorting;

    List<ModOrganizer.Move> SortPlan()
    {
        if (!_settings.SortModsIntoFolders || _game == null || _sorting || ModsBusy || GameProcess.IsRunning()) return [];
        try { return ModOrganizer.Plan(ModScanner.ScanAll(_game), _settings.Categories).Where(m => !_sortFailed.Contains(m.From)).ToList(); }
        catch { return []; }
    }

    /// <summary>Sorts ~mods now (the content reader must hold no file); true when something moved.</summary>
    bool SortNow(List<ModOrganizer.Move> moves)
    {
        if (moves.Count == 0 || _game == null) return false;
        _sorting = true;
        try
        {
            var (done, skipped) = ModOrganizer.Apply(_game, moves);
            foreach (var m in moves.Where(m => !done.Contains(m))) _sortFailed.Add(m.From);
            if (done.Count > 0)
            {
                ModOrganizer.Remap(_settings, done);
                SaveSettings();
                try { ModOrganizer.RemapRecords(done); } catch { }
            }
            Status = L.N(done.Count, "{0} mod sorted into its category folder.", "{0} mods sorted into their category folders.") +
                     (skipped.Count > 0 ? " " + L.F("Left where they are: {0}", string.Join("; ", skipped)) : "");
            return done.Count > 0;
        }
        finally { _sorting = false; }
    }

    /// <summary>Sorts ~mods if anything is out of place: the content reader lets go of the files first, then reloads.</summary>
    async Task OrganizeAsync()
    {
        if (SortPlan() is not { Count: > 0 }) return;
        await Content.ReleaseFilesAsync();
        var moves = SortPlan(); // read again: it may have changed meanwhile
        if (SortNow(moves)) { var keep = Status; Refresh(); Status = keep; }
        _ = Content.LoadAsync();
    }

    /// <summary>Car titles for livery folders: the game's name of the car whose row is the folder's name.</summary>
    string? CarTitle(string folder) =>
        Content.AllCars.FirstOrDefault(c => c.Source.IsStock && c.Row.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Title
        ?? Content.AllCars.FirstOrDefault(c => c.Row.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Title;

    void AfterInstall(InstallResult r)
    {
        var text = r.Installed.Count > 0 ? L.F("Installed: {0}.", string.Join(", ", r.Installed)) : "";
        if (r.Problems.Count > 0) text += (text.Length > 0 ? " " : "") + L.F("Not installed: {0}", string.Join("; ", r.Problems));
        if (r.LiveriesChanged) Liveries.Reload();
        if (r.PaksChanged || r.Ue4ssChanged)
        {
            Refresh();
            _ = OrganizeAsync();
            _ = Content.LoadAsync();
        }
        Status = text;
    }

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
        Home = new HomeViewModel(Content, _settings);
        Events = new EventsViewModel(Content, Go, QuickStartEvent, Home.OpenEventBoard, () => Home.Open("assists"));
        Rally = new RallyViewModel(Content, _settings, QuickStartMode)
        {
            InstallMod = () => _game != null && !GameRunning && Ue4ssMods.Installed(_game) ? AcrLauncher.Core.QuickLaunch.InstallMod(_game) : "",
        };
        Pacenotes = new PacenotesViewModel(Content, () => _game, () => GameRunning, _settings);
        Devices = new DevicesViewModel(_settings, () => GameRunning)
        {
            InstallMod = () => _game != null && !GameRunning && Ue4ssMods.Installed(_game) ? AcrLauncher.Core.QuickLaunch.InstallMod(_game) : "",
        };
        _restartWatcher = new RestartWatcher(_settings, () => GameRunning);
        Devices.RestartButtonChanged += _restartWatcher.Changed;
        Video = new VideoViewModel(() => GameRunning, _settings);
        Setups = new SetupsViewModel(Content, () => GameRunning, _settings);
        Tables = new TablesViewModel(() => _game, () => GameRunning, Content, _settings, () => { Refresh(); _ = Content.LoadAsync(); });
        Fixes = new ModFixesViewModel(() => _game, () => GameRunning, Content, _settings, () => { Refresh(); _ = Content.LoadAsync(); });
        // the content reload after new mappings were made: a check waiting for them can run now
        Content.Loaded += () => _ = Fixes.CheckAsync(_allMods);
        Fixes.PropertyChanged += OnModsJob;
        Tables.PropertyChanged += OnModsJob;
        Pacenotes.PropertyChanged += OnModsJob;
        Install = new InstallViewModel(() => _game, () => GameRunning, () => ModsBusy, _settings, Content.ReleaseFilesAsync,
            () => _allMods, CarTitle, AfterInstall);
        Profiles = new ProfilesViewModel(() => _game, () => GameRunning, () => ModsBusy, _settings, Content.ReleaseFilesAsync,
            () => _allMods, () => _game == null ? [] : Ue4ssMods.List(_game), s => { var keep = s; Refresh(); _ = Content.LoadAsync(); Status = keep; });
        Liveries = new LiveriesViewModel(() => GameRunning, CarTitle, s => Status = s);
        Update = new UpdateViewModel(_settings);
        Filters.Add(new FilterPill(this, null, L.T("All")));
        foreach (var c in Enum.GetValues<ModCategory>()) Filters.Add(new FilterPill(this, c, ModRowItem.PillLabel(c)));
        // ~mods sorted before anything opens its files
        StartupLog.Mark("pages set up");
        _game = StartupLog.Time("game found", () => GameLocator.Find(_gameArg));
        StartupLog.Time("mods sorted into folders", () => SortNow(SortPlan()));
        StartupLog.Time("mod list", () => { Refresh(); return 0; });
        _ = Content.LoadAsync();
#if PROTOTYPE
        // the prototype's probes: the ones the game doesn't have yet go in, switched off, under Debug/Probes
        try
        {
            if (_game != null && !GameProcess.IsRunning() && ProbeMods.InstallMissing(_game) is { Count: > 0 } added)
            {
                Status = L.F("Probes installed (off): {0}", string.Join(", ", added));
                ReloadUe4ss(null);
            }
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        _tuner = new Prototype.TunerPage(() => _game, () => _allMods, _settings, Content);
        TunerView = _tuner.View;
#endif
        // the prototype doesn't look for launcher updates: an update would install the standard launcher
        if (_settings.CheckForUpdates && !Flavor.IsPrototype) _ = Update.CheckAsync(byHand: false);
        DispatcherTimer.Run(() => { GameRunning = GameProcess.IsRunning(); return true; }, TimeSpan.FromSeconds(2));
    }

    public void Refresh()
    {
        _game = GameLocator.Find(_gameArg);
        Raise(nameof(GameText)); Raise(nameof(BuildText));
        // read before the list is cleared: clearing makes the list box set the selection to null
        var keepSel = SelectedRow?.Node?.Path;
        var keepUe4ss = SelectedUe4ss?.Name;
        _rows = []; PakMods.Clear(); Ue4ss.Clear(); Ue4ssRows.Clear(); _allMods = [];
        if (_game == null) { Status = L.T("Game not found."); return; }

        _allMods = ModScanner.ScanAll(_game);
        var overrides = _settings.Categories;
        // a sorted category folder ("Stages") isn't an entry of its own: its mods are
        var top = ModTree.Build(_allMods, ModOrganizer.IsCategoryFolder).Select(n => (node: n, cat: ModCategories.Of(n, overrides))).ToList();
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
        Rebuild();
        SelectedRow = _rows.FirstOrDefault(r => r.IsNode && r.Node!.Path == keepSel);

        ReloadUe4ss(keepUe4ss);
        GameRunning = GameProcess.IsRunning();
        Raise(nameof(PakSummary)); Raise(nameof(ModsOnText)); Raise(nameof(ModsTitle)); Raise(nameof(ModsSubtitle));
        Status = L.F("Loaded {0} pak mods, {1} UE4SS mods.", _allMods.Count, Ue4ss.Count);
        Profiles?.RaisePreview();
        _ = Tables.CheckAsync(_allMods);
        _ = Fixes.CheckAsync(_allMods);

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
        Dispatcher.UIThread.Post(async () =>
        {
            Refresh();
            var said = L.F("{0} → {1} (your choice, saved)", path, ModRowItem.CategoryTitle(cat));
            Status = said;
            await OrganizeAsync(); // into the new category's folder
            if (!Status.Contains(said)) Status = said + " " + Status;
        });
    }

    void SaveSettings()
    {
        try { _settings.Save(); }
        catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); }
    }

    /// <summary>A job writing into the mods folder runs (mod fixes, table merge, pacenotes): no start, no toggling.</summary>
    bool ModsBusy => Fixes?.Busy == true || Tables?.Busy == true || Pacenotes?.Busy == true;

    /// <summary>A start clicked while a job writes into the mods folder: it waits for the job and then goes by itself
    /// (the game must not load half-written mods). The mods banner says so, and its Stop starts the game at once.</summary>
    Action? _afterMods;
    bool WaitForMods(Action start)
    {
        if (!ModsBusy) return false;
        if (GameRunning) { Status = "The game is already running."; return true; }
        _afterMods = start;
        Fixes.LaunchWaiting = true;
        Status = L.T("The game starts as soon as the mods are updated.");
        return true;
    }

    void OnModsJob(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModFixesViewModel.Busy) || ModsBusy || _afterMods is not { } start) return;
        _afterMods = null;
        Fixes.LaunchWaiting = false;
        // after the job's own follow-up (mods rescanned); a job starting again re-queues it
        Dispatcher.UIThread.Post(start, DispatcherPriority.Background);
    }

    internal async Task ToggleAsync(ModRowItem row, bool enable)
    {
        if (_game == null || row.Node == null) return;
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); return; }
        var game = _game;
        var mods = row.Node.AllMods.ToList();
        var what = row.IsGroup ? L.F("group {0} ({1} mods)", row.Name, mods.Count) : row.Name;
        Busy = true;
        Status = L.F(enable ? "Enabling {0}…" : "Disabling {0}…", what);
        try
        {
            await Content.ReleaseFilesAsync(); // the content reader keeps containers open
            await Task.Run(() => ModStore.SetEnabled(game, mods, enable));
            Status = L.F(enable ? "Enabled {0}." : "Disabled {0}.", what);
        }
        catch (ModOperationException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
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
            Status = $"UE4SS {name}: {L.T(enable ? "on" : "off")}" + (GameRunning ? L.T(" (applies at next game start)") : "");
            return true;
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); return false; }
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
        if (WaitForMods(QuickStart)) return;
        if (GameRunning) { Status = "The game is already running."; return; }
        if (Starting) { Status = L.T("The game is starting…"); return; }
        if (_game == null) return;
        if (Content.HomeCar is not { } car || Content.HomeStage is not { } stage) { Status = L.T("Pick a car and a stage first."); return; }
        if (!car.Source.Enabled || !stage.Source.Enabled) { Status = L.T("The car or stage comes from a mod that is switched off."); return; }
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            var options = Home.QuickOptions();
            var livery = Home.QuickLivery();
            AcrLauncher.Core.QuickLaunch.WriteRequest(car.Row, stage.Row, quitOnExit: QuickQuitOnExit, options: options, livery: livery,
                asks: Home.DefaultAsks());
            GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            var what = L.T(options.Count == 0 ? "weather and options as in your last one" : "weather and options from Home");
            Status = L.F("Starting the game: from the main menu it goes straight to {0} with the {1} (Single Stage; {2})", stage.Title, car.Title, what)
                     + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; Status = "Quick launch: " + ex.Message; }
    }

    /// <summary>Starts the game straight into one of its events (the event brings its own car, stage and conditions).</summary>
    public void QuickStartEvent(AcrLauncher.Content.Challenge ch)
    {
        if (WaitForMods(() => QuickStartEvent(ch))) return;
        if (GameRunning) { Status = "The game is already running."; return; }
        if (Starting) { Status = L.T("The game is starting…"); return; }
        if (_game == null) return;
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            // The event brings its own car, stage, weather and race settings; only the driving aids are the player's.
            var aids = Home.QuickOptions().Where(o => o.Target == "DrivingAids").ToList();
            AcrLauncher.Core.QuickLaunch.WriteRequest(null, null, quitOnExit: QuickQuitOnExit, options: aids, eventId: ch.Row,
                asks: Home.DefaultAsks());
            GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            Status = L.F("Starting the game: from the main menu it starts the event {0}", ch.Name) +
                     (aids.Count > 0 ? L.F(" ({0} driving assist(s) from Home)", aids.Count) : "") + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; Status = "Quick launch: " + ex.Message; }
    }

    /// <summary>Starts the game straight into a time attack (stage given, Home's car) or a rally weekend (Home's car;
    /// the preset or your calendar), through the quick launch mod. Only Home's driving assists go with it.</summary>
    public void QuickStartMode(AcrLauncher.Core.QuickMode mode, string? stage, string what)
    {
        if (WaitForMods(() => QuickStartMode(mode, stage, what))) return;
        if (GameRunning) { Status = "The game is already running."; return; }
        if (Starting) { Status = L.T("The game is starting…"); return; }
        if (_game == null) return;
        if (Content.HomeCar is not { } car) { Status = L.T("Pick a car on Home first."); return; }
        if (!car.Source.Enabled) { Status = L.T("The car or stage comes from a mod that is switched off."); return; }
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            var aids = Home.QuickOptions().Where(o => o.Target == "DrivingAids").ToList();
            AcrLauncher.Core.QuickLaunch.WriteRequest(car.Row, stage, quitOnExit: QuickQuitOnExit, options: aids, livery: Home.QuickLivery(),
                asks: Home.DefaultAsks(), mode: mode);
            GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            Status = (mode.Name == "rally" ? L.F("Starting the game: from the main menu it starts the rally {0} with the {1}", what, car.Title)
                         : L.F("Starting the game: from the main menu it starts a time attack on {0} with the {1}", what, car.Title))
                     + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; Status = "Quick launch: " + ex.Message; }
    }

    public void Launch()
    {
        if (WaitForMods(Launch)) return;
        if (GameRunning) { Status = "The game is already running."; return; }
        if (Starting) { Status = L.T("The game is starting…"); return; }
        // a quick-launch request the game never read must not turn this plain start into that stage
        AcrLauncher.Core.QuickLaunch.CancelRequest();
        _quickPending = false;
        try { GameProcess.LaunchViaSteam(); }
        catch (Exception ex) { Status = L.F("Steam could not start the game: {0}", ex.Message); return; }
        _startedAt = DateTime.UtcNow;
        Status = L.T("Starting Assetto Corsa Rally through Steam…");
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
