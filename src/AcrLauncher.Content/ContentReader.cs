using AcrLauncher.Core;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets.Exports.Engine;
using CUE4Parse.UE4.Assets.Exports.Texture;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Assets.Objects.Properties;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Objects.UObject;
using CUE4Parse.UE4.Versions;

namespace AcrLauncher.Content;

/// <summary>Where a car or stage comes from: the stock game, or one mod (pak set).</summary>
public sealed record ContentSource(string? ModId, bool Enabled)
{
    public static readonly ContentSource Stock = new(null, true);
    public bool IsStock => ModId == null;
    public override string ToString() => IsStock ? "Stock" : ModId!;
}

/// <summary>A menu image: the texture asset and which container set to read it from.</summary>
public sealed record ContentImage(string Kind, string AssetPath, ContentSource Source);

public sealed record CarEntry(string Row, string Name, string Manufacturer, string Class, int? Year,
    ContentSource Source, IReadOnlyList<ContentImage> Images);

public sealed record StageEntry(string Row, string Name, string StageName, string TrackRow, string TrackName,
    double? LengthKm, string Surface, ContentSource Source, IReadOnlyList<ContentImage> Images);

public sealed class ContentCatalog
{
    public List<CarEntry> Cars { get; } = [];
    public List<StageEntry> Stages { get; } = [];
    /// <summary>Rows added by more than one mod: the game sees only the copy of the table that loads last.</summary>
    public Dictionary<string, List<string>> RowConflicts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<string> Problems { get; } = [];
}

/// <summary>
/// Reads cars and stages (with their menu images) from the stock containers and from each mod on its own.
/// Mods ship a full copy of the menu tables (stock rows + theirs), so a mod's entries are the rows that stock
/// lacks. Each mod is opened alone (with the engine's global.utoc), enabled or disabled, so its rows are its own.
/// </summary>
public sealed partial class ContentReader : IDisposable
{
    const string Db = "acr/Content/Data/Database/Main/";
    const string TCars = Db + "CarSelection/DT_Cars", TCarsTex = Db + "CarSelection/DT_CarsTextures";
    const string TVariants = Db + "TrackSelection/DT_TracksVariants", TTracks = Db + "TrackSelection/DT_Tracks",
                 TTracksTex = Db + "TrackSelection/DT_TracksTextures";
    static readonly string[] MenuTables = [TCars, TCarsTex, TVariants, TTracks, TTracksTex];

    readonly GameInstall _game;
    readonly string _usmap;
    readonly string _imageCache;
    readonly Lazy<DefaultFileProvider> _stock;
    readonly Dictionary<string, DefaultFileProvider> _modProviders = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, PakMod> _modsById = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();
    static bool _oodleReady;

    public ContentReader(GameInstall game, string usmap, string oodleDll, string imageCacheDir)
    {
        _game = game;
        _usmap = usmap;
        _imageCache = imageCacheDir;
        InitOodle(oodleDll);
        _stock = new(OpenStock);
    }

    static void InitOodle(string dll)
    {
        if (!TryInitOodle(dll, out var err)) throw new FileNotFoundException(err, dll);
    }

    /// <summary>Loads an Oodle runtime (oodle-data-shared.dll or oo2core_N_win64.dll). Once one loads, it stays.</summary>
    public static bool TryInitOodle(string dll, out string? error)
    {
        error = null;
        if (_oodleReady) return true;
        if (!File.Exists(dll)) { error = "Oodle runtime not found"; return false; }
        try
        {
            OodleHelper.Initialize(dll);
            _oodleReady = true;
            return true;
        }
        catch (Exception ex) { error = ex.Message; return false; }
    }

    /// <summary>
    /// Checks that the mappings read this build: the stock car and stage tables must load with names and
    /// lengths filled in (a wrong usmap fails to load them or yields empty fields). Also proves Oodle works.
    /// </summary>
    public (bool ok, string detail) CheckStock()
    {
        try
        {
            var t = ReadTables(_stock.Value, null);
            int cars = t.Cars.Count, named = t.Cars.Values.Count(r => !string.IsNullOrEmpty(Text(r, "Name")));
            int stages = t.Variants.Count, sized = t.Variants.Values.Count(r => r.GetOrDefault<float>("Length") > 0);
            var ok = cars > 0 && stages > 0 && named == cars && sized == stages;
            return (ok, $"{cars} cars ({named} named), {stages} stages ({sized} with a length)");
        }
        catch (Exception ex) { return (false, ex.Message); }
    }

