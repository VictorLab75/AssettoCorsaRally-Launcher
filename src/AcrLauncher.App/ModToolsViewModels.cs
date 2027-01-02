using System.Collections.ObjectModel;
using System.Windows.Input;
using AcrLauncher.Content;
using AcrLauncher.Core;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace AcrLauncher.App;

// ================= install from an archive or a folder =================

/// <summary>One thing found in what was dropped, with what the player can change before it goes in.</summary>
public sealed class InstallRow : Observable
{
    public InstallRow(InstallItem item, IReadOnlyList<CarChoice> cars)
    {
        Item = item;
        // the cars its names fit come first
        Cars = item.CarsThatFit.Count == 0 ? cars : cars.OrderBy(c => item.CarsThatFit.Contains(c.Folder) ? 0 : 1).ToList();
        var guessed = item.CarGuessed;
        Car = item.Car == null ? null : cars.FirstOrDefault(c => c.Folder.Equals(item.Car, StringComparison.OrdinalIgnoreCase));
        item.CarGuessed = guessed && Car != null;
    }

    public InstallItem Item { get; }
    public IReadOnlyList<CarChoice> Cars { get; }
    public string KindText => Item.Kind switch
    {
        InstallKind.Pak => L.T("Pak mod"),
        InstallKind.Ue4ss => L.T("UE4SS mod"),
        InstallKind.Banks => L.T("Sound banks"),
        _ => L.T("Livery"),
    };
    public string Name { get => Item.Name; set { Item.Name = value; Raise(); } }
    public bool Selected { get => Item.Selected; set { Item.Selected = value; Raise(); } }
    public bool IsLivery => Item.Kind == InstallKind.Livery;
    public CarChoice? Car
    {
        get;
        // picked by the player: no guess any more
        set { field = value; Item.Car = value?.Folder; Item.CarGuessed = false; Raise(); Raise(nameof(NeedsCar)); Raise(nameof(CarGuessed)); }
    }
    /// <summary>The launcher found the car itself and isn't sure: said under it.</summary>
    public bool CarGuessed => IsLivery && Item.CarGuessed;
    public bool NeedsCar => IsLivery && Car == null;
    public string Detail => Item.Kind switch
    {
        InstallKind.Pak when Item.Updates != null => L.F("Updates {0} · {1}", Item.Updates, Format.Size(Item.SizeBytes)),
        InstallKind.Pak => L.N(Item.Files.Count(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) && !Item.Files.Any(g => g.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))),
                               "{0} container", "{0} containers") + " · " + Format.Size(Item.SizeBytes),
        InstallKind.Ue4ss => L.F("Into ue4ss\\Mods, switched on · {0}", Format.Size(Item.SizeBytes)),
        InstallKind.Banks => L.N(Item.Files.Count, "{0} bank into FMod\\Desktop", "{0} banks into FMod\\Desktop") + " · " + Format.Size(Item.SizeBytes),
        _ => L.F("Your liveries · {0}", Format.Size(Item.SizeBytes)),
    };
}

/// <summary>A car the game made a livery folder for.</summary>
public sealed record CarChoice(string Folder, string Title)
{
    public override string ToString() => Title;
}

