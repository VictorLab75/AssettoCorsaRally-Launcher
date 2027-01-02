using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>Files of one pak container that must always move together (IoStore: .pak stub + .utoc + .ucas).</summary>
public sealed class PakSet
{
    public static readonly string[] Extensions = [".pak", ".utoc", ".ucas", ".sig"];

    public required string BaseName { get; init; }
    public required IReadOnlyList<string> Files { get; init; }

    bool Has(string ext) => Files.Any(f => f.EndsWith(ext, StringComparison.OrdinalIgnoreCase));
    public bool IsIoStore => Has(".utoc") || Has(".ucas");
    /// <summary>IoStore sets need all three files; a legacy set is a .pak on its own.</summary>
    public bool IsComplete => IsIoStore ? Has(".pak") && Has(".utoc") && Has(".ucas") : Has(".pak");
    /// <summary>A file deleted since the scan counts for nothing: the next scan tells.</summary>
    public long SizeBytes => Files.Sum(f => new FileInfo(f) is { Exists: true } i ? i.Length : 0);

    public IEnumerable<string> MissingParts()
    {
        if (!IsIoStore) { if (!Has(".pak")) yield return ".pak"; yield break; }
        foreach (var e in new[] { ".pak", ".utoc", ".ucas" }) if (!Has(e)) yield return e;
    }
}

/// <summary>One pak set: the unit that is switched on and off.</summary>
public sealed class PakMod
{
    /// <summary>
    /// Logical path of the set, the same whether it is enabled or disabled: "&lt;folder&gt;/&lt;base name&gt;",
    /// relative to ~mods (or the disabled store); "[Paks]/..." for mods in the Paks root.
    /// </summary>
    public required string Id { get; init; }
    public required bool Enabled { get; init; }
    /// <summary>Physical folder holding the files right now.</summary>
    public required string Directory { get; init; }
    public required PakSet Set { get; init; }

    /// <summary>Logical folder ("" for a loose set directly in ~mods).</summary>
    public string Folder => Id.Contains('/') ? Id[..Id.LastIndexOf('/')] : "";
    public string Name => Set.BaseName;
    public long SizeBytes => Set.SizeBytes;
    /// <summary>Switched on, packed like the game, and all of its files there. Only these are given to retoc, which reads every
    /// container it finds: one .utoc without its .ucas makes it fail for every other mod (Discord report JA7XBH, 2026-12-26).</summary>
    public bool Readable => Enabled && Set.IsIoStore && Set.IsComplete;
    public IEnumerable<string> Files => Set.Files;
    public IEnumerable<string> Warnings =>
        Set.IsComplete ? [] : [$"{Set.BaseName}: missing {string.Join(", ", Set.MissingParts())}"];
}

/// <summary>
/// Display tree. A folder holding two or more mods is a group (switches all of them); its mods are its children.
/// A folder holding a single mod shows as that mod under the folder's name; a folder holding a single folder is
/// shown merged ("A/B").
/// </summary>
public sealed class ModNode
{
    /// <summary>Logical path: a folder for groups and folder-named mods, the mod id for bare sets.</summary>
    public required string Path { get; init; }
    public required string Name { get; init; }
    public PakMod? Mod { get; init; }
    public List<ModNode> Children { get; init; } = [];

    public bool IsGroup => Mod == null;
    public IEnumerable<PakMod> AllMods => Mod != null ? [Mod] : Children.SelectMany(c => c.AllMods);
    /// <summary>true: all on, false: all off, null: mixed.</summary>
    public bool? Enabled => AllMods.All(m => m.Enabled) ? true : AllMods.All(m => !m.Enabled) ? false : null;
    public long SizeBytes => AllMods.Sum(m => m.SizeBytes);
    public IEnumerable<string> Warnings => AllMods.SelectMany(m => m.Warnings);

    /// <summary>Depth-first walk with depth, for flat (indented) lists.</summary>
    public IEnumerable<(ModNode node, int depth)> Walk(int depth = 0)
    {
        yield return (this, depth);
        foreach (var c in Children) foreach (var x in c.Walk(depth + 1)) yield return x;
    }
}

