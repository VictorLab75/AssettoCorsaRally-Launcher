using Newtonsoft.Json.Linq;

namespace AcrLauncher.Content.Tuner.Lab;

/// <summary>The sound lab's test loop: pieces laid end to end, two free straights solved so it closes, centreline every
/// metre. Port of sound_lab/track.py.</summary>
public sealed class LabTrack
{
    public const double Step = 1.0;
    public JObject Spec { get; }
    public string Name => (string?)Spec["name"] ?? "test loop";
    public double Width => (double?)Spec["width"] ?? 8;
    public JArray Pieces => (JArray)Spec["pieces"]!;
    public double[] X = [], Y = [], Heading = [], Curvature = [];
    public int[] Piece = [];
    public double Length;

    public LabTrack(JObject spec) { Spec = spec; Sample(); }

    static (double x, double y, double h) Walk(JArray pieces, Dictionary<string, double> free)
    {
        double x = 0, y = 0, h = 0;
        foreach (var p in pieces)
        {
            if ((string?)p["type"] == "straight")
            {
                var L = free.TryGetValue((string)p["id"]!, out var f) ? f : (double?)p["length"] ?? 0;
                x += L * Math.Cos(h); y += L * Math.Sin(h);
            }
            else
            {
                double r = (double)p["radius"]!, a = (double)p["angle"]! * Math.PI / 180, s = a > 0 ? 1 : -1;
                double cx = x - s * r * Math.Sin(h), cy = y + s * r * Math.Cos(h), h2 = h + a;
                x = cx + s * r * Math.Sin(h2); y = cy - s * r * Math.Cos(h2); h = h2;
            }
        }
        return (x, y, h);
    }

    Dictionary<string, double> Solve()
    {
        var free = Pieces.Where(p => (string?)p["type"] == "straight" && ((bool?)p["free"] ?? false)).Select(p => (string)p["id"]!).ToList();
        if (free.Count == 0) return [];
        if (free.Count != 2) throw new InvalidOperationException($"need exactly two free straights, got {free.Count}");
        var b = free.ToDictionary(k => k, _ => 0.0);
        var (x0, y0, _) = Walk(Pieces, b);
        var cols = free.Select(k => { var d = new Dictionary<string, double>(b) { [k] = 1.0 }; var (x1, y1, _) = Walk(Pieces, d); return (x1 - x0, y1 - y0); }).ToList();
        // [a c; b d] [u v] = [-x0 -y0]
        double a11 = cols[0].Item1, a21 = cols[0].Item2, a12 = cols[1].Item1, a22 = cols[1].Item2, det = a11 * a22 - a12 * a21;
        double u = (-x0 * a22 + a12 * y0) / det, v = (a11 * -y0 + a21 * x0) / det;
        return new Dictionary<string, double> { [free[0]] = u, [free[1]] = v };
    }

    void Sample()
    {
        var free = Solve();
        List<double> xs = [], ys = [], hs = [], ks = [];
        List<int> pi = [];
        double x = 0, y = 0, h = 0, carry = 0;
        for (var i = 0; i < Pieces.Count; i++)
        {
            var p = Pieces[i];
            double L, k;
            if ((string?)p["type"] == "straight") { L = free.TryGetValue((string)p["id"]!, out var f) ? f : (double?)p["length"] ?? 0; k = 0; }
            else { var ang = (double)p["angle"]!; L = (double)p["radius"]! * Math.Abs(ang * Math.PI / 180); k = (ang > 0 ? 1.0 : -1.0) / (double)p["radius"]!; }
            var d = carry;
            while (d < L - 1e-9)
            {
                double px, py, ph;
                if (k == 0) { px = x + d * Math.Cos(h); py = y + d * Math.Sin(h); ph = h; }
                else { ph = h + k * d; px = x + (Math.Sin(ph) - Math.Sin(h)) / k; py = y - (Math.Cos(ph) - Math.Cos(h)) / k; }
                xs.Add(px); ys.Add(py); hs.Add(ph); ks.Add(k); pi.Add(i);
                d += Step;
            }
            carry = d - L;
            if (k == 0) { x += L * Math.Cos(h); y += L * Math.Sin(h); }
            else { var h2 = h + k * L; x += (Math.Sin(h2) - Math.Sin(h)) / k; y -= (Math.Cos(h2) - Math.Cos(h)) / k; h = h2; }
        }
        X = [.. xs]; Y = [.. ys]; Heading = [.. hs]; Curvature = [.. ks]; Piece = [.. pi];
        Length = X.Length * Step;
    }
}