    /// <summary>Finds the usmap: a file, or &lt;buildid&gt;.usmap in a folder.</summary>
    public static string? ResolveUsmap(string? setting, string? buildId)
    {
        if (string.IsNullOrWhiteSpace(setting)) return null;
        if (File.Exists(setting)) return setting;
        if (Directory.Exists(setting) && buildId != null)
        {
            var f = Path.Combine(setting, buildId + ".usmap");
            if (File.Exists(f)) return f;
        }
        return null;
    }

    DefaultFileProvider NewProvider(string dir)
    {
        var p = new DefaultFileProvider(dir, SearchOption.TopDirectoryOnly,
            new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        p.MappingsContainer = new FileUsmapTypeMappingsProvider(_usmap, StringComparer.OrdinalIgnoreCase);
        return p;
    }

    /// <summary>The stock containers only: Paks top level, never ~mods or the Paks-root mods.</summary>
    DefaultFileProvider OpenStock()
    {
        var p = NewProvider(_game.PaksDir);
        foreach (var f in Directory.EnumerateFiles(_game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileNameWithoutExtension(f);
            if (ModScanner.IsStock(name)) p.RegisterVfs(f);
        }
        p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        p.PostMount();
        return p;
    }

    /// <summary>One mod's container with the engine's global.utoc (script objects), nothing else.</summary>
    DefaultFileProvider OpenMod(PakMod mod)
    {
        lock (_lock)
        {
            if (_modProviders.TryGetValue(mod.Id, out var have)) return have;
            var utoc = mod.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
            var p = NewProvider(Path.GetDirectoryName(utoc)!);
            p.RegisterVfs(Path.Combine(_game.PaksDir, "global.utoc"));
            p.RegisterVfs(utoc);
            p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
            p.PostMount();
            _modProviders[mod.Id] = p;
            _modsById[mod.Id] = mod;
            return p;
        }
    }

    DefaultFileProvider ProviderFor(ContentSource s) =>
        s.IsStock ? _stock.Value : OpenMod(_modsById[s.ModId!]);

    static Dictionary<string, FStructFallback>? Table(DefaultFileProvider p, string path)
    {
        if (!p.TryLoadPackage(path + ".uasset", out var pkg) || pkg == null) return null;
        var dt = pkg.GetExports().OfType<UDataTable>().FirstOrDefault();
        return dt?.RowMap.ToDictionary(kv => kv.Key.Text, kv => kv.Value, StringComparer.OrdinalIgnoreCase);
    }

    sealed record Tables(
        Dictionary<string, FStructFallback> Cars, Dictionary<string, FStructFallback> CarsTex,
        Dictionary<string, FStructFallback> Variants, Dictionary<string, FStructFallback> Tracks,
        Dictionary<string, FStructFallback> TracksTex);

    static Tables ReadTables(DefaultFileProvider p, Tables? fallback) => new(
        Table(p, TCars) ?? fallback?.Cars ?? [],
        Table(p, TCarsTex) ?? fallback?.CarsTex ?? [],
        Table(p, TVariants) ?? fallback?.Variants ?? [],
        Table(p, TTracks) ?? fallback?.Tracks ?? [],
        Table(p, TTracksTex) ?? fallback?.TracksTex ?? []);

    public ContentCatalog Read(IEnumerable<PakMod> mods, Action<string>? progress = null)
    {
        var cat = new ContentCatalog();
        progress?.Invoke("Reading stock tables…");
        var stock = ReadTables(_stock.Value, null);
        AddEntries(cat, stock, stock, ContentSource.Stock, onlyNew: false);

        var addedBy = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var mod in mods)
        {
            // Only containers that ship a menu table can add cars or stages.
            var paths = IoStoreToc.PathsOf(mod.Set).Select(p => p.Replace("../../../", ""));
            if (!paths.Any(p => MenuTables.Any(t => p.StartsWith(t + ".", StringComparison.OrdinalIgnoreCase)))) continue;
            progress?.Invoke($"Reading {mod.Id}…");
            try
            {
                var t = ReadTables(OpenMod(mod), stock);
                var src = new ContentSource(mod.Id, mod.Enabled);
                foreach (var row in t.Cars.Keys.Where(k => !stock.Cars.ContainsKey(k)).Select(k => "car:" + k)
                             .Concat(t.Variants.Keys.Where(k => !stock.Variants.ContainsKey(k)).Select(k => "stage:" + k)))
                    (addedBy.TryGetValue(row, out var l) ? l : addedBy[row] = []).Add(mod.Id);
                AddEntries(cat, t, stock, src, onlyNew: true);
            }
            catch (Exception ex) { cat.Problems.Add($"{mod.Id}: {ex.Message}"); }
        }
        foreach (var (row, by) in addedBy.Where(kv => kv.Value.Count > 1)) cat.RowConflicts[row] = by;
        return cat;
    }

    static void AddEntries(ContentCatalog cat, Tables t, Tables stock, ContentSource src, bool onlyNew)
    {
        foreach (var (row, r) in t.Cars)
        {
            if (onlyNew && stock.Cars.ContainsKey(row)) continue;
            var images = new List<ContentImage>();
            AddImage(images, "Car", Ref(r, "CarTexture"), t.CarsTex, src);
            foreach (var (persp, rowRef) in RefMap(r, "CarPerspectiveTextureMap"))
                AddImage(images, persp, rowRef, t.CarsTex, src);
            cat.Cars.Add(new CarEntry(row, Text(r, "Name") ?? row, Ref(r, "Manufacturer") ?? "", Ref(r, "Class") ?? "",
                r.GetOrDefault<int>("ModelYear") is var y && y > 0 ? y : null, src, images));
        }
        foreach (var (row, r) in t.Variants)
        {
            if (onlyNew && stock.Variants.ContainsKey(row)) continue;
            var images = new List<ContentImage>();
            AddImage(images, "Variant", Ref(r, "VariantImage"), t.TracksTex, src);
            AddImage(images, "Lobby", Ref(r, "LobbyVariantImage"), t.TracksTex, src);
            AddImage(images, "Map", Ref(r, "MapSmall"), t.TracksTex, src);
            AddImage(images, "Elevation", Ref(r, "ElevationMap"), t.TracksTex, src);
            var trackRow = Ref(r, "Track") ?? "";
            var trackName = t.Tracks.TryGetValue(trackRow, out var tr) ? Text(tr, "Name") ?? trackRow : trackRow;
            var surface = string.Join(" / ", SurfaceNames(r));
            var len = r.GetOrDefault<float>("Length");
            cat.Stages.Add(new StageEntry(row, Text(r, "Name") ?? row, Text(r, "StageName") ?? row, trackRow, trackName,
                len > 0 ? Math.Round(len, 2) : null, surface, src, images));
        }
    }

    static void AddImage(List<ContentImage> list, string kind, string? texRow,
        Dictionary<string, FStructFallback> texTable, ContentSource src)
    {
        if (texRow == null || !texTable.TryGetValue(texRow, out var tr)) return;
        var path = tr.GetOrDefault<FSoftObjectPath>("Value").AssetPathName.Text;
        if (!string.IsNullOrEmpty(path) && path != "None") list.Add(new ContentImage(kind, path, src));
    }

    static string? Text(FStructFallback r, string name) =>
        r.TryGetValue(out FText t, name) ? t.Text : null;

    /// <summary>Row name of a DBReference { Table, Row } property.</summary>
    static string? Ref(FStructFallback r, string name) =>
        r.TryGetValue(out FStructFallback s, name) && s.TryGetValue(out FName row, "Row") && !row.IsNone ? row.Text : null;

    static IEnumerable<(string key, string row)> RefMap(FStructFallback r, string name)
    {
        if (!r.TryGetValue(out UScriptMap map, name)) yield break;
        foreach (var (k, v) in map.Properties)
        {
            var key = k?.GenericValue?.ToString() ?? "";
            key = key.Contains("::") ? key[(key.LastIndexOf("::", StringComparison.Ordinal) + 2)..] : key;
            if (v?.GenericValue is FScriptStruct { StructType: FStructFallback s } &&
                s.TryGetValue(out FName row, "Row") && !row.IsNone)
                yield return (key, row.Text);
        }
    }

    static IEnumerable<string> SurfaceNames(FStructFallback r)
    {
        if (!r.TryGetValue(out UScriptMap map, "SurfaceTypes")) yield break;
        foreach (var (k, _) in map.Properties)
            if (k?.GenericValue is FScriptStruct { StructType: FStructFallback s } && s.TryGetValue(out FName row, "Row"))
                yield return row.Text;
    }

    /// <summary>
    /// PNG of an image, decoded on first use and cached by asset path + the container's size and time.
    /// Looks in the entry's own container first, then stock (mods may point at stock images).
    /// </summary>
    public string? GetPng(ContentImage img, out string? error)
    {
        error = null;
        var key = Fingerprint(img);
        var file = Path.Combine(_imageCache, key + ".png");
        if (File.Exists(file)) return file;

        var pkgPath = img.AssetPath.Contains('.') ? img.AssetPath[..img.AssetPath.LastIndexOf('.')] : img.AssetPath;
        var sources = img.Source.IsStock ? [ContentSource.Stock] : new[] { img.Source, ContentSource.Stock };
        foreach (var src in sources)
        {
            try
            {
                UTexture2D? tex;
                lock (_lock)
                {
                    var p = ProviderFor(src);
                    tex = p.TryLoadPackage(pkgPath, out var pkg) ? pkg?.GetExports().OfType<UTexture2D>().FirstOrDefault() : null;
                }
                if (tex == null) continue;
                var (rgba, w, h) = Decode(tex);
                Png.Write(file, rgba, w, h);
                return file;
            }
            catch (Exception ex) { error = ex.Message; }
        }
        error ??= $"texture {img.AssetPath} not found";
        return null;
    }

    string Fingerprint(ContentImage img)
    {
        string basis;
        if (img.Source.IsStock) basis = _game.BuildId ?? "nobuild";
        else
        {
            var utoc = _modsById.TryGetValue(img.Source.ModId!, out var m)
                ? m.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) : "";
            var fi = new FileInfo(utoc);
            basis = fi.Exists ? $"{fi.Name}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}" : img.Source.ModId!;
        }
        var bytes = System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(basis + "|" + img.AssetPath));
        return Convert.ToHexString(bytes)[..20].ToLowerInvariant();
    }

    static (byte[] rgba, int w, int h) Decode(UTexture2D tex)
    {
        var mip = tex.GetFirstMip() ?? throw new InvalidDataException("texture has no mips");
        var data = mip.BulkData?.Data ?? throw new InvalidDataException("texture has no pixel data");
        int w = mip.SizeX, h = mip.SizeY;
        var fmt = tex.Format.ToString();
        if (fmt == "PF_B8G8R8A8") return (Png.BgraToRgba(data[..(w * h * 4)]), w, h);
        if (fmt == "PF_R8G8B8A8") return (data[..(w * h * 4)], w, h);
        var bc = fmt switch
        {
            "PF_DXT1" => CompressionFormat.Bc1,
            "PF_DXT5" => CompressionFormat.Bc3,
            "PF_BC4" => CompressionFormat.Bc4,
            "PF_BC5" => CompressionFormat.Bc5,
            "PF_BC7" => CompressionFormat.Bc7,
            _ => throw new NotSupportedException($"pixel format {fmt}"),
        };
        var px = new BcDecoder().DecodeRaw(data, w, h, bc);
        var rgba = new byte[w * h * 4];
        for (var i = 0; i < px.Length; i++)
        {
            rgba[i * 4] = px[i].r; rgba[i * 4 + 1] = px[i].g; rgba[i * 4 + 2] = px[i].b; rgba[i * 4 + 3] = px[i].a;
        }
        return (rgba, w, h);
    }

    public void Dispose()
    {
        if (_stock.IsValueCreated) _stock.Value.Dispose();
        foreach (var p in _modProviders.Values) p.Dispose();
    }
}
