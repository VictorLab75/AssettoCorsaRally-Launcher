using System.Windows.Input;
using AcrLauncher.Core;

namespace AcrLauncher.App;

/// <summary>One copy in the "installed more than once" window.</summary>
public sealed class ModCopyRow(ModCopy copy, bool newest, bool selected) : Observable
{
    public ModCopy Copy => copy;
    public string Where => copy.Folder == "" ? "~mods" : copy.Folder;
    public string FileNames => string.Join(", ", copy.Mods.Select(m => m.Name));
    public string Detail => $"{(copy.Enabled ? L.T("Switched on") : L.T("Switched off"))} · {copy.Modified:yyyy-MM-dd HH:mm} · {Format.Size(copy.SizeBytes)}";
    public bool Newest => newest;
    public bool Selected { get; set { field = value; Raise(); } } = selected;
}

/// <summary>A mod is installed more than once: which copy is kept (<see cref="ModTwins"/>). One mod at a time.</summary>
public sealed class ModTwinsViewModel(LauncherSettings settings, Func<ModTwin, ModCopy, Task> keep, Action<string> say) : Observable
{
    List<ModTwin> _found = [];
    int _check;

    public ModTwin? Current { get; private set { field = value; RaiseAll(); } }
    public bool IsOpen => Current != null;
    public IReadOnlyList<ModCopyRow> Copies { get; private set; } = [];
    public string Title => Current is { } c ? L.F("{0} is installed {1} times", c.Name, c.Copies.Count) : "";
    /// <summary>"1 of 3" when several mods are there more than once.</summary>
    public string Count => _found.Count > 1 ? L.F("{0} of {1}", 1, _found.Count) : "";
    public string DeleteText => Current is { Copies.Count: > 2 } ? L.T("Keep this copy, delete the others") : L.T("Keep this copy, delete the other");

    /// <summary>A choice is being carried out (or waits for a job in the mods folder): no second click.</summary>
    public bool Idle { get; private set { field = value; Raise(); } } = true;
    /// <summary>What is going on, or why it didn't work: shown in the window, which covers the status line.</summary>
    public string Message { get; internal set { field = value; Raise(); Raise(nameof(HasMessage)); } } = "";
    public bool HasMessage => Message != "";

    void RaiseAll() { foreach (var p in new[] { nameof(IsOpen), nameof(Copies), nameof(Title), nameof(Count), nameof(DeleteText) }) Raise(p); }

    /// <summary>After each scan of the mods. Nothing is asked while the game runs: no mod can be deleted then.</summary>
    public async Task CheckAsync(IReadOnlyList<PakMod> mods, bool gameRunning)
    {
        var mine = ++_check;
        List<ModTwin> found = [];
        if (!gameRunning)
            try { found = await Task.Run(() => ModTwins.Find(mods).Where(t => !settings.TwinsKept.Contains(t.Key)).ToList()); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // files on the move: the next scan tells
        if (mine != _check) return;
        _found = found.Where(t => !settings.TwinsKept.Contains(t.Key)).ToList(); // again: one may have been left as it is meanwhile
        Show();
    }

    void Show()
    {
        var next = _found.FirstOrDefault();
        if (next != null && Current?.Key == next.Key) { Raise(nameof(Count)); return; } // the choice made so far stays
        Copies = next?.Copies.Select((c, i) => new ModCopyRow(c, i == 0 && c.Modified > next.Copies[1].Modified, i == 0)).ToList() ?? [];
        Message = "";
        Current = next;
    }

    public ICommand KeepCommand => new Command(() =>
    {
        if (Idle && Current is { } twin && Copies.FirstOrDefault(c => c.Selected) is { } row) _ = KeepAsync(twin, row.Copy);
    });

    async Task KeepAsync(ModTwin twin, ModCopy copy)
    {
        Idle = false;
        try { await keep(twin, copy); }
        finally { Idle = true; }
    }

    /// <summary>Not asked again for these copies, until one of them changes.</summary>
    public ICommand KeepAllCommand => new Command(() =>
    {
        if (Current is not { } twin) return;
        settings.TwinsKept.Add(twin.Key);
        if (settings.TwinsKept.Count > 100) settings.TwinsKept.RemoveAt(0);
        try { settings.Save(); } catch (Exception ex) { say(L.F("Could not save settings: {0}", ex.Message)); }
        _found.RemoveAll(t => t.Key == twin.Key); // by key: a new reading of the mods makes new objects for the same copies
        Show();
    });
}
