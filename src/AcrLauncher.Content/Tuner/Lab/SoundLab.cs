using System.Diagnostics;
using System.Runtime.InteropServices;
using Newtonsoft.Json.Linq;

namespace AcrLauncher.Content.Tuner.Lab;

/// <summary>
/// The sound lab as the launcher runs it: the simulated car on the test loop, heard through the game's FMOD runtime and
/// banks on the PC's speakers, driven by the lab page (lab.html). Port of sound_lab/server.py's Lab. Nothing in the game
/// is changed: the banks are read from the game folder, the in-game mixer-values.txt is only read ("Load in-game
/// values"), and every mixer change is saved to the launcher's own lab/mixes/&lt;car&gt;-mixer-values.txt.
/// </summary>
public sealed partial class SoundLab : IDisposable
{
    const double PageTimeout = 2.5;   // s without a page poll -> silent
    static readonly string[] Slots = ["turbo", "turbo2", "trans", "gearshift", "pops"];
    static readonly Dictionary<string, string[]> Editable = new()
    {
        ["stop"] = ["idle_s"], ["lift"] = ["lift_from_m"], ["cruise"] = ["speed_kmh"], ["limiter"] = ["hold_s"],
    };

    public string CarId { get; }
    public bool Tuned { get; }
    public LabCarSpec Spec { get; }
    readonly LabAudio _audio;
    readonly List<StockAudio> _stock;
    readonly string _mixFile, _gameMixFile;
    readonly (string File, string Id)? _bank;
    readonly object _lock = new();
    LabTrack _cl;
    LabCar _car = null!;
    LabDriver _drv = null!;
    string _surface = "tarmac", _mode = "loop";
    bool _paused;
    double _freeGas, _lapT;
    double? _lastLap;
    List<(double X, double Y)> _spots = [];
    int _spot;
    public string MixFrom { get; private set; }
    readonly Thread _thread;
    volatile bool _running = true;
    long _lastSeen;   // Stopwatch ticks of the last page poll; silent until a page is open
    readonly Stopwatch _clock = Stopwatch.StartNew();

