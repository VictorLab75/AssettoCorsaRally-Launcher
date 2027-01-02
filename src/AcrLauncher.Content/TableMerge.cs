using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using AcrLauncher.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Builds the launcher's merged tables pak (<see cref="TableMods"/>): for every stock table a switched-on mod ships a
/// copy of, the current game's table plus the mod's own rows, written as one IoStore container that loads after the
/// mods. Rules, per table:
/// <list type="bullet">
/// <item>rows the game has: the game's current version (a mod's copy of them is from the game it was made for), plus
/// what the mod's version adds to the row's sets (a stage mod adds its track to a rally's Tracks), when it points at a
/// row that exists;</item>
/// <item>rows only a mod has: added, with what they point at inside the file (imports, sub-objects such as the sound
/// banks of FMBL_BankLookup); a later mod's row replaces an earlier one's;</item>
/// <item>a mod row equal to a game row whose name starts with its own (or the other way round) is a leftover the update renamed (AlpineA1101800 →
/// AlpineA1101800Presets): dropped;</item>
/// <item>a table UAssetAPI can't read: the game's version as it is (the mod's changes to it are listed as lost).</item>
/// </list>
/// Everything that needs a look goes in the report. Reading and writing: retoc (zen ↔ legacy) and UAssetAPI (legacy
/// assets ↔ JSON, unversioned properties through the build's usmap). Nothing is written in the game until the new
/// container is built, verified and read back.
/// </summary>
public static class TableMerge
{
    const string UeVersion = "UE5_6";
    static readonly EngineVersion Engine = EngineVersion.VER_UE5_6;

    /// <summary>True when game row <paramref name="stock"/> looks like mod row <paramref name="mod"/> renamed by an
    /// update: one name starts with the other (AlpineA1101800 → AlpineA1101800Presets).</summary>
    static bool RenamedFrom(string mod, string stock) =>
        stock.StartsWith(mod, StringComparison.OrdinalIgnoreCase) || mod.StartsWith(stock, StringComparison.OrdinalIgnoreCase);

