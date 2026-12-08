using SharpCompress.Archives;
using SharpCompress.Readers;

namespace AcrLauncher.Core;

public enum InstallKind { Pak, Ue4ss, Livery }

/// <summary>One thing found in what was dropped: a pak mod, a UE4SS mod or a livery.</summary>
public sealed class InstallItem
{
    public InstallKind Kind { get; init; }
    /// <summary>The folder it gets (pak mod / UE4SS mod / livery name).</summary>
    public string Name { get; set; } = "";
    /// <summary>Its folder in what was dropped ("" = the top), with "/".</summary>
    public string SourceDir { get; init; } = "";
    /// <summary>Its files, relative to <see cref="SourceDir"/>, with "/".</summary>
    public List<string> Files { get; init; } = [];
    public long SizeBytes { get; init; }
    /// <summary>Livery: the car folder it goes in (null: not found in the archive's folders, to be picked).</summary>
    public string? Car { get; set; }
    /// <summary>Pak mod: an installed mod with the same pak set(s), which this one updates in place (its id).</summary>
    public string? Updates { get; set; }
    /// <summary>Installed or not: the player can leave one out (an archive's alternative versions).</summary>
    public bool Selected { get; set; } = true;
}

public sealed class InstallPlan
{
    public required string Source { get; init; }
    public bool IsArchive { get; init; }
    public List<InstallItem> Items { get; } = [];
    /// <summary>Files that are none of the three (readme, pictures…): not installed.</summary>
    public int Ignored { get; set; }
}

/// <summary>What an install did.</summary>
public sealed record InstallResult(List<string> Installed, List<string> Problems, bool PaksChanged, bool Ue4ssChanged, bool LiveriesChanged);

/// <summary>
/// Installs mods from an archive (.zip, .7z, .rar) or a folder, the way the game wants each kind:
/// <list type="bullet">
/// <item>pak mods (.pak/.utoc/.ucas sets) into ~mods, in a folder of their own (in the folder of their category when
/// mods are kept sorted, <see cref="ModOrganizer"/>); a mod already installed under the same container names is updated
/// where it is, on or off;</item>
/// <item>UE4SS mods (a folder with Scripts\main.lua or dlls\main.dll) into ue4ss\Mods, switched on in mods.txt;</item>
/// <item>liveries (a folder with livery.json or the livery textures) into Documents\My Games\acr\Liveries\&lt;car&gt;.</item>
/// </list>
/// Everything is unpacked on the game's drive first and only moved into place once all of it is out, so a broken
/// archive leaves the game as it was.
/// </summary>
public static class ModInstaller
{
    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    public static bool IsArchive(string path) => ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Folder names that say nothing about the mod: the name comes from above them.</summary>
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    { "~mods", "mods", "paks", "content", "acr", "logicmods", "files", "install", "windows", "liveries" };

    // --- what's in it ---

    /// <summary>Lists what <paramref name="source"/> holds (an archive is only listed, not unpacked).</summary>
    public static InstallPlan Plan(string source, GameInstall? game, IReadOnlyList<PakMod>? installed = null, IReadOnlyList<string>? liveryCars = null)
    {
        var isArchive = File.Exists(source) && IsArchive(source);
        List<(string Path, long Size)> files;
        if (isArchive)
        {
            using var a = ArchiveFactory.OpenArchive(source, new ReaderOptions());
            files = a.Entries.Where(e => !e.IsDirectory && e.Key != null).Select(e => (Norm(e.Key!), e.Size)).ToList();
        }
        else if (Directory.Exists(source))
            files = Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories)
                .Select(f => (Norm(Path.GetRelativePath(source, f)), new FileInfo(f).Length)).ToList();
        else if (File.Exists(source))
            files = [(Path.GetFileName(source), new FileInfo(source).Length)]; // one dropped file: its folder is the source
        else throw new FileNotFoundException(source);

        var plan = new InstallPlan { Source = source, IsArchive = isArchive };
        var baseName = BaseName(source);
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static string DirOf(string p) => p.Contains('/') ? p[..p.LastIndexOf('/')] : "";

