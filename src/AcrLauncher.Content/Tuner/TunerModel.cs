using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace AcrLauncher.Content.Tuner;

/// <summary>
/// The Car Tuner's model, ported from the Car Tuner's tuner_core.py (E:\ACR_DR2_mod\Cars\CarTuner): flattens every
/// physics value of a car's packages (UAssetAPI JSON) into fields, builds the default-setup view, keeps tunes and writes
/// a tune into copies of the packages.
/// Field ids are "&lt;role&gt;|&lt;export&gt;|&lt;path&gt;": role = package kind (DA, GearSet_0, Suspension_Front, BC, Presets…),
/// export = "main" (the asset export), an export's ObjectName, "#&lt;index&gt;" (presets sub-objects) or "carrow" (the DT_Cars
/// row); path = "SteerData.SteerLock", "Maps[0].MapName"; vector parts end in "#X".
/// </summary>
public static partial class TunerModel
{
    static readonly string[] SkipPkg = ["_DetachableParts", "_CarDamagesData", "_Projectors"];

    public static readonly string[] MenuFields =
    [
        "Name", "TriviaAndHistory", "Years", "ModelYear", "Displacement", "Power", "PowerRpm", "Torque", "TorqueRpm", "Weight",
        "EngineType", "EnginePosition", "Induction", "WheelDrive", "GearType", "SteeringAngle", "Class", "DifficultyLevel",
        "Manufacturer",
    ];

    // ---------------------------------------------------------------- discovery

    /// <summary>Package file stem → role ("DA", "FC_Torque", "GearSet_2", "BC"…); null = not a physics package.</summary>
    public static string? RoleOf(string stem)
    {
        if (SkipPkg.Any(stem.Contains)) return null;
        if (stem.StartsWith("FC_", StringComparison.Ordinal))
        {
            foreach (var r in new[] { "Torque", "Density" })
                if (stem.EndsWith("_" + r, StringComparison.Ordinal)) return "FC_" + r;
            return null;
        }
        if (stem.StartsWith("BC_", StringComparison.Ordinal)) return "BC";
        if (stem.StartsWith("DA_", StringComparison.Ordinal))
        {
            var m = GearSetRe().Match(stem);
            if (m.Success) return "GearSet_" + m.Groups[1].Value;
            foreach (var r in new[] { "Suspension_Front", "Suspension_Rear", "PhysicsFX", "WheelConfigurations" })
                if (stem.EndsWith("_" + r, StringComparison.Ordinal)) return r;
            if (stem.EndsWith("Presets", StringComparison.Ordinal)) return "Presets";
            return "DA";
        }
        return null;
    }

    [GeneratedRegex(@"_GearSet_(\d+)$")]
    private static partial Regex GearSetRe();

