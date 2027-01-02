using System.Security.Cryptography;
using AcrLauncher.Core;
using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Material instances with switches of their own (bHasStaticPermutationResource) carry their compiled shader map in
/// the package, after the properties: which of the game's shaders they use, by hash. Mod containers ship no shader
/// code, so a mod's instances use the game's; after an update the hashes in a mod made for the older build point at
/// shaders the game no longer has, and the material shows the default grey. Every stock instance with the same parent,
/// switches and overrides carries the same shader map, byte for byte (it holds no reference into its package), so the
/// mod's instance gets the one of a stock instance set up the same way, in the current build. When the stock instances
/// set up that way don't all agree, or none is, the mod's is left as it is.
/// </summary>
internal sealed class MaterialShaders
{
    /// <summary>Per build: setup key → the stock instance carrying its shader map (null: the stock ones differ).</summary>
    static string IndexPath(string build) => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "shadermaps", build + ".json");

    /// <summary>Properties that don't go in the shader map: parameter values, references, bookkeeping.</summary>
    static readonly HashSet<string> NotInKey = new(StringComparer.Ordinal)
    {
        "ScalarParameterValues", "VectorParameterValues", "DoubleVectorParameterValues", "TextureParameterValues",
        "RuntimeVirtualTextureParameterValues", "SparseVolumeTextureParameterValues", "FontParameterValues",
        "TextureCollectionParameterValues", "ParameterCollectionParameterValues",
        "TextureStreamingData", "PhysMaterial", "PhysMaterialMask", "PhysicalMaterialMap", "AssetUserData",
        "bIncludedInBaseGame", "CachedReferencedTextures", "LightmassSettings", "bHasStaticPermutationResource",
    };

    public static NormalExport? Instance(UAsset a) => a.Exports.OfType<NormalExport>().FirstOrDefault(e =>
        e.GetExportClassType().ToString() == "MaterialInstanceConstant" &&
        e.Data.FirstOrDefault(p => p.Name.ToString() == "bHasStaticPermutationResource") is BoolPropertyData { Value: true } &&
        e.Extras is { Length: > 0 });

    /// <summary>The setup the shader map depends on: parent, switches, overrides (all but parameter values).</summary>
    public static string Key(UAsset a, NormalExport e) =>
        string.Join("|", e.Data.Where(p => !NotInKey.Contains(p.Name.ToString())).OrderBy(p => p.Name.ToString(), StringComparer.Ordinal)
            .Select(p => p.Name + "=" + Show(a, p)));

    static string Show(UAsset a, PropertyData p) => p switch
    {
        ObjectPropertyData o => PathOf(a, o.Value),
        StructPropertyData s => "{" + string.Join(",", s.Value.Select(v => v.Name + "=" + Show(a, v))) + "}",
        ArrayPropertyData ar => "[" + string.Join(",", ar.Value.Select(v => Show(a, v)).Order(StringComparer.Ordinal)) + "]",
        _ => StockCars.Scalar(p) ?? p.ToString() ?? "",
    };

    static string PathOf(UAsset a, FPackageIndex i)
    {
        if (i.IsImport())
        {
            var im = i.ToImport(a);
            return (im.OuterIndex.IsImport() ? PathOf(a, im.OuterIndex) + "." : "") + im.ObjectName;
        }
        return i.IsExport() ? "(own)" + i.ToExport(a).ObjectName : "null";
    }

    /// <summary>Whether a package (read for its header only) holds a material instance.</summary>
    public static bool MayHold(string file)
    {
        try
        {
            var a = new UAsset(file, EngineVersion.VER_UE5_6, null, CustomSerializationFlags.SkipParsingExports);
            return a.Imports.Any(im => im.ObjectName.ToString() == "MaterialInstanceConstant");
        }
        catch { return false; }
    }

    readonly Dictionary<string, string?> _index;
    readonly string _stage, _dir, _retoc;
    readonly Usmap _usmap;
    readonly Dictionary<string, byte[]?> _extras = new(StringComparer.OrdinalIgnoreCase);

    MaterialShaders(Dictionary<string, string?> index, string stage, string dir, string retoc, Usmap usmap)
    {
        _index = index; _stage = stage; _dir = dir; _retoc = retoc; _usmap = usmap;
    }

    /// <summary>The stock instances of the current build, indexed once per build (several minutes: thousands of packages).</summary>
    /// <param name="work">a folder of the run on the game's drive (hard links to the containers).</param>
    public static MaterialShaders Open(GameInstall game, string usmapPath, string retoc, string work, Action<string> say, CancellationToken ct)
    {
        var stage = Path.Combine(work, "stockstage");
        Directory.CreateDirectory(stage);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)))
                TableMerge.Link(f, Path.Combine(stage, Path.GetFileName(f)));
        var usmap = new Usmap(usmapPath);
        var dir = Path.Combine(work, "stockmi");
        var path = IndexPath(game.BuildId ?? "");
        Dictionary<string, string?>? index = null;
        try { if (File.Exists(path)) index = System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(path), ContentJson.Default.MaterialIndex); } catch { }
        if (index == null)
        {
            say(L.T("Indexing the game's materials (once per game version)…"));
            var all = Path.Combine(work, "stockmi-all");
            // an index of only some would be kept for the whole build, with the other setups unknown
            if (ModConvert.Extract(retoc, stage, all, ["/MI_"], ct).Count > 0)
            {
                try { TableMerge.DeleteDir(all); } catch { }
                throw new InvalidOperationException(L.T("the game's materials could not all be unpacked"));
            }
            var groups = new Dictionary<string, (string Rel, string Hash, bool Same)>(StringComparer.Ordinal);
            foreach (var f in Directory.EnumerateFiles(all, "*.uasset", SearchOption.AllDirectories))
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    var a = new UAsset(f, EngineVersion.VER_UE5_6, usmap);
                    if (Instance(a) is not { } e) continue;
                    var key = Key(a, e);
                    var hash = Convert.ToHexString(SHA1.HashData(e.Extras));
                    var rel = Path.GetRelativePath(all, f).Replace('\\', '/');
                    groups[key] = groups.TryGetValue(key, out var g) ? g with { Same = g.Same && g.Hash == hash } : (rel, hash, true);
                }
                catch { }
            }
            TableMerge.DeleteDir(all);
            index = groups.ToDictionary(kv => kv.Key, kv => kv.Value.Same ? kv.Value.Rel : null, StringComparer.Ordinal);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(index, ContentJson.Default.MaterialIndex));
        }
        return new MaterialShaders(index, stage, dir, retoc, usmap);
    }

    public enum Found { Match, NoStock, StockDiffer }

    /// <summary>Unpacks the stock instances carrying these setups' shader maps (one retoc run).</summary>
    public void Prefetch(IEnumerable<string> keys, CancellationToken ct)
    {
        var want = keys.Select(k => _index.GetValueOrDefault(k)).OfType<string>().Where(r => !_extras.ContainsKey(r)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (want.Count == 0) return;
        // retoc filters by path: "acr/Content/X/Y.uasset" → "X/Y", in the package's path whichever way it's written
        ModConvert.Extract(_retoc, _stage, _dir, want.Select(r => Path.ChangeExtension(r.StartsWith("acr/Content/") ? r["acr/Content/".Length..] : r, null)), ct);
        foreach (var r in want)
        {
            byte[]? x = null;
            try { if (Instance(new UAsset(Path.Combine(_dir, r), EngineVersion.VER_UE5_6, _usmap)) is { } e) x = e.Extras; } catch { }
            _extras[r] = x;
        }
    }

    /// <summary>The current build's shader map for a setup, and the stock instance it comes from.</summary>
    public (Found How, byte[]? Extras, string? From) For(string key)
    {
        if (!_index.TryGetValue(key, out var rel)) return (Found.NoStock, null, null);
        if (rel == null) return (Found.StockDiffer, null, null);
        return _extras.TryGetValue(rel, out var x) && x != null ? (Found.Match, x, rel) : (Found.NoStock, null, null);
    }
}
