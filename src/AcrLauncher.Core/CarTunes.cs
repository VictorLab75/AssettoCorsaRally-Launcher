using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// The Car Tuner's paks (ACR Launcher Prototype): one container per tuned car in ~mods\AcrLauncher Tunes\&lt;car&gt;, named
/// "AcrLauncherTune-&lt;car&gt;_10_P" so it loads after the car's mod and after the launcher's fix of it
/// (<see cref="TableMods.PakOrder"/>: 1103 against 1003 for a fix, 103 for a plain "_P" mod). It holds only the car's
/// physics packages the tune changed. Like the fixes and the merged tables, it is the launcher's own: not listed as a
/// mod, not checked, not merged.
/// </summary>
public static partial class CarTunes
{
    public const string Folder = "AcrLauncher Tunes";
    const string Prefix = "AcrLauncherTune-";
    const string Suffix = "_10_P";

    public static string Dir(GameInstall game) => Path.Combine(game.ModsDir, Folder);
    public static string CarDir(GameInstall game, string carId) => Path.Combine(Dir(game), Safe(carId));
    public static string DisabledCarDir(GameInstall game, string carId) => Path.Combine(game.DisabledModsDir, Folder, Safe(carId));

    public static string StemFor(string carId) => Prefix + Safe(carId) + Suffix;

    /// <summary>One of the Car Tuner's containers (on or off).</summary>
    public static bool IsOwn(PakMod m) => IsOwnName(m.Name);
    public static bool IsOwnName(string baseName) =>
        baseName.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase) && baseName.EndsWith(Suffix, StringComparison.OrdinalIgnoreCase);

    /// <summary>The car a tune container is for ("AcrLauncherTune-FordFocusWRC01_10_P" → FordFocusWRC01).</summary>
    public static string? CarOf(string baseName) => IsOwnName(baseName) ? baseName[Prefix.Length..^Suffix.Length] : null;

    static string Safe(string s) => Unsafe().Replace(s, "_");

    [GeneratedRegex(@"[^A-Za-z0-9._-]")]
    private static partial Regex Unsafe();
}