        // UE4SS mods: the folder above Scripts/main.lua or dlls/main.dll; all its files go
        foreach (var root in files.Select(f => f.Path).Where(p => p.EndsWith("/Scripts/main.lua", StringComparison.OrdinalIgnoreCase) || p.Equals("Scripts/main.lua", StringComparison.OrdinalIgnoreCase)
                                                                 || p.EndsWith("/dlls/main.dll", StringComparison.OrdinalIgnoreCase) || p.Equals("dlls/main.dll", StringComparison.OrdinalIgnoreCase))
                     .Select(p => DirOf(DirOf(p))).Distinct(StringComparer.OrdinalIgnoreCase).ToList())
        {
            var mine = files.Where(f => Under(f.Path, root)).ToList();
            foreach (var f in mine) used.Add(f.Path);
            plan.Items.Add(new InstallItem
            {
                Kind = InstallKind.Ue4ss, SourceDir = root, Name = NameFor(root, baseName),
                Files = mine.Select(f => Rel(f.Path, root)).ToList(), SizeBytes = mine.Sum(f => f.Size),
            });
        }

        // pak mods: the sets of each folder
        foreach (var g in files.Where(f => !used.Contains(f.Path) && PakSet.Extensions.Contains(Path.GetExtension(f.Path), StringComparer.OrdinalIgnoreCase))
                     .GroupBy(f => DirOf(f.Path), StringComparer.OrdinalIgnoreCase))
        {
            foreach (var f in g) used.Add(f.Path);
            var item = new InstallItem
            {
                Kind = InstallKind.Pak, SourceDir = g.Key, Name = NameFor(g.Key, baseName),
                Files = g.Select(f => Rel(f.Path, g.Key)).ToList(), SizeBytes = g.Sum(f => f.Size),
            };
            // the same containers already installed: this is an update of that mod
            var stems = item.Files.Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
            item.Updates = installed?.FirstOrDefault(m => stems.Contains(m.Name))?.Id;
            plan.Items.Add(item);
        }

        // liveries: each folder holding livery files
        var cars = liveryCars ?? Liveries.Cars();
        foreach (var g in files.Where(f => !used.Contains(f.Path) && Liveries.IsLiveryFile(f.Path)).GroupBy(f => DirOf(f.Path), StringComparer.OrdinalIgnoreCase))
        {
            foreach (var f in g) used.Add(f.Path);
            var segs = g.Key.Split('/', StringSplitOptions.RemoveEmptyEntries);
            // the car: the nearest folder above named like one of the game's car folders
            string? car = null;
            for (int i = segs.Length - 1; i >= 0 && car == null; i--) car = Liveries.MatchCar(segs[i], cars);
            var name = segs.Length > 0 && Liveries.MatchCar(segs[^1], cars) == null ? segs[^1] : baseName;
            plan.Items.Add(new InstallItem
            {
                Kind = InstallKind.Livery, SourceDir = g.Key, Name = Liveries.SafeName(name), Car = car,
                Files = g.Select(f => Rel(f.Path, g.Key)).ToList(), SizeBytes = g.Sum(f => f.Size),
            });
        }
        plan.Ignored = files.Count(f => !used.Contains(f.Path));

