using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using Inst = AcrLauncher.Content.Tuner.Lab.FmodStudio.Instance;

namespace AcrLauncher.Content.Tuner.Lab;

/// <summary>
/// The lab's sound: the game's banks on the game's FMOD runtime, driven live by the simulated car. Port of
/// sound_lab/audio.py (the recorded-engine part is left out: it needs the author's in-game recordings).
/// Exact: the car's bank, the turbo event, the camera snapshots and the acMix* globals are the game's own, so a mixer
/// change here is the same change in game. Estimated: trigger pulses, turbo spindle speed, surface and wind inputs.
/// </summary>
public sealed class LabAudio : IDisposable
{
    // the mixer groups: same names, ranges and file as the in-game AcrSoundMixer
    public static readonly (string Key, string Label)[] MixGroups =
    [
        ("acMixEngine", "Engine (cockpit + its outside layer)"), ("acMixExhaust", "Exhaust (outside views)"),
        ("acMixCrackleOut", "Crackle outside"), ("acMixCrackleIn", "Crackle cockpit"),
        ("acMixBangsOut", "Backfire bangs outside"), ("acMixBangsIn", "Backfire bangs cockpit"),
        ("turboWhistle", "Turbo whistle"), ("turboHiss", "Turbo hiss"), ("turboBlowOff", "Turbo blow-off"),
        ("transIn", "Gearbox whine, input shaft"), ("transOut", "Gearbox whine, output shaft"),
    ];
    static readonly Dictionary<string, string> TurboParam = new() { ["turboWhistle"] = "volTurboSpindle", ["turboHiss"] = "volTurboHiss", ["turboBlowOff"] = "volTurboBov" };
    static readonly Dictionary<string, string> TransParam = new() { ["transIn"] = "volTransmissionIn", ["transOut"] = "volTransmissionOut" };
    static bool IsBc(string k) => TurboParam.ContainsKey(k) || TransParam.ContainsKey(k);
    static string BcParam(string k) => TurboParam.TryGetValue(k, out var p) ? p : TransParam[k];
    public static readonly string[] PopGroups = ["acMixCrackleOut", "acMixCrackleIn", "acMixBangsOut", "acMixBangsIn"];
    static readonly (double, double, double)[] Wheels = [(-0.78, 0.3, 1.25), (0.78, 0.3, 1.25), (-0.78, 0.3, -1.3), (0.78, 0.3, -1.3)];
    const double MixMin = -30.0;
    static readonly (double, double, double) EngPos = (0.0, 0.5, 1.2), ExhPos = (0.3, 0.3, -2.1);

    public sealed record View(string? Snapshot, int Inside, (double, double, double)? Ear, Dictionary<string, double> Globals);

    static Dictionary<string, double> G(int inside) => new()
    {
        ["externalInternal"] = inside, ["2D3D"] = 0, ["cabinFilterLeft"] = 1, ["cabinFilterRight"] = 1, ["cabinFilterHelmet"] = 0, ["helmetOnOff"] = 0,
    };

    // game views: camera snapshot, inside flag, ear in car space (right, up, forward m) and the globals the game holds
    // there. Ears and globals: calibration from the game (AcrSoundProbe drive, Focus, 2026-12-07; calibration.json).
    public static readonly Dictionary<string, View> Views = new()
    {
        ["cockpit"] = new("snapshot:/Cameras/FME_CameraCabin", 1, (-0.33, 1.02, 0.04), G(1)),
        ["bonnet"] = new("snapshot:/Cameras/FME_CameraBonnet", 0, (-0.17, 1.0, 1.0), G(0)),
        ["bumper"] = new(null, 0, (0.0, 0.6, 2.12), G(0)),
        ["chase_near"] = new("snapshot:/Cameras/FME_CameraChaseNear", 0, (0.0, 1.88, -6.22), G(0)),
        ["chase_far"] = new("snapshot:/Cameras/FME_CameraChaseFar", 0, (-0.06, 1.96, -7.12), G(0)),
        ["trackside"] = new("snapshot:/Cameras/FME_CameraReplay", 0, null, new() { ["externalInternal"] = 0 }),
    };
    public static readonly string[] ViewOrder = ["cockpit", "bonnet", "bumper", "chase_near", "chase_far", "trackside"];
    // the game's base globals (calibration)
    static readonly Dictionary<string, double> BaseGlobals = new()
    {
        ["volGroupMaster"] = 1.0, ["volGroupPowerunit"] = 0.8, ["volGroupTransmission"] = 0.8, ["volGroupSurface"] = 0.8,
        ["volGroupSurfaceKickup"] = 0.5, ["volGroupSuspension"] = 0.8, ["volGroupAero"] = 0.8, ["volGroupEnvironment"] = 0.8,
        ["volGroupDamage"] = 0.8, ["volGroupWallVerb"] = 0.8, ["volGroupLFE"] = 0.0, ["playbackSpeed"] = 1.0,
    };

