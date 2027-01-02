namespace AcrLauncher.Core;

/// <summary>
/// Keeps ~mods sorted: each mod (a top folder or a loose pak set) goes into the folder of its category, "Cars",
/// "Stages", "Co-drivers" or "Misc", in ~mods and in the disabled store alike. A mod's category is the one shown in
/// the list (the player's choice, else detected). The launcher's own folders and mods in the Paks root stay where
/// they are. Moving changes a mod's id ("Repacked/X" → "Stages/Repacked/X"); <see cref="Remap"/> carries every
/// setting and record keyed by id over, so nothing is lost or checked again.
/// </summary>
/// <remarks>The game loads ~mods' containers in the order of their names (and "_P" numbers), not of their folders:
/// moving them doesn't change which mod wins.</remarks>
public static class ModOrganizer
{
    public static string FolderOf(ModCategory c) => c switch
    {
        ModCategory.Car => "Cars",
        ModCategory.Stage => "Stages",
        ModCategory.Codriver => "Co-drivers",
        _ => "Misc",
    };

    static readonly string[] CategoryFolders = Enum.GetValues<ModCategory>().Select(FolderOf).ToArray();

    public static bool IsCategoryFolder(string segment) => CategoryFolders.Contains(segment, StringComparer.OrdinalIgnoreCase);

    /// <summary>A mod's folder without the category folder it was sorted into ("Cars/Celica" → "Celica", "Cars" → "").</summary>
    public static string OwnFolder(PakMod m)
    {
        var f = m.Folder;
        var cut = f.IndexOf('/');
        var first = cut < 0 ? f : f[..cut];
        return IsCategoryFolder(first) ? (cut < 0 ? "" : f[(cut + 1)..]) : f;
    }

