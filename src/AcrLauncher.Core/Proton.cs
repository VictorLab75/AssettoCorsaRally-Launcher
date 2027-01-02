using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>What starting and watching the game takes on Linux, where Steam runs it under Proton (Wine).</summary>
public static class Proton
{
    const string FlatpakSteam = "com.valvesoftware.Steam";

    /// <summary>Loaders that go beside acr.exe under the name of a Windows DLL (UE4SS, AcrFmodMix). Wine loads its own DLL
    /// of that name instead, unless the prefix says otherwise.</summary>
    static readonly string[] Loaders = ["dwmapi", "version", "xinput1_3"];

    /// <summary>
    /// Makes Wine load the loaders that are in the game's folder: the "native, then builtin" setting winecfg makes, for
    /// acr.exe only, in the prefix's user.reg (the same as WINEDLLOVERRIDES in the launch options, without asking the player
    /// to type it). A setting the player made is left alone. Only while the game is closed: Wine writes the file back when
    /// it ends. True when something was added.
    /// </summary>
    public static bool AllowLoaders(GameInstall game, string? prefix)
    {
        if (prefix == null) return false;
        var reg = Path.Combine(prefix, "user.reg");
        if (!File.Exists(reg)) return false; // no first start yet
        var dlls = Loaders.Where(d => File.Exists(Path.Combine(game.Win64Dir, d + ".dll"))).ToList();
        if (dlls.Count == 0) return false;
        var before = File.ReadAllText(reg, Encoding.Latin1); // every byte kept as it is
        var after = WithOverrides(before, Path.GetFileName(game.GameExe), dlls);
        if (after == before) return false;
        var tmp = reg + ".acrlauncher.tmp";
        File.WriteAllText(tmp, after, Encoding.Latin1);
        File.Move(tmp, reg, overwrite: true);
        return true;
    }

    /// <summary>A user.reg with "native,builtin" for each DLL not set yet for <paramref name="exe"/>.</summary>
    internal static string WithOverrides(string reg, string exe, IEnumerable<string> dlls)
    {
        var key = $@"[Software\\Wine\\AppDefaults\\{exe}\\DllOverrides]";
        var head = Regex.Match(reg, "^" + Regex.Escape(key) + "[^\n]*\n(#[^\n]*\n)*", RegexOptions.Multiline | RegexOptions.IgnoreCase);
        var body = "";
        if (head.Success)
        {
            var from = head.Index + head.Length;
            var next = reg.IndexOf("\n[", Math.Max(0, from - 1), StringComparison.Ordinal);
            body = reg[from..Math.Max(from, next < 0 ? reg.Length : next)];
        }
        var add = string.Concat(dlls.Where(d => !Regex.IsMatch(body, $"^\"\\*?{Regex.Escape(d)}\"=", RegexOptions.Multiline | RegexOptions.IgnoreCase))
            .Select(d => $"\"{d}\"=\"native,builtin\"\n"));
        if (add == "") return reg;
        return head.Success ? reg.Insert(head.Index + head.Length, add)
            : reg.TrimEnd('\n') + $"\n\n{key} {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\n{add}";
    }

    /// <summary>A process of one of <paramref name="names"/> (without .exe) runs. Under Wine a process may carry the name of
    /// its main thread, so the program it was started as counts too; Steam's helpers, which have acr.exe among their
    /// arguments, don't.</summary>
    internal static bool IsRunning(IReadOnlyCollection<string> names, string proc = "/proc")
    {
        try
        {
            foreach (var dir in Directory.EnumerateDirectories(proc))
            {
                if (!Path.GetFileName(dir).All(char.IsAsciiDigit)) continue;
                try
                {
                    if (IsGame(File.ReadAllText(Path.Combine(dir, "comm")), File.ReadAllText(Path.Combine(dir, "cmdline")), names)) return true;
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // it just ended, or isn't ours
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    internal static bool IsGame(string comm, string cmdline, IReadOnlyCollection<string> names)
    {
        var program = cmdline.Split('\0')[0];
        program = program[(program.LastIndexOfAny(['/', '\\']) + 1)..];
        comm = comm.TrimEnd('\n'); // Linux keeps 15 characters of it
        return names.Select(n => n + ".exe").Any(exe => program.Equals(exe, StringComparison.OrdinalIgnoreCase)
            || comm.Equals(exe.Length > 15 ? exe[..15] : exe, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Asks Steam to open a steam:// address: the Steam the game belongs to (Flatpak or the system's), else
    /// whatever the desktop opens such addresses with.</summary>
    internal static void OpenSteam(string uri, string? gameRoot)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Exception? last = null;
        foreach (var (exe, args) in SteamCommands(uri, gameRoot, Directory.Exists(Path.Combine(home, ".var", "app", FlatpakSteam)),
                     Directory.Exists(Path.Combine(home, ".local", "share", "Steam")) || Directory.Exists(Path.Combine(home, ".steam", "steam"))))
        {
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) psi.ArgumentList.Add(a);
            try { using var p = Process.Start(psi); if (p != null) return; }
            catch (System.ComponentModel.Win32Exception e) { last = e; } // not installed: the next one
        }
        throw last ?? new InvalidOperationException("Steam not found");
    }

    internal static List<(string Exe, string[] Args)> SteamCommands(string uri, string? gameRoot, bool flatpak, bool system)
    {
        var list = new List<(string, string[])> { ("steam", [uri]), ("xdg-open", [uri]) };
        if (flatpak)
            list.Insert(!system || gameRoot?.Contains("/" + FlatpakSteam + "/") == true ? 0 : 1, ("flatpak", ["run", FlatpakSteam, uri]));
        return list;
    }
}
