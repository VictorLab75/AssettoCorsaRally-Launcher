using SharpCompress.Archives;
using SharpCompress.Common;
using SharpCompress.Readers;

namespace AcrLauncher.Core;

public enum InstallKind { Pak, Ue4ss, Livery, Banks }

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
    /// <summary>Livery: <see cref="Car"/> is a guess (<see cref="LiveryCars"/>, or its picture), for the player to check.</summary>
    public bool CarGuessed { get; set; }
    /// <summary>Livery: the cars its names fit, when it isn't sure which.</summary>
    public IReadOnlyList<string> CarsThatFit { get; set; } = [];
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

/// <summary>How far an install is: what it is busy with (unpacking, else putting in place) and how much of the plan is done, 0 to 1.</summary>
public sealed record InstallProgress(bool Unpacking, string Name, double Done);

/// <summary>What an install did.</summary>
public sealed record InstallResult(List<string> Installed, List<string> Problems, bool PaksChanged, bool Ue4ssChanged, bool LiveriesChanged)
{
    /// <summary>Mods whose new version has another name: the id they had, and the one they have now (for <see cref="ModOrganizer.Remap"/>).</summary>
    public List<ModOrganizer.Move> Renamed { get; init; } = [];
}

/// <summary>
/// Installs mods from an archive (.zip, .7z, .rar) or a folder, the way the game wants each kind:
/// <list type="bullet">
/// <item>pak mods (.pak/.utoc/.ucas sets) into ~mods, in a folder of their own (in the folder of their category when
/// mods are kept sorted, <see cref="ModOrganizer"/>); a mod already installed under the same container names is updated
/// where it is, on or off (another mod's stage list of the same name is kept, <see cref="NameBeside"/>), and the files its
/// new version no longer has go (<see cref="Outdated"/>);</item>
/// <item>UE4SS mods (a folder with Scripts\main.lua or dlls\main.dll) into ue4ss\Mods, switched on in mods.txt;</item>
/// <item>liveries (a folder with livery.json or the livery textures) into Documents\My Games\acr\Liveries\&lt;car&gt;.</item>
/// </list>
/// Everything is unpacked on the game's drive first and only moved into place once all of it is out, so a broken
/// archive leaves the game as it was.
/// </summary>
public static class ModInstaller
{
    public static readonly string[] ArchiveExtensions = [".zip", ".7z", ".rar"];

    /// <summary>
    /// SharpCompress refuses a dictionary over 64 MB, and 7-Zip's "Ultra" needs a little more than that. The dictionary is
    /// held in memory while unpacking: up to half of what the PC has is accepted, 2 GB at most.
    /// </summary>
    static ModInstaller()
    {
        var limit = Math.Clamp(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2, 256L << 20, int.MaxValue);
        DictionarySizeLimits.Lzma = DictionarySizeLimits.Lzma2 = DictionarySizeLimits.Rar5 = limit;
        DictionarySizeLimits.Ppmd = DictionarySizeLimits.ZStandard = limit;
    }

    public static bool IsArchive(string path) => ArchiveExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>Folder names that say nothing about the mod: the name comes from above them.</summary>
    static readonly HashSet<string> Generic = new(StringComparer.OrdinalIgnoreCase)
    { "~mods", "mods", "paks", "content", "acr", "logicmods", "files", "install", "windows", "liveries" };

    // --- what's in it ---

    /// <summary>Lists what <paramref name="source"/> holds (an archive is only listed, not unpacked).</summary>
    public static InstallPlan Plan(string source, GameInstall? game, IReadOnlyList<PakMod>? installed = null, IReadOnlyList<string>? liveryCars = null,
        Func<string, string?>? carTitle = null)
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
        {
            // one dropped file: its folder is the source. A container file comes with the others of its set
            files = (IsPakFile(source)
                    ? Directory.EnumerateFiles(Path.GetDirectoryName(Path.GetFullPath(source))!)
                        .Where(f => IsPakFile(f) && Path.GetFileNameWithoutExtension(f).Equals(Path.GetFileNameWithoutExtension(source), StringComparison.OrdinalIgnoreCase))
                    : [source])
                .Select(f => (Path.GetFileName(f), new FileInfo(f).Length)).ToList();
            if (Incomplete(files.Select(f => f.Path)) is { } missing) throw new ModOperationException(missing);
        }
        else throw new FileNotFoundException(source);
        // an entry that would land outside its folder is never installed
        files.RemoveAll(f => f.Path.Split('/').Any(s => s.Trim() is ".." || s.Contains(':')));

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

