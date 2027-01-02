using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>
/// Mods that ship their own copies of the game's tables, when the launcher's merged pak is missing or out of date (above
/// all: the game was updated). It is built (<see cref="TableMerge"/>) by itself when a start is clicked, the game starting
/// after it; the mods pages say so and offer it at once, and so does Home when mods hide each other's rows (a player who starts
/// the game from Steam or ACR Daily would never have them merged). The box shows over every page only while it works and after it.
/// </summary>
public sealed class TablesViewModel(Func<GameInstall?> game, Func<bool> gameRunning, ContentViewModel content,
    LauncherSettings settings, Action modsChanged) : Observable
{
    TableMods.Status? _status;
    bool _hidden;          // "Not now": until the state changes
    TableMods.Need _hiddenFor;
    CancellationTokenSource? _cts;

    public bool Visible => Busy || Done || ((OnModsPage || OnHome && ModsMayHide) && _status is { NeedsMerge: true } && !(_hidden && _hiddenFor == _status.Need));
    /// <summary>A mods page is open: where the merge to come is told of.</summary>
    public bool OnModsPage { get; set { field = value; Raise(nameof(Visible)); } }
    public bool OnHome { get; set { field = value; Raise(nameof(Visible)); } }
    public bool Busy { get; private set { field = value; Raise(); RaiseAll(); } }
    public bool Done { get; private set { field = value; Raise(); RaiseAll(); } }
    public bool Offer => !Busy && !Done;
    public string Progress { get; private set { field = value; Raise(); } } = "";
    /// <summary>0…100, for the progress bar.</summary>
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    public string PercentText => $"{Percent:0} %";
    public string ResultText { get; private set { field = value; Raise(); } } = "";
    public bool ResultOk { get; private set { field = value; Raise(); } }
    /// <summary>The report is worth opening: a failure, or things to check.</summary>
    public bool ShowReport { get; private set { field = value; Raise(); } }

    /// <summary>A start was clicked: the game starts when this ends, or at once with Stop.</summary>
    public bool LaunchWaiting { get; set { field = value; RaiseAll(); } }
    public string StopText => LaunchWaiting ? L.T("Start the game now") : L.T("Stop");

    public string Title => Busy ? (LaunchWaiting ? L.T("Merging the tables… The game starts when it's done.") : L.T("Merging the tables…"))
        : Done ? (ResultOk ? L.T("Tables merged") : _dailyBusy ? L.T("ACR Daily is busy") : _launchHeld ? L.T("Tables not merged, so the game wasn't started. Start it again to play without them.") : L.T("Tables not merged"))
        : _status?.Need == TableMods.Need.OwnPakLeft ? L.T("The launcher's merged tables are no longer needed")
        : L.T("Start the game with Launch, or press Merge now first");

    public string Text
    {
        get
        {
            if (_status == null) return "";
            var mods = string.Join(", ", _status.Mods.Select(m => m.Mod.Name));
            return _status.Need switch
            {
                TableMods.Need.GameUpdated => L.F("These mods ship whole copies of game tables made for an older version: {0}. In game they hide what the update added or renamed (missing cars, setups, events). Merging builds one pak with the current game's tables plus each mod's own rows.", mods),
                TableMods.Need.NotMerged => L.F("These mods ship whole copies of game tables: {0}. Two such mods, or a mod made for an older version, hide each other's rows or the game's. Merging builds one pak with the current game's tables plus each mod's own rows.", mods),
                TableMods.Need.ModsChanged => L.F("A mod with game tables was switched on, off or changed since the last merge: {0}.", mods)
                    + " " + L.T("Until the next merge the game shows the old lists: stages and cars added since are missing in its menu."),
                TableMods.Need.OwnPakLeft => L.T("No switched-on mod ships game tables any more, but the merged pak still overrides them. Merging removes it."),
                TableMods.Need.LauncherUpdated => L.F("The merged pak was made by an older version of the launcher, which dropped some of these mods' rows (stages added by a mod, for example): {0}.", mods),
                TableMods.Need.StagesWithoutEntry => L.F("These mods bring stages: {0}. Merging makes a menu entry for those that have none, so that the game lists them.", string.Join(", ", _status.NewStages)),
                TableMods.Need.StagesChanged => L.F("The launcher made the menu entries of these stages, and they are out of date: {0}.", string.Join(", ", _status.MadeStages)),
                _ => "",
            };
        }
    }

    public string MergeLabel => _status?.Need == TableMods.Need.OwnPakLeft ? L.T("Remove it") : L.T("Merge now");

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(Visible), nameof(StopText), nameof(Offer), nameof(Title), nameof(Text), nameof(MergeLabel) }) Raise(p);
    }

    /// <summary>Re-reads what needs merging (after a scan of the mods). Runs off the UI thread: it reads the game's tocs.</summary>
    public Task CheckAsync(IReadOnlyList<PakMod> mods) => Checked = ReadAsync(mods);
    /// <summary>The last <see cref="CheckAsync"/>, for a start that has to know its answer.</summary>
    public Task Checked { get; private set; } = Task.CompletedTask;

    async Task ReadAsync(IReadOnlyList<PakMod> mods)
    {
        if (game() is not { } g || Busy) return;
        try
        {
            var st = await Task.Run(() => TableMods.Check(g, mods));
            _status = st;
            if (_hidden && _hiddenFor != st.Need) _hidden = false;
        }
        catch { _status = null; }
        RaiseAll();
    }

    /// <summary>What was merged for, this session: a merge that failed isn't made again by itself.</summary>
    readonly HashSet<string> _tried = [];
    string Wanted(GameInstall g, TableMods.Status st) => $"{g.BuildId}|{st.Need}|{ContentReader.ResolveUsmap(settings.Usmap, g.BuildId)}|"
        + string.Join(",", st.Mods.Select(m => m.Mod.Id + ":" + m.Fingerprint)) + "|" + string.Join(",", st.NewStages.Concat(st.MadeStages));
    bool _launchHeld, _hold;
    bool _dailyBusy;    // that start waits for ACR Daily
    string? _listsSkip; // ACR Daily isn't asked about these mods: the player didn't want to wait
    string? ListsDue(GameInstall g) => AcrDaily.ListsDue(g) is { } due && due != _listsSkip ? due : null;

    /// <summary>A start was clicked: merges first when the tables need it, and has ACR Daily make its lists right when the
    /// mods changed. False: nothing to do, the game can start.</summary>
    public bool MergeBeforeStart()
    {
        if (game() is not { } g || gameRunning()) return false;
        if (_status is not { NeedsMerge: true } st) return ListsBeforeStart(g);
        if (!OperatingSystem.IsWindows() && TableMerge.FindRetoc() == null) return false; // a Linux package without retoc: nothing to wait for
        if (_tried.Contains(Wanted(g, st))) { _launchHeld = false; Done = false; return ListsBeforeStart(g); }
        Done = false;
        LaunchWaiting = true;
        _ = MergeAsync();
        return true;
    }

    bool ListsBeforeStart(GameInstall g)
    {
        if (ListsDue(g) == null) return false;
        Done = false;
        LaunchWaiting = true;
        _ = MergeAsync(listsOnly: true);
        return true;
    }

    /// <summary>Several mods ship their own tables and they aren't merged: the game may not show every mod's cars.</summary>
    public bool ModsMayHide => (OperatingSystem.IsWindows() || TableMerge.FindRetoc() != null) && _status is { NeedsMerge: true, Mods.Count: > 1 };

    /// <summary>The merge a start waited for failed (it wasn't stopped by the user): that start doesn't go. Says so once.</summary>
    public bool TakeHold() { var h = _hold; _hold = false; return h; }

    public ICommand MergeCommand => new Command(() => _ = MergeAsync());
    public ICommand NotNowCommand => new Command(() => { _hidden = true; _hiddenFor = _status?.Need ?? TableMods.Need.None; RaiseAll(); });
    public ICommand CancelCommand => new Command(() => _cts?.Cancel());
    public ICommand DismissCommand => new Command(() => { _launchHeld = false; Done = false; ShowReport = false; ResultText = ""; });
    public ICommand OpenReportCommand => new Command(() =>
    {
        if (File.Exists(TableMods.ReportPath))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TableMods.ReportPath) { UseShellExecute = true });
    });

    async Task MergeAsync(bool listsOnly = false)
    {
        if (game() is not { } g || Busy) return;
        _hold = _launchHeld = _dailyBusy = false;
        if (gameRunning()) { Finish(false, L.T("Close the game first: the merged pak is written into its mods folder.")); return; }
        var wanted = _status == null ? "" : Wanted(g, _status);
        if (!listsOnly) _tried.Add(wanted);
        var usmap = ContentReader.ResolveUsmap(settings.Usmap, g.BuildId);
        if (usmap == null && !listsOnly) { Finish(false, L.T("This game build has no mappings yet: make them first (Settings → Make mappings), then merge.")); return; }
        var retoc = TableMerge.FindRetoc();
        if (retoc == null && !listsOnly) { Finish(false, L.T("tools\\retoc\\retoc.exe is missing next to the launcher.")); return; }

        _cts = new CancellationTokenSource();
        Percent = 0;
        Busy = true;
        Progress = L.T("Starting…");
        try
        {
            await content.ReleaseFilesAsync(); // the content reader keeps containers open, ours included
            Task<TableMerge.Report> MergeNow() => Run(g, usmap!, retoc!, s => Dispatcher.UIThread.Post(() => Progress = s), _cts.Token,
                f => Dispatcher.UIThread.Post(() => Percent = f * 100));
            var r = listsOnly ? new TableMerge.Report { Ok = true } : await MergeNow();
            if (r.Ok) Percent = 100;
            if (r.Ok && ListsDue(g) != null)
            {
                Progress = L.T("ACR Daily is updating its lists…");
                (_dailyBusy, var again) = await DailyLists.UpdateAsync(g, usmap == null || retoc == null ? null : MergeNow, _cts.Token);
                r = again ?? r;
                if (_dailyBusy) { Finish(false, L.T("ACR Daily is open and busy, so its lists couldn't be updated. Wait for it to finish, then start the game again.")); return; }
                _listsSkip = AcrDaily.ListsDue(g); // it saw the game running, say: the start isn't held for that
            }
            Finish(r.Ok, r.Ok ? L.T("The game is safe to launch.") : r.Summary, showReport: !r.Ok);
        }
        catch (OperationCanceledException) when (_cts.IsCancellationRequested) { Finish(false, L.T("Stopped.")); }
        catch (Exception ex) { Finish(false, L.F("Merge failed, nothing written in the game: {0}", ex.Message)); }
        finally
        {
            var stopped = _cts.IsCancellationRequested && !ResultOk;
            _cts.Dispose(); _cts = null;
            if (stopped) { _hold = _launchHeld = false; _listsSkip = AcrDaily.ListsDue(g); }
            if (stopped && !LaunchWaiting) _tried.Remove(wanted);
            // the game is starting: no box over it when all went well or the merge was stopped for it
            if (LaunchWaiting && (ResultOk || stopped)) Done = false;
            Busy = false; // this starts the waiting game
            modsChanged(); // rescans the mods (the merged pak shows up there) and checks again
        }
    }

    /// <summary>The merge itself.</summary>
    readonly Merger Run = TableMerge.RunAsync;
    delegate Task<TableMerge.Report> Merger(GameInstall game, string usmap, string retoc, Action<string> say, CancellationToken ct, Action<double>? progress);

    void Finish(bool ok, string text, bool showReport = false)
    {
        _hold = _launchHeld = LaunchWaiting && !ok;
        ResultOk = ok;
        ResultText = text;
        ShowReport = showReport && File.Exists(TableMods.ReportPath);
        Done = true;
    }
}
