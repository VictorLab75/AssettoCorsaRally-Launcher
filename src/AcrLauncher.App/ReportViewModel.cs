using System.Windows.Input;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>"Report a problem": what the player writes and the logs, sent to the launcher's team on their click only
/// (<see cref="ProblemReport.SendAsync"/>), or made as a zip to hand over. Also offered after a crash.</summary>
public sealed class ReportViewModel(Func<GameInstall?> game, LauncherSettings settings, Action<string> say) : Observable
{
    Action? _closed;
    CancellationTokenSource? _cts;

    public bool IsOpen { get; private set { field = value; Raise(); } }
    public bool Crashed { get; private set { field = value; Raise(); Raise(nameof(Title)); } }
    public string Title => Crashed ? L.T("The launcher closed by itself last time") : L.T("Report a problem");
    public string Note { get; set { field = value; Raise(); } } = "";
    /// <summary>The player's Discord name: a report is only sent with one, so that it can be answered (a zip goes without:
    /// GitHub says who it is from). Kept while the launcher is open, never saved.</summary>
    public string Name { get; set { field = value; Raise(); Raise(nameof(CanSend)); } } = "";
    public bool Busy { get; private set { field = value; Raise(); Raise(nameof(CanSend)); Raise(nameof(CanMakeZip)); } }
    public string? Sent { get; private set { field = value; Raise(); Raise(nameof(IsSent)); Raise(nameof(NotSent)); Raise(nameof(CanSend)); Raise(nameof(CanMakeZip)); Raise(nameof(CloseText)); } }
    public bool IsSent => Sent != null;
    public bool NotSent => Sent == null;
    public bool CanMakeZip => !Busy && Sent == null;
    public bool CanSend => CanMakeZip && !string.IsNullOrWhiteSpace(Name);
    public string CloseText => IsSent ? L.T("Close") : L.T("Cancel");
    public string? Error { get; private set { field = value; Raise(); Raise(nameof(HasError)); } }
    public bool HasError => Error != null;

    /// <param name="closed">runs once the box is closed.</param>
    public void Open(bool crashed = false, Action? closed = null)
    {
        if (IsOpen) return;
        (Crashed, Note, Sent, Error, _closed) = (crashed, "", null, null, closed);
        IsOpen = true;
    }

    public ICommand Close => new Command(() =>
    {
        if (!IsOpen) return;
        _cts?.Cancel();
        IsOpen = false;
        var then = _closed;
        _closed = null;
        then?.Invoke();
    });

    public ICommand Send => new Command(() => _ = SendAsync());
    public ICommand MakeZip => new Command(() => _ = MakeZipAsync());

    async Task SendAsync()
    {
        if (!CanSend) return;
        (Busy, Error) = (true, null);
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var (g, note, name, crashed) = (game(), Note, Name, Crashed);
            var zip = await Task.Run(() => ProblemReport.Make(g, settings, note, name: name));
            var (id, error) = await ProblemReport.SendAsync(zip, note, crashed, cts.Token, name: name);
            if (cts.IsCancellationRequested) return;
            if (id != null) Sent = L.F("Report sent, thank you! Its number: {0}", id);
            else Error = L.F("The report couldn't be sent: {0}", error);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.LogError(ex); Error = L.F("The report couldn't be made: {0}", ex.Message); }
        finally { if (_cts == cts) { _cts = null; Busy = false; } }
    }

    /// <summary>The zip, shown in Explorer, and GitHub's new-issue page opened to attach it.</summary>
    async Task MakeZipAsync()
    {
        if (Busy) return;
        (Busy, Error) = (true, null);
        try
        {
            var (g, note, name) = (game(), Note, Name);
            var zip = await Task.Run(() => ProblemReport.Make(g, settings, note, name: name));
            Shell.Reveal(zip);
            Shell.Open(UpdateCheck.NewIssuePage);
            say(L.F("Report made: {0}. Attach it to the issue page that opened in your browser.", Path.GetFileName(zip)));
            Busy = false;
            Close.Execute(null);
        }
        catch (Exception ex) { App.LogError(ex); Error = L.F("The report couldn't be made: {0}", ex.Message); }
        finally { Busy = false; }
    }
}
