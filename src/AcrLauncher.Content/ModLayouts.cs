using System.Security.Cryptography;
using System.Text;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// What a mod's packages were read with, so that the next check (a game update) only reads what may read differently.
/// A package reads the same way when the layouts of its classes are the same. Those layouts come from the mappings (the
/// game's native classes, structs and enums: hashed by <see cref="UsmapLayouts"/>) and from blueprint packages
/// UAssetAPI reads beside it (the mod's own: same mod file, same bytes; the game's: hashed). A stage's world partition
/// maps are made of game blueprint actors: their check took minutes, and after most updates it isn't needed.
/// Kept per mod in %LOCALAPPDATA%\AcrLauncher\fix_layouts (not in the fix state the launcher reads at every start).
/// </summary>
public sealed class ModLayouts
{
    /// <summary>Raised when what's recorded changes meaning: older records are ignored.</summary>
    public const int RecordVersion = 2;

    /// <summary>In <see cref="Packages"/>: read again at every check (a material instance with shaders of its own:
    /// they follow every build; a package that didn't read exactly; one retoc couldn't unpack).</summary>
    public const int Reread = -1;
    /// <summary>In <see cref="Packages"/>: left unchecked for its size.</summary>
    public const int TooLarge = -2;

    /// <summary>A layout several packages share: the natives they're made of (blueprints followed down to them).</summary>
    public sealed class LayoutSet
    {
        public List<string> Natives { get; set; } = [];
        public List<string> Enums { get; set; } = [];
        /// <summary>Their layout in the build's mappings (<see cref="NativeHashOf"/>).</summary>
        public string Hash { get; set; } = "";
        /// <summary>Made of blueprints too: read again when a game blueprint changed.</summary>
        public bool Blueprints { get; set; }
    }

    public int Version { get; set; } = RecordVersion;
    /// <summary>The check that wrote it (<see cref="AcrLauncher.Core.ModFixes.CheckVersion"/>).</summary>
    public int CheckVersion { get; set; }
    public string Build { get; set; } = "";
    /// <summary>The mod file it was made from (<see cref="AcrLauncher.Core.ModFixes.Fingerprint"/>): the same file
    /// lists the same packages in the same order.</summary>
    public string Fingerprint { get; set; } = "";
    public List<LayoutSet> Sets { get; set; } = [];
    /// <summary>Per package, in the mod's order: its index in <see cref="Sets"/>, or <see cref="Reread"/> / <see cref="TooLarge"/>.</summary>
    public List<int> Packages { get; set; } = [];
    /// <summary>The game blueprint packages unpacked beside the mod (rel → SHA-1 of .uasset and .uexp).</summary>
    public Dictionary<string, string> Parents { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Every package's export classes (the fix state's <c>Classes</c>).</summary>
    public List<string> Classes { get; set; } = [];

