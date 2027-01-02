using System.IO.Compression;
using System.Text;

namespace AcrLauncher.Core;

/// <summary>
/// "Report a problem": one zip with what a bug report needs, made on the player's PC. It goes to the launcher's team
/// (<see cref="SendAsync"/>) or stays with the player, as they choose: nothing is sent by itself. The launcher's version, Windows, the game's build and folder, the mod lists, the launcher's logs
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
    /// <param name="name">the player's Discord name, if they gave one (first line of summary.txt).</param>
    public static string Make(GameInstall? game, LauncherSettings? settings, string? note = null, string? outDir = null, string? name = null)
    {
        outDir ??= Dir;
        Directory.CreateDirectory(outDir);
        var path = Path.Combine(outDir, $"AcrLauncher-report-{DateTime.Now:yyyyMMdd-HHmmss}.zip");
        using (var zip = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            Add(zip, "summary.txt", Summary(game, settings, note), From(name));
            foreach (var f in (string[])[.. ActionLog.Files, "errors.log", "mod_fixes_report.txt", "mod_fixes.json", "tables_merge_report.txt", "tables_merge.json", "startup.log"])
                AddFile(zip, Path.Combine(LocalData, f), "launcher/" + f);
            if (CrashWatch.WindowsEvents() is { Length: > 0 } crashes) Add(zip, "windows/crashes.txt", crashes);
            if (GameCrashes.Read(Path.Combine(GameInstall.SavedDir, "Crashes")) is { Length: > 0 } gameCrashes) Add(zip, "game/crashes.txt", gameCrashes);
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

    /// <summary>The server that takes reports: a fixed address, a crash can come before the mod list.</summary>
    static string Server
    {
        get
        {
#if DEBUG
            if (Environment.GetEnvironmentVariable("ACRL_REPORT_SERVER") is { Length: > 0 } test) return test; // one on this PC, to try it out
#endif
            return "https://acr-mod-library.acrlauncher.workers.dev";
        }
    }

    /// <summary>Sends a report's zip to the launcher's team; its number, or why it wasn't taken.</summary>
    public static async Task<(string? Id, string? Error)> SendAsync(string zip, string note, bool afterCrash, CancellationToken ct, HttpMessageHandler? handler = null, string? name = null)
    {
        try
        {
            using var http = ModLibraryService.Client(handler);
            http.Timeout = TimeSpan.FromSeconds(90); // a slow line
            using var content = new ByteArrayContent(await File.ReadAllBytesAsync(zip, ct));
            content.Headers.ContentType = new("application/zip");
            using var q = new HttpRequestMessage(HttpMethod.Post, ModLibraryService.Address(Server, "v1/report")) { Content = content };
            q.Headers.Add("x-launcher-version", UpdateCheck.Current);
            q.Headers.Add("x-report-note", Uri.EscapeDataString((From(name) + Anonymize(note.Trim())).ReplaceLineEndings("\n").Trim()));
            if (afterCrash) q.Headers.Add("x-report-crash", "1");
            using var r = await http.SendAsync(q, ct);
            if (r.StatusCode == System.Net.HttpStatusCode.TooManyRequests) return (null, L.T("Too many requests: try again later."));
            if (r.StatusCode is System.Net.HttpStatusCode.ServiceUnavailable or System.Net.HttpStatusCode.NotFound) return (null, L.T("reports aren't open at the moment."));
            if (!r.IsSuccessStatusCode) return (null, $"{(int)r.StatusCode} {r.StatusCode}");
            using var answer = System.Text.Json.JsonDocument.Parse(await r.Content.ReadAsStringAsync(ct));
            return (answer.RootElement.GetProperty("id").GetString(), null);
        }
        catch (Exception e) when (e is HttpRequestException or IOException or System.Text.Json.JsonException or KeyNotFoundException or InvalidOperationException
                                  || e is TaskCanceledException && !ct.IsCancellationRequested) { return (null, e.Message); }
    }

    /// <summary>The processor and whether it has AVX2, which the Oodle the launcher downloads needs.</summary>
    public static string Processor()
    {
        string? name = null;
        try
        {
            if (OperatingSystem.IsWindows())
                name = Microsoft.Win32.Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", null) as string;
            else if (File.Exists("/proc/cpuinfo"))
                name = File.ReadLines("/proc/cpuinfo").FirstOrDefault(l => l.StartsWith("model name", StringComparison.Ordinal))?.Split(':', 2)[^1];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        return $"{name?.Trim() ?? "?"}, AVX2 {(System.Runtime.Intrinsics.X86.Avx2.IsSupported ? "yes" : "no")}";
    }

    static string Summary(GameInstall? game, LauncherSettings? settings, string? note)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"ACR Launcher {UpdateCheck.Current}");
        sb.AppendLine($"Made {DateTime.Now:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"{SystemName()} ({(Environment.Is64BitOperatingSystem ? "64" : "32")}-bit), .NET {Environment.Version}, {Environment.ProcessorCount} threads, {GC.GetGCMemoryInfo().TotalAvailableMemoryBytes >> 30} GB");
        sb.AppendLine($"Processor: {Processor()}");
        sb.AppendLine($"Language: {L.Language}");
        if (!string.IsNullOrWhiteSpace(note)) { sb.AppendLine(); sb.AppendLine("What happened:"); sb.AppendLine(note.Trim()); }
        sb.AppendLine();
        if (game == null) { sb.AppendLine("Game: not found"); return sb.ToString(); }
        sb.AppendLine($"Game: {game.Root}");
        sb.AppendLine($"Drive: {DriveKind(game.Root)}");
        sb.AppendLine($"Build: {game.BuildId ?? "?"}");
        if (!OperatingSystem.IsWindows()) sb.AppendLine($"Proton: {ProtonVersion(GameFolders.Prefix) ?? "no prefix yet"} ({GameFolders.Prefix})");
        sb.AppendLine($"Running: {GameProcess.IsRunning()}");
        sb.AppendLine($"Last car selected in the game: {LastCar.Read() ?? "?"}"); // one whose mod is gone empties the game's menu
        sb.AppendLine($"Car the game's menu shows: {LastCar.ReadMenu() ?? "?"}");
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

    /// <summary>The kind of drive a folder is on, and its room: exFAT and FAT32 can't hard-link, so the launcher's work
    /// files are copies there.</summary>
    internal static string DriveKind(string folder)
    {
        try
        {
            // on Linux the deepest mount the folder is in
            var d = OperatingSystem.IsWindows() ? new DriveInfo(Path.GetPathRoot(Path.GetFullPath(folder))!)
                : DriveInfo.GetDrives().Where(x => (Path.GetFullPath(folder) + "/").StartsWith(x.Name.TrimEnd('/') + "/", StringComparison.Ordinal)).MaxBy(x => x.Name.Length)!;
            return $"{d.DriveFormat}, {d.DriveType}, {d.AvailableFreeSpace >> 30} GB free of {d.TotalSize >> 30} GB";
        }
        catch (Exception e) { return $"? ({e.GetType().Name})"; }
    }

    /// <summary>"Windows 10.0.22631", or on Linux the distribution and the kernel.</summary>
    static string SystemName()
    {
        if (OperatingSystem.IsWindows()) return $"Windows {Environment.OSVersion.Version}";
        string? distro = null;
        try { distro = DistroName(File.ReadAllText("/etc/os-release")); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return $"{distro ?? "Linux"}, kernel {Environment.OSVersion.Version}";
    }

    internal static string? DistroName(string osRelease) =>
        osRelease.Split('\n').FirstOrDefault(l => l.StartsWith("PRETTY_NAME=", StringComparison.Ordinal)) is { } l ? l["PRETTY_NAME=".Length..].Trim().Trim('"') : null;

    /// <summary>The Proton that last ran the game: it writes its version beside the prefix.</summary>
    internal static string? ProtonVersion(string? prefix)
    {
        try { return prefix != null && Path.GetDirectoryName(prefix) is { } dir ? File.ReadAllText(Path.Combine(dir, "version")).Trim() : null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>"From: name" and an empty line, or nothing. Kept as typed: a Discord name that is also the Windows user name
    /// would be taken out with it.</summary>
    static string From(string? name)
    {
        name = string.Join(' ', (name ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return name.Length == 0 ? "" : $"From: {name[..Math.Min(40, name.Length)]}\n\n";
    }

    static void Add(ZipArchive zip, string name, string text, string asIs = "")
    {
        var e = zip.CreateEntry(name, CompressionLevel.Optimal);
        using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
        w.Write(asIs + Anonymize(text));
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
    public static string Anonymize(string text) =>
        Anonymize(text, Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Environment.UserName);

    internal static string Anonymize(string text, string profile, string user)
    {
        // also the way JSON files write them: "\\" for "\", and "\u00E9" for "é" (the launcher's own files)
        static string Json(string s) => System.Text.Json.JsonEncodedText.Encode(s).ToString();
        var slashes = profile.Replace('\\', '/');
        if (profile.Length > 3)
            foreach (var p in new[] { profile, slashes, profile.Replace("\\", "\\\\"), Json(profile), Json(slashes) }.Distinct())
                text = text.Replace(p, "%USERPROFILE%", StringComparison.OrdinalIgnoreCase);
        if (user.Length >= 3)
            foreach (var u in new[] { user, Json(user) }.Distinct())
                text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<![A-Za-z0-9])" + System.Text.RegularExpressions.Regex.Escape(u) + @"(?![A-Za-z0-9])",
                    "<user>", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        // Steam accounts, and this launcher's number for the mod ratings
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?<!\d)7656119\d{10}(?!\d)", "<steam id>");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(""CatalogVoter""\s*:\s*"")[^""]*", "$1");
        return text;
    }
}
