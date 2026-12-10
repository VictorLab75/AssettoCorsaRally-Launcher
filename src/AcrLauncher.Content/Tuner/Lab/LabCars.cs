using System.Globalization;
using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;
using M = AcrLauncher.Content.Tuner.TunerModel;

namespace AcrLauncher.Content.Tuner.Lab;

public sealed class LabTurbo
{
    public double MaxBoost, Wastegate, ReferenceRpm = 3000, Gamma = 1, LagUp = 0.995, LagDn = 0.998;
}

/// <summary>What the lab needs of a car: its engine, gears and sound setup (the lab's car file). Built from the car's
/// own data by <see cref="LabCars.Build"/>; values ACR does not store come from the lab's template (listed in Estimates).</summary>
public sealed class LabCarSpec
{
    public string Name = "";
    public double Mass, WheelRadius = 0.32;
    public double[] Gears = [];
    public Dictionary<string, double> Final = new() { ["tarmac"] = 4.0, ["gravel"] = 4.0 };
    public double[][] PowerLut = [];
    public double IdleRpm = 1000, LimiterRpm = 7000, LimiterHz = 20, EngineInertia = 0.1, CoastRefRpm = 6000, CoastTorque = 80;
    public LabTurbo Turbo = new();
    public double ShiftUpRpm, ShiftDnRpm, ShiftUpS = 0.1, ShiftDnS = 0.1, AutoCutoffS = 0.05, Cda = 0.75, Rolling = 0.015;
    public Dictionary<string, double> GripG = new() { ["tarmac"] = 1.0, ["gravel"] = 0.75 };
    /// <summary>The car's bank, relative to the game's FMod/Desktop folder ("EngExh/General/FMB_X.bank").</summary>
    public string? Bank;
    public string? EngEvent, ExhEvent, TurboEvent, TransEvent, WheelsEvent, GearshiftEvent;
    public Dictionary<string, double> TurboBaseDb = [], TransBaseDb = [];
    public List<string> Estimates = [], Notes = [];
}

/// <summary>One stock car's CarAudioComponent (BC): the events and levels a new car can copy.</summary>
public sealed record StockAudio(string Car, Dictionary<string, string?> Events, Dictionary<string, double> Levels)
{
    public string? Ev(string k) => Events.GetValueOrDefault(k);
    public double Lv(string k) => Levels.GetValueOrDefault(k);
}

/// <summary>
/// The lab's car from the car's data: port of the Car Tuner's lab_create (tuner_extras.py) and lab_physics
/// (tuner_core.py). Nothing is written: the launcher builds the lab car each time the lab starts, tuned or as built.
/// </summary>
public static partial class LabCars
{
    const double Rho0 = 1.2044;   // density curve start on NA cars (air at 20 C, sea level), SDK 06-physics

    /// <summary>The BC's CarAudio properties: events as FMOD paths ("event:/…") or the mod's own GUID ("{…}"), levels, bank.</summary>
    public static (Dictionary<string, string?> Events, Dictionary<string, double> Levels, string? Bank) ReadBc(JObject bc, string? modRoot)
    {
        var ex = (bc["Exports"] as JArray ?? []).FirstOrDefault(e => (string?)e["ObjectName"] == "CarAudio_GEN_VARIABLE");
        var events = new Dictionary<string, string?>(StringComparer.Ordinal);
        var levels = new Dictionary<string, double>(StringComparer.Ordinal);
        string? bank = null;
        foreach (var p in ex?["Data"] as JArray ?? [])
        {
            var n = (string?)p["Name"] ?? "";
            var t = M.ShortType(p);
            if (t == "Object")
            {
                var pkg = ImportPackage(bc, p["Value"]);
                if (n == "CarBank") { if (pkg?.StartsWith("/Game/Banks/", StringComparison.Ordinal) == true) bank = pkg["/Game/Banks/".Length..] + ".bank"; }
                else events[n] = EventRef(pkg, modRoot);
            }
            else if (t is "Float" or "Double" or "Int")
                levels[n] = M.Num(p["Value"]);
        }
        return (events, levels, bank);
    }

