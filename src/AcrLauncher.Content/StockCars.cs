using System.Globalization;
using AcrLauncher.Core;
using CUE4Parse.Compression;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using Newtonsoft.Json.Linq;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;

namespace AcrLauncher.Content;

/// <summary>
/// The stock cars' settings (their AcrCarData: steering, chassis, brakes, drivetrain…) as the game ships them in a
/// build, kept per build in %LOCALAPPDATA%\AcrLauncher\stockcars\&lt;build&gt;.json. A game update replaces the paks, so the
/// launcher records them for every build it sees: after an update, the old build's and the new one's say what the
/// update changed on the stock cars, which <see cref="ModConvert"/> carries over to the mod cars made from them.
/// Settings are flattened to "Struct.Member" paths with their values as text (floats as the float they are).
/// </summary>
public static class StockCars
{
    public const string CarClass = "AcrCarData";

    public static string Dir { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AcrLauncher", "stockcars");

    public static string PathFor(string build) => Path.Combine(Dir, build + ".json");

    /// <summary>The stock cars of a build, by package ("/Game/Data/Vehicles/X/DA_X"); null when the launcher never saw that build.</summary>
    public static Dictionary<string, Dictionary<string, string>>? Load(string build)
    {
        try
        {
            if (!File.Exists(PathFor(build))) return null;
            return System.Text.Json.JsonSerializer.Deserialize(File.ReadAllText(PathFor(build)), ContentJson.Default.StockCarsFile);
        }
        catch { return null; }
    }

    public static void Save(string build, Dictionary<string, Dictionary<string, string>> cars)
    {
        Directory.CreateDirectory(Dir);
        var tmp = PathFor(build) + ".tmp";
        File.WriteAllText(tmp, System.Text.Json.JsonSerializer.Serialize(cars, ContentJsonIndented.Default.StockCarsFile));
        File.Move(tmp, PathFor(build), true);
    }

    /// <summary>Records the installed build's stock cars, once per build. Reads the paks only (the game may run).</summary>
    /// <returns>true when the build's cars are on record (already or now).</returns>
    public static bool Ensure(GameInstall game, string usmap, string? oodleDll)
    {
        if (string.IsNullOrEmpty(game.BuildId)) return false;
        if (File.Exists(PathFor(game.BuildId))) return true;
        if (oodleDll == null || !ContentReader.TryInitOodle(oodleDll, out _)) return false;
        var cars = Read(game, usmap, out var all);
        // the record is kept for good: a car missing from it would never follow an update
        if (cars.Count == 0 || !all) return false;
        Save(game.BuildId, cars);
        return true;
    }

    // CUE4Parse writes its exports through Newtonsoft and its own converters; neither assembly is trimmed
    // (TrimMode=partial trims only assemblies marked trimmable)
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2026", Justification = "Newtonsoft.Json and CUE4Parse are kept whole (partial trimming)")]
    static Dictionary<string, Dictionary<string, string>> Read(GameInstall game, string usmap, out bool all)
    {
        all = true;
        using var p = new DefaultFileProvider(game.PaksDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        p.MappingsContainer = new FileUsmapTypeMappingsProvider(usmap, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir, "*.utoc", SearchOption.TopDirectoryOnly))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) p.RegisterVfs(f);
        p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        p.PostMount();
        var cars = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var k in p.Files.Keys.Where(k => k.StartsWith("acr/Content/Data/Vehicles/", StringComparison.OrdinalIgnoreCase)
                     && k.EndsWith(".uasset", StringComparison.OrdinalIgnoreCase) && Path.GetFileName(k).StartsWith("DA_", StringComparison.OrdinalIgnoreCase)).ToList())
        {
            try
            {
                var json = Newtonsoft.Json.JsonConvert.SerializeObject(p.LoadPackage(k).GetExports());
                foreach (var (_, values) in FromExportsJson(json)) cars["/Game/" + Path.ChangeExtension(k, null)["acr/Content/".Length..]] = values;
            }
            // only a car's own asset counts (its blueprint is beside it): these folders hold others, tyres for one
            catch { if (p.Files.ContainsKey(k.Replace("/DA_", "/BC_", StringComparison.OrdinalIgnoreCase))) all = false; }
        }
        return cars;
    }

    /// <summary>The car settings in a CUE4Parse export dump (a package's exports as JSON), by export name.</summary>
    public static IEnumerable<(string Name, Dictionary<string, string> Values)> FromExportsJson(string json)
    {
        foreach (var e in JArray.Parse(json).OfType<JObject>())
            if ((string?)e["Type"] == CarClass && e["Properties"] is JObject props)
            {
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                Flatten(props, "", d);
                yield return ((string?)e["Name"] ?? "", d);
            }
    }

    static void Flatten(JToken t, string pre, Dictionary<string, string> d)
    {
        switch (t)
        {
            case JObject o:
                if (o.ContainsKey("ObjectName") || o.ContainsKey("ObjectPath") || o.ContainsKey("AssetPathName")) return; // a reference
                foreach (var (k, v) in o) if (v != null) Flatten(v, pre.Length == 0 ? k : pre + "." + k, d);
                break;
            case JArray a:
                for (int i = 0; i < a.Count; i++) Flatten(a[i], $"{pre}[{i}]", d);
                break;
            case JValue v:
                var s = v.Type switch
                {
                    JTokenType.Float => F((float)(double)v),
                    JTokenType.Integer => ((long)v).ToString(CultureInfo.InvariantCulture),
                    JTokenType.Boolean => (bool)v ? "true" : "false",
                    JTokenType.String => (string?)v,
                    _ => null,
                };
                if (s != null) d[pre] = s;
                break;
        }
    }

    static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);

    /// <summary>The same flattening of a package's object as read by UAssetAPI (the mod's side).</summary>
    public static Dictionary<string, string> Flatten(IEnumerable<PropertyData> props)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var p in props) Flatten(p, p.Name.ToString(), d);
        return d;
    }

    static void Flatten(PropertyData p, string path, Dictionary<string, string> d)
    {
        switch (p)
        {
            case VectorPropertyData v:
                d[path + ".X"] = F((float)v.Value.X); d[path + ".Y"] = F((float)v.Value.Y); d[path + ".Z"] = F((float)v.Value.Z);
                return;
            case StructPropertyData s:
                if (s.Value.Count == 1 && s.Value[0].Name.ToString() == s.Name.ToString()) { Flatten(s.Value[0], path, d); return; } // native struct
                foreach (var c in s.Value) Flatten(c, path + "." + c.Name, d);
                return;
            case ArrayPropertyData a:
                for (int i = 0; i < a.Value.Length; i++) Flatten(a.Value[i], $"{path}[{i}]", d);
                return;
        }
        if (Scalar(p) is { } val) d[path] = val;
    }

    /// <summary>A setting's value as text, as <see cref="Flatten(IEnumerable{PropertyData})"/> writes it; null for references and the like.</summary>
    public static string? Scalar(PropertyData p) => p switch
    {
        FloatPropertyData f => F(f.Value),
        DoublePropertyData f => F((float)f.Value),
        BoolPropertyData b => b.Value ? "true" : "false",
        IntPropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        Int64PropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        UInt32PropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        Int16PropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        UInt16PropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        Int8PropertyData i => i.Value.ToString(CultureInfo.InvariantCulture),
        NamePropertyData n => n.Value?.ToString(),
        EnumPropertyData en => en.Value?.ToString(),
        StrPropertyData s => s.Value?.Value,
        BytePropertyData by => by.ByteType == BytePropertyType.FName ? by.EnumValue?.ToString() : by.Value.ToString(CultureInfo.InvariantCulture),
        _ => null,
    };
}
