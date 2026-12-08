using System.Collections.ObjectModel;
using System.Windows.Input;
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
        Cars = cars;
        Car = item.Car == null ? null : cars.FirstOrDefault(c => c.Folder.Equals(item.Car, StringComparison.OrdinalIgnoreCase));
    }

    public InstallItem Item { get; }
    public IReadOnlyList<CarChoice> Cars { get; }
    public string KindText => Item.Kind switch
    {
        InstallKind.Pak => L.T("Pak mod"),
        InstallKind.Ue4ss => L.T("UE4SS mod"),
        _ => L.T("Livery"),
    };
    public string Name { get => Item.Name; set { Item.Name = value; Raise(); } }
    public bool Selected { get => Item.Selected; set { Item.Selected = value; Raise(); } }
    public bool IsLivery => Item.Kind == InstallKind.Livery;
    public CarChoice? Car
    {
        get;
        set { field = value; Item.Car = value?.Folder; Raise(); Raise(nameof(NeedsCar)); }
    }
    public bool NeedsCar => IsLivery && Car == null;
    public string Detail => Item.Kind switch
    {
        InstallKind.Pak when Item.Updates != null => L.F("Updates {0} · {1}", Item.Updates, Format.Size(Item.SizeBytes)),
        InstallKind.Pak => L.N(Item.Files.Count(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) && !Item.Files.Any(g => g.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))),
                               "{0} container", "{0} containers") + " · " + Format.Size(Item.SizeBytes),
        InstallKind.Ue4ss => L.F("Into ue4ss\\Mods, switched on · {0}", Format.Size(Item.SizeBytes)),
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

    public async Task OpenAsync(IReadOnlyList<string> paths)
    {
        if (Busy || paths.Count == 0) return;
        if (game() is not { } g) return;
        _plans.Clear(); Rows.Clear(); Error = ""; Note = "";
        Title = paths.Count == 1 ? Path.GetFileName(Path.TrimEndingDirectorySeparator(paths[0])) : L.N(paths.Count, "{0} item", "{0} items");
        Visible = true;
        Busy = true;
        var cars = Liveries.Cars().Select(c => new CarChoice(c, carTitle(c) ?? c)).OrderBy(c => c.Title, StringComparer.CurrentCultureIgnoreCase).ToList();
        var installed = mods();
        var problems = new List<string>();
        int ignored = 0;
        foreach (var p in paths)
        {
            try
            {
                var plan = await Task.Run(() => ModInstaller.Plan(p, g, installed, cars.Select(c => c.Folder).ToList()));
                _plans.Add(plan);
                ignored += plan.Ignored;
                foreach (var it in plan.Items) Rows.Add(new InstallRow(it, cars));
            }
            catch (Exception ex) { problems.Add($"{Path.GetFileName(p)}: {ex.Message}"); }
        }
        Busy = false;
        if (Rows.Count == 0)
            Error = (problems.Count > 0 ? string.Join("\n", problems) + "\n" : "") +
                    L.T("No pak mod (.pak / .utoc / .ucas), UE4SS mod (Scripts\\main.lua) or livery (livery.json, body_livery_*.dds) found in it.");
        else
        {
            Error = string.Join("\n", problems);
            Note = ignored > 0 ? L.N(ignored, "{0} other file (readme, pictures…) is left out.", "{0} other files (readme, pictures…) are left out.") : "";
        }
    }

    public ICommand CancelCommand => new Command(() => { if (!Busy) { Visible = false; Rows.Clear(); _plans.Clear(); } });

    public ICommand InstallCommand => new Command(() => _ = InstallAsync());

    async Task InstallAsync()
    {
        if (Busy || game() is not { } g) return;
        if (gameRunning()) { Error = L.T("Close the game first: mods and liveries only go in while it is closed."); return; }
        if (modsBusy()) { Error = L.T("Mods are being updated: wait for it to finish."); return; }
        if (Rows.Any(r => r.Selected && r.NeedsCar)) { Error = L.T("Pick the car each livery is for."); return; }
        if (!Rows.Any(r => r.Selected)) { Error = L.T("Nothing picked to install."); return; }
        Busy = true; Error = "";
        var all = new List<string>(); var probs = new List<string>();
        bool paks = false, ue = false, liv = false;
        try
        {
            await releaseFiles(); // the content reader keeps containers open: an update replaces them
            foreach (var plan in _plans)
            {
                var sort = settings.SortModsIntoFolders;
                var r = await Task.Run(() => ModInstaller.Install(plan, g,
                    sort ? set => ModCategories.Detect(IoStoreToc.PathsOf(set)) : null, isGameRunning: gameRunning));
                all.AddRange(r.Installed); probs.AddRange(r.Problems);
                paks |= r.PaksChanged; ue |= r.Ue4ssChanged; liv |= r.LiveriesChanged;
            }
        }
        catch (Exception ex) { probs.Add(ex.Message); }
        finally { Busy = false; }
        if (probs.Count > 0 && all.Count == 0) { Error = string.Join("\n", probs); return; }
        Visible = false; Rows.Clear(); _plans.Clear();
        done(new InstallResult(all, probs, paks, ue, liv));
    }
}

