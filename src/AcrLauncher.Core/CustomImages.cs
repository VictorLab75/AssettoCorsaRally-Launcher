using System.Security.Cryptography;
using System.Text;

namespace AcrLauncher.Core;

/// <summary>
/// Pictures the user picks for the launcher: a car's own picture, a picture for a livery
/// that isn't stock (a mod's livery), or a main stage's picture. Only the launcher shows them;
/// the game's files are never touched. The picked file is copied into the launcher's data folder, so moving or
/// deleting the original doesn't lose it, and <see cref="LauncherSettings.CarImages"/> maps the key to the copy.
/// </summary>
public static class CustomImages
{
    public static string DefaultDir =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "custom_images");

    public static readonly string[] Extensions = [".png", ".jpg", ".jpeg", ".webp", ".bmp"];

    /// <summary>Key of a car's own picture: the card key ("row@mod id"), so two mods adding the same row stay apart.</summary>
    public static string CarKey(string cardKey) => "car:" + cardKey;
    /// <summary>Key of a main stage's picture, for all its variants from the same mod (null: the game's).</summary>
    public static string StageKey(string trackRow, string? modId) => $"stage:{trackRow}@{modId ?? "stock"}";
    /// <summary>Key of a livery's picture on one car.</summary>
    public static string LiveryKey(string cardKey, string liveryRow) => $"livery:{cardKey}/{liveryRow}";

    /// <summary>Key of the icon the user picked for a livery (its picture, <see cref="LiveryKey"/>, is the car wearing it).</summary>
    public static string LiveryIconKey(string cardKey, string liveryRow) => $"liveryicon:{cardKey}/{liveryRow}";

    /// <summary>Copies <paramref name="source"/> into <paramref name="dir"/> under a name made from the key
    /// (a picture picked again for the same key replaces the old copy) and returns the copy's path.</summary>
    public static string Store(string dir, string source, string key)
    {
        var ext = Path.GetExtension(source).ToLowerInvariant();
        if (!Extensions.Contains(ext)) throw new InvalidDataException($"{Path.GetFileName(source)} is not a picture the launcher reads ({string.Join(", ", Extensions)}).");
        Directory.CreateDirectory(dir);
        var stem = FileStem(key);
        var dest = Path.Combine(dir, stem + ext);
        if (Path.GetFullPath(source).Equals(Path.GetFullPath(dest), StringComparison.OrdinalIgnoreCase)) return dest; // the copy itself picked
        // the old picture only goes once the new one is there
        var tmp = dest + ".tmp";
        File.Copy(source, tmp, overwrite: true);
        File.Move(tmp, dest, overwrite: true);
        foreach (var old in Directory.GetFiles(dir, stem + ".*"))
            if (!Path.GetFileName(old).Equals(stem + ext, StringComparison.OrdinalIgnoreCase)) File.Delete(old);
        return dest;
    }

    /// <summary>Deletes the stored copy for a key, when it is in <paramref name="dir"/>.</summary>
    public static void Remove(string dir, string? storedPath)
    {
        if (storedPath == null) return;
        var full = Path.GetFullPath(storedPath);
        if (full.StartsWith(Path.GetFullPath(dir) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
            File.Delete(full);
    }

    /// <summary>A file name for the key: its readable part (letters, digits, - _) plus a short hash of the whole key.</summary>
    internal static string FileStem(string key)
    {
        var safe = new string(key.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_').ToArray());
        if (safe.Length > 80) safe = safe[..80];
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..10].ToLowerInvariant();
        return $"{safe}-{hash}";
    }
}