public static class ModTree
{
    sealed class Folder(string path, string name)
    {
        public string Path = path, Name = name;
        public SortedDictionary<string, Folder> Subs = new(StringComparer.OrdinalIgnoreCase);
        public List<PakMod> Mods = [];
    }

    /// <param name="flatten">top folders whose contents show as top entries themselves (the sorted category folders).</param>
    public static List<ModNode> Build(IEnumerable<PakMod> mods, Func<string, bool>? flatten = null)
    {
        var root = new Folder("", "");
        foreach (var m in mods)
        {
            var f = root;
            if (m.Folder != "")
                foreach (var seg in m.Folder.Split('/'))
                {
                    var p = f.Path == "" ? seg : f.Path + "/" + seg;
                    if (!f.Subs.TryGetValue(seg, out var next)) f.Subs[seg] = next = new Folder(p, seg);
                    f = next;
                }
            f.Mods.Add(m);
        }
        // Top level: every folder and loose set is its own entry (~mods itself is not a group).
        return Children(root, flatten).OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static IEnumerable<ModNode> Children(Folder f, Func<string, bool>? flatten = null) =>
        f.Subs.Values.SelectMany(s => flatten?.Invoke(s.Name) == true ? Children(s) : [Collapse(s)])
            .Concat(f.Mods.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .Select(m => new ModNode { Path = m.Id, Name = m.Name, Mod = m }));

    static ModNode Collapse(Folder f)
    {
        var kids = Children(f).ToList();
        if (kids.Count == 1)
        {
            var only = kids[0];
            return only.Mod != null
                ? new ModNode { Path = f.Path, Name = f.Name, Mod = only.Mod }                   // folder = one mod
                : new ModNode { Path = only.Path, Name = f.Name + "/" + only.Name, Children = only.Children };
        }
        return new ModNode { Path = f.Path, Name = f.Name, Children = kids };
    }

    /// <summary>Mods selected by a mod id or a folder / group path.</summary>
    public static List<PakMod> Select(IEnumerable<PakMod> mods, string path)
    {
        path = path.Trim('/');
        return mods.Where(m => string.Equals(m.Id, path, StringComparison.OrdinalIgnoreCase) ||
                               m.Id.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).ToList();
    }
}

public static class ModScanner
{
    /// <summary>
    /// Folder in the disabled store (and id prefix) for mods that live in Paks\ itself rather than Paks\~mods.
    /// "[Paks]/X" is Paks\X when on, ACR-Disabled-Mods\[Paks]\X when off.
    /// </summary>
    public const string PaksRootTag = "[Paks]";

    static readonly Regex Stock = new(@"^(pakchunk\d+(optional)?-Windows|global)$", RegexOptions.IgnoreCase);

    /// <summary>True for the game's own containers in the Paks root, which are never listed or moved.</summary>
    public static bool IsStock(string baseName) => Stock.IsMatch(baseName);

    public static List<PakMod> ScanAll(GameInstall game) =>
    [
        .. Scan(game, game.PaksDir, enabled: true, skipDir: game.ModsDir, dropStock: true),
        .. Scan(game, game.ModsDir, enabled: true),
        .. Scan(game, game.DisabledModsDir, enabled: false),
    ];

    /// <summary>One mod per id. A mod can be there twice, on and off (an older copy switched off, the new version put in
    /// beside it): the one that is on stands for both, as the game loads it.</summary>
    public static List<PakMod> OnePerId(IEnumerable<PakMod> mods) =>
        mods.GroupBy(m => m.Id, StringComparer.OrdinalIgnoreCase).Select(g => g.FirstOrDefault(m => m.Enabled) ?? g.First()).ToList();

    static List<PakMod> Scan(GameInstall g, string root, bool enabled, string? skipDir = null, bool dropStock = false)
    {
        var mods = new List<PakMod>();
        if (!System.IO.Directory.Exists(root)) return mods;
        root = Path.GetFullPath(root);
        foreach (var dir in new[] { root }.Concat(System.IO.Directory.EnumerateDirectories(root, "*", SearchOption.AllDirectories)))
        {
            if (skipDir != null && IsUnder(dir, skipDir)) continue;
            foreach (var set in SetsIn(dir))
            {
                if (dropStock && PathEq(dir, root) && IsStock(set.BaseName)) continue;
                var logicalDir = Path.GetDirectoryName(ToLogical(g, set.Files[0], enabled))!.Replace('\\', '/');
                var id = logicalDir == "" ? set.BaseName : logicalDir + "/" + set.BaseName;
                mods.Add(new PakMod { Id = id, Enabled = enabled, Directory = dir, Set = set });
            }
        }
        return mods;
    }