        // FMOD sound banks a mod ships loose (JJ SimLab's Evo: acr/Content/FMod/Desktop/JJSEvo8/*.bank, named by the
        // bank lookup in its pak): everything under each FMod/Desktop folder, its subfolders kept
        foreach (var g in files.Where(f => !used.Contains(f.Path) && f.Path.EndsWith(".bank", StringComparison.OrdinalIgnoreCase) && BanksRoot(f.Path) != null)
                     .GroupBy(f => BanksRoot(f.Path)!, StringComparer.OrdinalIgnoreCase))
        {
            foreach (var f in g) used.Add(f.Path);
            plan.Items.Add(new InstallItem
            {
                Kind = InstallKind.Banks, SourceDir = g.Key, Name = baseName,
                Files = g.Select(f => Rel(f.Path, g.Key)).ToList(), SizeBytes = g.Sum(f => f.Size),
            });
        }

        // pak mods: the sets of each folder
        foreach (var g in files.Where(f => !used.Contains(f.Path) && IsPakFile(f.Path))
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
            // or the mod under its older name; of several with that name, the install tells which by what they hold
            item.Updates = (Updated(installed ?? [], stems!) ?? (OldNamed(installed ?? [], stems!).ToList() is [var one] ? one : null))?.Id;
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
            // else what was dropped, or the folders it was in (a livery dropped out of its car's folder)
            car ??= OutsideNames(source).Select(n => Liveries.MatchCar(n, cars)).FirstOrDefault(c => c != null);
            // else the car's name somewhere in the names
            var found = car != null ? new CarFound(car, true, []) : LiveryCars.Find(segs.Reverse().Append(baseName), cars, carTitle);
            var name = segs.Length > 0 && Liveries.MatchCar(segs[^1], cars) == null ? segs[^1] : baseName;
            plan.Items.Add(new InstallItem
            {
                Kind = InstallKind.Livery, SourceDir = g.Key, Name = Liveries.SafeName(name), Car = found.Car,
                CarGuessed = found.Car != null && !found.Sure, CarsThatFit = found.Sure ? [] : found.Fit,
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

    /// <summary>The installed mod these sets look like an update of, by their names. A list that several mods share a name for
    /// is no sign when neither mod's other sets are in the other one (the install itself looks at what the sets hold).</summary>
    static PakMod? Updated(IReadOnlyList<PakMod> installed, HashSet<string> stems)
    {
        var same = installed.Where(m => stems.Any(s => IsCopyOf(m.Name, s))).ToList();
        var known = stems.Where(s => same.Any(m => IsCopyOf(m.Name, s))).ToList();
        // the folder with the most of them: a shared list also matches the other mods' ones
        if (known.Count != 1 || stems.Count == 1)
            return same.OrderByDescending(m => same.Count(o => ModScanner.PathEq(o.Directory, m.Directory))).ThenByDescending(m => stems.Contains(m.Name)).FirstOrDefault();
        return same.FirstOrDefault(m => !installed.Any(o => o != m && ModScanner.PathEq(o.Directory, m.Directory) && !stems.Contains(o.Name)));
    }

    // --- putting it in place ---

    /// <param name="filesOf">the game files a pak set holds (default: read from its .utoc).</param>
    /// <param name="categoryOf">the category of an unpacked pak set (to pick its folder when mods are kept sorted; null: no sorting).</param>
    /// <param name="liveryIn">called with the folder of each livery that went in.</param>
    public static InstallResult Install(InstallPlan plan, GameInstall game, Func<PakSet, ModCategory>? categoryOf = null,
        Action<InstallProgress>? progress = null, Func<bool>? isGameRunning = null, string? liveriesRoot = null, CancellationToken ct = default,
        Func<PakSet, IEnumerable<string>>? filesOf = null, Action<string>? liveryIn = null)
    {
        var installed = new List<string>();
        var problems = new List<string>();
        var renamedMods = new List<ModOrganizer.Move>();
        bool paks = false, ue = false, liv = false;
        var items = plan.Items.Where(i => i.Selected).ToList();
        if (items.Count == 0) return new InstallResult(installed, problems, false, false, false);
        if ((isGameRunning ?? GameProcess.IsRunning)())
            throw new ModOperationException("Assetto Corsa Rally is running; close it before installing mods.");
        using var log = ActionLog.During("installing " + string.Join(", ", items.Select(i => i.Name)));
        RestoreInterrupted(game, () => false);
        // half a container set never goes in: the game can't read it, and it would break the copy it updates
        foreach (var it in items.Where(i => i.Kind == InstallKind.Pak).ToList())
            if (Incomplete(it.Files) is { } missing) { problems.Add(missing); items.Remove(it); }
        if (items.Count == 0) return new InstallResult(installed, problems, false, false, false);

        // unpacked on the game's drive: moving into ~mods is then a rename, even for a 10 GB stage
        var work = Path.Combine(game.Root, "AcrLauncher-install");
        try { if (Directory.Exists(work)) Directory.Delete(work, true); } catch { }
        Directory.CreateDirectory(work);
        try
        {
            string root;
            if (plan.IsArchive)
            {
                root = Path.Combine(work, "x");
                var what = string.Join(", ", items.Where(i => i.Kind == items.MaxBy(x => x.SizeBytes)!.Kind).Select(i => i.Name).Take(2));
                // moving what was unpacked into place takes no time: the last 2 %
                Unpack(plan.Source, root, items, f => progress?.Invoke(new(true, what, f * 0.98)), ct);
            }
            else root = File.Exists(plan.Source) ? Path.GetDirectoryName(plan.Source)! : plan.Source;

            var mods = ModScanner.ScanAll(game);
            long total = Math.Max(1, items.Sum(i => i.SizeBytes)), done = 0;
            foreach (var it in items)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Invoke(new(false, it.Name, plan.IsArchive ? 0.98 : (double)done / total));
                long before = done;
                void Copied(long bytes) { done += bytes; if (!plan.IsArchive) progress?.Invoke(new(false, it.Name, Math.Min(1, (double)done / total))); }
                var src = Path.Combine(root, it.SourceDir.Replace('/', Path.DirectorySeparatorChar));
                try
                {
                    switch (it.Kind)
                    {
                        case InstallKind.Pak:
                            InstallPak(game, mods, it, src, categoryOf, plan.IsArchive, Copied, filesOf, renamedMods);
                            mods = ModScanner.ScanAll(game); // two items of one archive can share a list name too
                            paks = true; break;
                        case InstallKind.Ue4ss:
                            try { Ue4ssRuntime.Ensure(game); } // the mod needs UE4SS: put in when the game has none
                            catch (Exception ex) { problems.Add($"{it.Name}: {ex.Message}"); continue; }
                            if (!Ue4ssMods.Installed(game)) { problems.Add($"{it.Name}: UE4SS isn't installed in the game"); continue; }
                            CopyOrMove(src, it.Files, Path.Combine(game.Ue4ssModsDir, Safe(it.Name)), plan.IsArchive, Copied);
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
                            CopyOrMove(src, it.Files, dest, plan.IsArchive, Copied);
                            liveryIn?.Invoke(dest);
                            liv = true; break;
                        case InstallKind.Banks:
                            if (!InstallBanks(game, it, src, plan.IsArchive, Copied, problems)) continue;
                            break;
                    }
                    if (!installed.Contains(it.Name)) installed.Add(it.Name);   // a mod's banks come under its name
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ModOperationException)
                {
                    problems.Add($"{it.Name}: {ex.Message}");
                }
                done = before + it.SizeBytes;
            }
        }
        finally { try { Directory.Delete(work, true); } catch { } }
        return new InstallResult(installed, problems, paks, ue, liv) { Renamed = renamedMods };
    }

    static void InstallPak(GameInstall game, List<PakMod> mods, InstallItem it, string src, Func<PakSet, ModCategory>? categoryOf, bool move,
        Action<long> copied, Func<PakSet, IEnumerable<string>>? filesOf, List<ModOrganizer.Move> renamedMods)
    {
        // an update goes where the mod is (on or off), and only its containers are replaced: each set where its own
        // installed copy is, a set that is new next to the mod updated
        var stems = it.Files.Select(f => Path.GetFileNameWithoutExtension(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var placed = new Dictionary<string, PakMod>(StringComparer.OrdinalIgnoreCase); // set → its installed copy
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // set → its name beside another mod's
        var near = it.Updates == null ? null : mods.FirstOrDefault(m => m.Id.Equals(it.Updates, StringComparison.OrdinalIgnoreCase));
        foreach (var stem in stems)
        {
            var copies = mods.Where(m => IsCopyOf(m.Name, stem))
                .OrderBy(m => m == near ? 0 : near != null && ModScanner.PathEq(m.Directory, near.Directory) ? 1 : m.Enabled ? 2 : 3).ToList();
            if (copies.Count == 0) continue;
            var fresh = new PakSet { BaseName = stem, Files = it.Files.Where(f => Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase)).Select(f => Inside(src, f)).ToList() };
            // a mod of several sets can come with a stage list named like every other one of its author's
            var own = copies.FirstOrDefault(m => stems.Count == 1 || !OtherMods(m.Set, fresh, filesOf));
            if (own == null) { renamed[stem] = NameBeside(stem, it.Name, mods); continue; }
            // a .pak alone over a .pak/.utoc/.ucas set: the mod would be half new, half old
            if (own.Set.IsIoStore && fresh.Files.All(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)))
                throw new ModOperationException(IncompleteText(stem, ".utoc, .ucas"));
            placed[stem] = own;
        }
        var (oldNamed, gone) = Outdated(mods, stems, it, src, placed.Values, filesOf);
        var old = near != null && placed.ContainsValue(near) ? near : stems.Select(s => placed.GetValueOrDefault(s)).FirstOrDefault(m => m != null)
                  ?? oldNamed.FirstOrDefault(m => m == near) ?? oldNamed.FirstOrDefault();
        string dest;
        if (old != null) dest = old.Directory;
        else
        {
            var folder = Safe(it.Name);
            if (categoryOf != null)
            {
                var sets = it.Files.Where(IsPakFile)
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
        string Target(string f)
        {
            var stem = Path.GetFileNameWithoutExtension(f);
            if (placed.TryGetValue(stem, out var own)) return Inside(own.Directory, own.Name + Path.GetExtension(f));
            return Inside(dest, renamed.TryGetValue(stem, out var name) ? name + Path.GetExtension(f) : f);
        }
        Place(it.Files.Select(f => (Inside(src, f), Target(f))).ToList(), move, copied, gone.SelectMany(m => m.Files).ToList());
        // what the player set for the mod (profiles, pictures, category) is kept under its id: the new name takes it over
        foreach (var m in oldNamed)
            if (stems.FirstOrDefault(s => SameName(s, m.Name)) is { } s && !placed.ContainsKey(s)
                && ModScanner.ScanAll(game).FirstOrDefault(x => ModScanner.PathEq(x.Directory, dest) && x.Name.Equals(s, StringComparison.OrdinalIgnoreCase)) is { } now)
                renamedMods.Add(new(m.Id, now.Id, default, false));
    }

    // --- a new version with other files ---
    // Toyota GR Yaris Rally1 1.0: pakchunk98-ToyotaGRYarisRally1_P with its tyres and differentials in two more sets; its next version is one
    // set, ToyotaGRYarisRally1_P. Left beside it, the old ones would be loaded too.

    /// <summary>A set's name without the "pakchunk98-" in front: "pakchunk98-X_P" and "X_P" are one mod. The patch number counts:
    /// "X_9_P" may be a patch of "X_P" that the player added.</summary>
    static string Bare(string stem) =>
        System.Text.RegularExpressions.Regex.Replace(stem, @"^pakchunk\d+-", "", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>Is it the same mod by its name, whatever its "pakchunk98-"?</summary>
    public static bool SameName(string a, string b) => Bare(a).Equals(Bare(b), StringComparison.OrdinalIgnoreCase);

    /// <summary>Is <paramref name="name"/> a part of the mod <paramref name="stem"/> by its name ("pakchunk100-XTires_P" of "X_P")? It loads
    /// at the same place: a set with a patch number goes over the mod, it is no part of it.</summary>
    static bool IsPartName(string name, string stem)
    {
        var (a, b) = (Split(Bare(name)), Split(Bare(stem)));
        return b.Head.Length > 0 && a.Head.Length > b.Head.Length && a.Head.StartsWith(b.Head, StringComparison.OrdinalIgnoreCase) && a.Tail.Equals(b.Tail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Installed mods named like one of these sets but for "pakchunk98-", the ones that are on first.</summary>
    static IEnumerable<PakMod> OldNamed(IReadOnlyList<PakMod> installed, IReadOnlyCollection<string> stems) =>
        installed.Where(m => !ModStore.IsLaunchers(m) && !stems.Any(s => IsCopyOf(m.Name, s)) && stems.Any(s => SameName(m.Name, s))).OrderByDescending(m => m.Enabled);

    /// <summary>
    /// The installed sets this version takes the place of, by name and by what they hold: the mod under its older name (when at least
    /// half of either's own files are in the other), and, next to the mod updated, the sets whose name starts with the mod's and whose every file the new
    /// version has too. A set that can't be read stays.
    /// </summary>
    static (List<PakMod> OldNamed, List<PakMod> Gone) Outdated(List<PakMod> mods, List<string> stems, InstallItem it, string src, IEnumerable<PakMod> updated,
        Func<PakSet, IEnumerable<string>>? filesOf)
    {
        HashSet<string> Holds(PakSet s)
        {
            try { return (filesOf ?? IoStoreToc.PathsOf)(s).Select(Norm).ToHashSet(StringComparer.OrdinalIgnoreCase); }
            catch (Exception) { return []; } // not readable: nothing is known of it, so it stays
        }
        var here = updated.ToList();
        var named = OldNamed(mods, stems).ToList();
        if (named.Count == 0 && !mods.Any(m => !here.Contains(m) && here.Any(h => ModScanner.PathEq(h.Directory, m.Directory)))) return ([], []);
        var fresh = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var stem in stems)
            fresh.UnionWith(Holds(new PakSet { BaseName = stem, Files = it.Files.Where(f => Path.GetFileNameWithoutExtension(f).Equals(stem, StringComparison.OrdinalIgnoreCase)).Select(f => Inside(src, f)).ToList() }));
        var own = fresh.Where(p => !TableMods.IsTable(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        named = named.Where(m =>
        {
            var was = Holds(m.Set).Where(p => !TableMods.IsTable(p)).ToList();
            return was.Count > 0 && own.Count > 0 && was.Count(own.Contains) * 2 >= Math.Min(was.Count, own.Count);
        }).ToList();
        // a copy switched off next to one that is on is the player's own to keep
        if (named.Any(m => m.Enabled) || here.Any(m => m.Enabled)) named.RemoveAll(m => !m.Enabled);
        here.AddRange(named);
        var parts = mods.Where(m => !here.Contains(m) && !ModStore.IsLaunchers(m) && !stems.Any(s => IsCopyOf(m.Name, s))
                                    && here.Any(h => h.Enabled == m.Enabled && ModScanner.PathEq(h.Directory, m.Directory))
                                    && stems.Any(s => IsPartName(m.Name, s)))
            .Where(m => Holds(m.Set) is { Count: > 0 } h && h.IsSubsetOf(fresh)).ToList();
        return (named, [.. named, .. parts]);
    }

    // --- one name, several mods ---
    // Some authors ship each stage with a stage list of the same name (Balti Racing: "pakchunk98-RallyStagesList_9_P" in
    // every zip, listing only that zip's stage). The second one is no update of the first: it goes in under a name of its own.

    /// <summary>The set's name up to its patch number and "_P", and that end: what <see cref="NameBeside"/> goes between.</summary>
    static (string Head, string Tail) Split(string stem)
    {
        var m = System.Text.RegularExpressions.Regex.Match(stem, @"(_\d+)?_P$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return m.Success ? (stem[..m.Index], m.Value) : (stem, "");
    }

    /// <summary>Is <paramref name="name"/> this set's name, or one <see cref="NameBeside"/> gave it?</summary>
    static bool IsCopyOf(string name, string stem)
    {
        if (name.Equals(stem, StringComparison.OrdinalIgnoreCase)) return true;
        var (head, tail) = Split(stem);
        return name.Length > head.Length + 1 + tail.Length && name.StartsWith(head + "~", StringComparison.OrdinalIgnoreCase) && name.EndsWith(tail, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>"pakchunk98-List_9_P" of the mod "Fafe" → "pakchunk98-List~Fafe_9_P": loaded in the same place, a name no installed mod has.</summary>
    static string NameBeside(string stem, string mod, List<PakMod> mods)
    {
        var (head, tail) = Split(stem);
        var tag = new string(mod.Where(char.IsAsciiLetterOrDigit).Take(32).ToArray());
        if (tag.Length == 0) tag = "Mod";
        for (int i = 1; ; i++)
        {
            var name = $"{head}~{tag}{(i == 1 ? "" : "-" + i)}{tail}";
            if (!mods.Any(m => m.Name.Equals(name, StringComparison.OrdinalIgnoreCase))) return name;
        }
    }

    /// <summary>Do two sets of one name belong to different mods? They do when most of what each holds, the game's own tables
    /// aside (every list has those), isn't in the other. Not when it can't be told.</summary>
    static bool OtherMods(PakSet installed, PakSet fresh, Func<PakSet, IEnumerable<string>>? filesOf)
    {
        HashSet<string> Own(PakSet s) => (filesOf ?? IoStoreToc.PathsOf)(s).Select(Norm).Where(p => !TableMods.IsTable(p)).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var a = Own(installed);
        var b = Own(fresh);
        return a.Count > 0 && b.Count > 0 && a.Count(b.Contains) * 2 < Math.Min(a.Count, b.Count);
    }

    static bool IsPakFile(string path) => PakSet.Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>What to say when one of these container sets lacks its .utoc or its .ucas (null: none does).</summary>
    static string? Incomplete(IEnumerable<string> files)
    {
        foreach (var g in files.Where(IsPakFile).GroupBy(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase))
        {
            var set = new PakSet { BaseName = g.Key, Files = g.ToList() };
            if (set.IsIoStore && set.MissingParts().FirstOrDefault(e => e != ".pak") is { } missing) return IncompleteText(g.Key, missing);
        }
        return null;
    }

    public static string IncompleteText(string set, string missing) =>
        L.F("{0} is incomplete: {1} is missing. A mod's .pak, .utoc and .ucas files go together.", set, missing);

    /// <summary>The full path of <paramref name="rel"/> in <paramref name="dir"/>; one that leads out of it is refused.</summary>
    static string Inside(string dir, string rel)
    {
        var full = Path.GetFullPath(Path.Combine(dir, rel.Replace('/', Path.DirectorySeparatorChar)));
        if (!full.StartsWith(Path.TrimEndingDirectorySeparator(Path.GetFullPath(dir)) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new IOException($"{rel} leads out of the mod's folder");
        return full;
    }

    const string NewMark = ".acrl-new", OldMark = ".acrl-old";

    static void CopyOrMove(string src, List<string> files, string dest, bool move, Action<long> copied)
    {
        Directory.CreateDirectory(dest);
        Place(files.Select(f => (Inside(src, f), Inside(dest, f))).ToList(), move, copied);
    }

    /// <summary>
    /// Puts files in place. All of them are first brought next to where they go (.acrl-new), then swapped in by renames: the
    /// old ones go aside (.acrl-old) and come back if anything fails. A copy stopped half way leaves the old files alone.
    /// </summary>
    /// <param name="gone">files the new version has no more: taken away before its own go in.</param>
    static void Place(List<(string From, string To)> files, bool move, Action<long> copied, List<string>? gone = null)
    {
        // left by an earlier install: never to be taken for this one's
        foreach (var to in files.Select(f => f.To).Concat(gone ?? [])) if (File.Exists(to + OldMark)) DeleteOld(to + OldMark);
        var aside = new List<string>();
        var placed = new List<string>();
        try
        {
            foreach (var (from, to) in files)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                if (move) File.Move(from, to + NewMark, overwrite: true);
                else
                {
                    using (var i = File.OpenRead(from))
                    using (var o = new FileStream(to + NewMark, FileMode.Create)) Copy(i, o, copied, default);
                    File.SetLastWriteTimeUtc(to + NewMark, File.GetLastWriteTimeUtc(from));
                }
            }
            foreach (var f in gone ?? []) { File.Move(f, f + OldMark); aside.Add(f); }
            foreach (var (_, to) in files)
            {
                if (File.Exists(to))
                {
                    File.Move(to, to + OldMark);
                    aside.Add(to);
                }
                File.Move(to + NewMark, to);
                placed.Add(to);
            }
        }
        catch
        {
            foreach (var p in placed) try { File.Delete(p); } catch { }
            foreach (var was in aside) try { File.Move(was + OldMark, was, overwrite: true); } catch { }
            foreach (var (_, to) in files) try { File.Delete(to + NewMark); } catch { }
            throw;
        }
        foreach (var was in aside) try { DeleteOld(was + OldMark); } catch { }
    }

    /// <summary>The file it replaces may be read-only: Windows doesn't delete those.</summary>
    static void DeleteOld(string file)
    {
        File.SetAttributes(file, FileAttributes.Normal);
        File.Delete(file);
    }

    /// <summary>
    /// Pak sets and sound banks an install was stopped in the middle of (the launcher killed, the PC switched off) get their old files
    /// back: the sets that still have a .acrl-new, or a .acrl-old whose file is gone. Does nothing while the game runs.
    /// </summary>
    /// <returns>true when a file was put back.</returns>
    public static bool RestoreInterrupted(GameInstall game, Func<bool>? isGameRunning = null)
    {
        var restored = false;
        try
        {
            var marked = new[] { game.PaksDir, game.DisabledModsDir, BanksDir(game) }.Where(Directory.Exists) // ~mods is in Paks
                .SelectMany(d => Directory.EnumerateFiles(d, "*.acrl-*", SearchOption.AllDirectories))
                .Where(f => f.EndsWith(NewMark, StringComparison.OrdinalIgnoreCase) || f.EndsWith(OldMark, StringComparison.OrdinalIgnoreCase)).ToList();
            if (marked.Count == 0 || (isGameRunning ?? GameProcess.IsRunning)()) return false;
            static string Real(string f) => f[..^NewMark.Length]; // both marks are as long
            static string SetOf(string f) // X.bank and its samples, X.assets.bank, go together too
            {
                var stem = Path.ChangeExtension(f, null);
                return f.EndsWith(".assets.bank", StringComparison.OrdinalIgnoreCase) ? Path.ChangeExtension(stem, null) : stem;
            }
            foreach (var set in marked.GroupBy(f => SetOf(Real(f)), StringComparer.OrdinalIgnoreCase))
            {
                var fresh = set.Where(f => f.EndsWith(NewMark, StringComparison.OrdinalIgnoreCase)).ToList();
                var old = set.Except(fresh).ToList();
                // all swapped, only the old files not deleted yet: nothing to put back
                if (fresh.Count == 0 && old.All(f => File.Exists(Real(f)))) continue;
                try
                {
                    foreach (var f in old) { File.Move(f, Real(f), overwrite: true); restored = true; }
                    foreach (var f in fresh) File.Delete(f);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* held open: next time */ }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        return restored;
    }

    static void Copy(Stream from, Stream to, Action<long> copied, CancellationToken ct)
    {
        var buf = new byte[1 << 20];
        int n;
        while ((n = from.Read(buf, 0, buf.Length)) > 0) { ct.ThrowIfCancellationRequested(); to.Write(buf, 0, n); copied(n); }
    }

    /// <summary>Unpacks the archive's files the items use: a .7z with the PC's 7-Zip when there is one, the rest (and a .7z it
    /// couldn't) here (solid archives and 7z read straight through, once; others entry by entry).</summary>
    static void Unpack(string archive, string dir, List<InstallItem> items, Action<double> progress, CancellationToken ct)
    {
        var shown = -1;
        void Report(double f) { if ((int)(f * 100) is var p && p != shown) { shown = p; progress(f); } } // not more often than it shows
        Report(0);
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
        bool Whole() => items.All(i => i.Files.All(f => File.Exists(Path.Combine(dir, i.SourceDir.Replace('/', Path.DirectorySeparatorChar), f.Replace('/', Path.DirectorySeparatorChar)))));
        if (Path.GetExtension(archive).Equals(".7z", StringComparison.OrdinalIgnoreCase) && SevenZip.Find() is { } exe)
        {
            if (SevenZip.Extract(exe, archive, dir, wanted, Report, ct) && Whole()) return;
            try { Directory.Delete(dir, true); } catch { }
        }
        long total = Math.Max(1, items.Sum(i => i.SizeBytes)), done = 0;
        void Copied(long n) { done += n; Report(Math.Min(1, (double)done / total)); }
        using var a = ArchiveFactory.OpenArchive(archive, new ReaderOptions());
        if (a.IsSolid || a.Type == SharpCompress.Common.ArchiveType.SevenZip)
        {
            using var reader = a.ExtractAllEntries();
            while (reader.MoveToNextEntry())
            {
                ct.ThrowIfCancellationRequested();
                if (reader.Entry.IsDirectory || Target(reader.Entry.Key) is not { } to) continue;
                using var from = reader.OpenEntryStream();
                using var fs = File.Create(to);
                Copy(from, fs, Copied, ct);
            }
        }
        else
            foreach (var e in a.Entries)
            {
                ct.ThrowIfCancellationRequested();
                if (e.IsDirectory || Target(e.Key) is not { } to) continue;
                using var src = e.OpenEntryStream();
                using var fs = File.Create(to);
                Copy(src, fs, Copied, ct);
            }
        var missing = wanted.Where(w => !File.Exists(Path.Combine(dir, w.Replace('/', Path.DirectorySeparatorChar)))).ToList();
        if (missing.Count > 0) throw new IOException($"the archive didn't unpack {missing.Count} file(s), e.g. {missing[0]}");
    }

    // --- names ---

    /// <summary>The "…/FMod/Desktop" folder <paramref name="path"/> is in (any case, "FMOD" too), with "/"; null when none.</summary>
    static string? BanksRoot(string path)
    {
        var segs = path.Split('/');
        for (int i = segs.Length - 2; i >= 1; i--)
            if (segs[i].Equals("Desktop", StringComparison.OrdinalIgnoreCase) && segs[i - 1].Equals("FMod", StringComparison.OrdinalIgnoreCase))
                return string.Join('/', segs[..(i + 1)]);
        return null;
    }

    /// <summary>The game's own folders in acr\Content\FMod\Desktop. Mods put banks there too: <see cref="GameBanks"/> tells them
    /// apart; when it can't, nothing in these is replaced.</summary>
    static readonly HashSet<string> StockBankFolders = new(StringComparer.OrdinalIgnoreCase)
    { "Destruction", "Dialogue", "DrivetrainAI", "DrivetrainMain", "EngExh", "Environment", "Master", "Misc", "MiscAI", "MusicUI", "PowertrainMain" };

    public static string BanksDir(GameInstall game) => Path.Combine(game.Root, "acr", "Content", "FMod", "Desktop");

    /// <summary>A mod's loose FMOD banks into acr\Content\FMod\Desktop. A file already there as it is gets left; one that
    /// differs is replaced when it is a mod's (an update), and left out when it is the game's own or may be.</summary>
    /// <returns>false when every one of them was left out.</returns>
    static bool InstallBanks(GameInstall game, InstallItem it, string src, bool move, Action<long> copied, List<string> problems)
    {
        var dest = BanksDir(game);
        GameBanks? list = null;
        var todo = new List<(string From, string To)>();
        int refused = 0;
        foreach (var f in it.Files)
        {
            var from = Inside(src, f);
            var to = AsSpelled(dest, Inside(dest, f));
            if (File.Exists(to))
            {
                if (SameFile(from, to)) { copied(new FileInfo(from).Length); continue; }
                var rel = Norm(Path.GetRelativePath(dest, to));
                var top = rel.Contains('/') ? rel[..rel.IndexOf('/')] : "";
                var games = (list ??= GameBanks.Read(game)).IsGames(rel);
                if (games ?? (top.Length == 0 || StockBankFolders.Contains(top)))
                {
                    problems.Add(games == true
                        ? L.F("{0}: {1} would replace the game's own sound bank; left out", it.Name, f)
                        : L.F("{0}: {1} is already in the game and may be the game's own sound bank; left out", it.Name, f));
                    refused++;
                    continue;
                }
            }
            todo.Add((from, to));
        }
        if (todo.Count > 0) Place(todo, move, copied);
        return refused < it.Files.Count;
    }

    /// <summary><paramref name="path"/> with the folders and the file that are already in <paramref name="dir"/> spelled as they are
    /// there: Linux would put "engexh" beside "EngExh", and the game (Proton) sees only one of them.</summary>
    static string AsSpelled(string dir, string path)
    {
        var at = dir;
        foreach (var seg in Path.GetRelativePath(dir, path).Split(Path.DirectorySeparatorChar))
        {
            var there = !Directory.Exists(at) ? [] : Directory.EnumerateFileSystemEntries(at)
                .Where(e => Path.GetFileName(e).Equals(seg, StringComparison.OrdinalIgnoreCase)).ToList();
            at = there.Find(e => Path.GetFileName(e) == seg) ?? there.FirstOrDefault() ?? Path.Combine(at, seg);
        }
        return at;
    }

    static bool SameFile(string a, string b)
    {
        if (new FileInfo(a).Length != new FileInfo(b).Length) return false;
        using var x = File.OpenRead(a);
        using var y = File.OpenRead(b);
        return System.Security.Cryptography.SHA256.HashData(x).AsSpan().SequenceEqual(System.Security.Cryptography.SHA256.HashData(y));
    }

    static string Norm(string p) => p.Replace('\\', '/').Trim('/');
    static bool Under(string path, string dir) => dir.Length == 0 || path.StartsWith(dir + "/", StringComparison.OrdinalIgnoreCase);
    static string Rel(string path, string dir) => dir.Length == 0 ? path : path[(dir.Length + 1)..];

    static string BaseName(string source)
    {
        var n = Directory.Exists(source) ? Path.GetFileName(Path.TrimEndingDirectorySeparator(source)) : Path.GetFileNameWithoutExtension(source);
        return Safe(n);
    }

    /// <summary>The name of what was dropped and of the two folders above it, the nearest first.</summary>
    static IEnumerable<string> OutsideNames(string source)
    {
        var p = Path.TrimEndingDirectorySeparator(Path.GetFullPath(source));
        if (!Directory.Exists(source)) yield return Path.GetFileNameWithoutExtension(p);
        else yield return Path.GetFileName(p);
        for (int i = 0; i < 2 && Path.GetDirectoryName(p) is { Length: > 0 } up; i++) { p = up; yield return Path.GetFileName(p); }
    }

    /// <summary>Reads some of a plan's files into memory, one after the other, without installing anything.</summary>
    /// <param name="paths">as in the plan: the item's folder and the file, with "/".</param>
    public static void Read(InstallPlan plan, IReadOnlyCollection<string> paths, Action<string, byte[]> read)
    {
        var wanted = new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase);
        if (!plan.IsArchive)
        {
            var root = File.Exists(plan.Source) ? Path.GetDirectoryName(Path.GetFullPath(plan.Source))! : plan.Source;
            foreach (var p in wanted) read(p, File.ReadAllBytes(Inside(root, p)));
            return;
        }
        static byte[] All(Stream s) { using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }
        using var a = ArchiveFactory.OpenArchive(plan.Source, new ReaderOptions());
        if (a.IsSolid || a.Type == SharpCompress.Common.ArchiveType.SevenZip)
        {
            // read straight through up to the last one wanted
            using var reader = a.ExtractAllEntries();
            while (wanted.Count > 0 && reader.MoveToNextEntry())
            {
                if (reader.Entry.IsDirectory || reader.Entry.Key is not { } k || !wanted.Remove(Norm(k))) continue;
                byte[] data;
                using (var s = reader.OpenEntryStream()) data = All(s);
                read(Norm(k), data);
            }
        }
        else
            foreach (var e in a.Entries)
            {
                if (e.IsDirectory || e.Key is not { } k || !wanted.Contains(Norm(k))) continue;
                byte[] data;
                using (var s = e.OpenEntryStream()) data = All(s);
                read(Norm(k), data);
            }
    }

    /// <summary>The name of the thing in folder <paramref name="dir"/>: its nearest folder name that says something, else the archive's.</summary>
    static string NameFor(string dir, string baseName)
    {
        var segs = dir.Split('/', StringSplitOptions.RemoveEmptyEntries);
        for (int i = segs.Length - 1; i >= 0; i--)
            if (!Generic.Contains(segs[i]) && !segs[i].StartsWith("copy into ", StringComparison.OrdinalIgnoreCase) && !ModOrganizer.IsCategoryFolder(segs[i])) return Safe(segs[i]);
        return baseName;
    }

    static string Safe(string name)
    {
        foreach (var c in FileNames.Invalid) name = name.Replace(c, '_');
        name = name.Trim().TrimEnd('.');
        return name.Length == 0 ? "Mod" : name;
    }
}
