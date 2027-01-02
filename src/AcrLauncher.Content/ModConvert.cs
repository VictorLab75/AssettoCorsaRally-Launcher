using AcrLauncher.Core;
using Newtonsoft.Json.Linq;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Brings mods made for an older game build up to the current one (<see cref="ModFixes"/>). Per mod:
/// <list type="number">
/// <item>its packages are unpacked (retoc, next to the game's containers and the other mods, so references resolve),
/// with the game's blueprints they derive from (UAssetAPI reads a blueprint's parent from the file beside it);</item>
/// <item>each is read with the current build's layout. Packages that don't read back byte for byte, but do with an
/// older build's layout (the launcher keeps the mappings of every build it saw), mark the mod as made for that
/// build;</item>
/// <item>every package that reads exactly with that older layout is written again, by property name, with the current
/// one. A setting the game no longer has is dropped; one the update moved, same name and type, from the object into
/// one of its structs (FFBMultiplier: CarData → SteerData, 2026-11-19) moves with it. A changed type stops the mod's
/// fix: nothing is guessed;</item>
/// <item>the rewritten packages are checked (they read exactly with the current layout and hold the same values), put
/// in a container of their own (<see cref="ModFixes.StemFor"/>), verified and read back.</item>
/// </list>
/// A mod car (AcrCarData) also follows the update's changes to the stock car it was made from (<see cref="CarUpdate"/>):
/// the settings it has as that car had them go the way the stock car's went, its own are kept. Without a record of
/// both builds' stock cars (<see cref="StockCars"/>), settings the update added get the game's own default. Material
/// instances with switches of their own get this build's shader map (<see cref="MaterialShaders"/>), or show grey.
/// All of it is in the report. The mod's files are never written; nothing goes in the game until every fix is built
/// and checked.
/// </summary>
public static class ModConvert
{
    const string UeVersion = "UE5_6";
    static readonly EngineVersion Engine = EngineVersion.VER_UE5_6;

    /// <summary>ACRL_TIMING=1: how long each step took, on stderr (for speeding up the checks).</summary>
    internal static readonly bool Timing = Environment.GetEnvironmentVariable("ACRL_TIMING") == "1";
    static readonly System.Diagnostics.Stopwatch TimingClock = System.Diagnostics.Stopwatch.StartNew();
    static double _lastMark;
    static readonly List<(double S, string Rel, long B)> Slow = [];
    static int _gcCount;
    static double _gcSecs;
    internal static void Mark(string what)
    {
        if (!Timing) return;
        var now = TimingClock.Elapsed.TotalSeconds;
        double was;
        lock (TimingClock) { was = _lastMark; _lastMark = now; }
        Console.Error.WriteLine($"[t {now,8:F1}s +{now - was,7:F1}s] {what}");
    }

    public static Task<TableMerge.Report> RunAsync(GameInstall game, string usmapPath, string retoc, Action<string>? progress = null,
        CancellationToken ct = default, Action<double>? fraction = null, string? oodleDll = null) =>
        Task.Run(() => Run(game, usmapPath, retoc, progress, ct, fraction: fraction, oodleDll: oodleDll), ct);

    /// <param name="usmapPath">the current build's mappings; the older builds' are the other .usmap files beside it.</param>
    /// <param name="testOut">a folder to put the built fixes in instead of the game (nothing in the game, no state saved).</param>
    /// <param name="only">mod ids to check, whatever the state says (tests).</param>
    /// <param name="oodleDll">to read the stock cars of this build (<see cref="StockCars"/>) when they aren't on record yet.</param>
    public static TableMerge.Report Run(GameInstall game, string usmapPath, string retoc, Action<string>? progress, CancellationToken ct,
        string? testOut = null, Action<double>? fraction = null, IReadOnlyCollection<string>? only = null, string? oodleDll = null)
    {
        using var cap = MemoryCap.ForReading();
        var report = new TableMerge.Report();
        // a test build only reads the game's containers: it may run while the game does
        if (testOut == null && GameProcess.IsRunning()) { report.Summary = L.T("Close the game first: the mod fixes are written into its mods folder."); return report; }
        using var log = ActionLog.During("checking mods for this build");
        TableMerge.Report One() => RunOne(game, usmapPath, retoc, progress, ct, testOut, fraction, only, oodleDll, report);
        return testOut != null ? One() : TableMerge.Alone(report, One);
    }