    public readonly FmodStudio S;
    readonly LabCarSpec _cfg;
    readonly string _fmodRoot;
    Inst _eng, _exh;
    Inst? _turbo, _turbo2, _trans;
    readonly Inst[] _wheels;
    readonly Inst _wind;
    readonly Dictionary<string, Inst> _snap = [];
    public readonly Dictionary<string, double> Base = new() { ["turboBlowOff"] = 0, ["turboHiss"] = 0, ["turboWhistle"] = 0, ["transIn"] = 0, ["transOut"] = 0 };
    public Dictionary<string, double> Base2 = [];
    public readonly Dictionary<string, string?> SlotEvent = [];
    public readonly Dictionary<string, string> SlotFrom = [];
    readonly List<Inst> _popInsts = [];
    readonly List<(double, double, double)> _popWhere = [];
    public string PopsFrom = "own";
    readonly HashSet<string> _stockBanks = [];
    public Dictionary<string, double> Mix = MixGroups.ToDictionary(g => g.Key, _ => 0.0);
    public readonly HashSet<string> Muted = [], Solo = [];
    /// <summary>lab line → the bank's global name (a car with its own control names, e.g. the Focus acMixFocusWRC01*).</summary>
    public readonly Dictionary<string, string> GName;
    readonly Dictionary<string, bool> _hasGlobal = [];
    public string? ViewName;
    public string Surface = "tarmac";
    public readonly Dictionary<string, double> ExtraDb = new() { ["surface_db"] = 0, ["wind_db"] = 0 };
    public readonly Dictionary<string, bool> ExtraOn = new() { ["surface_on"] = true, ["wind_on"] = true };
    public bool HardMute;
    bool _silent;
    public (double, double, double) Trackside = (0, 1.6, 0);
    readonly Dictionary<(IntPtr, string), (Inst I, string Name, double Left)> _pulses = [];
    double _prevGas;
    int _prevBov;
    int? _prevShiftTo, _prevLever;
    double _overrunT;
    public readonly Dictionary<string, int> Errors = [];

