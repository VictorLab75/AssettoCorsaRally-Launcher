using System.Globalization;
using System.Text.RegularExpressions;
using AcrLauncher.Core;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using UAssetAPI;
using UAssetAPI.UnrealTypes;
using M = AcrLauncher.Content.Tuner.TunerModel;

namespace AcrLauncher.Content.Tuner;

/// <summary>
/// The Car Tuner as the launcher runs it (ACR Launcher Prototype): cars, car views, the extras (DB row checks, tyres,
/// menu card) and the tune container. Port of the Car Tuner's server.py / tuner_core.py / tuner_extras.py; the parts
/// that need the author's own tools (sound lab, Car Studio, Ollama, conversion workspaces) are left out.
/// "Apply" + "Pack &amp; install" become one step: <see cref="Install"/> writes the saved tune into copies of the car's
/// packages and installs them as the car's tune container (<see cref="CarTunes"/>); <see cref="Uninstall"/> removes it.
/// </summary>
public sealed partial class TunerService(TunerSource source, Func<IReadOnlyList<PakMod>> mods, Func<SetupLabels?> labels)
{
    public TunerSource Source => source;
    readonly Dictionary<string, (TunerCar Car, string Name)> _mods = new(StringComparer.OrdinalIgnoreCase);
    List<(string CarId, PakMod Mod, PakMod? Fix)>? _modList;
    JObject? _stockMeta;
    Dictionary<string, double>? _gears;
    readonly object _lock = new();

    /// <summary>Drops what was read (mods switched, game updated).</summary>
    public void Reset()
    {
        lock (_lock) { _mods.Clear(); _modList = null; _stockMeta = null; _gears = null; }
    }

    List<(string CarId, PakMod Mod, PakMod? Fix)> ModList()
    {
        lock (_lock) return _modList ??= source.ModCars(mods());
    }

    // ---------------------------------------------------------------- cars

    public TunerCar Car(string id, string kind, Action<string>? say = null, CancellationToken ct = default)
    {
        if (kind == "stock")
            return source.StockCars().FirstOrDefault(c => c.Id.Equals(id, StringComparison.OrdinalIgnoreCase))
                   ?? throw new KeyNotFoundException($"stock car {id} not found");
        lock (_lock) if (_mods.TryGetValue(id, out var c)) return c.Car;
        var m = ModList().FirstOrDefault(x => x.CarId.Equals(id, StringComparison.OrdinalIgnoreCase));
        if (m.Mod == null) throw new KeyNotFoundException($"modded car {id} not found (is its mod switched on?)");
        var car = source.EnsureMod(m.CarId, m.Mod, m.Fix, say ?? (_ => { }), ct);
        car.Name = NameOf(car);
        lock (_lock) _mods[id] = (car, car.Name);
        return car;
    }

