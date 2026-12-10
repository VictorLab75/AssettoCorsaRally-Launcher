using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <param name="Folder">The launcher's folder for it in the UE4SS list ("Debug/Probes"; "" = none), from <see cref="Ue4ssMods.FoldersTxt"/>.</param>
public sealed record Ue4ssMod(string Name, string Directory, bool Enabled, bool InModsTxt, bool HasEnabledTxt, string Folder = "");

/// <summary>UE4SS Lua/C++ mods: folders under ue4ss\Mods, switched in Mods\mods.txt ("Name : 1").</summary>
public static class Ue4ssMods
{
    static readonly Regex Line = new(@"^\s*(?<name>[^;:\r\n][^:\r\n]*?)\s*:\s*(?<v>[01])\s*$");
    /// <summary>Folders UE4SS ships that are not mods.</summary>
    static readonly HashSet<string> NotMods = new(StringComparer.OrdinalIgnoreCase) { "shared" };

    public static string ModsTxt(GameInstall g) => Path.Combine(g.Ue4ssModsDir, "mods.txt");

    public static bool Installed(GameInstall g) => Directory.Exists(g.Ue4ssModsDir);

    /// <summary>
    /// The launcher's folders for UE4SS mods ("Name = Debug/Probes" per line). UE4SS loads only mods directly in Mods\, so
    /// the folders exist in the launcher's list only; the file sits beside mods.txt (UE4SS ignores it).
    /// </summary>
    public static string FoldersTxt(GameInstall g) => Path.Combine(g.Ue4ssModsDir, "acrlauncher-folders.txt");

    public static Dictionary<string, string> ReadFolders(string path)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        foreach (var l in File.ReadAllLines(path))
        {
            if (l.TrimStart().StartsWith('#')) continue;
            var eq = l.IndexOf('=');
            if (eq <= 0) continue;
            var folder = CleanFolder(l[(eq + 1)..]);
            if (folder.Length > 0) map[l[..eq].Trim()] = folder;
        }
        return map;
    }

    /// <summary>"Debug\ probes/" → "Debug/probes": segments trimmed, empty ones dropped.</summary>
    public static string CleanFolder(string? folder) =>
        string.Join("/", (folder ?? "").Split('/', '\\').Select(s => s.Trim()).Where(s => s.Length > 0));

    /// <summary>Puts a mod in a folder of the launcher's UE4SS list ("" = none); the other lines stay.</summary>
    public static void SetFolder(GameInstall g, string name, string folder)
    {
        var path = FoldersTxt(g);
        var map = ReadFolders(path);
        folder = CleanFolder(folder);
        if (folder.Length == 0) map.Remove(name); else map[name] = folder;
        var lines = new List<string> { "# ACR Launcher: folders of the UE4SS mods list (only in the launcher; UE4SS loads every mod from Mods\\)" };
        lines.AddRange(map.OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).Select(kv => $"{kv.Key} = {kv.Value}"));
        File.WriteAllLines(path, lines);
    }

    public static Dictionary<string, bool> ReadModsTxt(string path)
    {
        var map = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        if (!File.Exists(path)) return map;
        foreach (var l in File.ReadAllLines(path))
        {
            var m = Line.Match(l);
            if (m.Success) map[m.Groups["name"].Value] = m.Groups["v"].Value == "1";
        }
        return map;
    }

    public static List<Ue4ssMod> List(GameInstall g)
    {
        if (!Installed(g)) return [];
        var txt = ReadModsTxt(ModsTxt(g));
        var folders = ReadFolders(FoldersTxt(g));
        return Directory.EnumerateDirectories(g.Ue4ssModsDir)
            .Select(d => (dir: d, name: Path.GetFileName(d)))
            .Where(x => !NotMods.Contains(x.name))
            .Select(x =>
            {
                var hasEnabledTxt = File.Exists(Path.Combine(x.dir, "enabled.txt"));
                var inTxt = txt.TryGetValue(x.name, out var on);
                return new Ue4ssMod(x.name, x.dir, (inTxt && on) || hasEnabledTxt, inTxt, hasEnabledTxt,
                    folders.TryGetValue(x.name, out var f) ? f : "");
            })
            .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// Sets "Name : 0/1" in mods.txt, keeping every other line as it is. UE4SS also loads a mod that has an
    /// enabled.txt, so disabling renames that file to enabled.txt.off (and enabling renames it back).
    /// </summary>
    public static void SetEnabled(GameInstall g, string name, bool enable)
    {
        var path = ModsTxt(g);
        var lines = File.Exists(path) ? File.ReadAllLines(path).ToList() : [];
        var value = enable ? "1" : "0";
        var idx = lines.FindIndex(l => Line.Match(l) is { Success: true } m &&
                                       string.Equals(m.Groups["name"].Value, name, StringComparison.OrdinalIgnoreCase));
        if (idx >= 0) lines[idx] = $"{name} : {value}";
        else
        {
            // Keep UE4SS's convention of the built-in keybinds entry last.
            var kb = lines.FindIndex(l => l.TrimStart().StartsWith("Keybinds", StringComparison.OrdinalIgnoreCase));
            lines.Insert(kb >= 0 ? kb : lines.Count, $"{name} : {value}");
        }
        File.WriteAllLines(path, lines);

        var dir = Path.Combine(g.Ue4ssModsDir, name);
        var on = Path.Combine(dir, "enabled.txt");
        var off = on + ".off";
        if (!enable && File.Exists(on)) File.Move(on, off, overwrite: true);
        if (enable && File.Exists(off) && !File.Exists(on)) File.Move(off, on);
    }
}