    public SoundLab(string carId, bool tuned, LabCarSpec spec, string gameRoot, string trackFile, List<StockAudio> stock, string mixDir, string ue4ssModsDir)
    {
        CarId = carId; Tuned = tuned; Spec = spec; _stock = stock;
        var fmodRoot = Path.Combine(gameRoot, "acr", "Content", "FMod", "Desktop");
        _cl = new LabTrack(TunerModel.Parse(File.ReadAllText(trackFile)));
        _audio = new LabAudio(FmodStudio.DllDir(gameRoot), fmodRoot, spec);
        _mixFile = Path.Combine(mixDir, carId + "-mixer-values.txt");
        _gameMixFile = Path.Combine(ue4ssModsDir, "AcrSoundMixer", "mixer-values.txt");
        var bp = Path.Combine([fmodRoot, .. spec.Bank!.Split('/')]);
        _bank = File.Exists(bp) ? (Path.GetFileName(bp), LabAudio.BankId(bp)) : null;
        MixFrom = LoadSavedMix();
        Rebuild();
        _thread = new Thread(Run) { IsBackground = true, Name = "sound lab", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    // --- mixer files -------------------------------------------------------------------------------------------
    string LoadGameMix()
    {
        if (!File.Exists(_gameMixFile)) return "no in-game values yet (AcrSoundMixer has not saved any)";
        _audio.Mix = LabAudio.ReadMixFile(_gameMixFile, _audio.GName);
        _audio.ApplyMix();
        return "loaded the in-game values";
    }

    string LoadSavedMix()
    {
        if (!File.Exists(_mixFile)) return "no saved lab mix: " + LoadGameMix();
        var madeOn = LabAudio.MixFileBank(_mixFile);
        if (madeOn != null && _bank != null && madeOn != _bank.Value.Id)
            return $"the saved lab mix was made on another bank ({madeOn}): " + LoadGameMix();
        _audio.Mix = LabAudio.ReadMixFile(_mixFile);
        _audio.ApplyMix();
        return $"saved lab mix loaded ({File.GetLastWriteTime(_mixFile):yyyy-MM-dd HH:mm})";
    }

    string SaveMix(string note = "sound lab")
    {
        LabAudio.WriteMixFile(_mixFile, _audio.Mix, note, _bank);
        return "saved to " + _mixFile;
    }

    // --- slots -----------------------------------------------------------------------------------------------
    StockAudio? StockOf(string car) => _stock.FirstOrDefault(s => s.Car == car);

    (string? Event, Dictionary<string, double> Levels) StockSlot(StockAudio c, string slot) => slot switch
    {
        "turbo" or "turbo2" => (c.Ev(slot == "turbo" ? "Turbo1Event" : "Turbo2Event"), new()
        {
            ["turboBlowOff"] = c.Lv((slot == "turbo" ? "Turbo1" : "Turbo2") + "BovVolCoef"),
            ["turboHiss"] = c.Lv((slot == "turbo" ? "Turbo1" : "Turbo2") + "HissVolCoef"),
            ["turboWhistle"] = c.Lv((slot == "turbo" ? "Turbo1" : "Turbo2") + "SpindleVolCoef"),
        }),
        "trans" => (c.Ev("TransmissionEvent"), new() { ["transIn"] = c.Lv("TransmissionInVolCoef"), ["transOut"] = c.Lv("TransmissionOutVolCoef") }),
        "gearshift" => (c.Ev("GearshiftEvent"), []),
        _ => (c.Ev("CarBank"), []),
    };

    void SetSlot(string slot, string car)
    {
        if (slot == "pops")
        {
            if (car == "own" || StockOf(car) is not { } st) _audio.SetPops("own");
            else _audio.SetPops(car, st.Ev("CarBank"), [st.Ev("EngineEvent"), st.Ev("ExhaustEvent")]);
            return;
        }
        string? ev;
        Dictionary<string, double> lv;
        if (car == "own" || StockOf(car) is not { } c)
        {
            ev = slot switch { "turbo" => Spec.TurboEvent, "trans" => Spec.TransEvent, "gearshift" => Spec.GearshiftEvent, _ => null };
            lv = slot == "turbo" ? new(Spec.TurboBaseDb) : slot == "trans" ? new(Spec.TransBaseDb) : [];
            car = "own";
        }
        else (ev, lv) = StockSlot(c, slot);
        _audio.SetSlot(slot, ev, lv, car);
    }

    List<string> BcLines()
    {
        var res = new List<string>();
        var names = new (string Slot, string Field, string[] Coefs, string[] Groups, Dictionary<string, double> Base)[]
        {
            ("turbo", "Turbo1Event", ["Turbo1BovVolCoef", "Turbo1HissVolCoef", "Turbo1SpindleVolCoef"], ["turboBlowOff", "turboHiss", "turboWhistle"], _audio.Base),
            ("turbo2", "Turbo2Event", ["Turbo2BovVolCoef", "Turbo2HissVolCoef", "Turbo2SpindleVolCoef"], ["turboBlowOff", "turboHiss", "turboWhistle"], _audio.Base2),
            ("trans", "TransmissionEvent", ["TransmissionInVolCoef", "TransmissionOutVolCoef"], ["transIn", "transOut"], _audio.Base),
            ("gearshift", "GearshiftEvent", [], [], []),
        };
        foreach (var (slot, field, coefs, groups, bas) in names)
        {
            var ev = _audio.SlotEvent.GetValueOrDefault(slot);
            res.Add($"{field} = {(ev == null ? "none" : ev[(ev.LastIndexOf('/') + 1)..])}");
            if (ev == null) continue;
            // what to put in the BC so the game matches what you hear: stock level + mixer offset, -40..0
            for (var i = 0; i < coefs.Length; i++)
                res.Add(FormattableString.Invariant($"  {coefs[i]} = {Math.Clamp(bas.GetValueOrDefault(groups[i]) + _audio.Mix.GetValueOrDefault(groups[i]), -40, 0):0.0}"));
        }
        return res;
    }

    // --- loop --------------------------------------------------------------------------------------------------
    void Rebuild()
    {
        _car = new LabCar(Spec, _surface);
        _drv = new LabDriver(_car, _cl);
        _audio.Surface = _surface;
        _lapT = 0;
        // trackside listener spots: every 150 m, 12 m off the outside of the line
        _spots = [];
        for (var i = 0; i < _cl.X.Length; i += 150)
        {
            var side = _cl.Curvature[i] > 0 ? -1.0 : 1.0;   // outside of a left turn is to the right
            var h = _cl.Heading[i];
            double nx = -Math.Sin(h), ny = Math.Cos(h);
            _spots.Add((_cl.X[i] - side * nx * 12, _cl.Y[i] - side * ny * 12));
        }
        _spot = 0;
    }

    (double S, double X, double Y, double H) Pose()
    {
        var n = _cl.X.Length;
        var s = ((_drv.S % _cl.Length) + _cl.Length) % _cl.Length;
        var i = (int)s % n;
        var j = (i + 1) % n;
        var f = s - Math.Floor(s);
        var x = _cl.X[i] * (1 - f) + _cl.X[j] * f;
        var y = _cl.Y[i] * (1 - f) + _cl.Y[j] * f;
        var h = j != 0 ? _cl.Heading[i] + (_cl.Heading[j] - _cl.Heading[i]) * f : _cl.Heading[i];
        return (s, x, y, h);
    }

    [LibraryImport("winmm.dll")] private static partial uint timeBeginPeriod(uint ms);
    [LibraryImport("winmm.dll")] private static partial uint timeEndPeriod(uint ms);

    void Run()
    {
        timeBeginPeriod(1);
        try
        {
            const double dt = LabCar.Dt;
            var last = _clock.Elapsed.TotalSeconds;
            var owed = 0.0;
            while (_running)
            {
                var now = _clock.Elapsed.TotalSeconds;
                owed = Math.Min(owed + now - last, 0.1);   // a stall drops time instead of running the car fast
                last = now;
                lock (_lock)
                {
                    _audio.SetSilent((_clock.ElapsedTicks - Interlocked.Read(ref _lastSeen)) / (double)Stopwatch.Frequency > PageTimeout);
                    var steps = (int)(owed / dt);
                    if (!_paused && steps > 0)
                    {
                        owed -= steps * dt;
                        for (var k = 0; k < steps; k++)
                        {
                            if (_mode == "free")
                            {
                                var c = _car;
                                c.V = 0; c.Gear = 1; c.Brake = 1; c.Gas = _freeGas; c.Neutral = true; c.ShiftT = 0;
                                c.Step(dt);
                                c.V = 0;
                            }
                            else
                            {
                                var lapBefore = _drv.Lap;
                                _drv.Update(dt);
                                _car.Step(dt);
                                _lapT += dt;
                                if (_drv.Lap != lapBefore) { _lastLap = _lapT; _lapT = 0; }
                            }
                        }
                        var (_, x, y, h) = Pose();
                        if (_audio.ViewName == "trackside")
                        {
                            var d = _spots.Select(p => Math.Sqrt((p.X - x) * (p.X - x) + (p.Y - y) * (p.Y - y))).ToList();
                            if (d[_spot] > 140) _spot = d.IndexOf(d.Min());
                            _audio.Trackside = (_spots[_spot].X, 1.6, _spots[_spot].Y);
                        }
                        _audio.Frame(steps * dt, _car, (x, y), h);
                    }
                    else
                    {
                        if (_paused) owed = 0;
                        _audio.S.Update();
                    }
                }
                Thread.Sleep(5);
            }
        }
        finally { timeEndPeriod(1); }
    }

    // --- page --------------------------------------------------------------------------------------------------
    static JArray Arr(IEnumerable<string> xs) => new(xs);

    public JObject State()
    {
        Interlocked.Exchange(ref _lastSeen, _clock.ElapsedTicks);
        lock (_lock)
        {
            var c = _car;
            var (s, x, y, h) = Pose();
            var z = _drv.Zone[(int)s % _drv.Zone.Length];
            var mix = new JObject();
            foreach (var (k, v) in _audio.Mix) mix[k] = v;
            var extra = new JObject();
            foreach (var (k, v) in _audio.ExtraDb) extra[k] = v;
            foreach (var (k, v) in _audio.ExtraOn) extra[k] = v;
            var slots = new JObject();
            foreach (var (k, v) in _audio.SlotFrom) slots[k] = v;
            var errors = new JObject();
            foreach (var (k, v) in _audio.Errors) errors[k] = v;
            return new JObject
            {
                ["s"] = s, ["x"] = x, ["y"] = y, ["h"] = h, ["kmh"] = c.V * 3.6, ["rpm"] = c.Rpm, ["gear"] = c.Gear,
                ["gas"] = c.Gas, ["throttle"] = c.Throttle, ["brake"] = c.Brake, ["boost"] = c.Boost, ["shifting"] = c.ShiftT > 0,
                ["zone"] = (string?)z["label"] ?? "", ["lap_t"] = _lapT, ["last_lap"] = _lastLap, ["view"] = _audio.ViewName,
                ["surface"] = _surface, ["mode"] = _mode, ["paused"] = _paused, ["mix"] = mix,
                ["muted"] = Arr(_audio.Muted.Order()), ["solo"] = Arr(_audio.Solo.Order()), ["mix_info"] = _audio.MixInfo(),
                ["mix_from"] = MixFrom, ["extra"] = extra, ["hard_mute"] = _audio.HardMute,
                ["spot"] = _audio.ViewName == "trackside" ? new JArray(_spots[_spot].X, _spots[_spot].Y) : null,
                ["errors"] = errors, ["slots"] = slots, ["bc"] = Arr(BcLines()),
            };
        }
    }

    public JObject TrackJson()
    {
        lock (_lock)
        {
            const int step = 2;
            var pts = new JArray();
            for (var i = 0; i < _cl.X.Length; i += step)
                pts.Add(new JArray(Math.Round(_cl.X[i], 2), Math.Round(_cl.Y[i], 2), Math.Round(_cl.Heading[i], 4), _cl.Piece[i]));
            var pieces = new JArray();
            foreach (var p in _cl.Pieces)
            {
                var z = p["zone"] as JObject ?? [];
                var kind = (string?)z["kind"];
                var edit = new JObject();
                foreach (var k in kind != null && Editable.TryGetValue(kind, out var ks) ? ks : []) if (z[k] != null) edit[k] = z[k];
                pieces.Add(new JObject { ["id"] = p["id"], ["kind"] = kind, ["label"] = (string?)z["label"] ?? "", ["edit"] = edit });
            }
            var stock = new JObject();
            foreach (var slot in Slots)
                stock[slot] = new JArray(_stock.OrderBy(c => c.Car, StringComparer.Ordinal).Select(c =>
                {
                    var ev = StockSlot(c, slot).Event;
                    return new JArray(c.Car, ev == null ? "" : ev[(ev.LastIndexOf('/') + 1)..]);
                }));
            return new JObject
            {
                ["name"] = _cl.Name, ["width"] = _cl.Width, ["length"] = _cl.Length, ["step"] = step, ["pts"] = pts, ["pieces"] = pieces,
                ["spots"] = new JArray(_spots.Select(p => new JArray(p.X, p.Y))), ["car"] = Spec.Name + (Tuned ? " (tuned)" : " (as built)"),
                ["groups"] = new JArray(LabAudio.MixGroups.Select(g => new JArray(g.Key, g.Label))), ["views"] = Arr(LabAudio.ViewOrder),
                ["stock"] = stock, ["stock_cars"] = Arr(_stock.Select(c => c.Car).Order(StringComparer.Ordinal)),
                ["estimates"] = Arr(Spec.Estimates), ["notes"] = Arr(Spec.Notes),
            };
        }
    }

    public string Command(JObject cmd)
    {
        var msg = "ok";
        lock (_lock)
        {
            var a = _audio;
            if (cmd["mix"] is JObject mx)
            {
                foreach (var (k, v) in mx) if (a.Mix.ContainsKey(k) && v != null) a.Mix[k] = Math.Clamp((double)v, -30, 20);
                a.ApplyMix();
            }
            if ((string?)cmd["mute"] is { } mu) { if (!a.Muted.Remove(mu)) a.Muted.Add(mu); a.ApplyMix(); }
            if ((string?)cmd["solo"] is { } so && a.Mix.ContainsKey(so)) { if (!a.Solo.Remove(so)) a.Solo.Add(so); a.ApplyMix(); }
            if ((bool?)cmd["unsolo"] == true) { a.Solo.Clear(); a.ApplyMix(); }
            if ((bool?)cmd["reset_mix"] == true)
            {
                foreach (var k in a.Mix.Keys.ToList()) a.Mix[k] = 0;
                a.Muted.Clear(); a.Solo.Clear(); a.ApplyMix();
            }
            if ((string?)cmd["view"] is { } vw) a.SetView(vw);
            if (cmd["extra"] is JObject ex)
                foreach (var (k, v) in ex)
                {
                    if (a.ExtraDb.ContainsKey(k) && v != null) a.ExtraDb[k] = (double)v;
                    if (a.ExtraOn.ContainsKey(k) && v != null) a.ExtraOn[k] = (bool)v;
                }
            if (cmd["slot"] is JObject sl && (string?)sl["slot"] is { } slot && Slots.Contains(slot) && (string?)sl["car"] is { } car
                && (car == "own" || StockOf(car) != null))
                SetSlot(slot, car);
            if ((string?)cmd["preset"] is { } pre && (pre == "own" || StockOf(pre) != null))
                foreach (var s2 in Slots) SetSlot(s2, pre);
            if ((string?)cmd["surface"] is { } sf && sf is "tarmac" or "gravel" && sf != _surface) { _surface = sf; Rebuild(); }
            if ((string?)cmd["mode"] is { } md && md is "loop" or "free") { _mode = md; if (md == "loop") Rebuild(); }
            if (cmd["gas"] is { } g && g.Type != JTokenType.Null) _freeGas = Math.Clamp((double)g, 0, 1);
            if (cmd["pause"] is { } pz && pz.Type != JTokenType.Null) _paused = (bool)pz;
            if ((bool?)cmd["restart"] == true) Rebuild();
            if ((bool?)cmd["hard_mute"] is { } hm) a.SetHardMute(hm);
            if (cmd["zone"] is JObject zc)
            {
                foreach (var p in _cl.Pieces)
                {
                    var zz = p["zone"] as JObject;
                    var kind = (string?)zz?["kind"];
                    if ((string?)p["id"] == (string?)zc["id"] && kind != null && Editable.TryGetValue(kind, out var ks) && ks.Contains((string?)zc["key"]))
                    {
                        zz![(string)zc["key"]!] = (double)zc["value"]!;
                        _drv.Zone = LabDriver.ZonesOf(_cl);
                        _drv.Plan = _drv.MakePlan();
                    }
                }
            }
            if ((bool?)cmd["load_game_mix"] == true) msg = LoadGameMix();
            if ((bool?)cmd["save_mix"] == true) msg = SaveMix();
            else if (cmd["mix"] != null || cmd["reset_mix"] != null || cmd["load_game_mix"] != null) SaveMix("sound lab, autosave");
        }
        return msg;
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(2000);
        lock (_lock) _audio.Dispose();
    }
}