    public static string? FindRetoc()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "tools", "retoc", OperatingSystem.IsWindows() ? "retoc.exe" : "retoc");
        return File.Exists(p) ? p : null;
    }

    public sealed class Report
    {
        public bool Ok { get; set; }
        public string Summary { get; set; } = "";
        public List<string> Lines { get; } = [];
        /// <summary>Things to check by hand (also in <see cref="Lines"/>).</summary>
        public List<string> Problems { get; } = [];
        /// <summary>The mods (by name) with a table that couldn't be read: merged without it, which isn't a clean merge.</summary>
        internal HashSet<string> NotRead { get; } = new(StringComparer.OrdinalIgnoreCase);
        public void Line(string s) => Lines.Add(s);
        public void Problem(string s) { Problems.Add(s); Lines.Add("  ! " + s); }
        public string Text => string.Join(Environment.NewLine, Lines);
    }

    public static Task<Report> RunAsync(GameInstall game, string usmapPath, string retoc, Action<string>? progress = null,
        CancellationToken ct = default, Action<double>? fraction = null) =>
        Task.Run(() => Run(game, usmapPath, retoc, progress, ct, fraction: fraction), ct);

    /// <param name="testOut">a folder to put the built pak in instead of the game (nothing in the game, no state saved).</param>
    /// <param name="fraction">how far along (0…1), for a progress bar.</param>
    public static Report Run(GameInstall game, string usmapPath, string retoc, Action<string>? progress, CancellationToken ct,
        string? testOut = null, Action<double>? fraction = null, TableMods.Sharing? testSharing = null)
    {
        var report = new Report();
        // a test build only reads the game's containers: it may run while the game does
        if (testOut == null && GameProcess.IsRunning()) { report.Summary = L.T("Close the game first: the merged pak is written into its mods folder."); return report; }
        using var log = ActionLog.During("merging tables");
        return Alone(report, () => RunOne(game, usmapPath, retoc, progress, ct, testOut, fraction, report, testOut != null ? testSharing : null));
    }

    /// <summary>
    /// Two launchers (the window and acrl, or a second copy) share the launcher's paks in the mods folder, their work folders and their
    /// records: one merge, mod check or pacenotes build at a time. Never waits: another one running is said at once.
    /// The mutex belongs to the thread that took it, so <paramref name="work"/> runs on this one.
    /// </summary>
    internal static Report Alone(Report report, Func<Report> work)
    {
        using var one = new Mutex(false, Locks.Name("AcrLauncher.TableMerge"));
        var mine = false;
        try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
        if (!mine) { report.Summary = L.T("Another ACR Launcher is already writing to the game's mods folder: wait for it to finish."); return report; }
        try { return work(); }
        finally { one.ReleaseMutex(); }
    }

    static Report RunOne(GameInstall game, string usmapPath, string retoc, Action<string>? progress, CancellationToken ct,
        string? testOut, Action<double>? fraction, Report report, TableMods.Sharing? testSharing = null)
    {
        void Say(string s) => progress?.Invoke(s);
        int steps = 1, done = 0;
        void Step() => fraction?.Invoke(Math.Min(1.0, (double)++done / steps));

        var mods = ModScanner.ScanAll(game);
        var (tableMods, levelMods, allTableMods, sharing, stem) = TableMods.Plan(game, mods.Where(m => m.Enabled), testSharing);
        report.Line($"Game build {game.BuildId}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        if (sharing != TableMods.Sharing.None)
            report.Line("ACR Daily is used with this game: the stage tables go in a pak of their own, which its stage list takes in" +
                        (sharing == TableMods.Sharing.StagesListed ? "; the stages directly in ~mods are left to ACR Daily" : "; ACR Daily couldn't make its list, so every stage is in it"));

        foreach (var m in mods.Where(m => m.Enabled && !m.Set.IsComplete))
            report.Problem(ModInstaller.IncompleteText(m.Name, string.Join(", ", m.Set.MissingParts())));

        if (tableMods.Count == 0 && levelMods.Count == 0 && testOut == null) return NothingToMerge(game, levelMods, report, sharing);

        var usmap = new Usmap(usmapPath);
        // on the game's drive (hard links to its containers); a test build's beside its output when that's on the same drive
        var work = testOut != null && string.Equals(Path.GetPathRoot(Path.GetFullPath(testOut)), Path.GetPathRoot(Path.GetFullPath(game.Root)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(testOut, "work")
            : Path.Combine(game.Root, testOut != null ? "AcrLauncher-work-test" : "AcrLauncher-work");
        using var copies = new WorkCopies(game.PaksDir, work, Say);
        try
        {
            DeleteDir(work);
            Directory.CreateDirectory(work);
            List<string> Sorted(IEnumerable<string> t) => t.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(x => x).ToList();
            var modTables = Sorted(tableMods.SelectMany(t => t.Tables));
            // mods with levels may need menu entries made: those tables are read too
            var tables = levelMods.Count == 0 ? modTables : Sorted(modTables.Concat(StageEntries.AllTables));
            // extract the game's tables, each mod's, read the stages without an entry, merge each table, then pack, verify, read back
            steps = tables.Count * 2 + tableMods.Sum(t => t.Tables.Count) + levelMods.Count + 3;
            fraction?.Invoke(0);

            // 1. the game's own tables, from its containers (staged when Paks\ also holds mods)
            Say(L.T("Reading the game's tables…"));
            var stockIn = StockInput(game, mods, work);
            var stockDir = Path.Combine(work, "stock");
            ExtractAll(retoc, stockIn, stockDir, tables, "Paks", ct);
            foreach (var _ in tables) Step();
            ModConvert.Mark($"stock tables ({tables.Count})");

            // 2. each mod's copies
            foreach (var m in mods.Where(m => m.Readable && !tableMods.Any(t => t.Mod == m) && IoStoreToc.StopsRetoc(game, m)))
                report.Line($"{m.Name}: {(IoStoreToc.OtherFormat(game, m) ? "packed in another format than the game" : "its list of files is incomplete")}, left out while the other mods are read");
            var modDirs = new List<(TableMods.TableMod Mod, string Dir)>();
            for (int i = 0; i < tableMods.Count; i++)
            {
                var tm = tableMods[i];
                if (IoStoreToc.StopsRetoc(game, tm.Mod))
                {
                    report.NotRead.Add(tm.Mod.Name);
                    report.Problem(StopsRetocText(game, tm.Mod));
                    foreach (var _ in tm.Tables) Step();
                    modDirs.Add((tm with { Tables = [] }, Path.Combine(work, "mod" + i)));
                    continue;
                }
                Say(L.F("Reading {0}…", tm.Mod.Name));
                var stage = ModStage(game, mods, allTableMods, tm, Path.Combine(work, "stage" + i), ct);
                var dir = Path.Combine(work, "mod" + i);
                // a table that can't be unpacked: this mod's copy of it is left out, the others are merged
                var unread = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                ExtractAll(retoc, stage, dir, tm.Tables, tm.Mod.Name, ct, (t, e) =>
                {
                    unread.Add(t);
                    NotRead(report, Name(t), tm.Mod.Name, e);
                });
                foreach (var t in tm.Tables)
                {
                    if (SameFile(Path.Combine(dir, t + ".uasset"), Path.Combine(stockDir, t + ".uasset")) &&
                        SameFile(Path.Combine(dir, t + ".uexp"), Path.Combine(stockDir, t + ".uexp")))
                        report.Line($"{Name(t)} ← {tm.Mod.Name}: same as the game's");
                    Step();
                }
                modDirs.Add((unread.Count == 0 ? tm : tm with { Tables = tm.Tables.Where(t => !unread.Contains(t)).ToList() }, dir));
                ModConvert.Mark($"{tm.Mod.Name} ({tm.Tables.Count} tables)");
                DeleteDir(stage);
            }

            // not one mod's table read: a pak of the game's tables alone would only hide the mods' rows
            if (report.NotRead.Count > 0 && modDirs.All(m => m.Mod.Tables.Count == 0)) throw new InvalidDataException(report.Problems[^1]);

            // a copy that can't be rewritten: used as it is where it holds everything, else its mod's stages are left out whole
            var (asIs, noStages) = Unsure(modDirs, stockDir, usmap);
            foreach (var (t, mod) in asIs)
                report.Problem(L.F("{0}: {1}'s copy can't be merged, but it has everything the game and the other mods list: it is used as it is.", Name(t), mod));
            foreach (var m in modDirs.Where(m => noStages.Contains(m.Mod.Mod.Id)))
                report.Problem(L.F("{0}: its stage lists can't be merged, so the launcher makes menu entries for its stages where it can. Look for a newer version of this mod.", m.Mod.Mod.Name));
            modDirs = modDirs.Select(m => !noStages.Contains(m.Mod.Mod.Id) ? m
                : (m.Mod with { Tables = m.Mod.Tables.Where(t => !AcrDaily.IsStageTable(t)).ToList() }, m.Dir)).ToList();

            // 3. merge, table by table
            var outLegacy = Path.Combine(work, "out");
            // beside ACR Daily the stage tables are packed apart (TableMods.StagePak)
            var outStages = sharing == TableMods.Sharing.None ? outLegacy : Path.Combine(work, "outstages");
            var written = new List<(string Table, int Rows)>();
            var known = KnownRows(tables, stockDir, modDirs, usmap);
            ModConvert.Mark("known rows");
            var stages = levelMods.Count == 0 ? null : MissingStages(game, mods, levelMods, stockDir, modDirs, usmap, usmapPath, known, report, Say, Step, ct);
            // an entry is spread over all of its tables: none is made when one of them is used as it is
            if (stages?.Tables.FirstOrDefault(asIs.ContainsKey) is { } held)
            {
                report.Problem(L.F("No menu entry could be made for {0}: {1} comes from {2} as it is.", string.Join(", ", stages.Names), Name(held), asIs[held]));
                stages = null;
            }
            // so is a rally put together from several mods' (its stages' rows and its own)
            var rallies = asIs.ContainsKey(LocationsTable) || asIs.ContainsKey(StageEntries.TracksTable) ? [] : SameRallies(stockDir, modDirs, usmap, report);
            tables = Sorted(modTables.Concat(stages?.Tables ?? []).Where(t => !asIs.ContainsKey(t)));
            if (tables.Count == 0 && testOut == null) return NothingToMerge(game, levelMods, report, sharing);
            foreach (var line in stages?.Describe() ?? []) report.Line(line);
            foreach (var t in tables)
            {
                ct.ThrowIfCancellationRequested();
                Say(L.F("Merging {0}…", Name(t)));
                var sources = modDirs.Where(m => m.Mod.Tables.Contains(t, StringComparer.OrdinalIgnoreCase))
                    .Select(m => (m.Mod.Mod.Name, Path.Combine(m.Dir, t + ".uasset"))).ToList();
                var ours = stages?.Tables.Contains(t, StringComparer.OrdinalIgnoreCase) == true;
                var rows = MergeTable(Path.Combine(stockDir, t + ".uasset"), sources, Path.Combine(AcrDaily.IsStageTable(t) ? outStages : outLegacy, t + ".uasset"), usmap, report, known,
                    !ours && rallies.Count == 0 ? null : doc =>
                    {
                        if (rallies.Count > 0) JoinRallies(Name(t), doc, rallies);
                        if (ours) stages!.Apply(Name(t), doc);
                    });
                // an entry is spread over all of its tables: half of one would break the stage menu
                if (ours && rows < 0) throw new InvalidDataException(L.F("{0} can't be read row by row, so the stages without a menu entry can't be added.", Name(t)));
                written.Add((t, rows));
                ModConvert.Mark($"merge {Name(t)} ({rows} rows)");
                Step();
            }

            // 4. pack, verify, read back
            Say(L.T("Writing the merged pak…"));
            var built = Path.Combine(work, "built");
            var builtStages = Path.Combine(work, "builtstages");
            var packs = new List<(string Legacy, string Built, string Stem)>();
            if (Directory.Exists(outLegacy)) packs.Add((outLegacy, built, stem));
            if (outStages != outLegacy && Directory.Exists(outStages)) packs.Add((outStages, builtStages, TableMods.StagePak));
            foreach (var p in packs)
            {
                Directory.CreateDirectory(p.Built);
                Run(retoc, ct, "to-zen", p.Legacy, Path.Combine(p.Built, p.Stem + ".utoc"), "--version", UeVersion);
            }
            Step();
            foreach (var p in packs) Run(retoc, ct, "verify", Path.Combine(p.Built, p.Stem + ".utoc"));
            ModConvert.Mark("to-zen + verify");
            Step();
            Say(L.T("Checking the merged pak…"));
            var check = Path.Combine(work, "check");
            Directory.CreateDirectory(check);
            StageGlobal(game, check);
            foreach (var f in packs.SelectMany(p => Directory.EnumerateFiles(p.Built))) Link(f, Path.Combine(check, Path.GetFileName(f)));
            var back = Path.Combine(work, "back");
            Run(retoc, ct, "to-legacy", check, back, "--no-shaders", "--version", UeVersion);
            Step();
            foreach (var (t, rows) in written)
            {
                var f = Path.Combine(back, t + ".uasset");
                if (!File.Exists(f)) throw new InvalidDataException(L.F("{0} is missing from the merged pak.", Name(t)));
                if (rows < 0) continue; // copied as it is
                var n = new UAsset(f, Engine, usmap).Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data?.Count;
                if (n != rows) throw new InvalidDataException(L.F("{0} reads back with {1} rows instead of {2}.", Name(t), n?.ToString() ?? "?", rows));
            }

            ModConvert.Mark("read back");
            if (testOut != null)
            {
                Directory.CreateDirectory(testOut);
                foreach (var f in packs.SelectMany(p => Directory.EnumerateFiles(p.Built))) File.Copy(f, Path.Combine(testOut, Path.GetFileName(f)), true);
                foreach (var (root, f) in packs.SelectMany(p => Directory.EnumerateFiles(p.Legacy, "*", SearchOption.AllDirectories).Select(f => (p.Legacy, f))))
                {
                    var to = Path.Combine(testOut, "legacy", Path.GetRelativePath(root, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to, true);
                }
                report.Ok = true;
                report.Summary = $"test build in {testOut} ({tables.Count} tables, {report.Problems.Count} to check); nothing written in the game";
                report.Line(report.Summary);
                return report;
            }

            // 5. into the game (only now)
            if (GameProcess.IsRunning()) { report.Summary = L.T("The game was started meanwhile: nothing written. Close it and merge again."); return report; }
            var dest = TableMods.Dir(game);
            if (Directory.Exists(built)) InstallContainer(built, dest, Path.Combine(game.DisabledModsDir, TableMods.Folder), report);
            else RemoveOwn(game, stages: false); // beside ACR Daily, stage tables only
            InstallStagePak(game, Directory.Exists(builtStages) ? builtStages : null);
            TableMods.SaveState(new TableMods.State
            {
                Version = TableMods.MergeVersion,
                BuildId = game.BuildId ?? "", Created = DateTime.Now, Tables = tables, Sharing = sharing,
                // a mod with a table that couldn't be read isn't put on record: the merge is offered again
                Mods = tableMods.Where(m => !report.NotRead.Contains(m.Mod.Name)).ToDictionary(m => m.Mod.Id, m => m.Fingerprint, StringComparer.OrdinalIgnoreCase),
                Levels = levelMods.ToDictionary(m => m.Mod.Id, m => m.Fingerprint, StringComparer.OrdinalIgnoreCase),
                Stages = stages?.Rows ?? [],
            });
            report.Ok = report.NotRead.Count == 0;
            report.Summary = string.Join(" ", new[]
                {
                    report.NotRead.Count == 0 ? null : L.F("Some tables of {0} could not be read: what they add may be missing in the game.", string.Join(", ", report.NotRead)),
                    tableMods.Count == 0 ? null : L.F("Merged {0} table(s) from {1}: the current game's tables with the mods' own rows.", tables.Count,
                        string.Join(", ", tableMods.Select(m => m.Mod.Name))),
                    stages is not { Any: true } ? null : L.F("Added to the game's menu: {0}.", string.Join(", ", stages.Names)),
                }.OfType<string>()) +
                (report.Problems.Count > 0 ? " " + L.N(report.Problems.Count, "{0} thing to check in the report.", "{0} things to check in the report.") : "");
            report.Line("");
            report.Line(report.Summary);
        }
        catch (OperationCanceledException) { report.Summary = L.T("Cancelled: nothing written."); }
        catch (Exception ex)
        {
            report.Summary = L.F("Merge failed, nothing written in the game: {0}", ex.Message);
            report.Line(report.Summary);
        }
        finally { try { DeleteDir(work); } catch { } }
        if (testOut == null) Save(report);
        return report;
    }

    /// <summary>A mod's copy of a table. <paramref name="Sound"/>: it writes back as it was, so it can be merged.</summary>
    internal sealed record Copy(string ModId, string Mod, string Table, Func<bool> Sound, Func<IReadOnlyCollection<string>?> Rows);

    /// <summary>The tables a stage's rows point at one another in: with one of them missing, the game crashes when the
    /// stage is opened.</summary>
    static readonly string[] Linked = [StageEntries.LevelsTable, StageEntries.TracksTable, StageEntries.VariantsTable, LocationsTable];

    static (Dictionary<string, string> AsIs, HashSet<string> NoStages) Unsure(IReadOnlyList<(TableMods.TableMod Mod, string Dir)> modDirs, string stockDir, Usmap usmap)
    {
        bool Sound(string file)
        {
            try { var a = new UAsset(file, Engine, usmap); return a.Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data != null && RoundTrips(a, file); }
            catch (Exception e) when (e is not OutOfMemoryException) { return false; }
        }
        IReadOnlyCollection<string>? Rows(string file)
        {
            var rows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            return AddRows(file, rows, usmap) ? rows : null;
        }
        return Unsure(modDirs.SelectMany(m => m.Mod.Tables.Select(t =>
        {
            var file = Path.Combine(m.Dir, t + ".uasset");
            return new Copy(m.Mod.Mod.Id, m.Mod.Mod.Name, t, () => Sound(file), () => Rows(file));
        })), t => Rows(Path.Combine(stockDir, t + ".uasset")));
    }

    /// <summary>
    /// What to do with the copies that can't be merged. Their rows used to be dropped while the merged pak hid the mod's own
    /// copy: ACR Builder's stages then had a menu row and no variant (Discord report 956AFM, 2026-12-27; see <see cref="EmptyLists"/>).
    /// AsIs (table → mod): the copy that loads last, holding every row the game and the other mods have (a tool's list of
    /// all the stages does), isn't merged at all, so the game takes that one. NoStages: mods with another such copy of a
    /// table in <see cref="Linked"/>: all of their stage tables are left out, never a part.
    /// </summary>
    /// <param name="copies">in the order the mods load.</param>
    internal static (Dictionary<string, string> AsIs, HashSet<string> NoStages) Unsure(IEnumerable<Copy> copies, Func<string, IReadOnlyCollection<string>?> stock)
    {
        var asIs = new Dictionary<string, Copy>(StringComparer.OrdinalIgnoreCase);
        var noStages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in copies.GroupBy(c => c.Table, StringComparer.OrdinalIgnoreCase))
        {
            var all = g.ToList();
            var linked = Linked.Contains(g.Key, StringComparer.OrdinalIgnoreCase);
            var last = all[^1];
            if (!last.Sound())
            {
                if (last.Rows() is { } has && stock(g.Key) is { } game && all.SkipLast(1).Select(c => c.Rows()).Prepend(game)
                        .All(r => r != null && r.All(new HashSet<string>(has, StringComparer.OrdinalIgnoreCase).Contains)))
                {
                    asIs[g.Key] = last;
                    continue;
                }
                if (linked) noStages.Add(last.ModId);
            }
            if (linked) noStages.UnionWith(all.SkipLast(1).Where(c => !c.Sound()).Select(c => c.ModId));
        }
        return (asIs.Where(x => !(AcrDaily.IsStageTable(x.Key) && noStages.Contains(x.Value.ModId)))
            .ToDictionary(x => x.Key, x => x.Value.Mod, StringComparer.OrdinalIgnoreCase), noStages);
    }

    /// <summary>The stages of switched-on mods no table lists: read from their levels, to be given a menu entry.</summary>
    static StageEntries MissingStages(GameInstall game, List<PakMod> mods, List<TableMods.LevelMod> levelMods, string stockDir,
        IReadOnlyList<(TableMods.TableMod Mod, string Dir)> modDirs, Usmap usmap, string usmapPath, IReadOnlyDictionary<string, HashSet<string>> known,
        Report report, Action<string> say, Action step, CancellationToken ct)
    {
        string At(string dir, string table) => Path.Combine(dir, table + ".uasset");
        var registered = new HashSet<string>(LevelPaths(At(stockDir, StageEntries.LevelsTable), usmap), StringComparer.OrdinalIgnoreCase);
        foreach (var (m, dir) in modDirs)
            if (m.Tables.Contains(StageEntries.LevelsTable, StringComparer.OrdinalIgnoreCase))
                try { registered.UnionWith(LevelPaths(At(dir, StageEntries.LevelsTable), usmap)); }
                catch (Exception e) when (e is not OutOfMemoryException) { } // the merge itself reports a copy it can't read
        JObject Json(string table) => JObject.Parse(new UAsset(At(stockDir, table), Engine, usmap).SerializeJson(false));
        var entries = new StageEntries(Json(StageEntries.VariantsTable), Json(StageEntries.TracksTable));
        bool Taken(string row) => new[] { "Levels", "Tracks", "TracksVariants" }.Any(t => known.TryGetValue(t, out var rows) && rows.Contains(row));
        const string content = "acr/Content/";
        // a stage shipped in several containers (a base and its patches) may have its level in more than one: the one the
        // game uses counts
        var owner = levelMods.SelectMany(m => m.Levels.Select(l => (Level: l, Mod: m))).GroupBy(x => x.Level, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.OrderBy(x => TableMods.PakOrder(x.Mod.Mod.Name)).ThenBy(x => x.Mod.Mod.Name, StringComparer.OrdinalIgnoreCase).Last().Mod, StringComparer.OrdinalIgnoreCase);
        foreach (var lm in levelMods)
        {
            ct.ThrowIfCancellationRequested();
            var missing = lm.Levels.Where(l => owner[l] == lm && l.StartsWith(content, StringComparison.OrdinalIgnoreCase) && !registered.Contains("/Game/" + l[content.Length..])).ToList();
            if (missing.Count > 0)
            {
                say(L.F("Reading {0}…", TableMods.StageName(lm.Mod.Id)));
                try
                {
                    if (OwnOodle() is { } oodle) ContentReader.TryInitOodle(oodle, out _);
                    // a mod's level and what it uses may come in several containers of one folder
                    var group = mods.Where(m => m.Readable && !ModStore.IsLaunchers(m) && (m == lm.Mod || (m.Folder.Length > 0 && m.Folder == lm.Mod.Folder)));
                    using var levels = new StageLevels(game, usmapPath, group);
                    var read = missing.Select(l => (Path: l, Level: levels.Read(l, ct))).ToList();
                    foreach (var (path, level) in read)
                        if (level.Routes.Count == 0 || !entries.Add(lm.Mod, level, read.Count(r => r.Level.Routes.Count > 0) > 1, Taken))
                            report.Problem(L.F("{0} has a level without a menu entry ({1}), and none could be made: no route the launcher can measure was found in it.", lm.Mod.Name, Name(path)));
                }
                catch (Exception e) when (e is not OperationCanceledException and not OutOfMemoryException)
                {
                    report.Problem(L.F("{0} has no menu entry for its stage, and its level could not be read to make one: {1}", lm.Mod.Name, e.Message));
                }
                ModConvert.Mark($"level(s) of {lm.Mod.Name}");
            }
            step();
        }
        return entries;
    }

    const string LocationsTable = "acr/Content/Data/Database/Main/TrackSelection/DT_TracksLocations";

    /// <summary>
    /// Rallies several mods add under one name with rows of their own (Camiers' "CoteOpale" and Crequy's "Touquet", both
    /// "Rallye du Touquet" in France): row → the row kept, the last one loaded. The game would list the name twice.
    /// The game's own rallies are left alone.
    /// </summary>
    static Dictionary<string, string> SameRallies(string stockDir, IReadOnlyList<(TableMods.TableMod Mod, string Dir)> modDirs, Usmap usmap, Report report)
    {
        JArray? Rows(string dir)
        {
            try
            {
                var doc = JObject.Parse(new UAsset(Path.Combine(dir, LocationsTable + ".uasset"), Engine, usmap).SerializeJson(false));
                return doc["Exports"]![MainExport(doc)]!["Table"]!["Data"] as JArray;
            }
            catch { return null; } // the merge itself reports a copy it can't read
        }
        var from = modDirs.Where(x => x.Mod.Tables.Contains(LocationsTable, StringComparer.OrdinalIgnoreCase)).Select(x => x.Dir).ToList();
        if (from.Count < 2 || Rows(stockDir) is not { } game) return [];
        var stock = game.Select(RowName).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return SameRallies(from.SelectMany(d => Rows(d) ?? []).Where(r => !stock.Contains(RowName(r))), report);
    }

    /// <param name="rows">the mods' rally rows, in the order they load.</param>
    internal static Dictionary<string, string> SameRallies(IEnumerable<JToken> rows, Report report)
    {
        var last = new Dictionary<string, (int At, string Name)>(StringComparer.OrdinalIgnoreCase);
        var at = 0;
        foreach (var r in rows)
        {
            var name = Property(r, "Name");
            var text = (string?)name?["CultureInvariantString"] is { Length: > 0 } s ? s : (string?)name?["Value"];
            var country = Property(Property(r, "Country"), "Row")?["Value"]?.ToString();
            last[RowName(r)] = (at++, string.IsNullOrWhiteSpace(text) ? "" : $"{text.Trim()} ({country})");
        }
        var same = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var g in last.Where(x => x.Value.Name != "").GroupBy(x => x.Value.Name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
        {
            var keep = g.MaxBy(x => x.Value.At).Key;
            foreach (var x in g.Where(x => x.Key != keep)) same[x.Key] = keep;
            report.Line($"DT_TracksLocations: {g.Key} comes from several mods ({string.Join(", ", g.Select(x => x.Key))}): one rally with all their stages, {keep}");
        }
        return same;
    }

    /// <summary>Makes one rally of each that <see cref="SameRallies(IEnumerable{JToken}, Report)"/> found.</summary>
    internal static void JoinRallies(string table, JObject doc, IReadOnlyDictionary<string, string> same)
    {
        if (table is not ("DT_Tracks" or "DT_TracksLocations")) return;
        var rows = (JArray)doc["Exports"]![MainExport(doc)]!["Table"]!["Data"]!;
        if (table == "DT_Tracks")
        {
            foreach (var r in rows)
                if (Property(Property(r, "Location"), "Row") is { } p && same.TryGetValue(p["Value"]?.ToString() ?? "", out var keep)) p["Value"] = keep;
            return;
        }
        foreach (var r in rows.Where(r => same.ContainsKey(RowName(r))).ToList())
        {
            if (rows.FirstOrDefault(x => RowName(x).Equals(same[RowName(r)], StringComparison.OrdinalIgnoreCase)) is not { } keep) continue;
            KeepStages(doc, r, keep, null);
            r.Remove();
        }
    }

    static JObject? Property(JToken? of, string name) =>
        (of?["Value"] as JArray)?.OfType<JObject>().FirstOrDefault(p => p["Name"]?.ToString() == name);

    /// <summary>The level packages a DT_Levels lists ("/Game/Levels/X").</summary>
    static IEnumerable<string> LevelPaths(string file, Usmap usmap) =>
        JObject.Parse(new UAsset(file, Engine, usmap).SerializeJson(false)).Descendants().OfType<JObject>()
            .Where(o => ((string?)o["$type"] ?? "").Contains("FTopLevelAssetPath")).Select(o => (string?)o["PackageName"]).OfType<string>().ToList();

    /// <summary>No tables to merge and no stage to add: the merged pak, if there is one, goes.</summary>
    static Report NothingToMerge(GameInstall game, List<TableMods.LevelMod> levelMods, Report report, TableMods.Sharing sharing)
    {
        RemoveOwn(game);
        TableMods.SaveState(new TableMods.State
        {
            Version = TableMods.MergeVersion, BuildId = game.BuildId ?? "", Created = DateTime.Now, Sharing = sharing,
            Levels = levelMods.ToDictionary(m => m.Mod.Id, m => m.Fingerprint, StringComparer.OrdinalIgnoreCase),
        });
        report.Ok = true;
        report.Summary = L.T("No switched-on mod ships game tables: nothing to merge (the launcher's merged pak, if any, was removed).");
        report.Line(report.Summary);
        Save(report);
        return report;
    }

    static void Save(Report r)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(TableMods.ReportPath)!); File.WriteAllText(TableMods.ReportPath, r.Text); } catch { }
    }

    static string Name(string table) => table[(table.LastIndexOf('/') + 1)..];

    /// <summary>
    /// Puts a built container into the game whole. The built folder sits in the work folder (under the game's
    /// root, same drive) and is complete; the old container is renamed aside into the work folder, the new one
    /// renamed into place, then the old one and a switched-off copy (<paramref name="alsoRemove"/>) removed.
    /// Nothing half-copied reaches the mods folder, and a failed rename puts the old container back.
    /// Both temporary places are outside Paks, so the game never mounts them. A switched-off copy that can't be
    /// removed is only reported: the new container is in place by then.
    /// </summary>
    internal static void InstallContainer(string builtDir, string dest, string? alsoRemove = null, Report? report = null)
    {
        var parent = Path.GetDirectoryName(Path.GetFullPath(dest))!;
        var aside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(builtDir))!, "replaced");
        DeleteDir(aside);
        if (Directory.Exists(dest)) Directory.Move(dest, aside);
        try
        {
            Directory.CreateDirectory(parent);
            Directory.Move(builtDir, dest);
        }
        catch
        {
            if (Directory.Exists(aside) && !Directory.Exists(dest)) try { Directory.Move(aside, dest); } catch { }
            throw;
        }
        try { DeleteDir(aside); } catch { }
        if (alsoRemove != null)
            try { DeleteDir(alsoRemove); }
            catch (Exception e) { report?.Problem(L.F("The switched-off copy in {0} could not be removed: {1}", alsoRemove, e.Message)); }
    }

    /// <summary>The merged pak in ~mods, or switched off in the disabled store: removed.</summary>
    static void RemoveOwn(GameInstall game, bool stages = true)
    {
        DeleteDir(TableMods.Dir(game));
        DeleteDir(Path.Combine(game.DisabledModsDir, TableMods.Folder));
        if (stages) InstallStagePak(game, null);
    }

    /// <summary>
    /// Puts the built <see cref="TableMods.StagePak"/> directly in ~mods, in place of the one there (null: takes it out).
    /// The same one again is left as it is: ACR Daily makes its list anew whenever this pak's files change. A failed
    /// rename puts the old one back. A copy switched off, or parked by ACR Daily, goes: this one replaces it.
    /// </summary>
    /// <returns>whether what the game has changed.</returns>
    internal static bool InstallStagePak(GameInstall game, string? builtDir)
    {
        string At(string root, string ext) => Path.Combine(root, TableMods.StagePak + ext);
        foreach (var ext in PakSet.Extensions)
            foreach (var f in new[] { At(game.DisabledModsDir, ext), At(game.ModsDir, ext + ".acrdaily-off") })
                if (File.Exists(f)) File.Delete(f);
        var old = PakSet.Extensions.Select(e => At(game.ModsDir, e)).Where(File.Exists).ToList();
        if (builtDir == null)
        {
            foreach (var f in old) File.Delete(f);
            return old.Count > 0;
        }
        var fresh = PakSet.Extensions.Select(e => (From: At(builtDir, e), To: At(game.ModsDir, e))).Where(x => File.Exists(x.From)).ToList();
        if (old.Count == fresh.Count && fresh.All(x => SameFile(x.From, x.To))) return false;
        var aside = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(builtDir))!, "replacedstages");
        DeleteDir(aside);
        Directory.CreateDirectory(aside);
        Directory.CreateDirectory(game.ModsDir);
        var put = new List<string>();
        try
        {
            foreach (var f in old) File.Move(f, Path.Combine(aside, Path.GetFileName(f)));
            foreach (var (from, to) in fresh) { File.Move(from, to); put.Add(to); }
        }
        catch
        {
            foreach (var f in put) try { File.Delete(f); } catch { }
            foreach (var f in Directory.EnumerateFiles(aside)) try { File.Move(f, Path.Combine(game.ModsDir, Path.GetFileName(f))); } catch { }
            throw;
        }
        try { DeleteDir(aside); } catch { }
        return true;
    }

    internal static string StopsRetocText(GameInstall game, PakMod mod) => !IoStoreToc.OtherFormat(game, mod)
        ? L.F("{0} was packed with an incomplete list of its files, so the launcher can't read it. Look for a newer version of this mod.", mod.Name)
        : L.F("{0} is packed in another format than this version of the game, so the launcher can't read it. Look for a newer version of this mod.", mod.Name);

    /// <summary>A mod's table that can't be read: named in the report, and the merge isn't a clean one.</summary>
    static void NotRead(Report report, string table, string mod, Exception e)
    {
        report.NotRead.Add(mod);
        report.Problem(L.F("{0}: {1}'s copy could not be read ({2}): its rows are not kept.", table, mod, e.Message));
    }

    // --- one table ---

    /// <returns>rows written, or -1 when the game's file was copied as it is.</returns>
    /// <param name="known">table ("Tracks" for DT_Tracks) → the rows it will have (the game's and the mods'), for the
    /// tables in this merge: a reference added to a game row's set must point at one of them.</param>
    internal static int MergeTable(string stockFile, IReadOnlyList<(string Mod, string File)> mods, string outFile, Usmap usmap, Report report,
        IReadOnlyDictionary<string, HashSet<string>>? known = null, Action<JObject>? overrides = null)
    {
        var name = Path.GetFileNameWithoutExtension(stockFile);
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        var stock = new UAsset(stockFile, Engine, usmap);
        // a table that doesn't write back byte for byte isn't understood well enough to be rewritten
        if (stock.Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data == null || !RoundTrips(stock, stockFile))
        {
            CopyAsIs(stockFile, outFile);
            report.Line($"{name}: kept as in the game (its layout can't be read row by row)");
            foreach (var (mod, _) in mods) report.Problem(L.F("{0}: {1}'s changes to it are not kept (the table can't be read row by row).", name, mod));
            return -1;
        }
        var target = JObject.Parse(stock.SerializeJson(false));
        var stockMain = MainExport(target);
        var targetRows = (JArray)target["Exports"]![stockMain]!["Table"]!["Data"]!;
        var stockNames = new HashSet<string>(targetRows.Select(RowName));
        var stockByKey = new Dictionary<string, List<string>>();
        foreach (var r in targetRows)
        {
            var k = Key(target, r);
            if (!stockByKey.TryGetValue(k, out var names)) stockByKey[k] = names = new List<string>();
            names.Add(RowName(r));
        }
        var targetByName = new Dictionary<string, JToken>();
        foreach (var r in targetRows) targetByName.TryAdd(RowName(r), r);
        var added = new Dictionary<string, (string Mod, JToken Row)>();

        foreach (var (mod, file) in mods)
        {
            JObject src;
            int srcMain;
            try
            {
                var asset = new UAsset(file, Engine, usmap);
                if (asset.Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data == null)
                {
                    report.Problem(L.F("{0}: {1}'s copy can't be read with this game's layout: its rows are not kept.", name, mod));
                    continue;
                }
                if (!RoundTrips(asset, file))
                {
                    report.Problem(L.F("{0}: {1}'s copy doesn't read back the same with this game's layout (made for a game whose rows were laid out differently?): its rows are not kept.", name, mod));
                    continue;
                }
                src = JObject.Parse(asset.SerializeJson(false));
                ShortEnumNames(src, EnumNames(usmap));
                srcMain = MainExport(src);
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                // one mod's broken table doesn't end the merge for all the others
                NotRead(report, name, mod, e);
                continue;
            }
            int own = 0, kept = 0, replaced = 0;
            var renamed = new List<string>();
            var differs = new List<string>();
            var unresolved = new List<string>();
            var extended = new List<string>();
            var dangling = new List<string>();
            var copier = new Copier(src, target, srcMain, stockMain);
            foreach (var row in (JArray)src["Exports"]![srcMain]!["Table"]!["Data"]!)
            {
                var n = RowName(row);
                var key = Key(src, row);
                if (stockNames.Contains(n))
                {
                    if (stockByKey.ContainsKey(key)) { kept++; continue; }
                    // a game row the mod changed: what it adds to the row's sets is kept (a stage added to a rally's
                    // Tracks); any other change, the game's version wins
                    var gameRow = targetByName[n];
                    foreach (var a in AddToSets(src, target, row, gameRow, copier, known, dangling)) extended.Add($"{n}.{a}");
                    if (Key(target, gameRow) != key) differs.Add(n);
                    continue;
                }
                // only a game row whose name grows out of the mod row's counts as its renamed version: small tables
                // (DT_SteeringAngles: an angle and a texture) hold equal rows for unrelated cars
                var newName = stockByKey.TryGetValue(key, out var same) ? same.FirstOrDefault(s => RenamedFrom(n, s)) : null;
                if (newName != null) { renamed.Add($"{n} → {newName}"); continue; }
                // retoc couldn't name something the row points at: not in the game nor in a switched-on mod
                if (key.Contains("UnknownExport:")) { unresolved.Add(n); continue; }
                var mine = copier.Row(row);
                if (added.TryGetValue(n, out var earlier))
                {
                    replaced++;
                    // two mods may share a rally (each adding its own stage to "CoteOpale"): both lists count
                    foreach (var a in KeepStages(target, earlier.Row, mine, known)) extended.Add($"{n}.{a} ({earlier.Mod})");
                }
                added[n] = (mod, mine);
                own++;
            }
            MergeNames(src, target);
            report.Line($"{name} ← {mod}: {own} own row(s) added" + (replaced > 0 ? $" ({replaced} replacing an earlier mod's)" : "") +
                        (renamed.Count > 0 ? $", {renamed.Count} leftover(s) of renamed game rows dropped ({string.Join(", ", renamed.Take(6))}{(renamed.Count > 6 ? ", …" : "")})" : ""));
            if (extended.Count > 0)
                report.Line($"{name} ← {mod}: lists put together: {string.Join(", ", extended.Take(8))}{(extended.Count > 8 ? ", …" : "")}");
            if (dangling.Count > 0)
                report.Problem(L.F("{0}: {1} adds to game rows references to rows nothing has ({2}): left out.",
                    name, mod, string.Join(", ", dangling.Take(8)) + (dangling.Count > 8 ? ", …" : "")));
            if (unresolved.Count > 0)
                report.Problem(L.F("{0}: {1} row(s) of {2} point at things neither the game nor a switched-on mod has ({3}): left out. A mod they need may be switched off.",
                    name, unresolved.Count, mod, string.Join(", ", unresolved.Take(8)) + (unresolved.Count > 8 ? ", …" : "")));
            if (differs.Count > 0)
                report.Problem(L.F("{0}: {1} has its own version of {2} game row(s) ({3}); the current game's version is used. If the mod meant to change them, that change is lost.",
                    name, mod, differs.Count, string.Join(", ", differs.Take(8)) + (differs.Count > 8 ? ", …" : "")));
        }
        foreach (var (_, (_, row)) in added) targetRows.Add(row);
        if (overrides != null)
        {
            overrides(target);
            UassetNames.Collect(target);
        }
        target["NamesReferencedFromExportDataCount"] = ((JArray)target["NameMap"]!).Count;

        var merged = UAsset.DeserializeJson(target.ToString(Formatting.None));
        merged.Mappings = usmap;
        using (EmptyLists.Typed(merged)) merged.Write(outFile);
        return targetRows.Count;
    }

    /// <summary>The value names the mappings list for an enum (EWeatherType → WT_CLEAR, …), null for one they don't know.</summary>
    static Func<string, ICollection<string>?> EnumNames(Usmap usmap) =>
        e => usmap.EnumMap != null && usmap.EnumMap.TryGetValue(e, out var en) ? en.Values.Values : null;

    /// <summary>
    /// A copy saved in UE's versioned layout names its enum values in full ("EWeatherType::WT_CLEAR") where the game's
    /// mappings list them short ("WT_CLEAR"). The game's unversioned table only takes a name the mappings list, so such a
    /// row stopped the whole merge ("Could not serialize EnumProperty value …"), and every row holding one looked changed.
    /// Shortened here, only for a property that names its enum (written as the value's index in the game's layout) and
    /// only where the mappings list the short name and not the full one. An element of a map or an array names no enum:
    /// UAssetAPI writes it as a name, full in the game's own tables too (DT_Cars: EUICarPerspective::Top), so it stays.
    /// </summary>
    internal static void ShortEnumNames(JToken asset, Func<string, ICollection<string>?> enumNames)
    {
        if (asset is not JContainer all) return;
        foreach (var o in all.DescendantsAndSelf().OfType<JObject>().ToList())
        {
            if (o["$type"]?.ToString().Contains("EnumPropertyData") != true || o["Value"] is not JValue { Type: JTokenType.String } v) continue;
            if (o["EnumType"] is not JValue { Type: JTokenType.String } et || et.ToString() is not { Length: > 0 } enumType) continue;
            var full = v.ToString();
            if (!full.StartsWith(enumType + "::", StringComparison.Ordinal)) continue;
            var shortName = full[(enumType.Length + 2)..];
            var names = enumNames(enumType);
            if (names != null && names.Contains(shortName) && !names.Contains(full)) o["Value"] = shortName;
        }
    }

    static bool RoundTrips(UAsset asset, string file)
    {
        try
        {
            using var typed = EmptyLists.Typed(asset);
            asset.Write(out var head, out var data);
            return head.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(file)) &&
                   data.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.ChangeExtension(file, ".uexp")));
        }
        catch { return false; }
    }

    static void CopyAsIs(string file, string outFile)
    {
        foreach (var ext in new[] { ".uasset", ".uexp", ".ubulk" })
        {
            var f = Path.ChangeExtension(file, ext);
            if (File.Exists(f)) File.Copy(f, Path.ChangeExtension(outFile, ext), true);
        }
    }

    /// <summary>
    /// Index (0-based) of the table holding the rows: the DataTable at the top of the package, or the one a top-level
    /// object owns (FMBL_BankLookup: an FMODBankLookup whose "DataTable" holds the rows, one sub-table per bank under it).
    /// </summary>
    static int MainExport(JObject asset)
    {
        var exports = (JArray)asset["Exports"]!;
        bool IsTable(int i) => exports[i]["$type"]?.ToString().Contains("DataTableExport") == true;
        int Outer(int i) => exports[i]["OuterIndex"]?.Value<int>() ?? 0;
        for (int i = 0; i < exports.Count; i++) if (IsTable(i) && Outer(i) == 0) return i;
        for (int i = 0; i < exports.Count; i++) if (IsTable(i) && Outer(i) > 0 && Outer(Outer(i) - 1) == 0) return i;
        throw new InvalidDataException("no DataTable export");
    }

    static string RowName(JToken row) => row["Name"]?.ToString() ?? "";

    /// <summary>A row's content (name left out) with object references written as paths, comparable across files.</summary>
    static string Key(JObject asset, JToken row) => Canonical(asset, row["Value"]!);

    /// <summary>
    /// A value as text that two files agree on when they hold the same data: object references as paths, and nothing of
    /// how it was written. A mod's copy is often tagged (UE's versioned layout, with a type name in each property's tag)
    /// where the game's is unversioned, and UAssetAPI names the elements of an array differently in each ("0" against
    /// the property's name): both left out, or every row of such a copy looks changed.
    /// </summary>
    static string Canonical(JObject asset, JToken value)
    {
        var copy = value.DeepClone();
        foreach (var o in Objects(copy).ToList()) o["Value"] = PathOf(asset, o["Value"]!.Value<int>());
        Canon(copy);
        return copy.ToString(Formatting.None);
    }

    static readonly string[] SerializationOnly =
        ["PropertyTypeName", "IsZero", "PropertyTagFlags", "PropertyTagExtensions", "PropertyGuid", "SerializationControl",
         "Operation", "StructGUID", "SerializeNone"];

    static void Canon(JToken t)
    {
        if (t is JObject o)
        {
            foreach (var k in SerializationOnly) o.Remove(k);
            // the elements of an array, set or map: their names are made up when read
            if ((o["ArrayType"] != null || o["KeyType"] != null) && o["Value"] is JArray elements)
                foreach (var e in elements)
                {
                    if (e is JObject eo) eo.Remove("Name");
                    else if (e is JArray pair) foreach (var p in pair.OfType<JObject>()) p.Remove("Name");
                }
            foreach (var p in o.Properties()) Canon(p.Value);
        }
        else if (t is JArray a) foreach (var x in a) Canon(x);
    }

    static string ElementKey(JObject asset, JToken element)
    {
        var copy = element.DeepClone();
        (copy as JObject)?.Remove("Name");
        return Canonical(asset, copy);
    }

    /// <summary>
    /// Adds to the game row's sets what the mod's version of the row has in them and the game's doesn't (a converted
    /// stage adds itself to its rally's Tracks). A DBReference to a row no table of this merge has is left out (in
    /// <paramref name="dangling"/>): a copy made for an older game may still list rows the game has since dropped.
    /// </summary>
    /// <returns>"Tracks: RallyPoland02R02" for each element added.</returns>
    static List<string> AddToSets(JObject src, JObject dst, JToken modRow, JToken gameRow, Copier copier,
        IReadOnlyDictionary<string, HashSet<string>>? known, List<string> dangling)
    {
        var added = new List<string>();
        static bool IsSet(JToken p) => p["$type"]?.ToString().Contains("SetPropertyData") == true;
        var gameProps = ((JArray)gameRow["Value"]!).OfType<JObject>().Where(IsSet).ToList();
        foreach (var mp in ((JArray)modRow["Value"]!).OfType<JObject>().Where(IsSet))
        {
            if (mp["Value"] is not JArray modElements) continue;
            var prop = mp["Name"]?.ToString();
            if (gameProps.FirstOrDefault(p => p["Name"]?.ToString() == prop)?["Value"] is not JArray gameElements) continue;
            var have = new HashSet<string>(gameElements.Select(e => ElementKey(dst, e)));
            foreach (var e in modElements)
            {
                if (!have.Add(ElementKey(src, e))) continue;
                var r = Reference(e);
                if (r is { } rf && known != null && known.TryGetValue(rf.Table, out var rows) && !rows.Contains(rf.Row))
                {
                    dangling.Add($"{prop}: {rf.Row}");
                    continue;
                }
                gameElements.Add(copier.Row(e));
                added.Add($"{prop}: {r?.Row ?? "…"}");
            }
        }
        return added;
    }

    /// <summary>
    /// Keeps, in a mod's row that replaces another mod's, the stages the other one listed: a rally's Tracks, a stage's
    /// Variants. Only those: any other set (the events a stage is offered in) is the later mod's to say. Both rows are in
    /// the merged table's own terms already.
    /// </summary>
    /// <returns>"Tracks: CamiersLongvilliersV2" for each one kept.</returns>
    internal static List<string> KeepStages(JObject table, JToken earlier, JToken row, IReadOnlyDictionary<string, HashSet<string>>? known)
    {
        var kept = new List<string>();
        static IEnumerable<JObject> Sets(JToken r) => ((JArray)r["Value"]!).OfType<JObject>().Where(p => p["$type"]?.ToString().Contains("SetPropertyData") == true);
        foreach (var old in Sets(earlier))
        {
            var prop = old["Name"]?.ToString();
            if (old["Value"] is not JArray from || Sets(row).FirstOrDefault(p => p["Name"]?.ToString() == prop)?["Value"] is not JArray to) continue;
            var have = new HashSet<string>(to.Select(e => ElementKey(table, e)));
            foreach (var e in from)
            {
                if (Reference(e) is not { Table: "Tracks" or "TracksVariants" } r || !have.Add(ElementKey(table, e))) continue;
                if (known != null && known.TryGetValue(r.Table, out var rows) && !rows.Contains(r.Row)) continue;
                to.Add(e.DeepClone());
                kept.Add($"{prop}: {r.Row}");
            }
        }
        return kept;
    }

    /// <summary>The table and row a DBReference element names ("Tracks", "RallyPoland02R02").</summary>
    static (string Table, string Row)? Reference(JToken element)
    {
        if (element["StructType"]?.ToString() != "DBReference" || element["Value"] is not JArray fields) return null;
        string? Field(string n) => fields.FirstOrDefault(f => f["Name"]?.ToString() == n)?["Value"]?.ToString();
        return Field("Table") is { } t && Field("Row") is { } r ? (t, r) : null;
    }

    /// <summary>Table ("Tracks" for DT_Tracks) → the row names the game's and the mods' copies have; tables UAssetAPI
    /// can't read are left out (unknown: references into them aren't checked).</summary>
    static Dictionary<string, HashSet<string>> KnownRows(IEnumerable<string> tables, string stockDir,
        IReadOnlyList<(TableMods.TableMod Mod, string Dir)> modDirs, Usmap usmap)
    {
        var known = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var t in tables)
        {
            var rows = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (!AddRows(Path.Combine(stockDir, t + ".uasset"), rows, usmap)) continue;
            foreach (var (m, dir) in modDirs)
                if (m.Tables.Contains(t, StringComparer.OrdinalIgnoreCase)) AddRows(Path.Combine(dir, t + ".uasset"), rows, usmap);
            var n = Name(t);
            known[n.StartsWith("DT_", StringComparison.OrdinalIgnoreCase) ? n[3..] : n] = rows;
        }
        return known;
    }

    static bool AddRows(string file, HashSet<string> rows, Usmap usmap)
    {
        try
        {
            var data = new UAsset(file, Engine, usmap).Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data;
            if (data == null) return false;
            foreach (var r in data) rows.Add(r.Name.ToString());
            return true;
        }
        catch { return false; }
    }

    /// <summary>Object references (ObjectProperty and the like, not soft paths) anywhere under a token.</summary>
    static IEnumerable<JObject> Objects(JToken t)
    {
        if (t is JObject o)
        {
            var type = o["$type"]?.ToString() ?? "";
            if (type.Contains("ObjectPropertyData") && !type.Contains("Soft") && o["Value"]?.Type == JTokenType.Integer) yield return o;
            foreach (var p in o.Properties()) foreach (var x in Objects(p.Value)) yield return x;
        }
        else if (t is JArray a) foreach (var x in a) foreach (var y in Objects(x)) yield return y;
    }

    static string PathOf(JObject asset, int index)
    {
        if (index == 0) return "null";
        if (index < 0)
        {
            var im = asset["Imports"]![-index - 1]!;
            var outer = im["OuterIndex"]!.Value<int>();
            return (outer != 0 ? PathOf(asset, outer) + "." : "") + im["ObjectName"] + ":" + im["ClassName"];
        }
        var ex = asset["Exports"]![index - 1]!;
        var eo = ex["OuterIndex"]!.Value<int>();
        return (eo != 0 ? PathOf(asset, eo) + "." : "export:") + ex["ObjectName"];
    }

    static void MergeNames(JObject src, JObject target)
    {
        var names = (JArray)target["NameMap"]!;
        var have = new HashSet<string>(names.Select(n => n.ToString()), StringComparer.Ordinal);
        foreach (var n in (JArray)src["NameMap"]!)
            if (have.Add(n.ToString())) names.Add(n.ToString());
    }

    /// <summary>Copies rows from one package's JSON into another's, bringing the imports and exports they point at.</summary>
    sealed class Copier(JObject src, JObject dst, int srcMain, int dstMain)
    {
        readonly Dictionary<int, int> _map = Skeleton(src, dst, srcMain, dstMain);

        /// <summary>The table and the objects above it are the same in both packages.</summary>
        static Dictionary<int, int> Skeleton(JObject src, JObject dst, int srcMain, int dstMain)
        {
            var map = new Dictionary<int, int> { [0] = 0 };
            int s = srcMain + 1, d = dstMain + 1;
            while (s > 0 && d > 0)
            {
                map[s] = d;
                s = src["Exports"]![s - 1]!["OuterIndex"]!.Value<int>();
                d = dst["Exports"]![d - 1]!["OuterIndex"]!.Value<int>();
            }
            return map;
        }
        static readonly string[] DepLists =
            ["SerializationBeforeSerializationDependencies", "CreateBeforeSerializationDependencies",
             "SerializationBeforeCreateDependencies", "CreateBeforeCreateDependencies"];

        public JToken Row(JToken row)
        {
            var copy = row.DeepClone();
            foreach (var o in Objects(copy).ToList()) o["Value"] = Map(o["Value"]!.Value<int>());
            return copy;
        }

        int Map(int index)
        {
            if (_map.TryGetValue(index, out var m)) return m;
            return index < 0 ? Import(index) : Export(index);
        }

        int Import(int index)
        {
            var im = (JObject)src["Imports"]![-index - 1]!;
            var outer = Map(im["OuterIndex"]!.Value<int>());
            var imports = (JArray)dst["Imports"]!;
            for (int i = 0; i < imports.Count; i++)
            {
                var d = imports[i];
                if (d["OuterIndex"]!.Value<int>() == outer && Same(d, im, "ObjectName") && Same(d, im, "ClassName") &&
                    Same(d, im, "ClassPackage") && Same(d, im, "PackageName"))
                    return _map[index] = -(i + 1);
            }
            var copy = (JObject)im.DeepClone();
            copy["OuterIndex"] = outer;
            imports.Add(copy);
            return _map[index] = -imports.Count;
        }

        static bool Same(JToken a, JToken b, string key) => string.Equals(a[key]?.ToString(), b[key]?.ToString(), StringComparison.Ordinal);

        int Export(int index)
        {
            var ex = (JObject)src["Exports"]![index - 1]!;
            var exports = (JArray)dst["Exports"]!;
            var copy = (JObject)ex.DeepClone();
            exports.Add(copy);
            var mine = exports.Count;
            _map[index] = mine; // before the references below, which may point back at it
            foreach (var f in new[] { "ClassIndex", "SuperIndex", "TemplateIndex", "OuterIndex" })
                if (copy[f]?.Type == JTokenType.Integer) copy[f] = Map(copy[f]!.Value<int>());
            foreach (var list in DepLists)
                if (copy[list] is JArray deps) copy[list] = new JArray(deps.Select(d => Map(d.Value<int>())));
            foreach (var o in Objects(copy).ToList()) o["Value"] = Map(o["Value"]!.Value<int>());
            if (dst["DependsMap"] is JArray dm) dm.Add(new JArray());
            // the package's own dependency lists that named it (the table waits for its sub-objects)
            var srcTop = src["Exports"]![srcMain]!;
            var dstTop = dst["Exports"]![dstMain]!;
            foreach (var list in DepLists)
                if (srcTop[list] is JArray s && s.Any(d => d.Value<int>() == index) && dstTop[list] is JArray d2 && !d2.Any(d => d.Value<int>() == mine))
                    d2.Add(mine);
            return mine;
        }
    }

    // --- retoc and files ---

    /// <summary>
    /// The tables in one retoc run (each run mounts every container: ~0.4 s, so one per table was most of a merge,
    /// 2026-12-08: 117 runs, 24 of 33 s). A table that run didn't bring out (retoc stopped on a package) gets one of
    /// its own, which says what's wrong.
    /// </summary>
    /// <param name="source">whose tables they are, for the message when one can't be unpacked.</param>
    /// <param name="failed">gets each table that can't be unpacked, and why; without it, the first one ends the run.</param>
    static void ExtractAll(string retoc, string input, string outDir, IReadOnlyCollection<string> tables, string source, CancellationToken ct,
        Action<string, Exception>? failed = null)
    {
        if (tables.Count > 1)
        {
            var args = new List<string> { "to-legacy", input, outDir };
            foreach (var n in tables.Select(t => Name(t) + ".uasset").Distinct(StringComparer.OrdinalIgnoreCase)) { args.Add("--filter"); args.Add(n); }
            args.AddRange(["--no-shaders", "--version", UeVersion]);
            try { Run(retoc, ct, [.. args]); } catch (InvalidOperationException e) when (e is not RetocUnavailableException) { }
        }
        foreach (var t in tables)
        {
            ct.ThrowIfCancellationRequested();
            if (File.Exists(Path.Combine(outDir, t + ".uasset"))) continue;
            try { Extract(retoc, input, outDir, t, source, ct); }
            catch (Exception e) when (failed != null && e is InvalidOperationException or FileNotFoundException && e is not RetocUnavailableException) { failed!(t, e); }
        }
    }

    static void Extract(string retoc, string input, string outDir, string table, string source, CancellationToken ct)
    {
        Run(retoc, ct, "to-legacy", input, outDir, "--filter", Name(table) + ".uasset", "--no-shaders", "--version", UeVersion);
        if (!File.Exists(Path.Combine(outDir, table + ".uasset")))
            throw new FileNotFoundException(L.F("{0} could not be extracted from {1}.", Name(table), source));
    }

    /// <summary>The game's Paks folder, or (when mods sit in Paks\ too) a folder of links to only its own containers.</summary>
    static string StockInput(GameInstall game, List<PakMod> mods, string work)
    {
        if (!mods.Any(m => m.Enabled && string.Equals(Path.GetFullPath(m.Directory).TrimEnd('\\'), Path.GetFullPath(game.PaksDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
            return game.PaksDir;
        var stage = Path.Combine(work, "stockstage");
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".utoc") || f.EndsWith(".ucas")))
                Link(f, Path.Combine(stage, Path.GetFileName(f)));
        return stage;
    }

    /// <summary>
    /// What a mod's tables are read from: the game's containers, the other switched-on mods that ship none of the same
    /// tables, and the mod. retoc names what a row points at by looking it up in the containers it is given: with the mod
    /// alone, everything outside it comes out as "UnknownExport". Mods shipping the same tables stay out, so the copy
    /// read is this mod's; so do those retoc stops on (<see cref="IoStoreToc.StopsRetoc"/>).
    /// </summary>
    static string ModStage(GameInstall game, List<PakMod> mods, List<TableMods.TableMod> tableMods, TableMods.TableMod tm, string stage, CancellationToken ct = default)
    {
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)))
                Link(f, Path.Combine(stage, Path.GetFileName(f)), ct);
        var mine = new HashSet<string>(tm.Tables, StringComparer.OrdinalIgnoreCase);
        var clash = tableMods.Where(o => o.Mod != tm.Mod && o.Tables.Any(mine.Contains)).Select(o => o.Mod).ToHashSet();
        foreach (var m in mods.Where(m => m.Readable && !TableMods.IsOwn(m) && m != tm.Mod && !clash.Contains(m) && !IoStoreToc.StopsRetoc(game, m)).Append(tm.Mod))
        {
            var files = m.Files.Where(f => !f.EndsWith(".sig", StringComparison.OrdinalIgnoreCase)).ToList();
            if (m != tm.Mod && files.Any(f => File.Exists(Path.Combine(stage, Path.GetFileName(f))))) continue; // same file name as one staged
            foreach (var f in files) Link(f, Path.Combine(stage, Path.GetFileName(f)), ct);
        }
        return stage;
    }

    internal static bool SameFile(string a, string b) =>
        File.Exists(a) && File.Exists(b) && new FileInfo(a).Length == new FileInfo(b).Length && File.ReadAllBytes(a).AsSpan().SequenceEqual(File.ReadAllBytes(b));

    /// <summary>retoc needs the game's script objects (global.utoc) next to a mod container to convert it.</summary>
    internal static void StageGlobal(GameInstall game, string dir)
    {
        foreach (var ext in new[] { ".utoc", ".ucas" })
            Link(Path.Combine(game.PaksDir, "global" + ext), Path.Combine(dir, "global" + ext));
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CreateHardLink(string lpFileName, string lpExistingFileName, IntPtr lpSecurityAttributes);

    [DllImport("libc", EntryPoint = "link")]
    static extern int LinkUnix([MarshalAs(UnmanagedType.LPUTF8Str)] string from, [MarshalAs(UnmanagedType.LPUTF8Str)] string to);

    /// <summary>A hard link (same drive: no copy of a 2 GB container), else a copy. A drive that can't hard-link
    /// (exFAT, FAT32) gets real copies: those are only made while the drive keeps <see cref="ReserveBytes"/> free
    /// (<see cref="DiskFullException"/> otherwise), and a stop breaks one off between two chunks.</summary>
    internal static void Link(string from, string to, CancellationToken ct = default)
    {
        if (File.Exists(to)) DeleteFile(to);
        if (!TestNoHardLinks.Value && (OperatingSystem.IsWindows() ? CreateHardLink(to, from, IntPtr.Zero) : LinkUnix(from, to) == 0)) return;
        if (WorkCopies.Now?.Take(from, to) == true) return;
        var size = new FileInfo(from).Length;
        var drive = Drives.Of(Path.GetDirectoryName(Path.GetFullPath(to))!);
        var root = drive.Name;
        var reserve = TestReserve.Value ?? ReserveBytes(drive.TotalSize);
        if (drive.AvailableFreeSpace - size < reserve)
            throw new DiskFullException(L.F("{0} can't make hard links (exFAT or FAT32 drive?), so the launcher's work files are copies there, and copying {1} would leave less than {2} free. Free some space, or put the game on an NTFS drive.",
                root, Gb(size), Gb(reserve)));
        try
        {
            using var src = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            using var dst = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 20);
            var buf = new byte[4 << 20];
            int n;
            while ((n = src.Read(buf, 0, buf.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                dst.Write(buf, 0, n);
                WorkCopies.Now?.Copied(from, n);
            }
        }
        catch { try { File.Delete(to); } catch { } throw; }
        WorkCopies.Now?.Made(from, to);
    }

    /// <summary>Tests: behave as on a drive that can't hard-link, and/or ask for this much free room.</summary>
    internal static readonly AsyncLocal<bool> TestNoHardLinks = new();
    internal static readonly AsyncLocal<long?> TestReserve = new();

    /// <summary>What a copy must leave free on its drive: 20 GB, or 5 % of a drive over 400 GB.</summary>
    internal static long ReserveBytes(long driveSize) => Math.Max(20L << 30, driveSize / 20);

    static string Gb(long bytes) => $"{bytes / (double)(1L << 30):0.#} GB";

    /// <summary>A work copy that would fill the drive: everything that needs one stops.</summary>
    public sealed class DiskFullException(string message) : IOException(message);

    /// <summary>Deletes a work folder. Hard links in it: deleting the link never touches the game's or the mod's own file.</summary>
    public static void DeleteDir(string dir)
    {
        if (!Directory.Exists(dir)) return;
        WorkCopies.Now?.Keep(dir);
        // a link to a read-only file is read-only too, and Windows refuses to delete it ("Access to the path 'X.ucas' is
        // denied"): one such mod ended every mod check and merge (Discord report 52SQ7J, 2026-12-27)
        if (OperatingSystem.IsWindows())
            foreach (var f in new DirectoryInfo(dir).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
                         .Where(f => f.IsReadOnly).ToList())
                DeleteFile(f.FullName);
        Directory.Delete(dir, true);
    }

    /// <summary>Deletes a file, read-only or not. The attribute belongs to the file, not to the link: it is left on it, so
    /// the mod's own file stays read-only (taken off only where Windows or the drive can't delete past it).</summary>
    static void DeleteFile(string path)
    {
        if (OperatingSystem.IsWindows() && File.Exists(path) && File.GetAttributes(path).HasFlag(FileAttributes.ReadOnly))
        {
            using (var h = CreateFile(@"\\?\" + Path.GetFullPath(path), 0x10000 /* DELETE */, 7, IntPtr.Zero, 3 /* OPEN_EXISTING */, 0x200000 /* the link itself */, IntPtr.Zero))
            {
                var how = 0x1 | 0x2 | 0x10; // delete, at once, read-only or not (FileDispositionInfoEx, Windows 10 1809)
                if (!h.IsInvalid && SetFileInformationByHandle(h, 21, ref how, sizeof(int))) return;
            }
            File.SetAttributes(path, FileAttributes.Normal);
        }
        File.Delete(path);
    }

    [DllImport("kernel32.dll", EntryPoint = "CreateFileW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, int kind, ref int info, int size);

    /// <summary>The name retoc looks for beside itself (its oodle_loader; the file's contents aren't checked).</summary>
    static readonly string RetocOodle = OperatingSystem.IsWindows() ? "oo2core_9_win64.dll" : "liboo2corelinux64.so.9";

    /// <summary>
    /// The retoc to run, with an Oodle runtime next to it. retoc downloads Oodle by itself when none is there; the
    /// launcher doesn't ship Oodle (not ours to give away) and never downloads without a click, so it hands retoc the
    /// player's own copy (the one content reading uses) first. When the launcher's folder can't be written, retoc is
    /// copied into %LOCALAPPDATA%\AcrLauncher\retoc and runs from there.
    /// </summary>
    internal static string PrepareRetoc(string exe)
    {
        if (File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, RetocOodle))) return exe;
        var oodle = OwnOodle() ?? throw new RetocUnavailableException(
            L.T("No Oodle runtime yet: retoc needs one. Click Download Oodle in Settings (or point the launcher at one), then try again."));
        try { File.Copy(oodle, Path.Combine(Path.GetDirectoryName(exe)!, RetocOodle)); return exe; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var dir = Path.Combine(ToolsLocator.StoreDir, "retoc");
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, Path.GetFileName(exe));
        var src = new FileInfo(exe);
        var dst = new FileInfo(copy);
        if (!dst.Exists || dst.Length != src.Length || dst.LastWriteTimeUtc != src.LastWriteTimeUtc) File.Copy(exe, copy, true);
        var lic = Path.Combine(Path.GetDirectoryName(exe)!, "LICENSE");
        if (File.Exists(lic)) File.Copy(lic, Path.Combine(dir, "LICENSE"), true);
        if (!File.Exists(Path.Combine(dir, RetocOodle))) File.Copy(oodle, Path.Combine(dir, RetocOodle));
        return copy;
    }

    /// <summary>The player's Oodle runtime: the one in the settings, else one in the launcher's own Oodle folder.</summary>
    static string? OwnOodle()
    {
        string? set = null;
        try { set = LauncherSettings.Load().OodleDll; } catch { }
        var names = new[] { RetocOodle, ToolsLocator.OodleStoreName };
        var all = new List<string>();
        if (set != null) all.Add(set);
        all.AddRange(names.Select(n => Path.Combine(ToolsLocator.OodleStore, n)));
        return all.FirstOrDefault(File.Exists);
    }

    /// <summary>retoc can't work at all here (no Oodle, not started, disk full, files locked): not about the package it
    /// was given, so running it again on fewer packages is no use.</summary>
    internal sealed class RetocUnavailableException(string message, Exception? inner = null) : InvalidOperationException(message, inner);

    /// <summary>The line of retoc's output that blames the PC and not a package, or null. Windows error codes (retoc
    /// prints them as "os error 112" or "code: 112"): 5 denied, 8, 14, 1450 and 1455 memory, 32 and 33 locked, 39 and
    /// 112 disk full. Linux has its own: 5 disk error, 12 memory, 13 denied, 24 too many files, 28 and 122 disk full, 30 read only.</summary>
    internal static string? PcTrouble(string output) => PcTrouble(output, OperatingSystem.IsWindows());

    internal static string? PcTrouble(string output, bool windows) =>
        output.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => System.Text.RegularExpressions.Regex.IsMatch(l,
            @"(\bos error |\bcode: )(" + (windows ? "5|8|14|32|33|39|112|1450|1455" : "5|12|13|24|28|30|122") + @")\b|Oodle (loader error|libloading error|initialization failed|lib hash mismatch)"));

    internal static string Run(string exe, params string[] args) => Run(exe, CancellationToken.None, args);

    /// <summary>Runs retoc to its end; a cancel stops it, and what it started, at once.</summary>
    internal static string Run(string exe, CancellationToken ct, params string[] args)
    {
        ct.ThrowIfCancellationRequested();
        Process? started;
        try
        {
            exe = PrepareRetoc(exe);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            started = Process.Start(psi);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            throw new RetocUnavailableException(e.Message, e);
        }
        using var p = started ?? throw new RetocUnavailableException("could not start " + exe);
        var output = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        using (ct.Register(() => { try { p.Kill(entireProcessTree: true); } catch { } }))
        {
            // once killed it's gone in a moment: waited for, so that its files can be deleted
            var clock = Stopwatch.StartNew();
            var said = false;
            while (!p.WaitForExit(500))
            {
                // held up (an antivirus?) or a slow drive: a problem report shows where a run stood
                if (!said && clock.ElapsedMilliseconds > 30_000) { said = true; ActionLog.Add($"retoc {args[0]} still runs after 30 s"); }
                if (ct.IsCancellationRequested) { p.WaitForExit(5000); break; }
            }
            if (said) ActionLog.Add($"retoc {args[0]} ended after {clock.Elapsed.TotalSeconds:0} s");
        }
        ct.ThrowIfCancellationRequested();
        p.WaitForExit(); // the rest of its output
        var text = output.ToString();
        if (p.ExitCode != 0)
        {
            var failed = $"retoc {args[0]} failed (exit {p.ExitCode})";
            if (PcTrouble(text) is { } why) throw new RetocUnavailableException(failed + ": " + why);
            // a DLL missing or wrong, or Windows out of memory: it never got to the packages
            if (!OperatingSystem.IsWindows() && p.ExitCode is 126 or 127) throw new RetocUnavailableException(failed + ": " + text.Trim());
            if (unchecked((uint)p.ExitCode) is 0xC0000135 or 0xC0000142 or 0xC000007B or 0xC0000017) throw new RetocUnavailableException(failed);
            throw new InvalidOperationException(failed + ": " + text.Trim().Split('\n').LastOrDefault()?.Trim());
        }
        return text;
    }
}