    static string NameOf(TunerCar car)
    {
        try
        {
            var da = M.Doc(car.Da);
            if (da != null && M.Prop(M.ExportData(da, "main"), "ScreenName") is { } p)
            {
                var inv = p["CultureInvariantString"];
                if (inv?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)inv)) return (string)inv!;
                if (p["Value"]?.Type == JTokenType.String && !string.IsNullOrWhiteSpace((string?)p["Value"])) return (string)p["Value"]!;
            }
        }
        catch { }
        return M.SplitCamel(car.Id);
    }

    public JObject CarsJson(Action<string>? say = null, CancellationToken ct = default)
    {
        var modsOut = new JArray();
        foreach (var (id, mod, fix) in ModList())
        {
            try
            {
                var car = Car(id, "mod", say, ct);
                var view = CarView(car);
                modsOut.Add(new JObject
                {
                    ["id"] = car.Id, ["name"] = car.Name, ["workspace"] = mod.Name + (fix != null ? " + launcher fix" : ""),
                    ["mod"] = mod.Id, ["metrics"] = Metrics(view), ["installed"] = InstalledJson(car.Id),
                });
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                modsOut.Add(new JObject { ["id"] = id, ["name"] = M.SplitCamel(id), ["workspace"] = mod.Name, ["error"] = e.Message, ["metrics"] = new JObject() });
            }
        }
        var meta = StockMeta();
        var stock = new JArray(source.StockCars().Select(c => new JObject
        {
            ["id"] = c.Id, ["name"] = (string?)meta[c.Id]?["_name"] ?? M.SplitCamel(c.Id), ["metrics"] = meta[c.Id] is JObject o ? Strip(o) : new JObject(),
        }));
        return new JObject { ["mods"] = modsOut, ["stock"] = stock };

        static JObject Strip(JObject o) { var c = (JObject)o.DeepClone(); c.Remove("_name"); return c; }
    }

    JObject StockMeta()
    {
        lock (_lock) if (_stockMeta != null) return _stockMeta;
        var meta = new JObject();
        foreach (var c in source.StockCars())
        {
            try
            {
                c.Name = NameOf(c);
                var m = Metrics(CarView(c));
                m["_name"] = c.Name;
                meta[c.Id] = m;
            }
            catch (Exception e) { meta[c.Id] = new JObject { ["error"] = e.Message }; }
        }
        lock (_lock) _stockMeta = meta;
        return meta;
    }

    static JObject Metrics(JObject view)
    {
        var f = FieldValues(view);
        var m = new JObject
        {
            ["mass"] = f.GetValueOrDefault("DA|main|MassKG"), ["traction"] = f.GetValueOrDefault("DA|main|Drivetrain.TractionType"),
            ["limiter"] = f.GetValueOrDefault("DA|main|EngineData.Limiter"),
        };
        if (view["curves"]?["torque"] is JArray tq && tq.Count > 0)
        {
            var pk = tq.MaxBy(p => M.Num(p[1]))!;
            var pw = tq.MaxBy(p => M.Num(p[0]) * M.Num(p[1]))!;
            m["torque_nm"] = Math.Round(M.Num(pk[1]), 1);
            m["torque_rpm"] = pk[0]!.DeepClone();
            m["power_kw"] = Math.Round(M.Num(pw[0]) * M.Num(pw[1]) * 2 * Math.PI / 60 / 1000, 1);
            m["power_rpm"] = pw[0]!.DeepClone();
        }
        return m;
    }

    static Dictionary<string, JToken?> FieldValues(JObject view)
    {
        var d = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        foreach (var f in view["fields"] as JArray ?? []) d[(string)f["id"]!] = f["value"];
        return d;
    }

    M.SetupDef? SetupDef(string key)
    {
        var l = labels();
        if (l == null) return null;
        var last = key[(key.LastIndexOf('.') + 1)..];
        var v = l.Values.GetValueOrDefault(last);
        return new M.SetupDef(v?.Name, string.IsNullOrEmpty(v?.Unit) ? null : v!.Unit, l.PhysicsPaths.GetValueOrDefault(key));
    }

    public JObject CarView(TunerCar car)
    {
        var pk = M.Packages(car, source.StockRoot);
        var fields = new List<JObject>();
        var curves = new JObject();
        JToken setup = JValue.CreateNull();
        foreach (var (role, path) in pk)
        {
            var doc = M.Doc(path);
            if (doc == null) continue;
            if (role.StartsWith("FC_", StringComparison.Ordinal))
            {
                try { curves[role[3..].ToLowerInvariant()] = M.CurvePoints(doc); }
                catch (Exception e) { curves[role[3..].ToLowerInvariant()] = new JObject { ["error"] = e.Message }; }
                continue;
            }
            fields.AddRange(M.FlattenPackage(role, doc, car.Id));
            if (role == "Presets")
            {
                try { setup = (JToken?)M.SetupView(doc, SetupDef) ?? JValue.CreateNull(); }
                catch (Exception e) { setup = new JObject { ["error"] = e.Message }; }
            }
        }
        if (string.IsNullOrEmpty(car.Name)) car.Name = NameOf(car);
        var view = new JObject
        {
            ["id"] = car.Id, ["kind"] = car.Kind, ["name"] = car.Name,
            ["packages"] = new JObject(pk.Select(kv => new JProperty(kv.Key, Rel(kv.Value)))),
            ["fields"] = new JArray(fields), ["curves"] = curves, ["setup"] = setup,
        };
        if (car.IsMod)
        {
            view["workspace"] = car.Mod?.Name;
            view["tune"] = M.LoadTune(car.Id);
            view["installed"] = InstalledJson(car.Id);
            view["stock_packages"] = new JArray(pk.Where(kv => !kv.Value.StartsWith(car.Root, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key));
        }
        return view;

        string Rel(string p) =>
            p.StartsWith(car.Root, StringComparison.OrdinalIgnoreCase) ? Path.GetRelativePath(car.Root, p).Replace('\\', '/')
            : "game: " + Path.GetRelativePath(source.StockRoot, p).Replace('\\', '/');
    }

    // ---------------------------------------------------------------- gears, DB tables

    public Dictionary<string, double> GearTable()
    {
        lock (_lock) if (_gears != null) return _gears;
        var g = new Dictionary<string, double>(StringComparer.Ordinal);
        var files = new List<string> { Path.Combine(source.StockRoot, "Data", "Database", "Main", "Customization", "DT_Gears.json") };
        lock (_lock) files.AddRange(_mods.Values.Select(c => Path.Combine(c.Car.Root, "Data", "Database", "Main", "Customization", "DT_Gears.json")));
        foreach (var f in files)
        {
            if (M.Doc(f) is not { } d) continue;
            foreach (var r in M.Rows(d) ?? [])
                foreach (var x in r["Value"] as JArray ?? [])
                    if ((string?)x["Name"] == "Value" && (string?)r["Name"] is { } n) g.TryAdd(n, M.Num(x["Value"]));
        }
        lock (_lock) _gears = g;
        return g;
    }

    static readonly string[] DbSubs = ["Customization", "CarSelection", "Common"];

    IEnumerable<string> DbDirs(TunerCar? car)
    {
        yield return Path.Combine(source.StockRoot, "Data", "Database", "Main");
        if (car is { IsMod: true }) yield return Path.Combine(car.Root, "Data", "Database", "Main");
    }

    /// <summary>Rows of DT_&lt;stem&gt; (stock + the mod's own copy, the mod's rows win): name → raw row.</summary>
    Dictionary<string, JObject> Table(TunerCar? car, string stem)
    {
        var rows = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var d in DbDirs(car))
            foreach (var sub in DbSubs)
                if (M.Doc(Path.Combine(d, sub, stem + ".json")) is { } doc)
                    foreach (var r in (M.Rows(doc) ?? []).OfType<JObject>())
                        if ((string?)r["Name"] is { } n) rows[n] = r;
        return rows;
    }

    static readonly Dictionary<string, string> RowTables = new()
    {
        ["SupportedWheels"] = "DT_WheelsSets", ["DefaultMasterCylindersSet"] = "DT_MasterCylindersSets",
        ["DefaultGearsSet"] = "DT_GearsSets", ["GearsSet"] = "DT_GearsSets", ["SupportedGearsSets"] = "DT_GearsSetsLists",
        ["Discs"] = "DT_Discs", ["Manufacturer"] = "DT_Manufacturers", ["Class"] = "DT_CarsClasses",
        ["SteeringAngle"] = "DT_SteeringAngles", ["MasterCylinderFront"] = "DT_MasterCylinders", ["MasterCylinderRear"] = "DT_MasterCylinders",
    };
    static readonly string[] GearKeys = ["Ratio", "Gears", "PrimaryGear", "GearR"];

    [GeneratedRegex(@"\[\d+\]$")]
    private static partial Regex IndexEndRe();

    static string? TableFor(string path)
    {
        var segs = path.Split('#')[0].Split('.');
        if (segs.Length < 2 || segs[^1] != "Row") return null;
        var key = IndexEndRe().Replace(segs[^2], "");
        if (RowTables.TryGetValue(key, out var t)) return t;
        if (key.EndsWith("Ratio", StringComparison.Ordinal) || GearKeys.Contains(key)) return "DT_Gears";
        return null;
    }

    JObject RowRefs(TunerCar car, JArray fields)
    {
        var refs = new JObject();
        var options = new JObject();
        foreach (var f in fields)
        {
            if (TableFor((string?)f["path"] ?? "") is not { } tb) continue;
            if (options[tb] == null) options[tb] = new JArray(Table(car, tb).Keys.OrderBy(x => x, StringComparer.Ordinal));
            if (((JArray)options[tb]!).Count == 0) continue;
            refs[(string)f["id"]!] = new JObject { ["table"] = tb };
        }
        return new JObject { ["refs"] = refs, ["options"] = options };
    }

    JObject MenuOptions(TunerCar car)
    {
        var res = new Dictionary<string, SortedSet<string>>();
        foreach (var d in DbDirs(car))
        {
            if (M.Doc(Path.Combine(d, "CarSelection", "DT_Cars.json")) is not { } doc) continue;
            foreach (var r in M.Rows(doc) ?? [])
                foreach (var (k, v) in RowDict(r))
                    if (M.MenuFields.Contains(k) && v is JObject o && o["Row"] is { } row && row.Type == JTokenType.String)
                    {
                        var s = (string)row!;
                        if (s.Length == 0 || s == "None") continue;
                        if (!res.TryGetValue(k + ".Row", out var set)) res[k + ".Row"] = set = new SortedSet<string>(StringComparer.Ordinal);
                        set.Add(s);
                    }
        }
        return new JObject(res.Select(kv => new JProperty(kv.Key, new JArray(kv.Value))));
    }

    public JObject Extras(TunerCar car)
    {
        var view = CarView(car);
        return new JObject
        {
            ["rows"] = RowRefs(car, (JArray)view["fields"]!),
            ["images"] = new JObject { ["menu"] = new JArray(), ["studio"] = new JArray() },
            ["menu_options"] = MenuOptions(car),
            ["ollama"] = JValue.CreateNull(),
            ["draft"] = DraftDescription(view),
        };
    }

    // ---------------------------------------------------------------- generic values (tuner_extras.pyval)

    static JToken? PyVal(JToken? p)
    {
        if (p == null) return null;
        var t = M.ShortType(p);
        var v = p["Value"];
        switch (t)
        {
            case "Map":
                return new JArray((v as JArray ?? []).Select(kv => new JArray(PyVal(kv[0]), PyVal(kv[1]))));
            case "Array":
                return new JArray((v as JArray ?? []).Select(PyVal));
            case "Struct":
                if (v is JArray a && a.Count > 0 && a[0] is JObject f && f["Name"] != null && M.ShortType(f) != "Vector")
                {
                    var o = new JObject();
                    foreach (var x in a) o[(string?)x["Name"] ?? "None"] = PyVal(x);
                    return o;
                }
                if (v is JArray one && one.Count == 1) return PyVal(one[0]);
                return v;
            case "SoftObject":
                return v?["AssetPath"]?["PackageName"];
            case "Text":
                return p["CultureInvariantString"];
        }
        if (v?.Type == JTokenType.String && (string?)v is "+0" or "-0") return new JValue(0.0);
        return v;
    }

    static Dictionary<string, JToken?> RowDict(JToken row)
    {
        var d = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        foreach (var p in row["Value"] as JArray ?? []) d[(string?)p["Name"] ?? "None"] = PyVal(p);
        return d;
    }

    static string? RowName(JToken? x) => x is JObject o ? (string?)o["Row"] : x?.Type == JTokenType.String ? (string?)x : null;

    // ---------------------------------------------------------------- tyres

    [GeneratedRegex(@"_(\d+(?:\.\d+)?)x(\d+(?:\.\d+)?)_")]
    private static partial Regex DiscRe();

    JObject? TyreDa(string? softPath)
    {
        if (string.IsNullOrEmpty(softPath)) return null;
        var p = Path.Combine([source.StockRoot, .. softPath.Replace("/Game/", "").Split('/')]) + ".json";
        if (M.Doc(p) is not { } d) return null;
        var data = new Dictionary<string, JToken?>();
        foreach (var x in d["Exports"]?[0]?["Data"] as JArray ?? []) data[(string?)x["Name"] ?? ""] = PyVal(x);
        var dd = data.GetValueOrDefault("Data") as JObject;
        var td = dd?["Data"] as JObject;
        var md = dd?["ModelData"] as JObject;
        var ls = md?["LoadSensData"] as JObject;
        var pr = md?["PressureData"] as JObject;
        var th = dd?["ThermalData"] as JObject;
        return new JObject
        {
            ["asset"] = softPath[(softPath.LastIndexOf('/') + 1)..], ["radius"] = td?["Radius"], ["width"] = td?["Width"],
            ["mass"] = td?["Mass"], ["mux"] = ls?["MuX0"], ["muy"] = ls?["MuY0"], ["p_ideal"] = pr?["PressureIdeal"],
            ["opt_temp"] = th?["OptimumTemperature"],
        };
    }

    /// <summary>The car's wheel set: per compound, front/rear tyre (size, grip), rim, disc, caliper, pad.</summary>
    public JObject Tyres(TunerCar car, string wheelsRow)
    {
        var ws = Table(car, "DT_WheelsSets");
        if (!ws.TryGetValue(wheelsRow, out var wsRow))
            return new JObject { ["error"] = $"DT_WheelsSets has no row '{wheelsRow}'", ["compounds"] = new JArray() };
        var wheels = Table(car, "DT_Wheels");
        var tires = Table(car, "DT_Tires");
        var res = new JArray();
        foreach (var pair in RowDict(wsRow).GetValueOrDefault("Wheels") as JArray ?? [])
        {
            var compName = RowName(pair[0]);
            var wh = pair[1] as JObject;
            var ent = new JObject { ["compound"] = compName };
            foreach (var axle in new[] { "Front", "Rear" })
            {
                var wrow = RowName(wh?[axle]);
                var w = wrow != null && wheels.TryGetValue(wrow, out var wr) ? RowDict(wr) : [];
                var tire = RowName(w.GetValueOrDefault("Tire"));
                var disc = RowName(w.GetValueOrDefault("Disc"));
                var info = new JObject
                {
                    ["wheel"] = wrow, ["tire"] = tire, ["rim"] = RowName(w.GetValueOrDefault("Rim")), ["disc"] = disc,
                    ["caliper"] = RowName(w.GetValueOrDefault("Caliper")), ["pad"] = RowName(w.GetValueOrDefault("Pad")),
                };
                if (DiscRe().Match(disc ?? "") is { Success: true } m)
                {
                    info["disc_d_mm"] = double.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture);
                    info["disc_t_mm"] = double.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                }
                if (tire != null && tires.TryGetValue(tire, out var tr))
                {
                    var td = RowDict(tr);
                    info["model"] = td.GetValueOrDefault("ModelName");
                    info["dim"] = td.GetValueOrDefault("DimensionCode");
                    string? phys = null;
                    foreach (var kv in td.GetValueOrDefault("PhysicsData") as JArray ?? [])
                        if (RowName(kv[0]) == compName) phys = (string?)kv[1];
                    info["physics"] = TyreDa(phys);
                }
                ent[axle.ToLowerInvariant()] = info;
            }
            res.Add(ent);
        }
        return new JObject { ["row"] = wheelsRow, ["compounds"] = res };
    }

    // ---------------------------------------------------------------- description draft (data only)

    static Dictionary<string, JToken> Facts(JObject view)
    {
        var f = FieldValues(view);
        var card = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        foreach (var x in view["fields"] as JArray ?? []) if ((string?)x["role"] == "DT_Cars") card[(string)x["path"]!] = x["value"];
        var res = new Dictionary<string, JToken?>
        {
            ["name"] = card.GetValueOrDefault("Name") ?? f.GetValueOrDefault("DA|main|ScreenName") ?? view["name"],
            ["manufacturer"] = card.GetValueOrDefault("Manufacturer.Row"), ["class"] = card.GetValueOrDefault("Class.Row"),
            ["year_from"] = card.GetValueOrDefault("Years.Years#X"), ["year_to"] = card.GetValueOrDefault("Years.Years#Y"),
            ["engine"] = card.GetValueOrDefault("EngineType.Row"), ["position"] = card.GetValueOrDefault("EnginePosition.Row"),
            ["induction"] = card.GetValueOrDefault("Induction.Row"), ["drive"] = card.GetValueOrDefault("WheelDrive.Row"),
            ["gearbox"] = card.GetValueOrDefault("GearType.Row"), ["displacement_cc"] = card.GetValueOrDefault("Displacement"),
            ["power_hp"] = card.GetValueOrDefault("Power"), ["power_rpm"] = card.GetValueOrDefault("PowerRpm"),
            ["torque_nm"] = card.GetValueOrDefault("Torque"), ["torque_rpm"] = card.GetValueOrDefault("TorqueRpm"),
            ["weight_kg"] = card.GetValueOrDefault("Weight"), ["restrictor_mm"] = f.GetValueOrDefault("DA|main|EngineData.EngineRestrictorD"),
            ["limiter_rpm"] = f.GetValueOrDefault("DA|main|EngineData.Limiter"), ["traction"] = f.GetValueOrDefault("DA|main|Drivetrain.TractionType"),
        };
        if (view["curves"]?["torque"] is JArray tq && tq.Count > 0)
        {
            var pw = tq.MaxBy(p => M.Num(p[0]) * M.Num(p[1]))!;
            res["curve_power_hp"] = Math.Round(M.Num(pw[0]) * M.Num(pw[1]) * 2 * Math.PI / 60 / 745.7);
            res["curve_power_rpm"] = pw[0];
            var pk = tq.MaxBy(p => M.Num(p[1]))!;
            res["curve_torque_nm"] = Math.Round(M.Num(pk[1]));
            res["curve_torque_rpm"] = pk[0];
        }
        return res.Where(kv => kv.Value != null && kv.Value.Type != JTokenType.Null && !(kv.Value.Type == JTokenType.String && (string?)kv.Value == ""))
                  .ToDictionary(kv => kv.Key, kv => kv.Value!);
    }

    [GeneratedRegex(@"(?<=[a-z])(?=\d)")]
    private static partial Regex LetterDigitRe();
    [GeneratedRegex(@"([A-Za-z]+?)(\d+)")]
    private static partial Regex GearTypeRe();

    /// <summary>A plain draft from the car's data only (no history it does not hold).</summary>
    public static string DraftDescription(JObject view)
    {
        var x = Facts(view);
        string S(string k) => x.TryGetValue(k, out var v) ? (v.Type == JTokenType.String ? (string)v! : Convert.ToString(((JValue)v).Value, CultureInfo.InvariantCulture) ?? "") : "";
        double? D(string k) => x.TryGetValue(k, out var v) && v.Type is JTokenType.Integer or JTokenType.Float ? (double)v : null;
        var parts = new List<string>();
        var yr = S("year_from") is { Length: > 0 } y1 ? (S("year_to") is { Length: > 0 } y2 && y2 != y1 ? $"{y1}-{y2}" : y1) : "";
        var head = string.Join(" ", new[] { S("name"), yr.Length > 0 ? $"({yr})" : "" }.Where(s => s.Length > 0));
        var eng = new List<string>();
        if (D("displacement_cc") is { } cc) eng.Add((cc / 1000.0).ToString("0.0", CultureInfo.InvariantCulture) + "-litre");
        if (S("induction") is { Length: > 0 } ind && ind is not ("Volumetric" or "NA" or "Natural")) eng.Add(ind.ToLowerInvariant());
        if (S("engine") is { Length: > 0 } en) eng.Add(LetterDigitRe().Replace(en, " ").ToLowerInvariant());
        var s = head + (eng.Count > 0 ? ": " + string.Join(" ", eng) + " engine" : "");
        if (S("position") is { Length: > 0 } pos) s += $", {pos.ToLowerInvariant()}-mounted";
        if (D("restrictor_mm") is { } rr && rr != 0) s += $" with a {rr.ToString("G", CultureInfo.InvariantCulture)} mm restrictor";
        parts.Add(s);
        var pw = S("power_hp") is { Length: > 0 } p1 ? p1 : S("curve_power_hp");
        if (pw.Length > 0)
        {
            var r = S("power_rpm") is { Length: > 0 } r1 ? r1 : S("curve_power_rpm");
            var t = S("torque_nm") is { Length: > 0 } t1 ? t1 : S("curve_torque_nm");
            var tr = S("torque_rpm") is { Length: > 0 } t2 ? t2 : S("curve_torque_rpm");
            parts.Add($"about {pw} hp" + (r.Length > 0 ? $" at {r} rpm" : "") + (t.Length > 0 ? $" and {t} Nm" + (tr.Length > 0 ? $" at {tr} rpm" : "") : ""));
        }
        var drv = S("drive") switch { "Four" => "four-wheel drive", "Front" => "front-wheel drive", "Rear" => "rear-wheel drive", _ => "" };
        if (drv.Length > 0) parts.Add(drv);
        if (S("gearbox") is { Length: > 0 } gb)
            parts.Add(GearTypeRe().Match(gb) is { Success: true } m ? $"{m.Groups[2].Value}-speed {m.Groups[1].Value.ToLowerInvariant()} gearbox" : gb);
        if (D("weight_kg") is { } kg) parts.Add(kg.ToString("G", CultureInfo.InvariantCulture) + " kg");
        return parts[0] + (parts.Count > 1 ? ", " + string.Join(", ", parts.Skip(1)) : "") + ".";
    }

    // ---------------------------------------------------------------- the tune container

    JObject InstalledJson(string carId)
    {
        var g = source.Game;
        var dir = CarTunes.CarDir(g, carId);
        var on = File.Exists(Path.Combine(dir, CarTunes.StemFor(carId) + ".utoc"));
        var off = File.Exists(Path.Combine(CarTunes.DisabledCarDir(g, carId), CarTunes.StemFor(carId) + ".utoc"));
        var t = M.LoadTune(carId);
        var inst = t["installed"] as JObject;
        var res = new JObject { ["on"] = on, ["off"] = off, ["info"] = inst?.DeepClone() };
        // the tune container was made from the car as its mod (and fix) shipped it then: a changed mod, fix or game
        // build needs it made again
        if (inst != null && (on || off))
        {
            var fp = File.Exists(Path.Combine(source.ModDir(carId), "fingerprint.txt")) ? File.ReadAllText(Path.Combine(source.ModDir(carId), "fingerprint.txt")) : "";
            res["stale"] = (string?)inst["fingerprint"] != fp;
        }
        return res;
    }

    /// <summary>A package the tune may write: it reads and writes back byte for byte as it is (nothing lost in the round trip).
    /// Each edited value is then checked read back from the written package.</summary>
    static bool RoundTrips(string legacyFile, UAssetAPI.Unversioned.Usmap usmap, out string why)
    {
        why = "";
        try
        {
            var a = new UAsset(legacyFile, EngineVersion.VER_UE5_6, usmap);
            // exports UAssetAPI can't lay out (a blueprint's components without their parent classes) stay raw bytes and
            // are written back as they are; the values the tuner edits are in exports it reads
            a.Write(out var head, out var data);
            if (head.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(legacyFile)) &&
                data.ToArray().AsSpan().SequenceEqual(File.ReadAllBytes(Path.ChangeExtension(legacyFile, ".uexp")))) return true;
            why = "it doesn't write back exactly as the mod has it";
            return false;
        }
        catch (Exception e) when (e is not OutOfMemoryException) { why = e.Message; return false; }
    }

    /// <summary>
    /// Writes the saved tune into copies of the car's packages (tuner_core.apply_tune: a value the car leaves at its class
    /// default is copied in from a stock car that sets it; a value back at its built value is left as built), checks each
    /// written value read back, packs them (retoc to-zen + verify), reads the container back through retoc, and puts it in
    /// ~mods\AcrLauncher Tunes\&lt;car&gt;. Game files are only touched at the end, with the game closed.
    /// </summary>
    public JObject Install(string carId, Action<string> say, CancellationToken ct, bool packOnly = false)
    {
        var car = Car(carId, "mod", say, ct);
        var tune = M.LoadTune(carId);
        var edits = tune["edits"] as JObject ?? [];
        var curves = tune["curves"] as JObject ?? [];
        var report = new JObject
        {
            ["car"] = carId, ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture),
            ["packages"] = new JArray(), ["warnings"] = new JArray(), ["installed"] = false,
        };
        var warnings = (JArray)report["warnings"]!;
        void Warn(string s) => warnings.Add(s);
        if (edits.Count == 0 && curves.Count == 0) throw new InvalidOperationException(("The saved tune changes nothing: save some changes first."));
        if (!packOnly && GameProcess.IsRunning()) throw new InvalidOperationException(("Close the game first: the tune is written into its mods folder."));

        var pk = M.Packages(car, source.StockRoot);
        var byPkg = new SortedDictionary<string, List<(string Fid, JObject Ed)>>(StringComparer.Ordinal);
        foreach (var kv in edits)
            byPkg.TryAdd(kv.Key.Split('|')[0], []);
        foreach (var kv in edits) byPkg[kv.Key.Split('|')[0]].Add((kv.Key, (JObject)kv.Value!));
        foreach (var kv in curves)
        {
            var role = "FC_" + char.ToUpperInvariant(kv.Key[0]) + kv.Key[1..];
            if (!byPkg.TryGetValue(role, out var l)) byPkg[role] = l = [];
            l.Add(("curve:" + kv.Key, (JObject)kv.Value!));
        }

        var work = Path.Combine(source.Game.Root, "AcrLauncher-tunerwork", CarTunes.StemFor(carId) + "-build");
        TableMerge.DeleteDir(work);
        var conv = Path.Combine(work, "conv");
        var legacyRoot = Path.Combine(car.Legacy!, "acr", "Content");
        var usmap = source.Mappings;
        var written = new List<(string Rel, string Role, List<(string Fid, JToken? Value)> Changed)>();
        try
        {
            foreach (var (role, eds) in byPkg)
            {
                ct.ThrowIfCancellationRequested();
                if (role == "DT_Cars")
                {
                    Warn(string.Format("{0}: menu card values are shown only; {1} change(s) not written (the merged tables pak owns DT_Cars).", role, eds.Count));
                    continue;
                }
                if (!pk.TryGetValue(role, out var jp)) { Warn(string.Format("{0}: package not found for this car, {1} change(s) skipped", role, eds.Count)); continue; }
                if (!jp.StartsWith(car.Root, StringComparison.OrdinalIgnoreCase))
                {
                    Warn(string.Format("{0}: the car uses one of the game's packages; the game's packages are not written, {1} change(s) skipped", role, eds.Count));
                    continue;
                }
                var rel = Path.GetRelativePath(car.Root, jp)[..^5] + ".uasset";
                var legacyFile = Path.Combine(legacyRoot, rel);
                if (!File.Exists(legacyFile)) { Warn(string.Format("{0}: the package wasn't unpacked, {1} change(s) skipped", role, eds.Count)); continue; }
                if (!RoundTrips(legacyFile, usmap, out var why))
                {
                    Warn(string.Format("{0}: can't be written safely ({1}); {2} change(s) skipped", role, why, eds.Count));
                    continue;
                }
                var doc = M.Clone(M.Doc(jp)!);
                var changed = new List<(string Fid, JToken? Value)>();
                foreach (var (fid, ed) in eds)
                {
                    try
                    {
                        if (fid.StartsWith("curve:", StringComparison.Ordinal))
                        {
                            M.SetCurve(doc, (JArray)ed["points"]!);
                            changed.Add((fid, null));
                            continue;
                        }
                        var (_, ek0, path, comp) = M.SplitFid(fid);
                        var ek = M.ResolveEk(doc, ek0, carId);
                        JToken? cur;
                        try { cur = M.GetLeaf(doc, ek, path, comp); }
                        catch (Exception e) when (e is KeyNotFoundException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException)
                        {
                            var (sd, sid) = FindStockWith(fid);
                            if (sd == null) { Warn(string.Format("{0}: not on this car and no stock car sets it", fid)); continue; }
                            M.InsertFromStock(doc, ek, path, sd);
                            Warn(string.Format("{0}: added (copied from {1}, was the class default)", fid, sid!));
                            cur = null;
                        }
                        var was = ed["was"];
                        if (cur != null && was != null && was.Type != JTokenType.Null && !Same(cur, was) && !Same(cur, ed["value"]))
                            Warn(string.Format("{0}: the car's value {1} differs from the one the tune started from {2} (mod updated?); tune value written",
                                fid, cur.ToString(Formatting.None), was.ToString(Formatting.None)));
                        M.SetLeaf(doc, ek, path, comp, ed["value"]!);
                        changed.Add((fid, ed["value"]));
                    }
                    catch (Exception e) when (e is not OperationCanceledException) { Warn($"{fid}: {e.Message}"); }
                }
                if (changed.Count == 0) continue;

                // JSON → package (uajson fromjson), next to the mod's own legacy packages for blueprint layouts
                M.CollectNames(doc);
                var a = UAsset.DeserializeJson(doc.ToString(Formatting.None));
                a.Mappings = usmap;
                a.FilePath = legacyFile;
                var outFile = Path.Combine(conv, "acr", "Content", rel);
                Directory.CreateDirectory(Path.GetDirectoryName(outFile)!);
                a.Write(outFile);
                foreach (var ext in new[] { ".ubulk", ".uptnl" })
                    if (File.Exists(Path.ChangeExtension(legacyFile, ext))) File.Copy(Path.ChangeExtension(legacyFile, ext), Path.ChangeExtension(outFile, ext), true);

                // read back: every value as written
                var back = M.Parse(new UAsset(outFile, EngineVersion.VER_UE5_6, usmap).SerializeJson(Formatting.None));
                var bad = new JArray();
                foreach (var (fid, v) in changed)
                {
                    if (v == null)
                    {
                        var got = M.CurvePoints(back);
                        var want = (JArray)curves[fid[6..]]!["points"]!;
                        if (got.Count != want.Count || got.Zip(want).Any(pq => Math.Abs(M.Num(pq.First[0]) - M.Num(pq.Second[0])) > 1e-4 * Math.Max(1, Math.Abs(M.Num(pq.Second[0])))
                                                                        || Math.Abs(M.Num(pq.First[1]) - M.Num(pq.Second[1])) > 1e-4 * Math.Max(1, Math.Abs(M.Num(pq.Second[1])))))
                            bad.Add($"{fid} read back {got.Count} points, wanted {want.Count} (or values differ)");
                        continue;
                    }
                    var (_, ek, path, comp) = M.SplitFid(fid);
                    var gv = M.GetLeaf(back, M.ResolveEk(back, ek, carId), path, comp);
                    if (!Same(gv, v)) bad.Add($"{fid} read back {gv?.ToString(Formatting.None)}, wanted {v.ToString(Formatting.None)}");
                }
                if (bad.Count > 0) throw new InvalidDataException(string.Format("{0} doesn't read back right once written: {1}", role, string.Join("; ", bad)));
                written.Add((rel.Replace('\\', '/'), role, changed));
                ((JArray)report["packages"]!).Add(new JObject { ["role"] = role, ["package"] = rel.Replace('\\', '/'), ["edits"] = changed.Count, ["readback"] = "ok" });
                say(string.Format("{0}: {1} change(s) written", role, changed.Count));
            }
            if (written.Count == 0) throw new InvalidOperationException(("Nothing could be written: see the warnings."));

            // pack, verify, read the container back through retoc
            say(("Packing the tune…"));
            var built = Path.Combine(work, "built");
            Directory.CreateDirectory(built);
            var stem = CarTunes.StemFor(carId);
            var utoc = Path.Combine(built, stem + ".utoc");
            TableMerge.Run(source.Retoc, "to-zen", conv, utoc, "--version", "UE5_6");
            TableMerge.Run(source.Retoc, "verify", utoc);
            var check = Path.Combine(work, "check");
            Directory.CreateDirectory(check);
            foreach (var f in Directory.EnumerateFiles(source.Game.PaksDir))
                if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f)) && (f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".ucas", StringComparison.OrdinalIgnoreCase)))
                    TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)));
            foreach (var f in Directory.EnumerateFiles(built)) TableMerge.Link(f, Path.Combine(check, Path.GetFileName(f)));
            var backDir = Path.Combine(work, "back");
            if (ModConvert.Extract(source.Retoc, check, backDir, written.Select(w => Path.GetFileName(w.Rel)), ct).Count > 0)
                throw new InvalidDataException(("The tune container doesn't read back the same."));
            foreach (var w in written)
                if (!TableMerge.SameFile(Path.Combine(backDir, "acr", "Content", Path.ChangeExtension(w.Rel, ".uexp")), Path.Combine(conv, "acr", "Content", Path.ChangeExtension(w.Rel, ".uexp"))))
                    throw new InvalidDataException(("The tune container doesn't read back the same."));
            TableMerge.DeleteDir(check);

            if (packOnly)
            {
                report["summary"] = string.Format("Tune packed and checked ({0} package(s)); nothing installed.", written.Count);
                return report;
            }
            if (GameProcess.IsRunning()) throw new InvalidOperationException(("The game was started meanwhile: nothing written. Close it and install again."));
            say(("Installing the tune…"));
            TableMerge.InstallContainer(built, CarTunes.CarDir(source.Game, carId), CarTunes.DisabledCarDir(source.Game, carId));
            report["installed"] = true;
            report["summary"] = string.Format("Tune installed: {0} package(s) in ~mods\\{1}.", written.Count, CarTunes.Folder);
            var fp = File.Exists(Path.Combine(source.ModDir(carId), "fingerprint.txt")) ? File.ReadAllText(Path.Combine(source.ModDir(carId), "fingerprint.txt")) : "";
            var t = M.LoadTune(carId);
            t["installed"] = new JObject
            {
                ["time"] = report["time"], ["fingerprint"] = fp, ["mod"] = car.Mod?.Name, ["fix"] = car.Fix?.Name,
                ["edits"] = edits.DeepClone(), ["curves"] = curves.DeepClone(), ["packages"] = new JArray(written.Select(w => w.Rel)),
            };
            t["last_install"] = report.DeepClone();
            var h = t["history"] as JArray ?? [];
            h.Add(new JObject { ["time"] = report["time"], ["action"] = "install", ["packages"] = new JArray(written.Select(w => w.Role)), ["warnings"] = warnings.Count });
            t["history"] = h;
            M.SaveTuneFile(carId, t);
            return report;
        }
        finally { try { TableMerge.DeleteDir(work); } catch { } }
    }

    /// <summary>Takes the car's tune container out of the game (the saved tune stays).</summary>
    public JObject Uninstall(string carId)
    {
        if (GameProcess.IsRunning()) throw new InvalidOperationException(("Close the game first: the tune is removed from its mods folder."));
        TableMerge.DeleteDir(CarTunes.CarDir(source.Game, carId));
        TableMerge.DeleteDir(CarTunes.DisabledCarDir(source.Game, carId));
        var t = M.LoadTune(carId);
        t.Remove("installed");
        var h = t["history"] as JArray ?? [];
        h.Add(new JObject { ["time"] = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), ["action"] = "uninstall" });
        t["history"] = h;
        M.SaveTuneFile(carId, t);
        return new JObject { ["ok"] = true, ["summary"] = ("Tune removed from the game; the saved tune is kept.") };
    }

    (JObject? Doc, string? Id) FindStockWith(string fid)
    {
        var (role, ek0, path, _) = M.SplitFid(fid);
        foreach (var c in source.StockCars())
        {
            if (!M.Packages(c, source.StockRoot).TryGetValue(role, out var p) || M.Doc(p) is not { } d) continue;
            try
            {
                var ek = M.ResolveEk(d, ek0, c.Id);
                M.Prop(M.ExportData(d, ek), path);
                return (d, c.Id);
            }
            catch (Exception e) when (e is KeyNotFoundException or ArgumentOutOfRangeException or InvalidCastException or NullReferenceException) { }
        }
        return (null, null);
    }

    static bool Same(JToken? a, JToken? b)
    {
        if (a == null || b == null) return a == null && b == null;
        if (a.Type is JTokenType.Integer or JTokenType.Float && b.Type is JTokenType.Integer or JTokenType.Float)
        {
            var x = (double)a; var y = (double)b;
            return Math.Abs(x - y) < 1e-4 * Math.Max(1.0, Math.Abs(y));
        }
        if (a.Type == JTokenType.Boolean || b.Type == JTokenType.Boolean)
            return (a.Type == JTokenType.Boolean ? (bool)a : M.Num(a) != 0) == (b.Type == JTokenType.Boolean ? (bool)b : M.Num(b) != 0);
        return JToken.DeepEquals(a, b) || a.ToString() == b.ToString();
    }
}