    /// <summary>Folders the launcher writes itself: never moved.</summary>
    public static bool IsOwnFolder(string segment) =>
        segment.Equals(ModFixes.Folder, StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(TableMods.Folder, StringComparison.OrdinalIgnoreCase) ||
        segment.Equals(PacenoteEdits.Folder, StringComparison.OrdinalIgnoreCase);

    /// <summary>One move: a mod's logical path ("Repacked", or a loose set's id) to its category folder.</summary>
    public sealed record Move(string From, string To, ModCategory Category, bool IsFolder);

    /// <summary>What sorting would move (nothing is touched).</summary>
    /// <param name="overrides">the player's categories by tree path (settings).</param>
    /// <param name="detect">category of one set (default: read from its .utoc).</param>
    /// <param name="othersPaks">names of the paks another program keeps directly in ~mods (<see cref="AcrDaily.PakNames"/>):
    /// never sorted, and one the launcher sorted away before goes back.</param>
    public static List<Move> Plan(IReadOnlyList<PakMod> mods, IReadOnlyDictionary<string, ModCategory>? overrides = null,
        Func<PakMod, ModCategory>? detect = null, IReadOnlySet<string>? othersPaks = null)
    {
        detect ??= ModCategories.Detect;
        var moves = new List<Move>();
        // entries: a top folder's mods (or a loose set), or, inside a category folder, its own folders and sets
        var entries = new Dictionary<string, (List<PakMod> Mods, bool IsFolder)>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in mods)
        {
            if (m.Id.StartsWith(ModScanner.PaksRootTag + "/", StringComparison.Ordinal)) continue;
            if (ModFixes.IsFix(m) || TableMods.IsOwn(m) || PacenoteEdits.IsOwn(m)) continue;
            var seg = m.Id.Split('/');
            if (IsOwnFolder(seg[0])) continue;
            if ((seg.Length == 1 || seg.Length == 2 && IsCategoryFolder(seg[0])) && (othersPaks?.Contains(seg[^1]) == true || AcrDaily.IsMadeName(seg[^1])))
            {
                if (seg.Length == 2) moves.Add(new Move(m.Id, seg[1], ModCategory.Stage, false));
                continue;
            }
            string key; bool folder;
            if (IsCategoryFolder(seg[0]))
            {
                if (seg.Length < 2) continue;
                key = seg[0] + "/" + seg[1];
                folder = seg.Length > 2;
            }
            else { key = seg[0]; folder = seg.Length > 1; }
            if (!entries.TryGetValue(key, out var e)) entries[key] = e = ([], folder);
            e.Mods.Add(m);
        }
        foreach (var (path, (list, isFolder)) in entries)
        {
            var cat = CategoryOf(path, list, overrides, detect);
            var name = path.Contains('/') ? path[(path.IndexOf('/') + 1)..] : path;
            var to = FolderOf(cat) + "/" + name;
            if (!to.Equals(path, StringComparison.OrdinalIgnoreCase)) moves.Add(new Move(path, to, cat, isFolder));
        }
        return moves.OrderBy(m => m.From, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The player's choice for the entry (or any path inside it), else what most of its sets are (Misc only when nothing else).</summary>
    static ModCategory CategoryOf(string path, List<PakMod> mods, IReadOnlyDictionary<string, ModCategory>? overrides, Func<PakMod, ModCategory> detect)
    {
        if (overrides != null)
        {
            if (overrides.TryGetValue(path, out var c)) return c;
            var inner = path.Contains('/') ? path[(path.IndexOf('/') + 1)..] : null; // the same entry before it was sorted
            if (inner != null && overrides.TryGetValue(inner, out c)) return c;
            foreach (var m in mods) if (overrides.TryGetValue(m.Id, out c)) return c;
        }
        var counts = mods.Select(detect).Where(x => x != ModCategory.Misc).GroupBy(x => x)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key).ToList();
        return counts.Count > 0 ? counts[0].Key : ModCategory.Misc;
    }

    /// <summary>
    /// Does the moves, in ~mods and the disabled store (a folder can be in both: some of its mods on, some off). A move
    /// whose target is taken is skipped. Returns the moves done (to remap ids with) and the skipped ones' reasons.
    /// </summary>
    public static (List<Move> Done, List<string> Skipped) Apply(GameInstall game, IReadOnlyList<Move> moves, Func<bool>? isGameRunning = null)
    {
        var done = new List<Move>();
        var skipped = new List<string>();
        if (moves.Count == 0) return (done, skipped);
        if ((isGameRunning ?? GameProcess.IsRunning)()) { skipped.Add("the game is running"); return (done, skipped); }
        foreach (var mv in moves)
        {
            var pairs = new List<(string Src, string Dst)>();
            foreach (var root in new[] { game.ModsDir, game.DisabledModsDir })
            {
                var src = Path.Combine(root, mv.From.Replace('/', Path.DirectorySeparatorChar));
                var dst = Path.Combine(root, mv.To.Replace('/', Path.DirectorySeparatorChar));
                if (mv.IsFolder)
                {
                    if (Directory.Exists(src)) pairs.Add((src, dst));
                }
                else
                    foreach (var ext in PakSet.Extensions)
                        if (File.Exists(src + ext)) pairs.Add((src + ext, dst + ext));
            }
            if (pairs.Count == 0) continue;
            var taken = pairs.FirstOrDefault(p => Directory.Exists(p.Dst) || File.Exists(p.Dst));
            if (taken != default) { skipped.Add($"{mv.From}: {mv.To} is already there"); continue; }
            var moved = new List<(string Src, string Dst)>();
            try
            {
                foreach (var (s, d) in pairs)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(d)!);
                    if (mv.IsFolder) Directory.Move(s, d); else File.Move(s, d);
                    moved.Add((s, d));
                }
                done.Add(mv);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                foreach (var (s, d) in Enumerable.Reverse(moved))
                    try { if (mv.IsFolder) Directory.Move(d, s); else File.Move(d, s); } catch { }
                skipped.Add($"{mv.From}: {ex.Message}");
            }
        }
        return (done, skipped);
    }

    // --- ids carried over ---

    /// <summary>A mod id or tree path after the moves ("Repacked/X" → "Stages/Repacked/X"); unchanged when none applies.</summary>
    public static string MapId(string id, IReadOnlyList<Move> moves)
    {
        foreach (var m in moves)
        {
            if (id.Equals(m.From, StringComparison.OrdinalIgnoreCase)) return m.To;
            if (id.StartsWith(m.From + "/", StringComparison.OrdinalIgnoreCase)) return m.To + id[m.From.Length..];
        }
        return id;
    }

    /// <summary>A "row@modid" key (or "car:row@modid", "livery:row@modid/livery") after the moves.</summary>
    public static string MapKey(string key, IReadOnlyList<Move> moves)
    {
        var at = key.IndexOf('@');
        if (at < 0) return key;
        var rest = key[(at + 1)..];
        foreach (var m in moves)
        {
            if (rest.Equals(m.From, StringComparison.OrdinalIgnoreCase)) return key[..(at + 1)] + m.To;
            if (rest.StartsWith(m.From + "/", StringComparison.OrdinalIgnoreCase)) return key[..(at + 1)] + m.To + rest[m.From.Length..];
        }
        return key;
    }

    /// <summary>Carries the settings and the launcher's records over to the moved ids (saved by the caller).</summary>
    public static void Remap(LauncherSettings s, IReadOnlyList<Move> moves)
    {
        if (moves.Count == 0) return;
        // the category of a moved entry is now its folder: the player's choice for it stays, under its new path
        s.Categories = new(s.Categories.ToDictionary(kv => MapId(kv.Key, moves), kv => kv.Value, StringComparer.OrdinalIgnoreCase)
            .GroupBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        s.Expanded = new(s.Expanded.Select(kv => (Key: kv.Key.StartsWith("group:", StringComparison.Ordinal) ? "group:" + MapId(kv.Key[6..], moves) : kv.Key, kv.Value))
            .GroupBy(x => x.Key, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase),
            StringComparer.OrdinalIgnoreCase);
        if (s.HomeCar != null) s.HomeCar = MapKey(s.HomeCar, moves);
        if (s.HomeStage != null) s.HomeStage = MapKey(s.HomeStage, moves);
        s.RecentStages = s.RecentStages.Select(k => MapKey(k, moves)).ToList();
        s.CarImages = new(s.CarImages.GroupBy(kv => MapKey(kv.Key, moves), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase), StringComparer.OrdinalIgnoreCase);
        foreach (var p in s.ModProfiles) p.Paks = p.Paks.Select(id => MapId(id, moves)).ToList();
    }

    /// <summary>The mod-fix and merged-tables records, keyed by mod id, carried over (so the moved mods aren't checked again).</summary>
    public static void RemapRecords(IReadOnlyList<Move> moves)
    {
        if (moves.Count == 0) return;
        if (ModFixes.LoadState() is { } f)
        {
            f.Mods = f.Mods.GroupBy(kv => MapId(kv.Key, moves), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);
            ModFixes.SaveState(f);
        }
        if (TableMods.LoadState() is { } t)
        {
            t.Mods = t.Mods.GroupBy(kv => MapId(kv.Key, moves), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);
            t.Levels = t.Levels.GroupBy(kv => MapId(kv.Key, moves), StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last().Value, StringComparer.OrdinalIgnoreCase);
            t.Stages = t.Stages.ToDictionary(kv => kv.Key, kv => MapId(kv.Value, moves), StringComparer.OrdinalIgnoreCase);
            TableMods.SaveState(t);
        }
    }
}