/// <summary>The lab's car: longitudinal model only (no tyre slip, no bumps). Port of sound_lab/sim.py Car.</summary>
public sealed class LabCar
{
    public const double G = 9.81, Rho = 1.2, Dt = 0.005;
    public readonly LabCarSpec C;
    public readonly string Surface;
    public readonly double Final, Grip, R, M;
    public double[] Gears => C.Gears;
    public double V, Rpm, Boost, ShiftT, CutT, Gas, Brake, Throttle, Clutch = 1;
    public int Gear = 1, ShiftTo = 1, Bov;
    public bool Neutral;
    double _lastThr;

    public LabCar(LabCarSpec spec, string surface)
    {
        C = spec; Surface = surface;
        Final = spec.Final.GetValueOrDefault(surface, spec.Final.Values.FirstOrDefault(4.0));
        Grip = spec.GripG.GetValueOrDefault(surface, 1.0);
        R = spec.WheelRadius; M = spec.Mass; Rpm = spec.IdleRpm;
    }

    public double Ratio(int gear = 0) => Gears[(gear == 0 ? Gear : gear) - 1] * Final;
    public double WheelRpm(int gear = 0) => V / R * Ratio(gear) * 60 / (2 * Math.PI);

    public static double Lut(double[][] t, double x)
    {
        if (t.Length == 0) return 0;
        if (x <= t[0][0]) return t[0][1];
        for (var i = 1; i < t.Length; i++)
            if (x <= t[i][0]) { var (a, b) = (t[i - 1], t[i]); return b[0] > a[0] ? a[1] + (b[1] - a[1]) * (x - a[0]) / (b[0] - a[0]) : a[1]; }
        return t[^1][1];
    }

    double EngineTorque(double rpm, double thr)
    {
        var full = Lut(C.PowerLut, rpm) * (1 + Boost);
        var coast = -C.CoastTorque * rpm / C.CoastRefRpm;
        return thr * full + (1 - thr) * coast;
    }

    void StepTurbo(double dt)
    {
        var t = C.Turbo;
        var target = t.MaxBoost * Math.Min(1.0, Rpm / t.ReferenceRpm) * Math.Pow(Throttle, t.Gamma);
        target = Math.Min(target, t.Wastegate);
        var lag = target > Boost ? t.LagUp : t.LagDn;
        var k = 1 - Math.Pow(lag, dt * 333.0);   // AC runs its physics at 333 Hz
        var before = Boost;
        Boost += (target - Boost) * k;
        if (before > 0.5 && Gas < 0.1 && _lastThr >= 0.1) Bov++;   // pedal lift with boost up
        _lastThr = Gas;
    }

