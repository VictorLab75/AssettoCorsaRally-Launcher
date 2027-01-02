using System.Windows.Input;
using AcrLauncher.CarStudio;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>
/// Car Studio as an optional download (<see cref="CarStudioPackage"/>): the box offering it when "Render picture" is
/// clicked without it, and its box in Settings.
/// </summary>
public sealed class CarStudioViewModel(Func<bool> rendering) : Observable
{
    static CarStudioPackage Package => CarStudioPackage.Current;

    CancellationTokenSource? _cts;

    public bool Installed => StudioRunner.Find() != null;
    public bool Missing => !Installed;
    /// <summary>The downloaded one, which Settings can remove (not a folder picked by hand).</summary>
    public bool CanUninstall => !Busy && !Confirming && CarStudioPackage.InstalledId() != null;
    /// <summary>Car Studio is a Windows program.</summary>
    public bool CanDownload => !Busy && Missing && OperatingSystem.IsWindows();
    /// <summary>An earlier download this launcher can't use any more.</summary>
    bool Outdated => CarStudioPackage.InstalledId() is { } id && id != Package.Id;

    public bool Busy { get; private set { field = value; RaiseAll(); } }
    public bool Unpacking { get; private set { field = value; Raise(); Raise(nameof(ProgressText)); } }
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(ProgressText)); } }
    public string ProgressText => Unpacking ? L.F("Installing… {0:0} %", Percent) : L.F("Downloading… {0:0} %", Percent);
    public string Error { get; private set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";

    public string DownloadText => Outdated ? L.T("Update Car Studio") : L.T("Download Car Studio");
    public string SizeText => L.F("Download: {0} · on disk: {1}", Format.Size(Package.Size), Format.Size(Package.Unpacked));
    public string StateText => StudioRunner.Bundled != null ? L.T("Installed: it comes with this launcher.")
        : Installed ? L.T("Installed.")
        : Outdated ? L.T("This launcher needs a newer Car Studio.")
        : L.T("Not installed.");

    /// <summary>The box over the window that offers the download.</summary>
    public bool PromptOpen { get; private set { field = value; Raise(); } }
    public bool PromptDone => PromptOpen && Installed;
    public void Ask() { Error = ""; PromptOpen = true; RaiseAll(); }
    public ICommand ClosePrompt => new Command(() => PromptOpen = false); // a download under way goes on (Settings shows it)

    void RaiseAll()
    {
        foreach (var p in new[] { nameof(Installed), nameof(Missing), nameof(CanUninstall), nameof(CanDownload), nameof(Busy),
                     nameof(DownloadText), nameof(StateText), nameof(PromptDone) }) Raise(p);
    }

    public ICommand Download => new Command(() => _ = DownloadAsync());
    public ICommand Cancel => new Command(() => _cts?.Cancel());

    async Task DownloadAsync()
    {
        if (Busy || Installed || !OperatingSystem.IsWindows()) return;
        Error = ""; Percent = 0; Unpacking = false; Busy = true;
        using var cts = _cts = new CancellationTokenSource();
        try
        {
            var last = 0L;
            var err = await Package.InstallAsync(new Progress<(double Done, bool Unpacking)>(p =>
            {
                if (p.Unpacking == Unpacking && p.Done < 1 && Environment.TickCount64 - last < 100) return;
                last = Environment.TickCount64;
                Unpacking = p.Unpacking;
                Percent = p.Done * 100;
            }), cts.Token);
            Error = err == null || err == Downloads.Cancelled ? "" : L.F("Car Studio couldn't be installed: {0}", err);
        }
        finally { _cts = null; Busy = false; }
    }

    // --- uninstall: asked once more in place ---
    public bool Confirming { get; private set { field = value; Raise(); RaiseAll(); } }
    public ICommand AskUninstall => new Command(() => { Error = ""; Confirming = true; });
    public ICommand CancelUninstall => new Command(() => Confirming = false);
    public ICommand Uninstall => new Command(() => _ = UninstallAsync());

    async Task UninstallAsync()
    {
        if (Busy) return;
        if (rendering()) { Error = L.T("A picture is being rendered: wait for it, or stop it first."); Confirming = false; return; }
        Busy = true;
        try { await Task.Run(() => CarStudioPackage.Uninstall()); Error = ""; }
        catch (Exception ex) { Error = L.F("Error: {0}", ex.Message); }
        finally { Confirming = false; Busy = false; }
    }
}
