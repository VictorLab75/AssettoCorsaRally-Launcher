using System.Text.Json;

namespace AcrLauncher.Core;

/// <summary>
/// One call of a stage's pacenotes (the game's FPacenoteSplineEntry): where on the road it is (metres from the start of
/// the direction's road line), how long the bit of road it describes is, the words it says (DT_PacenoteTokens_EA rows,
/// in order), whether it runs into the next call ("into", read without a pause) and the designer's description.
/// </summary>
public sealed class PacenoteCall
{
    public float DistanceM { get; set; }
    public float LengthM { get; set; }
    public List<string> Tokens { get; set; } = [];
    public bool LinkToNext { get; set; }
    public string Description { get; set; } = "";

    public PacenoteCall Copy() => new()
    {
        DistanceM = DistanceM, LengthM = LengthM, Tokens = [.. Tokens], LinkToNext = LinkToNext, Description = Description,
    };

    public bool SameAs(PacenoteCall o) =>
        DistanceM.Equals(o.DistanceM) && LengthM.Equals(o.LengthM) && LinkToNext == o.LinkToNext &&
        Description == o.Description && Tokens.SequenceEqual(o.Tokens);
}

/// <summary>A layout of your edited notes for one stage's table, kept by the launcher (pacenotes\&lt;table&gt;.json for
/// the first unnamed one, &lt;table&gt;~&lt;name&gt;.json for named ones). A table can have several layouts; at most one is
/// switched on (put in the game).</summary>
public sealed class PacenoteEdit
{
    /// <summary>The layout's name ("" = the unnamed layout of older launchers, shown as "My notes").</summary>
    public string Name { get; set; } = "";
    /// <summary>The table's package path (/Game/Data/Pacenote/Tables/DT_PacenoteBolleneCut1Forward).</summary>
    public string Table { get; set; } = "";
    /// <summary>The stage it was edited from (DT_TracksVariants row), for the list.</summary>
    public string Variant { get; set; } = "";
    /// <summary>The game build the stock table was read from.</summary>
    public string BuildId { get; set; } = "";
    /// <summary>Off: kept, not put in the game.</summary>
    public bool Enabled { get; set; } = true;
    public DateTime Saved { get; set; }
    public List<PacenoteCall> Calls { get; set; } = [];
}

