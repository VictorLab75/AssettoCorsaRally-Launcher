using System.Buffers;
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
        var report = new TableMerge.Report();
        void Say(string s) => progress?.Invoke(s);
        // a test build only reads the game's containers: it may run while the game does
        if (testOut == null && GameProcess.IsRunning()) { report.Summary = L.T("Close the game first: the mod fixes are written into its mods folder."); return report; }

        var build = game.BuildId ?? "";
        var mods = ModScanner.ScanAll(game);
        var saved = ModFixes.LoadState();
        var status = ModFixes.Decide(mods, saved, build);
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
        var work = OperatingSystem.IsWindows() && testOut != null &&
            string.Equals(Path.GetPathRoot(Path.GetFullPath(testOut)), Path.GetPathRoot(Path.GetFullPath(game.Root)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(testOut, "work")
            : Path.Combine(game.Root, testOut != null ? "AcrLauncher-fixwork-test" : "AcrLauncher-fixwork");
        var built = new List<(PakMod Mod, string Dir, string Stem)>();
        // mods whose check broke off (retoc error, file in use…): not put on record, so the next check tries again,
        // and their earlier fix stays in place
        var failed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        // the fix each mod had before this run: replaced by its new one (and only that name: another mod's fix can
        // share a cleaned-up name, e.g. "Car (v2)" and "Car [v2]", or the same name in another folder)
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
            var ctx = new Context(game, usmapPath, retoc, work, StockCars.Load(build), ct);
            for (int i = 0; i < todo.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var m = todo[i];
                Say(L.F("Checking {0}…", m.Name));
                void Part(double f) => fraction?.Invoke((i + Math.Clamp(f, 0, 1)) / Math.Max(1, todo.Count));
                Part(0);
                var entry = new ModFixes.Entry { Fingerprint = ModFixes.Fingerprint(m) };
                var dir = Path.Combine(work, "m" + i);
                try
                {
                    var stem = previous[m.Id] ?? ModFixes.StemFor(m);
                    var taken = OthersFixes(m.Id);
                    taken.UnionWith(built.Select(b => b.Stem));
                    for (var k = 2; taken.Contains(stem); k++) stem = ModFixes.StemFor(m)[..^4] + "-" + k + "_9_P";
                    if (ConvertMod(ctx, mods, m, older, dir, stem, entry, report, Say, Part) is { } outDir)
                        built.Add((m, outDir, stem));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex)
                {
                    failed.Add(m.Id);
                    report.Problem(L.F("{0}: the check failed ({1}); the mod is left as it is.", m.Name, ex.Message));
                }
                finally { try { TableMerge.DeleteDir(dir); } catch { } }
                if (!failed.Contains(m.Id))
                {
                    state.Mods[m.Id] = entry;
                    if (testOut == null)
                    {
                        var pending = built.Select(b => b.Mod.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                        ModFixes.SaveState(new ModFixes.State
                        {
                            BuildId = state.BuildId,
                            Version = state.Version,
                            Checked = state.Checked,
                            Mods = state.Mods.Where(kv => !pending.Contains(kv.Key))
                                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.OrdinalIgnoreCase)
                        });
                    }
                }
                Part(1);
            }

            if (testOut != null)
            {
                Directory.CreateDirectory(testOut);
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
            }
            catch
            {
                foreach (var (t, _) in incoming) try { File.Delete(t); } catch { }
                throw;
            }
            foreach (var f in toRemove)
            {
                foreach (var file in f.Files) File.Delete(file);
                report.Line($"removed {f.Name} (its mod is off, changed or checked again)");
            }
            foreach (var (t, final) in incoming) File.Move(t, final, overwrite: true);
            if (Directory.Exists(dest) && !Directory.EnumerateFileSystemEntries(dest).Any()) Directory.Delete(dest);
            var off = Path.Combine(game.DisabledModsDir, ModFixes.Folder);
            if (Directory.Exists(off) && !Directory.EnumerateFileSystemEntries(off).Any()) Directory.Delete(off);
            state.Checked = DateTime.Now;
            ModFixes.SaveState(state);

            report.Ok = true;
            var fixedNames = built.Select(b => b.Mod.Name).ToList();
            report.Summary = (todo.Count == 0 ? L.T("No mod to check: the fixes are up to date.")
                : fixedNames.Count == 0 ? L.N(todo.Count, "{0} mod checked: made for this version of the game, nothing to fix.", "{0} mods checked: made for this version of the game, nothing to fix.")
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
        readonly Dictionary<string, (IReadOnlyList<string> Paths, bool Known)> _paths = new(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? _staged;
        bool _stagedRead;
        public MaterialShaders Shaders(Action<string> say) => _shaders ??= MaterialShaders.Open(game, usmapPath, retoc, work, say, ct);
        public IReadOnlyList<string> Paths(PakMod mod) => PathsInfo(mod).Paths;
        public (IReadOnlyList<string> Paths, bool Known) PathsInfo(PakMod mod)
        {
            if (!_paths.TryGetValue(mod.Id, out var p)) _paths[mod.Id] = p = PackagePaths(mod);
            return p;
        }
        /// <summary>The game's stock packages, or null when a stock container can't be listed.</summary>
        public HashSet<string>? StockPackages()
        {
            if (_stagedRead) return _staged;
            _stagedRead = true;
            try
            {
                var all = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var f in Directory.EnumerateFiles(game.PaksDir))
                {
                    if (!f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || !ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) continue;
                    var res = IoStoreToc.Read(f);
                    if (res.Error != null)
                    {
                        if (IsKnownEmptyStockContainer(f, res.Error)) continue;
                        return null;
                    }
                    foreach (var p in res.Files)
                        if (PackagePath(res.MountPoint + p) is { } q) all.Add(q);
                }
                return _staged = all;
            }
            catch { return null; }
        }
    }

    /// <returns>the folder with the built fix container, or null when there is nothing to fix (or it can't be).</returns>
    static string? ConvertMod(Context ctx, List<PakMod> mods, PakMod mod, List<(string Build, string File)> older,
        string dir, string stem, ModFixes.Entry entry, TableMerge.Report report, Action<string> say, Action<double> part)
    {
        var (game, usmapPath, retoc, ct) = (ctx.Game, ctx.UsmapPath, ctx.Retoc, ctx.Ct);
        var paths = ctx.Paths(mod);
        if (paths.Count == 0) { entry.Verdict = ModFixes.Verdict.Current; report.Line($"{mod.Name}: no packages"); return null; }
        // 1. unpack: the mod's packages, then the game's blueprints they derive from
        var (stage, staged) = Stage(ctx, mods, mod, Path.Combine(dir, "stage"));
        var legacy = Path.Combine(dir, "legacy");
        var unpacked = Extract(retoc, stage, legacy, ExtractFilters(paths, staged), ct);
        var failedFolders = unpacked.Where(f => f.EndsWith('/')).ToList();
        if (failedFolders.Count > 0)
        {
            // retoc can't split a folder filter: retry its files by name so one bad package doesn't lose the rest
            var retry = FileFiltersForFolders(paths, failedFolders);
            if (retry.Count > 0)
                unpacked = unpacked.Where(f => !f.EndsWith('/')).Concat(Extract(retoc, stage, legacy, retry, ct)).ToList();
        }
        // nothing unpacked can't be called "made for this build": a failed check, tried again next time
        if (!paths.Any(p => File.Exists(Path.Combine(legacy, p))))
            throw new InvalidOperationException(L.F("retoc unpacked none of its {0} package(s)", paths.Count));
        if (unpacked.Count > 0)
            report.Line($"{mod.Name}: {unpacked.Count} package(s) retoc can't unpack, not checked ({string.Join(", ", unpacked.Take(4))}{(unpacked.Count > 4 ? ", …" : "")})");
        part(0.25);
        AddParents(retoc, stage, legacy, paths, ct);
        part(0.35);
        ct.ThrowIfCancellationRequested();
        // a package this large is read property by property in tens of GB and a minute (a stage's 285 MB baked data:
        // 29 GB): left as it is, like one that can't be read
        var tooLarge = paths.Where(p => PackageBytes(Path.Combine(legacy, p)) > MaxCheckedPackage).ToList();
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
        int read = 0;
        ForEachPackage(paths, () => LoadUsmap(usmapPath), ct, (rel, current) =>
        {
            var f = Path.Combine(legacy, rel);
            if (!File.Exists(f)) return;
            var (exact, mi) = Probe(f, current);
            lock (fails)
            {
                if (!exact) fails.Add(rel);
                if (mi is { } x) instances.Add((rel, x.Key, x.Extras));
                part(0.35 + 0.1 * ++read / paths.Count);
            }
        });
        var shaderFix = StaleShaders(ctx, mod, paths, instances, report, say);
        if (fails.Count == 0 && shaderFix.Count == 0) { entry.Verdict = ModFixes.Verdict.Current; report.Line($"{mod.Name}: made for this build ({paths.Count} packages)"); return null; }
        (string Build, string File, int Reads)? madeFor = null;
        foreach (var (b, f) in fails.Count > 0 ? older : [])
        {
            ct.ThrowIfCancellationRequested();
            var n = 0;
            ForEachPackage(fails, () => LoadUsmap(f), ct, (rel, u) =>
            {
                if (ReadsExactly(Path.Combine(legacy, rel), u)) Interlocked.Increment(ref n);
            });
            if (n > 0 && (madeFor == null || n > madeFor.Value.Reads)) madeFor = (b, f, n);
            if (n == fails.Count) break;
        }
        part(0.5);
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
            part(0.5 + 0.3 * k++ / paths.Count);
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
            try { a.Write(out var h, out var d); head = h.ToArray(); data = d.ToArray(); }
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
        say(L.F("Packing the fix for {0}…", mod.Name));
        var outDir = Path.Combine(Path.GetDirectoryName(dir)!, "built", Path.GetFileName(dir));
        Directory.CreateDirectory(outDir);
        var utoc = Path.Combine(outDir, stem + ".utoc");
        TableMerge.Run(retoc, "to-zen", conv, utoc, "--version", UeVersion);
        TableMerge.Run(retoc, "verify", utoc);
        part(0.9);
        var check = Path.Combine(dir, "check");
        Directory.CreateDirectory(check);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && IsContainer(f)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)));
        foreach (var f in Directory.EnumerateFiles(outDir).Where(IsContainer)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)));
        var back = Path.Combine(dir, "back");
        if (Extract(retoc, check, back, changed.Select(Path.GetFileName).OfType<string>(), ct).Count > 0)
            return Fail(mod, entry, report, L.F("{0}: the fix container doesn't read back the same; the mod is left as it is.", mod.Name));
        foreach (var rel in changed)
            if (!TableMerge.SameFile(Path.Combine(back, Path.ChangeExtension(rel, ".uexp")), Path.Combine(conv, Path.ChangeExtension(rel, ".uexp"))))
                return Fail(mod, entry, report, L.F("{0}: the fix container doesn't read back the same; the mod is left as it is.", mod.Name));
        TableMerge.DeleteDir(stage);
        TableMerge.DeleteDir(check);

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

    /// <summary>
    /// The mod's material instances whose shader map isn't this build's (<see cref="MaterialShaders"/>), with the one
    /// to give them. Instances no stock one is set up like, or whose stock ones differ, are left (in the report).
    /// </summary>
    /// <param name="mine">the mod's material instances with switches of their own (read with the current layout).</param>
    static Dictionary<string, (byte[] Extras, string From)> StaleShaders(Context ctx, PakMod mod, IReadOnlyList<string> paths, List<(string Rel, string Key, byte[] Extras)> mine,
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
    internal static (IReadOnlyList<string> Paths, bool Known) PackagePaths(PakMod mod)
    {
        var utoc = mod.Set.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return ([], !mod.Set.IsIoStore);
        var res = IoStoreToc.Read(utoc);
        if (res.Error != null) return ([], false);
        return (res.Files.Select(f => PackagePath(res.MountPoint + f)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).ToList(), true);
    }

    internal static bool IsKnownEmptyStockContainer(string file, string? error) =>
        error == "container has no file list" &&
        string.Equals(Path.GetFileName(file), "global.utoc", StringComparison.OrdinalIgnoreCase);

    static string? PackagePath(string path)
    {
        var p = path.Replace('\\', '/');
        while (p.StartsWith("../")) p = p[3..];
        p = p.TrimStart('/');
        return p.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) ? p : null;
    }

    internal static List<string> FileFiltersForFolders(IReadOnlyList<string> paths, IEnumerable<string> failedFilters) =>
        paths.Where(p => failedFilters.Any(f => f.EndsWith('/') && p.StartsWith(f, StringComparison.OrdinalIgnoreCase)))
            .Select(Path.GetFileName).OfType<string>().ToList();

    /// <summary>
    /// retoc filters that unpack the mod's packages: a whole folder when every package staged in it is one of the
    /// mod's (one filter for thousands of files), file names otherwise (a same name elsewhere comes out too,
    /// harmless). Null staged inventory: file names only.
    /// </summary>
    internal static List<string> ExtractFilters(IReadOnlyList<string> paths, HashSet<string>? staged)
    {
        if (staged == null) return paths.Select(Path.GetFileName).OfType<string>().ToList();
        var targets = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var groups = paths.GroupBy(p => p[..(p.LastIndexOf('/') + 1)], StringComparer.OrdinalIgnoreCase)
            .Select(g => (Dir: g.Key, Files: g.ToList())).ToList();
        var safe = groups.Where(g => g.Dir.Length > 0 && g.Files.Count > 1)
            .Select(g => g.Dir).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (safe.Count > 0)
            foreach (var p in staged)
            {
                if (targets.Contains(p)) continue;
                for (var i = p.IndexOf('/'); i >= 0; i = p.IndexOf('/', i + 1))
                    safe.Remove(p[..(i + 1)]);
                if (safe.Count == 0) break;
            }
        var filters = new List<string>();
        foreach (var (dir, files) in groups)
        {
            if (safe.Contains(dir)) filters.Add(dir);
            else filters.AddRange(files.Select(Path.GetFileName).OfType<string>());
        }
        return filters;
    }

    static bool IsContainer(string f) => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What a mod is unpacked from: the game's containers, the switched-on mods that ship none of its packages, and
    /// the mod (references then resolve, and the copy unpacked is this mod's). The launcher's fixes stay out.
    /// </summary>
    static (string Dir, HashSet<string>? Packages) Stage(Context ctx, List<PakMod> mods, PakMod mod, string stage)
    {
        var game = ctx.Game;
        var pathsOf = ctx.Paths;
        Directory.CreateDirectory(stage);
        var staged = ctx.StockPackages();
        if (staged != null) staged = new HashSet<string>(staged, StringComparer.OrdinalIgnoreCase);
        var mine = pathsOf(mod).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && IsContainer(f)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
        foreach (var m in mods.Where(m => m.Enabled && m.Set.IsIoStore && !ModFixes.IsFix(m) && m != mod))
        {
            var (paths, known) = ctx.PathsInfo(m);
            if (!known) staged = null;
            if (paths.Any(mine.Contains)) continue;
            var files = m.Files.Where(IsContainer).ToList();
            if (files.Any(f => File.Exists(Path.Combine(stage, Path.GetFileName(f))))) continue; // same file name as one staged
            foreach (var f in files) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
            staged?.UnionWith(paths);
        }
        foreach (var f in mod.Files.Where(IsContainer)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
        staged?.UnionWith(pathsOf(mod));
        return (stage, staged);
    }

    /// <summary>retoc to-legacy of the named packages (file names: the same name elsewhere comes out too, harmless).</summary>
    /// <returns>the names retoc couldn't unpack (it stops on some packages, in stage mods for one): left out.</returns>
    internal static List<string> Extract(string retoc, string input, string outDir, IEnumerable<string> fileNames, CancellationToken ct = default)
    {
        var names = fileNames.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var failed = new List<string>();
        void Batch(List<string> batch)
        {
            ct.ThrowIfCancellationRequested();
            var args = new List<string> { "to-legacy", input, outDir, "--no-shaders", "--version", UeVersion };
            foreach (var n in batch) { args.Add("--filter"); args.Add(n); }
            try { TableMerge.Run(retoc, [.. args]); }
            catch (InvalidOperationException)
            {
                // a package stopped the run: halves until it's found, the others unpacked
                if (batch.Count == 1) { lock (failed) failed.Add(batch[0]); return; }
                Batch(batch[..(batch.Count / 2)]);
                Batch(batch[(batch.Count / 2)..]);
            }
        }
        // Windows command lines stop at 32 767 characters. One run at a time: retoc uses every core already
        // (several at once were slower, 2026-12-03)
        var (maxChars, maxCount) = OperatingSystem.IsWindows() ? (30_000, 300) : (500_000, int.MaxValue);
        var list = new List<string>();
        var chars = 0;
        foreach (var n in names)
        {
            var cost = n.Length + 16;
            if (list.Count > 0 && (list.Count >= maxCount || chars + cost > maxChars))
            {
                Batch(list);
                list = [];
                chars = 0;
            }
            list.Add(n);
            chars += cost;
        }
        if (list.Count > 0) Batch(list);
        return failed;
    }

    /// <summary>The game's blueprints the mod's packages derive from (and theirs), unpacked beside them.</summary>
    static void AddParents(string retoc, string stage, string legacy, IReadOnlyList<string> paths, CancellationToken ct)
    {
        var mine = paths.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var look = paths.ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for (int round = 0; round < 6 && look.Count > 0; round++)
        {
            ct.ThrowIfCancellationRequested();
            var want = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            InParallel(look, ct, rel =>
            {
                var f = Path.Combine(legacy, rel);
                if (!File.Exists(f)) return;
                Tidy();
                UAsset a;
                try { a = new UAsset(f, Engine, null, CustomSerializationFlags.SkipParsingExports); } catch { return; }
                lock (want)
                {
                    foreach (var im in a.Imports)
                    {
                        if (!im.ClassName.ToString().EndsWith("BlueprintGeneratedClass", StringComparison.Ordinal) || !im.OuterIndex.IsImport()) continue;
                        var pkg = im.OuterIndex.ToImport(a).ObjectName.ToString();
                        if (!pkg.StartsWith("/Game/", StringComparison.Ordinal)) continue;
                        var p = "acr/Content/" + pkg["/Game/".Length..] + ".uasset";
                        if (mine.Contains(p) || File.Exists(Path.Combine(legacy, p)) || !seen.Add(p)) continue;
                        want.Add(p);
                    }
                }
            });
            if (want.Count == 0) break;
            Extract(retoc, stage, legacy, want.Select(Path.GetFileName).OfType<string>(), ct);
            look = want.ToList();
        }
    }

    // --- reading and rewriting ---

    /// <summary>
    /// Reading a package leaves garbage far beyond its size (a world partition cell of a few KB: up to 6 GB). On a PC
    /// with RAM to spare .NET doesn't collect it (a stage mod: 45 GB on 128 GB), and the launcher kept it after; on a
    /// smaller PC a large package can run out of memory. So: a collection before a package read once 2 GB has been
    /// allocated since the last one. Aggressive: a plain collection frees the memory but keeps it all committed.
    /// </summary>
    static long _allocAtGc;
    internal static void Tidy()
    {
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
        System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        Interlocked.Exchange(ref _allocAtGc, GC.GetTotalAllocatedBytes());
    }

    /// <summary>
    /// The packages of a mod, read on several threads (a stage mod has thousands: one at a time, reading them was most
    /// of a check). Each thread has its own copy of the mappings, since reading adds the game's blueprint layouts to
    /// them. As many threads as memory allows (a package can take GBs while it's read), at most half the cores, 8 at
    /// most: past that it was no faster. Reading allocates so much that it only scales with the server GC (the apps
    /// use it): a stage mod's read went from 98 s to 47 s with it, and wasn't faster without it (2026-12-03).
    /// </summary>
    static void ForEachPackage(IEnumerable<string> paths, Func<Usmap> mappings, CancellationToken ct, Action<string, Usmap> body)
    {
        using var local = new ThreadLocal<Usmap>(mappings);
        InParallel(paths, ct, rel => body(rel, local.Value!));
    }

    internal static void InParallel(IEnumerable<string> items, CancellationToken ct, Action<string> body)
    {
        try
        {
            Parallel.ForEach(items, new ParallelOptions { MaxDegreeOfParallelism = Workers, CancellationToken = ct }, body);
        }
        catch (AggregateException ae) when (ae.InnerExceptions.Count > 0)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(ae.InnerExceptions[0]).Throw();
        }
    }

    /// <summary>Mappings read one thread at a time: UAssetAPI opens the file for itself alone.</summary>
    internal static Usmap LoadUsmap(string path)
    {
        lock (UsmapFile) return new Usmap(path);
    }
    static readonly object UsmapFile = new();

    static int Workers =>
        Math.Clamp((int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (6L << 30)), 1, Math.Clamp(Environment.ProcessorCount / 2, 1, 8));

    /// <summary>Whether a package reads exactly with the layout, and its material instance with switches of its own, if any.</summary>
    static (bool Exact, (string Key, byte[] Extras)? Instance) Probe(string file, Usmap usmap)
    {
        Tidy();
        UAsset a;
        try { a = new UAsset(file, Engine, usmap); }
        catch (OutOfMemoryException) { throw; }
        catch { return (false, null); }
        (string, byte[])? mi = null;
        try { if (MaterialShaders.Instance(a) is { } e) mi = (MaterialShaders.Key(a, e), e.Extras); } catch { }
        return (!a.Exports.Any(e => e is RawExport) && Exact(a, file), mi);
    }

    static bool ReadsExactly(string file, Usmap usmap)
    {
        Tidy();
        try
        {
            var a = new UAsset(file, Engine, usmap);
            return !a.Exports.Any(e => e is RawExport) && Exact(a, file);
        }
        catch (OutOfMemoryException) { throw; } // not "unreadable": the check fails and runs again
        catch { return false; }
    }

    static bool Exact(UAsset a, string file)
    {
        try
        {
            a.Write(out var head, out var data);
            return SameAsFile(file, head) && SameAsFile(Path.ChangeExtension(file, ".uexp"), data);
        }
        catch (OutOfMemoryException) { throw; }
        catch { return false; }
    }

    internal static bool SameAsFile(string file, MemoryStream data)
    {
        try
        {
            ReadOnlySpan<byte> bytes;
            if (data.TryGetBuffer(out var seg)) bytes = seg.AsSpan(0, (int)data.Length);
            else bytes = data.ToArray();
            if (!File.Exists(file)) return false;
            using var fs = File.OpenRead(file);
            if (fs.Length != bytes.Length) return false;
            var buf = ArrayPool<byte>.Shared.Rent(64 * 1024);
            try
            {
                for (int off = 0; off < bytes.Length;)
                {
                    var n = fs.Read(buf, 0, Math.Min(buf.Length, bytes.Length - off));
                    if (n <= 0 || !buf.AsSpan(0, n).SequenceEqual(bytes.Slice(off, n))) return false;
                    off += n;
                }
                return true;
            }
            finally { ArrayPool<byte>.Shared.Return(buf); }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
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
