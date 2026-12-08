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
        var p = Path.Combine(AppContext.BaseDirectory, "tools", "retoc", "retoc.exe");
        return File.Exists(p) ? p : null;
    }

    public sealed class Report
    {
        public bool Ok { get; set; }
        public string Summary { get; set; } = "";
        public List<string> Lines { get; } = [];
        /// <summary>Things to check by hand (also in <see cref="Lines"/>).</summary>
        public List<string> Problems { get; } = [];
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
        string? testOut = null, Action<double>? fraction = null)
    {
        var report = new Report();
        // a test build only reads the game's containers: it may run while the game does
        if (testOut == null && GameProcess.IsRunning()) { report.Summary = L.T("Close the game first: the merged pak is written into its mods folder."); return report; }
        // ACR Launcher and ACR Table Merger share the merged pak, its work folder and its record: one merge at a time
        using var one = new Mutex(false, @"Local\AcrLauncher.TableMerge");
        var mine = false;
        try { mine = one.WaitOne(0); } catch (AbandonedMutexException) { mine = true; }
        if (!mine) { report.Summary = L.T("The tables are being merged already (by ACR Launcher or ACR Table Merger): wait for it to finish."); return report; }
        try { return RunOne(game, usmapPath, retoc, progress, ct, testOut, fraction, report); }
        finally { one.ReleaseMutex(); }
    }

    static Report RunOne(GameInstall game, string usmapPath, string retoc, Action<string>? progress, CancellationToken ct,
        string? testOut, Action<double>? fraction, Report report)
    {
        void Say(string s) => progress?.Invoke(s);
        int steps = 1, done = 0;
        void Step() => fraction?.Invoke(Math.Min(1.0, (double)++done / steps));

        var mods = ModScanner.ScanAll(game);
        var tableMods = TableMods.Find(game, mods.Where(m => m.Enabled));
        report.Line($"Game build {game.BuildId}, {DateTime.Now:yyyy-MM-dd HH:mm}");

        if (tableMods.Count == 0 && testOut == null)
        {
            RemoveOwn(game);
            TableMods.SaveState(new TableMods.State { BuildId = game.BuildId ?? "", Created = DateTime.Now });
            report.Ok = true;
            report.Summary = L.T("No switched-on mod ships game tables: nothing to merge (the launcher's merged pak, if any, was removed).");
            report.Line(report.Summary);
            Save(report);
            return report;
        }
        var ownOrder = TableMods.PakOrder(TableMods.Stem);
        foreach (var t in tableMods.Where(t => TableMods.PakOrder(t.Mod.Name) >= ownOrder))
            report.Problem(L.F("{0} loads after the merged pak (its name gives it a higher priority): its tables still win in game.", t.Mod.Name));

        var usmap = new Usmap(usmapPath);
        // on the game's drive (hard links to its containers); a test build's beside its output when that's on the same drive
        var work = testOut != null && string.Equals(Path.GetPathRoot(Path.GetFullPath(testOut)), Path.GetPathRoot(Path.GetFullPath(game.Root)), StringComparison.OrdinalIgnoreCase)
            ? Path.Combine(testOut, "work")
            : Path.Combine(game.Root, testOut != null ? "AcrLauncher-work-test" : "AcrLauncher-work");
        try
        {
            DeleteDir(work);
            Directory.CreateDirectory(work);
            var tables = tableMods.SelectMany(t => t.Tables).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(t => t).ToList();
            // extract the game's tables, each mod's, merge each, then pack, verify, read back
            steps = tables.Count * 2 + tableMods.Sum(t => t.Tables.Count) + 3;
            fraction?.Invoke(0);

            // 1. the game's own tables, from its containers (staged when Paks\ also holds mods)
            Say(L.T("Reading the game's tables…"));
            var stockIn = StockInput(game, mods, work);
            var stockDir = Path.Combine(work, "stock");
            ExtractAll(retoc, stockIn, stockDir, tables, ct);
            foreach (var _ in tables) Step();
            ModConvert.Mark($"stock tables ({tables.Count})");

            // 2. each mod's copies
            var modDirs = new List<(TableMods.TableMod Mod, string Dir)>();
            for (int i = 0; i < tableMods.Count; i++)
            {
                var tm = tableMods[i];
                Say(L.F("Reading {0}…", tm.Mod.Name));
                var stage = ModStage(game, mods, tableMods, tm, Path.Combine(work, "stage" + i));
                var dir = Path.Combine(work, "mod" + i);
                ExtractAll(retoc, stage, dir, tm.Tables, ct);
                foreach (var t in tm.Tables)
                {
                    if (SameFile(Path.Combine(dir, t + ".uasset"), Path.Combine(stockDir, t + ".uasset")) &&
                        SameFile(Path.Combine(dir, t + ".uexp"), Path.Combine(stockDir, t + ".uexp")))
                        report.Line($"{Name(t)} ← {tm.Mod.Name}: same as the game's");
                    Step();
                }
                modDirs.Add((tm, dir));
                ModConvert.Mark($"{tm.Mod.Name} ({tm.Tables.Count} tables)");
                DeleteDir(stage);
            }

            // 3. merge, table by table
            var outLegacy = Path.Combine(work, "out");
            var written = new List<(string Table, int Rows)>();
            var known = KnownRows(tables, stockDir, modDirs, usmap);
            ModConvert.Mark("known rows");
            foreach (var t in tables)
            {
                ct.ThrowIfCancellationRequested();
                Say(L.F("Merging {0}…", Name(t)));
                var sources = modDirs.Where(m => m.Mod.Tables.Contains(t, StringComparer.OrdinalIgnoreCase))
                    .Select(m => (m.Mod.Mod.Name, Path.Combine(m.Dir, t + ".uasset"))).ToList();
                var rows = MergeTable(Path.Combine(stockDir, t + ".uasset"), sources, Path.Combine(outLegacy, t + ".uasset"), usmap, report, known);
                written.Add((t, rows));
                ModConvert.Mark($"merge {Name(t)} ({rows} rows)");
                Step();
            }

            // 4. pack, verify, read back
            Say(L.T("Writing the merged pak…"));
            var built = Path.Combine(work, "built");
            Directory.CreateDirectory(built);
            var utoc = Path.Combine(built, TableMods.Stem + ".utoc");
            Run(retoc, "to-zen", outLegacy, utoc, "--version", UeVersion);
            Step();
            Run(retoc, "verify", utoc);
            ModConvert.Mark("to-zen + verify");
            Step();
            Say(L.T("Checking the merged pak…"));
            var check = Path.Combine(work, "check");
            Directory.CreateDirectory(check);
            StageGlobal(game, check);
            foreach (var f in Directory.EnumerateFiles(built)) Link(f, Path.Combine(check, Path.GetFileName(f)));
            var back = Path.Combine(work, "back");
            Run(retoc, "to-legacy", check, back, "--no-shaders", "--version", UeVersion);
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
                foreach (var f in Directory.EnumerateFiles(built)) File.Copy(f, Path.Combine(testOut, Path.GetFileName(f)), true);
                foreach (var f in Directory.EnumerateFiles(outLegacy, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(testOut, "legacy", Path.GetRelativePath(outLegacy, f));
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
            InstallContainer(built, dest, Path.Combine(game.DisabledModsDir, TableMods.Folder));
            TableMods.SaveState(new TableMods.State
            {
                Version = TableMods.MergeVersion,
                BuildId = game.BuildId ?? "", Created = DateTime.Now, Tables = tables,
                Mods = tableMods.ToDictionary(m => m.Mod.Id, m => m.Fingerprint, StringComparer.OrdinalIgnoreCase),
            });
            report.Ok = true;
            report.Summary = L.F("Merged {0} table(s) from {1}: the current game's tables with the mods' own rows.", tables.Count,
                string.Join(", ", tableMods.Select(m => m.Mod.Name))) +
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
    /// Both temporary places are outside Paks, so the game never mounts them.
    /// </summary>
    internal static void InstallContainer(string builtDir, string dest, string? alsoRemove = null)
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
        if (alsoRemove != null) DeleteDir(alsoRemove);
    }

    /// <summary>The merged pak in ~mods, or switched off in the disabled store: removed.</summary>
    static void RemoveOwn(GameInstall game)
    {
        DeleteDir(TableMods.Dir(game));
        DeleteDir(Path.Combine(game.DisabledModsDir, TableMods.Folder));
    }

    // --- one table ---

    /// <returns>rows written, or -1 when the game's file was copied as it is.</returns>
    /// <param name="known">table ("Tracks" for DT_Tracks) → the rows it will have (the game's and the mods'), for the
    /// tables in this merge: a reference added to a game row's set must point at one of them.</param>
    internal static int MergeTable(string stockFile, IReadOnlyList<(string Mod, string File)> mods, string outFile, Usmap usmap, Report report,
        IReadOnlyDictionary<string, HashSet<string>>? known = null)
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
            var src = JObject.Parse(asset.SerializeJson(false));
            ShortEnumNames(src, EnumNames(usmap));
            var srcMain = MainExport(src);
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
                if (added.ContainsKey(n)) replaced++;
                added[n] = (mod, copier.Row(row));
                own++;
            }
            MergeNames(src, target);
            report.Line($"{name} ← {mod}: {own} own row(s) added" + (replaced > 0 ? $" ({replaced} replacing an earlier mod's)" : "") +
                        (renamed.Count > 0 ? $", {renamed.Count} leftover(s) of renamed game rows dropped ({string.Join(", ", renamed.Take(6))}{(renamed.Count > 6 ? ", …" : "")})" : ""));
            if (extended.Count > 0)
                report.Line($"{name} ← {mod}: added to game rows: {string.Join(", ", extended.Take(8))}{(extended.Count > 8 ? ", …" : "")}");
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
        target["NamesReferencedFromExportDataCount"] = ((JArray)target["NameMap"]!).Count;

        var merged = UAsset.DeserializeJson(target.ToString(Formatting.None));
        merged.Mappings = usmap;
        merged.Write(outFile);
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
    /// <returns>"Tracks: EawrcPoland02R02" for each element added.</returns>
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

    /// <summary>The table and row a DBReference element names ("Tracks", "EawrcPoland02R02").</summary>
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
    static void ExtractAll(string retoc, string input, string outDir, IReadOnlyCollection<string> tables, CancellationToken ct)
    {
        if (tables.Count > 1)
        {
            var args = new List<string> { "to-legacy", input, outDir };
            foreach (var n in tables.Select(t => Name(t) + ".uasset").Distinct(StringComparer.OrdinalIgnoreCase)) { args.Add("--filter"); args.Add(n); }
            args.AddRange(["--no-shaders", "--version", UeVersion]);
            try { Run(retoc, [.. args]); } catch (InvalidOperationException) { }
        }
        foreach (var t in tables)
        {
            ct.ThrowIfCancellationRequested();
            if (!File.Exists(Path.Combine(outDir, t + ".uasset"))) Extract(retoc, input, outDir, t);
        }
    }

    static void Extract(string retoc, string input, string outDir, string table)
    {
        Run(retoc, "to-legacy", input, outDir, "--filter", Name(table) + ".uasset", "--no-shaders", "--version", UeVersion);
        if (!File.Exists(Path.Combine(outDir, table + ".uasset")))
            throw new FileNotFoundException(L.F("{0} could not be extracted from {1}.", Name(table), Path.GetFileName(input)));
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
    /// read is this mod's.
    /// </summary>
    static string ModStage(GameInstall game, List<PakMod> mods, List<TableMods.TableMod> tableMods, TableMods.TableMod tm, string stage)
    {
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)))
                Link(f, Path.Combine(stage, Path.GetFileName(f)));
        var mine = new HashSet<string>(tm.Tables, StringComparer.OrdinalIgnoreCase);
        var clash = tableMods.Where(o => o != tm && o.Tables.Any(mine.Contains)).Select(o => o.Mod).ToHashSet();
        foreach (var m in mods.Where(m => m.Enabled && m.Set.IsIoStore && !TableMods.IsOwn(m) && m != tm.Mod && !clash.Contains(m)).Append(tm.Mod))
        {
            var files = m.Files.Where(f => !f.EndsWith(".sig", StringComparison.OrdinalIgnoreCase)).ToList();
            if (m != tm.Mod && files.Any(f => File.Exists(Path.Combine(stage, Path.GetFileName(f))))) continue; // same file name as one staged
            foreach (var f in files) Link(f, Path.Combine(stage, Path.GetFileName(f)));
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

    /// <summary>A hard link (same drive: no copy of a 2 GB container), else a copy.</summary>
    internal static void Link(string from, string to)
    {
        if (File.Exists(to)) File.Delete(to);
        if (!OperatingSystem.IsWindows() || !CreateHardLink(to, from, IntPtr.Zero)) File.Copy(from, to);
    }

    internal static void DeleteDir(string dir)
    {
        if (!Directory.Exists(dir)) return;
        // hard links: deleting the link never touches the game's own file
        Directory.Delete(dir, true);
    }

    const string RetocOodle = "oo2core_9_win64.dll";

    /// <summary>
    /// The retoc to run, with an Oodle runtime next to it. retoc downloads Oodle by itself when none is there; the
    /// launcher doesn't ship Oodle (not ours to give away) and never downloads without a click, so it hands retoc the
    /// player's own copy (the one content reading uses) first. When the launcher's folder can't be written, retoc is
    /// copied into %LOCALAPPDATA%\AcrLauncher\retoc and runs from there.
    /// </summary>
    internal static string PrepareRetoc(string exe)
    {
        if (File.Exists(Path.Combine(Path.GetDirectoryName(exe)!, RetocOodle))) return exe;
        var oodle = OwnOodle() ?? throw new InvalidOperationException(
            L.T("No Oodle runtime yet: retoc needs one. Click Download Oodle in Settings (or point the launcher at one), then try again."));
        try { File.Copy(oodle, Path.Combine(Path.GetDirectoryName(exe)!, RetocOodle)); return exe; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        var dir = Path.Combine(ToolsLocator.StoreDir, "retoc");
        Directory.CreateDirectory(dir);
        var copy = Path.Combine(dir, "retoc.exe");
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
        var names = new[] { RetocOodle, "oodle-data-shared.dll" };
        var all = new List<string>();
        if (set != null) all.Add(set);
        all.AddRange(names.Select(n => Path.Combine(ToolsLocator.OodleStore, n)));
        return all.FirstOrDefault(File.Exists);
    }

    internal static string Run(string exe, params string[] args)
    {
        exe = PrepareRetoc(exe);
        var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("could not start " + exe);
        var output = new StringBuilder();
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (output) output.AppendLine(e.Data); };
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        p.WaitForExit();
        var text = output.ToString();
        if (p.ExitCode != 0)
            throw new InvalidOperationException($"retoc {args[0]} failed (exit {p.ExitCode}): {text.Trim().Split('\n').LastOrDefault()?.Trim()}");
        return text;
    }
}
