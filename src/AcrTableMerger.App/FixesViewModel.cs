using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrTableMerger.App;

/// <summary>
/// Mods made for an older version of the game, brought up to this one: ACR Launcher's mod fixes (<see cref="ModConvert"/>),
/// same record (mod_fixes.json) and same fix containers (~mods\AcrLauncher Mod Fixes), so either tool sees what the other
/// did. Runs by itself whenever a switched-on mod hasn't been checked for this build (after an update, a new or changed
/// mod) and the game is closed; the box shows only while it works, and after it when it fixed something or something
/// needs a look.
/// </summary>
public sealed class FixesViewModel(Func<bool> blocked, Action changed) : Observable
{
    CancellationTokenSource? _cts;
    /// <summary>What was run for (mods to check, stale fixes) this session: a run that fails isn't started again by itself.</summary>
    readonly HashSet<string> _tried = [];
    string? _runKey;
    GameInstall? _game;
    string? _usmap, _oodle;

    public bool Visible => Busy || Done;
    public bool Busy { get; private set { field = value; Raise(); RaiseAll(); } }
    public bool Done { get; private set { field = value; Raise(); RaiseAll(); } }
    public string Progress { get; private set { field = value; Raise(); } } = "";
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    public string PercentText => $"{Percent:0} %";
    public string ResultText { get; private set { field = value; Raise(); } } = "";
    public bool ResultOk { get; private set { field = value; Raise(); Raise(nameof(Alert)); } }
    public bool ShowReport { get; private set { field = value; Raise(); } }
    /// <summary>A failed run: offered again by hand.</summary>
    public bool CanRetry => Done && !ResultOk;
    public bool Alert => Done && !ResultOk;

    public string Title => Busy ? L.T("Updating mods made for an older version of the game…")
        : ResultOk ? L.T("Mods updated for this version of the game") : L.T("Mods not updated");

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(Visible), nameof(Title), nameof(CanRetry), nameof(Alert) }) Raise(p);
    }

    /// <summary>Re-reads what needs checking (after a scan of the mods) and starts the run when it can.</summary>
    public async Task CheckAsync(GameInstall g, IReadOnlyList<PakMod> mods, string? usmap, string? oodle)
    {
        _game = g; _usmap = usmap; _oodle = oodle;
        // no mappings for this build yet: made first (the tool's own prompt); checked again once they're there
        if (Busy || usmap == null || blocked() || GameProcess.IsRunning()) return;
        ModFixes.Status? st;
        try { st = await Task.Run(() => ModFixes.Check(g, mods)); }
        catch { return; }
        // this build's stock cars, on record for the next update (the paks are replaced then): mod cars follow their changes
        try { await Task.Run(() => StockCars.Ensure(g, usmap, oodle)); } catch { }
        if (st is not { NeedsRun: true }) return;
        var key = g.BuildId + "|" + string.Join(",", st.Mods.Select(m => m.Id + ":" + ModFixes.Fingerprint(m))) + "|" + string.Join(",", st.Stale.Select(f => f.Id));
        if (!_tried.Add(key)) return;
        _runKey = key;
        await RunAsync(quietWhenNothing: true);
    }

    public ICommand RetryCommand => new Command(() => _ = RunAsync(quietWhenNothing: false));
    public ICommand CancelCommand => new Command(() => _cts?.Cancel());
    public ICommand DismissCommand => new Command(() => { Done = false; ShowReport = false; ResultText = ""; });
    public ICommand OpenReportCommand => new Command(() =>
    {
        if (File.Exists(ModFixes.ReportPath))
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(ModFixes.ReportPath) { UseShellExecute = true }); } catch { }
    });

    /// <param name="quietWhenNothing">a run by itself that only finds mods made for this version says nothing.</param>
    async Task RunAsync(bool quietWhenNothing)
    {
        if (_game is not { } g || Busy || blocked()) return;
        Done = false;
        if (GameProcess.IsRunning()) { Finish(false, L.T("Close the game first: the mod fixes are written into its mods folder.")); return; }
        if (_usmap is not { } usmap) { if (!quietWhenNothing) Finish(false, L.T("This game build has no mappings yet: make them first (Settings → Make mappings).")); return; }
        var retoc = TableMerge.FindRetoc();
        if (retoc == null) { Finish(false, L.T("tools\\retoc\\retoc.exe is missing next to the tool.")); return; }

        _cts = new CancellationTokenSource();
        Percent = 0;
        Progress = L.T("Starting…");
        Busy = true;
        TableMerge.Report? r = null;
        bool stopped = false;
        try
        {
            r = await ModConvert.RunAsync(g, usmap, retoc, s => Dispatcher.UIThread.Post(() => Progress = s), _cts.Token,
                f => Dispatcher.UIThread.Post(() => Percent = f * 100), _oodle);
        }
        catch (OperationCanceledException) { r = null; }
        catch (Exception ex) { r = null; Finish(false, L.F("Mod check failed, nothing written in the game: {0}", ex.Message)); }
        finally
        {
            stopped = _cts.IsCancellationRequested;
            _cts.Dispose(); _cts = null;
            Busy = false;
        }
        // stopped: nothing was written; checked again when the game closes (or the next start)
        if (stopped && _runKey != null) _tried.Remove(_runKey);
        _runKey = null;
        if (r != null)
        {
            var fixedSome = r.Lines.Any(l => l.Contains(" rewritten for this build in ", StringComparison.Ordinal));
            if (r.Ok && !fixedSome && r.Problems.Count == 0 && quietWhenNothing) Done = false;
            else Finish(r.Ok, r.Summary, showReport: !r.Ok || r.Problems.Count > 0);
        }
        changed(); // rescans the mods (the fixes show up there)
    }

    void Finish(bool ok, string text, bool showReport = false)
    {
        ResultOk = ok;
        ResultText = text;
        ShowReport = showReport && File.Exists(ModFixes.ReportPath);
        Done = true;
    }
}