    static List<PakSet> SetsIn(string dir) =>
        System.IO.Directory.EnumerateFiles(dir)
            .Where(f => PakSet.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
            .GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase)
            .Select(g => new PakSet { BaseName = g.Key, Files = g.OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList() })
            .ToList();

    internal static bool PathEq(string a, string b) =>
        string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'),
            OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);

    internal static bool IsUnder(string dir, string parent)
    {
        var d = Path.GetFullPath(dir).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        var p = Path.GetFullPath(parent).TrimEnd('\\', '/') + Path.DirectorySeparatorChar;
        return d.StartsWith(p, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal);
    }

    /// <summary>A file's path in "id space": relative to ~mods / the disabled store, or "[Paks]/..." for the Paks root.</summary>
    internal static string ToLogical(GameInstall g, string file, bool enabled)
    {
        string rel;
        if (!enabled) rel = Path.GetRelativePath(g.DisabledModsDir, file);
        else if (IsUnder(file, g.ModsDir)) rel = Path.GetRelativePath(g.ModsDir, file);
        else rel = Path.Combine(PaksRootTag, Path.GetRelativePath(g.PaksDir, file));
        return rel.Replace('\\', '/');
    }

    internal static string FromLogical(GameInstall g, string rel, bool enabled)
    {
        if (!enabled) return Path.Combine(g.DisabledModsDir, rel);
        return rel.StartsWith(PaksRootTag + "/", StringComparison.Ordinal)
            ? Path.Combine(g.PaksDir, rel[(PaksRootTag.Length + 1)..])
            : Path.Combine(g.ModsDir, rel);
    }

    /// <summary>The root a mod's folder must never be removed past.</summary>
    internal static string RootOf(GameInstall g, PakMod m) =>
        !m.Enabled ? g.DisabledModsDir : IsUnder(m.Directory, g.ModsDir) ? g.ModsDir : g.PaksDir;
}

public sealed class ModOperationException(string message) : Exception(message);

public static class ModStore
{
    public static void SetEnabled(GameInstall game, PakMod mod, bool enable, Func<bool>? isGameRunning = null) =>
        SetEnabled(game, [mod], enable, isGameRunning);

    /// <summary>
    /// Moves mods' pak-set files between their enabled place and the disabled store, keeping their logical folder.
    /// All or nothing: every target is checked first, and a failure part-way moves the already-moved files back.
    /// Only pak-set files move; anything else in a folder stays.
    /// </summary>
    public static void SetEnabled(GameInstall game, IEnumerable<PakMod> mods, bool enable, Func<bool>? isGameRunning = null)
    {
        var todo = mods.Where(m => m.Enabled != enable).ToList();
        if (todo.Count == 0) return;
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException("Assetto Corsa Rally is running; close it before changing mods.");

        // Scans already leave these out; this guards against a hand-built PakMod.
        var stock = todo.FirstOrDefault(m => m.Enabled && ModScanner.IsStock(m.Set.BaseName) && ModScanner.PathEq(m.Directory, game.PaksDir));
        if (stock != null) throw new ModOperationException($"{stock.Id} is a game container, not a mod.");

        var plan = todo.SelectMany(m => m.Files.Select(src =>
            (src, dst: ModScanner.FromLogical(game, ModScanner.ToLogical(game, src, m.Enabled), enable)))).ToList();

        var clashes = plan.Where(p => File.Exists(p.dst)).Select(p => p.dst)
            .Concat(plan.GroupBy(p => p.dst, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key))
            .Distinct().ToList();
        if (clashes.Count > 0)
            throw new ModOperationException(L.F("There is already a mod at {0}", string.Join("; ", clashes)));

        var done = new List<(string src, string dst)>();
        try
        {
            foreach (var (src, dst) in plan)
            {
                System.IO.Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
                File.Move(src, dst);
                done.Add((src, dst));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var (src, dst) in Enumerable.Reverse(done))
                try { File.Move(dst, src); } catch { /* best effort */ }
            throw new ModOperationException(L.F("Could not move {0}: {1}", todo.Count == 1 ? todo[0].Id : string.Join(", ", todo.Take(3).Select(m => m.Name)) + (todo.Count > 3 ? "…" : ""), ex.Message));
        }

        foreach (var m in todo) RemoveEmptyDirs(m.Directory, ModScanner.RootOf(game, m));
    }