    public static string SplitCamel(string s) => CamelRe().Replace(s, " ");
    [GeneratedRegex(@"(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex CamelRe();

    /// <summary>role → JSON file for one car (physics packages, its presets, its DT_Cars).</summary>
    public static Dictionary<string, string> Packages(TunerCar car, string stockRoot)
    {
        var res = new Dictionary<string, string>(StringComparer.Ordinal);
        if (Directory.Exists(car.Dir))
            foreach (var f in Directory.EnumerateFiles(car.Dir, "*.json").OrderBy(x => x, StringComparer.Ordinal))
            {
                var r = RoleOf(Path.GetFileNameWithoutExtension(f));
                if (r != null && r != "Presets") res.TryAdd(r, f);
            }
        // packages the DA points at in another folder (the 206 WRC runs on the Xsara's curves and suspension)
        var da = Doc(car.Da);
        foreach (var im in da?["Imports"] as JArray ?? [])
        {
            var pn = (string?)im["ObjectName"] ?? "";
            if ((string?)im["ClassName"] != "Package" || !pn.StartsWith("/Game/Data/Vehicles/", StringComparison.Ordinal)) continue;
            var r = RoleOf(pn[(pn.LastIndexOf('/') + 1)..]);
            if (r == null || res.ContainsKey(r) || r is "DA" or "Presets" or "BC") continue;
            var sub = pn["/Game/".Length..].Split('/');
            foreach (var root in car.IsMod ? new[] { car.Root, stockRoot } : [stockRoot])
            {
                var f = Path.Combine([root, .. sub]) + ".json";
                if (File.Exists(f)) { res[r] = f; break; }
            }
        }
        var daName = Path.GetFileNameWithoutExtension(car.Da);
        // presets: a modded car ships them with the car (Data/Vehicles/<car>/), the game in Data/CarSetups
        var cands = new List<string>();
        if (Directory.Exists(car.Dir)) cands.AddRange(Directory.EnumerateFiles(car.Dir, "*Presets.json"));
        var setups = Path.Combine(car.Root, "Data", "CarSetups");
        if (Directory.Exists(setups)) cands.AddRange(Directory.EnumerateFiles(setups, "*Presets.json"));
        foreach (var f in cands)
        {
            var d = Doc(f);
            if (d?["Imports"] is JArray ims && ims.Any(im => (string?)im["ObjectName"] == daName)) { res["Presets"] = f; break; }
        }
        // a mod made from a stock car can keep that car's DA in its presets (the Ypsilon's point at the Fabia's): its own
        // DA_<car>Presets in its own folder is still its presets
        if (!res.ContainsKey("Presets") && File.Exists(Path.Combine(car.Dir, "DA_" + car.Id + "Presets.json")))
            res["Presets"] = Path.Combine(car.Dir, "DA_" + car.Id + "Presets.json");
        var dtc = Path.Combine(car.Root, "Data", "Database", "Main", "CarSelection", "DT_Cars.json");
        if (File.Exists(dtc)) res["DT_Cars"] = dtc;
        return res;
    }

    /// <summary>The car's DT_Cars row: the one whose Asset points into Data/Vehicles/&lt;folder&gt;/ (else the row named like the car).</summary>
    public static JObject? DtCarsRow(JObject doc, string carId)
    {
        if (Rows(doc) is not { } rows) return null;
        var key = $"/Data/Vehicles/{carId}/";
        foreach (var r in rows.OfType<JObject>())
            if ((r["Value"] as JArray ?? []).Where(p => (string?)p["Name"] == "Asset").Any(p => p.ToString(Formatting.None).Contains(key))) return r;
        return rows.OfType<JObject>().FirstOrDefault(r => (string?)r["Name"] == carId);
    }

    public static JArray? Rows(JObject doc) => doc["Exports"]?[0]?["Table"]?["Data"] as JArray;

    // ---------------------------------------------------------------- documents

    static readonly Dictionary<string, (DateTime T, long L, JObject Doc)> Cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A JSON package, read once while unchanged. Callers must not change it (<see cref="Clone"/> first).</summary>
    public static JObject? Doc(string path)
    {
        try
        {
            var fi = new FileInfo(path);
            if (!fi.Exists) return null;
            lock (Cache)
            {
                if (Cache.TryGetValue(path, out var c) && c.T == fi.LastWriteTimeUtc && c.L == fi.Length) return c.Doc;
                if (Cache.Count > 400) Cache.Clear();
            }
            var doc = Parse(File.ReadAllText(path));
            lock (Cache) Cache[path] = (fi.LastWriteTimeUtc, fi.Length, doc);
            return doc;
        }
        catch { return null; }
    }

    /// <summary>JSON as UAssetAPI writes it: floats stay floats (no dates, no decimal).</summary>
    public static JObject Parse(string text)
    {
        using var r = new JsonTextReader(new StringReader(text)) { DateParseHandling = DateParseHandling.None, FloatParseHandling = FloatParseHandling.Double };
        return JObject.Load(r);
    }

    public static JObject Clone(JObject o) => (JObject)o.DeepClone();

    // ---------------------------------------------------------------- flattening

    public static string ShortType(JToken? p)
    {
        var t = (string?)p?["$type"] ?? "";
        t = t.Split(',')[0];
        t = t[(t.LastIndexOf('.') + 1)..];
        return t.Replace("PropertyData", "");
    }

    /// <summary>A number as UAssetAPI writes it ("+0" / "-0" for signed zeros).</summary>
    public static double Num(JToken? v)
    {
        if (v == null) return 0;
        if (v.Type == JTokenType.String)
        {
            var s = (string)v!;
            if (s is "+0" or "-0") return 0;
            return double.Parse(s, CultureInfo.InvariantCulture);
        }
        if (v.Type == JTokenType.Boolean) return (bool)v ? 1 : 0;
        return (double)v;
    }

    static bool IsPropList(JToken? v) => v is JArray a && a.Count > 0 && a[0] is JObject o && o["$type"] != null;

    public static string? ImportName(JObject doc, JToken? idx)
    {
        if (idx == null || idx.Type != JTokenType.Integer) return null;
        var i = (int)idx;
        var imps = doc["Imports"] as JArray ?? [];
        var exps = doc["Exports"] as JArray ?? [];
        if (i < 0 && -i - 1 < imps.Count) return (string?)imps[-i - 1]["ObjectName"];
        if (i > 0 && i - 1 < exps.Count) return (string?)exps[i - 1]["ObjectName"];
        return null;
    }

    static JObject Row(string path, string type, JToken value, bool ro = false)
    {
        var o = new JObject { ["path"] = path, ["type"] = type, ["value"] = value };
        if (ro) o["ro"] = true;
        return o;
    }

    public static void WalkProps(JArray? props, string basePath, List<JObject> res, JObject doc)
    {
        foreach (var p in props ?? [])
        {
            var name = (string?)p["Name"] ?? "None";
            var t = ShortType(p);
            var here = (basePath.Length > 0 ? basePath + "." : "") + name;
            var v = p["Value"];
            if (t is "Array" or "Set")
            {
                var i = 0;
                foreach (var x in v as JArray ?? [])
                {
                    var xp = $"{here}[{i++}]";
                    var xv = x["Value"];
                    if (IsPropList(xv)) WalkProps((JArray)xv!, xp, res, doc);
                    else Leaf(x, xp, ShortType(x), res, doc);
                }
            }
            else if (t == "Map") res.Add(Row(here, "Map", $"<{(v as JArray)?.Count ?? 0} entries>", true));
            else if (IsPropList(v)) WalkProps((JArray)v!, here, res, doc);
            else Leaf(p, here, t, res, doc);
        }
    }

    static readonly HashSet<string> IntTypes = ["Int", "Int64", "UInt32", "Int16", "Int8", "UInt16", "UInt64"];

    static void Leaf(JToken p, string path, string t, List<JObject> res, JObject doc)
    {
        var v = p["Value"];
        try
        {
            if (t == "Vector" || (v is JObject vo && vo["X"] != null && vo["Y"] != null && vo["Z"] != null))
            {
                foreach (var k in new[] { "X", "Y", "Z" }) res.Add(Row(path + "#" + k, "Float", Num(v![k])));
            }
            else if (t is "Float" or "Double") res.Add(Row(path, "Float", Num(v)));
            else if (IntTypes.Contains(t)) res.Add(Row(path, "Int", (long)Num(v)));
            else if (t == "Bool") res.Add(Row(path, "Bool", v?.Type == JTokenType.Boolean ? (bool)v : Num(v) != 0));
            else if (t is "Enum" or "Byte")
                res.Add(v?.Type == JTokenType.String ? Row(path, "Enum", v) : Row(path, "Int", (long)Num(v)));
            else if (t == "Text")
            {
                var inv = p["CultureInvariantString"];
                if ((inv != null && inv.Type != JTokenType.Null) || IsNoneHistory(p))
                    res.Add(Row(path, "Text", inv?.Type == JTokenType.String ? inv : ""));
                else
                    res.Add(Row(path, "Text", $"string table {(string?)p["TableId"]}: {(string?)p["Value"]}", true));
            }
            // an empty FName comes out of UAssetAPI as null: shown as the game names it ("None", as the Car Tuner did)
            else if (t is "Name" or "Str") res.Add(Row(path, t == "Name" ? "Name" : "Str", v?.Type == JTokenType.String ? (string)v! : v == null || v.Type == JTokenType.Null ? "None" : v.ToString(Formatting.None)));
            else if (t == "IntPoint" && (v is JObject || v is JArray))
            {
                var ks = new[] { "X", "Y" };
                for (var i = 0; i < 2; i++)
                    res.Add(Row(path + "#" + ks[i], "Int", (long)Num(v is JObject o ? o[ks[i]] : v![i])));
            }
            else if (t == "Object") res.Add(Row(path, "Object", ImportName(doc, v) ?? "", true));
            else if (t == "SoftObject") res.Add(Row(path, "Object", Trunc(v?.ToString(Formatting.None) ?? ""), true));
            else if (v == null || v.Type == JTokenType.Null) res.Add(Row(path, t, JValue.CreateNull(), true));
            else if (v.Type is JTokenType.Integer or JTokenType.Float or JTokenType.String) res.Add(Row(path, t, v, true));
            else res.Add(Row(path, t, Trunc(v.ToString(Formatting.None)), true));
        }
        catch (Exception e) when (e is FormatException or InvalidCastException or ArgumentException)
        {
            res.Add(Row(path, t, Trunc(v?.ToString(Formatting.None) ?? ""), true));
        }
    }

    static bool IsNoneHistory(JToken p)
    {
        var h = p["HistoryType"];
        return h != null && ((h.Type == JTokenType.String && (string?)h == "None") || (h.Type == JTokenType.Integer && (int)h == -1));
    }

    static string Trunc(string s) => s.Length > 120 ? s[..120] : s;

    static string? ExportKey(JArray exps, int i)
    {
        var e = exps[i];
        return e["bIsAsset"]?.Type == JTokenType.Boolean && (bool)e["bIsAsset"]! ? "main" : (string?)e["ObjectName"];
    }

    /// <summary>The property list of an export key (or a DT row "row:&lt;name&gt;").</summary>
    public static JArray ExportData(JObject doc, string key)
    {
        var exps = doc["Exports"] as JArray ?? throw new KeyNotFoundException("no exports");
        if (key == "main")
        {
            var e = exps.FirstOrDefault(x => x["bIsAsset"]?.Type == JTokenType.Boolean && (bool)x["bIsAsset"]!) ?? exps[0];
            return e["Data"] as JArray ?? throw new KeyNotFoundException("export without data");
        }
        if (key.StartsWith('#')) return exps[int.Parse(key[1..], CultureInfo.InvariantCulture)]["Data"] as JArray ?? throw new KeyNotFoundException(key);
        if (key.StartsWith("row:", StringComparison.Ordinal))
        {
            foreach (var r in Rows(doc) ?? [])
                if ((string?)r["Name"] == key[4..]) return r["Value"] as JArray ?? throw new KeyNotFoundException(key);
            throw new KeyNotFoundException("row " + key);
        }
        foreach (var e in exps)
            if ((string?)e["ObjectName"] == key) return e["Data"] as JArray ?? throw new KeyNotFoundException(key);
        throw new KeyNotFoundException("export " + key);
    }

    public static List<JObject> FlattenPackage(string role, JObject doc, string carId)
    {
        var res = new List<JObject>();
        if (role == "DT_Cars")
        {
            var r = DtCarsRow(doc, carId);
            if (r == null) return res;
            var rows = new List<JObject>();
            WalkProps(new JArray((r["Value"] as JArray ?? []).Where(p => MenuFields.Contains((string?)p["Name"]))), "", rows, doc);
            foreach (var x in rows)
            {
                x["id"] = "DT_Cars|carrow|" + (string?)x["path"];
                x["role"] = "DT_Cars";
                res.Add(x);
            }
            return res;
        }
        var exps = doc["Exports"] as JArray ?? [];
        IEnumerable<int> keys = role switch
        {
            "BC" => Enumerable.Range(0, exps.Count).Where(i => (string?)exps[i]["ObjectName"] == "CarAudio_GEN_VARIABLE"),
            "Presets" => Enumerable.Range(0, exps.Count).Where(i => (string?)exps[i]["ObjectName"] == "PhysicsCarSetup"),
            _ when role.StartsWith("FC_", StringComparison.Ordinal) => [],
            _ => Enumerable.Range(0, exps.Count),
        };
        foreach (var i in keys)
        {
            var ek = ExportKey(exps, i);
            var rows = new List<JObject>();
            WalkProps(exps[i]["Data"] as JArray, "", rows, doc);
            foreach (var r in rows)
            {
                r["id"] = $"{role}|{ek}|{(string?)r["path"]}";
                r["role"] = role;
                res.Add(r);
            }
        }
        return res;
    }

    public static JArray CurvePoints(JObject doc)
    {
        var keys = doc["Exports"]![0]!["Data"]![0]!["Value"]![0]!["Value"] as JArray ?? [];
        var pts = new JArray();
        foreach (var k in keys)
            if (k["Value"]?[0]?["Value"] is JObject val)
                pts.Add(new JArray(Num(val["Time"]), Num(val["Value"])));
        return pts;
    }

    // ---------------------------------------------------------------- presets / setup view

    /// <summary>Setup definition: key → (UI name, unit, PhysicsCarSetup path), from the game's DA_CarSetupDefinition.</summary>
    public sealed record SetupDef(string? UiName, string? Unit, string? PhysicsPath);

    static JToken? PathValue(JArray export, string path, out string? fidPath)
    {
        fidPath = null;
        JToken p;
        try { p = Prop(export, path); }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException) { return null; }
        if (ShortType(p) == "Struct")
        {
            foreach (var x in p["Value"] as JArray ?? [])
                if ((string?)x["Name"] == "Row") { fidPath = path + ".Row"; return x["Value"]; }
            return null;
        }
        fidPath = path;
        return NumOrSelf(p["Value"]);
    }

    static JToken? NumOrSelf(JToken? v) => v?.Type == JTokenType.String && (string?)v is "+0" or "-0" ? new JValue(0.0) : v;

    static JArray Pairs(JToken? prop) => prop?["Value"] as JArray ?? [];

    public static JObject? SetupView(JObject doc, Func<string, SetupDef?> def)
    {
        var ex = doc["Exports"] as JArray ?? [];
        var top = ex.FirstOrDefault(e => e["bIsAsset"]?.Type == JTokenType.Boolean && (bool)e["bIsAsset"]!);
        var phys = ex.FirstOrDefault(e => (string?)e["ObjectName"] == "PhysicsCarSetup");
        if (top == null) return null;
        var props = new Dictionary<string, JToken>();
        foreach (var p in top["Data"] as JArray ?? []) props.TryAdd((string?)p["Name"] ?? "", p);

        JObject ObjVals(JToken? idxTok)
        {
            var o = new JObject();
            if (idxTok?.Type != JTokenType.Integer || (int)idxTok <= 0) return o;
            var idx = (int)idxTok;
            var e = ex[idx - 1];
            foreach (var p in e["Data"] as JArray ?? [])
            {
                var n = (string?)p["Name"];
                if (n is not ("Value" or "Min" or "Max" or "Step")) continue;
                var t = ShortType(p);
                if (t == "Struct")
                {
                    var row = (p["Value"] as JArray ?? []).FirstOrDefault(x => (string?)x["Name"] == "Row")?["Value"];
                    o[n] = new JObject { ["fid"] = $"Presets|#{idx - 1}|{n}.Row", ["value"] = row?.DeepClone(), ["type"] = "Name" };
                }
                else
                    o[n] = new JObject
                    {
                        ["fid"] = $"Presets|#{idx - 1}|{n}", ["value"] = NumOrSelf(p["Value"])?.DeepClone(),
                        ["type"] = t is "Float" or "Int" or "Bool" ? t : t,
                    };
            }
            o["_class"] = ImportName(doc, e["ClassIndex"]);
            return o;
        }

        var ranges = new Dictionary<string, JObject>();
        if (props.TryGetValue("Ranges", out var rp))
            foreach (var kv in Pairs(rp))
                if ((string?)kv[0]?["Value"] is { } k) ranges[k] = ObjVals(kv[1]?["Value"]);
        var surfaces = new Dictionary<string, (Dictionary<string, JObject> Values, Dictionary<string, JObject> Ranges)>();
        if (props.TryGetValue("SurfacePresets", out var sp))
            foreach (var kv in Pairs(sp))
            {
                var row = (string?)(kv[0]?["Value"] as JArray ?? []).FirstOrDefault(x => (string?)x["Name"] == "Row")?["Value"];
                var idxTok = kv[1]?["Value"];
                if (string.IsNullOrEmpty(row) || idxTok?.Type != JTokenType.Integer || (int)idxTok <= 0) continue;
                var variant = ex[(int)idxTok - 1];
                var vo = new Dictionary<string, JObject>();
                var ro = new Dictionary<string, JObject>();
                foreach (var p in variant["Data"] as JArray ?? [])
                {
                    if ((string?)p["Name"] == "ValuesOverrides")
                        foreach (var x in Pairs(p)) if ((string?)x[0]?["Value"] is { } k) vo[k] = ObjVals(x[1]?["Value"]);
                    if ((string?)p["Name"] == "RangesOverrides")
                        foreach (var x in Pairs(p)) if ((string?)x[0]?["Value"] is { } k) ro[k] = ObjVals(x[1]?["Value"]);
                }
                surfaces[row] = (vo, ro);
            }
        var keys = ranges.Keys.ToList();
        foreach (var s in surfaces.Values)
            foreach (var k in s.Values.Keys.Concat(s.Ranges.Keys))
                if (!keys.Contains(k)) keys.Add(k);
        var rows = new JArray();
        foreach (var k in keys)
        {
            var d = def(k);
            var path = d?.PhysicsPath;
            JToken baseVal = JValue.CreateNull();
            if (phys != null && path != null && PathValue(phys["Data"] as JArray ?? [], path, out var p2) is var v && p2 != null)
                baseVal = new JObject { ["fid"] = "Presets|PhysicsCarSetup|" + p2, ["value"] = v?.DeepClone() };
            var surf = new JObject();
            foreach (var (sn, s) in surfaces)
            {
                var range = new JObject();
                if (s.Ranges.TryGetValue(k, out var rr))
                    foreach (var prop in rr.Properties()) if (prop.Name != "_class") range[prop.Name] = prop.Value.DeepClone();
                surf[sn] = new JObject { ["value"] = s.Values.TryGetValue(k, out var sv) ? sv["Value"]?.DeepClone() : null, ["range"] = range };
            }
            rows.Add(new JObject
            {
                ["key"] = k, ["ui"] = d?.UiName ?? k[(k.LastIndexOf('.') + 1)..], ["unit"] = d?.Unit, ["path"] = path,
                ["base"] = baseVal, ["range"] = ranges.TryGetValue(k, out var rg) ? rg : new JObject(), ["surfaces"] = surf,
            });
        }
        return new JObject { ["surfaces"] = new JArray(surfaces.Keys), ["rows"] = rows };
    }

    // ---------------------------------------------------------------- paths

    [GeneratedRegex(@"^(.*?)(?:\[(\d+)\])?$")]
    private static partial Regex TokRe();

    static (string Name, int? Index) Tok(string t)
    {
        var m = TokRe().Match(t);
        return (m.Groups[1].Value, m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : null);
    }

    static JToken Find(JArray list, string name) =>
        list.FirstOrDefault(p => (string?)p["Name"] == name) ?? throw new KeyNotFoundException(name);

    /// <summary>The property at path in an export's data (uaj_lib.prop).</summary>
    public static JToken Prop(JArray data, string path)
    {
        JArray cur = data;
        JToken? p = null;
        foreach (var t in path.Split('.'))
        {
            var (name, idx) = Tok(t);
            p = Find(cur, name);
            if (idx is { } i) p = ((JArray)p["Value"]!)[i];
            cur = p["Value"] as JArray ?? [];
        }
        return p ?? throw new KeyNotFoundException(path);
    }

    public static (string Role, string Ek, string Path, string? Comp) SplitFid(string fid)
    {
        var parts = fid.Split('|', 3);
        var path = parts[2];
        string? comp = null;
        var h = path.IndexOf('#');
        if (h >= 0) { comp = path[(h + 1)..]; path = path[..h]; }
        return (parts[0], parts[1], path, comp);
    }

    public static JToken? GetLeaf(JObject doc, string ek, string path, string? comp)
    {
        var p = Prop(ExportData(doc, ek), path);
        var v = p["Value"];
        if (comp != null)
            return v switch
            {
                JObject o => new JValue(Num(o[comp])),
                JArray a => new JValue(Num(a["XY".IndexOf(comp, StringComparison.Ordinal)])),
                _ => null,
            };
        if (ShortType(p) == "Text") return p["CultureInvariantString"];
        return NumOrSelf(v);
    }

    public static void SetLeaf(JObject doc, string ek, string path, string? comp, JToken value)
    {
        var p = Prop(ExportData(doc, ek), path);
        var t = ShortType(p);
        if (comp != null)
        {
            if (p["Value"] is JArray a) a["XY".IndexOf(comp, StringComparison.Ordinal)] = (long)Num(value);
            else if (p["Value"] is JObject o) o[comp] = t == "IntPoint" ? (long)Num(value) : Num(value);
        }
        else if (t == "Text")
        {
            if ((p["CultureInvariantString"] == null || p["CultureInvariantString"]!.Type == JTokenType.Null) && !IsNoneHistory(p))
                throw new InvalidOperationException($"{path} is a string-table text; only invariant texts are written here");
            p["CultureInvariantString"] = value.ToString();
            p["HistoryType"] = "None";
        }
        else if (t is "Float" or "Double") p["Value"] = Num(value);
        else if (IntTypes.Contains(t) || (t == "Byte" && p["Value"]?.Type != JTokenType.String)) p["Value"] = (long)Num(value);
        else if (t == "Bool") p["Value"] = value.Type == JTokenType.Boolean ? (bool)value : Num(value) != 0;
        else if (t is "Name" or "Enum" or "Byte")
        {
            var s = Str(value);
            // "None" back on a name UAssetAPI wrote as null stays null (the same empty FName)
            if (t == "Name" && s == "None" && (p["Value"] == null || p["Value"]!.Type == JTokenType.Null)) return;
            p["Value"] = s;
            AddNames(doc, s);
            if (t == "Enum" && s.Contains("::")) AddNames(doc, s.Split("::")[0]);
        }
        else if (t == "Str")
        {
            if (Str(value) == "None" && (p["Value"] == null || p["Value"]!.Type == JTokenType.Null)) return;
            p["Value"] = Str(value);
        }
        else throw new InvalidOperationException($"{path}: {t} values are read only");
        if (p is JObject po && po["IsZero"] != null) po["IsZero"] = false;
    }

    static string Str(JToken v) => v.Type == JTokenType.String ? (string)v! : v.ToString(Formatting.None);

    // ---------------------------------------------------------------- names (uaj_lib.add_names / collect_names)

    [GeneratedRegex(@"^(.*)_(0|[1-9][0-9]*)$")]
    private static partial Regex FNameNumRe();

    /// <summary>FName keeps a trailing _&lt;number&gt; (no leading zero) apart: "X_0" is stored as "X" + 1.</summary>
    static string FNameBase(string n) => FNameNumRe().Match(n) is { Success: true } m ? m.Groups[1].Value : n;

    public static void AddNames(JObject doc, params string[] names)
    {
        if (doc["NameMap"] is not JArray nm) return;
        var have = nm.Select(x => (string?)x).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var n in names)
            foreach (var x in new[] { n, FNameBase(n) })
                if (have.Add(x)) nm.Add(x);
    }