    /// <summary>Where the records live (a test build keeps its own beside its output).</summary>
    public static string DefaultDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "fix_layouts");

    static string PathFor(string dir, string modId) =>
        Path.Combine(dir, Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(modId.ToLowerInvariant())))[..16] + ".json");

    public static ModLayouts? Load(string dir, string modId)
    {
        try
        {
            var p = PathFor(dir, modId);
            if (!File.Exists(p)) return null;
            var r = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(p), ContentJson.Default.ModLayouts);
            return r is { Version: RecordVersion } ? r : null;
        }
        catch { return null; }
    }

    public void Save(string dir, string modId)
    {
        try
        {
            Directory.CreateDirectory(dir);
            File.WriteAllText(PathFor(dir, modId), System.Text.Json.JsonSerializer.Serialize(this, ContentJson.Default.ModLayouts));
        }
        catch { } // a record not kept: the next check reads everything
    }

    public static void Forget(string dir, string modId)
    {
        try { File.Delete(PathFor(dir, modId)); } catch { }
    }

    /// <summary>
    /// The native names a set of classes is laid out with, as read (<paramref name="u"/> holds the blueprint layouts
    /// UAssetAPI pulled while reading): natives are named (their whole layout is in <see cref="NativeHash"/>),
    /// blueprints are followed to the natives they're made of.
    /// </summary>
    /// <returns>false when a name is in neither: the package's layout can't be told.</returns>
    public static bool AddNatives(Usmap u, IEnumerable<string> classes, HashSet<string> natives, HashSet<string> enums, out bool blueprints)
    {
        var ok = true;
        var bp = false;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        void Struct(string name)
        {
            if (!seen.Add(name)) return;
            if (!u.Schemas.TryGetValue(name, out var s)) { ok = false; return; }
            if (!s.FromAsset) { natives.Add(name); return; }
            bp = true;
            if (!string.IsNullOrEmpty(s.SuperType)) Struct(s.SuperType);
            foreach (var p in s.Properties.Values) Type(p.PropertyData);
        }
        void Type(UsmapPropertyData d)
        {
            switch (d)
            {
                case UsmapStructData sd: Struct(sd.StructType); break;
                case UsmapArrayData ad: Type(ad.InnerType); break;
                case UsmapMapData md: Type(md.InnerType); Type(md.ValueType); break;
                case UsmapEnumData ed:
                    if (ed.InnerType != null) Type(ed.InnerType);
                    enums.Add(ed.Name);
                    break;
            }
        }
        foreach (var c in classes) Struct(c);
        blueprints = bp;
        return ok;
    }

    /// <summary>The packages that read as at the last check, by index in the mod's order (the record says which).</summary>
    /// <param name="parentsSame">the game blueprints unpacked beside the mod are byte for byte the ones recorded.</param>
    public bool[] Same(Usmap now, bool parentsSame)
    {
        var ok = Sets.Select(s => (parentsSame || !s.Blueprints) && NativeHashOf(now, s.Natives, s.Enums) == s.Hash).ToArray();
        return Packages.Select(k => k >= 0 && k < ok.Length && ok[k]).ToArray();
    }

    /// <summary>Puts packages with the same layout in one <see cref="LayoutSet"/>.</summary>
    public sealed class Builder(Usmap mappings)
    {
        readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
        public List<LayoutSet> Sets { get; } = [];

        /// <returns>the set's index, or <see cref="Reread"/> when a native isn't in the mappings.</returns>
        public int Add(IEnumerable<string> natives, IEnumerable<string> enums, bool blueprints)
        {
            var n = natives.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var e = enums.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToList();
            var key = string.Join(",", n) + "|" + string.Join(",", e) + "|" + blueprints;
            if (_ids.TryGetValue(key, out var id)) return id;
            if (NativeHashOf(mappings, n, e) is not { } h) return _ids[key] = Reread;
            Sets.Add(new LayoutSet { Natives = n, Enums = e, Hash = h, Blueprints = blueprints });
            return _ids[key] = Sets.Count - 1;
        }
    }

    /// <summary>The natives' and enums' layout in a build's mappings; null when one isn't there.</summary>
    public static string? NativeHashOf(Usmap u, IEnumerable<string> natives, IEnumerable<string> enums)
    {
        if (UsmapLayouts.Hash(u, natives) is not { } h) return null;
        var sb = new StringBuilder(h);
        foreach (var e in enums.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal))
        {
            sb.Append('\n').Append(e).Append('=');
            // an enum a blueprint defines isn't in the mappings: its values are in the blueprint's own package
            if (u.EnumMap != null && u.EnumMap.TryGetValue(e, out var en)) sb.Append(string.Join(",", en.Values.Select(kv => kv.Key + ":" + kv.Value)));
        }
        return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
    }

    /// <summary>A package's bytes (.uasset and .uexp), or null when it isn't there.</summary>
    public static string? FileHash(string uasset)
    {
        if (!File.Exists(uasset)) return null;
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
        sha.AppendData(File.ReadAllBytes(uasset));
        var x = Path.ChangeExtension(uasset, ".uexp");
        if (File.Exists(x)) sha.AppendData(File.ReadAllBytes(x));
        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
