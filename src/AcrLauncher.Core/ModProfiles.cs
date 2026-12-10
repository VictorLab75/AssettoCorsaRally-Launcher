namespace AcrLauncher.Core;

/// <summary>A named set of mods to play with: the pak mods (by id) and UE4SS mods (by name) that are on in it.</summary>
public sealed class ModProfile
{
    public string Name { get; set; } = "";
    public List<string> Paks { get; set; } = [];
    public List<string> Ue4ss { get; set; } = [];
    public DateTime Saved { get; set; }
}

/// <summary>
/// Mod profiles: save which mods are on, switch to a saved set in one go. The launcher's own containers (mod fixes,
/// merged tables, pacenotes) and its quick launch UE4SS mod follow the mods by themselves, so profiles leave them out.
/// </summary>
public static class ModProfiles
{
    static bool Counts(PakMod m) => !ModFixes.IsFix(m) && !TableMods.IsOwn(m) && !PacenoteEdits.IsOwn(m) && !CarTunes.IsOwn(m);
    static bool Counts(Ue4ssMod u) => !u.Name.Equals(QuickLaunch.ModName, StringComparison.OrdinalIgnoreCase);

    public static ModProfile Capture(string name, IEnumerable<PakMod> mods, IEnumerable<Ue4ssMod> ue4ss) => new()
    {
        Name = name.Trim(),
        Paks = mods.Where(m => m.Enabled && Counts(m)).Select(m => m.Id).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
        Ue4ss = ue4ss.Where(u => u.Enabled && Counts(u)).Select(u => u.Name).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(),
        Saved = DateTime.Now,
    };

    /// <summary>What switching to a profile changes.</summary>
    /// <param name="Missing">mods of the profile no longer installed.</param>
    public sealed record Changes(List<PakMod> TurnOn, List<PakMod> TurnOff, List<(string Name, bool On)> Ue4ss, List<string> Missing)
    {
        public bool None => TurnOn.Count == 0 && TurnOff.Count == 0 && Ue4ss.Count == 0;
    }

    public static Changes Diff(ModProfile p, IReadOnlyList<PakMod> mods, IReadOnlyList<Ue4ssMod> ue4ss)
    {
        var want = new HashSet<string>(p.Paks, StringComparer.OrdinalIgnoreCase);
        var counted = mods.Where(Counts).ToList();
        var on = counted.Where(m => !m.Enabled && want.Contains(m.Id)).ToList();
        var off = counted.Where(m => m.Enabled && !want.Contains(m.Id)).ToList();
        var missing = p.Paks.Where(id => !counted.Any(m => m.Id.Equals(id, StringComparison.OrdinalIgnoreCase))).ToList();
        var wantUe = new HashSet<string>(p.Ue4ss, StringComparer.OrdinalIgnoreCase);
        var ue = ue4ss.Where(Counts).Where(u => u.Enabled != wantUe.Contains(u.Name)).Select(u => (u.Name, !u.Enabled)).ToList();
        missing.AddRange(p.Ue4ss.Where(n => !ue4ss.Any(u => u.Name.Equals(n, StringComparison.OrdinalIgnoreCase))));
        return new Changes(on, off, ue, missing);
    }

    /// <summary>Switches the mods to the profile (pak mods all or nothing, see <see cref="ModStore.SetEnabled(GameInstall, IEnumerable{PakMod}, bool, Func{bool}?)"/>).</summary>
    public static Changes Apply(GameInstall game, ModProfile p, Func<bool>? isGameRunning = null)
    {
        var d = Diff(p, ModScanner.ScanAll(game), Ue4ssMods.List(game));
        if (d.None) return d;
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException("Assetto Corsa Rally is running; close it before changing mods.");
        ModStore.SetEnabled(game, d.TurnOff, false, isGameRunning);
        try { ModStore.SetEnabled(game, d.TurnOn, true, isGameRunning); }
        catch
        {
            // the switch-off went through, the switch-on didn't: back as it was
            try { ModStore.SetEnabled(game, ModScanner.ScanAll(game).Where(m => d.TurnOff.Any(o => o.Id.Equals(m.Id, StringComparison.OrdinalIgnoreCase))), true, isGameRunning); } catch { }
            throw;
        }
        foreach (var (name, on) in d.Ue4ss) Ue4ssMods.SetEnabled(game, name, on);
        return d;
    }
}