/// <summary>
/// Drop an archive (or a folder) on the launcher, or pick one: what it holds is listed (pak mods, UE4SS mods,
/// liveries) and goes in with Install (<see cref="ModInstaller"/>).
/// </summary>
public sealed class InstallViewModel(Func<GameInstall?> game, Func<bool> gameRunning, Func<bool> modsBusy, LauncherSettings settings,
    Func<Task> releaseFiles, Func<IReadOnlyList<PakMod>> mods, Func<string, string?> carTitle, Action<InstallResult> done) : Observable
{
    readonly List<InstallPlan> _plans = [];
    public ObservableCollection<InstallRow> Rows { get; } = [];
    public bool Visible { get; private set { field = value; Raise(); } }
    public bool Busy { get; private set { field = value; Raise(); Raise(nameof(NotBusy)); } }
    public bool NotBusy => !Busy;
    public string Title { get; private set { field = value; Raise(); } } = "";
    public string Note { get; private set { field = value; Raise(); } } = "";
    public string Error { get; private set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error.Length > 0;
    /// <summary>What the install is busy with, and how far all of it is (0 to 100).</summary>
    public string Step { get; private set { field = value; Raise(); } } = "";
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(PercentText)); } }
    public string PercentText => $"{Math.Floor(Percent):0} %";
    public bool Installing { get; private set { field = value; Raise(); Raise(nameof(Reading)); } }
    /// <summary>Looking into the archives: no telling how long.</summary>
    public bool Reading => Busy && !Installing;
    /// <summary>Reloads the content after an install that changed no mod (failed, or liveries only): the files were
    /// released for it, and the pictures stay blank until they are opened again.</summary>
    public Action? ReloadContent { get; set; }

    /// <summary>The files of one container set (.pak, .utoc, .ucas) dropped together: one of them stands for the set.</summary>
    static List<string> OnePerSet(IReadOnlyList<string> paths)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return paths.Where(p => Directory.Exists(p) || !PakSet.Extensions.Contains(Path.GetExtension(p), StringComparer.OrdinalIgnoreCase)
                                || seen.Add(Path.ChangeExtension(Path.GetFullPath(p), null))).ToList();
    }

    /// <summary>Called once the open review installs (the mod library notes which version went in).</summary>
    Action? _onInstalled;

    public async Task OpenAsync(IReadOnlyList<string> paths, Action? onInstalled = null)
    {
        if (Busy || paths.Count == 0) return;
        if (game() is not { } g) return;
        paths = OnePerSet(paths);
        _onInstalled = onInstalled;
        _plans.Clear(); Rows.Clear(); Error = ""; Note = "";
        Title = paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : L.N(paths.Count, "{0} item", "{0} items");
        Visible = true;
        Busy = true;
        try { await ReadAsync(paths, g); }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
    }

    /// <param name="look">a livery whose names don't settle its car is matched by its picture (a second or two).</param>
    async Task ReadAsync(IReadOnlyList<string> paths, GameInstall g, bool look = true)
    {
        List<CarChoice> cars;
        try { cars = Liveries.Cars().Select(c => new CarChoice(c, carTitle(c) ?? c)).OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList(); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { cars = []; } // no car to pick for a livery; the mods still go in
        var installed = mods();
        var problems = new List<string>();
        int ignored = 0;
        var folders = cars.Select(c => c.Folder).ToList();
        var titles = cars.ToDictionary(c => c.Folder, c => c.Title, StringComparer.OrdinalIgnoreCase);
        var shared = new Dictionary<string, object>(); // the game's templates, read once
        foreach (var p in paths)
        {
            try
            {
                var plan = await Task.Run(() =>
                {
                    var found = ModInstaller.Plan(p, g, installed, folders, titles.GetValueOrDefault);
                    if (look)
                        try { LiveryMatch.Guess(found, g, folders, shared); }
                        catch (Exception) { /* a picture that can't be read: the player picks the car */ }
                    return found;
                });
                _plans.Add(plan);
                ignored += plan.Ignored;
                foreach (var it in plan.Items) Rows.Add(new InstallRow(it, cars));
            }
            catch (Exception ex) { problems.Add($"{Path.GetFileName(p)}: {ex.Message}"); }
        }
        if (Rows.Count == 0)
            Error = (problems.Count > 0 ? string.Join("\n", problems) + "\n" : "") +
                    L.T("No pak mod (.pak / .utoc / .ucas), UE4SS mod (Scripts\\main.lua) or livery (livery.json, body_livery_*.dds) found in it.");
        else
        {
            Error = string.Join("\n", problems);
            Note = ignored > 0 ? L.N(ignored, "{0} other file (readme, pictures…) is left out.", "{0} other files (readme, pictures…) are left out.") : "";
        }
    }

    public ICommand CancelCommand => new Command(() => { if (!Busy) { Visible = false; Rows.Clear(); _plans.Clear(); _onInstalled = null; } });

    /// <summary>What a quiet install says when a livery's car has to be picked by hand.</summary>
    public const string CarToPick = "car-to-pick";

    /// <summary>The mod library's downloads: the same install, with no review shown (everything in the file goes in).
    /// Returns null when it went in, else why not (<see cref="CarToPick"/>: it needs the review).</summary>
    public async Task<string?> InstallQuietlyAsync(string path, string? name = null)
    {
        if (Busy || Visible) return L.T("Mods are being installed: wait for it to finish.");
        if (game() is not { } g) return L.T("Game not found.");
        _onInstalled = null;
        _plans.Clear(); Rows.Clear(); Error = ""; Note = "";
        Busy = true;
        try { await ReadAsync([path], g, look: false); }
        catch (Exception ex) { Error = ex.Message; }
        finally { Busy = false; }
        if (Rows.Any(r => r.NeedsCar || r.CarGuessed)) { Rows.Clear(); _plans.Clear(); return CarToPick; }
        if (Rows.Count == 0) { var e = Error.Length > 0 ? Error : L.T("Nothing picked to install."); Rows.Clear(); _plans.Clear(); return e; }
        // one new pak mod: its folder is called like the mod
        if (name != null && _plans.SelectMany(p => p.Items).Where(i => i.Kind == InstallKind.Pak).ToList() is [{ Updates: null } one]) one.Name = name;
        var ok = false;
        _onInstalled = () => ok = true;
        await InstallAsync();
        if (!ok) { var e = Error; Visible = false; Rows.Clear(); _plans.Clear(); Error = ""; return e.Length > 0 ? e : "?"; }
        return null;
    }

    public ICommand InstallCommand => new Command(() => _ = InstallAsync());

    async Task InstallAsync()
    {
        if (Busy || game() is not { } g) return;
        if (gameRunning()) { Error = L.T("Close the game first: mods and liveries only go in while it is closed."); return; }
        if (modsBusy()) { Error = L.T("Mods are being updated: wait for it to finish."); return; }
        if (Rows.Any(r => r.Selected && r.NeedsCar)) { Error = L.T("Pick the car each livery is for."); return; }
        if (!Rows.Any(r => r.Selected)) { Error = L.T("Nothing picked to install."); return; }
        Step = ""; Percent = 0; Installing = true;
        Busy = true; Error = "";
        var all = new List<string>(); var probs = new List<string>();
        // each archive counts for its size
        var plans = _plans.Where(p => p.Items.Any(i => i.Selected)).ToList();
        long SizeOf(InstallPlan p) => Math.Max(1, p.Items.Where(i => i.Selected).Sum(i => i.SizeBytes));
        double total = plans.Sum(SizeOf), before = 0;
        bool paks = false, ue = false, liv = false;
        try
        {
            await releaseFiles(); // the content reader keeps containers open: an update replaces them
            for (int n = 1; n <= plans.Count; n++)
            {
                var plan = plans[n - 1];
                var (at, size, no) = (before, SizeOf(plan), n);
                void Show(InstallProgress p) => Dispatcher.UIThread.Post(() =>
                {
                    if (!Installing) return;
                    Percent = (at + p.Done * size) * 100 / total;
                    Step = L.F(p.Unpacking ? "Unpacking {0} ({1} of {2})" : "Installing {0} ({1} of {2})", p.Name, no, plans.Count);
                });
                var sort = settings.SortModsIntoFolders;
                // only the mod library's: what the player drops here may be their own work, and goes in as it is
                Action<string>? shine = _onInstalled != null ? LiveryIconFile.Shine : null;
                var r = await Task.Run(() => ModInstaller.Install(plan, g,
                    sort ? set => ModCategories.Detect(IoStoreToc.PathsOf(set)) : null, Show, isGameRunning: gameRunning, liveryIn: shine));
                before += size;
                if (r.Renamed.Count > 0) { ModOrganizer.Remap(settings, r.Renamed); settings.Save(); }
                all.AddRange(r.Installed); probs.AddRange(r.Problems);
                paks |= r.PaksChanged; ue |= r.Ue4ssChanged; liv |= r.LiveriesChanged;
            }
        }
        catch (Exception ex) { probs.Add(ex.Message); }
        finally { Installing = false; Busy = false; }
        if (probs.Count > 0 && all.Count == 0) { Error = string.Join("\n", probs); ReloadContent?.Invoke(); return; }
        Visible = false; Rows.Clear(); _plans.Clear();
        var installed = _onInstalled; _onInstalled = null;
        installed?.Invoke();
        done(new InstallResult(all, probs, paks, ue, liv));
        if (!paks && !ue) ReloadContent?.Invoke(); // else done() reloads
    }
}

