namespace AcrLauncher.Core;

/// <summary>The drive a folder is on. On Linux the root of every path is "/", which is often another (small) drive than
/// the one the folder is on: there the folder itself is asked about.</summary>
public static class Drives
{
    public static DriveInfo Of(string path) => new(NameOf(path, OperatingSystem.IsWindows()));

    /// <summary>What to ask about: the drive's letter on Windows, else the folder, or the nearest one above it that is there.</summary>
    internal static string NameOf(string path, bool windows)
    {
        path = Path.GetFullPath(path);
        var root = Path.GetPathRoot(path)!;
        if (windows) return root;
        while (!Directory.Exists(path) && Path.GetDirectoryName(path) is { Length: > 0 } up) path = up;
        return path;
    }
}
