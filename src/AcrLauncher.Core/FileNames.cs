namespace AcrLauncher.Core;

/// <summary>File names both Windows and the game (under Proton too) accept: Linux itself would allow nearly everything.</summary>
public static class FileNames
{
    static readonly char[] Bad = OperatingSystem.IsWindows() ? Path.GetInvalidFileNameChars()
        : [.. "\"<>|:*?\\/", .. Enumerable.Range(0, 32).Select(i => (char)i)];

    /// <summary>The characters a file name can't have.</summary>
    public static char[] Invalid => [.. Bad];
}