// ================= mod profiles =================

/// <summary>Saved sets of mods: save what is on now under a name, switch to a set in one go (<see cref="ModProfiles"/>).</summary>
public sealed class ProfilesViewModel(Func<GameInstall?> game, Func<bool> gameRunning, Func<bool> modsBusy, LauncherSettings settings,
    Func<Task> releaseFiles, Func<IReadOnlyList<PakMod>> mods, Func<IReadOnlyList<Ue4ssMod>> ue4ss, Action<string> changed) : Observable
{
    /// <summary>Shows a message when no mod was switched (a profile saved or deleted, a switch refused): nothing to read again.</summary>
    public Action<string>? Said { get; set; }
    void Say(string text) => (Said ?? changed)(text);

    public ObservableCollection<string> Names { get; } = new(settings.ModProfiles.Select(p => p.Name));
    public string? Selected
    {
        get;
        set { field = value; Raise(); Raise(nameof(HasSelected)); Raise(nameof(Preview)); }
    } = settings.ActiveProfile != null && settings.ModProfiles.Any(p => p.Name == settings.ActiveProfile) ? settings.ActiveProfile : null;
    public bool HasSelected => Selected != null;
    public string NewName { get; set { field = value; Raise(); } } = "";
    public bool Busy { get; private set { field = value; Raise(); Raise(nameof(NotBusy)); } }
    public bool NotBusy => !Busy;
    public bool Editing { get; set { field = value; Raise(); } }

    ModProfile? Current => settings.ModProfiles.FirstOrDefault(p => p.Name == Selected);

    /// <summary>What switching to the picked profile changes.</summary>
    public string Preview
    {
        get
        {
            if (Current is not { } p) return L.T("Save the mods that are on now as a profile, to switch back to them in one click.");
            var d = ModProfiles.Diff(p, mods(), ue4ss());
            if (d.None && d.Missing.Count == 0) return L.T("These are the mods on now.");
            var parts = new List<string>();
            if (d.TurnOn.Count > 0) parts.Add(L.N(d.TurnOn.Count, "{0} mod on", "{0} mods on"));
            if (d.TurnOff.Count > 0) parts.Add(L.N(d.TurnOff.Count, "{0} mod off", "{0} mods off"));
            if (d.Ue4ss.Count > 0) parts.Add(L.N(d.Ue4ss.Count, "{0} UE4SS mod switched", "{0} UE4SS mods switched"));
            if (d.Missing.Count > 0) parts.Add(L.N(d.Missing.Count, "{0} no longer installed", "{0} no longer installed"));
            return L.F("Switching: {0}", string.Join(" · ", parts));
        }
    }
    public void RaisePreview() => Raise(nameof(Preview));

    public ICommand StartSave => new Command(() => { NewName = Selected ?? ""; Editing = true; });
    public ICommand CancelSave => new Command(() => Editing = false);

    public ICommand SaveCommand => new Command(() =>
    {
        var name = NewName.Trim();
        if (name.Length == 0) return;
        var p = ModProfiles.Capture(name, mods(), ue4ss());
        settings.ModProfiles.RemoveAll(x => x.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        settings.ModProfiles.Add(p);
        settings.ModProfiles.Sort((a, b) => string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase));
        settings.ActiveProfile = name;
        Save();
        Names.Clear(); foreach (var n in settings.ModProfiles.Select(x => x.Name)) Names.Add(n);
        Selected = name;
        Editing = false;
        Say(L.F("Profile {0} saved: {1} pak mods, {2} UE4SS mods.", name, p.Paks.Count, p.Ue4ss.Count));
    });

    public ICommand DeleteCommand => new Command(() =>
    {
        if (Selected is not { } name) return;
        settings.ModProfiles.RemoveAll(x => x.Name == name);
        if (settings.ActiveProfile == name) settings.ActiveProfile = null;
        Save();
        Names.Remove(name);
        Selected = null;
        Say(L.F("Profile {0} deleted (the mods stay as they are).", name));
    });

    public ICommand ApplyCommand => new Command(() => _ = ApplyAsync());

    async Task ApplyAsync()
    {
        if (Busy || Current is not { } p || game() is not { } g) return;
        if (gameRunning()) { Say(L.T("Close the game first: mods can't be switched while it runs.")); return; }
        if (modsBusy()) { Say(L.T("Mods are being updated: wait for it to finish.")); return; }
        Busy = true;
        try
        {
            await releaseFiles();
            var d = await Task.Run(() => ModProfiles.Apply(g, p, gameRunning));
            settings.ActiveProfile = p.Name;
            Save();
            changed(L.F("Switched to {0}: {1} on, {2} off.", p.Name, d.TurnOn.Count, d.TurnOff.Count) +
                    (d.Missing.Count > 0 ? " " + L.N(d.Missing.Count, "{0} mod of it is no longer installed.", "{0} mods of it are no longer installed.") : ""));
        }
        catch (Exception ex) { changed(L.F("Error: {0}", ex.Message)); }
        finally { Busy = false; }
    }

    void Save() { try { settings.Save(); } catch { } }
}