        // two items of one kind with one name (an archive with "v1/Mod" and "v2/Mod"): told apart
        foreach (var dup in plan.Items.GroupBy(i => (i.Kind, i.Car, i.Name.ToLowerInvariant())).Where(x => x.Count() > 1))
            foreach (var it in dup) it.Name = Safe(it.SourceDir.Replace('/', ' ').Trim() is { Length: > 0 } s ? s : it.Name);
        // a pak mod's alternatives (same containers in two folders) can't both be on: only the first is picked
        foreach (var dup in plan.Items.Where(i => i.Kind == InstallKind.Pak)
                     .GroupBy(i => string.Join("|", i.Files.Select(Path.GetFileName).Order(StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase)
                     .Where(x => x.Count() > 1))
            foreach (var it in dup.Skip(1)) it.Selected = false;
        return plan;
    }

    // --- putting it in place ---

    /// <param name="categoryOf">the category of an unpacked pak set (to pick its folder when mods are kept sorted; null: no sorting).</param>
    public static InstallResult Install(InstallPlan plan, GameInstall game, Func<PakSet, ModCategory>? categoryOf = null,
        Action<string>? progress = null, Func<bool>? isGameRunning = null, string? liveriesRoot = null, CancellationToken ct = default)
    {
        var installed = new List<string>();
        var problems = new List<string>();
        bool paks = false, ue = false, liv = false;
        var items = plan.Items.Where(i => i.Selected).ToList();
        if (items.Count == 0) return new InstallResult(installed, problems, false, false, false);
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException("Assetto Corsa Rally is running; close it before installing mods.");

        // unpacked on the game's drive: moving into ~mods is then a rename, even for a 10 GB stage
        var work = Path.Combine(game.Root, "AcrLauncher-install");
        try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        Directory.CreateDirectory(work);
        try
        {
            string root;
            if (plan.IsArchive)
            {
                progress?.Invoke("unpack");
                root = Path.Combine(work, "x");
                Unpack(plan.Source, root, items, ct);
            }
            else root = File.Exists(plan.Source) ? Path.GetDirectoryName(plan.Source)! : plan.Source;

            var mods = ModScanner.ScanAll(game);
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(it.Name);
                var src = Path.Combine(root, it.SourceDir.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    switch (it.Kind)
                    {
                        case InstallKind.Pak:
                            InstallPak(game, mods, it, src, categoryOf, plan.IsArchive);
                            paks = true; break;
                        case InstallKind.Ue4ss:
                            if (!Ue4ssMods.Installed(game)) { problems.Add($"{it.Name}: UE4SS isn't installed in the game"); continue; }
                            CopyOrMove(src, it.Files, Path.Combine(game.Ue4ssModsDir, Safe(it.Name)), plan.IsArchive, replace: true);
                            Ue4ssMods.SetEnabled(game, Safe(it.Name), true);
                            ue = true; break;
                        case InstallKind.Livery:
                            var lroot = liveriesRoot ?? Liveries.Root;
                            if (it.Car == null) { problems.Add($"{it.Name}: no car picked"); continue; }
                            var carDir = Path.Combine(lroot, it.Car);
                            if (!Directory.Exists(carDir)) { problems.Add($"{it.Name}: the game has no car folder {it.Car}"); continue; }
                            var name = Liveries.SafeName(it.Name);
                            // an update of a livery switched off keeps it off
                            var off = Path.Combine(carDir, "_" + name);
                            var dest = Directory.Exists(off) && !Directory.Exists(Path.Combine(carDir, name)) ? off : Path.Combine(carDir, name);
                            CopyOrMove(src, it.Files, dest, plan.IsArchive, replace: true);
                            liv = true; break;
                    }
                    installed.Add(it.Name);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModOperationException)
                {
                    problems.Add($"{it.Name}: {ex.Message}");
                }
            }
        }
        finally { try { Directory.Delete(work, true); } catch { } }
        return new InstallResult(installed, problems, paks, ue, liv);
    }

    static void InstallPak(GameInstall game, List<PakMod> mods, InstallItem it, string src, Func<PakSet, ModCategory>? categoryOf, bool move)
    {
        // an update goes where the mod is (on or off), and only its containers are replaced
        var old = it.Updates == null ? null : mods.FirstOrDefault(m => m.Id.Equals(it.Updates, StringComparison.OrdinalIgnoreCase));
        string dest;
        if (old != null) dest = old.Directory;
        else
        {
            var folder = Safe(it.Name);
            if (categoryOf != null)
            {
                var sets = it.Files.Where(f => PakSet.Extensions.Contains(Path.GetExtension(f), StringComparer.OrdinalIgnoreCase))
                    .GroupBy(Path.GetFileNameWithoutExtension, StringComparer.OrdinalIgnoreCase)
                    .Select(g => new PakSet { BaseName = g.Key!, Files = g.Select(f => Path.Combine(src, f.Replace('/', Path.DirectorySeparatorChar))).ToList() });
                var cats = sets.Select(categoryOf).Where(c => c != ModCategory.Misc).GroupBy(c => c).OrderByDescending(g => g.Count()).Select(g => g.Key).ToList();
                folder = Path.Combine(ModOrganizer.FolderOf(cats.Count > 0 ? cats[0] : ModCategory.Misc), folder);
            }
            dest = Path.Combine(game.ModsDir, folder);
            // a mod of this name, switched off: the new one would show twice (on and off) under one id
            var offTwin = Path.Combine(game.DisabledModsDir, folder);
            if (Directory.Exists(offTwin) && Directory.EnumerateFiles(offTwin, "*", SearchOption.AllDirectories).Any())
                throw new ModOperationException($"a switched-off mod is already called {it.Name}: remove or rename it first");
        }
        CopyOrMove(src, it.Files, dest, move, replace: true);
    }