    /// <summary>Every FName the edits may have brought in (name values, soft paths, struct names, export and import names).</summary>
    public static void CollectNames(JObject doc)
    {
        var found = new List<string>();
        void Walk(JToken o)
        {
            if (o is JObject obj)
            {
                var t = (string?)obj["$type"] ?? "";
                if (t.Contains("NamePropertyData") && obj["Value"]?.Type == JTokenType.String) found.Add((string)obj["Value"]!);
                if (t.Contains("FTopLevelAssetPath"))
                    foreach (var k in new[] { "PackageName", "AssetName" })
                        if (obj[k]?.Type == JTokenType.String) found.Add((string)obj[k]!);
                if (t.Contains("StructPropertyData") && obj["Name"]?.Type == JTokenType.String) found.Add((string)obj["Name"]!);
                foreach (var pr in obj.Properties())
                    if (pr.Value is JObject or JArray) Walk(pr.Value);
            }
            else if (o is JArray a) foreach (var v in a) if (v is JObject or JArray) Walk(v);
        }
        Walk(doc["Exports"]!);
        foreach (var e in doc["Exports"] as JArray ?? []) if ((string?)e["ObjectName"] is { } n) found.Add(n);
        foreach (var im in doc["Imports"] as JArray ?? [])
            foreach (var k in new[] { "ObjectName", "ClassName", "ClassPackage" })
                if ((string?)im[k] is { } n) found.Add(n);
        AddNames(doc, [.. found]);
        // retoc to-zen keeps only the first NamesReferencedFromExportDataCount names for export data: names added at
        // the end would read back wrong in game, so all count (uaj_lib.write, checked by a round trip 2026-11-29)
        if (doc["NameMap"] is JArray nm) doc["NamesReferencedFromExportDataCount"] = nm.Count;
    }

