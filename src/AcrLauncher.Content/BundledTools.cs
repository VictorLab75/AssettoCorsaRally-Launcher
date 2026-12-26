using System.Reflection;
using System.Security.Cryptography;
using System.Text.Json;

namespace AcrLauncher.Content;

/// <summary>
/// The launcher carries acr-mappings.exe inside itself and writes it to tools\ next to the launcher on first start,
/// so it is an ordinary file the user can see and replace. Rules:
/// <list type="bullet">
/// <item>missing: written;</item>
/// <item>same as the bundled one: left alone;</item>
/// <item>written by the launcher earlier and untouched since, but the bundle is newer: replaced;</item>
/// <item>anything else (the user put their own build there): never overwritten.</item>
/// </list>
/// If the launcher's folder is not writable (e.g. Program Files), %LOCALAPPDATA%\AcrLauncher\tools is used instead.
/// </summary>
public static class BundledTools
{
    const string ExeResource = "bundled/acr-mappings.exe";
    const string Prefix = "bundled/acr-mappings.";
    /// <summary>Remembers what the launcher wrote, to tell its own copy from one the user put there.</summary>
    public const string StateFile = "acr-mappings.bundled.json";

    public static string AppToolsDir => Path.Combine(AppContext.BaseDirectory, "tools");
    public static string StoreToolsDir => Path.Combine(ToolsLocator.StoreDir, "tools");

    static readonly Lazy<string?> Placed = new(() =>
    {
        try { return Place(); } catch { return null; } // never let this stop the launcher
    });

    /// <summary>Puts the bundled tool in place once per process; returns where it is (null: nothing bundled / no place).</summary>
    public static string? EnsurePlaced() => Placed.Value;

    public static bool HasBundle => typeof(BundledTools).Assembly.GetManifestResourceInfo(ExeResource) != null;

    /// <summary>Whether the build had an acr-mappings file available to embed.</summary>
    public const bool BuildExpectsBundle =
#if ACR_MAPPINGS_BUNDLED
        true;
#else
        false;
#endif

    static string? Place()
    {
        var asm = typeof(BundledTools).Assembly;
        if (asm.GetManifestResourceInfo(ExeResource) == null) return null;
        byte[] Read(string name) { using var s = asm.GetManifestResourceStream(name)!; using var m = new MemoryStream(); s.CopyTo(m); return m.ToArray(); }

        var exe = Read(ExeResource);
        var extras = asm.GetManifestResourceNames()
            .Where(n => n.StartsWith(Prefix) && n != ExeResource)
            .ToDictionary(n => "acr-mappings." + n[Prefix.Length..], Read);
        foreach (var dir in new[] { AppToolsDir, StoreToolsDir })
            if (PlaceIn(dir, exe, extras) is { } placed) return placed;
        return null;
    }

    public enum Outcome { Written, Replaced, AlreadyCurrent, KeptUsersCopy, NotWritable }

    /// <summary>Writes (or keeps) the tool in <paramref name="dir"/>; returns its path, or null if the folder can't be written.</summary>
    public static string? PlaceIn(string dir, byte[] exe, IReadOnlyDictionary<string, byte[]>? extras = null) =>
        PlaceIn(dir, exe, extras, out _);

    public static string? PlaceIn(string dir, byte[] exe, IReadOnlyDictionary<string, byte[]>? extras, out Outcome outcome)
    {
        var target = Path.Combine(dir, MappingsMaker.ToolExe);
        var state = Path.Combine(dir, StateFile);
        var bundled = Hash(exe);
        try
        {
            if (File.Exists(target))
            {
                var current = Hash(File.ReadAllBytes(target));
                if (current == bundled) { outcome = Outcome.AlreadyCurrent; return target; }
                if (current != ReadState(state)) { outcome = Outcome.KeptUsersCopy; return target; }
                outcome = Outcome.Replaced;
            }
            else outcome = Outcome.Written;

            Directory.CreateDirectory(dir);
            var tmp = target + ".new";
            File.WriteAllBytes(tmp, exe);
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(tmp, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute |
                                          UnixFileMode.GroupRead | UnixFileMode.GroupExecute |
                                          UnixFileMode.OtherRead | UnixFileMode.OtherExecute);
            File.Move(tmp, target, overwrite: true);
            File.WriteAllText(state, JsonSerializer.Serialize(new { sha256 = bundled, writtenAt = DateTime.UtcNow }));
            foreach (var (name, bytes) in extras ?? new Dictionary<string, byte[]>())
            {
                var p = Path.Combine(dir, name);
                if (!File.Exists(p)) File.WriteAllBytes(p, bytes);
            }
            return target;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            // Not writable, or the old copy is running right now: use what is there if anything.
            outcome = Outcome.NotWritable;
            return File.Exists(target) ? target : null;
        }
    }

    static string? ReadState(string path)
    {
        try { return JsonDocument.Parse(File.ReadAllText(path)).RootElement.GetProperty("sha256").GetString(); }
        catch { return null; }
    }

    static string Hash(byte[] b) => Convert.ToHexString(SHA256.HashData(b));
}