// ================= deleting mods =================

/// <summary>The box that asks before mods are deleted for good; switching them off instead is one of its buttons.</summary>
public sealed class ModDeleteBox(string title, IReadOnlyList<string> mods, bool anyOn, long size, Action delete, Action turnOff, Action close) : Observable
{
    public string Title => title;
    /// <summary>A folder of mods: which ones go.</summary>
    public string Names => mods.Count > 1 ? string.Join("\n", mods.Select(m => "• " + m)) : "";
    public bool HasNames => mods.Count > 1;
    public string Warning => mods.Count > 1
        ? L.T("This will permanently delete the mods. Are you sure you want to continue?")
        : L.T("This will permanently delete the mod. Are you sure you want to continue?");
    public string Hint => CanTurnOff
        ? mods.Count > 1 ? L.T("You can uncheck the mods if you want to deactivate them while keeping them.")
            : L.T("You can uncheck the mod if you want to deactivate it while keeping it.")
        : mods.Count > 1 ? L.T("The mods are off already: the game doesn't load them.") : L.T("The mod is off already: the game doesn't load it.");
    public bool CanTurnOff => anyOn;
    public string SizeText => Format.Size(size);
    public ICommand Delete => new Command(delete);
    public ICommand TurnOff => new Command(turnOff);
    public ICommand Close => new Command(close);
}

