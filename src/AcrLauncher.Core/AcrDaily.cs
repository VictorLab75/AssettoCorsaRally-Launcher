using System.Text.Json;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>
/// ACR Daily (acrdaily.com), the online competitions app many players have beside the launcher. The two share the game's
/// UE4SS and its ~mods folder: this class tells what is ACR Daily's, so that the launcher leaves it alone. Read from its
/// public code, v0.2.31 and 0.2.31.6 (github.com/khanhonthetrack/acr-daily: client/acr_daily/modinstall.py, community.py, addmod.py).
/// Nothing of ACR Daily's is ever written here: its own program is asked to make its lists again (<see cref="RebuildAsync"/>).
/// </summary>
public static partial class AcrDaily
{
    /// <summary>In Win64\ue4ss while ACR Daily's game mod is in: what it installed, and whose UE4SS it found.</summary>
    public const string Ue4ssManifest = "ACRDaily-install.json";

    static string ManifestPath(GameInstall g) => Path.Combine(g.Win64Dir, "ue4ss", Ue4ssManifest);

    /// <summary>ACR Daily's game mod is in the game: it needs UE4SS, whoever installed that.</summary>
    public static bool UsesUe4ss(GameInstall g) => File.Exists(ManifestPath(g));

    /// <summary>ACR Daily installed the game's UE4SS. Before 0.2.31.6 it kept mods.txt to its own line, every few minutes: a mod
    /// is only sure to stay on with an enabled.txt (<see cref="Ue4ssMods.SetEnabled"/>).</summary>
    public static bool OwnsUe4ss(GameInstall g)
    {
        try
        {
            if (!UsesUe4ss(g)) return false;
            using var doc = JsonDocument.Parse(File.ReadAllText(ManifestPath(g)));
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("ue4ss", out var who)
                && who.ValueKind == JsonValueKind.String && who.GetString() == "ours";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return false; }
    }

