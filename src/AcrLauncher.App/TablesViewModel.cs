using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Threading;

namespace AcrLauncher.App;

/// <summary>
/// The warning shown over every page when mods ship their own copies of the game's tables and the launcher's merged
/// pak is missing or out of date (above all: the game was updated). "Merge tables" builds it (<see cref="TableMerge"/>).
/// </summary>
public sealed class TablesViewModel(Func<GameInstall?> game, Func<bool> gameRunning, ContentViewModel content,
    LauncherSettings settings, Action modsChanged) : Observable
{
    TableMods.Status? _status;
    bool _hidden;          // "Not now": until the state changes
    TableMods.Need _hiddenFor;
    CancellationTokenSource? _cts;

    public bool Visible => Busy || Done || (_status is { NeedsMerge: true } && !(_hidden && _hiddenFor == _status.Need));
    /// <summary>The loud one: an update made the mods' copies stale.</summary>
    public bool Urgent => _status?.Need is TableMods.Need.GameUpdated or TableMods.Need.NotMerged && !Done && !Busy;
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

    public string Title => Busy ? L.T("Merging the tables…")
        : Done ? (ResultOk ? L.T("Tables merged") : L.T("Tables not merged"))
        : _status?.Need switch
    {
        TableMods.Need.GameUpdated => L.T("The game was updated: merge the mods' tables before you play"),
        TableMods.Need.NotMerged => L.T("Some mods replace the game's tables: merge them before you play"),
        TableMods.Need.ModsChanged => L.T("Mods with game tables changed: merge the tables again"),
        TableMods.Need.OwnPakLeft => L.T("The launcher's merged tables are no longer needed"),
        TableMods.Need.LauncherUpdated => L.T("The launcher merges tables better now: merge them again"),
        _ => L.T("Merged tables"),
    };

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
                TableMods.Need.ModsChanged => L.F("A mod with game tables was switched on, off or changed since the last merge: {0}.", mods),
                TableMods.Need.OwnPakLeft => L.T("No switched-on mod ships game tables any more, but the merged pak still overrides them. Merging removes it."),
                TableMods.Need.LauncherUpdated => L.F("The merged pak was made by an older version of the launcher, which dropped some of these mods' rows (stages added by a mod, for example): {0}.", mods),
                _ => "",
            };
        }
    }

    public string MergeLabel => _status?.Need == TableMods.Need.OwnPakLeft ? L.T("Remove it") : L.T("Merge tables");

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(Visible), nameof(Urgent), nameof(Offer), nameof(Title), nameof(Text), nameof(MergeLabel) }) Raise(p);
    }

    /// <summary>Re-reads what needs merging (after a scan of the mods). Runs off the UI thread: it reads the game's tocs.</summary>
    public async Task CheckAsync(IReadOnlyList<PakMod> mods)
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

    public ICommand MergeCommand => new Command(() => _ = MergeAsync());
    public ICommand NotNowCommand => new Command(() => { _hidden = true; _hiddenFor = _status?.Need ?? TableMods.Need.None; RaiseAll(); });
    public ICommand CancelCommand => new Command(() => _cts?.Cancel());
    public ICommand DismissCommand => new Command(() => { Done = false; ShowReport = false; ResultText = ""; });
    public ICommand OpenReportCommand => new Command(() =>
    {
        if (File.Exists(TableMods.ReportPath))
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(TableMods.ReportPath) { UseShellExecute = true });
    });

    async Task MergeAsync()
    {
        if (game() is not { } g || Busy) return;
        if (gameRunning()) { Finish(false, L.T("Close the game first: the merged pak is written into its mods folder.")); return; }
        var usmap = ContentReader.ResolveUsmap(settings.Usmap, g.BuildId);
        if (usmap == null) { Finish(false, L.T("This game build has no mappings yet: make them first (Settings → Make mappings), then merge.")); return; }
        var retoc = TableMerge.FindRetoc();
        if (retoc == null) { Finish(false, L.T("tools\\retoc\\retoc.exe is missing next to the launcher.")); return; }

        _cts = new CancellationTokenSource();
        Percent = 0;
        Busy = true;
        Progress = L.T("Starting…");
        try
        {
            await content.ReleaseFilesAsync(); // the content reader keeps containers open, ours included
            var r = await TableMerge.RunAsync(g, usmap, retoc, s => Dispatcher.UIThread.Post(() => Progress = s), _cts.Token,
                f => Dispatcher.UIThread.Post(() => Percent = f * 100));
            if (r.Ok) Percent = 100;
            Finish(r.Ok, r.Ok ? L.T("The game is safe to launch.") : r.Summary, showReport: !r.Ok);
        }
        catch (Exception ex) { Finish(false, L.F("Merge failed, nothing written in the game: {0}", ex.Message)); }
        finally
        {
            Busy = false;
            _cts.Dispose(); _cts = null;
            modsChanged(); // rescans the mods (the merged pak shows up there) and checks again
        }
    }

    void Finish(bool ok, string text, bool showReport = false)
    {
        ResultOk = ok;
        ResultText = text;
        ShowReport = showReport && File.Exists(TableMods.ReportPath);
        Done = true;
    }
}