// ================= your liveries =================

public sealed class LiveryRow(UserLivery l, LiveriesViewModel owner) : Observable
{
    public UserLivery Livery { get; private set; } = l;
    /// <summary>The name the user gave it, or its folder's.</summary>
    public string Name => owner.NameOf(Livery);
    public string Detail => $"{(Name != Livery.Name ? Livery.Name + " · " : "")}{Format.Size(Livery.SizeBytes)} · {Livery.Modified:yyyy-MM-dd}";
    public Bitmap? Icon { get; set { field = value; Raise(); } }
    public bool Enabled
    {
        get => Livery.Enabled;
        set { if (value != Livery.Enabled) owner.Toggle(this, value); else Raise(); }
    }
    public void Changed(UserLivery l2) { Livery = l2; Raise(nameof(Enabled)); Raise(nameof(Name)); }
    internal void RaiseEnabled() => Raise(nameof(Enabled));
    public ICommand Delete => new Command(() => owner.Delete(this));
    public ICommand OpenFolder => new Command(() => Shell.Open(Livery.Folder));
}

public sealed class LiveryCar(string folder, string title, IEnumerable<LiveryRow> rows) : Observable
{
    public string Folder => folder;
    public string Title => title;
    public ObservableCollection<LiveryRow> Rows { get; } = new(rows);
    public string CountText => L.F("{0} of {1} on", Rows.Count(r => r.Enabled), Liveries.MaxPerCar);
    public void RaiseCount() => Raise(nameof(CountText));
}

