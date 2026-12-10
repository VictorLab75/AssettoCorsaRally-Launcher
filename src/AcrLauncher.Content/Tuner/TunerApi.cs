using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using AcrLauncher.Content.Tuner.Lab;

namespace AcrLauncher.Content.Tuner;

/// <summary>
/// The Car Tuner page's API (the routes of the Car Tuner's server.py the launcher keeps), answered in-process: the
/// launcher's page host hands every request of the page to <see cref="Handle"/>; nothing listens on a port.
/// Long jobs (installing a tune) run in the background: /api/job tells how one is going.
/// </summary>
public sealed class TunerApi(Func<TunerService?> service, Func<string, string, string?> carImage, string descriptionsFile, Func<string?> notReady)
{
    public sealed record Response(int Status, string ContentType, byte[] Body);

    static Response Json(JToken o, int status = 200) => new(status, "application/json", Encoding.UTF8.GetBytes(o.ToString(Formatting.None)));
    static Response Error(string msg, int status = 500) => Json(new JObject { ["error"] = msg }, status);

    // ---------------------------------------------------------------- progress / jobs

    readonly object _lock = new();
    string _say = "";
    JObject _job = new() { ["state"] = "idle" };
    CancellationTokenSource? _cts;

    void Say(string s) { lock (_lock) _say = s; }

    JObject JobJson() { lock (_lock) { var j = (JObject)_job.DeepClone(); j["progress"] = _say; return j; } }

    void StartJob(string kind, string carId, Func<CancellationToken, JObject> work)
    {
        lock (_lock)
        {
            if ((string?)_job["state"] == "running") throw new InvalidOperationException("another job is running");
            _cts = new CancellationTokenSource();
            _job = new JObject { ["state"] = "running", ["kind"] = kind, ["car"] = carId, ["started"] = DateTime.Now.ToString("HH:mm:ss") };
        }
        var ct = _cts.Token;
        _ = Task.Run(() =>
        {
            JObject result;
            try { result = new JObject { ["state"] = "done", ["kind"] = kind, ["car"] = carId, ["report"] = work(ct) }; }
            catch (OperationCanceledException) { result = new JObject { ["state"] = "failed", ["kind"] = kind, ["car"] = carId, ["error"] = "stopped" }; }
            catch (Exception e) { result = new JObject { ["state"] = "failed", ["kind"] = kind, ["car"] = carId, ["error"] = e.Message }; }
            lock (_lock) { _job = result; _say = ""; }
        });
    }

    // ---------------------------------------------------------------- sound lab (one at a time)

    readonly object _labLock = new();
    SoundLab? _lab;
    string _labError = "";

    JObject LabStatus()
    {
        lock (_labLock)
            return _lab == null
                ? new JObject { ["running"] = false, ["error"] = _labError }
                : new JObject { ["running"] = true, ["car"] = _lab.CarId, ["name"] = _lab.Spec.Name, ["tuned"] = _lab.Tuned, ["mix_from"] = _lab.MixFrom,
                                ["estimates"] = new JArray(_lab.Spec.Estimates), ["notes"] = new JArray(_lab.Spec.Notes) };
    }

    public void StopLab()
    {
        lock (_labLock) { _lab?.Dispose(); _lab = null; }
    }

    JObject StartLab(TunerService s, string id, bool tuned)
    {
        StopLab();
        lock (_labLock)
        {
            _labError = "";
            try
            {
                var car = s.Car(id, "mod", Say);
                var spec = LabCars.Build(s, car, tuned);
                var web = Path.GetDirectoryName(descriptionsFile)!;
                _lab = new SoundLab(car.Id, tuned, spec, s.Source.Game.Root, Path.Combine(web, "lab", "test_loop.json"), LabCars.Stock(s.Source),
                                    Path.Combine(TunerSource.Store, "lab", "mixes"), s.Source.Game.Ue4ssModsDir);
            }
            catch (Exception e) { _labError = e.Message; throw; }
        }
        return LabStatus();
    }

    SoundLab Lab() { lock (_labLock) return _lab ?? throw new InvalidOperationException("The sound lab is not running."); }

    // ---------------------------------------------------------------- dispatch

