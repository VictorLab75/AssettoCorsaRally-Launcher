using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;

namespace AcrLauncher.App;

/// <summary>One name of "by A, B and C", with what stands before and after it.</summary>
public sealed class CatalogAuthor(string name, string before, string after, string? address, Action open)
{
    public string Name => name;
    public string Before => before;
    public bool HasBefore => before.Length > 0;
    public string After => after;
    public string Address => address ?? "";
    public bool Linked => address != null;
    public bool Plain => !Linked;
    public ICommand Open { get; } = new Command(open);
}

/// <summary>
/// One mod of the mod library (<see cref="ModCatalog"/>). Two kinds: a direct download (its author allowed the launcher
/// to fetch the file: one Download / Update button, which installs it too), or a mod downloaded from its own page (Get it opens three steps: open
/// the page, install the downloaded file, and the launcher checks it is the exact version that was checked).
/// </summary>
public sealed class CatalogRow(ModCatalog.Entry e, CatalogViewModel owner) : Observable
{
    public ModCatalog.Entry Entry { get; } = e;
    public string Id => Entry.Id;
    public string Name => Entry.Name;
    public string Version => Entry.ModVersion ?? "";
    /// <summary>Its folder in ~mods: the mod's name, not its archive's (which holds the version).</summary>
    string FolderName => Name.Replace(" / ", " - ");
    public string VersionText => Version.Length == 0 ? "" : "v" + Version;
    public bool HasVersion => Version.Length > 0;
    /// <summary>"by {names}": each name on its own, as it is a link when its author has a page.</summary>
        public string ByBefore => L.F("by {0}", "").Trim();
    public IReadOnlyList<CatalogAuthor> Authors => field ??= [.. Entry.Makers.Select((a, i) => new CatalogAuthor(a.Name,
        i > 0 && i == Entry.Makers.Count - 1 ? L.T(" and ").Trim() : "", i < Entry.Makers.Count - 2 ? "," : "", ModCatalog.WebLink(a.Url)?.AbsoluteUri, () => Browse(a.Url)))];
    public bool HasAuthor => Authors.Count > 0;
    /// <summary>A mod the launcher downloads itself needs no page button: its author's name is a link.</summary>
    public bool ShowPage => Manual && Entry.Page.Length > 0;
    /// <summary>Its kind is said in the Misc tab only: the other tabs hold one kind each.</summary>
    public bool ShowKind => TabKey(Entry.Kind) == "misc";