    static TableMerge.Report RunOne(GameInstall game, string usmapPath, string retoc, Action<string>? progress, CancellationToken ct,
        string? testOut, Action<double>? fraction, IReadOnlyCollection<string>? only, string? oodleDll, TableMerge.Report report)
    {
        void Say(string s) => progress?.Invoke(s);
        var build = game.BuildId ?? "";
        var mods = ModScanner.ScanAll(game);
        var saved = ModFixes.LoadState();
        var status = ModCheckGuard.Without(ModFixes.Decide(mods, saved, build), build);
        var todo = only != null ? ModFixes.Candidates(mods).Where(m => only.Contains(m.Id, StringComparer.OrdinalIgnoreCase)).ToList() : status.Mods.ToList();
        var state = saved != null && saved.BuildId == build && saved.Version >= ModFixes.CheckVersion
            ? saved : new ModFixes.State { BuildId = build, Version = ModFixes.CheckVersion };
        report.Line($"Game build {build}, {DateTime.Now:yyyy-MM-dd HH:mm}");
        var older = ModFixes.KnownMappings(Path.GetDirectoryName(usmapPath)!)
            .Where(x => long.TryParse(build, out var b) && long.Parse(x.Build) < b).ToList();
        report.Line(older.Count > 0
            ? $"Older layouts known: {string.Join(", ", older.Select(o => o.Build))}"
            : "No older build's layout known: a mod made for an older game can't be read the way it was made.");

        // on the game's drive (hard links to its containers); a test build's beside its output
        // (another drive can't hard-link: the containers would be copied, tens of GB)
        var work = testOut != null && string.Equals(Path.GetPathRoot(Path.GetFullPath(testOut)), Path.GetPathRoot(Path.GetFullPath(game.Root)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(testOut, "work")
            : Path.Combine(game.Root, testOut != null ? "AcrLauncher-fixwork-test" : "AcrLauncher-fixwork");
        using var copies = new WorkCopies(game.PaksDir, work, Say);
        var built = new List<(PakMod Mod, string Dir, string Stem)>();
        // mods whose check broke off (retoc error, file in use…): not put on record, so the next check tries again,
        // and their earlier fix stays in place
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var lastError = "";
        // the fix each mod had before this run: replaced by its new one (and only that name: another mod's fix can
        // share a cleaned-up name, e.g. "Car (v2)" and "Car [v2]", or the same name in another folder)
        // after a game update: mods made for the last build whose classes have the same layout in this one read as
        // they did, and keep their result (a stage mod is minutes of reading)
        var carried = 0;
        if (saved != null && saved.BuildId != build && saved.Version >= ModFixes.CheckVersion && only == null && testOut == null)
        {
            var now = LoadUsmap(usmapPath);
            foreach (var m in todo.ToList())
            {
                if (saved.Mods.GetValueOrDefault(m.Id) is not { Verdict: ModFixes.Verdict.Current, Layout: { } was, Classes: { Count: > 0 } classes } old
                    || old.Fingerprint != ModFixes.Fingerprint(m) || UsmapLayouts.Hash(now, classes) != was) continue;
                state.Mods[m.Id] = old;
                todo.Remove(m);
                carried++;
                report.Line($"{m.Name}: made for build {saved.BuildId}, its classes are laid out the same in this one: nothing to check");
            }
        }
        // mods moved or renamed folder since: on record under their new id
        foreach (var m in ModFixes.Candidates(mods))
            if (!state.Mods.ContainsKey(m.Id) && ModFixes.Find(state, m, mods) is { } moved)
            {
                if (moved.Verdict == ModFixes.Verdict.Fixed)
                    foreach (var id in state.Mods.Where(kv => ReferenceEquals(kv.Value, moved)).Select(kv => kv.Key).ToList()) state.Mods.Remove(id);
                state.Mods[m.Id] = moved;
            }
        var previous = todo.ToDictionary(m => m.Id, m => state.Mods.GetValueOrDefault(m.Id)?.Fix, StringComparer.OrdinalIgnoreCase);
        HashSet<string> OthersFixes(string id) => state.Mods.Where(kv => !kv.Key.Equals(id, StringComparison.OrdinalIgnoreCase) && kv.Value.Fix != null)
            .Select(kv => kv.Value.Fix!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        try
        {
            TableMerge.DeleteDir(work);
            Directory.CreateDirectory(work);
            if (todo.Count > 0)
            {
                try { if (!StockCars.Ensure(game, usmapPath, oodleDll)) report.Line("This build's stock cars couldn't be read (no Oodle runtime?): mod cars keep their settings as they are."); }
                catch (Exception ex) { report.Line($"This build's stock cars couldn't be read ({ex.Message}): mod cars keep their settings as they are."); }
            }
            var ctx = new Context(game, usmapPath, retoc, work, StockCars.Load(build), ct)
            {
                LayoutsDir = testOut != null ? Path.Combine(testOut, "layouts") : ModLayouts.DefaultDir,
                OodleDll = oodleDll,
            };
            var entries = new List<(string Id, ModFixes.Entry Entry)>();
            IEnumerable<(string, bool)> Through() => entries.Select(e => (e.Id, !failed.Contains(e.Id) && e.Entry.Verdict != ModFixes.Verdict.CantFix));
            for (int i = 0; i < todo.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var m = todo[i];
                Say(L.F("Checking {0}…", m.Name));
                void Part(double f) => fraction?.Invoke((i + Math.Clamp(f, 0, 1)) / Math.Max(1, todo.Count));
                Part(0);
                var entry = new ModFixes.Entry { Fingerprint = ModFixes.Fingerprint(m) };
                entries.Add((m.Id, entry));
                var guarded = only == null && testOut == null;
                if (guarded) ModCheckGuard.Begin(m, build);
                try
                {
                    var dir = Path.Combine(work, "m" + i);
                    var stem = previous[m.Id] ?? ModFixes.StemFor(m);
                    var taken = OthersFixes(m.Id);
                    taken.UnionWith(built.Select(b => b.Stem));
                    for (var k = 2; taken.Contains(stem); k++) stem = ModFixes.StemFor(m)[..^4] + "-" + k + "_9_P";
                    if (ConvertMod(ctx, mods, m, older, dir, stem, entry, report, Say, Part) is { } outDir)
                        built.Add((m, outDir, stem));
                }
                catch (OperationCanceledException) { throw; }
                catch (TableMerge.DiskFullException ex)
                {
                    // the next mods would need the same room: stop here, the work files go in the finally below
                    failed.Add(m.Id);
                    report.Problem(ex.Message);
                    throw;
                }
                catch (Exception ex)
                {
                    failed.Add(m.Id);
                    lastError = ex.Message;
                    if (guarded && ex is OutOfMemoryException) ModCheckGuard.LeaveAlone(m, build);
                    report.Problem(L.F("{0}: the check failed ({1}); the mod is left as it is.", m.Name, ex.Message));
                }
                finally
                {
                    if (guarded) ModCheckGuard.End();
                    // only the built fix is needed later: its unpacked copies and staged containers go now. Where the
                    // game's drive can't hard-link (exFAT…) those are real copies of the game's containers, tens of GB
                    // a mod: kept to the end, they filled players' drives.
                    var mine = Path.Combine(work, "m" + i);
                    if (Directory.Exists(mine))
                        foreach (var sub in Directory.EnumerateDirectories(mine).Where(d => !Path.GetFileName(d).Equals("built", StringComparison.OrdinalIgnoreCase)).ToList())
                            try { TableMerge.DeleteDir(sub); } catch { }
                }
                if (!failed.Contains(m.Id)) state.Mods[m.Id] = entry;
                Part(1);
            }

            if (testOut != null)
            {
                Directory.CreateDirectory(testOut);
                ctx.KeepRecords(Through());
                foreach (var (_, d, _) in built)
                    foreach (var f in Directory.EnumerateFiles(d)) File.Copy(f, Path.Combine(testOut, Path.GetFileName(f)), true);
                report.Ok = true;
                report.Summary = $"test build in {testOut} ({built.Count} fix(es), {report.Problems.Count} to check); nothing written in the game";
                report.Line(report.Summary);
                return report;
            }

            // into the game (only now): stale fixes and the checked mods' old fixes out, the new ones in
            var replaced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in todo.Where(m => !failed.Contains(m.Id)))
            {
                if (previous[m.Id] is { } was) replaced.Add(was);
                // a fix of this mod's name no other mod claims (made before the state was kept, or by hand)
                if (!OthersFixes(m.Id).Contains(ModFixes.StemFor(m))) replaced.Add(ModFixes.StemFor(m));
            }
            var toRemove = mods.Where(ModFixes.IsFix).Where(f => status.Stale.Contains(f) || replaced.Contains(f.Name)
                || built.Any(b => b.Stem.Equals(f.Name, StringComparison.OrdinalIgnoreCase))).ToList();
            if (GameProcess.IsRunning())
            {
                // nothing to write: the check still counts (a big mod isn't checked all over again at the next start)
                if (built.Count == 0 && toRemove.Count == 0) { state.Checked = DateTime.Now; ModFixes.SaveState(state); }
                report.Summary = L.T("The game was started meanwhile: nothing written. Close it and try again.");
                return report;
            }
            // the new fixes go in beside the old ones first (".new"): a full disk or a locked file stops here with
            // the game's mods folder as it was
            var dest = ModFixes.Dir(game);
            var incoming = new List<(string Temp, string Final)>();
            try
            {
                foreach (var (m, d, stem) in built)
                {
                    Directory.CreateDirectory(dest);
                    foreach (var f in Directory.EnumerateFiles(d))
                    {
                        var final = Path.Combine(dest, Path.GetFileName(f));
                        File.Copy(f, final + ".new", true);
                        incoming.Add((final + ".new", final));
                    }
                }
                Swap(toRemove.SelectMany(x => x.Files), incoming, Path.Combine(work, "replaced"));
            }
            finally
            {
                // none left behind: half-copied ones, and those of a run that was killed, too
                if (Directory.Exists(dest))
                    foreach (var t in Directory.GetFiles(dest, "*.new")) try { File.Delete(t); } catch { }
            }
            foreach (var f in toRemove) report.Line($"removed {f.Name} (its mod is off, changed or checked again)");
            if (Directory.Exists(dest) && !Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest);
            var off = Path.Combine(game.DisabledModsDir, ModFixes.Folder);
            if (Directory.Exists(off) && !Directory.EnumerateFileSystemEntries(off).Any()) Directory.Delete(off);
            state.Checked = DateTime.Now;
            ModFixes.SaveState(state);
            ctx.KeepRecords(Through());

            // every check broke off (no Oodle, disk full…): nothing can be said of the mods
            var checkedNow = todo.Count - failed.Count;
            report.Ok = todo.Count == 0 || checkedNow > 0;
            var fixedNames = built.Select(b => b.Mod.Name).ToList();
            report.Summary = (todo.Count == 0 && carried > 0 ? L.N(carried, "{0} mod made for the last version reads the same in this one: nothing to fix.", "{0} mods made for the last version read the same in this one: nothing to fix.")
                : todo.Count == 0 ? L.T("No mod to check: the fixes are up to date.")
                : checkedNow == 0 ? L.F("Mod check failed, nothing written in the game: {0}", lastError)
                : fixedNames.Count == 0 ? L.N(checkedNow, "{0} mod checked: made for this version of the game, nothing to fix.", "{0} mods checked: made for this version of the game, nothing to fix.")
                : L.F("Fixed for this version of the game: {0}.", string.Join(", ", fixedNames))) +
                (report.Problems.Count > 0 ? " " + L.N(report.Problems.Count, "{0} thing to check in the report.", "{0} things to check in the report.") : "");
            report.Line("");
            report.Line(report.Summary);
        }
        catch (OperationCanceledException) { report.Summary = L.T("Cancelled: nothing written."); }
        catch (Exception ex)
        {
            report.Summary = L.F("Mod check failed, nothing written in the game: {0}", ex.Message);
            report.Line(report.Summary);
        }
        finally { try { TableMerge.DeleteDir(work); } catch { } GiveBackMemory(); }
        if (testOut == null) Save(report);
        return report;
    }

    /// <summary>
    /// The old fixes out and the new ones in, or the mods folder as it was: the old files are moved aside first, and
    /// moved back when anything fails (a file in use…).
    /// </summary>
    /// <param name="aside">a folder of the run (on the game's drive, outside Paks), deleted with it.</param>
    internal static void Swap(IEnumerable<string> old, IReadOnlyList<(string Temp, string Final)> incoming, string aside)
    {
        var moved = new List<(string From, string To)>();
        var placed = new List<string>();
        void Aside(string f)
        {
            if (!File.Exists(f)) return;
            var to = Path.Combine(aside, moved.Count + "-" + Path.GetFileName(f)); // copies on and off share a name
            File.Move(f, to);
            moved.Add((f, to));
        }
        Directory.CreateDirectory(aside);
        try
        {
            foreach (var f in old) Aside(f);
            foreach (var (temp, final) in incoming)
            {
                Aside(final);
                File.Move(temp, final);
                placed.Add(final);
            }
        }
        catch
        {
            foreach (var f in placed) try { File.Delete(f); } catch { }
            foreach (var (from, to) in moved) try { File.Move(to, from, overwrite: true); } catch { }
            throw;
        }
    }

    static void Save(TableMerge.Report r)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(ModFixes.ReportPath)!); File.WriteAllText(ModFixes.ReportPath, r.Text); } catch { }
    }

    // --- one mod ---

    /// <summary>What every mod of a run shares: the stock cars of this build, the stock materials (indexed when a mod needs them).</summary>
    sealed class Context(GameInstall game, string usmapPath, string retoc, string work, Dictionary<string, Dictionary<string, string>>? cars, CancellationToken ct)
    {
        public GameInstall Game => game;
        public string UsmapPath => usmapPath;
        public string Retoc => retoc;
        public CancellationToken Ct => ct;
        public Dictionary<string, Dictionary<string, string>>? Cars => cars;
        MaterialShaders? _shaders;
        Usmap? _mappings;
        readonly Dictionary<string, List<string>> _paths = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A mod's packages, its container's directory read once per run (every check looks at every other mod's).</summary>
        public List<string> Paths(PakMod m) => _paths.TryGetValue(m.Id, out var p) ? p : _paths[m.Id] = PackagePaths(m);
        /// <summary>This build's mappings as read from the file (the threads' copies gain game blueprints while they read).</summary>
        public Usmap Mappings => _mappings ??= LoadUsmap(usmapPath);
        /// <summary>Each checked mod's layout record, kept once its check is through (<see cref="ModLayouts"/>).</summary>
        public Dictionary<string, ModLayouts> Records { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string LayoutsDir { get; init; } = ModLayouts.DefaultDir;
        public string? OodleDll { get; init; }
        readonly Dictionary<string, ContainerImports.Header?> _headers = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>A mod's container header (what it holds and imports), read once per run.</summary>
        public ContainerImports.Header? Header(PakMod m)
        {
            lock (_headers)
                return _headers.TryGetValue(m.Id, out var h) ? h : _headers[m.Id] = ContainerImports.Read(m, OodleDll);
        }
        bool _changedKnown;
        HashSet<string>? _changed;
        /// <summary>What's laid out differently between this build and the older ones known (<see cref="QuickScan.Changed"/>).</summary>
        public HashSet<string>? Changed(List<(string Build, string File)> older)
        {
            if (!_changedKnown) { _changed = QuickScan.Changed(Mappings, older.Select(o => LoadUsmap(o.File))); _changedKnown = true; }
            return _changed;
        }

        /// <summary>The records of the mods checked through (their fix, if any, in place), the others' forgotten.</summary>
        public void KeepRecords(IEnumerable<(string Id, bool Through)> mods)
        {
            foreach (var (id, through) in mods)
                if (through && Records.TryGetValue(id, out var r)) r.Save(LayoutsDir, id);
                else ModLayouts.Forget(LayoutsDir, id);
        }
        public MaterialShaders Shaders(Action<string> say) => _shaders ??= MaterialShaders.Open(game, usmapPath, retoc, work, say, ct);
    }

    /// <returns>the folder with the built fix container, or null when there is nothing to fix (or it can't be).</returns>
    static string? ConvertMod(Context ctx, List<PakMod> mods, PakMod mod, List<(string Build, string File)> older,
        string dir, string stem, ModFixes.Entry entry, TableMerge.Report report, Action<string> say, Action<double> part)
    {
        var (game, usmapPath, retoc, ct) = (ctx.Game, ctx.UsmapPath, ctx.Retoc, ctx.Ct);
        var paths = ctx.Paths(mod);
        if (paths.Count == 0) { entry.Verdict = ModFixes.Verdict.Current; report.Line($"{mod.Name}: no packages"); return null; }

        // 1. unpack: the mod's packages, then the game's blueprints they derive from
        Mark($"{mod.Name}: start ({paths.Count} packages)");
        say(L.F("Reading {0}…", mod.Name));
        // the packages no update changed anything for: not even unpacked (QuickScan)
        QuickScan.Result? scan = null;
        if (Environment.GetEnvironmentVariable("ACRL_FULLCHECK") != "1")
            try { if (ctx.Changed(older) is { } changedNow) scan = QuickScan.Scan(game, mod, paths, changedNow, usmapPath, ctx.OodleDll, ct); }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) { report.Line($"{mod.Name}: no quick scan ({ex.Message}): every package read"); }
        var untouched = scan?.Untouched ?? [];
        Mark($"quick scan: {untouched.Count} of {paths.Count} need no reading, {scan?.InPart.Count} in part");
        if (untouched.Count > 0) report.Line($"{mod.Name}: {untouched.Count} of {paths.Count} package(s) are made of nothing the game's updates changed: not read");
        if (untouched.Count == paths.Count)
        {
            entry.Verdict = ModFixes.Verdict.Current;
            return null;
        }
        part(0.05);
        if (IoStoreToc.StopsRetoc(game, mod)) throw new InvalidOperationException(TableMerge.StopsRetocText(game, mod)); // retoc would stop on every package
        var stage = Stage(ctx, mods, mod, Path.Combine(dir, "stage"));
        Mark("stage");
        say(L.F("Reading {0}…", mod.Name)); // copying the game's files may have said something else
        var legacy = Path.Combine(dir, "legacy");
        var all = paths;
        // the last check's record: when the layouts it read the mod with are the same now, only what it marked to read
        // again is unpacked and read (ModLayouts)
        var rec = ModLayouts.Load(ctx.LayoutsDir, mod.Id);
        if (rec != null && (rec.CheckVersion != ModFixes.CheckVersion || rec.Fingerprint != entry.Fingerprint || rec.Packages.Count != all.Count)) rec = null;
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // the packages that read as at the last check, with their layout set there
        var carried = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? surelyTooLarge = null;
        if (rec != null)
        {
            // the game blueprints it was read with, as they are now (unpacked beside it: what the reading takes anyway)
            if (rec.Parents.Count > 0) Extract(retoc, stage, legacy, rec.Parents.Keys.Select(Path.GetFileName).OfType<string>(), ct);
            parents.UnionWith(rec.Parents.Keys);
            var parentsSame = rec.Parents.All(kv => ModLayouts.FileHash(Path.Combine(legacy, kv.Key)) == kv.Value);
            var same = rec.Same(ctx.Mappings, parentsSame);
            surelyTooLarge = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < all.Count; i++)
                if (rec.Packages[i] == ModLayouts.TooLarge) surelyTooLarge.Add(all[i]);
                else if (same[i]) carried[all[i]] = rec.Packages[i];
            paths = all.Where(p => !carried.ContainsKey(p)).ToList();
            report.Line($"{mod.Name}: {carried.Count} package(s) laid out as at the last check (build {rec.Build}): not read again" +
                (parentsSame ? "" : "; game blueprints it's made of changed"));
            Mark($"record: {carried.Count} carried, {paths.Count} to read, blueprints {(parentsSame ? "same" : "changed")}");
        }
        surelyTooLarge ??= SurelyTooLarge(mod);
        if (untouched.Count > 0) paths = paths.Where(p => !untouched.Contains(p)).ToList();
        var toRead = paths.Where(p => !surelyTooLarge.Contains(p)).ToList();
        var notUnpacked = Extract(retoc, stage, legacy, toRead.Select(Path.GetFileName).OfType<string>(), ct,
            alone: toRead.Where(IsLevel).Select(Path.GetFileName).OfType<string>());
        Mark("extract");
        // nothing unpacked of what had to be read can't be called "made for this build", whatever was carried over or
        // untouched: a failed check, tried again next time
        if (toRead.Count > 0 && !toRead.Any(p => File.Exists(Path.Combine(legacy, p))))
            throw new InvalidOperationException(L.F("retoc unpacked none of its {0} package(s)", toRead.Count));
        if (notUnpacked.Count > 0)
            report.Problem(L.F("{0}: {1} package(s) could not be unpacked, so they were not checked ({2}).", mod.Name, notUnpacked.Count,
                string.Join(", ", notUnpacked.Take(4)) + (notUnpacked.Count > 4 ? ", …" : "")));
        part(0.1);
        parents.UnionWith(AddParents(retoc, stage, legacy, paths, ct, carried.Count + untouched.Count > 0 ? all : null));
        Mark("parents");
        part(0.15);
        ct.ThrowIfCancellationRequested();
        // a package this large is read property by property in tens of GB and a minute (a stage's 285 MB baked data:
        // 29 GB): left as it is, like one that can't be read
        var tooLarge = all.Where(p => surelyTooLarge.Contains(p) || PackageBytes(Path.Combine(legacy, p)) > MaxCheckedPackage).ToList();
        if (tooLarge.Count > 0)
        {
            report.Line($"{mod.Name}: {tooLarge.Count} package(s) too large to check (over {MaxCheckedPackage >> 20} MB), left as they are ({string.Join(", ", tooLarge.Take(4).Select(Path.GetFileNameWithoutExtension))}{(tooLarge.Count > 4 ? ", …" : "")})");
            paths = paths.Except(tooLarge, StringComparer.OrdinalIgnoreCase).ToList();
        }

        // 2. which build it was made for
        say(L.F("Reading {0}…", mod.Name));
        // each package read once with the current layout: whether it reads exactly, and its material instance if any
        var fails = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var instances = new List<(string Rel, string Key, byte[] Extras)>();
        var classes = new HashSet<string>(StringComparer.Ordinal);
        if (carried.Count > 0) classes.UnionWith(rec!.Classes);
        // for the record: what each package that reads exactly is laid out with (the others: read again next time)
        var layouts = new Dictionary<string, (HashSet<string> Natives, HashSet<string> Enums, bool Blueprints)>(StringComparer.OrdinalIgnoreCase);
        // a package read in part that no older layout reads can't be brought up from one: nothing to do, and no need to
        // prove it reads with this one (writing a stage's splines back took most of a minute each, 2026-12-15)
        var maybeOlder = new System.Collections.Concurrent.ConcurrentDictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var olderFirst = scan != null ? older : [];
        // the bar by what each package costs to read: a stage's few largest maps are nearly all of the time, and counted as
        // one package each they left it standing still for two minutes (Ouninpohja, 2026-12-26)
        double Weight(string rel) => 1 + Cost(Path.Combine(legacy, rel));
        double weight = paths.Sum(Weight) + olderFirst.Count * paths.Where(p => scan!.InPart.Contains(p)).Sum(Weight), read = 0;
        var bar = new object();
        void Done(string rel) { var w = Weight(rel); lock (bar) part(0.15 + 0.6 * (read += w) / weight); }
        foreach (var (_, f) in olderFirst)
            ForEachPackage(paths.Where(p => scan!.InPart.Contains(p)), () => LoadUsmap(f), ct, (rel, u) =>
            {
                if (File.Exists(Path.Combine(legacy, rel)) && Reads(Path.Combine(legacy, rel), u, scan!.Changed)) maybeOlder[rel] = true;
                Done(rel);
            }, legacy);
        Mark($"older layouts first: {maybeOlder.Count} may be older");
        ForEachPackage(paths, () => LoadUsmap(usmapPath), ct, (rel, current) =>
        {
            var f = Path.Combine(legacy, rel);
            if (!File.Exists(f) || scan?.InPart.Contains(rel) == true && !maybeOlder.ContainsKey(rel)) { Done(rel); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var (exact, mi, types) = Probe(f, current, scan?.InPart.Contains(rel) == true ? scan.Changed : null);
            if (Timing) lock (Slow) Slow.Add((sw.Elapsed.TotalSeconds, rel, PackageBytes(f)));
            var (n, e) = (new HashSet<string>(StringComparer.Ordinal), new HashSet<string>(StringComparer.Ordinal));
            var bp = false;
            var known = exact && mi == null && types.Count > 0 && ModLayouts.AddNatives(current, types, n, e, out bp);
            lock (fails)
            {
                if (!exact) fails.Add(rel);
                classes.UnionWith(types);
                if (mi is { } x) instances.Add((rel, x.Key, x.Extras));
                if (known) layouts[rel] = (n, e, bp);
            }
            Done(rel);
        }, legacy);
        // a quick scan leaves classes unread: no whole record for the next game update, which scans again
        if (scan == null) KeepLayouts(ctx, mod, entry, all, carried, layouts, tooLarge, parents, classes, rec, legacy);
        Mark($"probe ({fails.Count} fail, {instances.Count} instances)");
        if (Timing)
        {
            Console.Error.WriteLine($"  probe sum {Slow.Sum(s => s.S):F1}s over {Slow.Count}; GC {_gcCount}x {_gcSecs:F1}s; workers {Workers}");
            foreach (var g in Slow.GroupBy(s => Path.GetExtension(s.Rel) + " " + (s.Rel.Contains("/_Generated_/") ? "WPcell" : s.Rel.Contains("/MI_") || Path.GetFileName(s.Rel).StartsWith("MI_") ? "MI" : "other")))
                Console.Error.WriteLine($"  {g.Key}: {g.Count()} pkgs, {g.Sum(s => s.S):F1}s, {g.Sum(s => s.B) >> 20} MB");
            foreach (var s in Slow.OrderByDescending(s => s.S).Take(15)) Console.Error.WriteLine($"  {s.S,6:F2}s {s.B >> 10,8} KB {s.Rel}");
            Slow.Clear();
        }
        var shaderFix = StaleShaders(ctx, mod, paths, instances, report, say);
        Mark("shaders");
        if (fails.Count == 0 && shaderFix.Count == 0)
        {
            entry.Verdict = ModFixes.Verdict.Current;
            // what the next game update compares (none when it has its own shaders: those follow every build)
            if (instances.Count == 0 && tooLarge.Count == 0 && scan == null && classes.Count > 0 && UsmapLayouts.Hash(ctx.Mappings, classes) is { } h)
            {
                entry.Classes = classes.Order(StringComparer.Ordinal).ToList();
                entry.Layout = h;
            }
            report.Line($"{mod.Name}: made for this build ({all.Count} packages)");
            return null;
        }
        (string Build, string File, int Reads)? madeFor = null;
        foreach (var (b, f) in fails.Count > 0 ? older : [])
        {
            ct.ThrowIfCancellationRequested();
            var n = 0;
            ForEachPackage(fails, () => LoadUsmap(f), ct, (rel, u) =>
            {
                if (ReadsExactly(Path.Combine(legacy, rel), u, scan?.InPart.Contains(rel) == true ? scan.Changed : null)) Interlocked.Increment(ref n);
            }, legacy);
            if (n > 0 && (madeFor == null || n > madeFor.Value.Reads)) madeFor = (b, f, n);
            if (n == fails.Count) break;
        }
        part(0.8);
        Mark("older layouts");
        if (madeFor == null && shaderFix.Count == 0)
        {
            entry.Verdict = ModFixes.Verdict.Current;
            report.Line($"{mod.Name}: {fails.Count} of {paths.Count} packages can't be read with any layout the launcher knows; none reads with an older build's: left as it is");
            return null;
        }
        if (madeFor is { } mf)
        {
            entry.MadeFor = mf.Build;
            report.Line($"{mod.Name}: made for build {mf.Build} ({mf.Reads} of its packages only read with that build's layout)");
            if (mf.Reads < fails.Count)
                report.Problem(L.F("{0}: {1} package(s) read with neither this game's layout nor build {2}'s: left as they are ({3}).", mod.Name,
                    fails.Count - mf.Reads, mf.Build, string.Join(", ", fails.Take(4).Select(Path.GetFileNameWithoutExtension)) + (fails.Count > 4 ? ", …" : "")));
        }
        else report.Line($"{mod.Name}: reads with this build's layout; its materials' shaders are another build's");
        var oldCars = madeFor is { } m2 ? StockCars.Load(m2.Build) : null;
        if (madeFor != null && (oldCars == null || ctx.Cars == null))
            report.Line($"  no record of build {(oldCars == null ? madeFor.Value.Build : "this")}'s stock cars: a mod car keeps the settings it has (the update's retuning of the stock cars isn't carried over)");

        // 3. rewrite with the current layout
        say(L.F("Fixing {0}…", mod.Name));
        var oldU = madeFor != null ? new Usmap(madeFor.Value.File) : null;
        var pristine = madeFor != null ? new Usmap(madeFor.Value.File) : null;
        var newU = new Usmap(usmapPath);
        var conv = Path.Combine(dir, "conv");
        var changed = new List<string>();
        var carSources = new List<string>();
        int k = 0;
        foreach (var rel in paths)
        {
            ct.ThrowIfCancellationRequested();
            part(0.8 + 0.1 * k++ / paths.Count);
            var f = Path.Combine(legacy, rel);
            if (!File.Exists(f)) continue;
            var relayout = oldU != null && fails.Contains(rel);
            if (!relayout && !shaderFix.ContainsKey(rel)) continue; // reads with this build's layout, nothing to change
            Tidy();
            UAsset a;
            try { a = new UAsset(f, Engine, relayout ? oldU : newU); } catch { continue; }
            if (!Exact(a, f)) continue; // not this build's layout either: kept as the mod ships it
            var notes = new List<string>();
            var stop = new List<string>();
            var rawBefore = a.Exports.Count(e => e is RawExport);
            if (relayout)
            {
                // the car settings as the mod shipped them, before the layout changes
                var carsOld = a.Exports.OfType<NormalExport>().Where(e => e.GetExportClassType().ToString() == StockCars.CarClass)
                    .Select(e => (e, StockCars.Flatten(e.Data))).ToList();
                // blueprint layouts UAssetAPI pulled from the game's packages while reading: the current layout needs them too
                foreach (var key in a.Mappings.Schemas.Keys.Where(s => !pristine!.Schemas.ContainsKey(s) && !newU.Schemas.ContainsKey(s)).ToList())
                    newU.Schemas[key] = a.Mappings.Schemas[key];
                a.Mappings = newU;
                foreach (var e in a.Exports.OfType<NormalExport>())
                    Fix(a, e.Data, e.GetExportClassType().ToString(), e.ObjectName.ToString(), notes, stop, e.Data, null);
                if (stop.Count > 0)
                {
                    foreach (var s in stop) report.Problem(L.F("{0}: {1}", mod.Name, s));
                    return Fail(mod, entry, report, L.F("{0}: a setting changed type in the update; the mod is left as it is.", mod.Name));
                }
                foreach (var (e, was) in carsOld)
                    if (oldCars != null && ctx.Cars != null && CarFollowsStock(a, e, was, oldCars, ctx.Cars, notes, report) is { } src) carSources.Add(src);
            }
            if (shaderFix.TryGetValue(rel, out var sh) && MaterialShaders.Instance(a) is { } mi)
            {
                mi.Extras = sh.Extras;
                notes.Add($"shaders: the current build's, from the stock {Path.GetFileNameWithoutExtension(sh.From)} (same parent material, switches and overrides)");
            }
            byte[] head, data;
            try { using var typed = EmptyLists.Typed(a); a.Write(out var h, out var d); head = h.ToArray(); data = d.ToArray(); }
            catch (Exception ex) { return Fail(mod, entry, report, L.F("{0}: {1} can't be written with this game's layout ({2}); the mod is left as it is.", mod.Name, Path.GetFileNameWithoutExtension(rel), ex.Message)); }
            if (notes.Count == 0 && head.AsSpan().SequenceEqual(File.ReadAllBytes(f)) && data.AsSpan().SequenceEqual(File.ReadAllBytes(Path.ChangeExtension(f, ".uexp"))))
                continue; // same either way
            var o = Path.Combine(conv, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(o)!);
            File.WriteAllBytes(o, head);
            File.WriteAllBytes(Path.ChangeExtension(o, ".uexp"), data);
            foreach (var ext in new[] { ".ubulk", ".uptnl" })
                if (File.Exists(Path.ChangeExtension(f, ext))) File.Copy(Path.ChangeExtension(f, ext), Path.ChangeExtension(o, ext), true);
            // the check: reads exactly with the current layout (and the game blueprints it pulled), nothing more unreadable, the same values
            var b = new UAsset(o, Engine, newU);
            if (!Exact(b, o) || b.Exports.Count(e => e is RawExport) > rawBefore || Values(a) != Values(b))
                return Fail(mod, entry, report, L.F("{0}: {1} doesn't read back right once rewritten; the mod is left as it is.", mod.Name, Path.GetFileNameWithoutExtension(rel)));
            changed.Add(rel);
            report.Line($"  {Path.GetFileNameWithoutExtension(rel)}: rewritten with the current layout" + (notes.Count == 0 ? " (values unchanged, laid out the new way)" : ""));
            foreach (var n in notes) report.Line("    " + n);
        }
        if (changed.Count == 0) { entry.Verdict = ModFixes.Verdict.Current; report.Line($"{mod.Name}: nothing to rewrite"); return null; }

        // 4. pack, verify, read back
        Mark($"rewrite ({changed.Count} changed)");
        say(L.F("Packing the fix for {0}…", mod.Name));
        var outDir = Path.Combine(dir, "built");
        Directory.CreateDirectory(outDir);
        var utoc = Path.Combine(outDir, stem + ".utoc");
        TableMerge.Run(retoc, ct, "to-zen", conv, utoc, "--version", UeVersion);
        TableMerge.Run(retoc, ct, "verify", utoc);
        Mark("to-zen + verify");
        part(0.9);
        TableMerge.DeleteDir(stage); // read to its end; where the game's files are copies, the check takes them over
        var check = Path.Combine(dir, "check");
        Directory.CreateDirectory(check);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && IsContainer(f)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)), ct);
        foreach (var f in Directory.EnumerateFiles(outDir).Where(IsContainer)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)), ct);
        var back = Path.Combine(dir, "back");
        if (Extract(retoc, check, back, changed.Select(Path.GetFileName).OfType<string>(), ct).Count > 0)
            return Fail(mod, entry, report, L.F("{0}: the fix container doesn't read back the same; the mod is left as it is.", mod.Name));
        foreach (var rel in changed)
            if (!TableMerge.SameFile(Path.Combine(back, Path.ChangeExtension(rel, ".uexp")), Path.Combine(conv, Path.ChangeExtension(rel, ".uexp"))))
                return Fail(mod, entry, report, L.F("{0}: the fix container doesn't read back the same; the mod is left as it is.", mod.Name));
        TableMerge.DeleteDir(check);
        Mark("read back");

        entry.Verdict = ModFixes.Verdict.Fixed;
        entry.Fix = stem;
        entry.Packages = changed;
        report.Line($"{mod.Name}: {changed.Count} package(s) rewritten for this build in {stem}");
        if (carSources.Count > 0)
            report.Problem(L.F("{0} was made for build {1}: it is fixed to load, and its car settings follow the update's changes to {2}, the stock car it was made from; the settings the mod has its own values for are kept (the report lists them). Drive it and check it behaves.",
                mod.Name, entry.MadeFor ?? "?", string.Join(", ", carSources.Distinct())));
        else if (entry.MadeFor != null)
            report.Problem(L.F("{0} was made for build {1}: it is fixed to load, but settings the update added have the game's default values (the mod has none for them). Drive it and check it behaves.", mod.Name, entry.MadeFor));
        return outDir;
    }

    /// <summary>The record of what the mod's packages were read with (<see cref="ModLayouts"/>), kept once the check is through.</summary>
    static void KeepLayouts(Context ctx, PakMod mod, ModFixes.Entry entry, List<string> all, Dictionary<string, int> carried,
        Dictionary<string, (HashSet<string> Natives, HashSet<string> Enums, bool Blueprints)> layouts, List<string> tooLarge,
        HashSet<string> parents, HashSet<string> classes, ModLayouts? rec, string legacy)
    {
        var hashes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parents)
            if (ModLayouts.FileHash(Path.Combine(legacy, p)) is { } h) hashes[p] = h;
            else return; // can't be told next time: no record, everything read
        var b = new ModLayouts.Builder(ctx.Mappings);
        var big = tooLarge.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var packages = all.Select(p =>
            big.Contains(p) ? ModLayouts.TooLarge
            : carried.TryGetValue(p, out var k) ? b.Add(rec!.Sets[k].Natives, rec.Sets[k].Enums, rec.Sets[k].Blueprints)
            : layouts.TryGetValue(p, out var l) ? b.Add(l.Natives, l.Enums, l.Blueprints)
            : ModLayouts.Reread).ToList();
        ctx.Records[mod.Id] = new ModLayouts
        {
            CheckVersion = ModFixes.CheckVersion, Build = ctx.Game.BuildId ?? "", Fingerprint = entry.Fingerprint,
            Sets = b.Sets, Packages = packages, Parents = hashes, Classes = classes.Order(StringComparer.Ordinal).ToList(),
        };
        Mark($"record kept: {b.Sets.Count} layout sets, {packages.Count(k => k == ModLayouts.Reread)} to read again");
    }

    /// <summary>
    /// The mod's material instances whose shader map isn't this build's (<see cref="MaterialShaders"/>), with the one
    /// to give them. Instances no stock one is set up like, or whose stock ones differ, are left (in the report).
    /// </summary>
    /// <param name="mine">the mod's material instances with switches of their own (read with the current layout).</param>
    static Dictionary<string, (byte[] Extras, string From)> StaleShaders(Context ctx, PakMod mod, List<string> paths, List<(string Rel, string Key, byte[] Extras)> mine,
        TableMerge.Report report, Action<string> say)
    {
        var order = paths.Select((p, i) => (p, i)).ToDictionary(x => x.p, x => x.i, StringComparer.OrdinalIgnoreCase);
        mine = mine.OrderBy(m => order.GetValueOrDefault(m.Rel)).ToList(); // read in parallel: back in the mod's order for the report
        var fix = new Dictionary<string, (byte[], string)>(StringComparer.OrdinalIgnoreCase);
        if (mine.Count == 0) return fix;
        var shaders = ctx.Shaders(say);
        shaders.Prefetch(mine.Select(m => m.Key), ctx.Ct);
        int same = 0;
        var none = new List<string>();
        var differ = new List<string>();
        foreach (var (rel, key, extras) in mine)
        {
            var (how, x, from) = shaders.For(key);
            var name = Path.GetFileNameWithoutExtension(rel);
            if (how == MaterialShaders.Found.NoStock) none.Add(name);
            else if (how == MaterialShaders.Found.StockDiffer) differ.Add(name);
            else if (x!.AsSpan().SequenceEqual(extras)) same++;
            else fix[rel] = (x!, from!);
        }
        report.Line($"{mod.Name}: {mine.Count} material instance(s) with their own shaders: {same} have this build's, {fix.Count} get this build's from a stock one set up the same way" +
            (none.Count + differ.Count > 0 ? $", {none.Count + differ.Count} left as they are" : ""));
        static string List(List<string> l) => string.Join(", ", l.Take(6)) + (l.Count > 6 ? ", …" : "");
        if (none.Count > 0) report.Line($"  no stock material instance is set up like {List(none)}: can't tell whether their shaders are this build's");
        if (differ.Count > 0) report.Line($"  the stock material instances set up like {List(differ)} don't all have the same shaders: left");
        return fix;
    }

    /// <summary>A mod car's settings follow the update's changes to the stock car it was made from (<see cref="CarUpdate"/>).</summary>
    /// <returns>the stock car's name, or null when it can't be told.</returns>
    static string? CarFollowsStock(UAsset a, NormalExport e, Dictionary<string, string> was, Dictionary<string, Dictionary<string, string>> oldCars,
        Dictionary<string, Dictionary<string, string>> newCars, List<string> notes, TableMerge.Report report)
    {
        var src = CarUpdate.FindSource(was, oldCars);
        var name = e.ObjectName.ToString();
        static string Short(string pkg) => pkg[(pkg.LastIndexOf('/') + 1)..];
        if (src == null || !CarUpdate.Clear(src))
        {
            report.Line($"  {name}: no stock car it was clearly made from" + (src == null ? "" : $" (closest {Short(src.Car)} {src.Score:P0}, then {(src.Next == null ? "none" : Short(src.Next))} {src.NextScore:P0})") +
                ": its settings stay as the mod has them");
            return null;
        }
        if (!newCars.TryGetValue(src.Car, out var now))
        {
            report.Line($"  {name}: made from {Short(src.Car)} ({src.Score:P0} of its settings the same), which this build no longer has: settings stay as the mod has them");
            return null;
        }
        var kept = new List<string>();
        var n = CarUpdate.Apply(a, e, was, oldCars[src.Car], now, notes, kept);
        notes.Insert(0, $"{name}: made from the stock {Short(src.Car)} ({src.Score:P0} of its settings the same; next {(src.Next == null ? "none" : Short(src.Next))} {src.NextScore:P0}): {n} setting(s) follow its update");
        foreach (var kp in kept) notes.Add("kept: " + kp);
        return Short(src.Car);
    }

    static string? Fail(PakMod mod, ModFixes.Entry entry, TableMerge.Report report, string why)
    {
        entry.Verdict = ModFixes.Verdict.CantFix;
        entry.Fix = null;
        report.Problem(why);
        return null;
    }

    /// <summary>The mod's packages as "acr/Content/…/X.uasset".</summary>
    static List<string> PackagePaths(PakMod mod) =>
        IoStoreToc.PathsOf(mod.Set).Select(Relative).Where(IsPackage).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    static string Relative(string p)
    {
        p = p.Replace('\\', '/');
        while (p.StartsWith("../")) p = p[3..];
        return p.TrimStart('/');
    }

    /// <summary>A level map: a .umap that isn't one of a world partition's generated cells.</summary>
    static bool IsLevel(string p) => p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && !p.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase);

    static bool IsPackage(string p) => p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The mod's packages that are clearly over <see cref="MaxCheckedPackage"/> by the container's own sizes: not even
    /// unpacked (a stage's baked data and main map took most of the unpacking, 2026-12-08). Clearly: the zen size
    /// isn't quite the unpacked one, so those near the limit are unpacked and measured.
    /// </summary>
    static HashSet<string> SurelyTooLarge(PakMod mod)
    {
        var big = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var utoc = mod.Set.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return big;
        var toc = IoStoreToc.Read(utoc);
        if (toc.Sizes == null) return big;
        for (var i = 0; i < toc.Files.Count; i++)
            if (toc.Sizes[i] > MaxCheckedPackage + MaxCheckedPackage / 4 && Relative(toc.MountPoint + toc.Files[i]) is var p && IsPackage(p)) big.Add(p);
        return big;
    }

    static bool IsContainer(string f) => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What a mod is unpacked from: the game's containers, the switched-on mods that ship none of its packages, and
    /// the mod (references then resolve, and the copy unpacked is this mod's). The launcher's fixes stay out. Of the
    /// other mods only those it imports from, when its container header tells (<see cref="ContainerImports"/>): every
    /// retoc run reads every container it's given.
    /// </summary>
    static string Stage(Context ctx, List<PakMod> mods, PakMod mod, string stage)
    {
        var game = ctx.Game;
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && IsContainer(f)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)), ctx.Ct);
        var mine = ctx.Paths(mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var others = mods.Where(m => m.Readable && !ModFixes.IsFix(m) && m != mod && !IoStoreToc.StopsRetoc(game, m))
            .Where(m => !ctx.Paths(m).Any(mine.Contains)).ToList();
        var needed = ContainerImports.Needed(mod, others, ctx.Header);
        Mark($"  staged with {(needed == null ? "every mod" : needed.Count + " of " + others.Count + " other mods")}");
        foreach (var m in others)
        {
            if (needed != null && !needed.Contains(m)) continue;
            var files = m.Files.Where(IsContainer).ToList();
            if (files.Any(f => File.Exists(Path.Combine(stage, Path.GetFileName(f))))) continue; // same file name as one staged
            foreach (var f in files) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)), ctx.Ct);
        }
        foreach (var f in mod.Files.Where(IsContainer)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)), ctx.Ct);
        return stage;
    }

    /// <summary>retoc to-legacy of the named packages (file names: the same name elsewhere comes out too, harmless).</summary>
    /// <returns>the names retoc couldn't unpack (it stops on some packages, in stage mods for one): left out. When it's the
    /// PC that stops it (no Oodle, disk full…), that's thrown at once: halving would run it 2N times for nothing.</returns>
    /// <param name="alone">names unpacked in a run of their own each: a stage's level maps, which retoc stops on (it
    /// panics without saying which package): in a batch, finding one took up to 8 more runs, each unpacking the stage's
    /// largest maps again (40 s for one level, 2026-12-21).</param>
    internal static List<string> Extract(string retoc, string input, string outDir, IEnumerable<string> fileNames, CancellationToken ct = default,
        IEnumerable<string>? alone = null)
    {
        var single = (alone ?? []).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = fileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var names = all.Where(n => !single.Contains(n)).ToList();
        var failed = new List<string>();
        void Batch(List<string> batch)
        {
            ct.ThrowIfCancellationRequested();
            var args = new List<string> { "to-legacy", input, outDir, "--no-shaders", "--version", UeVersion };
            foreach (var n in batch) { args.Add("--filter"); args.Add(n); }
            try { TableMerge.Run(retoc, ct, [.. args]); Mark($"  retoc to-legacy x{batch.Count}"); }
            catch (InvalidOperationException e) when (e is not TableMerge.RetocUnavailableException)
            {
                // a package stopped the run: halves until it's found, the others unpacked
                if (batch.Count == 1) { lock (failed) failed.Add(batch[0]); return; }
                Batch(batch[..(batch.Count / 2)]);
                Batch(batch[(batch.Count / 2)..]);
            }
        }
        // a few hundred per run: Windows command lines stop at 32 767 characters. retoc uses several cores, but not all of
        // them: three runs side by side took a stage's 1200 packages from 4.6 s to 3.0 s (2026-12-21)
        var batches = all.Where(single.Contains).Select(n => new List<string> { n })
            .Concat(Enumerable.Range(0, (names.Count + 299) / 300).Select(i => names.Skip(i * 300).Take(300).ToList())).ToList();
        try
        {
            Parallel.ForEach(batches, new ParallelOptions { MaxDegreeOfParallelism = 3, CancellationToken = ct }, Batch);
        }
        catch (AggregateException ae) when (ae.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ae.InnerExceptions[0]).Throw();
        }
        return failed.Order(StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>The game's blueprints the mod's packages derive from (and theirs), unpacked beside them.</summary>
    /// <param name="modAll">all the mod's packages, when only some (<paramref name="paths"/>) are read: the others
    /// they import are unpacked too (a full check has them all beside each other; a prop map read alone had 3 to 9
    /// exports unreadable, 2026-12-08).</param>
    /// <returns>the game's blueprints unpacked.</returns>
    static HashSet<string> AddParents(string retoc, string stage, string legacy, List<string> paths, CancellationToken ct, List<string>? modAll = null)
    {
        var mine = (modAll ?? paths).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var partial = modAll != null;
        var look = paths.ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var seenOwn = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int round = 0; round < 6 && look.Count > 0; round++)
        {
            ct.ThrowIfCancellationRequested();
            var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // headers only, on several threads (a stage's thousands of packages: 13 s one at a time, 2026-12-08)
            Parallel.ForEach(look, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, rel =>
            {
                var f = Path.Combine(legacy, rel);
                if (!File.Exists(f)) return;
                Tidy();
                UAsset a;
                try { a = new UAsset(f, Engine, null, CustomSerializationFlags.SkipParsingExports); } catch { return; }
                foreach (var im in a.Imports)
                {
                    if (!im.OuterIndex.IsImport()) continue;
                    var pkg = im.OuterIndex.ToImport(a).ObjectName.ToString();
                    if (!pkg.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                    var p = "acr/Content/" + pkg["/Game/".Length..];
                    // the mod's own (a .umap is the mod's only: the game's maps aren't imported)
                    var own = mine.Contains(p + ".uasset") ? p + ".uasset" : mine.Contains(p + ".umap") ? p + ".umap" : null;
                    if (own != null)
                    {
                        // meshes, textures and materials say nothing about how a package reads: not unpacked for it
                        // (a stage's material instances: 1700 textures, 25 s)
                        var cls = im.ClassName.ToString();
                        if (cls.StartsWith("Texture", StringComparison.Ordinal) || cls.StartsWith("StaticMesh", StringComparison.Ordinal) || cls.StartsWith("SkeletalMesh", StringComparison.Ordinal)
                            || cls.StartsWith("Material", StringComparison.Ordinal) || cls.StartsWith("PhysicalMaterial", StringComparison.Ordinal)) continue;
                        if (partial && !File.Exists(Path.Combine(legacy, own))) lock (want) if (seenOwn.Add(own)) want.Add(own);
                        continue;
                    }
                    if (!im.ClassName.ToString().EndsWith("BlueprintGeneratedClass", StringComparison.Ordinal)) continue;
                    p += ".uasset";
                    if (File.Exists(Path.Combine(legacy, p))) continue;
                    lock (want) if (seen.Add(p)) want.Add(p);
                }
            });
            if (want.Count == 0) break;
            Extract(retoc, stage, legacy, want.Select(Path.GetFileName).OfType<string>(), ct);
            look = want.ToList();
        }
        return seen;
    }

    // --- reading and rewriting ---

    /// <summary>
    /// Reading a package leaves garbage far beyond its size (a world partition cell of a few KB: up to 6 GB). On a PC
    /// with RAM to spare .NET doesn't collect it (a stage mod: 45 GB on 128 GB), and the launcher kept it after; on a
    /// smaller PC a large package can run out of memory. So: a collection before a package read once 2 GB has been
    /// allocated since the last one. Aggressive: a plain collection frees the memory but keeps it all committed.
    /// </summary>
    static long _allocAtGc;
    /// <remarks>Under the memory cap (<see cref="MemoryCap"/>) .NET collects by itself before reaching it: no collection is
    /// forced then (they stopped every thread: 80 of them, 47 s of a 38-mod check, 2026-12-21).</remarks>
    static void Tidy()
    {
        if (MemoryCap.Active) return;
        if (GC.GetTotalAllocatedBytes() - Interlocked.Read(ref _allocAtGc) < (2L << 30) * Workers) return;
        GiveBackMemory();
    }

    /// <summary>Over this (.uasset + .uexp) a package isn't checked: see ConvertMod.</summary>
    const long MaxCheckedPackage = 128L << 20;
    static long PackageBytes(string file)
    {
        try
        {
            if (!File.Exists(file)) return 0;
            var x = Path.ChangeExtension(file, ".uexp");
            return new FileInfo(file).Length + (File.Exists(x) ? new FileInfo(x).Length : 0);
        }
        catch { return 0; }
    }

    /// <summary>Collects now and gives the memory back to Windows (large objects compacted). Also after a run.</summary>
    internal static void GiveBackMemory()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        if (Timing) { Interlocked.Increment(ref _gcCount); lock (Slow) _gcSecs += sw.Elapsed.TotalSeconds; }
        Interlocked.Exchange(ref _allocAtGc, GC.GetTotalAllocatedBytes());
    }

    /// <summary>
    /// The packages of a mod, read on several threads (a stage mod has thousands: one at a time, reading them was most
    /// of a check). Each thread has its own copy of the mappings, since reading adds the game's blueprint layouts to
    /// them. As many threads as the memory cap allows (<see cref="MemoryCap.Workers"/>). Reading allocates so much that it only scales with the server GC (the apps
    /// use it): a stage mod's read went from 98 s to 47 s with it, and wasn't faster without it (2026-12-03).
    /// </summary>
    static void ForEachPackage(IEnumerable<string> paths, Func<Usmap> mappings, CancellationToken ct, Action<string, Usmap> body, string? root = null)
    {
        using var local = new ThreadLocal<Usmap>(mappings);
        // the slowest first: a stage's world partition maps take up to a minute each (2026-12-08, Tossa: 12 of 7775
        // packages were 188 s of 272 s). Started last, they ran alone at the end: 200 s of reading went to 60 s.
        // One at a time from the front (no chunks), so the order holds.
        var order = root == null ? paths.ToList() : paths.OrderByDescending(p => Cost(Path.Combine(root, p))).ToList();
        // (more threads for the small packages gave nothing: a stage's 1178 material instances took as long on 8 as on 2,
        // their reading is allocation-bound, 2026-12-21)
        try
        {
            Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(order, System.Collections.Concurrent.EnumerablePartitionerOptions.NoBuffering),
                new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, rel => body(rel, local.Value!));
        }
        catch (AggregateException ae) when (ae.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ae.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>How long a package roughly takes to read: maps (many actors each) far more than their size says.</summary>
    static long Cost(string file) =>
        PackageBytes(file) * (file.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) ? 100 : 1);

    /// <summary>Mappings read one thread at a time: UAssetAPI opens the file for itself alone.</summary>
    static Usmap LoadUsmap(string path)
    {
        lock (UsmapFile) return new Usmap(path);
    }
    static readonly object UsmapFile = new();

    static int Workers => MemoryCap.Workers;

    /// <summary>Whether a package reads exactly with the layout, and its material instance with switches of its own, if any.</summary>
    static (bool Exact, (string Key, byte[] Extras)? Instance, List<string> Classes) Probe(string file, Usmap usmap, HashSet<string>? only)
    {
        Tidy();
        UAsset a;
        List<Export> left;
        try { (a, left) = Open(file, usmap, only); }
        catch (OutOfMemoryException) { throw; }
        catch (Exception ex) { if (Timing) Console.Error.WriteLine($"  probe read {Path.GetFileName(file)}: {ex.GetType().Name} {ex.Message}"); return (false, null, []); }
        (string, byte[])? mi = null;
        try { if (MaterialShaders.Instance(a) is { } e) mi = (MaterialShaders.Key(a, e), e.Extras); } catch { }
        var classes = new List<string>();
        foreach (var e in a.Exports) try { classes.Add(e.GetExportClassType().ToString()); } catch { }
        var raw = a.Exports.Count(e => e is RawExport) - left.Count;
        var exact = raw == 0 && Exact(a, file);
        if (Timing && !exact) Console.Error.WriteLine($"  probe {Path.GetFileName(file)}: {raw} raw exports, exact {exact}");
        return (exact, mi, classes);
    }

    /// <summary>A package read whole, or only its objects of the classes in <paramref name="only"/> (<see cref="QuickScan"/>):
    /// the others stay as bytes, and are written back as such. A map's few changed objects in a second, not its
    /// hundreds in a minute.</summary>
    /// <returns>the objects left as bytes on purpose.</returns>
    static (UAsset Asset, List<Export> Left) Open(string file, Usmap usmap, HashSet<string>? only)
    {
        if (only == null) return (new UAsset(file, Engine, usmap), []);
        var a = new UAsset(file, Engine, usmap, CustomSerializationFlags.SkipParsingExports);
        var left = new List<Export>();
        using var reader = a.PathToReader(file);
        for (var i = 0; i < a.Exports.Count; i++)
            if (only.Contains(a.Exports[i].GetExportClassType().ToString())) a.ParseExport(reader, i);
            else left.Add(a.Exports[i]);
        return (a, left);
    }

    /// <summary>Whether a package reads at all with a layout (it may still not be its own).</summary>
    static bool Reads(string file, Usmap usmap, HashSet<string> only)
    {
        Tidy();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            // one object that doesn't read settles it (misread ones can take GBs)
            var a = new UAsset(file, Engine, usmap, CustomSerializationFlags.SkipParsingExports);
            using var reader = a.PathToReader(file);
            var reads = true;
            for (var i = 0; i < a.Exports.Count && reads; i++)
                if (only.Contains(a.Exports[i].GetExportClassType().ToString())) { a.ParseExport(reader, i); reads = a.Exports[i] is not RawExport; }
            if (Timing) Console.Error.WriteLine($"  older {Path.GetFileName(file)}: {sw.Elapsed.TotalSeconds:F1}s, {(reads ? "reads" : "doesn't read")}");
            return reads;
        }
        catch (OutOfMemoryException) { throw; }
        catch { return false; }
    }

    static bool ReadsExactly(string file, Usmap usmap, HashSet<string>? only = null)
    {
        Tidy();
        try
        {
            var (a, left) = Open(file, usmap, only);
            return a.Exports.Count(e => e is RawExport) == left.Count && Exact(a, file);
        }
        catch (OutOfMemoryException) { throw; } // not "unreadable": the check fails and runs again
        catch { return false; }
    }

    static bool Exact(UAsset a, string file)
    {
        try
        {
            using var typed = EmptyLists.Typed(a);
            a.Write(out var head, out var data);
            return head.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(file)) &&
                   data.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.ChangeExtension(file, ".uexp")));
        }
        catch (OutOfMemoryException) { throw; }
        catch (Exception ex) { if (Timing) Console.Error.WriteLine($"  exact {Path.GetFileName(file)}: {ex.GetType().Name} {ex.Message}"); return false; }
    }

    static string Values(UAsset a) => JObject.Parse(a.SerializeJson(false))["Exports"]!.ToString(Newtonsoft.Json.Formatting.None);

    internal static IList<UsmapProperty>? Schema(UAsset a, string type)
    {
        try
        {
            var l = a.Mappings.GetAllProperties(type, null, a);
            return l?.Count > 0 || a.Mappings.Schemas.ContainsKey(type) ? l : null;
        }
        catch { return null; }
    }

    /// <summary>
    /// Fits one object's (or struct's) properties to the current layout: dropped when the game no longer has them,
    /// moved into a struct of the object when the update moved them there (same name and type, and the struct doesn't
    /// set it already). A type change is not handled: it goes in <paramref name="stop"/>.
    /// </summary>
    internal static void Fix(UAsset a, List<PropertyData> props, string type, string where, List<string> notes, List<string> stop,
        List<PropertyData> top, string? parent)
    {
        // a native struct (IntPoint, Guid, Vector…): UAssetAPI holds it as one value named like the property, not as members
        if (parent != null && props.Count == 1 && props[0].Name.ToString() == parent) return;
        var schema = Schema(a, type);
        for (int i = props.Count - 1; i >= 0; i--)
        {
            var p = props[i];
            var n = p.Name.ToString();
            if (schema != null)
            {
                var s = schema.FirstOrDefault(x => x.Name == n);
                if (s == null)
                {
                    props.RemoveAt(i);
                    var dest = props == top
                        ? top.OfType<StructPropertyData>().Where(sp => Schema(a, sp.StructType.ToString())?.Any(x =>
                            x.Name == n && x.PropertyData.Type.ToString() == p.PropertyType.ToString()) == true).ToList()
                        : [];
                    if (dest.Count == 1 && !dest[0].Value.Any(x => x.Name.ToString() == n))
                    {
                        dest[0].Value.Add((PropertyData)p.Clone());
                        notes.Add($"{where}.{n} = {Show(p)}: moved into {dest[0].Name} (where the update moved it)");
                    }
                    else notes.Add($"{where}.{n} = {Show(p)}: dropped (the current game has no such setting)");
                    continue;
                }
                if (s.PropertyData.Type.ToString() != p.PropertyType.ToString())
                {
                    stop.Add($"{where}.{n} was a {p.PropertyType} and is now a {s.PropertyData.Type}");
                    continue;
                }
            }
            if (p is StructPropertyData st) Fix(a, st.Value, st.StructType.ToString(), $"{where}.{n}", notes, stop, [], n);
            else if (p is ArrayPropertyData ar)
                foreach (var el in ar.Value.OfType<StructPropertyData>())
                    Fix(a, el.Value, el.StructType.ToString(), $"{where}.{n}[]", notes, stop, [], el.Name.ToString());
        }
    }

    static string Show(PropertyData p) => p switch
    {
        StructPropertyData s => "{" + string.Join(", ", s.Value.Select(v => v.Name + "=" + Show(v))) + "}",
        _ => Convert.ToString(p.RawValue, System.Globalization.CultureInfo.InvariantCulture) ?? p.ToString() ?? "",
    };
}