/// <summary>
/// Your own liveries, the game's way (Documents\My Games\acr\Liveries, <see cref="Liveries"/>): listed by car, switched
/// on and off (a "_" in front of the folder's name), deleted to the Recycle Bin, installed from an archive.
/// </summary>
public sealed class LiveriesViewModel(Func<bool> gameRunning, Func<string, string?> carTitle, Action<string> status, Func<UserLivery, string>? nameOf = null) : Observable
{
    internal string NameOf(UserLivery l) => nameOf?.Invoke(l) ?? l.Name;
    public ObservableCollection<LiveryCar> Cars { get; } = [];
    public bool HasLiveries => Cars.Any(c => c.Rows.Count > 0);
    public bool NoFolder => !Directory.Exists(Liveries.Root);
    public string Summary { get; private set { field = value; Raise(); } } = "";
    public string RootText => Liveries.Root;

    public void Reload()
    {
        List<UserLivery> all;
        try { all = Liveries.List(); } catch (Exception ex) { status(L.F("Error: {0}", ex.Message)); all = []; }
        Cars.Clear();
        foreach (var g in all.GroupBy(l => l.Car).OrderBy(g => carTitle(g.Key) ?? g.Key, StringComparer.CurrentCultureIgnoreCase))
            Cars.Add(new LiveryCar(g.Key, carTitle(g.Key) ?? g.Key, g.OrderBy(NameOf, StringComparer.CurrentCultureIgnoreCase).Select(l => new LiveryRow(l, this))));
        Summary = L.F("{0} liveries · {1} on", all.Count, all.Count(l => l.Enabled));
        Raise(nameof(HasLiveries)); Raise(nameof(NoFolder));
        _ = LoadIconsAsync();
    }

    async Task LoadIconsAsync()
    {
        foreach (var row in Cars.SelectMany(c => c.Rows).ToList())
        {
            if (!row.Livery.HasIcon) continue;
            try
            {
                var path = row.Livery.Icon;
                row.Icon = await Task.Run(() => { using var s = File.OpenRead(path); return Bitmap.DecodeToWidth(s, 64); });
            }
            catch { }
        }
    }

    internal void Toggle(LiveryRow row, bool on)
    {
        try
        {
            var folder = Liveries.SetEnabled(row.Livery, on, gameRunning);
            row.Changed(row.Livery with { Folder = folder, Enabled = on });
            status(L.F(on ? "Livery {0} on." : "Livery {0} off.", row.Name) + (gameRunning() ? " " + L.T("The game picks it up at its next start.") : ""));
        }
        catch (Exception ex) { status(ex is ModOperationException && ex.Message.StartsWith("The game reads at most", StringComparison.Ordinal)
                                   ? L.F("The game reads at most {0} liveries per car: switch one off first.", Liveries.MaxPerCar)
                                   : ex is ModOperationException ? L.T("The game only picks up liveries while it is closed: close it first.") : L.F("Error: {0}", ex.Message));
                               row.RaiseEnabled(); }
        foreach (var c in Cars) c.RaiseCount();
        Summary = L.F("{0} liveries · {1} on", Cars.Sum(c => c.Rows.Count), Cars.Sum(c => c.Rows.Count(r => r.Enabled)));
    }

    internal void Delete(LiveryRow row)
    {
        try
        {
            Liveries.Delete(row.Livery);
            status(L.F("Livery {0} moved to the Recycle Bin.", row.Name));
        }
        catch (Exception ex) { status(L.F("Error: {0}", ex.Message)); }
        Reload();
    }

    public ICommand OpenRoot => new Command(() => { if (Directory.Exists(Liveries.Root)) Shell.Open(Liveries.Root); });
    public ICommand ReloadCommand => new Command(Reload);
}

// ================= launcher updates =================

/// <summary>Is a newer launcher out? Asked at start (unless switched off) and from Settings (<see cref="UpdateCheck"/>).</summary>
/// <summary>One line of the release notes in the update window.</summary>
public sealed class UpdateNoteRow(UpdateCheck.NoteLine line)
{
    public string Text => line.Text;
    public bool IsHeading => line.Kind == UpdateCheck.NoteKind.Heading;
    public bool IsBullet => line.Kind == UpdateCheck.NoteKind.Bullet;
    public bool IsText => line.Kind == UpdateCheck.NoteKind.Text;
}