    // --- picture and rating ---
    public Bitmap? Preview { get; private set { field = value; Raise(); Raise(nameof(NoPreview)); } }
    public bool NoPreview => Preview == null;
    internal async Task LoadPreviewAsync()
    {
        if (Preview != null) return;
        try
        {
            if (await ModCatalog.ImageAsync(Entry, CancellationToken.None) is not { } path) return;
            Preview = await Task.Run(() => { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, 352); });
        }
        catch { } // no picture: the row shows its place empty
    }
    /// <summary>What the players gave it (<see cref="ModLibraryService"/>), null until someone did.</summary>
    internal ModLibraryService.Rating? Votes { get; set { field = value; Raise(nameof(HasRating)); Raise(nameof(RatingText)); Raise(nameof(RatingWidth)); } }
    double Rating => Math.Clamp(Votes?.Average ?? 0, 0, 5);
    public bool HasRating => Votes is { Votes: > 0 };
    /// <summary>"4.5 (12)": the average, and how many players voted.</summary>
    public string RatingText => HasRating ? $"{Rating.ToString("0.0", System.Globalization.CultureInfo.CurrentCulture)} ({Votes!.Votes})" : L.T("Not rated yet");
    /// <summary>How much of the five stars (14 wide, 2 apart) is lit.</summary>
    public double RatingWidth => Math.Floor(Rating) * 16 + (Rating - Math.Floor(Rating)) * 14;
    /// <summary>The player has it, or had it: they can rate it.</summary>
    public bool CanVote => owner.HasRatings && (Installed || InstalledVersion != null || owner.WasDownloaded(Id));
    public string RatingTip => CanVote || !owner.HasRatings ? "" : L.T("Download the mod to rate it");
    public IReadOnlyList<VoteStar> Stars => field ??= [.. Enumerable.Range(1, 5).Select(n => new VoteStar(n, this))];
    internal int MyVote => owner.MyVote(Id);
    bool _voting;
    internal async Task VoteAsync(int stars)
    {
        if (_voting || !CanVote) return;
        _voting = true; Error = "";
        try
        {
            var (now, e) = await owner.VoteAsync(Id, stars);
            if (now != null) Votes = now;
            else Error = L.F("Your rating couldn't be saved: {0}", e ?? "?");
        }
        catch (Exception ex) { Error = L.F("Your rating couldn't be saved: {0}", ex.Message); }
        finally { _voting = false; foreach (var s in Stars) s.RaiseLit(); }
    }
    public string KindText => KindName(Entry.Kind);
    internal static string KindName(string kind) => kind switch
    {
        "car" => L.T("Car"),
        "stage" => L.T("Stage"),
        "livery" => L.T("Livery"),
        "sound" => L.T("Sound"),
        "app" => L.T("App"),
        _ => L.T("Other"),
    };
    /// <summary>The page's tab it is in: stage, car, livery, or misc for all the rest.</summary>
    internal static string TabKey(string kind) => kind is "stage" or "car" or "livery" ? kind : "misc";
    public string Description => Entry.Description ?? "";
    public bool HasDescription => Description.Length > 0;
    /// <summary>What there is to say about the mod right now takes the description's place: the line keeps its height.</summary>
    public bool ShowDescription => HasDescription && !Pending && !HasError && !HasUpdatedNote;

    /// <summary>The launcher downloads it itself.</summary>
    public bool Direct => ModCatalog.Usable(Entry.Download);
    /// <summary>Announced, with nowhere to get it yet: no download and no page.</summary>
    public bool ComingSoon => !Direct && Entry.Page.Length == 0;
    public bool Manual => !Direct && !ComingSoon;
    public string SourceText => Direct ? L.T("In the launcher") : L.F("From {0}", Entry.Host.Length > 0 ? Entry.Host : L.T("its page"));
    public string SizeText => Direct ? Format.Size(Entry.Download!.Size) : "";

    // --- what is installed ---
    /// <summary>The version the launcher installed (null: not installed through the launcher, or not known).</summary>
    public string? InstalledVersion { get; private set; }
    /// <summary>One of its paks is in the game (installed through the launcher or by hand).</summary>
    public bool Installed { get; private set; }
    /// <summary>A newer version than the one the launcher installed.</summary>
    public bool HasUpdate => InstalledVersion != null && Version.Length > 0 && InstalledVersion != Version;
    public bool Pinned { get => owner.IsPinned(Id); set { owner.SetPinned(Id, value); RaiseState(); } }
    /// <summary>The Auto update switch applies: installed through the launcher, which can update it.</summary>
    public bool CanAutoUpdate => Direct && InstalledVersion != null;
    /// <summary>Automatic updates are on in Settings: off there, no mod updates by itself.</summary>
    public bool AutoUpdateAllowed => owner.AutoUpdateAllowed;
    /// <summary>The mod's own switch, on by default. Switched on, an update that is out goes in now (game closed).</summary>
    public bool AutoUpdate
    {
        get => AutoUpdateAllowed && !Pinned;
        set
        {
            if (value == !Pinned) return;
            Pinned = !value;
            if (value) _ = owner.AutoUpdateAsync();
        }
    }
    public string AutoUpdateTip => AutoUpdateAllowed
        ? L.T("New versions of this mod go in by themselves while the game is closed")
        : L.T("Automatic updates are off in Settings");
    /// <summary>An update is out, but the mod doesn't take it by itself: its button is grey.</summary>
    public bool Held => CanAutoUpdate && Pinned;
    /// <summary>Set after the automatic update (or going back) put this version in.</summary>
    public string UpdatedNote { get; internal set { field = value; Raise(); Raise(nameof(HasUpdatedNote)); Raise(nameof(ShowDescription)); } } = "";
    public bool HasUpdatedNote => UpdatedNote.Length > 0;

    public string StateText => InstalledVersion != null ? L.F("Installed: {0}", InstalledVersion) : Installed ? L.T("Installed (by hand)") : "";
    public bool HasStateText => StateText.Length > 0;

    /// <summary>Downloaded while the game ran: it goes in once the game is closed.</summary>
    public bool Pending => owner.IsPending(Id);

    /// <summary>The main button: Download, Update to 1.3, Install now, Get it, Get the update.</summary>
    public string ActionText => Direct
        ? (Pending ? L.T("Install now") : HasUpdate ? L.F("Update to {0}", Version) : L.T("Download"))
        : (HasUpdate ? L.T("Get the update") : L.T("Get it"));
    /// <summary>The main button is there: not for a mod already in at this version.</summary>
    public bool ShowAction => !Busy && !ComingSoon && (InstalledVersion == null || HasUpdate);

    public bool ShowSize => SizeText.Length > 0 && ShowAction;

    /// <summary>The version before the last update, still kept, to go back to.</summary>
    public string? PreviousVersion => owner.Previous(Id)?.Version;
    public bool CanGoBack => Direct && InstalledVersion != null && PreviousVersion != null && !Busy;
    public string GoBackText => L.F("Back to {0}", PreviousVersion ?? "");

    internal void SetInstalled(IReadOnlyList<PakMod> mods, string? launcherVersion)
    {
        Installed = Entry.Paks.Count > 0 && Entry.Paks.Any(p => mods.Any(m => ModInstaller.SameName(m.Name, p))); // an older version may have another "pakchunk98-"
        // the launcher's own record no longer counts once the mod was removed by hand (a livery has no paks: its folder tells)
        InstalledVersion = Installed || Entry.Paks.Count == 0 && !owner.LiveryGone(Id) ? launcherVersion : null;
        RaiseState();
    }

    void RaiseState()
    {
        foreach (var p in new[] { nameof(Installed), nameof(InstalledVersion), nameof(HasUpdate), nameof(Pinned), nameof(CanAutoUpdate), nameof(AutoUpdateAllowed), nameof(AutoUpdate), nameof(AutoUpdateTip), nameof(Held),
                     nameof(StateText), nameof(HasStateText), nameof(ActionText), nameof(ShowAction), nameof(ShowSize),
                     nameof(PreviousVersion), nameof(CanGoBack), nameof(GoBackText), nameof(Busy), nameof(Pending), nameof(ShowDescription), nameof(CanVote), nameof(RatingTip) }) Raise(p);
    }

    // --- busy, errors ---
    /// <summary>Downloading: can be stopped (it carries on from there the next time).</summary>
    public bool Downloading { get; private set { field = value; Raise(); Raise(nameof(Working)); } }
    /// <summary>Downloaded, going into the game: no telling how far.</summary>
    public bool Working => Busy && !Downloading;
    CancellationTokenSource? _stop;
    public ICommand Stop => new Command(() => _stop?.Cancel());
    public bool Busy { get; private set { field = value; RaiseState(); Raise(nameof(Working)); } }
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    long _done;
    public string PercentText => L.F("Downloading… {0:0} %", Math.Floor(Percent)) + $" · {Format.Size(_done)} / {SizeText}";
    public string Error { get; internal set { field = value; Raise(); Raise(nameof(HasError)); Raise(nameof(ShowDescription)); } } = "";
    public bool HasError => Error.Length > 0;

    // --- website mods: the three steps ---
    public bool Open { get; private set { field = value; Raise(); } }
    /// <summary>A file was picked that isn't the checked version: it can still go in.</summary>
    public string? Unchecked { get; private set { field = value; Raise(); Raise(nameof(HasUnchecked)); } }
    public bool HasUnchecked => Unchecked != null;
    public string CheckText => Entry.CheckedFile is { } f
        ? L.F("The launcher checks it is version {0} ({1}) before installing it.", Version.Length > 0 ? Version : "?", f.File)
        : L.T("The launcher shows what's inside before installing it.");

    public ICommand Action => new Command(() =>
    {
        if (Direct) _ = DownloadAndInstallAsync(quiet: false);
        else { Open = !Open; Error = ""; Unchecked = null; }
    });

    public ICommand OpenPage => new Command(() => Browse(Entry.Page));

    internal static void Browse(string? url)
    {
        if (ModCatalog.WebLink(url) is { } u)
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(u.AbsoluteUri) { UseShellExecute = true }); } catch { }
    }

    public ICommand GoBack => new Command(() => _ = GoBackAsync());
    public ICommand InstallAnyway => new Command(() =>
    {
        if (Unchecked is not { } p) return;
        Unchecked = null; Error = "";
        _ = owner.Review(p, () => { owner.Installed(this, null, null); Open = false; });
    });

    /// <summary>Step 2 of a website mod: the file the player downloaded (picked in the page's file dialog).</summary>
    public async Task InstallFileAsync(string path)
    {
        Error = ""; Unchecked = null;
        bool? ok;
        try { ok = await Task.Run(() => ModCatalog.IsCheckedFile(path, Entry.CheckedFile)); }
        catch (Exception ex) { Error = L.F("Error: {0}", ex.Message); return; }
        if (ok == false)
        {
            Unchecked = path;
            Error = L.F("This file isn't version {0} as it was checked (another version, or a changed file).", Version.Length > 0 ? Version : "?");
            return;
        }
        // checked (or nothing to check against): the usual review, and the version is noted once it went in
        await owner.Review(path, () => { owner.Installed(this, ok == true ? Version : null, null, path); Open = false; });
    }

    /// <summary>Downloads the file (checked) and installs it. While the game runs it only downloads: it goes in once the
    /// game is closed. A livery whose car the file doesn't say opens the usual review instead, to pick the car.
    /// Returns null when it went in.</summary>
    internal async Task<string?> DownloadAndInstallAsync(bool quiet)
    {
        if (!Direct || Busy) return "busy";
        Error = ""; UpdatedNote = ""; _done = 0; Percent = 0; Busy = true;
        try
        {
            if (ModCatalog.MissingRoom(Entry) is var missing and > 0)
                return Error = L.F("Not enough room on the drive of the launcher's downloads: free {0} more.", Format.Size(missing));
            var last = 0L;
            using var stop = _stop = new CancellationTokenSource();
            Downloading = true;
            string? path, err;
            try
            {
                (path, err) = await ModCatalog.DownloadAsync(Entry, new Progress<(long Done, long Total)>(p =>
                {
                    if (p.Done < p.Total && Environment.TickCount64 - last < 100) return;
                    last = Environment.TickCount64;
                    _done = p.Done;
                    Percent = p.Total > 0 ? p.Done * 100.0 / p.Total : 0;
                }), stop.Token);
            }
            finally { _stop = null; Downloading = false; }
            if (err == Downloads.Cancelled) return err;
            if (path == null)
            {
                ActionLog.Add($"download of {Id} {Version} failed: {err}");
                return Error = err == Downloads.BadAddress
                    ? L.T("This mod can't be downloaded right now: its author's download address is broken. Nothing is wrong with your PC or the launcher.")
                    : L.F("Download failed: {0}", err ?? "?");
            }
            CatalogViewModel.NoteArchive(Id, Version, Path.GetFileName(path));
            owner.NoteDownloaded(Id);
            return await PutInAsync(path, quiet);
        }
        catch (Exception ex) { return Error = L.F("Error: {0}", ex.Message); }
        finally { Busy = false; }
    }

    /// <summary>The downloaded file into the game, or noted for when the game is closed.</summary>
    async Task<string?> PutInAsync(string path, bool quiet)
    {
        var before = InstalledVersion;
        var e = await owner.InstallWhenFree(path, FolderName);
        if (e == CatalogViewModel.GameRuns) { owner.SetPending(Id, true); RaiseState(); return e; }
        owner.SetPending(Id, false);
        if (e == InstallViewModel.CarToPick && !quiet)
        {
            await owner.Review(path, () => owner.Installed(this, Version, before));
            return null;
        }
        if (e == InstallViewModel.CarToPick) e = L.T("Pick the car each livery is for.");
        if (e != null) return Error = quiet ? L.F("The update couldn't go in: {0}", e) : L.F("Error: {0}", e);
        owner.Installed(this, Version, before);
        UpdatedNote = before != null && before != Version ? L.F("Updated to {0}", Version) : "";
        return null;
    }

    /// <summary>The game was closed: what was downloaded meanwhile goes in.</summary>
    internal async Task InstallPendingAsync()
    {
        if (!Pending || Busy) return;
        if (ModCatalog.Downloaded(Entry) is not { } path) { owner.SetPending(Id, false); RaiseState(); return; } // removed, or a newer version since
        Error = ""; Busy = true;
        try { await PutInAsync(path, quiet: false); }
        catch (Exception ex) { Error = L.F("Error: {0}", ex.Message); }
        finally { Busy = false; }
    }

    async Task GoBackAsync()
    {
        if (!CanGoBack || owner.Previous(Id) is not { } prev) return;
        if (!File.Exists(prev.Path)) { Error = L.T("The version before isn't kept any more."); owner.ForgetPrevious(Id); RaiseState(); return; }
        Error = ""; Busy = true;
        try
        {
            var e = await owner.InstallWhenFree(prev.Path, FolderName);
            if (e == CatalogViewModel.GameRuns) e = L.T("Close the game first: mods and liveries only go in while it is closed.");
            if (e == InstallViewModel.CarToPick) e = L.T("Pick the car each livery is for.");
            if (e != null) { Error = L.F("Error: {0}", e); return; }
            owner.WentBack(this, prev.Version);
            UpdatedNote = L.F("Back to {0}", prev.Version);
        }
        finally { Busy = false; }
    }
}

