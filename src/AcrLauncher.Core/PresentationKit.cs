namespace AcrLauncher.Core;

/// <summary>The files behind the Mod presentation page: its templates, the photo mod, the servers the user replaced.</summary>
public static class PresentationKit
{
    public const string PhotoMod = "StageMenuShots";

    /// <summary>The "presentation" folder next to the launcher, or above it (a debug build: the repository's).</summary>
    public static string FindKit()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "presentation", "gantry_view.bin.gz"))) return Path.Combine(d.FullName, "presentation");
        return Path.Combine(AppContext.BaseDirectory, "presentation");
    }

    /// <summary>map-services.txt next to the launcher's settings, for who runs their own map servers.</summary>
    public static string[] ServerList()
    {
        try
        {
            var f = Path.Combine(Path.GetDirectoryName(LauncherSettings.DefaultPath)!, "map-services.txt");
            return File.Exists(f) ? File.ReadAllLines(f) : [];
        }
        catch (IOException) { return []; }
    }

    /// <summary>Puts the photo mod in the game with the stage's list of pictures and switches it on. The player's keys
    /// (config.txt) and saved cameras stay.</summary>
    public static void InstallPhotoMod(GameInstall g, PresentationProject p, string? bundled = null)
    {
        var from = bundled ?? QuickLaunch.BundledDir(PhotoMod);
        var to = Path.Combine(g.Ue4ssModsDir, PhotoMod);
        Directory.CreateDirectory(Path.Combine(to, "Scripts"));
        File.Copy(Path.Combine(from, "Scripts", "main.lua"), Path.Combine(to, "Scripts", "main.lua"), overwrite: true);
        if (!File.Exists(Path.Combine(to, "config.txt"))) File.Copy(Path.Combine(from, "config.txt"), Path.Combine(to, "config.txt"));
        File.WriteAllText(Path.Combine(to, "shots.txt"), p.ShotsFile());
        Ue4ssMods.SetEnabled(g, PhotoMod, true);
    }

    /// <summary>The newest "NAME.png", "NAME_1.png"… in a folder (the photo mod never writes over a picture).</summary>
    public static string? NewestShot(string dir, string name)
    {
        if (!Directory.Exists(dir)) return null;
        return Directory.EnumerateFiles(dir, name + "*.png").Where(f =>
        {
            var rest = Path.GetFileNameWithoutExtension(f)[name.Length..];
            return rest.Length == 0 || rest[0] == '_' && rest.Length > 1 && rest[1..].All(char.IsAsciiDigit);
        }).MaxBy(File.GetLastWriteTimeUtc);
    }
}
