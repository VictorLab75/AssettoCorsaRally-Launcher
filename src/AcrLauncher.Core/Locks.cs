namespace AcrLauncher.Core;

/// <summary>Names of the locks the launcher's programs share, one set per player.</summary>
public static class Locks
{
    /// <summary>On Windows a lock of the player's session. On Linux those are per terminal or menu start, so the
    /// launcher and acrl wouldn't see each other: one for the PC, with the player's name in it.</summary>
    public static string Name(string name) => OperatingSystem.IsWindows() ? @"Local\" + name : $@"Global\{name}.{Environment.UserName}";
}
