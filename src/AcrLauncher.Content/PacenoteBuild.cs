using AcrLauncher.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Puts your edited pacenotes in the game: for each switched-on edit, the game's own table read with retoc, its rows
/// replaced by your calls (same layout: a stock row is the template for every new one), written as one IoStore
/// container in ~mods\AcrLauncher Pacenotes that loads after the game (same package path, later container wins). Nothing
/// is written in the game until the container is built, verified and read back; the game must be closed.
/// </summary>
public static class PacenoteBuild
{
    const string UeVersion = "UE5_6";
    static readonly EngineVersion Engine = EngineVersion.VER_UE5_6;

    public static Task<TableMerge.Report> RunAsync(GameInstall game, string usmapPath, string retoc, IReadOnlyList<PacenoteEdit> edits,
        Action<string>? progress = null, string? testOut = null) =>
        Task.Run(() => Run(game, usmapPath, retoc, edits, progress, testOut));

    public static TableMerge.Report Run(GameInstall game, string usmapPath, string retoc, IReadOnlyList<PacenoteEdit> edits,
        Action<string>? progress = null, string? testOut = null)
    {
        var report = new TableMerge.Report();
        if (GameProcess.IsRunning()) { report.Summary = L.T("Close the game first: the pacenotes are written into its mods folder."); return report; }
        TableMerge.Report One() => RunOne(game, usmapPath, retoc, edits, progress, testOut, report);
        return testOut != null ? One() : TableMerge.Alone(report, One);
    }