    // ---------------------------------------------------------------- adding / removing values

    /// <summary>Adds a property the car leaves at its class default, copied from a stock car that sets it (pruned to the path).</summary>
    public static bool InsertFromStock(JObject doc, string ek, string path, JObject stockDoc)
    {
        var toks = path.Split('.').Select(Tok).ToList();
        JArray curT = ExportData(doc, ek), curS = ExportData(stockDoc, ek);
        for (var n = 0; n < toks.Count; n++)
        {
            var (name, idx) = toks[n];
            var ps = Find(curS, name);
            var pt = curT.FirstOrDefault(p => (string?)p["Name"] == name);
            if (pt == null)
            {
                if (idx != null) throw new InvalidOperationException($"{path}: the array {name} is missing on this car; arrays are not added");
                var copy = Prune(ps.DeepClone(), toks.Skip(n + 1).ToList(), path);
                var order = curS.Select(p => (string?)p["Name"]).ToList();
                var pos = 0;
                for (var i = 0; i < curT.Count; i++)
                {
                    var nm = (string?)curT[i]["Name"];
                    if (order.Contains(nm) && order.IndexOf(nm) < order.IndexOf(name)) pos = i + 1;
                }
                curT.Insert(pos, copy);
                var acc = new HashSet<string>();
                NamesIn(copy, acc);
                AddNames(doc, [.. acc.OrderBy(x => x, StringComparer.Ordinal)]);
                return true;
            }
            if (idx is { } ix)
            {
                var at = (JArray)pt["Value"]!; var aS = (JArray)ps["Value"]!;
                if (ix >= at.Count || ix >= aS.Count) throw new InvalidOperationException($"{path}: index {ix} out of range");
                pt = at[ix]; ps = aS[ix];
            }
            curT = pt["Value"] as JArray ?? [];
            curS = ps["Value"] as JArray ?? [];
        }
        return false;
    }

