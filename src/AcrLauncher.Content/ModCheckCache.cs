using System.Text;
using System.Text.Json;
using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>
/// The last mod check's answers, kept on disk: the same mods, game and launcher give the same ones, so a start with nothing
/// changed reads them (a millisecond) instead of opening every mod (0.7 s for 48). A mod is checked with the others that
/// are on, so any change of any of them asks for a new check of all.
/// </summary>
public static class ModCheckCache
{
    public sealed class File
    {
        public string Key { get; set; } = "";
        public Dictionary<string, List<CheckItem>> Checks { get; set; } = [];
    }

    /// <summary>Where it is kept (tests point it elsewhere); safe to delete.</summary>
    public static string Path { get; set; } = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(ContentPaths.ImageCache)!, "mod-checks.json");

    /// <summary>The kept answers when they are for this key, else <paramref name="run"/>'s, kept.</summary>
    public static Dictionary<string, ModCheck> Get(string key, Func<Dictionary<string, ModCheck>> run)
    {
        try
        {
            if (System.IO.File.Exists(Path) && JsonSerializer.Deserialize(System.IO.File.ReadAllText(Path), ContentJson.Default.ModCheckFile) is { } kept && kept.Key == key)
                return kept.Checks.ToDictionary(kv => kv.Key, kv => new ModCheck(kv.Value), StringComparer.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { /* checked again */ }
        var checks = run();
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);
            var tmp = Path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            System.IO.File.WriteAllText(tmp, JsonSerializer.Serialize(new File { Key = key, Checks = checks.ToDictionary(kv => kv.Key, kv => kv.Value.Items.ToList()) }, ContentJson.Default.ModCheckFile));
            System.IO.File.Move(tmp, Path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* checked again next time */ }
        return checks;
    }

    /// <summary>Everything the answers depend on: this very build of the checks, the language, the game and its mappings, the
    /// mods' files and whether they are on, the sound banks, what the mod fixes and the table merge recorded.</summary>
    public static string KeyOf(GameInstall game, string usmap, IReadOnlyList<PakMod> mods)
    {
        var s = new StringBuilder();
        s.Append(typeof(ModChecks).Module.ModuleVersionId).Append('|').Append(L.Language).Append('|').Append(game.BuildId).Append('\n');
        Stamp(usmap); Stamp(ModFixes.StatePath); Stamp(TableMods.StatePath);
        foreach (var m in mods)
        {
            s.Append(m.Id).Append('|').Append(m.Enabled).Append('\n');
            foreach (var f in m.Files) Stamp(f);
        }
        var banks = System.IO.Path.Combine(game.PaksDir, "..", "FMod");
        if (Directory.Exists(banks))
            foreach (var b in Directory.EnumerateFiles(banks, "*.bank", SearchOption.AllDirectories).Order(StringComparer.OrdinalIgnoreCase)) s.Append(b).Append('\n');
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(s.ToString())));

        void Stamp(string file)
        {
            var fi = new FileInfo(file);
            s.Append(file).Append('|').Append(fi.Exists ? $"{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : "-").Append('\n');
        }
    }
}