    /// <summary>Package path of an ObjectProperty's import (/Game/Events/…/FME_X).</summary>
    static string? ImportPackage(JObject doc, JToken? idxTok)
    {
        if (idxTok?.Type != JTokenType.Integer || (int)idxTok >= 0) return null;
        var imps = doc["Imports"] as JArray ?? [];
        var im = imps[-(int)idxTok - 1];
        var outer = im["OuterIndex"];
        return outer?.Type == JTokenType.Integer && (int)outer < 0 ? (string?)imps[-(int)outer - 1]["ObjectName"] : null;
    }

    /// <summary>An own event (the mod's FMODEvent asset) by its GUID, a stock one by its event path.</summary>
    static string? EventRef(string? pkg, string? modRoot)
    {
        if (pkg == null || !pkg.StartsWith("/Game/Events/", StringComparison.Ordinal)) return null;
        var sub = pkg["/Game/".Length..];
        if (modRoot != null && M.Doc(Path.Combine([modRoot, .. sub.Split('/')]) + ".json") is { } d)
        {
            var guid = (d["Exports"]?[0]?["Data"] as JArray ?? []).FirstOrDefault(x => (string?)x["Name"] == "AssetGuid")?["Value"]?[0]?["Value"];
            if (guid?.Type == JTokenType.String) return ((string)guid!).ToLowerInvariant();
        }
        return "event:/" + sub["Events/".Length..];
    }

    /// <summary>Every stock car's sound slots, for the lab's "Stock sounds" lists.</summary>
    public static List<StockAudio> Stock(TunerSource source)
    {
        var res = new List<StockAudio>();
        foreach (var car in source.StockCars())
        {
            var bcFile = Directory.Exists(car.Dir) ? Directory.EnumerateFiles(car.Dir, "BC_*.json").FirstOrDefault() : null;
            if (bcFile == null || M.Doc(bcFile) is not { } bc) continue;
            var (ev, lv, bank) = ReadBc(bc, null);
            ev["CarBank"] = bank == null ? null : Path.GetFileNameWithoutExtension(bank);
            res.Add(new StockAudio(car.Id, ev, lv));
        }
        return res;
    }

    static double? Ratio(string? row, Dictionary<string, double> gears)
    {
        if (row == null) return null;
        if (gears.TryGetValue(row, out var g)) return g;
        var m = RatioRe().Match(row);
        if (!m.Success) return null;
        var num = m.Groups[1].Value.Split('+').Sum(x => int.Parse(x, CultureInfo.InvariantCulture));
        return num / (double)int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
    }
    [GeneratedRegex(@"^\(?([\d+]+)\)?//(\d+)$")]
    private static partial Regex RatioRe();
    [GeneratedRegex(@"Set(\d+)$")]
    private static partial Regex SetRe();

    static double Interp(List<(double X, double Y)> pts, double x)
    {
        for (var i = 1; i < pts.Count; i++)
        {
            var (a, ta) = pts[i - 1];
            var (b, tb) = pts[i];
            if (a <= x && x <= b) return b > a ? ta + (tb - ta) * (x - a) / (b - a) : ta;
        }
        return x > pts[^1].X ? pts[^1].Y : pts[0].Y;
    }

    static List<(double X, double Y)> Points(JToken? t) =>
        t is JArray a ? a.Where(p => p is JArray q && q.Count >= 2).Select(p => (M.Num(p[0]), M.Num(p[1]))).ToList() : [];