    public LabAudio(string dllDir, string fmodRoot, LabCarSpec cfg)
    {
        _cfg = cfg;
        _fmodRoot = fmodRoot;
        var s = S = new FmodStudio(dllDir);
        try
        {
            s.LoadBank(P("Master/General/FMB_Master.strings.bank"), samples: false);
            WithAssets("Master/General/FMB_Master.bank");
            foreach (var rel in new[] { "PowertrainMain/General/FMB_Powertrain.bank", "DrivetrainMain/General/FMB_Surface.bank",
                                        "Misc/General/FMB_CarMisc.bank", "DrivetrainMain/General/FMB_Drivetrain.bank" })
                WithAssets(rel);
            if (cfg.Bank == null || !File.Exists(P(cfg.Bank)))
                throw new InvalidOperationException($"The car's sound bank ({cfg.Bank ?? "none in its BC"}) is not in the game's FMod folder: the lab cannot play it.");
            var bank = WithAssets(cfg.Bank);
            s.WaitLoaded();
            var evs = new Dictionary<string, IntPtr>(StringComparer.OrdinalIgnoreCase);
            foreach (var e in s.Events(bank)) evs[s.PathOf(e)] = e;
            IntPtr Ev(string id) => evs.TryGetValue(id, out var e) ? e : s.Event(id);
            _eng = s.NewInstance(Ev(cfg.EngEvent!));
            _exh = s.NewInstance(Ev(cfg.ExhEvent!));
            foreach (var (k, v) in cfg.TurboBaseDb) Base[k] = v;
            foreach (var (k, v) in cfg.TransBaseDb) Base[k] = v;
            SlotEvent["turbo"] = cfg.TurboEvent; SlotEvent["turbo2"] = null; SlotEvent["trans"] = cfg.TransEvent; SlotEvent["gearshift"] = cfg.GearshiftEvent;
            foreach (var k in new[] { "turbo", "turbo2", "trans", "gearshift", "pops" }) SlotFrom[k] = "own";
            _turbo = cfg.TurboEvent != null ? TryInstance(Ev, cfg.TurboEvent) : null;
            _trans = cfg.TransEvent != null ? TryInstance(Ev, cfg.TransEvent) : null;
            // the game plays the WheelsEvent once per wheel (CarAudioComponent.ToggleWheelVolume(WheelIndex))
            var wd = s.Event(cfg.WheelsEvent ?? "event:/VehicleDrivetrain/Surface/FME_Wheel");
            _wheels = Wheels.Select(_ => s.NewInstance(wd)).ToArray();
            _wind = s.NewInstance(s.Event("event:/VehicleMisc/Aero/FME_WindBuffet"));
            foreach (var (k, v) in Views) if (v.Snapshot != null) _snap[k] = s.NewInstance(s.Event(v.Snapshot));
            foreach (var i in new[] { _eng, _exh, _turbo, _trans, _wind }.Concat(_wheels)) i?.Start();
            foreach (var (k, v) in BaseGlobals) s.SetGlobal(k, v);
            GName = GlobalNames(s.GlobalNames());
            foreach (var (k, _) in MixGroups)
                if (!IsBc(k) || GName[k] != k) _hasGlobal[k] = s.GetGlobal(GName[k]) != null;
            SetView("chase_near");
            ApplyMix();
        }
        catch { s.Dispose(); throw; }
    }

    Inst? TryInstance(Func<string, IntPtr> ev, string id)
    {
        try { return S.NewInstance(ev(id)); }
        catch (FmodStudio.FmodException e) { Errors[id] = 1; _ = e; return null; }
    }

    string P(string rel) => Path.Combine([_fmodRoot, .. rel.Split('/')]);

    IntPtr WithAssets(string rel)
    {
        var b = S.LoadBank(P(rel));
        var assets = P(rel)[..^".bank".Length] + ".assets.bank";
        if (File.Exists(assets)) S.LoadBank(assets);   // the sample data lives in a separate .assets.bank
        return b;
    }

    /// <summary>The car's own mixer control names: the game's acMix* names, else a global of the bank that ends like the
    /// line (the Focus's acMixFocusWRC01Engine, FocusWRC01TransIn …).</summary>
    static Dictionary<string, string> GlobalNames(List<string> globals)
    {
        var set = new HashSet<string>(globals, StringComparer.Ordinal);
        var res = new Dictionary<string, string>();
        foreach (var (k, _) in MixGroups)
        {
            if (set.Contains(k)) { res[k] = k; continue; }
            var suffix = k.StartsWith("acMix", StringComparison.Ordinal) ? k["acMix".Length..] : char.ToUpperInvariant(k[0]) + k[1..];
            var cands = globals.Where(g => g.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && !BaseGlobals.ContainsKey(g) && g.Length > suffix.Length).ToList();
            res[k] = cands.Count == 1 ? cands[0] : cands.FirstOrDefault(g => g.StartsWith("acMix", StringComparison.Ordinal)) ?? k;
        }
        return res;
    }

    // --- mixer -----------------------------------------------------------------------------------------------
    bool Audible(string k) => !Muted.Contains(k) && (Solo.Count == 0 || Solo.Contains(k));
    bool HasGlobal(string k) => _hasGlobal.GetValueOrDefault(k);