    static void NamesIn(JToken o, HashSet<string> acc)
    {
        if (o is JObject obj)
        {
            foreach (var k in new[] { "Name", "StructType", "EnumType", "ArrayType" })
                if (obj[k]?.Type == JTokenType.String) acc.Add((string)obj[k]!);
            foreach (var pr in obj.Properties()) NamesIn(pr.Value, acc);
        }
        else if (o is JArray a) foreach (var v in a) NamesIn(v, acc);
    }

    static JToken Prune(JToken p, List<(string Name, int? Index)> rest, string path)
    {
        if (rest.Count == 0) return p;
        var (name, idx) = rest[0];
        if (idx != null) throw new InvalidOperationException($"{path}: cannot add a value inside a missing array");
        if (p["Value"] is not JArray v) return p;
        var keep = v.FirstOrDefault(x => (string?)x["Name"] == name) ?? throw new InvalidOperationException($"{path}: {name} not found in the stock copy");
        p["Value"] = new JArray(Prune(keep.DeepClone(), rest.Skip(1).ToList(), path));
        return p;
    }

    public static void SetCurve(JObject doc, JArray pts)
    {
        var arr = doc["Exports"]![0]!["Data"]![0]!["Value"]![0]!;
        var keys = (JArray)arr["Value"]!;
        var tmpl = keys[Math.Min(1, keys.Count - 1)];
        var outKeys = new JArray();
        for (var i = 0; i < pts.Count; i++)
        {
            var k = tmpl.DeepClone();
            k["Name"] = i.ToString(CultureInfo.InvariantCulture);
            k["Value"]![0]!["Name"] = i.ToString(CultureInfo.InvariantCulture);
            var val = (JObject)k["Value"]![0]!["Value"]!;
            val["InterpMode"] = "RCIM_Linear";
            val["TangentMode"] = "RCTM_Auto";
            val["Time"] = Num(pts[i][0]);
            val["Value"] = Num(pts[i][1]);
            val["ArriveTangent"] = 0.0;
            val["LeaveTangent"] = 0.0;
            outKeys.Add(k);
        }
        arr["Value"] = outKeys;
        AddNames(doc, [.. Enumerable.Range(0, pts.Count).Select(i => i.ToString(CultureInfo.InvariantCulture))]);
    }

