using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AcrLauncher.Content;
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
        get => _otherFirst ? Node?.Enabled != true : Node?.Enabled;
        set
        {
            if (Node == null || _otherFirst) return;
            var target = value ?? true; // clicking a mixed group switches all on
            if (_owner.Busy || Node.Enabled == target) { ShowEnabledAgain(); return; }
            _ = _owner.ToggleAsync(this, target);
        }
    }
    bool _otherFirst;
    /// <summary>A switch that was refused goes back (a binding passes on changes only: it is given the other value first).</summary>
    internal void ShowEnabledAgain() => Dispatcher.UIThread.Post(() =>
    {
        _otherFirst = true; Raise(nameof(Enabled));
        _otherFirst = false; Raise(nameof(Enabled));
    });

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
    internal void RaiseContent() { Raise(nameof(AddsCars)); Raise(nameof(AddsStages)); Raise(nameof(AddedImage)); Raise(nameof(HasAddedImage));
        _checks = null; Raise(nameof(HasCheck)); Raise(nameof(CheckOk)); Raise(nameof(CheckPartly)); Raise(nameof(CheckBad)); Raise(nameof(CheckTitle)); Raise(nameof(CheckLines)); }

    // --- the dot: what a car or stage mod should bring, checked (ModChecks) ---
    List<(PakMod Mod, AcrLauncher.Content.ModCheck Check)>? _checks;
    List<(PakMod Mod, AcrLauncher.Content.ModCheck Check)> Checks => _checks ??= Node == null ? [] :
        [.. Node.AllMods.Where(m => _owner.Content.Checks.ContainsKey(m.Id)).Select(m => (m, _owner.Content.Checks[m.Id]))];
    public bool HasCheck => Checks.Count > 0;
    // green: everything is there; green with an orange outline: only optional points are missing; red: a main requirement is
    public bool CheckOk => HasCheck && Checks.All(c => c.Check.Whole);
    public bool CheckPartly => HasCheck && !CheckOk && !CheckBad;
    public bool CheckBad => Checks.Any(c => !c.Check.Ok);
    public string CheckTitle => L.T(CheckOk ? "Everything needed is there" : CheckPartly ? "Everything needed is there, but not every optional point" : Checks.Count > 1 ? "A mod of this folder lacks something" : "This mod lacks something");
    /// <summary>A mod: its requirements. A folder of several: its mods, with what each lacks.</summary>
    public IReadOnlyList<CheckLine> CheckLines => Checks.Count > 1
        ? [.. Checks.Select(c => new CheckLine(c.Mod.Name, c.Check.Whole, !c.Check.Ok, string.Join(", ", c.Check.Items.Where(i => !i.Met && (i.Main || c.Check.Ok)).Select(i => i.Label)), true))]
        : [.. Checks.SelectMany(c => c.Check.Items).Select(i => new CheckLine(i.Label, i.Met, i.Main, i.Detail))];
    public string ToggleText => L.T(Node?.Enabled == true ? (IsGroup ? "Turn all off" : "Turn off") : (IsGroup ? "Turn all on" : "Turn on"));
    public bool ToggleIsAccent => Node?.Enabled != true;
    public bool ToggleIsSoft => Node?.Enabled == true;
    public ICommand Toggle => new Command(() => { if (Node != null && !_owner.Busy) _ = _owner.ToggleAsync(this, Node.Enabled != true); });
    /// <summary>The launcher's own paks (fixes, merged tables…) have no delete button: it makes and removes them itself.</summary>
    public bool CanDelete => Node != null && !Node.AllMods.Any(ModStore.IsLaunchers);
    public ICommand Delete => new Command(() => { if (CanDelete) _owner.AskDelete(this); });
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

/// <summary>One line of a mod check's tooltip: ✓ met, ✗ missing, an orange dot missing but not needed. Folder: a mod of a folder, in place of a requirement.</summary>
public sealed record CheckLine(string Label, bool Met, bool Main, string Detail, bool Folder = false)
{
    public string Mark => Met ? "✓" : Main ? "✗" : "●";
    public IBrush MarkBrush => new SolidColorBrush(Color.Parse(Met ? "#4CC36B" : Main ? "#FF4D55" : "#F08A1D"));
    public string Text => Label + (Main || Folder ? "" : " " + L.T("(optional)"));
    public bool HasDetail => Detail != "";
}

public sealed class Ue4ssItem(MainViewModel owner, Ue4ssMod mod) : Observable
{
    public Ue4ssMod Mod => mod;
    /// <summary>The mod's remappable keys (its keys.txt), or null.</summary>
    public ModKeys? Keys { get; } = Try(() => ModKeys.Load(mod.Directory, mod.Name));
    public bool HasKeys => Keys != null;
    static ModKeys? Try(Func<ModKeys?> f) { try { return f(); } catch { return null; } }
    bool _enabled = mod.Enabled, _otherFirst;
    public string Name => mod.Name;
    public string Note => (mod.InModsTxt ? "" : L.T("not in mods.txt") + " ") + (mod.HasEnabledTxt ? "(enabled.txt)" : "");
    public bool Enabled
    {
        get => _enabled != _otherFirst;
        set
        {
            if (value == _enabled || _otherFirst) return;
            if (owner.SetUe4ss(mod.Name, value)) { _enabled = value; Raise(); owner.CountUe4ssFolders(); }
            else Dispatcher.UIThread.Post(() => // refused: the switch goes back (a binding passes on changes only)
            {
                _otherFirst = true; Raise(nameof(Enabled));
                _otherFirst = false; Raise(nameof(Enabled));
            });
            owner.Ue4ssKeys?.Check(); // another mod on or off: its keys count, or not, in the clash check
        }
    }

    /// <summary>The launcher's folder for it ("Debug/Probes"; "" = none).</summary>
    public string Folder => mod.Folder;
    /// <summary>Folder depth, for the indent under its folder header.</summary>
    public int Depth => mod.Folder.Length == 0 ? 0 : mod.Folder.Split('/').Length;
    public Avalonia.Thickness Indent => new(Depth * 22, 0, 0, 0);

    /// <summary>The launcher's own mods have no delete button.</summary>
    public bool CanDelete { get; } = owner.CanDeleteUe4ss(mod.Name);
    public ICommand Delete => new Command(() => { if (CanDelete) owner.AskDeleteUe4ss(this); });
}

/// <summary>A folder header in the UE4SS list (launcher-only: UE4SS loads every mod from Mods\); folds like the pak groups.</summary>
public sealed class Ue4ssFolderRow(MainViewModel owner, string path, int depth, int mods, Func<int> on) : Observable
{
    public string Path => path;
    public string Name => path.Contains('/') ? path[(path.LastIndexOf('/') + 1)..] : path;
    public Avalonia.Thickness Indent => new(depth * 22, 0, 0, 0);
    public string Detail => L.F("{0} mods, {1} on", mods, on());
    internal void RaiseCount() => Raise(nameof(Detail));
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
            foreach (var p in new[] { nameof(IsHome), nameof(IsEvents), nameof(IsRally), nameof(IsPacenotes), nameof(IsPresentation), nameof(IsDevices), nameof(IsSetups), nameof(IsLibrary), nameof(IsMods), nameof(IsUe4ss), nameof(IsLiveries), nameof(IsCatalog), nameof(IsModsManager), nameof(PakTabOn), nameof(Ue4ssTabOn), nameof(LiveriesTabOn), nameof(IsSettings), nameof(NotHome), nameof(IsLibCars), nameof(IsLibStages) })
                Raise(p);
            if (Devices != null) Devices.Active = value == "devices";
            if (Extras != null) Extras.RestartButton.Active = value == "settings";
            if (value != "settings") Extras?.Keys?.Stop();
            if (value != "ue4ss") Ue4ssKeys?.Stop();
            if (Pacenotes != null) Pacenotes.Voice.PageActive = value == "pacenotes";
            if (Presentation != null) Presentation.Active = value == "presentation";
            if (Tables != null) (Tables.OnModsPage, Tables.OnHome) = (IsModsManager || IsCatalog, IsHome);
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
    public bool IsPresentation => Page == "presentation";
    public bool IsDevices => Page == "devices";
    public bool IsSetups => Page == "setups";
    public bool IsMods => Page == "mods";
    public bool IsUe4ss => Page == "ue4ss";
    public bool IsLiveries => Page == "liveries";
    /// <summary>The Mod library: community mods to download, a page of its own.</summary>
    public bool IsCatalog => Page == "catalog";
    /// <summary>Mods manager: pak mods, UE4SS mods and your liveries, a tab each.</summary>
    public bool IsModsManager => IsMods || IsUe4ss || IsLiveries;
    public bool PakTabOn { get => IsMods; set { if (value) Go("mods"); else Raise(); } }
    public bool Ue4ssTabOn { get => IsUe4ss; set { if (value) Go("ue4ss"); else Raise(); } }
    public bool LiveriesTabOn { get => IsLiveries; set { if (value) Go("liveries"); else Raise(); } }
    public bool IsSettings => Page == "settings";
    /// <summary>The Mod library (page, Settings card, automatic updates): in every build, public releases too. They read
    /// the list on GitHub: catalog/ must be pushed to main before a release.</summary>
    public bool ShowModLibrary => true;