/// <summary>
/// A newer launcher on GitHub: a window in the middle of the screen when the launcher starts (the version, Get the update,
/// Not now, and the release's list of fixes and changes below). Not now leaves a small box in the top bar, where the
/// build number was; a click on it opens the window again. It comes back at the next start until the update is in.
/// Get the update downloads and installs it (<see cref="LauncherUpdate"/>); a launcher that wasn't installed by its setup
/// opens the release's page instead.
/// </summary>
/// <param name="modsBusy">A job writes into the mods folder: waited for.</param>
/// <param name="mayClose"><see cref="MainViewModel.MayClose"/>.</param>
/// <param name="exit">Closes the launcher without asking.</param>
public sealed class UpdateViewModel(LauncherSettings settings, Func<bool> modsBusy, Func<bool> gameOn, Func<Action, bool> mayClose, Action exit) : Observable
{
    UpdateCheck.Found? _found;
    string? _shownFor;
    public bool Available => _found != null;
    public string Text => _found == null ? "" : L.F("ACR Launcher {0} is out (you have {1}).", _found.Version, UpdateCheck.Current);

    // --- the window ---
    public bool PopupOpen { get; private set { field = value; Raise(); Raise(nameof(ShowChip)); } }
    /// <summary>The small box in the top bar: the update was put off (Not now).</summary>
    public bool ShowChip => Available && !PopupOpen;
    public string PopupTitle => _found == null ? "" : L.F("ACR Launcher {0} is out", _found.Version);
    public string PopupSub => L.F("You have {0}. Your settings, setups and mods are kept when you update.", UpdateCheck.Current);
    public string ChipText => _found == null ? "" : L.F("Update {0}", _found.Version);
    public IReadOnlyList<UpdateNoteRow> Notes { get; private set { field = value; Raise(); Raise(nameof(HasNotes)); } } = [];
    public bool HasNotes => Notes.Count > 0;
    public ICommand ShowPopup => new Command(() => { if (_found != null) PopupOpen = true; });
    public ICommand ClosePopup => new Command(() => PopupOpen = false);
    public string Status { get; private set { field = value; Raise(); } } = "";
    public bool Checking { get; private set { field = value; Raise(); } }

    public bool CheckAtStart
    {
        get => settings.CheckForUpdates;
        set { settings.CheckForUpdates = value; try { settings.Save(); } catch { } Raise(); }
    }

    public async Task CheckAsync(bool byHand)
    {
        if (Checking) return;
        if (Working) { if (byHand) PopupOpen = true; return; }
        Checking = true;
        Status = L.T("Asking GitHub…");
        try
        {
            _found = await UpdateCheck.CheckAsync();
            Status = _found != null ? L.F("Version {0} is out.", _found.Version) : L.F("You have the latest version ({0}).", UpdateCheck.Current);
        }
        catch (Exception ex) { Status = L.F("GitHub couldn't be reached: {0}", ex.Message); }
        finally { Checking = false; }
        Notes = UpdateCheck.ParseNotes(_found?.Notes).Select(n => new UpdateNoteRow(n)).ToList();
        foreach (var p in new[] { nameof(Available), nameof(ShowChip), nameof(Text), nameof(PopupTitle), nameof(ChipText), nameof(ShowPageLink) }) Raise(p);
        // once per version and launcher run (the check every 6 hours doesn't open it again); Check now always does
        if (_found != null && (byHand || _shownFor != _found.Version)) { _shownFor = _found.Version; PopupOpen = true; }
    }

    // --- downloading and installing ---
    static readonly string Dir = AppContext.BaseDirectory;
    bool CanInstall => _found?.File != null && LauncherUpdate.CanInstall(Dir);
    /// <summary>Besides the button that downloads: the release's page, also the way out when the download fails.</summary>
    public bool ShowPageLink => CanInstall;

