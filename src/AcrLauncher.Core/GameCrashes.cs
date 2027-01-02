using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>What the game itself wrote about its crashes (<c>Saved\Crashes\*\CrashContext.runtime-xml</c>), for the problem
/// report: the last one in full, the others of the week in a line each. Only the fields named here are copied: the file
/// also holds the player's account and PC ids, and the memory dump beside it is never read.</summary>
public static class GameCrashes
{
    static readonly string[] Fields =
    [
        "CrashType", "ErrorMessage", "IsAssert", "IsEnsure", "IsStall", "SecondsSinceStart", "EngineVersion",
        "PlatformFullName", "PlatformIsRunningWine", "Misc.CPUBrand", "MemoryStats.TotalPhysicalGB", "MemoryStats.bIsOOM",
        "Misc.PrimaryGPUBrand", "RHI.AdapterName", "RHI.UserDriverVersion", "RHI.DriverDate", "RHI.DriverDenylisted", "RHI.RHIName", "RHI.FeatureLevel",
    ];

    /// <param name="dir">the game's Crashes folder.</param>
    /// <returns>Empty when the game wrote none down these last 7 days.</returns>
    public static string Read(string dir, DateTime? now = null)
    {
        try
        {
            if (!Directory.Exists(dir)) return "";
            var since = (now ?? DateTime.Now).AddDays(-7);
            var files = new DirectoryInfo(dir).EnumerateDirectories()
                .Select(d => new FileInfo(Path.Combine(d.FullName, "CrashContext.runtime-xml")))
                .Where(f => f.Exists && f.LastWriteTime >= since).OrderByDescending(f => f.LastWriteTime).ToList();
            var sb = new StringBuilder();
            foreach (var (f, i) in files.Take(10).Select((f, i) => (f, i)))
            {
                string xml;
                try { xml = File.ReadAllText(f.FullName); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
                if (sb.Length == 0) sb.AppendLine($"The game's crashes these last 7 days: {files.Count}").AppendLine();
                sb.AppendLine($"{f.LastWriteTime:yyyy-MM-dd HH:mm:ss}  {Field(xml, "ErrorMessage")}");
                if (i > 0) continue;
                foreach (var name in Fields)
                    if (Field(xml, name) is { Length: > 0 } v) sb.AppendLine($"  {name}: {v}");
                sb.AppendLine("  Call stack:");
                foreach (var line in Field(xml, "PCallStack").Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Take(80))
                    sb.AppendLine("    " + line);
                sb.AppendLine();
            }
            return sb.ToString();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    // by hand: the game's file isn't always valid XML
    static string Field(string xml, string name)
    {
        var m = Regex.Match(xml, $"<{Regex.Escape(name)}>(.*?)</{Regex.Escape(name)}>", RegexOptions.Singleline);
        return m.Success ? WebUtility.HtmlDecode(m.Groups[1].Value).Trim() : "";
    }
}
