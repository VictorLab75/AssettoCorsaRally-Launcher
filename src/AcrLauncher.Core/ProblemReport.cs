using System.IO.Compression;
using System.Text;

namespace AcrLauncher.Core;

/// <summary>
/// "Report a problem": one zip with what a bug report needs, made on the player's PC and handed to them (nothing is
/// sent anywhere). The launcher's version, Windows, the game's build and folder, the mod lists, the launcher's logs
/// and reports, and the end of the game's and UE4SS's logs. The Windows user name is replaced by &lt;user&gt; in every
/// text that goes in.
/// </summary>
public static class ProblemReport
{
    public static string Dir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "reports");

    static string LocalData => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher");

    /// <summary>Makes the zip; returns its path.</summary>
    /// <param name="note">what the player wrote, if anything (goes in summary.txt).</param>
    public static string Make(GameInstall? game, LauncherSettings? settings, string? note = null, string? outDir = null)
    {
        outDir ??= Dir;
        Directory.CreateDirectory(outDir);
        var path = Path.Combine(outDir, $"AcrLauncher-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Add(zip, "summary.txt", Summary(game, settings, note));
            foreach (var f in new[] { "errors.log", "mod_fixes_report.txt", "mod_fixes.json", "tables_merge_report.txt", "tables_merge.json", "startup.log" })
                AddFile(zip, Path.Combine(LocalData, f), "launcher/" + f);
            AddFile(zip, settings?.FilePath ?? LauncherSettings.DefaultPath, "launcher/settings.json");
            AddFile(zip, QuickLaunch.LogPath, "launcher/quicklaunch.log");
            AddFile(zip, QuickLaunch.RequestPath, "launcher/quicklaunch.txt");
            AddFile(zip, Path.Combine(GameInstall.SavedDir, "Logs", "acr.log"), "game/acr.log", tailBytes: 2_000_000);
            if (game != null)
            {
                AddFile(zip, Path.Combine(game.Ue4ssDir, "UE4SS.log"), "game/UE4SS.log", tailBytes: 1_000_000);
                AddFile(zip, Ue4ssMods.ModsTxt(game), "game/ue4ss-mods.txt");
            }
        }
        // older reports pile up otherwise: the last ten are kept
        foreach (var old in Directory.EnumerateFiles(outDir, "AcrLauncher-report-*.zip").OrderByDescending(f => f).Skip(10))
            try { File.Delete(old); } catch { }
        return path;
    }

    static string Summary(GameInstall? game, LauncherSettings? settings, string? note)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ACR Launcher {UpdateCheck.Current}");
        sb.AppendLine($"Made {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version} ({(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit), .NET {Environment.Version}, {Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30} GB");
        sb.AppendLine($"Language: {L.Language}");
        if (!string.IsNullOrWhiteSpace(note)) { sb.AppendLine(); sb.AppendLine("What happened:"); sb.AppendLine(note.Trim()); }
        sb.AppendLine();
        if (game == null) { sb.AppendLine("Game: not found"); return sb.ToString(); }
        sb.AppendLine($"Game: {game.Root}");
        sb.AppendLine($"Build: {game.BuildId ?? "?"}");
        sb.AppendLine($"Running: {GameProcess.IsRunning()}");
        sb.AppendLine();
        try
        {
            var mods = ModScanner.ScanAll(game);
            sb.AppendLine($"Pak mods ({mods.Count(m => m.Enabled)} on of {mods.Count}):");
            foreach (var m in mods.OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase))
            {
                var utoc = m.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
                var when = utoc != null ? File.GetLastWriteTime(utoc).ToString("yyyy-MM-dd") : "";
                sb.AppendLine($"  [{(m.Enabled ? "on " : "off")}] {m.Id}  {m.SizeBytes / 1048576.0:0.0} MB  {when}" +
                              (m.Set.IsComplete ? "" : "  INCOMPLETE: missing " + string.Join(", ", m.Set.MissingParts())));
            }
        }
        catch (Exception ex) { sb.AppendLine($"Pak mods: couldn't be listed ({ex.Message})"); }
        sb.AppendLine();
        try
        {
            var ue = Ue4ssMods.List(game);
            sb.AppendLine(Directory.Exists(game.Ue4ssDir) ? $"UE4SS mods ({ue.Count(u => u.Enabled)} on of {ue.Count}):" : "UE4SS: not installed");
            foreach (var u in ue) sb.AppendLine($"  [{(u.Enabled ? "on " : "off")}] {u.Name}");
        }
        catch (Exception ex) { sb.AppendLine($"UE4SS mods: couldn't be listed ({ex.Message})"); }
        sb.AppendLine();
        try
        {
            var lv = Liveries.List();
            sb.AppendLine($"Your liveries: {lv.Count(l => l.Enabled)} on of {lv.Count}");
            foreach (var g in lv.GroupBy(l => l.Car)) sb.AppendLine($"  {g.Key}: {string.Join(", ", g.Select(l => l.Enabled ? l.Name : l.Name + " (off)"))}");
        }
        catch (Exception ex) { sb.AppendLine($"Liveries: couldn't be listed ({ex.Message})"); }
        if (settings != null)
        {
            sb.AppendLine();
            sb.AppendLine($"Experimental features: {(settings.ShowExperimental ? "on" : "off")}");
            sb.AppendLine($"Sort mods into folders: {(settings.SortModsIntoFolders ? "on" : "off")}");
            sb.AppendLine($"Mod profiles: {settings.ModProfiles.Count}");
        }
        return sb.ToString();
    }

    static void Add(ZipArchive zip, string name, string text)
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(Anonymize(text));
    }

    static void AddFile(ZipArchive zip, string file, string name, long tailBytes = 0)
    {
        try
        {
            if (!File.Exists(file)) return;
            // opened shared: the game and UE4SS keep their logs open while they run
            using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (tailBytes > 0 && fs.Length > tailBytes) fs.Seek(-tailBytes, SeekOrigin.End);
            using var r = new StreamReader(fs, Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            var text = r.ReadToEnd();
            if (tailBytes > 0 && fs.Length > tailBytes) text = "[… only the last part of the file …]\n" + text[(text.IndexOf('\n') + 1)..];
            Add(zip, name, text);
        }
        catch { /* a file that can't be read is left out */ }
    }

    /// <summary>The Windows user name and profile folder taken out of a text.</summary>
    public static string Anonymize(string text)
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (profile.Length > 3)
        {
            text = text.Replace(profile, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                       .Replace(profile.Replace('\\', '/'), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase)
                       .Replace(profile.Replace("\\", "\\\\"), "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        }
        var user = Environment.UserName;
        if (user.Length >= 3)
            text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<![A-Za-z0-9])" + System.Text.RegularExpressions.Regex.Escape(user) + @"(?![A-Za-z0-9])",
                "<user>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return text;
    }
}