    /// <summary>Puts files in <paramref name="dest"/>: the old ones it replaces go aside first and come back if anything fails.</summary>
    static void CopyOrMove(string src, List<string> files, string dest, bool move, bool replace)
    {
        Directory.CreateDirectory(dest);
        var aside = new List<(string Kept, string Was)>();
        var placed = new List<string>();
        try
        {
            foreach (var rel in files)
            {
                var from = Path.Combine(src, rel.Replace('/', Path.DirectorySeparatorChar));
                var to = Path.Combine(dest, rel.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (File.Exists(to))
                {
                    if (!replace) throw new IOException($"{rel} is already there");
                    var kept = to + ".acrl-old";
                    File.Move(to, kept, overwrite: true);
                    aside.Add((kept, to));
                }
                if (move) File.Move(from, to); else File.Copy(from, to);
                placed.Add(to);
            }
        }
        catch
        {
            foreach (var p in placed) try { File.Delete(p); } catch { }
            foreach (var (kept, was) in aside) try { File.Move(kept, was, overwrite: true); } catch { }
            throw;
        }
        foreach (var (kept, _) in aside) try { File.Delete(kept); } catch { }
    }

    /// <summary>Unpacks the archive's files the items use (solid archives and 7z read straight through, once; others entry by entry).</summary>
    static void Unpack(string archive, string dir, List<InstallItem> items, CancellationToken ct)
    {
        var wanted = new HashSet<string>(items.SelectMany(i => i.Files.Select(f => i.SourceDir.Length == 0 ? f : i.SourceDir + "/" + f)), StringComparer.OrdinalIgnoreCase);
        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        string? Target(string? k)
        {
            if (k == null) return null;
            var key = Norm(k);
            if (!wanted.Contains(key)) return null;
            var to = Path.GetFullPath(Path.Combine(dir, key.Replace('/', Path.DirectorySeparatorChar)));
            // an entry named "../x" must not land outside the folder
            if (!to.StartsWith(root, StringComparison.OrdinalIgnoreCase)) return null;
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            return to;
        }
        using var a = ArchiveFactory.OpenArchive(archive, new ReaderOptions());
        if (a.IsSolid || a.Type == SharpCompress.Common.ArchiveType.SevenZip)
        {
            using var reader = a.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                if (reader.Entry.IsDirectory || Target(reader.Entry.Key) is not { } to) continue;
                using var fs = File.Create(to);
                reader.WriteEntryTo(fs);
            }
        }
        else
            foreach (var e in a.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (e.IsDirectory || Target(e.Key) is not { } to) continue;
                using var src = e.OpenEntryStream();
                using var fs = File.Create(to);
                src.CopyTo(fs);
            }
        var missing = wanted.Where(w => !File.Exists(Path.Combine(dir, w.Replace('/', Path.DirectorySeparatorChar)))).ToList();
        if (missing.Count > 0) throw new IOException($"the archive didn't unpack {missing.Count} file(s), e.g. {missing[0]}");
    }

    // --- names ---

    static string Norm(string p) => p.Replace('\\', '/').Trim('/');
    static bool Under(string path, string dir) => dir.Length == 0 || path.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);
    static string Rel(string path, string dir) => dir.Length == 0 ? path : path[(dir.Length + 1)..];

    static string BaseName(string source)
    {
        var n = Directory.Exists(source) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) : Path.GetFileNameWithoutExtension(source);
        return Safe(n);
    }

    /// <summary>The name of the thing in folder <paramref name="dir"/>: its nearest folder name that says something, else the archive's.</summary>
    static string NameFor(string dir, string baseName)
    {
        var segs = dir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = segs.Length - 1; i >= 0; i--)
            if (!Generic.Contains(segs[i]) && !ModOrganizer.IsCategoryFolder(segs[i])) return Safe(segs[i]);
        return baseName;
    }

    static string Safe(string name)
    {
        foreach (var c in Path.GetInvalidFileNameChars()) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Mod" : name;
    }
}