    /// <param name="path">the request's path ("/api/car")</param>
    /// <param name="query">its query values</param>
    /// <param name="body">a POST's JSON body (null for GET)</param>
    public Response Handle(string method, string path, IReadOnlyDictionary<string, string> query, string? body)
    {
        try
        {
            if (path == "/api/progress") return Json(JobJson());
            if (path == "/api/descriptions")
                return new(200, "application/json", File.Exists(descriptionsFile) ? File.ReadAllBytes(descriptionsFile) : Encoding.UTF8.GetBytes("{}"));
            if (path == "/img")
            {
                var png = carImage(query.GetValueOrDefault("kind") ?? "mod", query.GetValueOrDefault("id") ?? "");
                return png != null && File.Exists(png) ? new(200, "image/png", File.ReadAllBytes(png)) : new(404, "image/png", []);
            }
            // the lab page's own routes (lab.html): answered while a lab runs, whatever the tuner is doing
            if (path == "/api/lab/status") return Json(LabStatus());
            if (path == "/api/lab/track") return Json(Lab().TrackJson());
            if (path == "/api/lab/state") return Json(Lab().State());
            if (path == "/api/lab/cmd") return Json(new JObject { ["msg"] = Lab().Command(string.IsNullOrEmpty(body) ? [] : TunerModel.Parse(body)) });
            if (path == "/api/lab/stop") { StopLab(); return Json(LabStatus()); }
            if (notReady() is { } why) return Error(why, 503);
            var s = service() ?? throw new InvalidOperationException("The Car Tuner isn't ready.");
            string Q(string k) => query.TryGetValue(k, out var v) ? v : throw new ArgumentException("missing " + k);
            if (method == "GET")
            {
                switch (path)
                {
                    case "/api/cars":
                        s.Source.EnsureStock(Say, CancellationToken.None);
                        var cars = s.CarsJson(Say);
                        Say("");
                        return Json(cars);
                    case "/api/car":
                        return Json(s.CarView(s.Car(Q("id"), query.GetValueOrDefault("kind") ?? "mod", Say)));
                    case "/api/extras":
                        return Json(s.Extras(s.Car(Q("id"), query.GetValueOrDefault("kind") ?? "mod", Say)));
                    case "/api/tyres":
                        return Json(s.Tyres(s.Car(Q("id"), query.GetValueOrDefault("kind") ?? "mod", Say), Q("row")));
                    case "/api/gears":
                        return Json(new JObject(s.GearTable().Select(kv => new JProperty(kv.Key, kv.Value))));
                    case "/api/job":
                        return Json(JobJson());
                }
                return Error("not found", 404);
            }
            var b = string.IsNullOrEmpty(body) ? new JObject() : TunerModel.Parse(body);
            string B(string k) => (string?)b[k] ?? throw new ArgumentException("missing " + k);
            switch (path)
            {
                case "/api/save":
                {
                    var t = TunerModel.SaveTune(B("id"), b["edits"] as JObject ?? [], b["curves"] as JObject ?? [], (string?)b["note"] ?? "");
                    return Json(new JObject { ["ok"] = true, ["tune"] = t });
                }
                case "/api/install":
                {
                    var id = B("id");
                    if (b["edits"] is JObject e) TunerModel.SaveTune(id, e, b["curves"] as JObject ?? [], "saved before install");
                    var packOnly = (bool?)b["pack_only"] ?? false;
                    StartJob(packOnly ? "pack" : "install", id, ct => s.Install(id, Say, ct, packOnly));
                    return Json(new JObject { ["ok"] = true });
                }
                case "/api/uninstall":
                    return Json(s.Uninstall(B("id")));
                case "/api/job/stop":
                    lock (_lock) _cts?.Cancel();
                    return Json(new JObject { ["ok"] = true });
                case "/api/lab/start":
                {
                    var id = B("id");
                    var tuned = (bool?)b["tuned"] ?? true;
                    if (tuned && b["edits"] is JObject e) TunerModel.SaveTune(id, e, b["curves"] as JObject ?? [], "saved before the sound lab");
                    return Json(StartLab(s, id, tuned));
                }
                case "/api/describe":
                    return Json(new JObject { ["text"] = TunerService.DraftDescription(s.CarView(s.Car(B("id"), "mod", Say))) });
            }
            return Error("not found", 404);
        }
        catch (Exception e) when (e is KeyNotFoundException or ArgumentException) { return Error(e.Message, 400); }
        catch (Exception e) { return Error(e.Message); }
    }
}
