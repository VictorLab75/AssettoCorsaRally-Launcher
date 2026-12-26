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
    public string Ue4ssDir => Path.Combine(Win64Dir, "ue4ss");
    public string Ue4ssModsDir => Path.Combine(Ue4ssDir, "Mods");
    public string GameExe => Path.Combine(Win64Dir, "acr.exe");

    /// <summary>
    /// %LOCALAPPDATA% as the game sees it. On Linux ACR runs under Steam's Proton, which keeps Windows' app data
    /// inside the game's Steam library (steamapps/compatdata/&lt;appid&gt;/pfx/drive_c/users/steamuser/AppData/Local);
    /// the native launcher's own ~/.local/share is a different folder. Elsewhere, the PC's own.
    /// </summary>
    public static string GameLocalAppData => ProtonAppDataLocal(GameLocator.ResolvedRoot) ?? LocalAppDataNative;

    static string LocalAppDataNative => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    /// <summary>%LOCALAPPDATA% as the game sees it when <paramref name="gameRoot"/> is a Steam install; null on
    /// Windows or for a non-Steam folder. Does not require Proton to have created the prefix yet.</summary>
    internal static string? ProtonAppDataLocal(string? gameRoot)
    {
        if (OperatingSystem.IsWindows() || string.IsNullOrWhiteSpace(gameRoot)) return null;
        var common = Directory.GetParent(Path.GetFullPath(gameRoot));
        var steamapps = common?.Parent;
        if (common == null || steamapps == null
            || !common.Name.Equals("common", StringComparison.OrdinalIgnoreCase)
            || !steamapps.Name.Equals("steamapps", StringComparison.OrdinalIgnoreCase)) return null;
        var pfx = Path.Combine(steamapps.FullName, "compatdata", SteamAppId, "pfx");
        return Path.Combine(pfx, "drive_c", "users", "steamuser", "AppData", "Local");
    }

    public static string SavedDir => Path.Combine(GameLocalAppData, "acr", "Saved");
    /// <summary>%LOCALAPPDATA%\AcrLauncher: files the game's UE4SS mods exchange with the launcher.</summary>
    public static string HandoffDir => Path.Combine(GameLocalAppData, "AcrLauncher");

    public bool LooksValid => File.Exists(GameExe) || Directory.Exists(PaksDir);

    /// <summary>Opens an install at a known folder and reads its build id from the Steam manifest next to it.</summary>
    public static GameInstall FromFolder(string root)
    {
        root = Path.GetFullPath(root.TrimEnd('\\', '/'));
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
    /// <summary>Root of the install found by the last <see cref="Find"/>, cached so static paths never rediscover.</summary>
    internal static string? ResolvedRoot { get; private set; }

    /// <summary>Finds the install: explicit folder, then ACR_GAME_DIR, then the Steam libraries.</summary>
    public static GameInstall? Find(string? explicitFolder = null)
    {
        foreach (var candidate in Candidates(explicitFolder))
        {
            var g = GameInstall.FromFolder(candidate);
            if (g.LooksValid) { ResolvedRoot = g.Root; return g; }
        }
        ResolvedRoot = null;
        return null;
    }

    static IEnumerable<string> Candidates(string? explicitFolder)
    {
        if (!string.IsNullOrWhiteSpace(explicitFolder)) { yield return explicitFolder; yield break; }
        var env = Environment.GetEnvironmentVariable("ACR_GAME_DIR");
        if (!string.IsNullOrWhiteSpace(env)) yield return env;
        foreach (var lib in SteamLibraries())
        {
            var steamapps = Path.Combine(lib, "steamapps");
            var acf = Path.Combine(steamapps, $"appmanifest_{GameInstall.SteamAppId}.acf");
            if (!File.Exists(acf)) continue;
            var dir = Vdf.ReadValue(File.ReadAllText(acf), "installdir") ?? "Assetto Corsa Rally";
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
        }
        if (OperatingSystem.IsWindows()) roots.Add(@"C:\Program Files (x86)\Steam");
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        roots.Add(Path.Combine(home, ".local", "share", "Steam"));
        roots.Add(Path.Combine(home, ".steam", "steam"));
        // Flatpak Steam
        roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".local", "share", "Steam"));
        roots.Add(Path.Combine(home, ".var", "app", "com.valvesoftware.Steam", ".steam", "steam"));

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in roots)
        {
            var norm = Path.GetFullPath(r);
            if (!Directory.Exists(norm)) continue;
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
