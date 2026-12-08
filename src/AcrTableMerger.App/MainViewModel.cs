using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrTableMerger.App;

public abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Raise([CallerMemberName] string? n = null) => PropertyChanged?.Invoke(this, new(n));
}

public sealed class Command(Action run) : ICommand
{
    public event EventHandler? CanExecuteChanged { add { } remove { } }
    public bool CanExecute(object? p) => true;
    public void Execute(object? p) => run();
}

/// <summary>One pak mod in the list: its switch moves it between ~mods and the disabled store (like the launcher).</summary>
public sealed class ModItem(MainViewModel owner, PakMod mod, int tables) : Observable
{
    public PakMod Mod => mod;
    /// <summary>The folder's name when the mod sits in a folder of its own (how mods are usually shipped), else the pak's.
    /// The launcher's category folders (Cars, Stages…) aren't the mod's: a set sorted loose into one keeps its own name.</summary>
    public string Name => Own.Length > 0 ? Own.Replace('/', ' ').Replace("[Paks]", "Paks").Trim() : mod.Name;
    public string Detail => Own.Length > 0 ? mod.Name : "";
    string Own => ModOrganizer.OwnFolder(mod);
    public bool HasDetail => Detail.Length > 0;
    public int TableCount => tables;
    public bool HasTables => tables > 0;
    public string TablesText => L.N(tables, "{0} table", "{0} tables");
    public bool Enabled
    {
        get => mod.Enabled;
        set { if (value != mod.Enabled) owner.Switch(this, value); Raise(); }
    }
    public void Refresh() => Raise(nameof(Enabled));
}

/// <summary>
/// The table merger: the launcher's "Merge tables" on its own. Shares with ACR Launcher its settings (mappings, Oodle,
/// language), its merged pak in ~mods and the record of the last merge, so either one sees what the other did.
/// </summary>
public sealed class MainViewModel : Observable
{
    /// <summary>The launcher's GitHub page, linked in the footer. null until the repository is public: the link stays hidden.</summary>
    public const string? RepoUrl = "https://github.com/VictorLab75/AssettoCorsaRally-Launcher/tree/main";

    readonly string? _gameArg;
    GameInstall? _game;
    LauncherSettings _settings = LauncherSettings.Load();
    TableMods.Status? _status;
    CancellationTokenSource? _mergeCts, _makeCts;
    bool _refreshing;

