namespace AcrLauncher.Core;

/// <summary>
/// The user folders as the game sees them. On Windows they are Windows' own. On Linux the game runs under Proton, which
/// gives it a Windows drive of its own (the "prefix": <c>steamapps/compatdata/3917090/pfx</c> in the Steam library), so its
/// saves, its settings and what its UE4SS mods exchange with the launcher are in there. The launcher's own files (settings,
/// caches) never go through here: they stay in the PC's normal folders.
/// </summary>
public static class GameFolders
{
    static GameInstall? _game;

    /// <summary>The install the folders belong to (<see cref="GameLocator.Find"/> sets it). Only matters on Linux.</summary>
    public static GameInstall? Game
    {
        get => _game ?? (OperatingSystem.IsWindows() ? null : GameLocator.Find());
        set => _game = value;
    }

    /// <summary>The game's %LOCALAPPDATA%.</summary>
    public static string LocalAppData => OperatingSystem.IsWindows()
        ? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData) : Path.Combine(User, "AppData", "Local");

    /// <summary>The game's Documents folder.</summary>
    public static string Documents => OperatingSystem.IsWindows()
        ? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) : DocumentsIn(User);

    /// <summary>The game's Proton prefix (the folder holding drive_c), whether it exists yet or not; null on Windows, or
    /// when no install was found.</summary>
    public static string? Prefix =>
        OperatingSystem.IsWindows() ? null
        : Environment.GetEnvironmentVariable("ACR_PROTON_PREFIX") is { Length: > 0 } env ? env
        : Game is { } g ? PrefixOf(g.Root, GameLocator.SteamLibraries()) : null;

    /// <summary>False only on Linux before the game's first start: Proton makes the prefix then.</summary>
    public static bool Ready => OperatingSystem.IsWindows() || Prefix is { } p && File.Exists(Path.Combine(p, "user.reg"));

    // no install found: a folder that doesn't exist, so everything reads as "nothing there yet"
    static string User => UserIn(Prefix ?? Path.Combine(Path.GetTempPath(), "acr-no-proton-prefix"));

    /// <summary>The prefix of a game folder: in its own Steam library, where Steam puts it, else in another library that has it.</summary>
    internal static string? PrefixOf(string gameRoot, IEnumerable<string> libraries)
    {
        static string In(string steamapps) => Path.Combine(steamapps, "compatdata", GameInstall.SteamAppId, "pfx");
        // <library>/steamapps/common/<installdir>
        var common = Directory.GetParent(Path.GetFullPath(gameRoot));
        var own = common is { Name: "common", Parent: { } steamapps } ? In(steamapps.FullName) : null;
        if (own != null && Directory.Exists(own)) return own;
        return libraries.Select(l => In(Path.Combine(l, "steamapps"))).FirstOrDefault(Directory.Exists) ?? own;
    }

    /// <summary>Proton's Windows user is always "steamuser".</summary>
    internal static string UserIn(string prefix) => Path.Combine(prefix, "drive_c", "users", "steamuser");

    /// <summary>"Documents"; prefixes made by an old Proton have "My Documents".</summary>
    internal static string DocumentsIn(string user)
    {
        var docs = Path.Combine(user, "Documents");
        var old = Path.Combine(user, "My Documents");
        return !Directory.Exists(docs) && Directory.Exists(old) ? old : docs;
    }
}
