namespace AcrLauncher.Core;

/// <summary>A UE4SS probe the ACR Launcher Prototype ships (ue4ss\probes\&lt;Name&gt; next to the launcher).</summary>
/// <param name="Summary">One line: what it is for.</param>
/// <param name="Description">What it shows and does, its keys and files.</param>
public sealed record BundledProbe(string Name, string Summary, string Description);

/// <summary>
/// The UE4SS probes of ACR Launcher Prototype: test and tuning mods for the game (car effects, damage, stickers, the
/// sound mixer, the probe hub, the free camera; quick launch is the launcher's own and ships in every build). The
/// prototype installs a missing one switched off (filed under Debug/Probes in the launcher's UE4SS list) and offers to
/// update one whose script differs from the bundled copy. It only ever writes Scripts\main.lua: the files a probe
/// writes itself (keys.txt, keys-user.txt, hub-state.txt, mixer-values.txt, logs) are never touched.
/// </summary>
public static class ProbeMods
{
    public const string Folder = "Debug/Probes";

    public static readonly IReadOnlyList<BundledProbe> All =
    [
        new("AcrProbeHub",
            ("Cycles the probes: one probe at a time listens to its keys and shows its overlay."),
            ("Keys: F11 / F12 previous / next probe, F9 shows the active probe's keys for a few seconds, F10 shows or hides the probes' overlay text. " +
                "The other probes stay loaded but ignore their keys and hide their text (background work, such as the sound mixer's levels, keeps running). " +
                "The cycle order comes from probes.txt next to its Scripts folder; the active probe and the overlay state are kept in hub-state.txt. " +
                "Without the hub, every probe acts as if it were the active one.")),
        new("AcrCarFxProbe",
            ("Shows what the game's car systems do to the player car's materials (dirt, rain on the windows, lamp glow)."),
            ("On screen (top right, nothing to press): the car class, its mesh components by kind, the lamp and glass material slots in detail, " +
                "and the windscreen rain components live. Written every 10 s to carfx-<car class>.txt (every material of every mesh component: dynamic " +
                "instance or not, its VehicleFX_Mask texture, lamp intensities) and windshield-reflect-<car class>.txt. " +
                "Use: drive a stock car and a modded car on a wet or snowy stage, switch the headlights, compare the files. Read only, no hooks.")),
        new("AcrDamageProbe",
            ("Shows the player car's damage state on screen and logs every hit."),
            ("On screen (top right, nothing to press): the event's damage options (damage on or off, the Collisions level), the car's " +
                "DamageCollisionsMultiplier, every damageable part with its life (0-100) and state, damaged parts first, and the last hits. " +
                "Log: damage-log.csv, one line per part per hit (time, map, part, life before and after, state, camera position). " +
                "Small drops from wear are summed apart. Read only, no hooks.")),
        new("AcrStickerProbe",
            ("Shows how the game builds the runtime stickers (race plates, location logo, crew names) of every car in the scene."),
            ("On screen (top left, nothing to press), per car: the livery row and customization asset, the projector actor class and active sets, " +
                "the livery contexts (default texture, render target, pieces), the stickers component's atlases and rows, and every projector's region and UV bounds. " +
                "Each new state is written to sticker-log.txt. Read only, no hooks.")),
        new("AcrSoundMixer",
            ("Mixes the sound of converted cars live in game, group by group, then gives the numbers to copy into the car's sound bank."),
            ("Sets the acMix* global FMOD parameters a converted car's bank carries (a gain in dB per sound group, 0 = as built), plus the " +
                "turbo (whistle, hiss, blow-off) and gearbox whine volumes of the car's audio component. Pages per car follow the car that is loaded. " +
                "Keys (numpad, changeable here): previous / next group, -1 / +1 dB and -5 / +5 dB, mute, switch car page, save. " +
                "Levels are kept in mixer-values.txt and shown on screen. A car whose bank has no mixer parameters ignores it.")),
        new("FreeCam",
            ("Lets the Photo Mode free camera fly anywhere on the stage."),
            ("Uses the game's own PhotoMode.UnlockFreeCam setting. Keys (in Photo Mode, free camera, changeable here): F4 cycles the mode " +
                "(fly anywhere without collision, fly anywhere, stock), Page Up / numpad + faster, Page Down / numpad - slower, Home / numpad * resets the speed.")),
        new(QuickLaunch.ModName,
            ("Starts a stage, an event or a rally straight from game start, with what you picked in the launcher."),
            ("The launcher's own quick-launch mod (every build installs it when you quick launch): it drives the game's menus as a player would, " +
                "sets the car, stage, livery and options you picked, and skips the splash screens.")),
    ];

    public static BundledProbe? Find(string name) => All.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The bundled copies (ue4ss\probes next to the launcher; quick launch has its own folder).</summary>
    public static string BundledDir(string name) =>
        name.Equals(QuickLaunch.ModName, StringComparison.OrdinalIgnoreCase) ? QuickLaunch.BundledModDir
        : Path.Combine(AppContext.BaseDirectory, "ue4ss", "probes", name);

    public enum State { NotBundled, Missing, Same, Differs }

    public static State StateOf(GameInstall g, string name)
    {
        var src = Path.Combine(BundledDir(name), "Scripts", "main.lua");
        if (!File.Exists(src)) return State.NotBundled;
        var dst = Path.Combine(g.Ue4ssModsDir, name, "Scripts", "main.lua");
        if (!File.Exists(dst)) return State.Missing;
        return File.ReadAllBytes(dst).AsSpan().SequenceEqual(File.ReadAllBytes(src)) ? State.Same : State.Differs;
    }

    /// <summary>Copies the bundled script (and README) into the game's UE4SS mods; nothing else of the mod is touched.</summary>
    public static void Install(GameInstall g, string name)
    {
        var src = BundledDir(name);
        var dst = Path.Combine(g.Ue4ssModsDir, name);
        Directory.CreateDirectory(Path.Combine(dst, "Scripts"));
        File.Copy(Path.Combine(src, "Scripts", "main.lua"), Path.Combine(dst, "Scripts", "main.lua"), overwrite: true);
        if (File.Exists(Path.Combine(src, "README.md"))) File.Copy(Path.Combine(src, "README.md"), Path.Combine(dst, "README.md"), overwrite: true);
    }

    /// <summary>
    /// Installs the bundled probes the game doesn't have yet: switched off (unless mods.txt already lists them) and filed
    /// under <see cref="Folder"/>. Returns their names. Quick launch is left to the launcher's own install.
    /// </summary>
    public static List<string> InstallMissing(GameInstall g)
    {
        var done = new List<string>();
        if (!Ue4ssMods.Installed(g)) return done;
        var txt = Ue4ssMods.ReadModsTxt(Ue4ssMods.ModsTxt(g));
        var folders = Ue4ssMods.ReadFolders(Ue4ssMods.FoldersTxt(g));
        foreach (var p in All)
        {
            if (p.Name == QuickLaunch.ModName || StateOf(g, p.Name) != State.Missing) continue;
            Install(g, p.Name);
            if (!txt.ContainsKey(p.Name)) Ue4ssMods.SetEnabled(g, p.Name, false);
            if (!folders.ContainsKey(p.Name)) Ue4ssMods.SetFolder(g, p.Name, Folder);
            done.Add(p.Name);
        }
        return done;
    }
}