    /// <summary>
    /// The paks ACR Daily put in ~mods, by name without extension: those its records there list (tracks, the player's own
    /// mods added through it, its rally school). It looks for them by name directly in ~mods, so they must stay there.
    /// </summary>
    public static HashSet<string> PakNames(GameInstall g)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!Directory.Exists(g.ModsDir)) return names;
        foreach (var file in Directory.EnumerateFiles(g.ModsDir, "*.json"))
        {
            var n = Path.GetFileName(file);
            if (!n.StartsWith("ACRDaily-", StringComparison.OrdinalIgnoreCase) && !n.Equals("SapporoTeineRallySchool.install.json", StringComparison.OrdinalIgnoreCase)) continue;
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(file));
                Collect(doc.RootElement, names);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
        }
        return names;
    }

    /// <summary>A pak ACR Daily makes on the PC, known by its name: its stage list, the stages built from .tcacr files,
    /// the remixed stages and their tables.</summary>
    public static bool IsMadeName(string pakName) => MadeName().IsMatch(pakName);

    [GeneratedRegex(@"^(zz_acrdaily_.+|zz_acrxs_tc_.+|pakchunk99-.+_Stagegen_\d+_P)$", RegexOptions.IgnoreCase)]
    private static partial Regex MadeName();

    /// <summary>ACR Daily's own merged tables: its stage list (_999_P) and its car list (_9000_P), directly in ~mods.</summary>
    public static bool IsList(string pakName) => ListName().IsMatch(pakName);
    [GeneratedRegex(@"^zz_acrdaily_(stage|car)list_\d+_P$", RegexOptions.IgnoreCase)]
    private static partial Regex ListName();

    /// <summary>The remixed stages and their tables: ACR Daily alone knows which of them are whole.</summary>
    public static bool IsRemix(string pakName) => RemixName().IsMatch(pakName);
    [GeneratedRegex(@"^pakchunk99-.+_Stagegen_\d+_P$", RegexOptions.IgnoreCase)]
    private static partial Regex RemixName();

    /// <summary>Its stage list is in the game (it makes one when two sets of stages or more are directly in ~mods).</summary>
    public static bool HasStageList(GameInstall g) =>
        Directory.Exists(g.ModsDir) && Directory.EnumerateFiles(g.ModsDir, "zz_acrdaily_stagelist_*_P.utoc").Any();

    /// <summary>The pak is where ACR Daily puts its own, directly in ~mods or in Paks: its stages are left to its list.</summary>
    public static bool Reads(PakMod m) => m.Folder is "" or ModScanner.PaksRootTag;

    // --- the program itself (its rebuild.py, 0.2.31.6) ---

    public const string RebuildFlag = "--rebuild-lists";

    /// <summary>An ACR Daily that shares the stage lists with the launcher: it takes <see cref="RebuildFlag"/>.</summary>
    public sealed record Program(string Exe, string Version);

    /// <summary>
    /// The ACR Daily on this PC, from the app.json it writes when it starts. Null: none, or one from before the lists were
    /// shared (it would only open its window, and would take the launcher's stage pak for another tool's and park it):
    /// the launcher then merges as if it weren't there. Windows only: under Proton the launcher can't start it.
    /// </summary>
    public static Program? Find()
    {
        if (TestAppFile.Value == null && !OperatingSystem.IsWindows()) return null;
        var file = TestAppFile.Value ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ACR Daily", "app.json");
        try
        {
            if (!File.Exists(file)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            string? Text(string name) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(name, out var v)
                && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            return Text("rebuildLists") == RebuildFlag && Text("exe") is { } exe && Path.IsPathFullyQualified(exe)
                && exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(exe) ? new Program(exe, Text("version") ?? "") : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }
    /// <summary>Tests: the app.json to read; the record goes beside it.</summary>
    internal static readonly AsyncLocal<string?> TestAppFile = new();

    /// <summary>What <see cref="RebuildFlag"/> answered, as its exit code.</summary>
    public enum Answer { Right = 0, Failed = 1, GameOpen = 2, Busy = 3, NoGame = 4 }

    /// <summary>Has ACR Daily make its lists right for the mods in the game now, and waits for it: under a second of work
    /// when nothing changed, else about a minute. A stop only ends the waiting: it finishes by itself, and writes nothing
    /// once the game runs.</summary>
    public static async Task<Answer> RebuildAsync(Program app, CancellationToken ct)
    {
        if (TestRebuild.Value is { } test) return test();
        try
        {
            using var p = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(app.Exe, RebuildFlag)
                { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Path.GetDirectoryName(app.Exe)! });
            if (p == null) return Answer.Failed;
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(TimeSpan.FromMinutes(12)); // an open ACR Daily is given 10 by its own command
            try { await p.WaitForExitAsync(limit.Token); }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Answer.Busy; }
            return Enum.IsDefined((Answer)p.ExitCode) ? (Answer)p.ExitCode : Answer.Failed;
        }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException) { return Answer.Failed; }
    }
    internal static readonly AsyncLocal<Func<Answer>?> TestRebuild = new();

    static string RecordPath => Path.Combine(Path.GetDirectoryName(TestAppFile.Value ?? TableMods.StatePath)!, "acr_daily_lists.txt");

    /// <summary>The mods in the game now, ACR Daily's lists and the launcher's paks with them.</summary>
    static string Print(GameInstall g, Program app)
    {
        var files = new[] { (Dir: g.PaksDir, SearchOption.TopDirectoryOnly), (Dir: g.ModsDir, SearchOption.AllDirectories) }
            .Where(d => Directory.Exists(d.Dir))
            .SelectMany(d => new DirectoryInfo(d.Dir).EnumerateFiles("*", d.Item2))
            .Where(f => f.Extension.ToLowerInvariant() is ".utoc" or ".ucas" or ".pak")
            .Select(f => $"{Path.GetRelativePath(g.PaksDir, f.FullName)}:{f.Length}:{f.LastWriteTimeUtc.Ticks}").Order(StringComparer.Ordinal);
        var text = string.Join("\n", files.Prepend($"{g.BuildId}|{app.Version}|{app.Exe}"));
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    static (Answer Answer, string Print)? LoadRecord()
    {
        try { return File.Exists(RecordPath) && File.ReadAllLines(RecordPath) is [var a, var p, ..] && Enum.TryParse<Answer>(a, out var x) ? (x, p) : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>Notes what ACR Daily answered for the mods as they are now.</summary>
    public static void Record(GameInstall g, Program app, Answer answer)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(RecordPath)!);
        File.WriteAllLines(RecordPath, [answer.ToString(), Print(g, app)]);
    }

    /// <summary>Something in the mods folder (or the game, or ACR Daily) changed since it last answered; the mods as they
    /// are now, to tell one ask from the next. Null: nothing to ask.</summary>
    public static string? ListsDue(GameInstall g)
    {
        try { return Find() is { } app && Print(g, app) is var now && LoadRecord()?.Print != now ? now : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>ACR Daily couldn't make its stage list (the tools it needs aren't there, say) and none is in the game: the
    /// launcher's stage tables then hold every stage, those directly in ~mods too.</summary>
    public static bool ListsFailed(GameInstall g) => !HasStageList(g) && LoadRecord()?.Answer is Answer.Failed or Answer.NoGame;

    /// <summary>The tables its stage list is made of (stagelist.py, TABLES).</summary>
    public static bool IsStageTable(string assetPath) => StageTables.Contains(assetPath);
    static readonly HashSet<string> StageTables = new(new[]
    {
        "Database/Main/Common/DT_Levels", "Database/Main/Common/DT_RallyWeekendCalendarPreset", "Database/Main/Common/DT_DataLayers",
        "Database/Main/TrackSelection/DT_Tracks", "Database/Main/TrackSelection/DT_TracksLocations",
        "Database/Main/TrackSelection/DT_TracksLocationsBackgrounds", "Database/Main/TrackSelection/DT_TracksLocationsLogos",
        "Database/Main/TrackSelection/DT_TracksTextures", "Database/Main/TrackSelection/DT_TracksVariants",
        "Database/Main/Customization/DT_StickersTrackLogos", "UI/Datatable/DT_LoadingScreen",
    }.Select(t => "acr/Content/Data/" + t), StringComparer.OrdinalIgnoreCase);

    /// <summary>Every container file named anywhere in a record (each record has its own layout).</summary>
    static void Collect(JsonElement e, HashSet<string> names)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                foreach (var p in e.EnumerateObject()) { Add(p.Name, names); Collect(p.Value, names); }
                break;
            case JsonValueKind.Array:
                foreach (var x in e.EnumerateArray()) Collect(x, names);
                break;
            case JsonValueKind.String:
                Add(e.GetString()!, names);
                break;
        }
    }

    static void Add(string s, HashSet<string> names)
    {
        var name = s[(s.LastIndexOfAny(['/', '\\']) + 1)..];
        foreach (var ext in PakSet.Extensions)
            if (name.Length > ext.Length && name.EndsWith(ext, StringComparison.OrdinalIgnoreCase)) names.Add(name[..^ext.Length]);
    }
}