// ================= mod profiles =================

/// <summary>Saved sets of mods: save what is on now under a name, switch to a set in one go (<see cref="ModProfiles"/>).</summary>
public sealed class ProfilesViewModel(Func<GameInstall?> game, Func<bool> gameRunning, Func<bool> modsBusy, LauncherSettings settings,
    Func<Task> releaseFiles, Func<IReadOnlyList<PakMod>> mods, Func<IReadOnlyList<Ue4ssMod>> ue4ss, Action<string> changed) : Observable
{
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
        changed(L.F("Profile {0} saved: {1} pak mods, {2} UE4SS mods.", name, p.Paks.Count, p.Ue4ss.Count));
    });

    public ICommand DeleteCommand => new Command(() =>
    {
        if (Selected is not { } name) return;
        settings.ModProfiles.RemoveAll(x => x.Name == name);
        if (settings.ActiveProfile == name) settings.ActiveProfile = null;
        Save();
        Names.Remove(name);
        Selected = null;
        changed(L.F("Profile {0} deleted (the mods stay as they are).", name));
    });

    public ICommand ApplyCommand => new Command(() => _ = ApplyAsync());

    async Task ApplyAsync()
    {
        if (Busy || Current is not { } p || game() is not { } g) return;
        if (gameRunning()) { changed(L.T("Close the game first: mods can't be switched while it runs.")); return; }
        if (modsBusy()) { changed(L.T("Mods are being updated: wait for it to finish.")); return; }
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

// ================= your liveries =================

public sealed class LiveryRow(UserLivery l, LiveriesViewModel owner) : Observable
{
    public UserLivery Livery { get; private set; } = l;
    public string Name => Livery.Name;
    public string Detail => $"{Format.Size(Livery.SizeBytes)} · {Livery.Modified:yyyy-MM-dd}";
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
public sealed class LiveriesViewModel(Func<bool> gameRunning, Func<string, string?> carTitle, Action<string> status) : Observable
{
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
            Cars.Add(new LiveryCar(g.Key, carTitle(g.Key) ?? g.Key, g.OrderBy(l => l.Name, StringComparer.CurrentCultureIgnoreCase).Select(l => new LiveryRow(l, this))));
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
                row.Icon = await Task.Run(() => { using var s = File.OpenRead(path); return new Bitmap(s); });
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
public sealed class UpdateViewModel(LauncherSettings settings) : Observable
{
    UpdateCheck.Found? _found;
    public bool Available => _found != null && settings.SkippedUpdate != _found.Version;
    public string Text => _found == null ? "" : L.F("ACR Launcher {0} is out (you have {1}).", _found.Version, UpdateCheck.Current);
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
        Checking = true;
        Status = L.T("Asking GitHub…");
        try
        {
            _found = await UpdateCheck.CheckAsync();
            Status = _found != null ? L.F("Version {0} is out.", _found.Version) : L.F("You have the latest version ({0}).", UpdateCheck.Current);
            if (byHand && _found != null && settings.SkippedUpdate == _found.Version) { settings.SkippedUpdate = null; try { settings.Save(); } catch { } }
        }
        catch (Exception ex) { Status = L.F("GitHub couldn't be reached: {0}", ex.Message); }
        finally { Checking = false; }
        Raise(nameof(Available)); Raise(nameof(Text));
    }

    public ICommand OpenCommand => new Command(() => Shell.Open(_found?.Url ?? UpdateCheck.ReleasesPage));
    public ICommand SkipCommand => new Command(() =>
    {
        if (_found == null) return;
        settings.SkippedUpdate = _found.Version;
        try { settings.Save(); } catch { }
        Raise(nameof(Available));
    });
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
        try { System.Diagnostics.Process.Start("explorer.exe", $"/select,\"{file}\""); } catch { Open(Path.GetDirectoryName(file)!); }
    }
}