    CancellationTokenSource? _stop;
    public bool Downloading { get; private set { field = value; RaiseWork(); } }
    public bool Installing { get; private set { field = value; RaiseWork(); } }
    public bool Working => Downloading || Installing;
    public bool NotWorking => !Working;
    public double Percent { get; private set { field = value; Raise(); Raise(nameof(WorkText)); } }
    public string WorkText => Downloading ? L.F("Downloading… {0:0} %", Math.Floor(Percent)) + (_found?.File is { } f ? " · " + Format.Size(f.Size) : "")
        : Installing && modsBusy() ? L.T("Mods are being updated: wait for it to finish.")
        : L.T("The launcher closes, updates itself and opens again in a few seconds.");
    public string Error { get; private set { field = value; Raise(); Raise(nameof(HasError)); } } = "";
    public bool HasError => Error != "";
    void RaiseWork() { foreach (var p in new[] { nameof(Downloading), nameof(Installing), nameof(Working), nameof(NotWorking), nameof(WorkText) }) Raise(p); }

    public ICommand GetCommand => new Command(() => _ = GetAsync());
    public ICommand StopCommand => new Command(() => _stop?.Cancel());
    public ICommand OpenPageCommand => new Command(() => Shell.Open(_found?.Url ?? UpdateCheck.ReleasesPage));

    async Task GetAsync()
    {
        if (Working) return;
        if (_found?.File is not { } file || !CanInstall) { Shell.Open(_found?.Url ?? UpdateCheck.ReleasesPage); return; }
        Error = "";
        using var stop = _stop = new CancellationTokenSource();
        try
        {
            Percent = 0;
            Downloading = true;
            ActionLog.Add("downloading " + file.Name);
            var progress = new Progress<(long Done, long Total)>(p => Percent = 100.0 * p.Done / Math.Max(1, p.Total));
            var err = await Task.Run(() => LauncherUpdate.DownloadAsync(file, progress, stop.Token));
            if (err == Downloads.Cancelled) return;
            if (err != null) { ActionLog.Add("update: " + err); Error = L.F("Error: {0}", err); return; }
            if (gameOn()) { Error = L.T("Close the game first, then get the update."); return; }
            Installing = true;
            Downloading = false;
            await Task.Delay(1500, stop.Token); // long enough to read why the launcher closes
            while (modsBusy()) { Raise(nameof(WorkText)); await Task.Delay(300, stop.Token); }
            Raise(nameof(WorkText));
            // edits not saved: the box asks, over this window; closing all the same goes on from there
            if (mayClose(() => _ = InstallAsync(file))) await InstallAsync(file);
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { App.LogError(ex); Error = L.F("Error: {0}", ex.Message); }
        finally { _stop = null; Downloading = false; Installing = false; }
    }

    async Task InstallAsync(LauncherUpdate.Package file)
    {
        Installing = true;
        try
        {
            ActionLog.Add("installing " + file.Name);
            if (OperatingSystem.IsWindows()) LauncherUpdate.StartSetup(file, Dir);
            else
            {
                // ready before the files change: the new launcher is started by this one
                var start = new System.Diagnostics.ProcessStartInfo(Path.Combine(Dir, "AcrLauncher")) { UseShellExecute = false, WorkingDirectory = Dir };
                await Task.Run(() => LauncherUpdate.Unpack(Path.Combine(LauncherUpdate.Folder, file.Name), Dir));
                Program.Instance?.Dispose(); // the new one may open
                using var _ = System.Diagnostics.Process.Start(start);
            }
            exit();
        }
        catch (Exception ex)
        {
            App.LogError(ex);
            Error = L.F("The update couldn't be installed: {0}", ex.Message);
            Installing = false;
        }
    }

    public ICommand CheckNowCommand => new Command(() => _ = CheckAsync(byHand: true));
}

/// <summary>Opens a folder, file or web page the way Windows does.</summary>
static class Shell
{
    public static void Open(string target)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(target) { UseShellExecute = true }); } catch { }
    }

    /// <summary>An Explorer window on the file's folder, the file picked.</summary>
    public static void Reveal(string file)
    {
        if (!OperatingSystem.IsWindows()) { Open(Path.GetDirectoryName(file)!); return; }
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { Open(Path.GetDirectoryName(file)!); }
    }
}