    public MainViewModel(string? gameArg)
    {
        _gameArg = gameArg;
        // a merge or the mappings being made: the fixes wait (both write in ~mods and read the game's containers)
        Fixes = new FixesViewModel(() => Busy || MakingMappings, () => _ = RefreshAsync());
        Fixes.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(FixesViewModel.Busy)) RaiseLocks(); };
        UsmapSetting = _settings.Usmap ?? "";
        OodleSetting = _settings.OodleDll ?? "";
        MappingsToolSetting = _settings.MappingsTool ?? "";
        Language = L.MergerLanguages.FirstOrDefault(l => l.Code == L.Language).Name ?? "English";
        _ = Task.Run(BundledTools.EnsurePlaced); // acr-mappings, written next to the tool once
        GameRunning = GameProcess.IsRunning();
        DispatcherTimer.Run(() =>
        {
            var was = GameRunning;
            GameRunning = GameProcess.IsRunning();
            if (was && !GameRunning) _ = RefreshAsync(); // the game may have been updated meanwhile
            return true;
        }, TimeSpan.FromSeconds(2));
        _ = StartAsync();
    }

    public static string Version
    {
        get
        {
            var v = typeof(MainViewModel).Assembly.GetName().Version;
            return v == null ? "" : $"v{v.Major}.{v.Minor}.{v.Build}";
        }
    }

    // --- top bar ---
    public bool GameFound => _game != null;
    public string BuildText => _game?.BuildId is { } b ? L.F("build {0}", b) : L.T("build unknown");
    public bool GameRunning { get; private set { if (field == value) return; field = value; Raise(); Raise(nameof(GameText)); RaiseLocks(); } }
    public string GameText => GameRunning ? L.T("Game running") : L.T("Game not running");
    public string Status { get; set { field = value; Raise(); } } = "";

    // --- reading the game: mappings and Oodle ---
    public bool Checking { get; private set { field = value; Raise(); RaisePrompt(); } }
    public string? Usmap { get; private set { field = value; Raise(); Raise(nameof(UsmapText)); Raise(nameof(UsmapOk)); RaisePrompt(); RaiseBanner(); } }
    public string? Oodle { get; private set { field = value; Raise(); Raise(nameof(OodleText)); Raise(nameof(OodleOk)); RaisePrompt(); } }
    public bool UsmapOk => Usmap != null;
    public bool OodleOk => Oodle != null;
    public string UsmapText => Usmap != null ? Path.GetFileName(Usmap) : Checking ? L.T("looking…") : L.T("none for this build");
    public string OodleText => Oodle != null ? L.T("found") : Checking ? L.T("looking…") : L.T("not found");
    public bool Ready => Usmap != null && Oodle != null;

    // first start: over everything until the game is mapped
    bool _promptClosed;
    public bool PromptVisible => _game != null && !Checking && !Ready && !_promptClosed && !SettingsOpen;
    public string PromptText => Oodle == null
        ? L.T("To merge tables the tool reads the game's files. That needs the Oodle runtime (no copy was found on this PC: download it, or set it in Settings) and the mappings of this game build. Making the mappings starts ACR briefly (about a minute) and closes it again.")
        : L.T("To merge tables the tool reads the game's files, and for that it needs the mappings of this game build. Making them starts ACR briefly (about a minute) and closes it again.");
    public ICommand LaterCommand => new Command(() => { _promptClosed = true; RaisePrompt(); });
    void RaisePrompt() { Raise(nameof(PromptVisible)); Raise(nameof(PromptText)); Raise(nameof(Ready)); Raise(nameof(ShowOodleDownload)); RaiseLocks(); }

    // making mappings (acr-mappings, bundled)
    public bool MakingMappings { get; private set { field = value; Raise(); Raise(nameof(CanMakeMappings)); RaiseLocks(); } }
    public string MakeLog { get; private set { field = value; Raise(); Raise(nameof(HasMakeLog)); } } = "";
    public bool HasMakeLog => MakeLog.Length > 0;
    public bool CanMakeMappings => !MakingMappings && !Busy && !Fixes.Busy && _game != null && Oodle != null;
    public ICommand MakeMappingsCommand => new Command(() => _ = MakeMappingsAsync());
    public ICommand StopMappingsCommand => new Command(() => _makeCts?.Cancel());

    // Oodle: downloaded only on the player's click
    public bool DownloadingOodle { get; private set { field = value; Raise(); Raise(nameof(ShowOodleDownload)); } }
    public bool ShowOodleDownload => Oodle == null && !Checking && !DownloadingOodle;
    public string OodleLog { get; private set { field = value; Raise(); Raise(nameof(HasOodleLog)); } } = "";
    public bool HasOodleLog => OodleLog.Length > 0;
    public ICommand DownloadOodleCommand => new Command(() => _ = DownloadOodleAsync());

    // --- settings page ---
    public bool SettingsOpen { get; set { field = value; Raise(); Raise(nameof(MainVisible)); RaisePrompt(); } }
    public bool MainVisible => !SettingsOpen;
    public ICommand ToggleSettingsCommand => new Command(() => SettingsOpen = !SettingsOpen);
    public string UsmapSetting { get; set { field = value; Raise(); } } = "";
    public string OodleSetting { get; set { field = value; Raise(); } } = "";
    public string MappingsToolSetting { get; set { field = value; Raise(); Raise(nameof(ToolFoundText)); } } = "";
    public string ToolFoundText
    {
        get
        {
            var probe = new LauncherSettings { MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null };
            return MappingsMaker.FindTool(probe) is { } f ? L.F("Using {0}", f) : L.T("acr-mappings.exe not found: set its path above.");
        }
    }
    public IReadOnlyList<string> Languages { get; } = L.MergerLanguages.Select(l => l.Name).ToList();
    public string Language
    {
        get;
        set
        {
            if (field == value) return;
            var first = field == null;
            field = value;
            Raise();
            if (first) return;
            var code = L.MergerLanguages.FirstOrDefault(l => l.Name == value).Code;
            EditSettings(s => s.Language = code == "en" ? null : code);
            Status = L.T("The language changes at the next start.");
        }
    }
    public ICommand SaveSettingsCommand => new Command(() =>
    {
        static string? Clean(string s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim().Trim('"');
        EditSettings(s => { s.Usmap = Clean(UsmapSetting); s.OodleDll = Clean(OodleSetting); s.MappingsTool = Clean(MappingsToolSetting); });
        _ = CheckToolsAsync();
    });
    public ICommand FindAgainCommand => new Command(() =>
    {
        EditSettings(s => { s.Usmap = null; s.OodleDll = null; });
        _ = CheckToolsAsync(searchAgain: true);
    });

    /// <summary>The settings file is ACR Launcher's too: read it fresh, change only what this tool sets, write it back
    /// (never a stale copy over what the launcher saved meanwhile).</summary>
    void EditSettings(Action<LauncherSettings> change)
    {
        var s = LauncherSettings.Load();
        change(s);
        try { s.Save(); } catch (Exception ex) { Status = L.F("Could not save settings: {0}", ex.Message); }
        _settings = s;
    }

    // --- mods made for an older version of the game, fixed by themselves (ACR Launcher's mod fixes) ---
    public FixesViewModel Fixes { get; }

    /// <summary>After a scan, or once the mappings are there: mods not checked for this build get their fixes.</summary>
    void CheckFixes(IReadOnlyList<PakMod> mods)
    {
        if (_game is { } g && !GameRunning) _ = Fixes.CheckAsync(g, mods, Usmap, Oodle);
    }

    // --- the merge ---
    public bool Busy { get; private set { field = value; Raise(); RaiseBanner(); RaiseLocks(); } }
    public bool Done { get; private set { field = value; Raise(); RaiseBanner(); } }
    public string Progress { get; private set { field = value; Raise(); } } = "";
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    public string PercentText => $"{Percent:0} %";
    public string ResultText { get; private set { field = value; Raise(); } } = "";
    public bool ResultOk { get; private set { field = value; Raise(); } }
    public bool ShowReport => File.Exists(TableMods.ReportPath) && !Busy;

    public bool NeedsMerge => _status is { NeedsMerge: true };
    /// <summary>The red frame: something to do before playing.</summary>
    public bool Alert => !Busy && (Done ? !ResultOk : NeedsMerge);
    public bool Urgent => !Busy && !Done && _status?.Need is TableMods.Need.GameUpdated or TableMods.Need.NotMerged;
    public bool Offer => !Busy && !Done && NeedsMerge;
    public bool Idle => !Busy && !Done && !NeedsMerge;
    public bool CanMergeAgain => Idle && _status is { Mods.Count: > 0 };
    /// <summary>The merge box: hidden when the tables are up to date or nothing needs merging (the side panel says so).</summary>
    public bool BannerVisible => !Idle || _game == null || _status == null;
    public bool CanMerge => Ready && !GameRunning && !MakingMappings && !Fixes.Busy;

    public string Title => Busy ? L.T("Merging the tables…")
        : Done ? (ResultOk ? L.T("Tables merged") : L.T("Tables not merged"))
        : _game == null ? L.T("Assetto Corsa Rally not found")
        : _status == null ? L.T("Reading the mods…")
        : _status.Need switch
        {
            TableMods.Need.GameUpdated => L.T("The game was updated: merge the mods' tables before you play"),
            TableMods.Need.NotMerged => L.T("Some mods replace the game's tables: merge them before you play"),
            TableMods.Need.ModsChanged => L.T("Mods with game tables changed: merge the tables again"),
            TableMods.Need.OwnPakLeft => L.T("The launcher's merged tables are no longer needed"),
            TableMods.Need.LauncherUpdated => L.T("The launcher merges tables better now: merge them again"),
            _ => _status.Mods.Count > 0 ? L.T("Tables up to date") : L.T("Nothing to merge"),
        };

    public string Text
    {
        get
        {
            if (Busy) return Progress;
            if (Done) return ResultText;
            if (_game == null) return L.T("No Steam install of the game was found. Start the tool with --game \"<game folder>\".");
            if (_status == null) return "";
            var mods = string.Join(", ", _status.Mods.Select(m => m.Mod.Name));
            var text = _status.Need switch
            {
                TableMods.Need.GameUpdated => L.F("These mods ship whole copies of game tables made for an older version: {0}. In game they hide what the update added or renamed (missing cars, setups, events). Merging builds one pak with the current game's tables plus each mod's own rows.", mods),
                TableMods.Need.NotMerged => L.F("These mods ship whole copies of game tables: {0}. Two such mods, or a mod made for an older version, hide each other's rows or the game's. Merging builds one pak with the current game's tables plus each mod's own rows.", mods),
                TableMods.Need.ModsChanged => L.F("A mod with game tables was switched on, off or changed since the last merge: {0}.", mods),
                TableMods.Need.OwnPakLeft => L.T("No switched-on mod ships game tables any more, but the merged pak still overrides them. Merging removes it."),
                TableMods.Need.LauncherUpdated => L.F("The merged pak was made by an older version of the launcher, which dropped some of these mods' rows (stages added by a mod, for example): {0}.", mods),
                _ => _status.Mods.Count > 0 ? L.F("The merged pak matches this game build and these mods: {0}. The game is safe to launch.", mods)
                    : L.T("No switched-on mod ships copies of the game's tables."),
            };
            if (NeedsMerge && !Ready) text += " " + L.T("Map the game first (Settings).");
            if (NeedsMerge && GameRunning) text += " " + L.T("Close the game to merge.");
            return text;
        }
    }

    public string MergeLabel => _status?.Need == TableMods.Need.OwnPakLeft ? L.T("Remove it") : L.T("Merge tables");

    void RaiseBanner()
    {
        foreach (var p in new[] { nameof(NeedsMerge), nameof(Alert), nameof(Urgent), nameof(Offer), nameof(Idle), nameof(CanMergeAgain), nameof(BannerVisible),
                     nameof(Title), nameof(Text), nameof(MergeLabel), nameof(ShowReport), nameof(StateText), nameof(StateDetail) })
            Raise(p);
    }

    void RaiseLocks()
    {
        Raise(nameof(CanSwitch)); Raise(nameof(CanMerge)); Raise(nameof(CanMakeMappings)); Raise(nameof(Text));
    }

    public ICommand MergeCommand => new Command(() => _ = MergeAsync());
    public ICommand StopCommand => new Command(() => _mergeCts?.Cancel());
    public ICommand OkayCommand => new Command(() => { Done = false; ResultText = ""; });
    public ICommand OpenReportCommand => new Command(() => Open(TableMods.ReportPath));
    public ICommand RefreshCommand => new Command(() => _ = RefreshAsync());
    public ICommand OpenModsCommand => new Command(() =>
    {
        if (_game == null) return;
        Directory.CreateDirectory(_game.ModsDir);
        Open(_game.ModsDir);
    });
    public ICommand OpenRepoCommand => new Command(() => { if (RepoUrl is { Length: > 0 } u) Open(u); });
    public bool HasRepo => RepoUrl is { Length: > 0 };

    static void Open(string target)
    {
        if (!target.StartsWith("http", StringComparison.OrdinalIgnoreCase) && !File.Exists(target) && !Directory.Exists(target)) return;
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    // --- side panel: the merged pak ---
    public string StateText => _status == null ? "" : _status.Need switch
    {
        TableMods.Need.None when _status.OwnPakPresent => L.T("Up to date"),
        TableMods.Need.None => L.T("Not needed"),
        TableMods.Need.NotMerged => L.T("Not merged"),
        TableMods.Need.OwnPakLeft => L.T("No longer needed"),
        _ => L.T("Out of date"),
    };
    public string StateDetail
    {
        get
        {
            if (TableMods.LoadState() is not { } st || st.Created == default) return L.T("Never merged on this PC.");
            return L.F("Last merge {0:g}, build {1}", st.Created, st.BuildId) + " · " +
                   L.N(st.Tables.Count, "{0} table", "{0} tables") + " · " + L.N(st.Mods.Count, "{0} mod", "{0} mods");
        }
    }

    // --- the mods ---
    public ObservableCollection<ModItem> Mods { get; } = [];
    public string ModsHeader => L.F("PAK MODS · {0} ON / {1}", Mods.Count(m => m.Enabled), Mods.Count);
    public bool NoMods => Mods.Count == 0 && _game != null;
    public bool CanSwitch => !Busy && !GameRunning && !MakingMappings && !Fixes.Busy;
    public string SwitchHint => GameRunning ? L.T("Close the game to switch mods on or off.") : "";

    internal void Switch(ModItem item, bool on)
    {
        if (_game == null || !CanSwitch) { item.Refresh(); return; }
        try
        {
            ModStore.SetEnabled(_game, item.Mod, on);
            Status = (on ? L.F("{0} switched on.", item.Name) : L.F("{0} switched off.", item.Name)) +
                     (item.HasTables ? " " + L.T("It ships game tables: merge them again.") : "");
        }
        catch (Exception ex) { Status = ex.Message; }
        _ = RefreshAsync();
    }

    // --- start, refresh ---
    async Task StartAsync()
    {
        _game = GameLocator.Find(_gameArg);
        Raise(nameof(GameFound)); Raise(nameof(BuildText)); RaiseBanner();
        if (_game == null) { Status = L.T("Game not found."); return; }
        await Task.WhenAll(RefreshAsync(), CheckToolsAsync());
    }

    /// <summary>Scans the mods again and checks what needs merging (also when the window comes back to the front: the
    /// launcher, or the player by hand, may have changed things).</summary>
    public async Task RefreshAsync()
    {
        if (_refreshing || Busy) return;
        _refreshing = true;
        try
        {
            var fresh = GameLocator.Find(_gameArg);
            if (fresh != null && fresh.BuildId != _game?.BuildId)
            {
                _game = fresh;
                Raise(nameof(BuildText));
                _ = CheckToolsAsync(); // a new build needs its own mappings
            }
            if (_game is not { } g) return;
            var (scan, mods, tables, status) = await Task.Run(() =>
            {
                var scan = ModScanner.ScanAll(g);
                var all = scan.Where(m => !TableMods.IsOwn(m)).ToList();
                var t = TableMods.Find(g, all).ToDictionary(x => x.Mod.Id, x => x.Tables.Count, StringComparer.OrdinalIgnoreCase);
                return (scan, all, t, TableMods.Check(g, scan));
            });
            _status = status;
            Mods.Clear();
            foreach (var m in mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
                Mods.Add(new ModItem(this, m, tables.GetValueOrDefault(m.Id)));
            Raise(nameof(ModsHeader)); Raise(nameof(NoMods));
            RaiseBanner();
            CheckFixes(scan);
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        finally { _refreshing = false; }
    }

    /// <summary>The saved mappings and Oodle if they still read this build, else a search of this PC (as the launcher does).</summary>
    async Task CheckToolsAsync(bool searchAgain = false)
    {
        if (_game is not { } g || Checking) return;
        Checking = true;
        try
        {
            var s = LauncherSettings.Load();
            var (usmap, oodle) = await Task.Run(() =>
            {
                var u = ContentReader.ResolveUsmap(s.Usmap, g.BuildId);
                var o = s.OodleDll;
                if (!searchAgain && u != null && o != null && File.Exists(o))
                {
                    using var r = new ContentReader(g, u, o, ContentPaths.ImageCache);
                    if (r.CheckStock().ok) return (u, o);
                }
                var found = ToolsLocator.Discover(g, s, m => Dispatcher.UIThread.Post(() => Status = m), ignoreSettings: u != null || searchAgain);
                return (found.Usmap, found.Oodle);
            });
            _settings = s;
            Usmap = usmap;
            Oodle = oodle;
            UsmapSetting = s.Usmap ?? ""; OodleSetting = s.OodleDll ?? "";
            Status = Ready ? L.T("Mappings and Oodle read this game build.") : Oodle == null ? L.T("No Oodle runtime found.") : L.T("No mappings for this game build.");
            // the mappings may just have been found or made: mods waiting for their check get it now
            if (Usmap != null) CheckFixes(await Task.Run(() => ModScanner.ScanAll(g)));
        }
        catch (Exception ex) { Status = L.F("Error: {0}", ex.Message); }
        finally { Checking = false; }
    }

    async Task MakeMappingsAsync()
    {
        if (_game is not { } g || MakingMappings || Busy) return;
        EditSettings(s => s.MappingsTool = MappingsToolSetting.Trim().Trim('"') is { Length: > 0 } t ? t : null);
        var tool = MappingsMaker.FindTool(_settings);
        if (tool == null) { MakeLog = L.T("acr-mappings.exe not found: set its path above."); return; }
        MakingMappings = true;
        _makeCts = new CancellationTokenSource();
        MakeLog = L.T("Starting…");
        try
        {
            var s = LauncherSettings.Load();
            var r = await MappingsMaker.MakeAsync(g, s, tool, m => Dispatcher.UIThread.Post(() => MakeLog = m), force: true,
                allowBuildMismatch: true, ct: _makeCts.Token);
            MakeLog = r.Message;
            _settings = s;
        }
        catch (OperationCanceledException) { MakeLog = L.T("Stopped."); }
        catch (Exception ex) { MakeLog = L.F("Error: {0}", ex.Message); }
        finally { MakingMappings = false; _makeCts.Dispose(); _makeCts = null; }
        await CheckToolsAsync();
        if (Ready) MakeLog = "";
    }

    async Task DownloadOodleAsync()
    {
        if (DownloadingOodle) return;
        DownloadingOodle = true;
        OodleLog = L.T("Downloading Oodle from the OodleUE project on GitHub…");
        try
        {
            var s = LauncherSettings.Load();
            var (ok, message) = await ToolsLocator.DownloadOodleAsync(s);
            OodleLog = message;
            if (!ok) return;
            _settings = s;
        }
        finally { DownloadingOodle = false; }
        await CheckToolsAsync();
    }

    async Task MergeAsync()
    {
        if (_game is not { } g || Busy || Fixes.Busy) return;
        Done = false;
        if (GameRunning || GameProcess.IsRunning()) { Finish(false, L.T("Close the game first: the merged pak is written into its mods folder.")); return; }
        if (Usmap == null) { Finish(false, L.T("This game build has no mappings yet: make them first (Settings → Make mappings), then merge.")); return; }
        var retoc = TableMerge.FindRetoc();
        if (retoc == null) { Finish(false, L.T("tools\\retoc\\retoc.exe is missing next to the tool.")); return; }

        _mergeCts = new CancellationTokenSource();
        Percent = 0;
        Progress = L.T("Starting…");
        Busy = true;
        try
        {
            var r = await TableMerge.RunAsync(g, Usmap, retoc, s => Dispatcher.UIThread.Post(() => { Progress = s; Raise(nameof(Text)); }),
                _mergeCts.Token, f => Dispatcher.UIThread.Post(() => Percent = f * 100));
            if (r.Ok) Percent = 100;
            Finish(r.Ok, r.Ok ? L.T("The game is safe to launch.") : r.Summary);
        }
        catch (OperationCanceledException) { Finish(false, L.T("Stopped: nothing was written in the game.")); }
        catch (Exception ex) { Finish(false, L.F("Merge failed, nothing written in the game: {0}", ex.Message)); }
        finally
        {
            Busy = false;
            _mergeCts.Dispose(); _mergeCts = null;
        }
        await RefreshAsync();
    }

    void Finish(bool ok, string text)
    {
        ResultOk = ok;
        ResultText = text;
        Done = true;
    }
}