/// <summary>One of the five stars a player rates a mod with; lit up to the one they gave.</summary>
public sealed class VoteStar(int n, CatalogRow row) : Observable
{
    public bool Lit => row.MyVote >= n;
    public string Tip => L.F("Rate it {0} out of 5", n);
    public ICommand Pick => new Command(() => _ = row.VoteAsync(n));
    internal void RaiseLit() => Raise(nameof(Lit));
}

/// <summary>One tab of the page: a kind of mod, and how many there are.</summary>
public sealed class CatalogTab(string key, string label, CatalogViewModel owner) : Observable
{
    internal string Key => key;
    public string Label => label;
    public string Count { get; internal set { field = value; Raise(); } } = "";
    public bool IsOn
    {
        get => owner.Tab == this;
        set { if (value) owner.Tab = this; }
    }
    internal void RaiseOn() => Raise(nameof(IsOn));
}

/// <summary>A line of the Liveries tab's car list: a car, or all of them (no <see cref="Car"/>), and its number of liveries.</summary>
public sealed record CatalogCar(string? Car, int Count)
{
    public string Label => Car ?? L.T("All cars");
}

/// <summary>
/// The Mod library page: the vetted community mods of the launcher's repo, a tab each for stages, cars, liveries and the
/// rest, read from GitHub when the page is first opened (and by Refresh). With "Update mods by themselves" on (Settings), the mods the launcher installed
/// itself are updated when a newer vetted version is out, while the game is closed; the version before is kept to go
/// back to, and each mod has its own Auto update switch.
/// </summary>
public sealed class CatalogViewModel(Func<IReadOnlyList<PakMod>> mods, LauncherSettings settings, Func<bool> gameRunning,
    Func<bool> modsBusy, Func<string, Action, Task> review, Func<string, string, Task<string?>> quiet, Action<string> status) : Observable
{
    /// <summary>What <see cref="InstallWhenFree"/> says when the game runs: nothing went in.</summary>
    internal const string GameRuns = "game-running";

    public ObservableCollection<CatalogRow> Rows { get; } = [];
    readonly List<CatalogRow> _all = [];
    public bool Loading { get; private set { field = value; Raise(); Raise(nameof(NoMatch)); } }
    public string Note { get; private set { field = value; Raise(); Raise(nameof(HasNote)); } } = "";
    public bool HasNote => Note.Length > 0;
    /// <summary>The tab is empty (or the filter hides every mod of it).</summary>
    public bool NoMatch => !Loading && Rows.Count == 0 && _all.Count > 0;
    bool _loaded, _updating;

    // --- the tabs, and where the mods come from ---
    public IReadOnlyList<CatalogTab> Tabs => field ??=
        [new("stage", L.T("Stages"), this), new("car", L.T("Cars"), this), new("livery", L.T("Liveries"), this), new("misc", L.T("Misc"), this)];
    public CatalogTab Tab
    {
        get => field ??= Tabs[0];
        set
        {
            if (field == value) return;
            field = value;
            _search = ""; // what was typed is for the tab it was typed in
            foreach (var t in Tabs) t.RaiseOn();
            foreach (var p in new[] { nameof(Search), nameof(HasSearch), nameof(SearchHint), nameof(CanSearch), nameof(CanPickCar) }) Raise(p);
            Filter();
        }
    }

    // --- the search bar (Cars and Liveries) and the car list (Liveries) ---
    public bool CanSearch => Tab.Key is "car" or "livery";
    public string SearchHint => Tab.Key == "livery" ? L.T("Search liveries") : L.T("Search cars");
    string _search = "";
    public string Search
    {
        get => _search;
        set { if (_search == (value ?? "")) return; _search = value ?? ""; Raise(); Raise(nameof(HasSearch)); Filter(); }
    }
    public bool HasSearch => _search.Length > 0;
    public ICommand ClearSearch => new Command(() => Search = "");

    public bool CanPickCar => Tab.Key == "livery";
    /// <summary>All cars, then each car that has liveries in the list.</summary>
    public IReadOnlyList<CatalogCar> Cars { get; private set { field = value; Raise(); } } = [new(null, 0)];
    string? _car;
    bool _noChoice;
    public CatalogCar? CarChoice
    {
        get => _noChoice ? null : Cars.FirstOrDefault(c => c.Car == _car) ?? Cars[0];
        set
        {
            // the drop-down lets go of its line when its list changes: it is told again once it is done
            // (the binding passes on changes only: it is given nothing first)
            if (value == null)
            {
                if (!_noChoice)
                    Avalonia.Threading.Dispatcher.UIThread.Post(() => { _noChoice = true; Raise(nameof(CarChoice)); _noChoice = false; Raise(nameof(CarChoice)); });
                return;
            }
            if (value.Car == _car) return;
            _car = value.Car; Raise(); Filter();
        }
    }
    void FillCars()
    {
        var names = _all.Select(r => ModCatalog.CarOf(r.Entry)).OfType<string>().ToList();
        List<CatalogCar> cars = [new(null, _all.Count(r => r.Entry.Kind == "livery")),
            .. names.GroupBy(n => n, StringComparer.OrdinalIgnoreCase).Select(g => new CatalogCar(g.First(), g.Count()))
                    .OrderBy(c => c.Car, StringComparer.CurrentCultureIgnoreCase)];
        _car = cars.FirstOrDefault(c => string.Equals(c.Car, _car, StringComparison.OrdinalIgnoreCase))?.Car;
        Cars = cars;
        Raise(nameof(CarChoice));
    }
    bool Shows(CatalogRow r) => CatalogRow.TabKey(r.Entry.Kind) == Tab.Key && (SourceIndex == 0 || (SourceIndex == 1) == r.Direct)
        && (!CanPickCar || _car == null || string.Equals(ModCatalog.CarOf(r.Entry), _car, StringComparison.OrdinalIgnoreCase))
        && (!CanSearch || ModCatalog.Matches(r.Entry, _search));

    public IReadOnlyList<string> Sources { get; } = [L.T("All sources"), L.T("In the launcher"), L.T("From websites")];
    public int SourceIndex { get; set { field = value; Raise(); Filter(); } }
    public string EmptyText => _all.Any(r => CatalogRow.TabKey(r.Entry.Kind) == Tab.Key) ? L.T("No mod matches these filters.") : L.T("Nothing here yet.");

    void Filter()
    {
        Rows.Clear();
        foreach (var t in Tabs) t.Count = _all.Count(r => CatalogRow.TabKey(r.Entry.Kind) == t.Key).ToString();
        foreach (var r in _all.Where(Shows))
        {
            Rows.Add(r);
            _ = r.LoadPreviewAsync();
        }
        Raise(nameof(NoMatch)); Raise(nameof(EmptyText));
    }

    // --- what the launcher remembers (settings) ---
    internal bool AutoUpdateAllowed => settings.AutoUpdateMods;
    /// <summary>Pinned: its Auto update switch is off.</summary>
    internal bool IsPinned(string id) => settings.CatalogPinned.Contains(id, StringComparer.OrdinalIgnoreCase);
    internal void SetPinned(string id, bool on)
    {
        settings.CatalogPinned.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (on) settings.CatalogPinned.Add(id);
        Save();
    }
    internal (string Version, string Path)? Previous(string id) =>
        settings.CatalogPrevious.TryGetValue(id, out var v) && v.IndexOf('|') is var i and > 0 ? (v[..i], v[(i + 1)..]) : null;
    internal void ForgetPrevious(string id) { settings.CatalogPrevious.Remove(id); Save(); }
    void Save() { try { settings.Save(); } catch { } }

    // --- the players' ratings ---
    string? _service;
    /// <summary>The list names the library's server: mods can be rated.</summary>
    internal bool HasRatings => ModLibraryService.Address(_service, "") != null;
    string? _submit;
    /// <summary>"Submit your mod": the form is on the launcher's Discord.</summary>
    public ICommand Submit => new Command(() => CatalogRow.Browse(_submit ?? UpdateCheck.DiscordInvite));
    internal int MyVote(string id) => settings.CatalogVotes.GetValueOrDefault(id);
    internal bool WasDownloaded(string id) => settings.CatalogDownloaded.Contains(id, StringComparer.OrdinalIgnoreCase);
    internal void NoteDownloaded(string id)
    {
        if (WasDownloaded(id)) return;
        settings.CatalogDownloaded.Add(id);
        Save();
    }
    internal async Task<(ModLibraryService.Rating?, string?)> VoteAsync(string id, int stars)
    {
        if (settings.CatalogVoter == null) { settings.CatalogVoter = ModLibraryService.NewVoter(); Save(); }
        var r = await ModLibraryService.VoteAsync(_service, new() { Mod = id, Voter = settings.CatalogVoter, Stars = stars }, CancellationToken.None);
        if (r.Rating != null) { settings.CatalogVotes[id] = stars; Save(); }
        return r;
    }
    async Task LoadRatingsAsync()
    {
        try
        {
            if (await ModLibraryService.RatingsAsync(_service, CancellationToken.None) is not { } all) return;
            foreach (var r in _all) r.Votes = all.GetValueOrDefault(r.Id);
        }
        catch (Exception ex) { App.LogError(ex); }
    }

    internal Task Review(string path, Action onInstalled) => review(path, onInstalled);

    internal bool IsPending(string id) => settings.CatalogPending.Contains(id, StringComparer.OrdinalIgnoreCase);
    internal void SetPending(string id, bool on)
    {
        if (IsPending(id) == on) return;
        settings.CatalogPending.RemoveAll(x => x.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (on) settings.CatalogPending.Add(id);
        Save();
    }

    readonly SemaphoreSlim _one = new(1, 1);
    /// <summary>Installs a file with no review, one at a time and once the mods folder is free (another install, the tables
    /// being merged). Null when it went in, <see cref="GameRuns"/>, or why not.</summary>
    internal async Task<string?> InstallWhenFree(string path, string name)
    {
        await _one.WaitAsync();
        try
        {
            for (int s = 0; s < 1800 && modsBusy() && !gameRunning(); s++) await Task.Delay(500);
            return gameRunning() ? GameRuns : await quiet(path, name);
        }
        finally { _one.Release(); }
    }

    /// <summary>At start and when the game closes: the mods downloaded while it ran go in.</summary>
    public async Task InstallPendingAsync()
    {
        if (settings.CatalogPending.Count == 0 || gameRunning()) return;
        if (!_loaded) await LoadAsync();
        foreach (var r in _all.Where(r => r.Pending).ToList()) await r.InstallPendingAsync();
    }

    /// <summary>A version went in through the launcher (null: not known, a file that wasn't checked). The archive of the
    /// version before stays, to go back to; older ones go.</summary>
    /// <param name="file">the file the player picked (null: the launcher's own download).</param>
    internal void Installed(CatalogRow row, string? version, string? before, string? file = null)
    {
        if (version == null) settings.CatalogInstalled.Remove(row.Id);
        else settings.CatalogInstalled[row.Id] = version;
        NoteLiveries(row, file ?? (version != null ? KeptArchive(row.Id, version) : null));
        NoteDownloaded(row.Id);
        if (row.Direct && version != null && row.Entry.Download is { } d)
        {
            if (before != null && before != version && KeptArchive(row.Id, before) is { } keep) settings.CatalogPrevious[row.Id] = before + "|" + keep;
            var prev = Previous(row.Id);
            CleanDownloads(row.Id, prev?.Path, Path.Combine(ModCatalog.DownloadDir, d.File));
        }
        Save();
        Refresh();
    }

    internal void WentBack(CatalogRow row, string version)
    {
        settings.CatalogInstalled[row.Id] = version;
        NoteLiveries(row, KeptArchive(row.Id, version));
        settings.CatalogPrevious.Remove(row.Id);
        // going back keeps it there: the automatic update would put the newer one in again
        if (!IsPinned(row.Id)) settings.CatalogPinned.Add(row.Id);
        Save();
        Refresh();
    }

    // --- a library livery the player deleted ---
    /// <summary>Its livery folders are known, and none of them is there any more.</summary>
    internal bool LiveryGone(string id) => settings.CatalogLiveries.GetValueOrDefault(id) is { Count: > 0 } l && !LibraryLiveries.AnyThere(l);

    /// <summary>A livery just went in: which folders are its own. Named otherwise by the player in the review: not known.</summary>
    void NoteLiveries(CatalogRow row, string? file)
    {
        settings.CatalogLiveries.Remove(row.Id);
        if (row.Entry.Paks.Count == 0 && file != null && LibraryLiveries.In(file) is { } l)
            settings.CatalogLiveries[row.Id] = LibraryLiveries.AnyThere(l) ? l : [];
    }

    /// <summary>The liveries installed before the launcher kept their folders (up to 0.1.23): read from their downloads.</summary>
    async Task LearnLiveriesAsync()
    {
        var todo = _all.Where(r => r.Entry.Paks.Count == 0 && !settings.CatalogLiveries.ContainsKey(r.Id) && settings.CatalogInstalled.ContainsKey(r.Id))
            .Select(r => (r.Id, Version: settings.CatalogInstalled[r.Id])).ToList();
        if (todo.Count == 0) return;
        var found = await Task.Run(() => todo.Select(t => (t.Id, t.Version, In: KeptArchive(t.Id, t.Version) is { } a ? LibraryLiveries.In(a) : null)).ToList());
        foreach (var (id, version, l) in found)
            if (l != null && !settings.CatalogLiveries.ContainsKey(id) && settings.CatalogInstalled.GetValueOrDefault(id) == version) settings.CatalogLiveries[id] = l;
        Save();
    }

    // --- which archive holds which version, so going back finds it (downloads\catalog-files.txt: id|version|file) ---
    static string FilesIndex => Path.Combine(ModCatalog.DownloadDir, "catalog-files.txt");
    static List<string[]> ReadIndex()
    {
        try { return File.Exists(FilesIndex) ? File.ReadAllLines(FilesIndex).Select(l => l.Split('|')).Where(p => p.Length == 3).ToList() : []; }
        catch { return []; }
    }
    static void WriteIndex(List<string[]> rows)
    {
        try { Directory.CreateDirectory(ModCatalog.DownloadDir); File.WriteAllLines(FilesIndex, rows.Select(r => string.Join('|', r))); } catch { }
    }
    internal static void NoteArchive(string id, string version, string file)
    {
        var rows = ReadIndex();
        rows.RemoveAll(r => r[0].Equals(id, StringComparison.OrdinalIgnoreCase) && (r[1] == version || r[2].Equals(file, StringComparison.OrdinalIgnoreCase)));
        rows.Add([id, version, file]);
        WriteIndex(rows);
    }
    static string? KeptArchive(string id, string version) =>
        ReadIndex().LastOrDefault(r => r[0].Equals(id, StringComparison.OrdinalIgnoreCase) && r[1] == version) is { } r
        && Path.Combine(ModCatalog.DownloadDir, r[2]) is var p && File.Exists(p) ? p : null;
    /// <summary>Only the current version's archive and the one before stay in the downloads folder.</summary>
    static void CleanDownloads(string id, string? keep, string current)
    {
        var rows = ReadIndex();
        foreach (var r in rows.Where(r => r[0].Equals(id, StringComparison.OrdinalIgnoreCase)).ToList())
        {
            var p = Path.Combine(ModCatalog.DownloadDir, r[2]);
            if (string.Equals(p, keep, StringComparison.OrdinalIgnoreCase) || string.Equals(p, current, StringComparison.OrdinalIgnoreCase)) continue;
            try { File.Delete(p); } catch { continue; }
            rows.Remove(r);
        }
        WriteIndex(rows);
    }

    /// <summary>The tab was opened: read the list once.</summary>
    public void Shown() { if (!_loaded) _ = LoadAsync(); else Refresh(); }

    /// <summary>Installed marks again (mods changed).</summary>
    public void Refresh()
    {
        var m = mods();
        foreach (var r in _all) r.SetInstalled(m, settings.CatalogInstalled.TryGetValue(r.Id, out var v) ? v : null);
    }

    public ICommand Reload => new Command(() => _ = LoadAsync());

    async Task LoadAsync()
    {
        if (Loading) return;
        Loading = true; Note = "";
        try
        {
            var (list, err, cached) = await ModCatalog.FetchAsync(CancellationToken.None);
            _loaded = true;
            _all.Clear();
            _service = list?.Service;
            _submit = ModCatalog.WebLink(list?.Submit)?.AbsoluteUri;
            if (list != null)
                foreach (var e in list.Mods.Where(e => e.Name.Length > 0 && e.Id.Length > 0)
                             .OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase))
                    _all.Add(new CatalogRow(e, this));
            await LearnLiveriesAsync();
            Refresh();
            FillCars();
            Filter();
            _ = LoadRatingsAsync(); // the list doesn't wait for them
            Note = list == null ? L.F("The mod list couldn't be read: {0}", err ?? "?")
                 : cached ? L.F("GitHub couldn't be reached ({0}): this is the list read last time.", err ?? "?")
                 : _all.Count == 0 ? L.T("No mods in the list yet.") : "";
        }
        finally { Loading = false; }
    }

    /// <summary>
    /// The automatic update (Settings → Mod library): at start and when the game closes. Only mods the launcher installed
    /// itself from a direct download, not kept at their version, and only while the game is closed. No request is made at
    /// all while no mod was installed through the library.
    /// </summary>
    public async Task AutoUpdateAsync()
    {
        if (!settings.AutoUpdateMods || _updating || settings.CatalogInstalled.Count == 0 || gameRunning()) return;
        _updating = true;
        try
        {
            if (!_loaded) await LoadAsync();
            else Refresh(); // a livery deleted since doesn't come back with its update
            var due = _all.Where(r => r.Direct && r.HasUpdate && !r.Pinned && !r.Busy).ToList();
            var done = new List<string>();
            foreach (var r in due)
            {
                if (gameRunning()) break; // started meanwhile: the rest waits for it to close
                if (await r.DownloadAndInstallAsync(quiet: true) == null) done.Add($"{r.Name} {r.Version}");
            }
            if (done.Count > 0) status(L.F("Mods updated: {0}.", string.Join(", ", done)));
        }
        catch (Exception ex) { App.LogError(ex); }
        finally { _updating = false; }
    }
}
