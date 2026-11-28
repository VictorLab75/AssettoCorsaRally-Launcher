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
            foreach (var e in on)
            {
                var name = PacenoteEdits.TableName(e.Table);
                progress?.Invoke(L.F("Writing {0}…", name));
                TableMerge.Run(retoc, "to-legacy", stockIn, stockDir, "--filter", name + ".uasset", "--no-shaders", "--version", UeVersion);
                var rel = RelPath(e.Table);
                var stockFile = Path.Combine(stockDir, rel + ".uasset");
                if (!File.Exists(stockFile)) throw new FileNotFoundException(L.F("{0} could not be extracted from the game.", name));
                var outFile = Path.Combine(outLegacy, rel + ".uasset");
                written.Add((rel, WriteTable(stockFile, e.Calls, outFile, usmap)));
                report.Line($"{name}: {e.Calls.Count} calls ({e.Variant})");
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
            TableMerge.InstallContainer(built, PacenoteEdits.ModDir(game), Path.Combine(game.DisabledModsDir, PacenoteEdits.Folder));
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
