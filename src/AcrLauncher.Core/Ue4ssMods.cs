using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <param name="Folder">The launcher's folder for it in the UE4SS list ("Debug/Probes"; "" = none), from <see cref="Ue4ssMods.FoldersTxt"/>.</param>
public sealed record Ue4ssMod(string Name, string Directory, bool Enabled, bool InModsTxt, bool HasEnabledTxt, string Folder = "");

/// <summary>UE4SS Lua/C++ mods: folders under ue4ss\Mods, switched in Mods\mods.txt ("Name : 1").</summary>
public static class Ue4ssMods
{
    static readonly Regex Line = new(@"^\s*(?<name>[^;:\r\n][^:\r\n]*?)\s*:\s*(?<v>[01])\s*$");
    /// <summary>Folders that are not the player's mods: one UE4SS ships, and the launcher's own extras (switched in its Settings).</summary>
    static readonly HashSet<string> NotMods = new(StringComparer.OrdinalIgnoreCase) { "shared", Extras.ModName };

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

    /// <summary>UE4SS starts this mod: on in mods.txt, or by its enabled.txt.</summary>
    public static bool IsOn(GameInstall g, string name) =>
        ReadModsTxt(ModsTxt(g)).TryGetValue(name, out var on) && on || File.Exists(Path.Combine(g.Ue4ssModsDir, name, "enabled.txt"));

    /// <summary>
    /// Sets "Name : 0/1" in mods.txt, keeping every other line as it is. UE4SS also loads a mod that has an
    /// enabled.txt, so disabling renames that file to enabled.txt.off (and enabling renames it back). In a UE4SS
    /// ACR Daily installed, enabling also writes enabled.txt: ACR Daily rewrites mods.txt with its own line only.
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
        if (enable && !File.Exists(on) && Directory.Exists(dir) && AcrDaily.OwnsUe4ss(g)) File.WriteAllText(on, "");
    }

    /// <summary>
    /// The player can delete it. Not the launcher's own (quick launch, the extras), which it would put back, nor ACR Daily's
    /// while that is installed: its own program takes it out.
    /// </summary>
    public static bool CanDelete(GameInstall g, string name) =>
        !NotMods.Contains(name) && !name.Equals(QuickLaunch.ModName, StringComparison.OrdinalIgnoreCase)
        && !(name.StartsWith("ACRDaily", StringComparison.OrdinalIgnoreCase) && AcrDaily.UsesUe4ss(g));

    /// <summary>Everything in the mod's folder, links not followed.</summary>
    static readonly EnumerationOptions Inside = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public static long SizeOf(Ue4ssMod mod)
    {
        try { return new DirectoryInfo(mod.Directory).EnumerateFiles("*", Inside).Sum(f => f.Length); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    /// <summary>
    /// Deletes a mod for good: its whole folder, its line in mods.txt and its place in the launcher's list. The folder is
    /// first moved out of Mods\, so a file held open by another program stops it before anything is gone.
    /// </summary>
    public static void Delete(GameInstall g, string name, Func<bool>? isGameRunning = null)
    {
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException(L.T("Close the game first: mods can't be deleted while it runs."));
        // only a folder the list shows, by its exact name: never a path
        if (List(g).FirstOrDefault(m => m.Name == name) is not { } mod || !CanDelete(g, name))
            throw new ModOperationException($"{name} is not a UE4SS mod that can be deleted.");

        var aside = Path.Combine(g.Ue4ssDir, name + ".deleting");
        try
        {
            if (Directory.Exists(aside)) Remove(aside); // left by a delete that was cut short
            Directory.Move(mod.Directory, aside);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ModOperationException(L.F("Nothing was deleted: {0}", ex.Message));
        }
        try
        {
            var path = ModsTxt(g);
            if (ReadModsTxt(path).ContainsKey(name))
                File.WriteAllLines(path, File.ReadAllLines(path).Where(l => !(Line.Match(l) is { Success: true } m &&
                    m.Groups["name"].Value.Equals(name, StringComparison.OrdinalIgnoreCase))).ToList());
            if (mod.Folder.Length > 0) SetFolder(g, name, "");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { Directory.Move(aside, mod.Directory); } catch { /* best effort */ }
            throw new ModOperationException(L.F("Nothing was deleted: {0}", ex.Message));
        }
        Remove(aside);
    }

    static void Remove(string dir)
    {
        var d = new DirectoryInfo(dir);
        if (d.LinkTarget == null) // a linked folder: only the link goes, what it points at stays
            foreach (var f in d.EnumerateFileSystemInfos("*", Inside))
                if (f.Attributes.HasFlag(FileAttributes.ReadOnly)) f.Attributes &= ~FileAttributes.ReadOnly;
        d.Delete(recursive: d.LinkTarget == null);
    }
}