    static TableMerge.Report RunOne(GameInstall game, string usmapPath, string retoc, IReadOnlyList<PacenoteEdit> edits,
        Action<string>? progress, string? testOut, TableMerge.Report report)
    {
        var on = PacenoteEdits.ForGame(edits);
        if (on.Count == 0 && testOut == null)
        {
            TableMerge.DeleteDir(PacenoteEdits.ModDir(game));
            TableMerge.DeleteDir(Path.Combine(game.DisabledModsDir, PacenoteEdits.Folder));
            report.Ok = true;
            report.Summary = L.T("No edited pacenotes switched on: the game uses its own.");
            return report;
        }

        var work = Path.Combine(game.Root, "AcrLauncher-work-pacenotes");
        var usmap = new Usmap(usmapPath);
        try
        {
            TableMerge.DeleteDir(work);
            Directory.CreateDirectory(work);
            var stockIn = Path.Combine(work, "stockstage");
            Directory.CreateDirectory(stockIn);
            foreach (var f in Directory.EnumerateFiles(game.PaksDir))
                if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) &&
                    (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)))
                    TableMerge.Link(f, Path.Combine(stockIn, Path.GetFileName(f)));

            var stockDir = Path.Combine(work, "stock");
            var outLegacy = Path.Combine(work, "out");
            var written = new List<(string Rel, int Rows)>();
            // a mod's stage has its table in the mod's container: the switched-on mods, the one that wins in game first
            var mods = ModScanner.ScanAll(game)
                .Where(m => m.Readable && !PacenoteEdits.IsOwn(m) && !TableMods.IsOwn(m) && !ModFixes.IsFix(m) && !IoStoreToc.StopsRetoc(game, m))
                .OrderByDescending(m => TableMods.PakOrder(m.Name)).ThenByDescending(m => m.Name, StringComparer.OrdinalIgnoreCase).ToList();
            var modStages = new Dictionary<PakMod, string>();
            foreach (var e in on)
            {
                var name = PacenoteEdits.TableName(e.Table);
                progress?.Invoke(L.F("Writing {0}…", name));
                var rel = RelPath(e.Table);
                TableMerge.Run(retoc, "to-legacy", stockIn, stockDir, "--filter", name + ".uasset", "--no-shaders", "--version", UeVersion);
                var stockFile = Path.Combine(stockDir, rel + ".uasset");
                string? from = null;
                for (var i = 0; i < mods.Count && !File.Exists(stockFile); i++)
                {
                    var m = mods[i];
                    if (!modStages.TryGetValue(m, out var stage))
                    {
                        // the game's containers and the mod: retoc names what the rows point at from the containers given
                        stage = Path.Combine(work, "modstage" + i);
                        Directory.CreateDirectory(stage);
                        foreach (var f in Directory.EnumerateFiles(stockIn)) TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
                        foreach (var f in m.Files.Where(f => !f.EndsWith(".sig", StringComparison.OrdinalIgnoreCase)))
                            TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
                        modStages[m] = stage;
                    }
                    var modDir = Path.Combine(work, "mod" + i);
                    TableMerge.Run(retoc, "to-legacy", stage, modDir, "--filter", name + ".uasset", "--no-shaders", "--version", UeVersion);
                    stockFile = Path.Combine(modDir, rel + ".uasset");
                    from = m.Name;
                }
                if (!File.Exists(stockFile))
                {
                    // a switched-off (or removed) mod's stage: its notes wait for the mod
                    report.Line(L.F("{0}: skipped, its stage is not in the game or a switched-on mod ({1})", name, e.Variant));
                    continue;
                }
                if (from != null) report.Line(L.F("{0} read from {1}", name, from));
                var outFile = Path.Combine(outLegacy, rel + ".uasset");
                written.Add((rel, WriteTable(stockFile, e.Calls, outFile, usmap)));
                report.Line($"{name}: {e.Calls.Count} calls ({e.Variant})");
            }

            if (written.Count == 0 && testOut == null)
            {
                TableMerge.DeleteDir(PacenoteEdits.ModDir(game));
                TableMerge.DeleteDir(Path.Combine(game.DisabledModsDir, PacenoteEdits.Folder));
                report.Ok = true;
                report.Summary = L.T("None of the switched-on notes has its stage in the game now: the game uses its own.");
                return report;
            }

            progress?.Invoke(L.T("Writing the pacenotes pak…"));
            var built = Path.Combine(work, "built");
            Directory.CreateDirectory(built);
            var utoc = Path.Combine(built, PacenoteEdits.Stem + ".utoc");
            TableMerge.Run(retoc, "to-zen", outLegacy, utoc, "--version", UeVersion);
            TableMerge.Run(retoc, "verify", utoc);
            progress?.Invoke(L.T("Checking the pacenotes pak…"));
            var check = Path.Combine(work, "check");
            Directory.CreateDirectory(check);
            TableMerge.StageGlobal(game, check);
            foreach (var f in Directory.EnumerateFiles(built)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)));
            var back = Path.Combine(work, "back");
            TableMerge.Run(retoc, "to-legacy", check, back, "--no-shaders", "--version", UeVersion);
            foreach (var (rel, rows) in written)
            {
                var f = Path.Combine(back, rel + ".uasset");
                if (!File.Exists(f)) throw new InvalidDataException(L.F("{0} is missing from the pacenotes pak.", Path.GetFileName(rel)));
                var n = new UAsset(f, Engine, usmap).Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data?.Count;
                if (n != rows) throw new InvalidDataException(L.F("{0} reads back with {1} rows instead of {2}.", Path.GetFileName(rel), n?.ToString() ?? "?", rows));
            }

            if (testOut != null)
            {
                Directory.CreateDirectory(testOut);
                foreach (var f in Directory.EnumerateFiles(built)) File.Copy(f, Path.Combine(testOut, Path.GetFileName(f)), true);
                foreach (var f in Directory.EnumerateFiles(back, "*", SearchOption.AllDirectories))
                {
                    var to = Path.Combine(testOut, "back", Path.GetRelativePath(back, f));
                    Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                    File.Copy(f, to, true);
                }
                report.Ok = true;
                report.Summary = $"test build in {testOut} ({written.Count} tables); nothing written in the game";
                return report;
            }

            if (GameProcess.IsRunning()) { report.Summary = L.T("The game was started meanwhile: nothing written. Close it and try again."); return report; }
            // a switched-off copy goes too: two copies would block switching one back on
            TableMerge.InstallContainer(built, PacenoteEdits.ModDir(game), Path.Combine(game.DisabledModsDir, PacenoteEdits.Folder), report);
            report.Ok = true;
            report.Summary = L.N(written.Count, "Your pacenotes for {0} stage are in the game.", "Your pacenotes for {0} stages are in the game.");
        }
        catch (Exception ex)
        {
            report.Summary = L.F("Writing the pacenotes failed, nothing written in the game: {0}", ex.Message);
            report.Line(report.Summary);
        }
        finally { try { TableMerge.DeleteDir(work); } catch { } }
        return report;
    }

    /// <summary>/Game/Data/Pacenote/Tables/DT_X → acr/Content/Data/Pacenote/Tables/DT_X (where retoc puts it).</summary>
    static string RelPath(string table)
    {
        var p = table.Contains('.') ? table[..table.LastIndexOf('.')] : table;
        p = p.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase) ? "acr/Content/" + p["/Game/".Length..] : p.TrimStart('/');
        return p.Replace('/', Path.DirectorySeparatorChar);
    }

    /// <summary>The stock table with its rows replaced by the calls (R0000, R0001… as the game names them). Returns the
    /// row count.</summary>
    internal static int WriteTable(string stockFile, IReadOnlyList<PacenoteCall> calls, string outFile, Usmap usmap)
    {
        var stock = new UAsset(stockFile, Engine, usmap);
        if (stock.Exports.OfType<DataTableExport>().FirstOrDefault()?.Table?.Data is not { Count: > 0 })
            throw new InvalidDataException(L.F("{0} has no rows to start from.", Path.GetFileNameWithoutExtension(stockFile)));
        var json = JObject.Parse(stock.SerializeJson(false));
        var exports = (JArray)json["Exports"]!;
        var main = exports.Select((e, i) => (e, i)).First(x => x.e["Table"]?["Data"] is JArray).i;
        var rows = (JArray)exports[main]!["Table"]!["Data"]!;
        var template = rows[0]!.DeepClone();
        var names = (JArray)json["NameMap"]!;
        var known = new HashSet<string>(names.Select(n => n.ToString()), StringComparer.Ordinal);
        void Name(string n) { if (known.Add(n)) names.Add(n); }

        rows.Clear();
        for (var i = 0; i < calls.Count; i++)
        {
            var c = calls[i];
            var row = template.DeepClone();
            var rowName = "R" + i.ToString("D4", System.Globalization.CultureInfo.InvariantCulture);
            Name(rowName);
            row["Name"] = rowName;
            foreach (var p in (JArray)row["Value"]!)
            {
                switch (p["Name"]?.ToString())
                {
                    case "SplineDistanceM": p["Value"] = c.DistanceM; break;
                    case "LengthM": p["Value"] = c.LengthM; break;
                    case "LinkToNext": p["Value"] = c.LinkToNext; break;
                    case "Description": p["Value"] = string.IsNullOrEmpty(c.Description) ? null : c.Description; break;
                    case "TokenList":
                        var tokens = ((JArray)p["Value"]!).First(t => t["Name"]?.ToString() == "Tokens");
                        var arr = (JArray)tokens["Value"]!;
                        var element = arr.Count > 0 ? arr[0]!.DeepClone() : null;
                        if (element == null) throw new InvalidDataException("the template call has no words");
                        arr.Clear();
                        foreach (var t in c.Tokens)
                        {
                            Name(t);
                            var el = element.DeepClone();
                            el["Value"] = t;
                            arr.Add(el);
                        }
                        break;
                }
            }
            rows.Add(row);
        }
        json["NamesReferencedFromExportDataCount"] = names.Count;
        var asset = UAsset.DeserializeJson(json.ToString(Formatting.None));
        asset.Mappings = usmap;
        Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
        asset.Write(outFile);
        return calls.Count;
    }
}