    /// <summary>A mod the launcher made itself (fixes, merged tables, pacenotes, tunes): it manages those on its own.</summary>
    public static bool IsLaunchers(PakMod m) => ModFixes.IsFix(m) || TableMods.IsOwn(m) || PacenoteEdits.IsOwn(m);

    /// <summary>
    /// Deletes mods for good: their pak-set files, then the folders that leaves empty. Anything else in a folder stays (a
    /// readme, the player's own files). All or nothing: every file is renamed first, so one held open by another program
    /// stops it before anything is gone, with the names put back.
    /// </summary>
    /// <returns>The mods' folders that still hold other files.</returns>
    public static List<string> Delete(GameInstall game, IEnumerable<PakMod> mods, Func<bool>? isGameRunning = null)
    {
        var todo = mods.ToList();
        if (todo.Count == 0) return [];
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException(L.T("Close the game first: mods can't be deleted while it runs."));
        var stock = todo.FirstOrDefault(m => ModScanner.IsStock(m.Set.BaseName) && ModScanner.PathEq(m.Directory, game.PaksDir));
        if (stock != null) throw new ModOperationException($"{stock.Id} is a game container, not a mod.");

        const string mark = ".deleting";
        var done = new List<string>();
        try
        {
            foreach (var f in todo.SelectMany(m => m.Files))
            {
                File.Move(f, f + mark, overwrite: true);
                done.Add(f);
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            foreach (var f in Enumerable.Reverse(done))
                try { File.Move(f + mark, f); } catch { /* best effort */ }
            throw new ModOperationException(L.F("Nothing was deleted: {0}", ex.Message));
        }
        foreach (var f in done)
        {
            File.SetAttributes(f + mark, FileAttributes.Normal);
            File.Delete(f + mark);
        }
        foreach (var m in todo) RemoveEmptyDirs(m.Directory, ModScanner.RootOf(game, m));
        return todo.Where(m => !ModScanner.PathEq(m.Directory, ModScanner.RootOf(game, m)) && System.IO.Directory.Exists(m.Directory)
                               && System.IO.Directory.EnumerateFiles(m.Directory).Any()
                               && !System.IO.Directory.EnumerateFiles(m.Directory).Any(f => PakSet.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase)))
            .Select(m => m.Directory).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>Deletes now-empty folders from <paramref name="dir"/> up to (not including) <paramref name="stopAt"/>.</summary>
    static void RemoveEmptyDirs(string dir, string stopAt)
    {
        var d = new DirectoryInfo(dir);
        while (d != null && !ModScanner.PathEq(d.FullName, stopAt) && ModScanner.IsUnder(d.FullName, stopAt)
               && d.Exists && !d.EnumerateFileSystemInfos().Any())
        {
            var parent = d.Parent;
            d.Delete();
            d = parent;
        }
    }
}

public static class GameProcess
{
    static readonly string[] Names = ["acr", "acr-Win64-Shipping"];

    public static bool IsRunning() =>
        OperatingSystem.IsWindows() ? Names.Any(n => System.Diagnostics.Process.GetProcessesByName(n).Length > 0) : Proton.IsRunning(Names);

    /// <summary>Starts the game through Steam so the Steam overlay and DRM work.</summary>
    public static void LaunchViaSteam()
    {
        var uri = $"steam://rungameid/{GameInstall.SteamAppId}";
        if (OperatingSystem.IsWindows())
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(uri) { UseShellExecute = true });
            return;
        }
        var game = GameFolders.Game;
        // UE4SS only loads under Proton once the prefix allows it; without it the game itself still starts
        try { if (game != null) Proton.AllowLoaders(game, GameFolders.Prefix); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        Proton.OpenSteam(uri, game?.Root);
    }
}