/// <summary>Your edited pacenotes on disk, and the checks before one goes in the game.</summary>
public static class PacenoteEdits
{
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "pacenotes");

    /// <summary>The launcher's container with the edited tables (in ~mods, its own folder; it loads after the game).</summary>
    public const string Folder = "AcrLauncher Pacenotes";
    public const string Stem = "AcrLauncherPacenotes_9_P";
    public static string ModDir(GameInstall game) => Path.Combine(game.ModsDir, Folder);
    public static bool IsOwn(PakMod m) => m.Name.Equals(Stem, StringComparison.OrdinalIgnoreCase);

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    /// <summary>DT_PacenoteBolleneCut1Forward (the file name of the table's path).</summary>
    public static string TableName(string table) => table.Split('/')[^1].Split('.')[0];

    /// <summary>The name shown for a layout (the unnamed one is "My notes").</summary>
    public static string DisplayName(string name) => name.Length == 0 ? L.T("My notes") : name;

    static string FileFor(string table, string name, string? dir)
    {
        var safe = new string(name.Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) || c == '~' ? '_' : c).ToArray());
        return Path.Combine(dir ?? Dir, TableName(table) + (safe.Length == 0 ? "" : "~" + safe) + ".json");
    }

    /// <summary>A table's layout by name ("" = the unnamed one).</summary>
    public static PacenoteEdit? Load(string table, string name, string? dir = null)
    {
        var f = FileFor(table, name, dir);
        try { return File.Exists(f) ? JsonSerializer.Deserialize<PacenoteEdit>(File.ReadAllText(f)) : null; }
        catch (Exception ex) when (ex is IOException or JsonException) { return null; }
    }

    /// <summary>All the layouts of one table, by name.</summary>
    public static List<PacenoteEdit> Layouts(string table, string? dir = null) =>
        All(dir).Where(e => e.Table.Equals(table, StringComparison.OrdinalIgnoreCase))
            .OrderBy(e => e.Name.Length == 0 ? 0 : 1).ThenBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();

    /// <summary>The layout of a table that is switched on, if any.</summary>
    public static PacenoteEdit? Active(string table, string? dir = null) => Layouts(table, dir).FirstOrDefault(e => e.Enabled);

    /// <summary>Switches one layout on and the table's other layouts off (null: all off).</summary>
    public static void SetActive(string table, string? name, string? dir = null)
    {
        foreach (var e in Layouts(table, dir))
        {
            var on = name != null && e.Name.Equals(name, StringComparison.CurrentCultureIgnoreCase);
            if (e.Enabled == on) continue;
            e.Enabled = on;
            Write(e, dir);
        }
    }

    public static List<PacenoteEdit> All(string? dir = null)
    {
        dir ??= Dir;
        var list = new List<PacenoteEdit>();
        if (!Directory.Exists(dir)) return list;
        foreach (var f in Directory.EnumerateFiles(dir, "DT_*.json"))
            try { if (JsonSerializer.Deserialize<PacenoteEdit>(File.ReadAllText(f)) is { } e) list.Add(e); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        return list.OrderBy(e => TableName(e.Table), StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static void Save(PacenoteEdit e, string? dir = null)
    {
        e.Saved = DateTime.Now;
        Write(e, dir);
    }

    /// <summary>Writes a layout without touching its save time (switching it on or off).</summary>
    static void Write(PacenoteEdit e, string? dir)
    {
        dir ??= Dir;
        Directory.CreateDirectory(dir);
        var f = FileFor(e.Table, e.Name, dir);
        var tmp = f + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(e, Json));
        File.Move(tmp, f, true);
    }

    public static void Delete(string table, string name, string? dir = null)
    {
        try { File.Delete(FileFor(table, name, dir)); } catch (IOException) { }
    }

    /// <summary>What goes in the game: per table, its switched-on layout (the latest saved if several are on).</summary>
    public static List<PacenoteEdit> ForGame(IEnumerable<PacenoteEdit> all) =>
        all.Where(e => e.Enabled && e.Calls.Count > 0).GroupBy(e => e.Table, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.OrderByDescending(e => e.Saved).First()).ToList();

    /// <summary>What's wrong with a set of calls for the game, or null when it's fine. Calls must be in road order, on
    /// the road (0 … its length when known) and say something the game knows.</summary>
    /// <summary>A call's number as the list shows it (0000 is the first).</summary>
    static string No(int i) => i.ToString("D4");

    public static string? Problem(IReadOnlyList<PacenoteCall> calls, ISet<string> tokens, double? roadLengthM = null)
    {
        if (calls.Count == 0) return L.T("A stage needs at least one call.");
        for (var i = 0; i < calls.Count; i++)
        {
            var c = calls[i];
            if (float.IsNaN(c.DistanceM) || c.DistanceM < 0) return L.F("Call {0} is before the start of the road.", No(i));
            if (roadLengthM is { } len && c.DistanceM > len + 1) return L.F("Call {0} is past the end of the road.", No(i));
            if (float.IsNaN(c.LengthM) || c.LengthM < 0) return L.F("Call {0} has a negative length.", No(i));
            if (c.Tokens.Count == 0) return L.F("Call {0} says nothing.", No(i));
            if (c.Tokens.FirstOrDefault(t => !tokens.Contains(t)) is { } bad) return L.F("Call {0}: the game has no word \"{1}\".", No(i), bad);
            if (i > 0 && c.DistanceM < calls[i - 1].DistanceM) return L.F("Call {0} is before call {1}: keep them in road order.", No(i), No(i - 1));
        }
        return null;
    }
}