    public double Step(double dt)
    {
        var thr = Gas;
        if (Rpm >= C.LimiterRpm && CutT <= 0) CutT = 1.0 / C.LimiterHz;
        if (CutT > 0) { CutT -= dt; thr = 0; }
        if (ShiftT > 0)
        {
            ShiftT -= dt;
            if (ShiftTo > Gear) thr = 0;   // upshift: throttle cut while the clutch is open
            if (ShiftT <= 0) Gear = ShiftTo;
        }
        Throttle = thr;
        StepTurbo(dt);

        var free = ShiftT > 0;
        var idle = C.IdleRpm;
        var vLock = idle * 2 * Math.PI / 60 * R / Ratio(1);
        bool slipping;
        if (Neutral) { free = true; slipping = false; }
        else if (Gear == 1 && V < vLock * 1.6 && !free) { free = true; slipping = true; }
        else slipping = false;

        var fRes = 0.5 * Rho * C.Cda * V * V + C.Rolling * M * G * (V > 0.1 ? 1 : 0);
        var fBrake = Brake * Grip * G * M;
        double a;
        if (free)
        {
            var I = C.EngineInertia;
            var te = EngineTorque(Rpm, thr);
            var fDrive = 0.0;
            if (slipping && Gas > 0.05)
            {
                const double target = 4500.0;
                var tc = Rpm > 2500 ? Math.Min(te * 1.0, 700.0) : 0.0;
                fDrive = tc * Ratio(1) / R * 0.92;
                te -= tc * Math.Max(0.0, Math.Min(1.0, (Rpm - 2500) / (target - 2500)));
            }
            if (Rpm < idle && thr < 0.3) te += 60.0 * (idle - Rpm) / 200.0;   // idle controller
            Rpm += te / I * dt * 60 / (2 * Math.PI);
            Rpm = Math.Max(idle * 0.9, Rpm);
            fDrive = Math.Min(fDrive, Grip * G * M);
            a = (fDrive - fRes - fBrake) / M;
        }
        else
        {
            var te = EngineTorque(Rpm, thr);
            var fDrive = te * Ratio() / R * 0.92;
            fDrive = Math.Max(Math.Min(fDrive, Grip * G * M), -Grip * G * M);
            var mEff = M + C.EngineInertia * Math.Pow(Ratio() / R, 2);
            a = (fDrive - fRes - fBrake) / mEff;
        }
        V = Math.Max(0.0, V + a * dt);
        if (!free) Rpm = Math.Max(idle, WheelRpm());
        if (Gear == 1 && slipping && WheelRpm() >= Rpm) Rpm = WheelRpm();
        return a;
    }
}

/// <summary>The scripted driver: speed plan from the corners, braking points, zones. Port of sound_lab/sim.py Driver.</summary>
public sealed class LabDriver
{
    readonly LabCar _car;
    readonly LabTrack _cl;
    readonly int _n;
    public JObject[] Zone;
    readonly Dictionary<int, int> _pieceStart = [];
    public double[] Plan;
    public double S;
    double _idleLeft, _cruiseI = 0.3, _sinceShift = 9;
    bool _stopped, _braking, _armed;
    double? _limiterLeft;
    public int Lap;

    public LabDriver(LabCar car, LabTrack cl)
    {
        _car = car; _cl = cl; _n = cl.X.Length;
        Zone = ZonesOf(cl);
        for (var i = 0; i < _n; i++) _pieceStart.TryAdd(cl.Piece[i], i);
        Plan = MakePlan();
        var si = StopIndex();
        S = si;
        _idleLeft = (string?)Zone[si % _n]["kind"] == "stop" ? (double?)Zone[si % _n]["idle_s"] ?? 4 : 0;
        _stopped = _idleLeft > 0;
    }

    public static JObject[] ZonesOf(LabTrack cl) => cl.Piece.Select(i => cl.Pieces[i]["zone"] as JObject ?? []).ToArray();

    int StopIndex()
    {
        for (var i = 0; i < Zone.Length; i++) if ((string?)Zone[i]["kind"] == "stop") return i + 20;
        return 0;
    }

    public double[] MakePlan()
    {
        var v = new double[_n];
        for (var i = 0; i < _n; i++)
        {
            var k = Math.Abs(_cl.Curvature[i]);
            v[i] = Math.Min(k > 0 ? Math.Sqrt(_car.Grip * LabCar.G / Math.Max(k, 1e-6)) : 90.0, 90.0);
            if ((string?)Zone[i]["kind"] == "cruise") v[i] = Math.Min(v[i], (double)Zone[i]["speed_kmh"]! / 3.6);
        }
        v[StopIndex() % _n] = 0;
        var dec = _car.Grip * LabCar.G * 0.85;
        for (var r = 0; r < 2; r++)
            for (var i = _n - 1; i >= 0; i--)
                v[i] = Math.Min(v[i], Math.Sqrt(v[(i + 1) % _n] * v[(i + 1) % _n] + 2 * dec * LabTrack.Step));
        return v;
    }