    /// <summary>How each mixer line acts on this car: global (the bank's acMix parameter: same as AcrSoundMixer in game),
    /// bc (car-data level, -40..0 dB after adding), volume (lab only), none (nothing in this bank to act on).</summary>
    public Newtonsoft.Json.Linq.JObject MixInfo()
    {
        var res = new Newtonsoft.Json.Linq.JObject();
        foreach (var (k, _) in MixGroups)
        {
            if (IsBc(k) && HasGlobal(k)) res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "global", ["name"] = GName[k] };
            else if (IsBc(k))
            {
                var b = Base.GetValueOrDefault(k);
                var inst = TurboParam.ContainsKey(k) ? _turbo : _trans;
                res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = inst != null ? "bc" : "none", ["base"] = b, ["min"] = -40.0 - b, ["max"] = -b };
            }
            else if (HasGlobal(k)) res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "global", ["name"] = GName[k] };
            else if (k is "acMixEngine" or "acMixExhaust") res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "volume" };
            else if (k is "acMixBangsOut" or "acMixBangsIn" && _popInsts.Count > 0) res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "volume" };
            else res[k] = new Newtonsoft.Json.Linq.JObject { ["mode"] = "none" };
        }
        return res;
    }

    public void ApplyMix()
    {
        foreach (var (k, _) in MixGroups)
        {
            if (IsBc(k) && !HasGlobal(k))
            {
                var v = Audible(k) ? Mix.GetValueOrDefault(k) : -1000.0;
                if (TurboParam.ContainsKey(k))
                {
                    _turbo?.Set(BcParam(k), Math.Clamp(Base[k] + v, -40, 0));
                    if (_turbo2 != null && Base2.TryGetValue(k, out var b2)) _turbo2.Set(BcParam(k), Math.Clamp(b2 + v, -40, 0));
                }
                else _trans?.Set(BcParam(k), Math.Clamp(Base[k] + v, -40, 0));
            }
            else if (HasGlobal(k))
            {
                var v = Audible(k) ? Mix.GetValueOrDefault(k) : MixMin;
                if (PopsFrom != "own" && PopGroups.Contains(k)) v = MixMin;   // the stock car's pops replace the car's own
                var r = S.SetGlobal(GName[k], Math.Max(v, MixMin));
                if (r != 0) Errors[k] = r;
            }
        }
    }

    public void SetView(string name)
    {
        if (name == ViewName || !Views.ContainsKey(name)) return;
        foreach (var (k, inst) in _snap) { if (k == name) inst.Start(); else inst.Stop(); }
        ViewName = name;
        foreach (var (k, v) in Views[name].Globals)
        {
            var r = S.SetGlobal(k, v);
            if (r != 0) Errors[k] = r;
        }
    }

    // --- stock slots ---------------------------------------------------------------------------------------
    Inst? Swap(Inst? old, string? path)
    {
        if (old != null) { old.Stop(true); old.Release(); }
        if (path == null) return null;
        var inst = S.NewInstance(S.Event(path));
        inst.Start();
        return inst;
    }

    /// <summary>slot: turbo | turbo2 | trans | gearshift; levels: mixer group → BC dB.</summary>
    public void SetSlot(string slot, string? path, Dictionary<string, double> levels, string source)
    {
        SlotEvent[slot] = path;
        SlotFrom[slot] = source;
        switch (slot)
        {
            case "turbo": _turbo = Swap(_turbo, path); foreach (var (k, v) in levels) Base[k] = v; break;
            case "turbo2": _turbo2 = Swap(_turbo2, path); Base2 = new(levels); break;
            case "trans": _trans = Swap(_trans, path); foreach (var (k, v) in levels) Base[k] = v; break;
        }
        ApplyMix();
    }

    /// <summary>own: the car's own pops; else a stock car's engine events, played for their pop triggers only (their REV
    /// engine is silent outside the game; their plain sample layers are heard).</summary>
    public void SetPops(string car, string? bank = null, IEnumerable<string?>? events = null)
    {
        foreach (var i in _popInsts) { i.Stop(true); i.Release(); }
        _popInsts.Clear(); _popWhere.Clear();
        PopsFrom = car;
        SlotFrom["pops"] = car;
        if (car != "own" && bank != null)
        {
            if (_stockBanks.Add(bank))
            {
                var root = Path.Combine(_fmodRoot, "EngExh", "General");
                S.LoadBank(Path.Combine(root, bank + ".assets.bank"));   // .assets.bank first, or FMOD_RESULT 54
                S.LoadBank(Path.Combine(root, bank + ".bank"));
                S.WaitLoaded(2000);
            }
            foreach (var ev in events ?? [])
            {
                if (ev == null) continue;
                var inst = S.NewInstance(S.Event(ev));
                inst.Start();
                _popInsts.Add(inst);
                _popWhere.Add(ev.EndsWith("Exh", StringComparison.Ordinal) ? ExhPos : EngPos);
            }
        }
        ApplyMix();
    }

    /// <summary>No page open (or muted): everything silent.</summary>
    public void SetSilent(bool flag)
    {
        if (flag == _silent) return;
        _silent = flag;
        S.SetBusVolume("bus:/", flag || HardMute ? 0.0 : 1.0);
    }

    public void SetHardMute(bool on) { HardMute = on; S.SetBusVolume("bus:/", _silent || on ? 0.0 : 1.0); }

    void Levels()
    {
        double Db(string k) => Audible(k) ? Math.Pow(10, Mix.GetValueOrDefault(k) / 20) : 0.0;
        double veng, vexh;
        if (HasGlobal("acMixEngine"))
        {
            // the acMix* layers live inside the engine/exhaust events: keep them playing while any of them is heard
            var on = new[] { "acMixEngine", "acMixExhaust" }.Concat(PopGroups).Any(Audible);
            veng = vexh = on ? 1 : 0;
        }
        else { veng = Db("acMixEngine"); vexh = Db("acMixExhaust"); }
        var vt = TurboParam.Keys.Any(Audible) ? 1.0 : 0.0;
        var vg = TransParam.Keys.Any(Audible) ? 1.0 : 0.0;
        _eng.SetVolume(veng); _exh.SetVolume(vexh);
        _turbo?.SetVolume(vt); _turbo2?.SetVolume(vt); _trans?.SetVolume(vg);
        if (_popInsts.Count > 0)
        {
            var k = Views[ViewName!].Inside == 1 ? "acMixBangsIn" : "acMixBangsOut";
            var v = Audible(k) ? Math.Pow(10, Mix.GetValueOrDefault(k) / 20) : 0.0;
            foreach (var i in _popInsts) i.SetVolume(v);
        }
    }

    // --- per frame -----------------------------------------------------------------------------------------
    void Pulse(Inst inst, string name, double length = 0.06)
    {
        // trigger parameters are pulsed 0 -> 1 -> 0, as the game does (one bang per pulse)
        _pulses[(inst.Handle, name)] = (inst, name, length);
        inst.Set(name, 1.0);
    }

    void TickPulses(double dt)
    {
        foreach (var key in _pulses.Keys.ToList())
        {
            var (inst, name, left) = _pulses[key];
            left -= dt;
            if (left <= 0) { inst.Set(name, 0.0); _pulses.Remove(key); }
            else _pulses[key] = (inst, name, left);
        }
    }

    static FmodStudio.Attr3D A((double, double, double) p, (double, double, double) v, (double, double, double) f) => FmodStudio.Attr(p, v, f, (0, 1, 0));

    /// <summary>car: the lab car; pos (x, y) on the map, heading rad (0 = east, + left).</summary>
    public void Frame(double dt, LabCar car, (double X, double Y) pos, double heading)
    {
        var c = car.C;
        // world: FMOD left-handed, y up. Map east -> +x, map north -> +z.
        double fx = Math.Cos(heading), fz = Math.Sin(heading), rx = fz, rz = -fx;
        var vel = (fx * car.V, 0.0, fz * car.V);
        (double, double, double) World((double r, double u, double f) l) => (pos.X + rx * l.r + fx * l.f, l.u, pos.Y + rz * l.r + fz * l.f);
        var fwd = (fx, 0.0, fz);
        var back = (-fx, 0.0, -fz);
        _eng.Set3D(A(World(EngPos), vel, fwd));
        _exh.Set3D(A(World(ExhPos), vel, back));
        foreach (var i in new[] { _turbo, _turbo2 }) i?.Set3D(A(World(EngPos), vel, fwd));
        _wind.Set3D(A(World((0, 0.3, 0)), vel, fwd));
        _trans?.Set3D(A(World((0, 0.3, 0.3)), vel, fwd));
        for (var w = 0; w < _wheels.Length; w++) _wheels[w].Set3D(A(World(Wheels[w]), vel, fwd));
        // listener
        var view = Views[ViewName!];
        if (view.Ear == null)
        {
            var lp = Trackside;
            double dx = pos.X - lp.Item1, dz = pos.Y - lp.Item3, d = Math.Sqrt(dx * dx + dz * dz);
            if (d == 0) d = 1;
            S.SetListener(A(lp, (0, 0, 0), (dx / d, 0, dz / d)));
        }
        else S.SetListener(A(World(view.Ear.Value), vel, fwd));
        // engine (+ a stock car's pop events when its pops are picked)
        var engs = new List<Inst> { _eng, _exh };
        engs.AddRange(_popInsts);
        foreach (var i in engs) { i.Set("rpmEngine", car.Rpm); i.Set("loadEngine", car.Throttle); }
        for (var k = 0; k < _popInsts.Count; k++) _popInsts[k].Set3D(A(World(_popWhere[k]), vel, _popWhere[k] == ExhPos ? back : fwd));
        if (_prevGas > 0.5 && car.Gas < 0.1 && car.Rpm > 3500)
            foreach (var i in engs) Pulse(i, "triggerOffThrottle");
        // overrun: off throttle, engine pulled by the wheels at high rpm
        if (car.Gas < 0.05 && car.Rpm > 4000 && car.ShiftT <= 0 && car.V > 5)
        {
            _overrunT -= dt;
            if (_overrunT <= 0) { foreach (var i in engs) Pulse(i, "triggerOverrun"); _overrunT = 0.35; }
        }
        if (car.ShiftT > 0 && car.ShiftTo > car.Gear && _prevShiftTo != car.ShiftTo)
            foreach (var i in engs) Pulse(i, "triggerGearUp");
        _prevShiftTo = car.ShiftT > 0 ? car.ShiftTo : null;
        // turbo: boost -> pressure; spindle speed scaled from boost (estimate)
        var pr = Math.Clamp(car.Boost / Math.Max(c.Turbo.Wastegate, 1e-6), 0, 1);
        foreach (var i in new[] { _turbo, _turbo2 })
        {
            if (i == null) continue;
            i.Set("pressureTurbo", pr); i.Set("pressureTurboHold", pr); i.Set("rpmTurboSpindle", 20000 + 160000 * pr);
            // superchargers (037, Delta S4): belt-driven, so spindle follows the engine; pressure from throttle (estimates)
            i.Set("rpmEngine", car.Rpm); i.Set("rpmSuperchargerSpindle", Math.Min(12000.0, car.Rpm));
            i.Set("pressureSupercharger", 30.0 * car.Throttle * Math.Min(1.0, car.Rpm / 7000.0)); i.Set("superchargerClutchState", 1.0);
            if (car.Bov != _prevBov) Pulse(i, "eventTrigger", 0.08);
        }
        // gear lever: one shot per gear change
        if (car.ShiftT > 0 && _prevLever != car.ShiftTo && SlotEvent.GetValueOrDefault("gearshift") is { } gs && Solo.Count == 0)
        {
            try
            {
                var g = S.NewInstance(S.Event(gs));
                g.Set3D(A(World((-0.2, 0.6, 0.0)), vel, fwd));
                g.Start();
                g.Release();
            }
            catch (FmodStudio.FmodException) { }
        }
        _prevLever = car.ShiftT > 0 ? car.ShiftTo : null;
        _prevBov = car.Bov;
        _prevGas = car.Gas;
        // surface + wind (stock events, for reference; their game inputs are estimates)
        var kmh = car.V * 3.6;
        var gravel = Surface == "gravel";
        var sv = ExtraOn["surface_on"] && Solo.Count == 0 ? Math.Pow(10, ExtraDb["surface_db"] / 20) : 0.0;
        foreach (var i in _wheels)
        {
            i.Set("speedVehicle", Math.Min(140.0, kmh)); i.Set("sfcVolAsph", gravel ? 0 : 1); i.Set("sfcVolGrvl", gravel ? 1 : 0);
            i.Set("load", 1.0); i.Set("brakePedal", car.Brake); i.Set("lonSkidIntensity", 0); i.Set("latSkidIntensity", 0);
            i.SetVolume(sv);
        }
        // gearbox (estimates): input shaft at engine speed when the clutch is closed, output shaft = input / gear
        var engaged = car.ShiftT <= 0 && !car.Neutral && car.V > 0.5;
        var rin = engaged ? car.Rpm : 0.0;
        if (_trans != null)
        {
            _trans.Set("rpmTransmissionIn", rin);
            _trans.Set("rpmTransmissionOut", engaged ? rin / car.Gears[car.Gear - 1] : 0);
            _trans.Set("torqueEngine", engaged ? car.Throttle : 0);
            _trans.Set("forwardBackTransmission", engaged ? (car.Throttle > 0.05 ? 1 : -1) : 0);
            _trans.Set("speedVehicle", Math.Min(140.0, kmh));
            _trans.Set("gearTransmission", engaged ? car.Gear : 0);
        }
        _wind.Set("speedVehicle", Math.Min(140.0, kmh));
        _wind.SetVolume(ExtraOn["wind_on"] && Solo.Count == 0 ? Math.Pow(10, ExtraDb["wind_db"] / 20) : 0.0);
        Levels();
        TickPulses(dt);
        S.Update();
    }

    public void Dispose() => S.Dispose();

    // --- mixer files (same format as the in-game AcrSoundMixer's mixer-values.txt) ---------------------------------
    public static Dictionary<string, double> ReadMixFile(string path, Dictionary<string, string>? names = null)
    {
        var vals = MixGroups.ToDictionary(g => g.Key, _ => 0.0);
        var back = new Dictionary<string, string>();
        var own = names != null && names.Any(kv => kv.Key != kv.Value);
        if (names != null) foreach (var (k, v) in names) back[v] = k;
        if (!File.Exists(path)) return vals;
        foreach (var raw in File.ReadAllLines(path))
        {
            var line = raw.Split('#', 2)[0].Trim();
            var eq = line.IndexOf('=');
            if (eq < 0) continue;
            var k = line[..eq].Trim();
            var v = line[(eq + 1)..].Trim();
            if (back.TryGetValue(k, out var lk)) k = lk;
            else if (own) continue;   // a car with its own names reads only those (the rest is another car's)
            if (vals.ContainsKey(k) && double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out var d)) vals[k] = d;
        }
        return vals;
    }

    /// <summary>The bank a lab mix file was made on ('# bank: &lt;file&gt; &lt;sha1[:12]&gt;' line), or null.</summary>
    public static string? MixFileBank(string path)
    {
        if (!File.Exists(path)) return null;
        foreach (var line in File.ReadLines(path).Take(3))
            if (line.StartsWith("# bank:", StringComparison.Ordinal)) return line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[^1];
        return null;
    }

    public static string BankId(string path) => Convert.ToHexString(SHA1.HashData(File.ReadAllBytes(path)))[..12].ToLowerInvariant();

    public static void WriteMixFile(string path, Dictionary<string, double> vals, string note, (string File, string Id)? bank)
    {
        var sb = new StringBuilder();
        sb.Append(CultureInfo.InvariantCulture, $"# AcrSoundMixer {DateTime.Now:yyyy-MM-dd HH:mm:ss} ({note}); dB, 0 = bank as built\n");
        if (bank != null) sb.Append($"# bank: {bank.Value.File} {bank.Value.Id}\n");
        foreach (var (k, label) in MixGroups)
            sb.Append(CultureInfo.InvariantCulture, $"{k} = {vals.GetValueOrDefault(k):+0.0;-0.0;+0.0}    # {label}\n");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, sb.ToString());
    }
}
