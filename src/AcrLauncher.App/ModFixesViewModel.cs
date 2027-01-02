using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>
/// Mods made for an older version of the game, brought up to this one (<see cref="ModConvert"/>). Runs by itself
/// whenever a switched-on mod hasn't been checked for this build (after an update, a new or changed mod) and the game
/// is closed; the box shows only while it works, and after it when it fixed something or something needs a look.
/// </summary>
public sealed class ModFixesViewModel(Func<GameInstall?> game, Func<bool> gameRunning, ContentViewModel content,
    LauncherSettings settings, Action modsChanged) : Observable
{
    ModFixes.Status? _status;
    CancellationTokenSource? _cts;
    /// <summary>What was run for (mods to check, stale fixes) this session: a run that fails isn't started again by itself.</summary>
    readonly HashSet<string> _tried = [];
    string? _runKey;

    public bool Visible => Busy || Done;
    public bool Busy { get; private set { field = value; Raise(); RaiseAll(); } }
    public bool Done { get; private set { field = value; Raise(); RaiseAll(); } }
    public string Progress { get; private set { field = value; Raise(); } } = "";
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    public string PercentText => $"{Percent:0} %";
    public string ResultText { get; private set { field = value; Raise(); } } = "";
    public bool ResultOk { get; private set { field = value; Raise(); } }
    public bool ShowReport { get; private set { field = value; Raise(); } }
    /// <summary>A failed run: offered again by hand.</summary>
    public bool CanRetry => Done && !ResultOk;

    /// <summary>Launch was clicked meanwhile: the game starts when this ends, or at once with Stop.</summary>
    public bool LaunchWaiting { get; set { field = value; Raise(); RaiseAll(); } }
    public string StopText => LaunchWaiting ? L.T("Start the game now") : L.T("Stop");

    public string Title => Busy && LaunchWaiting ? L.T("Checking mods for this version of the game… The game starts when it's done.")
        : Busy ? L.T("Checking mods for this version of the game…")
        : ResultOk ? L.T("Mods updated for this version of the game") : L.T("Mods not updated");

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(Visible), nameof(Title), nameof(CanRetry), nameof(StopText) }) Raise(p);
    }

    /// <summary>Re-reads what needs checking (after a scan of the mods) and starts the run when it can.</summary>
    public async Task CheckAsync(IReadOnlyList<PakMod> mods)
    {
        if (game() is not { } g || Busy) return;
        // work files a run left when the launcher was closed or killed during it: on a drive that can't hard-link
        // they are real copies of the game's containers (players found hundreds of GB there)
        // (only this job's own folder: the table merge and pacenotes clear theirs when they run)
        if (!_leftoversCleared)
        {
            _leftoversCleared = true;
            // (hard links in it: deleting one never touches the game's own file)
            await Task.Run(() => { try { TableMerge.DeleteDir(Path.Combine(g.Root, "AcrLauncher-fixwork")); } catch { } });
            if (Busy) return; // a run started meanwhile
        }
        try { _status = await Task.Run(() => ModCheckGuard.Without(ModFixes.Check(g, mods), g.BuildId)); }
        catch { _status = null; }
        if (ClosedIn is { } name && _status is not { NeedsRun: true }) // else after that run, which would clear it
        {
            ClosedIn = null;
            Finish(false, L.F("The launcher closed while it checked {0}, so it now leaves that mod as it is. The mod can still be used.", name));
        }
        // no mappings for this build yet: the launcher makes them (its own notice); the content reload after that checks again
        if (ContentReader.ResolveUsmap(settings.Usmap, g.BuildId) is not { } usmap) return;
        // this build's stock cars, on record for the next update (the paks are replaced then): mod cars follow their changes
        try { await Task.Run(() => StockCars.Ensure(g, usmap, settings.OodleDll)); } catch { }
        if (_status is not { NeedsRun: true } st || gameRunning()) return;
        var key = g.BuildId + "|" + string.Join(",", st.Mods.Select(m => m.Id + ":" + ModFixes.Fingerprint(m))) + "|" + string.Join(",", st.Stale.Select(f => f.Id));
        if (!_tried.Add(key)) return;
        _runKey = key;
        await RunAsync(quietWhenNothing: true);
    }

    /// <summary>Checks the player stopped this session (kept in <see cref="_tried"/> until now).</summary>
    readonly HashSet<string> _stopped = [];
    bool _leftoversCleared;

    /// <summary>The game closed: a check the player stopped may run by itself again.</summary>
    public void AllowAgain()
    {
        foreach (var k in _stopped) _tried.Remove(k);
        _stopped.Clear();
    }

    /// <summary>The mod whose check the launcher crashed in last time (<see cref="ModCheckGuard"/>), until it was said.</summary>
    public static string? ClosedIn { get; set; }

    public ICommand RetryCommand => new Command(() => { ModCheckGuard.TryAgain(); _ = RunAsync(quietWhenNothing: false); });
    public ICommand CancelCommand => new Command(() => _cts?.Cancel());
    public ICommand DismissCommand => new Command(() => { Done = false; ShowReport = false; ResultText = ""; });
    public ICommand OpenReportCommand => new Command(() =>
    {
        if (File.Exists(ModFixes.ReportPath))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ModFixes.ReportPath) { UseShellExecute = true });
    });

    /// <param name="quietWhenNothing">a run by itself that only finds mods made for this version says nothing.</param>
    async Task RunAsync(bool quietWhenNothing)
    {
        if (game() is not { } g || Busy) return;
        Done = false;
        if (gameRunning()) { Finish(false, L.T("Close the game first: the mod fixes are written into its mods folder.")); return; }
        var usmap = ContentReader.ResolveUsmap(settings.Usmap, g.BuildId);
        // no mappings for this build yet: the launcher makes them (its own notice), and this runs again once they're there
        if (usmap == null) { if (!quietWhenNothing) Finish(false, L.T("This game build has no mappings yet: make them first (Settings → Make mappings).")); return; }
        var retoc = TableMerge.FindRetoc();
        if (retoc == null) { Finish(false, L.T("tools\\retoc\\retoc.exe is missing next to the launcher.")); return; }

        _cts = new CancellationTokenSource();
        Percent = 0;
        Busy = true;
        Progress = L.T("Starting…");
        TableMerge.Report? r = null;
        bool stopped = false, forLaunch = false;
        try
        {
            await content.ReleaseFilesAsync(); // the content reader keeps containers open, the fixes included
            r = await ModConvert.RunAsync(g, usmap, retoc, s => Dispatcher.UIThread.Post(() => Progress = s), _cts.Token,
                f => Dispatcher.UIThread.Post(() => Percent = f * 100), settings.OodleDll);
        }
        catch (Exception ex) { r = null; Finish(false, L.F("Mod check failed, nothing written in the game: {0}", ex.Message)); }
        finally
        {
            stopped = _cts.IsCancellationRequested;
            forLaunch = LaunchWaiting; // read before Busy goes off: that starts the waiting game and clears it
            _cts.Dispose(); _cts = null;
            Busy = false;
        }
        if (stopped)
        {
            // nothing was written. Checked again when the game closes (AllowAgain), at the next start, or with Retry:
            // not at the rescan just below, which started the stopped check all over again ("Stop doesn't stop")
            if (_runKey != null) _stopped.Add(_runKey);
            _runKey = null;
            if (forLaunch) { Done = false; modsChanged(); return; } // the game is starting: no banner over it
        }
        _runKey = null;
        if (r != null)
        {
            var fixedSome = r.Lines.Any(l => l.Contains(" rewritten for this build in ", StringComparison.Ordinal));
            if (r.Ok && !fixedSome && r.Problems.Count == 0 && quietWhenNothing) Done = false;
            else Finish(r.Ok, r.Summary, showReport: !r.Ok || r.Problems.Count > 0);
        }
        modsChanged(); // rescans the mods (the fixes show up there) and reloads the content
    }

    void Finish(bool ok, string text, bool showReport = false)
    {
        ResultOk = ok;
        ResultText = text;
        ShowReport = showReport && File.Exists(ModFixes.ReportPath);
        Done = true;
    }
}
