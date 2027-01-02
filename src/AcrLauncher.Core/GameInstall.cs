using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>Paths of one Assetto Corsa Rally install.</summary>
public sealed record GameInstall(string Root, string? BuildId)
{
    public const string SteamAppId = "3917090";

    public string PaksDir => Path.Combine(Root, "acr", "Content", "Paks");
    public string ModsDir => Path.Combine(PaksDir, "~mods");
    /// <summary>Where disabled pak mods are kept, same relative layout as <see cref="ModsDir"/>.</summary>
    public string DisabledModsDir => Path.Combine(Root, "ACR-Disabled-Mods");
    public string Win64Dir => Path.Combine(Root, "acr", "Binaries", "Win64");
    /// <summary>UE4SS's own folder: <c>Win64\ue4ss</c> (UE4SS 3, and what the launcher installs), or Win64 itself for the
    /// older flat layout (UE4SS.dll and Mods\ right beside acr.exe, no ue4ss folder).</summary>
    public string Ue4ssDir => !Directory.Exists(Path.Combine(Win64Dir, "ue4ss")) && File.Exists(Path.Combine(Win64Dir, "UE4SS.dll"))
        ? Win64Dir : Path.Combine(Win64Dir, "ue4ss");
    public string Ue4ssModsDir => Path.Combine(Ue4ssDir, "Mods");
    public string GameExe => Path.Combine(Win64Dir, "acr.exe");

    public static string SavedDir =>
        Path.Combine(GameFolders.LocalAppData, "acr", "Saved");

    public bool LooksValid => File.Exists(GameExe) || Directory.Exists(PaksDir);

    /// <summary>Opens an install at a known folder and reads its build id from the Steam manifest next to it.</summary>
    public static GameInstall FromFolder(string root)
    {
        root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        // <library>\steamapps\common\<installdir>  ->  <library>\steamapps\appmanifest_<id>.acf
        var steamapps = Directory.GetParent(root)?.Parent?.FullName;
        string? build = null;
        if (steamapps != null)
        {
            var acf = Path.Combine(steamapps, $"appmanifest_{SteamAppId}.acf");
            if (File.Exists(acf)) build = Vdf.ReadValue(File.ReadAllText(acf), "buildid");
        }
        return new GameInstall(root, build);
    }
}

public static class GameLocator
{
    /// <summary>The folder the player chose in Settings (<see cref="LauncherSettings.GameDir"/>); null: Steam says where the game is.
    /// Without the game in it (moved, a drive not plugged in) it is passed over.</summary>
    public static string? Chosen { get; set; }

    const string UsualName = "Assetto Corsa Rally";

    /// <summary>The install a picked folder means: the folder itself, one it is in (acr, Paks, Win64…), or the game in a Steam
    /// library that was picked. Null: the game isn't there.</summary>
    public static GameInstall? FromPicked(string folder)
    {
        static GameInstall? At(string? dir)
        {
            if (string.IsNullOrEmpty(dir)) return null;
            var g = GameInstall.FromFolder(dir);
            return File.Exists(g.GameExe) ? g : null;
        }
        folder = Path.GetFullPath(folder);
        var up = new DirectoryInfo(folder);
        for (var i = 0; up != null && i < 5; i++, up = up.Parent)
            if (At(up.FullName) is { } g) return g;
        foreach (var under in new[] { "", "common", Path.Combine("steamapps", "common"), Path.Combine("SteamLibrary", "steamapps", "common") })
            if (At(Path.Combine(folder, under, UsualName)) is { } g) return g;
        return null;
    }

    /// <summary>Finds the install: explicit folder, then ACR_GAME_DIR, then the player's <see cref="Chosen"/> one, then the Steam libraries.</summary>
    public static GameInstall? Find(string? explicitFolder = null)
    {
        foreach (var candidate in Candidates(explicitFolder))
        {
            var g = GameInstall.FromFolder(candidate);
            if (g.LooksValid) { GameFolders.Game = g; return g; }
        }
        return null;
    }

    static IEnumerable<string> Candidates(string? explicitFolder)
    {
        if (!string.IsNullOrWhiteSpace(explicitFolder)) { yield return explicitFolder; yield break; }
        var env = Environment.GetEnvironmentVariable("ACR_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        if (!string.IsNullOrWhiteSpace(Chosen)) yield return Chosen;
        foreach (var lib in SteamLibraries())
        {
            var steamapps = Path.Combine(lib, "steamapps");
            var acf = Path.Combine(steamapps, $"appmanifest_{GameInstall.SteamAppId}.acf");
            if (!File.Exists(acf)) continue;
            var dir = Vdf.ReadValue(File.ReadAllText(acf), "installdir") ?? UsualName;
            yield return Path.Combine(steamapps, "common", dir);
        }
    }

    public static IEnumerable<string> SteamLibraries()
    {
        var roots = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            foreach (var (hive, key, name) in new[]
            {
                (Microsoft.Win32.Registry.CurrentUser, @"Software\Valve\Steam", "SteamPath"),
                (Microsoft.Win32.Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Valve\Steam", "InstallPath"),
            })
            {
                try { if (hive.OpenSubKey(key)?.GetValue(name) is string p) roots.Add(p); } catch { /* ignore */ }
            }
            roots.Add(@"C:\Program Files (x86)\Steam");
        }
        else
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            roots.Add(Path.Combine(home, ".local", "share", "Steam"));
            roots.Add(Path.Combine(home, ".steam", "steam")); // usually a link to the one above
            roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam")); // Flatpak
            roots.Add(Path.Combine(home, "snap", "steam", "common", ".local", "share", "Steam"));
        }
        return LibrariesOf(roots);
    }

    /// <summary>The Steam folders that exist among <paramref name="roots"/>, each followed by the libraries it lists.</summary>
    internal static IEnumerable<string> LibrariesOf(IEnumerable<string> roots)
    {
        var seen = new HashSet<string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (var r in roots)
        {
            var norm = Path.GetFullPath(r);
            if (!Directory.Exists(norm)) continue;
            if (!OperatingSystem.IsWindows() && Directory.ResolveLinkTarget(norm, true) is { } real) norm = real.FullName;
            if (seen.Add(norm)) yield return norm;
            var vdf = Path.Combine(norm, "steamapps", "libraryfolders.vdf");
            if (!File.Exists(vdf)) continue;
            foreach (var lib in Vdf.ReadAllValues(File.ReadAllText(vdf), "path"))
            {
                var p = Path.GetFullPath(lib);
                if (Directory.Exists(p) && seen.Add(p)) yield return p;
            }
        }
    }
}

/// <summary>Just enough of Valve's KeyValues text format for manifests and library lists.</summary>
public static class Vdf
{
    static Regex Pair(string key) =>
        new("\"" + Regex.Escape(key) + "\"\\s+\"((?:[^\"\\\\]|\\\\.)*)\"", RegexOptions.IgnoreCase);

    public static string? ReadValue(string text, string key)
    {
        var m = Pair(key).Match(text);
        return m.Success ? Unescape(m.Groups[1].Value) : null;
    }

    public static IEnumerable<string> ReadAllValues(string text, string key) =>
        Pair(key).Matches(text).Select(m => Unescape(m.Groups[1].Value));

    static string Unescape(string s) => s.Replace("\\\\", "\\").Replace("\\\"", "\"");
}