    public static string ResolveEk(JObject doc, string ek, string carId)
    {
        if (ek != "carrow") return ek;
        var r = DtCarsRow(doc, carId) ?? throw new KeyNotFoundException($"no DT_Cars row for {carId}");
        return "row:" + (string?)r["Name"];
    }

    // ---------------------------------------------------------------- tunes

    public static string TunePath(string carId) => Path.Combine(TunerSource.TunesDir, carId + ".json");

    public static JObject LoadTune(string carId)
    {
        try { if (File.Exists(TunePath(carId))) return Parse(File.ReadAllText(TunePath(carId))); }
        catch { }
        return new JObject { ["car"] = carId, ["edits"] = new JObject(), ["curves"] = new JObject(), ["history"] = new JArray() };
    }

    public static void SaveTuneFile(string carId, JObject t)
    {
        Directory.CreateDirectory(TunerSource.TunesDir);
        var p = TunePath(carId);
        File.WriteAllText(p + ".tmp", t.ToString(Formatting.Indented));
        File.Move(p + ".tmp", p, true);
    }

    public static JObject SaveTune(string carId, JObject edits, JObject curves, string note = "")
    {
        var t = LoadTune(carId);
        t["edits"] = edits;
        t["curves"] = curves;
        var h = t["history"] as JArray ?? [];
        h.Add(new JObject
        {
            ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ["action"] = "save",
            ["edits"] = edits.Count, ["curves"] = new JArray(curves.Properties().Select(p => p.Name).OrderBy(x => x)), ["note"] = note,
        });
        while (h.Count > 200) h.RemoveAt(0);
        t["history"] = h;
        SaveTuneFile(carId, t);
        return t;
    }
}