    public void Go(string page)
    {
        ActionLog.Add("page: " + page);
        if (page is "home" or "cars") Home.CheckLiveries();
        switch (page)
        {
            case "cars": Content.SetKind(true); Page = "library"; break;
            case "stages": Content.SetKind(false); Page = "library"; break;
            case "events": Events.ReloadSave(); Page = page; break; // a session may have added medals
            case "setups": Setups.ReloadSave(); Page = page; break;
            case "liveries": Liveries.Reload(); Page = page; break;
            case "catalog": if (!ShowModLibrary) { Go("mods"); return; } Catalog.Shown(); Page = page; break;
            case "presentation" when !ShowExperimental: Page = "home"; break;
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

    string? _gameArg;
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
            Ue4ssKeys?.Stop();
            Ue4ssKeys = value?.Keys is { } k
                ? new Ue4ssKeysViewModel(k, () => Ue4ss.Where(u => u != value && u.Enabled && u.Keys != null).Select(u => u.Keys!).Concat(Extras.ActiveKeys()), RestartCombo)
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
        if (_settings.LoadProblem == null) Extras.Reload(); // settings not read: what they say isn't the player's choice
        RebuildUe4ssRows();
        SelectedUe4ssRow = Ue4ss.FirstOrDefault(u => u.Name == select);
        Raise(nameof(Ue4ssFolders));
    }

    /// <summary>A mod was switched: the folder headers count again.</summary>
    internal void CountUe4ssFolders() { foreach (var f in Ue4ssRows.OfType<Ue4ssFolderRow>()) f.RaiseCount(); }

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
                Ue4ssRows.Add(new Ue4ssFolderRow(this, f, depth, inside.Count, () => inside.Count(u => u.Enabled)));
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
    public bool LanguageRestartNeeded => L.Resolve(_settings.Language) != L.Language;

    // --- font: like the language, saved now and used from the next start ---
    public bool UseGameFont
    {
        get => _settings.GameFont;
        set
        {
            if (_settings.GameFont == value) return;
            _settings.GameFont = value;
            try { _settings.Save(); } catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); }
            Raise(); Raise(nameof(FontRestartNeeded));
        }
    }
    /// <summary>The picked font differs from the one this run shows.</summary>
    public bool FontRestartNeeded => _settings.GameFont != GameFont.On;

    /// <summary>The box asking before the launcher closes on something unfinished, or null.</summary>
    public CloseAskBox? CloseBox { get; private set { field = value; Raise(); Raise(nameof(HasCloseBox)); } }
    public bool HasCloseBox => CloseBox != null;

    /// <summary>True when the launcher can close now. Else the box asks first (edits not saved, mods being moved), and
    /// <paramref name="close"/> runs when the player closes all the same.</summary>
    public bool MayClose(Action close)
    {
        var why = new List<string>();
        if (Setups.HasUnsaved) why.Add(L.T("Your changes to the car setups are not saved: they will be lost."));
        if (Pacenotes.Dirty) why.Add(L.T("Your changes to the pacenotes are not saved: they will be lost."));
        var unsaved = why.Count > 0;
        if (MovingMods) why.Add(L.T("Mods are being installed or moved: closing now can leave them half done."));
        if (why.Count == 0) return true;
        CloseBox = new CloseAskBox(string.Join("\n", why), unsaved ? L.T("Close without saving") : L.T("Close anyway"),
            close: () => { CloseBox = null; close(); }, cancel: () => CloseBox = null);
        return false;
    }

    public void RestartLauncher() { if (MayClose(RestartNow)) RestartNow(); }

    /// <summary>Starts the launcher again (same arguments, but no one-off --lang or --font) and closes this one.</summary>
    void RestartNow()
    {
        var args = Environment.GetCommandLineArgs().Skip(1).ToList();
        foreach (var once in new[] { "--lang", "--font" })
            if (args.IndexOf(once) is var li and >= 0) args.RemoveRange(li, Math.Min(2, args.Count - li));
        if (Environment.ProcessPath is not { } exe) return;
        var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        System.Diagnostics.Process.Start(psi);
        Program.Instance?.Dispose(); // the new one may open
        Exit();
    }

    static void Exit()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is Avalonia.Controls.ApplicationLifetimes.IClassicDesktopStyleApplicationLifetime d) d.Shutdown();
    }

    public string GameText => _game == null ? L.T("Assetto Corsa Rally not found: choose its folder.") : _game.Root;
    /// <summary>What became of a folder just chosen; empty when it was right.</summary>
    public string GameNote { get => _gameNote; private set => Set(ref _gameNote, value); }
    string _gameNote = "";

    /// <summary>The player chose the game's folder (it isn't where Steam says, or Steam doesn't list its drive any more).</summary>
    public void ChooseGame(string folder)
    {
        if (ModsBusy || MovingMods) { GameNote = L.T("Mods are being updated: wait for it to finish."); return; }
        GameInstall? g;
        try { g = GameLocator.FromPicked(folder); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { GameNote = L.F("Error: {0}", ex.Message); return; }
        if (g == null) { GameNote = L.T("Assetto Corsa Rally isn't in that folder."); return; }
        GameNote = "";
        _gameArg = null; // the choice wins over the folder the launcher was started with
        GameLocator.Chosen = null;
        var same = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        // where Steam says already: nothing to remember, a later move by Steam is followed
        _settings.GameDir = string.Equals(FindGame()?.Root, g.Root, same) ? null : g.Root;
        GameLocator.Chosen = _settings.GameDir;
        SaveSettings();
        Refresh();
        RaiseUe4ss();
        _ = OrganizeAsync(load: true);
    }

    /// <summary>The launcher's own version (Directory.Build.props), e.g. "v0.0.5".</summary>
    public string VersionText { get; } = "v" + (typeof(MainViewModel).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "?");
    public string BuildText => _game?.BuildId is { } b ? L.F("build {0}", b) : "";
    /// <summary>The game's Steam build number shows only in Debug builds: public releases keep to version numbers.</summary>
#if DEBUG
    public bool ShowBuild => true;
#else
    public bool ShowBuild => false;
#endif
    public string Status { get => _status; set { if (Set(ref _status, value)) ActionLog.Status(value); } }
    public bool GameRunning
    {
        get => _gameRunning;
        set
        {
            var wasRunning = _gameRunning;
            if (!Set(ref _gameRunning, value)) return;
            ActionLog.Add(value ? "the game runs" : "the game closed");
            if (value) { _startedAt = DateTime.MinValue; Content?.GiveBackUnseen(); } // it showed up: a later start is a new one
            Raise(nameof(RunningText));
            if (wasRunning && !value) OnGameClosed();
        }
    }

    /// <summary>Finds the game. Its files can't be read for a moment while Steam writes them: the game known so far is kept then.</summary>
    GameInstall? FindGame()
    {
        try { return GameLocator.Find(_gameArg); }
        catch (Exception ex) { App.LogError(ex); Status = L.F("Error: {0}", ex.Message); return _game; }
    }

    /// <summary>ACR just closed: Steam may have updated it, so re-read the build; mappings follow if they no longer fit.</summary>
    void OnGameClosed()
    {
        if (FindGame() is { } g && g.BuildId != _game?.BuildId)
        {
            _game = g;
            Raise(nameof(GameText)); Raise(nameof(BuildText));
        }
        _ = Twins?.CheckAsync(_allMods, false); // not asked while the game ran
        _ = Content.OnGameClosedAsync();
        // mod library updates waited for the game to close; a few seconds for the content reload to settle first
        _ = Task.Delay(8000).ContinueWith(_ => Dispatcher.UIThread.Post(RunModUpdates));
        Events.ReloadSave(); // new results / medals from the session that just ended
        Setups.ReloadSave(); // setups saved in that session
        Home.ReloadSave();   // new stage times
        Home.ReloadDefaults(); // option defaults the mod read in game
        _ = Tables.CheckAsync(_allMods); // an update while it ran makes the mods' table copies stale
        Fixes.AllowAgain();              // a check stopped before the game started may go now
        _ = Fixes.CheckAsync(_allMods);  // and mods made for the old version need their fixes
        if (_quickPending)
        {
            _quickPending = false;
            if (AcrLauncher.Core.QuickLaunch.RequestPending)
            {
                AcrLauncher.Core.QuickLaunch.CancelRequest(); // never read: don't let a later normal start use it
                QuickFail(L.T("Quick launch: the game never read the request (is UE4SS loading its mods?). Request dropped."));
            }
            else if (AcrLauncher.Core.QuickLaunch.ReadLog() is { Length: > 0 } log)
                Status = AcrLauncher.Core.QuickLaunch.NotSet(log) is { Count: > 0 } lost
                    ? L.F("Quick launch: {0} setting(s) did not reach the game: {1}", lost.Count, string.Join(", ", lost))
                    : L.F("Quick launch, last step: {0}", log[^1]);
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
    public PresentationViewModel Presentation { get; }
    public DevicesViewModel Devices { get; }
    readonly RestartWatcher _restartWatcher;
    public SetupsViewModel Setups { get; }
    public TablesViewModel Tables { get; }
    public ModFixesViewModel Fixes { get; }
    /// <summary>Mods installed more than once: which copy is kept.</summary>
    public ModTwinsViewModel Twins { get; }
    public InstallViewModel Install { get; }
    /// <summary>The Mod library page: vetted community mods (<see cref="ModCatalog"/>).</summary>
    public CatalogViewModel Catalog { get; }
    public ProfilesViewModel Profiles { get; }
    public LiveriesViewModel Liveries { get; }
    public UpdateViewModel Update { get; }
    public WhatsNewViewModel WhatsNew { get; }

    // --- beta ---

    /// <summary>A pre-release build ("0.1.0-beta.1"): the title bar says BETA.</summary>
    public bool IsBeta { get; } = UpdateCheck.IsPrerelease(UpdateCheck.Current);

    /// <summary>Features not yet tried enough in the game (only Mod presentation now): off until switched on in Settings.</summary>
    public bool ShowExperimental
    {
        get => _settings.ShowExperimental;
        set
        {
            _settings.ShowExperimental = value;
            SaveSettings();
            Raise();
            if (!value && Page == "presentation") Page = "home";
        }
    }

    /// <summary>Keep pak mods sorted into Cars / Stages / Co-drivers / Misc folders in ~mods.</summary>
    /// <summary>Settings → Mod library: update the mods the launcher installed itself (see <see cref="CatalogViewModel.AutoUpdateAsync"/>).</summary>
    public bool AutoUpdateMods
    {
        get => _settings.AutoUpdateMods;
        set { _settings.AutoUpdateMods = value; SaveSettings(); Raise(); Catalog.Refresh(); if (value) RunModUpdates(); }
    }

    public bool SortModsIntoFolders
    {
        get => _settings.SortModsIntoFolders;
        set { _settings.SortModsIntoFolders = value; SaveSettings(); Raise(); if (value) _ = OrganizeAsync(); }
    }

    public ICommand ReportProblemCommand => new Command(() => Report.Open());
    public ReportViewModel Report { get; }
    public ICommand OpenRepoCommand => new Command(() => Shell.Open(UpdateCheck.RepoPage));
    public ICommand OpenDiscussionsCommand => new Command(() => Shell.Open(UpdateCheck.DiscussionsPage));
    public ICommand OpenReportsFolderCommand => new Command(() => { System.IO.Directory.CreateDirectory(ProblemReport.Dir); Shell.Open(ProblemReport.Dir); });

    // --- sorting ~mods ---

    /// <summary>Moves that failed this session (a file in use…): not tried again until the launcher starts again.</summary>
    readonly HashSet<string> _sortFailed = new(StringComparer.OrdinalIgnoreCase);
    bool _sorting;

    List<ModOrganizer.Move> SortPlan()
    {
        if (!_settings.SortModsIntoFolders || _settings.LoadProblem != null || _game == null || _sorting || ModsBusy || GameProcess.IsRunning()) return [];
        try { return ModOrganizer.Plan(ModScanner.ScanAll(_game), _settings.Categories, othersPaks: AcrDaily.PakNames(_game)).Where(m => !_sortFailed.Contains(m.From)).ToList(); }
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
        catch (Exception ex) { App.LogError(ex); Status = L.F("Error: {0}", ex.Message); return true; } // some may have moved
        finally { _sorting = false; }
    }

    /// <summary>Sorts ~mods if anything is out of place: the content reader lets go of the files first, then reloads.</summary>
    /// <param name="load">read the content again even when nothing is out of place</param>
    async Task OrganizeAsync(bool load = false)
    {
        if (SortPlan() is not { Count: > 0 }) { if (load) _ = Content.LoadAsync(); return; }
        await Content.ReleaseFilesAsync();
        var moves = SortPlan(); // read again: it may have changed meanwhile
        if (SortNow(moves)) { var keep = Status; Refresh(); Status = keep; }
        _ = Content.LoadAsync();
    }

    /// <summary>Car titles for livery folders: the game's name of the car whose row is the folder's name.</summary>
    string? CarTitle(string folder) =>
        Content.AllCars.FirstOrDefault(c => c.Source.IsStock && c.Row.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Title
        ?? Content.AllCars.FirstOrDefault(c => c.Row.Equals(folder, StringComparison.OrdinalIgnoreCase))?.Title;

    bool _autoUpdateTried;
    async void RunModUpdates()
    {
        if (!ShowModLibrary || Starting) return;
        try
        {
            await Catalog.InstallPendingAsync(); // waits for the mods folder to be free by itself
            if (!ModsBusy && !Starting) await Catalog.AutoUpdateAsync();
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    /// <summary>What installs left out, until dismissed: a mod can be in without all of its files.</summary>
    public string LeftOutText { get; private set { field = value; Raise(); Raise(nameof(HasLeftOut)); } } = "";
    public bool HasLeftOut => LeftOutText.Length > 0;
    public ICommand DismissLeftOutCommand => new Command(() => LeftOutText = "");

    void AfterInstall(InstallResult r)
    {
        var text = r.Installed.Count > 0 ? L.F("Installed: {0}.", string.Join(", ", r.Installed)) : "";
        if (r.Problems.Count > 0) text += (text.Length > 0 ? " " : "") + L.F("Not installed: {0}", string.Join("; ", r.Problems));
        // part of it is in: what isn't stays on screen (the status line is one line, and the next message takes it)
        if (r.Problems.Count > 0) LeftOutText = string.Join("\n", LeftOutText.Split('\n', StringSplitOptions.RemoveEmptyEntries).Union(r.Problems));
        if (r.LiveriesChanged) Liveries.Reload();
        if (r.PaksChanged || r.Ue4ssChanged)
        {
            Refresh();
            _ = OrganizeAsync(load: true);
        }
        Status = text;
    }

    public MainViewModel(string? gameArg = null, bool afterCrash = false)
    {
        _gameArg = gameArg;
        GameLocator.Chosen = _settings.GameDir;
        Report = new ReportViewModel(() => _game, _settings, s => Status = s);
        // Put the bundled acr-mappings.exe next to the launcher on first start (no-op afterwards).
        _ = Task.Run(AcrLauncher.Content.BundledTools.EnsurePlaced);
        Content = new ContentViewModel(() => _game, _settings);
        Content.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ContentViewModel.CarsOn)) { Raise(nameof(IsLibCars)); Raise(nameof(IsLibStages)); }
        };
        Content.Loaded += () => { foreach (var r in PakMods) r.RaiseContent(); SelectedRow?.RaiseContent(); };
        Content.OptionsLoaded += _ => RunAfterOptions();
        // the cars just read are the ones the game will have: a last car that is gone is seen to at once, so that a start
        // from Steam is safe too
        Content.Loaded += () => { _carsKnown = true; FixLastCar(starting: false); RunAfterCars(); };
        Content.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(ContentViewModel.Loading)) return;
            if (Content.Loading) _carsKnown = false; else RunAfterCars();
        };
        Content.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(ContentViewModel.Loading) && !Content.Loading) RunAfterOptions(); };
        CarStudio = new CarStudioViewModel(() => _studio.Running);
        Content.Studio = new PictureRender(RenderCarAsync, CarStudio, _settings);
        Home = new HomeViewModel(Content, _settings);
        Events = new EventsViewModel(Content, Go, QuickStartEvent, Home.OpenEventBoard, () => Home.Open("assists"));
        Rally = new RallyViewModel(Content, _settings, QuickStartMode)
        {
            InstallMod = () => _game != null && !GameRunning && Ue4ssMods.Installed(_game) ? AcrLauncher.Core.QuickLaunch.InstallMod(_game) : "",
        };
        Pacenotes = new PacenotesViewModel(Content, () => _game, () => GameRunning, _settings);
        Presentation = new PresentationViewModel(() => _game, () => GameRunning, () => _allMods, _settings, () => ReloadUe4ss(null));
        Devices = new DevicesViewModel(_settings, () => GameRunning);
        var restartButton = new RestartButtonViewModel(_settings)
        {
            InstallMod = () => _game != null && !GameRunning && Ue4ssMods.Installed(_game) ? AcrLauncher.Core.QuickLaunch.InstallMod(_game) : "",
        };
        _restartWatcher = new RestartWatcher(_settings, () => GameRunning);
        restartButton.Changed += _restartWatcher.Changed;
        Setups = new SetupsViewModel(Content, () => GameRunning, _settings);
        Tables = new TablesViewModel(() => _game, () => GameRunning, Content, _settings, () => { Refresh(); _ = Content.LoadAsync(); });
        Fixes = new ModFixesViewModel(() => _game, () => GameRunning, Content, _settings, () => { Refresh(); _ = Content.LoadAsync(); });
        Twins = new ModTwinsViewModel(_settings, KeepCopyAsync, s => Status = s);
        // the content reload after new mappings were made: a check waiting for them can run now
        Content.Loaded += () => _ = Fixes.CheckAsync(_allMods);
        Fixes.PropertyChanged += OnModsJob;
        Tables.OnHome = IsHome;
        Tables.PropertyChanged += OnModsJob;
        Pacenotes.PropertyChanged += OnModsJob;
        Catalog = new CatalogViewModel(() => _allMods, _settings, () => GameRunning,
            () => ModsBusy || MovingMods || Starting || Install!.Busy || Install.Visible, (path, ok) => Install!.OpenAsync([path], ok),
            (path, name) => Install!.InstallQuietlyAsync(path, name), s => Status = s);
        // the mod library's automatic update: once the first content load is done
        Content.Loaded += () => { if (!_autoUpdateTried) { _autoUpdateTried = true; Dispatcher.UIThread.Post(RunModUpdates); } };
        Install = new InstallViewModel(() => _game, () => GameRunning, () => ModsBusy, _settings, Content.ReleaseFilesAsync,
            () => _allMods, CarTitle, AfterInstall) { ReloadContent = () => _ = Content.LoadAsync() };
        Profiles = new ProfilesViewModel(() => _game, () => GameRunning, () => ModsBusy, _settings, Content.ReleaseFilesAsync,
            () => _allMods, () => _game == null ? [] : Ue4ssMods.List(_game), s => { var keep = s; Refresh(); _ = Content.LoadAsync(); Status = keep; })
            { Said = s => Status = s };
        // a start waits for these too
        PropertyChanged += OnModsJob;
        Install.PropertyChanged += OnModsJob;
        Profiles.PropertyChanged += OnModsJob;
        Liveries = new LiveriesViewModel(() => GameRunning, CarTitle, s => Status = s,
            l => NameEdits.Get(_settings.Names, NameEdits.Livery(l.Car, AcrLauncher.Core.Liveries.GameRow(l)), l.Name));
        Extras = new ExtrasViewModel(() => _game, _settings, () => Ue4ss.Where(u => u.Enabled && u.Keys != null).Select(u => u.Keys!), RestartCombo, restartButton, CarPictures);
        Content.Loaded += () => Dispatcher.UIThread.Post(Extras.SyncPictures);
        Content.PictureChanged += _ => Extras.SyncPictures();
        Update = new UpdateViewModel(_settings, () => ModsBusy || MovingMods, () => Starting || GameProcess.IsRunning(), MayClose, Exit);
        _ = Task.Delay(TimeSpan.FromSeconds(30)).ContinueWith(_ => LauncherUpdate.CleanUp()); // the setup that opened this one has ended by then
        WhatsNew = new WhatsNewViewModel(_settings, () =>
        {
            Go("catalog");
            Catalog.Tab = Catalog.Tabs.First(t => t.Key == "car");
        });
        WhatsNew.ShowOnce();
        Search = new GlobalSearchViewModel(SearchSources());
        Filters.Add(new FilterPill(this, null, L.T("All")));
        foreach (var c in Enum.GetValues<ModCategory>()) Filters.Add(new FilterPill(this, c, ModRowItem.PillLabel(c)));
        // ~mods sorted before anything opens its files
        StartupLog.Mark("pages set up");
        _game = StartupLog.Time("game found", () => FindGame());
        // an install stopped in the middle last time: its mods get their old files back
        try { if (_game is { } found) ModInstaller.RestoreInterrupted(found); }
        catch (Exception ex) { App.LogError(ex); }
        StartupLog.Time("mods sorted into folders", () => SortNow(SortPlan()));
        StartupLog.Time("mod list", () => { Refresh(); return 0; });
        // after a crash the report is offered first: what comes next may be what crashed
        if (afterCrash) Report.Open(crashed: true, closed: () => _ = Content.LoadAsync());
        else _ = Content.LoadAsync();
        if (_settings.LoadProblem is { } problem) Status = problem;
        if (_settings.CheckForUpdates) _ = Update.CheckAsync(byHand: false);
        // a launcher left open hears of it too
        DispatcherTimer.Run(() => { if (_settings.CheckForUpdates) _ = Update.CheckAsync(byHand: false); return true; }, TimeSpan.FromHours(6));
        DispatcherTimer.Run(() => { GameRunning = GameProcess.IsRunning(); return true; }, TimeSpan.FromSeconds(2));
    }

    /// <summary>Reads the mods again. A file that can't be read now is said and logged: what follows still runs.</summary>
    public void Refresh()
    {
        try { ReadMods(); }
        catch (Exception ex) { App.LogError(ex); Status = L.F("Error: {0}", ex.Message); }
    }

    void ReadMods()
    {
        _game = FindGame();
        Raise(nameof(GameText)); Raise(nameof(BuildText));
        // read before the list is cleared: clearing makes the list box set the selection to null
        var keepSel = SelectedRow?.Node?.Path;
        var keepUe4ss = SelectedUe4ss?.Name;
        _rows = []; PakMods.Clear(); Ue4ss.Clear(); Ue4ssRows.Clear(); _allMods = [];
        if (_game == null) { Status = L.T("Game not found: choose its folder in Settings."); return; }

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
        Catalog?.Refresh();
        Status = L.F("Loaded {0} pak mods, {1} UE4SS mods.", _allMods.Count, Ue4ss.Count);
        Profiles?.RaisePreview();
        _ = Tables.CheckAsync(_allMods);
        _ = Fixes.CheckAsync(_allMods);
        _ = Twins?.CheckAsync(_allMods, GameRunning);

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
            foreach (var g in _rows.Where(r => r.IsNode && TextSearch.Matches(r.Name, search)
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

    /// <summary>Mods are being switched, deleted or installed, or a profile applied.</summary>
    bool MovingMods => Busy || Profiles?.Busy == true || Install?.Installing == true;

    /// <summary>A job that came first (while the content reader let go of its files) has the mods folder for itself.</summary>
    bool StoppedByJob()
    {
        if (!ModsBusy) return false;
        Status = L.T("Mods are being updated: wait for it to finish.");
        if (!Fixes.Busy && !Tables.Busy) _ = Content.LoadAsync(); // those two load the content again themselves
        return true;
    }

    /// <summary>A start clicked while a job writes into the mods folder: it waits for the job and then goes by itself
    /// (the game must not load half-written mods). The mods banner says so, and its Stop starts the game at once.</summary>
    Action? _afterMods;

    /// <summary>A quick launch pressed before the weather and options are read would start without them (the game then keeps its
    /// last Single Stage's): it waits for them. Goes on without them when they can't be read.</summary>
    bool WaitForOptions(Action start)
    {
        if (Home.OptionsReady || !Content.Loading) return false;
        _afterOptions = start;
        Status = L.T("The game starts as soon as the weather and options are read.");
        return true;
    }
    Action? _afterOptions;
    void RunAfterOptions()
    {
        if (_afterOptions is not { } start) return;
        _afterOptions = null;
        Dispatcher.UIThread.Post(start, DispatcherPriority.Background);
    }
    bool WaitForMods(Action start)
    {
        if (!ModsBusy && !MovingMods) return false;
        if (GameRunning) { Status = L.T("The game is already running."); return true; }
        _afterMods = start;
        Fixes.LaunchWaiting = Tables.LaunchWaiting = true;
        Status = L.T("The game starts as soon as the mods are updated.");
        return true;
    }

    /// <summary>The mods' copies of the game's tables are merged before the game starts, when they need it.</summary>
    bool WaitForTables(Action start)
    {
        if (!Tables.Checked.IsCompleted) // clicked right after the launcher opened or the mods changed
        {
            if (_afterCheck == null) Tables.Checked.ContinueWith(_ => Dispatcher.UIThread.Post(() => { var go = _afterCheck; _afterCheck = null; go?.Invoke(); }, DispatcherPriority.Background));
            _afterCheck = start;
            return true;
        }
        _afterMods = start;
        if (!Tables.MergeBeforeStart()) { _afterMods = null; return false; }
        if (!Tables.Busy) EndWait(); // it couldn't even begin
        else Status = L.T("The game starts as soon as the mods are updated.");
        return true;
    }

    Action? _afterCheck;

    /// <summary>The job a start waited for is over: the game starts, unless the tables couldn't be merged.</summary>
    void EndWait()
    {
        var start = _afterMods;
        _afterMods = null;
        Fixes.LaunchWaiting = Tables.LaunchWaiting = false;
        if (Tables.TakeHold()) { Status = Tables.Title; return; }
        // after the job's own follow-up (mods rescanned); a job starting again re-queues it
        if (start != null) Dispatcher.UIThread.Post(start, DispatcherPriority.Background);
    }

    void OnModsJob(object? s, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(ModFixesViewModel.Busy) || ModsBusy || MovingMods || _afterMods == null) return;
        EndWait();
    }

    internal async Task ToggleAsync(ModRowItem row, bool enable)
    {
        if (_game == null || row.Node == null || Busy) { row.ShowEnabledAgain(); return; }
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); row.ShowEnabledAgain(); return; }
        var game = _game;
        var mods = row.Node.AllMods.ToList();
        var what = row.IsGroup ? L.F("group {0} ({1} mods)", row.Name, mods.Count) : row.Name;
        Busy = true;
        Status = L.F(enable ? "Enabling {0}…" : "Disabling {0}…", what);
        try
        {
            await Content.ReleaseFilesAsync(); // the content reader keeps containers open
            if (StoppedByJob()) { row.ShowEnabledAgain(); return; }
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

    /// <summary>The box asking before mods are deleted, or null.</summary>
    public ModDeleteBox? DeleteBox { get; private set { field = value; Raise(); Raise(nameof(HasDeleteBox)); } }
    public bool HasDeleteBox => DeleteBox != null;

    internal void AskDelete(ModRowItem row)
    {
        if (_game == null || row.Node == null || Busy) return;
        if (GameProcess.IsRunning()) { Status = L.T("Close the game first: mods can't be deleted while it runs."); return; }
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); return; }
        var mods = row.Node.AllMods.ToList();
        DeleteBox = new ModDeleteBox(L.F("Delete {0}?", row.Name), mods.Select(m => m.Name).ToList(), mods.Any(m => m.Enabled), mods.Sum(m => m.Set.SizeBytes),
            delete: () => { DeleteBox = null; _ = DeleteAsync(row, mods); },
            turnOff: () => { DeleteBox = null; _ = ToggleAsync(row, false); },
            close: () => DeleteBox = null);
    }

    async Task DeleteAsync(ModRowItem row, List<PakMod> mods)
    {
        if (_game == null || Busy) return;
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); return; }
        var game = _game;
        Busy = true;
        Status = L.F("Deleting {0}…", row.Name);
        try
        {
            await Content.ReleaseFilesAsync(); // the content reader keeps containers open
            if (StoppedByJob()) return;
            var left = await Task.Run(() => ModStore.Delete(game, mods));
            Status = L.F("Deleted {0}.", row.Name) +
                     (left.Count > 0 ? " " + L.F("Other files were left in {0}", string.Join("; ", left)) : "");
        }
        catch (ModOperationException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        finally { Busy = false; }
        var keep = Status;
        Refresh();
        Status = keep;
        _ = Content.LoadAsync();
    }

    internal bool CanDeleteUe4ss(string name) => _game != null && Ue4ssMods.CanDelete(_game, name);

    /// <summary>The same box as for pak mods, for a UE4SS mod.</summary>
    internal void AskDeleteUe4ss(Ue4ssItem item)
    {
        if (_game == null || Busy) return;
        if (GameProcess.IsRunning()) { Status = L.T("Close the game first: mods can't be deleted while it runs."); return; }
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); return; }
        DeleteBox = new ModDeleteBox(L.F("Delete {0}?", item.Name), [item.Name], item.Enabled, Ue4ssMods.SizeOf(item.Mod),
            delete: () => { DeleteBox = null; _ = DeleteUe4ssAsync(item.Name); },
            turnOff: () => { DeleteBox = null; item.Enabled = false; },
            close: () => DeleteBox = null);
    }

    async Task DeleteUe4ssAsync(string name)
    {
        if (_game == null || Busy) return;
        if (ModsBusy) { Status = L.T("Mods are being updated: wait for it to finish."); return; }
        var game = _game;
        Busy = true;
        Status = L.F("Deleting {0}…", name);
        try
        {
            await Task.Run(() => Ue4ssMods.Delete(game, name));
            Status = L.F("Deleted {0}.", name);
        }
        catch (ModOperationException ex) { Status = ex.Message; }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        finally { Busy = false; }
        var keep = Status;
        ReloadUe4ss(SelectedUe4ss?.Name); // another mod's panel stays open
        if (name.Equals("FreeCam", StringComparison.OrdinalIgnoreCase)) Extras.Reload(); // the launcher's free camera had given way to it
        Status = keep;
    }

    /// <summary>A mod installed more than once: one copy stays, on, and the others are deleted.</summary>
    async Task KeepCopyAsync(ModTwin twin, ModCopy keep)
    {
        // a new mod is being checked, for minutes: stopped (it writes nothing then) and started again on what is left. Other
        // jobs are waited for. Not with a start waiting for the check: stopping it would start the game
        var recheck = Fixes.Busy && !Fixes.LaunchWaiting;
        if (recheck) Fixes.CancelCommand.Execute(null);
        while (ModsBusy || MovingMods)
        {
            Twins.Message = L.T("Mods are being updated: wait for it to finish.");
            await Task.Delay(200);
        }
        if (_game == null) return;
        if (GameProcess.IsRunning()) { Twins.Message = L.T("Close the game first: mods can't be deleted while it runs."); return; }
        var game = _game;
        var failed = "";
        Busy = true;
        Twins.Message = Status = L.F("Deleting {0}…", twin.Name);
        try
        {
            await Content.ReleaseFilesAsync(); // the content reader keeps containers open
            if (StoppedByJob()) { Twins.Message = Status; return; }
            await Task.Run(() => ModTwins.Keep(game, twin, keep));
            Status = L.F("One copy of {0} is left, switched on.", twin.Name);
        }
        catch (ModOperationException ex) { Status = failed = ex.Message; }
        catch (Exception ex) { Status = failed = L.F("Error: {0}", ex.Message); }
        finally { Busy = false; }
        var said = Status;
        if (recheck) { Fixes.DismissCommand.Execute(null); Fixes.AllowAgain(); }
        Twins.Message = failed; // seen while the window is still there: the copies weren't changed
        Refresh();
        Status = said;
        _ = Content.LoadAsync();
    }

    // --- car pictures (Car Studio) ---
    readonly AcrLauncher.CarStudio.StudioRunner _studio = new();
    public CarStudioViewModel CarStudio { get; }

    /// <summary>Renders a car card's picture: the car is read from its mod (and the launcher's fix for it) or from the game.</summary>
    async Task<string?> RenderCarAsync(ContentCard card, LiveryEntry? livery, Action<double> progress, CancellationToken ct)
    {
        var game = _game ?? throw new InvalidOperationException(L.T("Game not found."));
        var usmap = ContentReader.ResolveUsmap(_settings.Usmap, game.BuildId);
        if (usmap == null || _settings.OodleDll is not { } oodle || !File.Exists(oodle))
            throw new InvalidOperationException(L.T("The car is read with this game build's mappings: make them first (Settings, Game content)."));
        var mods = new List<PakMod?>();
        foreach (var id in new[] { card.Source.ModId, livery?.Icon?.Source.ModId }.OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase))
            if (_allMods.FirstOrDefault(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase)) is { } mod)
            {
                mods.Add(mod);
                mods.Add(AcrLauncher.CarStudio.StudioRunner.FixOf(_allMods, mod));
            }
        var store = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "car-pictures");
        return await _studio.PictureAsync(new(game.PaksDir, usmap, oodle), card.Car?.VehicleId ?? card.Row, mods, _allMods,
            livery?.Folder == null ? livery?.Row : null, livery?.Folder, _settings.NightPodsOnPictures, store, progress, ct);
    }

    /// <summary>Every picture of a car that's in the game, for the game's menus (<see cref="Extras.CarPictures"/>): the
    /// car's stock picture texture (what its car select button shows), its row, the livery's row, the file. Null while
    /// the cars are being read.</summary>
    IReadOnlyList<Extras.CarPicture>? CarPictures()
    {
        if (Content.AllCars.Count == 0) return null;
        var list = new List<Extras.CarPicture>();
        foreach (var card in Content.AllCars.Where(c => c.Source.Enabled && c.Car != null))
        {
            var path = card.Car!.Images.FirstOrDefault(i => i.Kind == "Car")?.AssetPath;
            if (string.IsNullOrEmpty(path)) continue;
            string? Own(string key) => _settings.CarImages.TryGetValue(key, out var file) && File.Exists(file) ? file : null;
            var liveries = Content.LiveriesOf(card).Select(l => (l.Row, Own(CustomImages.LiveryKey(card.Key, l.Row)))).ToList();
            var first = card.Car.Liveries.FirstOrDefault(l => ContentViewModel.IsDefaultLivery(card, l.Row))?.Row;
            list.AddRange(AcrLauncher.Core.Extras.PicturesOf(path, card.Row, card.Car.Name, liveries, first, Own(CustomImages.CarKey(card.Key))));
        }
        return list;
    }

    /// <summary>The launcher's own add-ons for the game (Settings).</summary>
    public ExtrasViewModel Extras { get; }

    // --- the search bar over everything ---
    public GlobalSearchViewModel Search { get; }
    /// <summary>Raised with the name of a Settings box to scroll to.</summary>
    public event Action<string>? ShowSetting;

    List<SearchSource> SearchSources()
    {
        void Open(string page) { Home.CloseAll.Execute(null); Go(page); }
        void Setting(string box) { Open("settings"); ShowSetting?.Invoke(box); }
        SearchHit Page(string title, string page) => new(title, "", "", L.T("Open"), () => Open(page));
        SearchHit Box(string title, string box, string more = "") => new(title, L.T("Settings"), more, L.T("Open"), () => Setting(box));
        // a car or stage whose mod is off isn't in the game: its mod is shown instead
        SearchHit Card(ContentCard c) => c.Source.Enabled
            ? new(c.Title, c.Subtitle, c.SearchText, L.T("Put on Home"), () => { Content.Pick(c); Open("home"); }) { Card = c }
            : new(c.Title, c.Subtitle, c.SearchText, L.T("Switched off: show the mod"), () => ShowMod(c.Source.ModId ?? "")) { Card = c };
        IEnumerable<SearchHit> CarLiveries() => Content.AllCars.Where(c => c.Source.Enabled).SelectMany(c => Content.LiveriesOf(c)
            .Select(l => new SearchHit(l.Name, c.Title, "", L.T("Put on Home"), () => { Home.PickCar(c, l.Row); Open("home"); }) { Card = c }));
        IEnumerable<SearchHit> Pages()
        {
            yield return Page(L.T("Home"), "home");
            yield return Page(L.T("Events and medals"), "events");
            yield return Page(L.T("Cars"), "cars");
            yield return Page(L.T("Stages"), "stages");
            yield return Page(L.T("Car setups"), "setups");
            yield return Page(L.T("Pak mods"), "mods");
            yield return Page(L.T("UE4SS mods"), "ue4ss");
            if (ShowModLibrary) yield return Page(L.T("Mod library"), "catalog");
            yield return Page(L.T("Liveries"), "liveries");
            yield return Page(L.T("Rally weekends and time attack"), "rally");
            yield return Page(L.T("Pacenotes editor"), "pacenotes");
            yield return Page(L.T("Devices and controls"), "devices");
            if (ShowExperimental)
                yield return new(L.T("Mod presentation"), "", $"{L.T("Gantry")} {L.T("Rally plate")} {L.T("Livery icon")} {L.T("Menu photos")} {L.T("Description")}", L.T("Open"), () => Open("presentation"));
            yield return Page(L.T("Settings"), "settings");
            yield return Box(L.T("Language"), "LanguageBox");
            yield return Box(L.T("Font"), "FontBox", L.T("Use the game's font") + " Rajdhani");
            yield return Box(L.T("Updates"), "UpdatesBox");
            foreach (var x in Extras.Items) yield return Box(x.Title, "ExtrasBox", x.Text + " " + L.T("Extras"));
            yield return Box(L.T("Restart button"), "ExtrasBox", L.T("Extras"));
            yield return Box(L.T("Report a problem"), "HelpBox", "GitHub");
            yield return Box(L.T("Keep pak mods sorted"), "SortBox");
            yield return Box(L.T("Show experimental features"), "ExperimentalBox", L.T("Mod presentation"));
            yield return Box(L.T("Game path"), "GameBox", "UE4SS");
            yield return Box("Car Studio", "CarStudioBox");
            if (ShowModLibrary) yield return Box(L.T("Update mods by themselves"), "LibraryBox", L.T("Mod library"));
            yield return Box("Oodle", "ReadingBox", L.T("Reading cars and stages"));
            yield return Box(L.T("Make mappings"), "MakeMappingsBox", "usmap acr-mappings");
        }
        return
        [
            new(L.T("CARS"), "IcoCar", () => Content.AllCars.Select(Card)),
            new(L.T("STAGES"), "IcoFlag", () => Content.AllStages.Select(Card)),
            new(L.T("LIVERIES"), "IcoBrush", CarLiveries),
            new(L.T("EVENTS"), "IcoTrophy", () => Events.All().Select(e => new SearchHit(e.Event.Name, $"{e.Group} · {e.Stage}" + (e.Car != "" ? " · " + e.Car : ""), "",
                L.T("Open"), () => { Open("events"); Events.Show(e.Event.Row); }))),
            new(L.T("SETUPS"), "IcoWrench", () => Setups.Cars.SelectMany(c => c.Setups.Where(s => s.IsUser).Select(s => new SearchHit(s.Name,
                c.Title + (s.StageText != "" ? " · " + s.StageText : ""), c.SearchText, L.T("Open"), () => { Open("setups"); Setups.Show(c.Row, s.Name); })))),
            new(L.T("PAK MODS"), "IcoBox", () => _rows.Where(r => r.IsNode).Select(r => new SearchHit(r.Name, ModRowItem.CategoryTitle(r.ShownCategory), r.Node!.Path,
                L.T("Show"), () => ShowMod(r.Node!.Path)))),
            new(L.T("UE4SS MODS"), "IcoCode", () => Ue4ss.Select(u => new SearchHit(u.Name, u.Folder, "", L.T("Show"), () => ShowUe4ss(u.Name)))),
            new(L.T("PAGES AND SETTINGS"), "IcoGear", Pages),
        ];
    }

    /// <summary>Shows a pak mod (or a folder of them) in the mods list, whatever is folded or filtered.</summary>
    void ShowMod(string path)
    {
        Home.CloseAll.Execute(null);
        Go("mods");
        var row = _rows.FirstOrDefault(r => r.IsNode && r.Node!.Path.Equals(path, StringComparison.OrdinalIgnoreCase))
                  ?? _rows.FirstOrDefault(r => r.IsNode && !r.IsGroup && r.Node!.AllMods.Any(m => m.Id.Equals(path, StringComparison.OrdinalIgnoreCase)));
        if (row == null) return;
        CategoryFilter = null;
        ModSearch = row.Name;
        SelectedRow = row;
    }

    void ShowUe4ss(string name)
    {
        Home.CloseAll.Execute(null);
        Go("ue4ss");
        if (Ue4ss.FirstOrDefault(u => u.Name == name) is not { } mod) return;
        var parts = mod.Folder.Split('/');
        for (var n = 1; n <= parts.Length && mod.Folder != ""; n++) _settings.Expanded["ue4ss:" + string.Join("/", parts[..n])] = true;
        RebuildUe4ssRows();
        SelectedUe4ssRow = mod;
    }

    internal bool SetUe4ss(string name, bool enable)
    {
        if (_game == null) return false;
        try
        {
            Ue4ssMods.SetEnabled(_game, name, enable);
            // the row's own switch is set after this: the free camera here gives way to the FreeCam mod, and comes back
            if (name.Equals("FreeCam", StringComparison.OrdinalIgnoreCase)) Dispatcher.UIThread.Post(Extras.Reload);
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

    /// <summary>Why the last quick launch didn't start, shown under Home's buttons too (players missed it in the status
    /// line at the bottom and reported that quick launch "does nothing"). Cleared by the next one that starts.</summary>
    public string QuickProblem { get => _quickProblem; private set { _quickProblem = value; Raise(); Raise(nameof(HasQuickProblem)); } }
    string _quickProblem = "";
    public bool HasQuickProblem => _quickProblem != "";

    void QuickFail(string msg) { Status = msg; QuickProblem = msg; }

    /// <summary>Settings → Game: whose UE4SS the game has.</summary>
    public string Ue4ssText => _game == null ? "" :
        AcrLauncher.Core.Ue4ssRuntime.InstalledByLauncher(_game) && AcrDaily.UsesUe4ss(_game) ? L.F("UE4SS {0}, installed by the launcher. ACR Daily uses it too, so it stays in the game.", AcrLauncher.Core.Ue4ssRuntime.Version) :
        AcrLauncher.Core.Ue4ssRuntime.InstalledByLauncher(_game) ? L.F("UE4SS {0}, installed by the launcher.", AcrLauncher.Core.Ue4ssRuntime.Version) :
        AcrLauncher.Core.Ue4ssRuntime.Present(_game) && AcrDaily.OwnsUe4ss(_game) ? L.T("UE4SS: installed by ACR Daily, used as it is.") :
        AcrLauncher.Core.Ue4ssRuntime.Present(_game) ? L.T("UE4SS: your own install, used as it is.") :
        L.T("UE4SS: not in the game. The launcher puts it in when quick launch needs it.");
    public bool CanRemoveUe4ss => _game != null && AcrLauncher.Core.Ue4ssRuntime.InstalledByLauncher(_game) && !AcrDaily.UsesUe4ss(_game);
    public ICommand RemoveUe4ss => new Command(() =>
    {
        if (_game == null) return;
        if (GameRunning) { Status = L.T("Close the game first."); return; }
        try { if (AcrLauncher.Core.Ue4ssRuntime.Remove(_game)) Status = L.T("UE4SS removed from the game (your UE4SS mods stay)."); }
        catch (Exception ex) { App.LogError(ex); Status = L.F("Error: {0}", ex.Message); }
        RaiseUe4ss();
    });
    void RaiseUe4ss() { Raise(nameof(Ue4ssText)); Raise(nameof(CanRemoveUe4ss)); }

    /// <summary>The checks every quick launch makes before writing its request. False: it doesn't go (the reason is shown).</summary>
    bool QuickReady(Action again)
    {
        if (WaitForMods(again)) return false;
        if (GameRunning) { QuickFail(L.T("The game is already running.")); return false; }
        if (Starting) { Status = L.T("The game is starting…"); return false; }
        if (_game == null) { QuickFail(L.T("Assetto Corsa Rally wasn't found, so quick launch can't start it.")); return false; }
        if (WaitForTables(again) || WaitForOptions(again)) return false;
        return true;
    }

    /// <summary>Starts the game straight into a Single Stage with the Home car and stage (UE4SS mod AcrQuickLaunch).</summary>
    public void QuickStart()
    {
        if (!QuickReady(QuickStart)) return;
        if (Content.HomeCar is not { } car || Content.HomeStage is not { } stage) { QuickFail(L.T("Pick a car and a stage first.")); return; }
        if (!car.Source.Enabled || !stage.Source.Enabled) { QuickFail(L.T("The car or stage comes from a mod that is switched off.")); return; }
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            var options = Home.QuickOptions();
            var livery = Home.QuickLivery();
            AcrLauncher.Core.QuickLaunch.WriteRequest(car.Row, stage.Row, quitOnExit: QuickQuitOnExit, options: options, livery: livery,
                asks: Home.DefaultAsks());
            FixLastCar(); GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            QuickProblem = "";
            RaiseUe4ss(); // it may have just put UE4SS in
            var what = L.T(options.Count == 0 ? "weather and options as in your last one" : "weather and options from Home");
            Status = L.F("Starting the game: from the main menu it goes straight to {0} with the {1} (Single Stage; {2})", stage.Title, car.Title, what)
                     + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; App.LogError(ex); QuickFail(L.F("Quick launch: {0}", ex.Message)); }
    }

    /// <summary>Starts the game straight into one of its events (the event brings its own car, stage and conditions).</summary>
    public void QuickStartEvent(AcrLauncher.Content.Challenge ch)
    {
        if (!QuickReady(() => QuickStartEvent(ch))) return;
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            // The event brings its own car, stage, weather and race settings; only the driving aids are the player's.
            var aids = Home.QuickOptions().Where(o => o.Target == "DrivingAids").ToList();
            AcrLauncher.Core.QuickLaunch.WriteRequest(null, null, quitOnExit: QuickQuitOnExit, options: aids, eventId: ch.Row,
                asks: Home.DefaultAsks());
            FixLastCar(); GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            QuickProblem = "";
            RaiseUe4ss(); // it may have just put UE4SS in
            Status = L.F("Starting the game: from the main menu it starts the event {0}", ch.Name) +
                     (aids.Count > 0 ? L.F(" ({0} driving assist(s) from Home)", aids.Count) : "") + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; App.LogError(ex); QuickFail(L.F("Quick launch: {0}", ex.Message)); }
    }

    /// <summary>Starts the game straight into a time attack (stage given, Home's car) or a rally weekend (Home's car;
    /// the preset or your calendar), through the quick launch mod. Only Home's driving assists go with it.</summary>
    public void QuickStartMode(AcrLauncher.Core.QuickMode mode, string? stage, string what)
    {
        if (!QuickReady(() => QuickStartMode(mode, stage, what))) return;
        if (Content.HomeCar is not { } car) { QuickFail(L.T("Pick a car on Home first.")); return; }
        if (!car.Source.Enabled) { QuickFail(L.T("The car or stage comes from a mod that is switched off.")); return; }
        try
        {
            var done = AcrLauncher.Core.QuickLaunch.InstallMod(_game);
            var aids = Home.QuickOptions().Where(o => o.Target == "DrivingAids").ToList();
            AcrLauncher.Core.QuickLaunch.WriteRequest(car.Row, stage, quitOnExit: QuickQuitOnExit, options: aids, livery: Home.QuickLivery(),
                asks: Home.DefaultAsks(), mode: mode);
            FixLastCar(); GameProcess.LaunchViaSteam();
            _startedAt = DateTime.UtcNow;
            _quickPending = true;
            QuickProblem = "";
            RaiseUe4ss(); // it may have just put UE4SS in
            Status = (mode.Name == "rally" ? L.F("Starting the game: from the main menu it starts the rally {0} with the {1}", what, car.Title)
                         : L.F("Starting the game: from the main menu it starts a time attack on {0} with the {1}", what, car.Title))
                     + (done != "" ? $". {char.ToUpper(done[0])}{done[1..]}." : ".");
        }
        catch (Exception ex) { AcrLauncher.Core.QuickLaunch.CancelRequest(); _quickPending = false; App.LogError(ex); QuickFail(L.F("Quick launch: {0}", ex.Message)); }
    }

    public void Launch()
    {
        if (WaitForMods(Launch)) return;
        if (GameRunning) { Status = L.T("The game is already running."); return; }
        if (Starting) { Status = L.T("The game is starting…"); return; }
        if (WaitForTables(Launch) || WaitForCars(Launch)) return;
        // a quick-launch request the game never read must not turn this plain start into that stage
        AcrLauncher.Core.QuickLaunch.CancelRequest();
        _quickPending = false;
        _afterOptions = null;
        try { FixLastCar(); GameProcess.LaunchViaSteam(); }
        catch (Exception ex) { Status = L.F("Steam could not start the game: {0}", ex.Message); return; }
        _startedAt = DateTime.UtcNow;
        Status = L.T("Starting Assetto Corsa Rally through Steam…") + (_lastCarNote is { } note ? " " + note : "");
        _lastCarNote = null;
    }

    /// <summary>The car last selected in the game is gone (its mod was removed, switched off, or hidden by another mod's tables
    /// that couldn't be merged): the game's menu would have no background and could crash. A stock car takes its place
    /// (<see cref="LastCar"/>). Called right before every start.</summary>
    /// <param name="starting">false: the cars were just read. Tables not merged yet hide nothing then, the start merges them.</param>
    void FixLastCar(bool starting = true)
    {
        if (Content.AllCars.Count == 0 || Starting || GameProcess.IsRunning()) return; // no cars known, or the save is the game's
        try
        {
            // the mods as they are now, the cars maybe as they were before the last change: by the mod's file name, its folder may
            // have changed. A car not seen yet is left alone until the cars are read again.
            static string FileOf(string id) => id[(id.LastIndexOf('/') + 1)..];
            if (!_carsKnown && new[] { LastCar.Read(), LastCar.ReadMenu() }.Any(last => last != null && !Content.AllCars.Any(c => c.Row.Equals(last, StringComparison.OrdinalIgnoreCase)))) return;
            var on = _allMods.Where(m => m.Enabled).Select(m => FileOf(m.Id)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var stock = Content.AllCars.Where(c => c.Source.IsStock).Select(c => c.Row).ToList();
            var mods = starting && Tables.ModsMayHide ? []
                : Content.AllCars.Where(c => c.Source.ModId is { } id && on.Contains(FileOf(id)) && c.Car?.Installed(m => on.Contains(FileOf(m))) != false).Select(c => c.Row).ToList();
            if (LastCar.Repair(stock, mods) is { } gone)
                _lastCarNote = L.F("The car last selected in the game ({0}) may no longer be there: a stock car is selected instead.", gone);
        }
        catch (Exception ex) { App.LogError(ex); } // never keeps the game from starting
    }
    /// <summary>Said at the next start, once.</summary>
    string? _lastCarNote;
    /// <summary>The cars listed are those of the mods as they are now.</summary>
    bool _carsKnown;

    /// <summary>Start clicked right after the launcher opened: it waits for the cars (<see cref="FixLastCar"/>), 10 seconds at
    /// most.</summary>
    bool WaitForCars(Action start)
    {
        if (Content.AllCars.Count > 0 || !Content.Loading || _waitedForCars) return false;
        _afterCars = start;
        Status = L.T("The game starts as soon as the cars are read.");
        DispatcherTimer.RunOnce(RunAfterCars, TimeSpan.FromSeconds(10));
        return true;
    }
    Action? _afterCars;
    bool _waitedForCars;
    void RunAfterCars()
    {
        if (_afterCars is not { } start) return;
        _afterCars = null;
        _waitedForCars = true;
        Dispatcher.UIThread.Post(start, DispatcherPriority.Background);
    }

    public void OpenModsFolder()
    {
        if (_game == null) return;
        System.IO.Directory.CreateDirectory(_game.ModsDir);
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(_game.ModsDir) { UseShellExecute = true });
    }
}

/// <summary>The box that asks before the launcher closes with edits not saved, or while mods are moved.</summary>
public sealed class CloseAskBox(string text, string closeText, Action close, Action cancel)
{
    public string Text => text;
    public string CloseText => closeText;
    public ICommand Close { get; } = new Command(close);
    public ICommand Cancel { get; } = new Command(cancel);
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