    public void Update(double dt)
    {
        var car = _car;
        var c = car.C;
        var i = (int)S % _n;
        var z = Zone[i];
        var kind = (string?)z["kind"];
        _sinceShift += dt;
        var si = StopIndex();
        if (_stopped)
        {
            car.Gas = 0; car.Brake = 0.4;
            _idleLeft -= dt;
            if (_idleLeft <= 0) { _stopped = false; car.Gear = 1; car.Brake = 0; }
            return;
        }
        var toStop = ((si - S) % _n + _n) % _n;
        if (!_armed && 100 < toStop && toStop < _n - 100) _armed = true;
        var v = car.V;
        var dec = car.Grip * LabCar.G;
        if (_armed && toStop < 120)
        {
            var need = v * v / (2 * Math.Max(toStop - 0.5, 0.3));
            if (toStop < 0.8 || (v < 1.0 && toStop < 3))
            {
                _armed = false; _stopped = true;
                _idleLeft = (double?)Zone[si % _n]["idle_s"] ?? 4;
                car.Gas = 0; car.Brake = 0.4; car.V = 0; car.ShiftT = 0; car.Gear = 1;
                Lap++;
                return;
            }
            if (need > 0.5 * dec || _braking)
            {
                _braking = true;
                car.Gas = 0;
                car.Brake = Math.Min(1.0, need / dec);
                if (v < 2.0)
                {
                    car.Brake = toStop < 4 ? Math.Max(car.Brake, 0.15) : 0.0;
                    car.Gas = toStop < 4 ? 0.0 : 0.15;
                }
            }
            else { car.Gas = 0.6; car.Brake = 0; }
        }
        else
        {
            var need = 0.0;
            for (var d = 4; d < 200; d += 2)
            {
                var vt = Plan[(i + d) % _n] + 1.0;
                if (v > vt) need = Math.Max(need, (v * v - vt * vt) / (2 * d));
            }
            if (need > 0.75 * dec || (_braking && need > 0.25 * dec))
            {
                _braking = true; car.Gas = 0; car.Brake = Math.Min(1.0, need / dec * 1.05);
            }
            else
            {
                _braking = false; car.Brake = 0; car.Gas = 1;
                if (kind == "cruise")
                {
                    var err = (double)z["speed_kmh"]! / 3.6 - v;
                    _cruiseI = Math.Clamp(_cruiseI + err * dt * 0.1, 0, 1);
                    car.Gas = Math.Clamp(_cruiseI + err * 0.15, 0, 1);
                }
                else if (kind == "corner")
                {
                    car.Gas = Math.Clamp(0.45 + (Plan[i] - v) * 0.12, 0, 1);
                }
                else if (kind == "lift")
                {
                    if (i - _pieceStart[_cl.Piece[i]] >= ((double?)z["lift_from_m"] ?? 0)) car.Gas = 0;
                }
                if (kind != "cruise") _cruiseI = 0.3;
            }
        }
        // gears
        if (car.ShiftT <= 0)
        {
            var hold = false;
            if (kind == "limiter")
            {
                if (_limiterLeft == null && car.Rpm >= c.LimiterRpm - 100) _limiterLeft = (double?)z["hold_s"] ?? 2.5;
                if (_limiterLeft == null || _limiterLeft > 0) hold = true;
                if (_limiterLeft != null) _limiterLeft -= dt;
            }
            else _limiterLeft = null;
            var upRpm = kind != "corner" ? c.ShiftUpRpm : c.LimiterRpm - 150;
            if (!hold && !_braking && car.Gas > 0.5 && car.Rpm >= upRpm && car.Gear < car.Gears.Length)
            {
                car.ShiftTo = car.Gear + 1;
                car.ShiftT = c.ShiftUpS + c.AutoCutoffS;
                _sinceShift = 0;
            }
            else if (car.Gear > 1 && _sinceShift > 0.25)
            {
                var lower = car.WheelRpm(car.Gear - 1);
                if ((_braking && lower < 5800) || (!_braking && _sinceShift > 1.0 && car.Rpm < c.ShiftDnRpm && lower < 6000))
                {
                    car.ShiftTo = car.Gear - 1;
                    car.ShiftT = c.ShiftDnS;
                    _sinceShift = 0;
                }
            }
        }
        // throttle blip while a downshift is in progress (rev match)
        if (car.ShiftT > 0 && car.ShiftTo < car.Gear) car.Gas = car.Rpm < car.WheelRpm(car.ShiftTo) ? 0.8 : 0.0;
        S += car.V * dt;
    }
}
