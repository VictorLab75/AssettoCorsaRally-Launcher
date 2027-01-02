namespace AcrLauncher.Content;

public static class ContentPaths
{
    /// <summary>Decoded menu images (PNG), "slot_version.png" (<see cref="ContentReader.CacheKey"/>); safe to delete.</summary>
    public static string ImageCache { get; set; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "cache", "images");

    /// <summary>The same pictures made smaller for where they are shown, one folder per width ("w360"…); safe to delete.</summary>
    public static string ThumbCache(int width) => Path.Combine(ImageCache, "w" + width);
}

/// <summary>
/// The picture caches' files are named "slot_version.png": one slot per picture, so a picture that changes (a mod
/// updated, a game update) replaces its earlier file instead of piling up beside it.
/// </summary>
public static class ImageCacheFiles
{
    public static string Hash(string s) =>
        Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(s)))[..20].ToLowerInvariant();

    /// <summary>Deletes the slot's other versions in a folder (all but <paramref name="keep"/>).</summary>
    public static void DropOlder(string dir, string slot, string keep)
    {
        try
        {
            foreach (var f in Directory.EnumerateFiles(dir, slot + "_*.png"))
                if (!string.Equals(f, keep, StringComparison.OrdinalIgnoreCase))
                    try { File.Delete(f); } catch { }
        }
        catch { }
    }

    /// <summary>
    /// Clears what an earlier launcher left: files of the old naming (no slot, never replaced: 1+ GB after a few
    /// updates) and unfinished writes. Run once in the background at start.
    /// </summary>
    public static void Tidy(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return;
            foreach (var f in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
            {
                var name = Path.GetFileName(f);
                // a .tmp being written right now is left (one from a run that stopped is an hour old)
                if (name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1)
                    || name.EndsWith(".png", StringComparison.OrdinalIgnoreCase) && !name.Contains('_'))
                    try { File.Delete(f); } catch { }
            }
        }
        catch { }
    }
}
