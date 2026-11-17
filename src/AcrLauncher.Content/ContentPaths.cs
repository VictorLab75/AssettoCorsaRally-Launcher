namespace AcrLauncher.Content;

public static class ContentPaths
{
    /// <summary>Decoded menu images (PNG), keyed by asset + container fingerprint; safe to delete.</summary>
    public static string ImageCache =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "cache", "images");
}