    /// <summary>The lab car of a modded car, as built or with its saved tune.</summary>
    public static LabCarSpec Build(TunerService s, TunerCar car, bool tuned)
    {
        var view = s.CarView(car);
        var built = new Dictionary<string, JToken?>(StringComparer.Ordinal);
        foreach (var f in view["fields"] as JArray ?? []) built[(string)f["id"]!] = f["value"];
        var tunedVals = new Dictionary<string, JToken?>(built, StringComparer.Ordinal);
        var tune = view["tune"] as JObject ?? [];
        if (tuned)
            foreach (var e in tune["edits"] as JObject ?? [])
                tunedVals[e.Key] = e.Value?["value"];
        // the car's base values (lab_create) come from the built car; the tune acts in the physics part below
        var vals = built;
        double? V(string fid) => vals.TryGetValue(fid, out var x) && x != null && x.Type is JTokenType.Float or JTokenType.Integer or JTokenType.String or JTokenType.Boolean
            ? TryNum(x) : null;
        string? Str(string fid) => vals.TryGetValue(fid, out var x) && x?.Type == JTokenType.String ? (string?)x : null;

        var lab = new LabCarSpec { Name = (string?)view["name"] ?? car.Id };
        var est = lab.Estimates;
        var pk = M.Packages(car, s.Source.StockRoot);
        if (!pk.TryGetValue("BC", out var bcPath) || M.Doc(bcPath) is not { } bc)
            throw new InvalidOperationException("This car has no BC (CarAudio): the sound lab has nothing to play.");
        var (ev, lv, bank) = ReadBc(bc, car.IsMod ? car.Root : null);
        lab.Bank = bank;
        double Bc(string k, double dflt)
        {
            if (lv.TryGetValue(k, out var x)) return x;
            est.Add($"{k}: not in BC, template {dflt.ToString(CultureInfo.InvariantCulture)}");
            return dflt;
        }

        // mass: sprung MassKG + four hubs (SDK: MassKG is without the hubs)
        var mass = V("DA|main|MassKG") ?? 0;
        var hf = V("DA|main|Suspensions.HubFront.Mass");
        var hr = V("DA|main|Suspensions.HubRear.Mass");
        if (hf != null && hr != null) mass += 2 * hf.Value + 2 * hr.Value;
        else est.Add("hub masses not stored: mass = MassKG only");
        lab.Mass = Math.Round(mass, 1);

        // tyre radius: the default compound's rear tyre
        double? radius = null;
        if (Str("DA|main|SupportedWheels.Row") is { } wr)
        {
            var ty = s.Tyres(car, wr);
            var dc = Str("DA|main|DefaultCompound.Row") ?? "TarmacSoft";
            foreach (var c in ty["compounds"] as JArray ?? [])
                if ((string?)c["compound"] == dc && c["rear"]?["physics"]?["radius"] is { Type: not JTokenType.Null } r) radius = M.Num(r);
        }
        if (radius is not > 0) { radius = 0.32; est.Add("tyre radius not found through DT_WheelsSets: 0.32 m"); }
        lab.WheelRadius = Math.Round(radius.Value, 4);

        // torque: ACR's curve includes boost; the lab multiplies its table by (1 + boost). boost ~ density / rho0 - 1
        var tq = Points(view["curves"]?["torque"]);
        var dn = Points(view["curves"]?["density"]);
        var turboCar = (V("DA|main|EngineData.TurboData.TurboEngine") ?? 0) != 0;
        var dmax = dn.Count > 0 ? dn.Max(p => p.Y) : Rho0;
        var maxBoost = turboCar ? Math.Max(0, dmax / Rho0 - 1) : 0;
        var refRpm = turboCar ? dn.Where(p => p.Y >= Rho0 + 0.95 * (dmax - Rho0)).Select(p => p.X).DefaultIfEmpty(3000).First() : 3000;
        var lim = V("DA|main|EngineData.Limiter") ?? 7000;
        var lut = new List<double[]>();
        for (var r = 0; r <= (int)lim + 1500; r += 500)
        {
            var t = tq.Count > 0 ? Interp(tq, r) : 0;
            var b = turboCar ? Math.Min(maxBoost * Math.Min(1.0, r / refRpm), maxBoost) : 0;
            lut.Add([r, r <= lim + 500 ? Math.Round(t / (1 + b), 1) : 0.0]);
        }
        var atIdle = lut.FirstOrDefault(p => p[0] >= 1000 && p[1] > 0)?[1] ?? 0;
        if (lut.Any(p => p[0] < 1000 && p[1] <= 0))
        {
            foreach (var p in lut) if (p[0] < 1000 && p[1] <= 0) p[1] = atIdle;
            est.Add("torque below 1000 rpm is 0 in the ACR curve: the lab table uses the 1000 rpm value there");
        }
        // engine braking from FMEP at the coast reference rpm: T = FMEP * Liters * 15.9155 / 2 (SDK, from acr.exe)
        var fa = V("DA|main|EngineData.EngineFMEP.A");
        var fb = V("DA|main|EngineData.EngineFMEP.B");
        var fc = V("DA|main|EngineData.EngineFMEP.C");
        var liters = V("DA|main|EngineData.EngineLiters");
        if (fa != null && fb != null && fc != null && liters != null)
        {
            var x = lab.CoastRefRpm / 1000;
            lab.CoastTorque = Math.Round((fa.Value * x * x + fb.Value * x + fc.Value) * liters.Value * 15.9155 / 2, 1);
        }
        else est.Add("FMEP or EngineLiters not stored: coast torque template 80 Nm");

        lab.LimiterRpm = lim;
        lab.LimiterHz = V("DA|main|EngineData.LimiterHz") ?? 20;
        lab.EngineInertia = V("DA|main|EngineData.Inertia") ?? 0.1;
        lab.Turbo = new LabTurbo { MaxBoost = Math.Round(maxBoost, 3), Wastegate = Math.Round(maxBoost, 3), ReferenceRpm = refRpm };
        lab.ShiftUpRpm = lim * 0.95;
        lab.ShiftDnRpm = lim * 0.5;
        lab.EngEvent = ev.GetValueOrDefault("EngineEvent");
        lab.ExhEvent = ev.GetValueOrDefault("ExhaustEvent");
        lab.TurboEvent = ev.GetValueOrDefault("Turbo1Event") ?? "event:/VehiclePowertrain/ForcedInduction/FME_Turbo01";
        lab.TransEvent = ev.GetValueOrDefault("TransmissionEvent");
        lab.WheelsEvent = ev.GetValueOrDefault("WheelsEvent") ?? "event:/VehicleDrivetrain/Surface/FME_Wheel";
        lab.GearshiftEvent = ev.GetValueOrDefault("GearshiftEvent");
        lab.TurboBaseDb = new() { ["turboWhistle"] = Bc("Turbo1SpindleVolCoef", -30), ["turboHiss"] = Bc("Turbo1HissVolCoef", -20), ["turboBlowOff"] = Bc("Turbo1BovVolCoef", -7) };
        lab.TransBaseDb = new() { ["transIn"] = Bc("TransmissionInVolCoef", -20), ["transOut"] = Bc("TransmissionOutVolCoef", -18) };
        est.Add("idle_rpm 1000, turbo gamma / lag, cda 0.75, rolling 0.015, grip_g: lab template (not in ACR data)");
        if (!turboCar) est.Add("not a turbo car: turbo off (max_boost 0)");
        if (lab.EngEvent == null || lab.ExhEvent == null) throw new InvalidOperationException("The car's BC has no engine or exhaust event the lab can use.");

        // ---- gears, finals, limiter, shift values (lab_physics), tuned or as built
        vals = tunedVals;
        if (V("DA|main|EngineData.Limiter") is { } tl) lab.LimiterRpm = tl;
        var gearTable = s.GearTable();
        var setup = view["setup"] as JObject;
        var rows = new Dictionary<string, JObject>(StringComparer.Ordinal);
        foreach (var r in setup?["rows"] as JArray ?? []) if ((string?)r["path"] is { } p) rows[p] = (JObject)r;
        var surfNames = (setup?["surfaces"] as JArray ?? []).Select(x => (string?)x ?? "").ToList();
        string? SetupRow(string? surface, string name)
        {
            if (rows.TryGetValue("DrivetrainSetupData." + name, out var r) && surface != null)
                if (r["surfaces"]?[surface]?["value"] is JObject ov && (string?)ov["fid"] is { } fid)
                    return Str(fid) ?? (string?)ov["value"];
            return Str($"Presets|PhysicsCarSetup|DrivetrainSetupData.{name}.Row") ?? Str($"DA|main|{name}.Row");
        }
        string? SurfaceFor(string key) => surfNames.FirstOrDefault(x => x.Equals(key, StringComparison.OrdinalIgnoreCase));
        (string Role, List<double?> Gears, double Prim) GearSet(string? surface)
        {
            var row = SetupRow(surface, "GearsSet") ?? Str("DA|main|DefaultGearsSet.Row");
            var m = SetRe().Match(row ?? "");
            var role = "GearSet_" + (m.Success ? m.Groups[1].Value : "0");
            var gs = new List<double?>();
            for (var i = 0; vals.ContainsKey($"{role}|main|Data.Gears[{i}].Row"); i++) gs.Add(Ratio(Str($"{role}|main|Data.Gears[{i}].Row"), gearTable));
            var prim = Ratio(Str($"{role}|main|Data.PrimaryGear.Row") ?? "25//25", gearTable) ?? 1.0;
            return (role, gs, prim);
        }
        var trac = Str("DA|main|Drivetrain.TractionType") ?? "";
        double FinalDrive(string? surface)
        {
            double R(string name) => Ratio(SetupRow(surface, name) ?? "25//25", gearTable) ?? 1.0;
            return trac.Contains("RWD") ? R("CentreDiffRatio") * R("CentreDiffToRearRatio") * R("RearDiffRatio")
                                        : R("CentreDiffRatio") * R("CentreDiffToFrontRatio") * R("FrontDiffRatio");
        }
        var (role0, gears, prim0) = GearSet(SurfaceFor("tarmac"));
        if (gears.Count > 0 && gears.All(g => g is > 0))
        {
            lab.Gears = gears.Select(g => Math.Round(g!.Value * prim0, 4)).ToArray();
            lab.Notes.Add($"gears = {role0} x primary {prim0:0.0000} (tarmac default set)");
        }
        else throw new InvalidOperationException("The car's gear set could not be read: the lab cannot drive it.");
        foreach (var k in lab.Final.Keys.ToList())
        {
            var sf = SurfaceFor(k);
            lab.Final[k] = Math.Round(FinalDrive(sf), 4);
            var gRole = GearSet(sf).Role;
            lab.Notes.Add($"final {k} = {lab.Final[k]:0.0000}" + (gRole == role0 ? "" : $" (that surface uses {gRole}; the lab has one gear list)"));
        }
        foreach (var (k, fid) in new[] { ("up", "DA|main|Drivetrain.AutoShifter.ChangeUpRpm"), ("dn", "DA|main|Drivetrain.AutoShifter.ChangeDnRpm"),
                                         ("ups", "DA|main|Drivetrain.GearUpTimeS"), ("dns", "DA|main|Drivetrain.GearDnTimeS"), ("cut", "DA|main|Drivetrain.AutoCutOffTimeS") })
        {
            if (V(fid) is not { } x) continue;
            switch (k)
            {
                case "up": lab.ShiftUpRpm = x; break;
                case "dn": lab.ShiftDnRpm = x; break;
                case "ups": lab.ShiftUpS = x; break;
                case "dns": lab.ShiftDnS = x; break;
                default: lab.AutoCutoffS = x; break;
            }
        }
        // the tuned car: mass scaled by tuned / built MassKG, torque table by the tuned / built torque curve
        if (tuned)
        {
            var bm = built.TryGetValue("DA|main|MassKG", out var bmt) && bmt != null ? TryNum(bmt) : null;
            if (bm is > 0 && V("DA|main|MassKG") is { } tm && tm != bm)
            {
                lab.Mass = Math.Round(lab.Mass * tm / bm.Value, 2);
                lab.Notes.Add("mass = lab mass x tuned / built MassKG");
            }
            var tt = Points(tune["curves"]?["torque"]?["points"]);
            if (tq.Count > 0 && tt.Count > 0)
            {
                foreach (var p in lut)
                {
                    var b0 = Interp(tq, p[0]);
                    if (b0 != 0) p[1] = Math.Round(p[1] * Interp(tt, p[0]) / b0, 2);
                }
                lab.Notes.Add("power_lut scaled by tuned / built torque curve");
            }
        }
        lab.PowerLut = [.. lut];
        return lab;
    }

    static double? TryNum(JToken t)
    {
        try { return M.Num(t); } catch { return null; }
    }
}
