using AcrLauncher.Content;
using AcrLauncher.Core;
using System.Text;

const string Usage = """
acrl — Assetto Corsa Rally launcher CLI

  acrl info                      game folder, build id, mod folders
  acrl mods                      pak mods as a tree (folders with 2+ mods are groups)
  acrl enable  <mod or group>    move a mod, or every mod of a group, into ~mods
  acrl disable <mod or group>    move a mod, or every mod of a group, to ACR-Disabled-Mods
  acrl category <path> <Car|Stage|Codriver|Misc|auto>   set (or clear) a mod's / group's category
  acrl files <mod or group>      package paths inside the mod's .utoc
  acrl config                    show the mappings / Oodle settings
  acrl config auto [--fresh]     find mappings + Oodle on this PC, prove them on the stock tables, keep copies
                                 (--fresh: ignore the paths already set)
  acrl config usmap <file|dir>   CUE4Parse mappings (a folder of <buildid>.usmap files works across updates)
  acrl config oodle <dll>        Oodle runtime (oodle-data-shared.dll)
  acrl config tool <exe>         acr-mappings.exe (found automatically when unset)
  acrl mappings make [--cached]  make this build's mappings with acr-mappings: STARTS ACR through Steam, reads it
                                 read-only and closes it (--cached: reuse acr-mappings' cached file if it has one;
                                 --allow-build-mismatch: try even if its signatures are for another build)
  acrl content [--images <dir>]  cars and stages, stock and per mod (optionally decode every menu image)
  acrl events [--all]            the game's events (challenges): medal targets and your results from the save
                                 (--all: every event, not only the first of each group)
  acrl profile                   driver / co-driver and medal totals from the save
  acrl setups [--file <sav>]     car setups saved by the game (CarSetupsDataSaveSlot.sav)
        show <car> <name> [--ranges [--surface Gravel]]  every setting (and the game's range for the car)
        defaults [<car>]           the game's Tarmac/Gravel default setups (what the game data gives)
        export <car> <name> <out>  write it as a shareable .acrsetup file
        import <file.acrsetup>...  add setups to the save (game closed; keeps .launcher.bak / .launcher.prev)
        delete <car> <name>        remove one (game closed)
  acrl video [key=value ...]     show (or set, game closed) GameUserSettings.ini display keys:
                                 res=1920x1080 mode=0|1|2 vsync=on|off fps=<limit, 0 = none> hdr=on|off
  acrl ue4ss                     UE4SS mods and their mods.txt state
  acrl ue4ss-set <name> on|off   switch a UE4SS mod
  acrl launch                    start the game through Steam
  acrl quick <car row> <stage row> [--no-start] [--keep-splash] [--stay]
                                 quick launch: install/switch on the AcrQuickLaunch UE4SS mod, write the request, start
                                 the game; it goes from the main menu straight into a Single Stage with that car/stage,
                                 and back at the main menu it closes the game (--stay: keep the menu)
  acrl quick log                 what the mod did on the last quick launch
  acrl tables                    switched-on mods that ship copies of the game's tables, and whether the launcher's
                                 merged pak is up to date for this game build
  acrl tables merge [--out <dir>]  build the merged pak (game's current tables + the mods' own rows) into ~mods
                                 (game closed); --out: build it into <dir> instead, nothing written in the game
  acrl fixes                     switched-on mods made for an older game build, and the launcher's fixes for them
  acrl fixes run [--out <dir>] [--mod <id>]...  check the mods due a check and build their fixes into ~mods (game
                                 closed); --out: into <dir> instead, nothing written in the game; --mod: check these

options: --game <install folder>  (default: ACR_GAME_DIR, then Steam libraries)
""";

var argList = args.ToList();
string? gameArg = null;
var gi = argList.IndexOf("--game");
if (gi >= 0 && gi + 1 < argList.Count) { gameArg = argList[gi + 1]; argList.RemoveRange(gi, 2); }
var li = argList.IndexOf("--lang"); // the game's text in this language (e.g. fr), as the launcher set to it reads it
if (li >= 0 && li + 1 < argList.Count) { AcrLauncher.Core.L.Set(argList[li + 1]); argList.RemoveRange(li, 2); }
if (argList.Count == 0 || argList[0] is "-h" or "--help") { Console.WriteLine(Usage); return 0; }

var game = GameLocator.Find(gameArg);
if (game == null) { Console.Error.WriteLine("Assetto Corsa Rally not found; pass --game <folder>."); return 2; }

try
{
    switch (argList[0])
    {
        case "info":
            Console.WriteLine($"game      {game.Root}");
            Console.WriteLine($"build     {game.BuildId ?? "(unknown)"}");
            Console.WriteLine($"mods      {game.ModsDir}");
            Console.WriteLine($"disabled  {game.DisabledModsDir}");
            Console.WriteLine($"ue4ss     {(Ue4ssMods.Installed(game) ? game.Ue4ssModsDir : "(not installed)")}");
            Console.WriteLine($"running   {GameProcess.IsRunning()}");
            return 0;

        case "mods":
        {
            var overrides = LauncherSettings.Load().Categories;
            var tops = ModTree.Build(ModScanner.ScanAll(game), ModOrganizer.IsCategoryFolder).Select(n => (n, cat: ModCategories.Of(n, overrides))).ToList();
            foreach (var cat in Enum.GetValues<ModCategory>())
            {
                var inCat = tops.Where(t => t.cat == cat).ToList();
                if (inCat.Count == 0) continue;
                Console.WriteLine($"== {cat}");
                foreach (var (top, _) in inCat)
                    foreach (var (n, depth) in top.Walk())
                    {
                        var state = n.Enabled switch { true => "[on] ", false => "[off]", null => "[mix]" };
                        var label = new string(' ', depth * 4) + n.Name +
                                    (n.IsGroup ? $"  (group, {n.AllMods.Count()} mods)" : "") +
                                    (depth > 0 ? $"  <{ModCategories.Of(n, overrides)}>" : "") +
                                    (overrides.ContainsKey(n.Path) ? "  (category set by you)" : "");
                        Console.WriteLine($"{state} {label,-72} {Size(n.SizeBytes),10}   {n.Path}");
                        foreach (var w in n.Mod?.Warnings ?? []) Console.WriteLine($"      {new string(' ', depth * 4)}! {w}");
                    }
            }
            return 0;
        }

        case "category" when argList.Count >= 3:
        {
            var s = LauncherSettings.Load();
            if (argList[2] is "auto") s.Categories.Remove(argList[1]);
            else if (Enum.TryParse<ModCategory>(argList[2], true, out var c)) s.Categories[argList[1]] = c;
            else { Console.Error.WriteLine("category must be Car, Stage, Codriver, Misc or auto"); return 2; }
            s.Save();
            Console.WriteLine($"{argList[1]} -> {argList[2]}");
            return 0;
        }

        case "enable" or "disable" when argList.Count >= 2:
        {
            var enable = argList[0] == "enable";
            var path = argList[1];
            var mods = ModTree.Select(ModScanner.ScanAll(game), path);
            if (mods.Count == 0) { Console.Error.WriteLine($"No mod or group '{path}' (see the last column of `acrl mods`)."); return 1; }
            var changing = mods.Count(m => m.Enabled != enable);
            ModStore.SetEnabled(game, mods, enable);
            Console.WriteLine($"{(enable ? "enabled" : "disabled")} {path}: {changing} of {mods.Count} mod(s) moved");
            return 0;
        }

        case "files" when argList.Count >= 2:
        {
            var mods = ModTree.Select(ModScanner.ScanAll(game), argList[1]);
            if (mods.Count == 0) { Console.Error.WriteLine($"No mod or group '{argList[1]}'."); return 1; }
            foreach (var m in mods)
            {
                var utoc = m.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
                var res = utoc == null ? null : IoStoreToc.Read(utoc);
                Console.WriteLine($"== {m.Id}  mount={res?.MountPoint} files={res?.Files.Count ?? 0} {res?.Error}");
                foreach (var p in res?.Files ?? []) Console.WriteLine("   " + p);
            }
            return 0;
        }

        case "config" when argList.Count == 1:
        {
            var s = LauncherSettings.Load();
            Console.WriteLine($"settings  {s.FilePath}");
            Console.WriteLine($"usmap     {s.Usmap ?? "(not set)"} -> {ContentReader.ResolveUsmap(s.Usmap, game.BuildId) ?? "no file for build " + game.BuildId}");
            Console.WriteLine($"oodle     {s.OodleDll ?? "(not set)"}{(s.OodleDll != null && !File.Exists(s.OodleDll) ? "  (missing)" : "")}");
            return 0;
        }

        case "config" when argList.Count >= 2 && argList[1] == "auto":
        {
            var s = LauncherSettings.Load();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var r = ToolsLocator.Discover(game, s, Console.WriteLine, ignoreSettings: argList.Contains("--fresh"));
            Console.WriteLine($"\n{(r.Ok ? "found" : "incomplete")} in {sw.Elapsed.TotalSeconds:0.0} s");
            Console.WriteLine($"usmap  {r.Usmap ?? "(none)"}");
            Console.WriteLine($"oodle  {r.Oodle ?? "(none)"}");
            return r.Ok ? 0 : 1;
        }

        case "tables":
        {
            var mods = ModScanner.ScanAll(game);
            if (argList.Count >= 2 && argList[1] == "merge")
            {
                var s = LauncherSettings.Load();
                var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId);
                if (usmap == null) { Console.Error.WriteLine("No mappings for this build; make them first (acrl mappings make)."); return 2; }
                var retoc = TableMerge.FindRetoc();
                if (retoc == null) { Console.Error.WriteLine("tools/retoc/retoc.exe not found next to acrl."); return 2; }
                var oi = argList.IndexOf("--out");
                var r = TableMerge.Run(game, usmap, retoc, Console.WriteLine, default, oi >= 0 && oi + 1 < argList.Count ? Path.GetFullPath(argList[oi + 1]) : null);
                Console.WriteLine();
                Console.WriteLine(r.Text);
                Console.WriteLine();
                Console.WriteLine((r.Ok ? "ok: " : "failed: ") + r.Summary);
                return r.Ok ? 0 : 1;
            }
            var st = TableMods.Check(game, mods);
            foreach (var t in st.Mods)
            {
                Console.WriteLine($"{t.Mod.Name}  (order {TableMods.PakOrder(t.Mod.Name)})");
                foreach (var x in t.Tables) Console.WriteLine("    " + x[(x.LastIndexOf('/') + 1)..]);
            }
            Console.WriteLine();
            Console.WriteLine($"merged pak: {(st.OwnPakPresent ? "present" : "none")}; state: {st.Need}");
            return 0;
        }

        case "fixes":
        {
            var mods = ModScanner.ScanAll(game);
            if (argList.Count >= 2 && argList[1] == "run")
            {
                var s = LauncherSettings.Load();
                var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId);
                if (usmap == null) { Console.Error.WriteLine("No mappings for this build; make them first (acrl mappings make)."); return 2; }
                var retoc = TableMerge.FindRetoc();
                if (retoc == null) { Console.Error.WriteLine("tools/retoc/retoc.exe not found next to acrl."); return 2; }
                var oi = argList.IndexOf("--out");
                var only = argList.Select((a, i) => (a, i)).Where(x => x.a == "--mod" && x.i + 1 < argList.Count).Select(x => argList[x.i + 1]).ToList();
                var r = ModConvert.Run(game, usmap, retoc, Console.WriteLine, default, oi >= 0 && oi + 1 < argList.Count ? Path.GetFullPath(argList[oi + 1]) : null,
                    only: only.Count > 0 ? only : null, oodleDll: s.OodleDll);
                Console.WriteLine();
                Console.WriteLine(r.Text);
                Console.WriteLine();
                Console.WriteLine((r.Ok ? "ok: " : "failed: ") + r.Summary);
                return r.Ok ? 0 : 1;
            }
            var st = ModFixes.Check(game, mods);
            var state = ModFixes.LoadState();
            foreach (var m in ModFixes.Candidates(mods))
            {
                var e = state?.Mods.GetValueOrDefault(m.Id);
                Console.WriteLine($"{m.Id}: {(e == null ? "not checked" : e.Verdict + (e.MadeFor != null ? $" (made for {e.MadeFor})" : "") + (e.Fix != null ? $" → {e.Fix}" : ""))}");
            }
            foreach (var f in st.Stale) Console.WriteLine($"stale fix: {f.Id}");
            Console.WriteLine();
            Console.WriteLine($"state: {st.Need}; to check: {string.Join(", ", st.Mods.Select(m => m.Name))}");
            return 0;
        }

        // the Car Tuner's backend (ACR Launcher Prototype's Car Tuner page), for tests:
        //   acrl tuner cars | car <id> [stock] | setup <id> | install <id> [--pack-only] | uninstall <id> | lab <id> [--as-built] [--seconds N] [--sound] [--store <dir>]
        case "tuner" when argList.Count >= 2:
        {
            var s = LauncherSettings.Load();
            var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId);
            if (usmap == null) { Console.Error.WriteLine("No mappings for this build; make them first (acrl mappings make)."); return 2; }
            var retoc = TableMerge.FindRetoc();
            if (retoc == null) { Console.Error.WriteLine("tools/retoc/retoc.exe not found next to acrl."); return 2; }
            var si = argList.IndexOf("--store");
            if (si >= 0 && si + 1 < argList.Count) AcrLauncher.Content.Tuner.TunerSource.Store = Path.GetFullPath(argList[si + 1]);
            SetupLabels? labels = null;
            if (argList[1] is "setup" or "lab" && s.OodleDll is { } od && File.Exists(od))
            {
                using var cr = new ContentReader(game, usmap, od, ContentPaths.ImageCache);
                cr.Read(ModScanner.ScanAll(game), _ => { });
                labels = cr.ReadSetupLabels();
            }
            var allMods = ModScanner.ScanAll(game);
            var svc = new AcrLauncher.Content.Tuner.TunerService(new AcrLauncher.Content.Tuner.TunerSource(game, usmap, retoc), () => allMods, () => labels);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            void Say(string m) => Console.Error.WriteLine($"[{sw.Elapsed.TotalSeconds,6:0.0}s] {m}");
            svc.Source.EnsureStock(Say, default);
            switch (argList[1])
            {
                case "cars":
                    Console.WriteLine(svc.CarsJson(Say).ToString(Newtonsoft.Json.Formatting.Indented));
                    break;
                case "car" when argList.Count >= 3:
                {
                    var v = svc.CarView(svc.Car(argList[2], argList.Count >= 4 && argList[3] == "stock" ? "stock" : "mod", Say));
                    Console.WriteLine($"{v["id"]} {v["name"]}: {((Newtonsoft.Json.Linq.JArray)v["fields"]!).Count} fields, curves {string.Join(",", ((Newtonsoft.Json.Linq.JObject)v["curves"]!).Properties().Select(p => p.Name))}");
                    Console.WriteLine("packages: " + v["packages"]!.ToString(Newtonsoft.Json.Formatting.None));
                    foreach (var f in ((Newtonsoft.Json.Linq.JArray)v["fields"]!).Take(argList.Contains("--all") ? int.MaxValue : 40))
                        Console.WriteLine($"  {f["id"]} = {f["value"]?.ToString(Newtonsoft.Json.Formatting.None)} ({f["type"]}{((bool?)f["ro"] == true ? ", ro" : "")})");
                    break;
                }
                case "setup" when argList.Count >= 3:
                    Console.WriteLine(svc.CarView(svc.Car(argList[2], "mod", Say))["setup"]?.ToString(Newtonsoft.Json.Formatting.Indented));
                    break;
                case "install" when argList.Count >= 3:
                    Console.WriteLine(svc.Install(argList[2], Say, default, packOnly: argList.Contains("--pack-only")).ToString(Newtonsoft.Json.Formatting.Indented));
                    break;
                case "uninstall" when argList.Count >= 3:
                    Console.WriteLine(svc.Uninstall(argList[2]).ToString(Newtonsoft.Json.Formatting.Indented));
                    break;
                case "lab" when argList.Count >= 3:
                {
                    // the sound lab's car from the car's data, then (with --seconds N) the lab itself for N seconds, muted
                    // unless --sound: lap, speed, rpm and gear once a second
                    var car = svc.Car(argList[2], "mod", Say);
                    var spec = AcrLauncher.Content.Tuner.Lab.LabCars.Build(svc, car, tuned: !argList.Contains("--as-built"));
                    Console.WriteLine($"{spec.Name}: mass {spec.Mass} kg, wheel r {spec.WheelRadius} m, gears {string.Join(" ", spec.Gears)}, final {string.Join(" ", spec.Final.Select(kv => kv.Key + " " + kv.Value))}");
                    Console.WriteLine($"  limiter {spec.LimiterRpm} @ {spec.LimiterHz} Hz, inertia {spec.EngineInertia}, coast {spec.CoastTorque} Nm, turbo max {spec.Turbo.MaxBoost} ref {spec.Turbo.ReferenceRpm}");
                    Console.WriteLine($"  shift up {spec.ShiftUpRpm} dn {spec.ShiftDnRpm} times {spec.ShiftUpS}/{spec.ShiftDnS}/{spec.AutoCutoffS}");
                    Console.WriteLine("  power_lut " + string.Join(" ", spec.PowerLut.Select(p => $"{p[0]}:{p[1]}")));
                    Console.WriteLine($"  bank {spec.Bank}; eng {spec.EngEvent}; exh {spec.ExhEvent}; turbo {spec.TurboEvent}; trans {spec.TransEvent}; gearshift {spec.GearshiftEvent}");
                    Console.WriteLine("  turbo dB " + string.Join(" ", spec.TurboBaseDb.Select(kv => kv.Key + " " + kv.Value)) + "; trans dB " + string.Join(" ", spec.TransBaseDb.Select(kv => kv.Key + " " + kv.Value)));
                    foreach (var e in spec.Estimates) Console.WriteLine("  estimate: " + e);
                    foreach (var n in spec.Notes) Console.WriteLine("  note: " + n);
                    var secI = argList.IndexOf("--seconds");
                    if (secI < 0 || secI + 1 >= argList.Count) break;
                    var stock = AcrLauncher.Content.Tuner.Lab.LabCars.Stock(svc.Source);
                    Console.WriteLine($"stock sound sets: {stock.Count}");
                    var web = Path.Combine(AppContext.BaseDirectory, "tuner-web");
                    if (!Directory.Exists(web)) web = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "tuner-web"));
                    using var lab = new AcrLauncher.Content.Tuner.Lab.SoundLab(car.Id, !argList.Contains("--as-built"), spec, game.Root, Path.Combine(web, "lab", "test_loop.json"), stock,
                        Path.Combine(AcrLauncher.Content.Tuner.TunerSource.Store, "lab", "mixes"), game.Ue4ssModsDir);
                    if (!argList.Contains("--sound")) lab.Command(new Newtonsoft.Json.Linq.JObject { ["hard_mute"] = true });
                    Console.WriteLine("mixer: " + lab.MixFrom);
                    var t0 = lab.TrackJson();
                    Console.WriteLine($"track {t0["name"]} {t0["length"]} m");
                    var first = lab.State();
                    Console.WriteLine("mix_info " + first["mix_info"]!.ToString(Newtonsoft.Json.Formatting.None));
                    Console.WriteLine("bc " + string.Join(" | ", first["bc"]!));
                    for (var sec = 0; sec < int.Parse(argList[secI + 1]); sec++)
                    {
                        Thread.Sleep(1000);
                        var st = lab.State();
                        Console.WriteLine($"{sec + 1,4}s  {(double)st["kmh"]!,6:0.0} km/h {(double)st["rpm"]!,6:0} rpm  gear {st["gear"]}  thr {(double)st["throttle"]!:0.00} boost {(double)st["boost"]!:0.00}  lap {(double)st["lap_t"]!:0.0} last {st["last_lap"]}  {st["zone"]}  errors {st["errors"]!.ToString(Newtonsoft.Json.Formatting.None)}");
                    }
                    break;
                }
                default:
                    Console.Error.WriteLine("acrl tuner cars | car <id> [stock] [--all] | setup <id> | install <id> [--pack-only] | uninstall <id> | lab <id> [--as-built] [--seconds N] [--sound]");
                    return 2;
            }
            Say("done");
            return 0;
        }

        case "mappings" when argList.Count >= 2 && argList[1] == "make":
        {
            var s = LauncherSettings.Load();
            var tool = MappingsMaker.FindTool(s);
            if (tool == null) { Console.Error.WriteLine("acr-mappings.exe not found; set it with: acrl config tool <exe>"); return 2; }
            var ci = argList.IndexOf("--cache-dir");
            var cache = ci >= 0 && ci + 1 < argList.Count ? argList[ci + 1] : null;
            Console.WriteLine($"tool   {tool}");
            var r = MappingsMaker.MakeAsync(game, s, tool, Console.WriteLine, cache, force: !argList.Contains("--cached"),
                    allowBuildMismatch: argList.Contains("--allow-build-mismatch"))
                .GetAwaiter().GetResult();
            Console.WriteLine($"\n{(r.Ok ? "ok" : "failed")}: {r.Message}");
            if (r.Usmap != null) Console.WriteLine($"usmap  {r.Usmap}");
            return r.Ok ? 0 : 1;
        }

        case "config" when argList.Count >= 3 && argList[1] is "usmap" or "oodle" or "tool":
        {
            var s = LauncherSettings.Load();
            var value = Path.GetFullPath(argList[2]);
            if (!File.Exists(value) && !Directory.Exists(value)) { Console.Error.WriteLine($"Not found: {value}"); return 1; }
            if (argList[1] == "usmap") s.Usmap = value; else if (argList[1] == "tool") s.MappingsTool = value; else s.OodleDll = value;
            s.Save();
            Console.WriteLine($"{argList[1]} = {value}");
            return 0;
        }

        case "content":
        {
            var s = LauncherSettings.Load();
            var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId);
            var oodle = s.OodleDll;
            ContentReader? opened = null;
            if (usmap != null && oodle != null && File.Exists(oodle))
            {
                opened = new ContentReader(game, usmap, oodle, ContentPaths.ImageCache);
                if (!opened.CheckStock().ok) { opened.Dispose(); opened = null; Console.Error.WriteLine("Saved mappings do not read this build."); }
            }
            if (opened == null)
            {
                Console.Error.WriteLine("Searching this PC for mappings / Oodle…");
                var found = ToolsLocator.Discover(game, s, m => Console.Error.WriteLine(m), ignoreSettings: usmap != null);
                if (!found.Ok) { Console.Error.WriteLine("Not found. Set them by hand: acrl config usmap <file|folder>, acrl config oodle <dll>"); return 2; }
                opened = new ContentReader(game, found.Usmap!, found.Oodle!, ContentPaths.ImageCache);
            }
            var imgOut = argList.IndexOf("--images") is var ii && ii >= 0 && ii + 1 < argList.Count ? argList[ii + 1] : null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var reader = opened;
            var cat = reader.Read(ModScanner.ScanAll(game), msg => Console.Error.WriteLine(msg));
            Console.WriteLine($"read in {sw.Elapsed.TotalSeconds:0.0} s");

            foreach (var g in cat.Cars.GroupBy(c => c.Source.ToString()))
            {
                Console.WriteLine($"\n== Cars from {g.Key}{(g.First().Source.Enabled ? "" : " (disabled)")}: {g.Count()}");
                foreach (var c in g)
                {
                    Console.WriteLine($"   {c.Row,-34} {c.Name,-28} {c.ManufacturerName,-16} {c.Class,-8} {c.Year}  images: {string.Join(",", c.Images.Select(i => i.Kind))}");
                    if (argList.Contains("--liveries"))
                        foreach (var l in c.Liveries) Console.WriteLine($"        livery {l.Row,-34} {l.Name}{(l.Icon == null ? "" : "  (icon)")}{(l.IsStock ? "" : "  (not stock)")}");
                }
            }
            foreach (var g in cat.Stages.GroupBy(c => c.Source.ToString()))
            {
                Console.WriteLine($"\n== Stages from {g.Key}{(g.First().Source.Enabled ? "" : " (disabled)")}: {g.Count()}");
                foreach (var st in g)
                    Console.WriteLine($"   {st.Row,-40} {st.LocationName}/{st.CountryName} · {st.TrackName} – {st.StageName}  {st.LengthKm} km {st.Surface} elev {st.Elevation} w {st.RoadWidth} sect {st.Sectors} diff {st.Difficulty}  images: {string.Join(",", st.Images.Select(i => i.Kind))}");
            }
            if (argList.Contains("--options"))
            {
                var problems = new List<string>();
                foreach (var o in reader.ReadGameOptions(problems))
                {
                    Console.WriteLine($"\n[{o.Page}{(o.Section != "" ? " / " + o.Section : "")}] {o.Key}: {o.Label} -> {o.Target}.{o.Path} ({o.Kind}) default {o.Default ?? "?"}\n     {string.Join(" | ", o.Choices.Take(12).Select(c => c.Value + "=" + c.Label))}");
                    foreach (var l in o.Locks)
                        Console.WriteLine($"     lock when {string.Join(" and ", l.Requirements.Select(r => $"{r.Target}.{r.Path}={r.Value}"))} -> {(l.LockedValue ?? "current value")}{(l.Unavailable ? " (unavailable)" : "")}");
                }
                foreach (var p in problems) Console.WriteLine("! " + p);
            }
            if (argList.IndexOf("--raw") is var ri && ri >= 0 && ri + 1 < argList.Count)
            {
                var raw = reader.RawPackage(argList[ri + 1]);
                Console.WriteLine(raw == null ? "no package" : $"raw {raw.Length} bytes");
                if (raw != null) File.WriteAllBytes(argList[ri + 2], raw);
            }
            if (argList.Contains("--forecast"))
            {
                var problems = new List<string>();
                var fc = reader.ReadWeatherForecast(problems);
                if (fc != null)
                {
                    Console.WriteLine($"\nforecast: slot {fc.SlotSeconds} s, {WeatherForecastData.MainStageSlots} slots; icons: {string.Join(", ", fc.Icons.Select(i => i.Key + "=" + i.Value.AssetPath.Split('/')[^1]))}");
                    foreach (var (loc, byType) in fc.Temperatures)
                        Console.WriteLine($"  {loc}: " + string.Join("  ", byType.Select(t => t.Key + " " + string.Join(",", t.Value.Select(r => $"{r.StartSeconds / 3600:0}h {r.Min}-{r.Max}")))));
                    foreach (var g in cat.Stages.GroupBy(s => s.WeatherLocation)) Console.WriteLine($"  stages with weather location '{g.Key}': {g.Count()}");
                    foreach (var img in fc.Icons.Values) if (reader.GetPng(img, out var err) == null) Console.WriteLine($"! {img.AssetPath}: {err}");
                }
                foreach (var p in problems) Console.WriteLine("! " + p);
            }
            foreach (var (row, by) in cat.RowConflicts) Console.WriteLine($"! {row} added by {string.Join(", ", by)}");
            foreach (var p in cat.Problems) Console.WriteLine($"! {p}");

            if (imgOut != null)
            {
                sw.Restart();
                int ok = 0, fail = 0;
                foreach (var img in cat.Cars.SelectMany(c => c.Images).Concat(cat.Stages.SelectMany(x => x.Images)))
                {
                    var png = reader.GetPng(img, out var err);
                    if (png == null) { fail++; Console.WriteLine($"! {img.Source} {img.AssetPath}: {err}"); continue; }
                    ok++;
                    var name = (img.Source.IsStock ? "stock" : img.Source.ModId!.Replace('/', '_')) + "__" + img.AssetPath.Split('/')[^1].Split('.')[0] + ".png";
                    Directory.CreateDirectory(imgOut);
                    File.Copy(png, Path.Combine(imgOut, name), overwrite: true);
                }
                Console.WriteLine($"\nimages: {ok} decoded, {fail} failed in {sw.Elapsed.TotalSeconds:0.0} s -> {imgOut}");
            }
            return 0;
        }

        case "devices":
        {
            var devs = HidInput.List(argList.Contains("--all"));
            Console.WriteLine($"{devs.Count} game controller(s)");
            foreach (var d in devs)
                Console.WriteLine($"  {d.Id}  {d.Product}: {d.Axes.Count} axes ({string.Join(", ", d.Axes.Select(a => $"{a.Number}:{a.UsageName} {a.Min}..{a.Max}"))}), {d.Buttons.Count} buttons");
            if (InputSaves.ReadBindings() is { } b)
            {
                Console.WriteLine();
                Console.WriteLine($"bindings, profile {b.Profile}: {b.Bindings.Count}");
                foreach (var x in b.Bindings) Console.WriteLine($"  {x.Action,-24} {x.Key,-44} {x.DeviceText}");
            }
            else Console.WriteLine("bindings: not readable");
            var w = InputSaves.ReadWheelSettings();
            Console.WriteLine(w == null ? "wheel settings: not found" : "wheel: " + string.Join(", ", w.Select(v => $"{v.Name}={v.Value}")));
            if (argList.Count >= 2 && int.TryParse(argList[1], out var secs))
            {
                foreach (var d in devs) { d.ButtonDown += (c, n) => Console.WriteLine($"  {c.Id} button {n} down"); d.Start(); }
                var until = DateTime.Now.AddSeconds(secs);
                while (DateTime.Now < until)
                {
                    Thread.Sleep(1000);
                    foreach (var d in devs.Where(d => d.Axes.Count > 0))
                        Console.WriteLine($"  {d.Id} " + string.Join(" ", d.Axes.Select(a => $"{a.UsageName}={d.Value(a):0.00}")));
                }
                foreach (var d in devs) d.Dispose();
            }
            return 0;
        }

        case "pacenotes-test" when argList.Count >= 3:
        {
            // pacenotes-test <variant> <out dir>: the stock calls with the first one changed, built into <out dir> (never the game)
            using var reader = OpenContent();
            if (reader == null) return 2;
            var cat = reader.Read(ModScanner.ScanAll(game), _ => { });
            var entry = cat.Stages.FirstOrDefault(st => st.Source.IsStock && st.Row == argList[1])
                        ?? cat.Stages.FirstOrDefault(st => st.Source.Enabled && st.Row == argList[1]);
            var pn = reader.ReadPacenotes(argList[1], out var why, null, entry?.Source);
            if (pn == null) { Console.WriteLine("no pacenotes: " + why); return 1; }
            var calls = pn.Calls.Select(c => c.Copy()).ToList();
            calls[0].Tokens = ["Left6", "Caution"];
            calls[0].Description = "launcher test";
            calls.Add(new PacenoteCall { DistanceM = calls[^1].DistanceM + 50, LengthM = 20, Tokens = ["Finish"] });
            var edit = new PacenoteEdit { Table = pn.Source.Table, Variant = pn.Source.Variant, Calls = calls };
            var s = LauncherSettings.Load();
            var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId)!;
            var r = PacenoteBuild.Run(game, usmap, TableMerge.FindRetoc()!, [edit], Console.WriteLine, Path.GetFullPath(argList[2]));
            Console.WriteLine(r.Summary);
            Console.WriteLine(r.Text);
            return r.Ok ? 0 : 1;
        }

        case "voice-models":
            foreach (var m in WhisperModels.All)
                Console.WriteLine($"{m.Id,-6} {m.File,-24} {m.SizeText,7}  {(WhisperModels.IsInstalled(m) ? "downloaded" : "-")}");
            return 0;

        case "voice-download" when argList.Count >= 2:
        {
            // voice-download <id> [dir]: the launcher's model download (into [dir] for tests)
            var m = WhisperModels.Find(argList[1]);
            if (m == null) { Console.WriteLine("unknown model"); return 1; }
            var last = -1L;
            var err = await WhisperModels.DownloadAsync(m, new Progress<(long Done, long Total)>(p =>
            {
                var pc = p.Done * 100 / p.Total;
                if (pc / 10 != last / 10) { Console.WriteLine($"  {pc}%"); last = pc; }
            }), CancellationToken.None, argList.Count >= 3 ? argList[2] : null);
            Console.WriteLine(err ?? "ok, checksum matches: " + WhisperModels.PathOf(m, argList.Count >= 3 ? argList[2] : null));
            return err == null ? 0 : 1;
        }

        case "voice-match" when argList.Count >= 2:
        {
            // voice-match "<text>": the game words for what was said
            using var reader = OpenContent();
            if (reader == null) return 2;
            var voice = new PacenoteVoice(reader.ReadPacenoteTokens().Select(t => (t.Row, t.Category)));
            foreach (var w in voice.Match(string.Join(' ', argList.Skip(1))))
                Console.WriteLine($"  {w.Heard,-24} -> {w.Token}{(w.Replaced ? "   (replaced)" : "")}");
            return 0;
        }

        case "voice-spoken":
        {
            using var reader = OpenContent();
            if (reader == null) return 2;
            var voice = new PacenoteVoice(reader.ReadPacenoteTokens().Select(t => (t.Row, t.Category)));
            foreach (var (t, s) in voice.Spoken) Console.WriteLine($"{t}\t{s}");
            Console.WriteLine(voice.Prompt());
            return 0;
        }

        case "voice-wav" when argList.Count >= 3:
        {
            // voice-wav <model id or path> <16 kHz mono 16-bit wav> [steps]: transcribe as the live dictation does
            var model = WhisperModels.Find(argList[1]) is { } wm ? WhisperModels.PathOf(wm) : argList[1];
            using var reader = OpenContent();
            if (reader == null) return 2;
            var voice = new PacenoteVoice(reader.ReadPacenoteTokens().Select(t => (t.Row, t.Category)));
            var bytes = File.ReadAllBytes(argList[2]);
            var dataAt = 12;
            while (dataAt + 8 < bytes.Length && Encoding.ASCII.GetString(bytes, dataAt, 4) != "data") dataAt += 8 + BitConverter.ToInt32(bytes, dataAt + 4);
            var samples = new float[(bytes.Length - dataAt - 8) / 2];
            for (var i = 0; i < samples.Length; i++) samples[i] = BitConverter.ToInt16(bytes, dataAt + 8 + i * 2) / 32768f;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            using var whisper = new VoiceTranscriber(model, voice.Prompt());
            Console.WriteLine($"model loaded in {sw.ElapsedMilliseconds} ms; clip {samples.Length / (double)Microphone.Rate:0.0} s");
            // the live passes: the clip as it grows, every 0.6 s
            for (var n = Microphone.Rate * 6 / 10; n < samples.Length; n += Microphone.Rate * 6 / 10)
            {
                sw.Restart();
                var part = await whisper.TranscribeAsync(samples[..n]);
                Console.WriteLine($"  {n / (double)Microphone.Rate,4:0.0} s ({sw.ElapsedMilliseconds,4} ms): {part}");
            }
            sw.Restart();
            var text = await whisper.TranscribeAsync(samples);
            Console.WriteLine($"final ({sw.ElapsedMilliseconds} ms): {text}");
            foreach (var w in voice.Match(text))
                Console.WriteLine($"  {w.Heard,-24} -> {w.Token}{(w.Replaced ? "   (replaced)" : "")}");
            return 0;
        }

        case "pacenote-words":
        {
            using var reader = OpenContent();
            if (reader == null) return 2;
            foreach (var t in reader.ReadPacenoteTokens())
                Console.WriteLine($"{t.Row}\t{t.Category}\t{t.Pause}\t{t.BreakingPause}");
            return 0;
        }

        case "pacenotes-copy" when argList.Count >= 2:
        {
            // pacenotes-copy <variant>: what copying its calls to the location's other variants would do (nothing saved)
            using var reader = OpenContent();
            if (reader == null) return 2;
            var cat = reader.Read(ModScanner.ScanAll(game), _ => { });
            var src = cat.Stages.FirstOrDefault(st => st.Source.IsStock && st.Row == argList[1]);
            if (src == null) { Console.WriteLine("no such stock stage"); return 1; }
            var pn = reader.ReadPacenotes(src.Row, out var why);
            if (pn?.Source.Road is not { } road) { Console.WriteLine("no pacenotes: " + why); return 1; }
            Console.WriteLine($"{src.Row}: {pn.Calls.Count} calls, road {road.LengthM:0} m");
            foreach (var other in cat.Stages.Where(st => st.Source.IsStock && st.LocationRow == src.LocationRow && st.Row != src.Row))
            {
                var t = reader.ReadPacenotes(other.Row, out var w2);
                if (t?.Source.Road is not { } tr) { Console.WriteLine($"  {other.Row,-40} no pacenotes ({w2})"); continue; }
                if (t.Source.Table == pn.Source.Table) { Console.WriteLine($"  {other.Row,-40} same table"); continue; }
                var res = PacenoteCopy.Apply(road, pn.Calls, tr, t.Calls, t.Calls, out var copied);
                Console.WriteLine(res == null
                    ? $"  {other.Row,-40} shares no road this way"
                    : $"  {other.Row,-40} {copied} calls copied, {res.Count - copied} of its {t.Calls.Count} kept -> {res.Count}");
            }
            return 0;
        }

        case "pacenotes" when argList.Count >= 2:
        {
            using var reader = OpenContent();
            if (reader == null) return 2;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            // a switched-on mod's stage is read from its container (the stock one first when both have the row)
            var cat = reader.Read(ModScanner.ScanAll(game), _ => { });
            var entry = cat.Stages.FirstOrDefault(st => st.Source.IsStock && st.Row == argList[1])
                        ?? cat.Stages.FirstOrDefault(st => st.Source.Enabled && st.Row == argList[1]);
            if (entry is { Source.IsStock: false }) Console.WriteLine($"stage of {entry.Source.ModId}");
            var pn = reader.ReadPacenotes(argList[1], out var why, Console.WriteLine, entry?.Source);
            if (pn == null) { Console.WriteLine("no pacenotes: " + why); return 1; }
            var road = pn.Source.Road;
            Console.WriteLine($"{pn.Source.Variant}: level {pn.Source.Level}, table {pn.Source.Table}, {pn.Calls.Count} calls, " +
                $"road {(road == null ? "not found" : $"{road.Points.Count} points, {road.LengthM:0} m")} in {sw.Elapsed.TotalSeconds:0.0} s");
            foreach (var c in pn.Calls.Take(argList.Count >= 3 && int.TryParse(argList[2], out var n) ? n : 12))
            {
                var at = road?.At(c.DistanceM);
                Console.WriteLine($"  {c.DistanceM,8:0.0} m  +{c.LengthM,6:0.0}  {string.Join(' ', c.Tokens)}{(c.LinkToNext ? "  >" : "")}" +
                    (at is { } a ? $"   at ({a.X:0},{a.Y:0})" : ""));
            }
            var tokens = reader.ReadPacenoteTokens();
            Console.WriteLine($"{tokens.Count} words, categories: {string.Join(", ", tokens.Select(t => t.Category).Distinct())}");
            return 0;
        }

        case "rallies":
        {
            using var reader = OpenContent();
            if (reader == null) return 2;
            var rc = reader.ReadRallies();
            Console.WriteLine($"{rc.Presets.Count} rally presets; time attack: {rc.TimeAttack}");
            foreach (var p in rc.Presets)
            {
                Console.WriteLine($"\n{p.Row}  \"{p.Name}\"  {p.Location}  {p.Days} day(s)");
                foreach (var s in p.Stages)
                    Console.WriteLine($"  day {s.Day}  {s.Track,-40} {(s.ServicePark ? "service park" : "no zone"),-13} weather {s.Weather ?? "-"}  start {s.StartSeconds}");
            }
            return 0;
        }

        case "events":
        {
            using var reader = OpenContent();
            if (reader == null) return 2;
            var cat = reader.ReadChallenges();
            var save = PlayerSave.TryLoad(null, out var serr);
            if (save == null) Console.Error.WriteLine("Save: " + serr);
            var all = argList.Contains("--all");
            int Count(IEnumerable<string> ids, Medal m) => ids.Count(i => save?.Results.TryGetValue(i, out var r) == true && r.Medal == m);
            var allIds = cat.Challenges.Keys.ToList();
            var won = allIds.Count(i => save?.Results.TryGetValue(i, out var r) == true && r.Medal != Medal.None);
            Console.WriteLine($"{cat.Challenges.Count} events in {cat.Groups.Count} groups · medals {won}/{allIds.Count}: " +
                              $"gold {Count(allIds, Medal.Gold)}, silver {Count(allIds, Medal.Silver)}, bronze {Count(allIds, Medal.Bronze)}");
            foreach (var c in cat.Categories)
            {
                Console.WriteLine($"\n== {c.Name}");
                foreach (var g in cat.Groups.Where(g => g.Category == c.Row))
                {
                    var ids = g.Challenges;
                    Console.WriteLine($"  {g.Name,-32} {ids.Count(i => save?.Results.TryGetValue(i, out var r) == true && r.Medal != Medal.None)}/{ids.Count}" +
                                      $"  g{Count(ids, Medal.Gold)} s{Count(ids, Medal.Silver)} b{Count(ids, Medal.Bronze)}" +
                                      $"  needs {g.RequiredMedals}  tile: {g.Tile?.AssetPath.Split('/')[^1]}");
                    foreach (var id in all ? ids : ids.Take(1))
                    {
                        if (!cat.Challenges.TryGetValue(id, out var ch)) { Console.WriteLine($"     ! {id} missing"); continue; }
                        var res = save?.Results.GetValueOrDefault(id);
                        var targets = ch.ByTime
                            ? string.Join(" ", ch.MedalSeconds.OrderBy(k => k.Key).Select(k => $"{k.Key.ToString()[0]}:{RaceTime.Format(k.Value)}"))
                            : string.Join(" ", ch.MedalPositions.OrderBy(k => k.Key).Select(k => $"{k.Key.ToString()[0]}:P{k.Value}"));
                        var mine = res == null ? "—" : $"{res.Medal} {(res.Seconds is { } s ? RaceTime.Format(s) : res.Position is { } p ? "P" + p : "")}";
                        Console.WriteLine($"     {ch.Name,-22} {ch.EventTypeName,-18} {ch.TrackRow,-34} {ch.CarRow,-24} {ch.Weather.Split(':')[^1],-14} " +
                                          $"{TimeSpan.FromSeconds(ch.StartSeconds):hh\\:mm}  {targets}  | {mine}");
                    }
                }
            }
            return 0;
        }

        case "setups":
        {
            var rest = argList.Skip(1).ToList();
            var fi = rest.IndexOf("--file");
            var path = CarSetupFile.DefaultPath;
            if (fi >= 0 && fi + 1 < rest.Count) { path = rest[fi + 1]; rest.RemoveRange(fi, 2); }
            var file = CarSetupFile.TryLoad(path, out var ferr);
            if (file == null) { Console.Error.WriteLine(ferr); return 1; }
            var sub = rest.FirstOrDefault() ?? "list";
            CarSetup? Pick()
            {
                if (rest.Count < 3) { Console.Error.WriteLine($"usage: acrl setups {sub} <car> <name>"); return null; }
                var s = file.Find(rest[1], rest[2]);
                if (s == null) Console.Error.WriteLine($"No setup \"{rest[2]}\" for {rest[1]}.");
                return s;
            }
            bool Writable()
            {
                if (GameProcess.IsRunning()) { Console.Error.WriteLine("Close the game first: it keeps its setups in memory and would write over the change."); return false; }
                if (!file.CanWrite) { Console.Error.WriteLine("This save doesn't read back byte for byte, so it isn't written."); return false; }
                return true;
            }
            switch (sub)
            {
                case "list":
                    Console.WriteLine($"file      {file.FilePath} ({file.WrittenUtc.ToLocalTime():g}){(file.CanWrite ? "" : "  [read-only: layout not fully understood]")}");
                    foreach (var g in file.Setups.GroupBy(s => s.Car))
                    {
                        Console.WriteLine(g.Key);
                        foreach (var s in g)
                            Console.WriteLine($"  {s.Name,-24} {s.Track,-22} {s.Saved:yyyy-MM-dd}  {s.Values.Count} settings" +
                                              (s.Author != "" ? $"  by {s.Author}" : "") + (s.GameVersion != "" ? $"  (game {s.GameVersion})" : ""));
                    }
                    return 0;
                case "show":
                {
                    if (Pick() is not { } s) return 1;
                    Console.WriteLine($"{s.Car} / {s.Name}  track {s.Track}  saved {s.Saved:g}  game {s.GameVersion}");
                    Console.WriteLine($"surfaces {string.Join(",", s.Surfaces)}  weather {string.Join(",", s.Weathers)}  tags {string.Join(",", s.Tags)}");
                    // ranges need the game data; without it just the values
                    SetupLabels? labels = null;
                    if (rest.Contains("--ranges")) { using var cr = OpenContent(); labels = cr?.ReadSetupLabels(); }
                    var cr2 = labels?.Ranges.GetValueOrDefault(s.Car);
                    var surf = rest.SkipWhile(a => a != "--surface").Skip(1).FirstOrDefault();
                    if (labels != null) Console.WriteLine(cr2 == null ? "no ranges for this car" : $"ranges for {surf ?? "base"} (surfaces with their own: {string.Join(",", cr2.Surfaces.Keys)})");
                    foreach (var (k, v) in s.Values)
                    {
                        var r = cr2?.For(k, surf);
                        var lab = labels?.Values.GetValueOrDefault(k.Split('.')[^1]);
                        var range = r == null ? "" : r.Kind is SetupValueKind.Float or SetupValueKind.Integer
                            ? $"[{r.Min?.ToString() ?? "?"} .. {r.Max?.ToString() ?? "?"} step {r.Step?.ToString() ?? "?"}]" : r.Kind.ToString();
                        var outOf = r != null && double.TryParse(v, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var d)
                                    && (d < r.Min - 1e-9 || d > r.Max + 1e-9) ? "  OUT OF RANGE" : "";
                        Console.WriteLine($"  {k,-44} {v,-24} {lab?.Kind.ToString() ?? "",-8} {range}{outOf}");
                    }
                    return 0;
                }
                case "defaults":
                {
                    using var cr = OpenContent();
                    var labels = cr?.ReadSetupLabels(ModScanner.ScanAll(game)); // modded cars ship their own presets
                    if (labels == null) return 1;
                    foreach (var (car, bySurface) in labels.Defaults.Where(kv => rest.Count < 2 || kv.Key.Equals(rest[1], StringComparison.OrdinalIgnoreCase)))
                        foreach (var (surface, values) in bySurface)
                        {
                            var missing = values.Where(v => v.Value == null).Select(v => v.Key).ToList();
                            Console.WriteLine($"{car,-28} {surface,-7} {values.Count - missing.Count}/{values.Count}" +
                                              (missing.Count > 0 ? "  not in the game data: " + string.Join(", ", missing) : ""));
                            if (rest.Count >= 2) foreach (var (k, v) in values) Console.WriteLine($"    {k,-44} {v ?? "?"}");
                        }
                    return 0;
                }
                case "export":
                {
                    if (Pick() is not { } s) return 1;
                    if (rest.Count < 4) { Console.Error.WriteLine("usage: acrl setups export <car> <name> <out.acrsetup>"); return 1; }
                    File.WriteAllText(rest[3], CarSetupFile.ToShareJson(s));
                    Console.WriteLine($"exported -> {rest[3]}");
                    return 0;
                }
                case "import":
                {
                    if (rest.Count < 2) { Console.Error.WriteLine("usage: acrl setups import <file.acrsetup>..."); return 1; }
                    if (!Writable()) return 1;
                    foreach (var f in rest.Skip(1))
                    {
                        var added = file.Add(CarSetupFile.FromShareJson(File.ReadAllText(f)));
                        Console.WriteLine($"added     {added.Car} / {added.Name}");
                    }
                    file.Save();
                    Console.WriteLine($"saved     {file.FilePath}");
                    return 0;
                }
                case "delete":
                {
                    if (Pick() is not { } s) return 1;
                    if (!Writable()) return 1;
                    file.Setups.Remove(s);
                    file.Save();
                    Console.WriteLine($"deleted   {s.Car} / {s.Name}");
                    return 0;
                }
                default:
                    Console.Error.WriteLine("usage: acrl setups [list|show|export|import|delete]");
                    return 1;
            }
        }

        case "profile":
        {
            var save = PlayerSave.TryLoad(null, out var serr);
            if (save == null) { Console.Error.WriteLine(serr); return 1; }
            Console.WriteLine($"save      {save.FilePath} ({save.WrittenUtc.ToLocalTime():g})");
            Console.WriteLine($"driver    {save.Driver?.Name} ({save.Driver?.Country})");
            Console.WriteLine($"co-driver {save.CoDriver?.Name} ({save.CoDriver?.Country})");
            Console.WriteLine($"results   {save.Results.Count}: " + string.Join(", ",
                save.Results.Values.GroupBy(r => r.Medal).OrderBy(g => g.Key).Select(g => $"{g.Key} {g.Count()}")));
            Console.WriteLine($"stage times on {save.Leaderboards.Count} stages");
            if (argList.Contains("--times"))
                foreach (var (stage, runs) in save.Leaderboards)
                {
                    Console.WriteLine("  " + stage);
                    foreach (var r in runs)
                        Console.WriteLine($"     {RaceTime.Format(r.TimeMs / 1000.0)}  +{RaceTime.Format(r.PenaltyMs / 1000.0)}  {r.Car} ({r.CarClass})  {r.Weather}  {r.When:g}");
                }
            return 0;
        }

        case "video":
        {
            var ini = GameIni.Load(GameIni.UserSettingsPath);
            var video = new VideoSettings(ini);
            var sets = argList.Skip(1).Where(a => a.Contains('=')).ToList();
            if (sets.Count > 0)
            {
                if (GameProcess.IsRunning()) { Console.Error.WriteLine("Close the game first: it rewrites this file when it exits."); return 1; }
                foreach (var kv in sets)
                {
                    var (k, v) = (kv[..kv.IndexOf('=')], kv[(kv.IndexOf('=') + 1)..]);
                    bool On(string x) => x is "on" or "true" or "1";
                    switch (k)
                    {
                        case "res" when v.Split('x') is [var w, var h] && int.TryParse(w, out var wi) && int.TryParse(h, out var hi):
                            video.Width = wi; video.Height = hi; break;
                        case "mode" when int.TryParse(v, out var m) && m is >= 0 and <= 2: video.WindowMode = m; break;
                        case "vsync": video.VSync = On(v); break;
                        case "hdr": video.Hdr = On(v); break;
                        case "fps" when double.TryParse(v, System.Globalization.CultureInfo.InvariantCulture, out var f): video.FrameRateLimit = f; break;
                        default: Console.Error.WriteLine($"? {kv}"); return 1;
                    }
                }
                video.Apply(ini);
                ini.Save();
                Console.WriteLine("saved " + ini.Path);
            }
            Console.WriteLine($"resolution {video.Width}x{video.Height} · mode {video.WindowMode} ({VideoSettings.ModeNames[video.WindowMode]}) · " +
                              $"vsync {video.VSync} · fps limit {video.FrameRateLimit} · HDR {video.Hdr}");
            return 0;
        }

        case "ue4ss":
            if (!Ue4ssMods.Installed(game)) { Console.WriteLine("UE4SS not installed."); return 0; }
            foreach (var m in Ue4ssMods.List(game))
                Console.WriteLine($"{(m.Enabled ? "[on] " : "[off]")} {m.Name,-30} {(m.InModsTxt ? "" : "(not in mods.txt)")}{(m.HasEnabledTxt ? " (enabled.txt)" : "")}");
            return 0;

        case "ue4ss-set" when argList.Count >= 3 && argList[2] is "on" or "off":
            Ue4ssMods.SetEnabled(game, argList[1], argList[2] == "on");
            Console.WriteLine($"{argList[1]} -> {argList[2]}");
            return 0;

        case "launch":
            GameProcess.LaunchViaSteam();
            return 0;

        case "quick" when argList.Count >= 2 && argList[1] == "log":
            foreach (var l in QuickLaunch.ReadLog()) Console.WriteLine(l);
            if (QuickLaunch.RequestPending) Console.WriteLine("(a request is still waiting: the game hasn't read it yet)");
            return 0;

        case "quick" when argList.Count >= 3:
        {
            if (GameProcess.IsRunning()) { Console.Error.WriteLine("The game is running: close it first."); return 1; }
            var done = QuickLaunch.InstallMod(game);
            if (done != "") Console.WriteLine(done);
            QuickLaunch.WriteRequest(argList[1], argList[2], skipSplash: !argList.Contains("--keep-splash"),
                quitOnExit: !argList.Contains("--stay"));
            Console.WriteLine($"request written: car {argList[1]}, stage {argList[2]} ({QuickLaunch.RequestPath})");
            if (!argList.Contains("--no-start")) { GameProcess.LaunchViaSteam(); Console.WriteLine("starting the game through Steam"); }
            return 0;
        }
    }
}
catch (ModOperationException ex) { Console.Error.WriteLine(ex.Message); return 1; }

Console.Error.WriteLine(Usage);
return 2;

static string Size(long b) => b switch
{
    >= 1L << 30 => $"{b / (double)(1L << 30):0.00} GB",
    >= 1L << 20 => $"{b / (double)(1L << 20):0.0} MB",
    >= 1L << 10 => $"{b / 1024.0:0} KB",
    _ => $"{b} B",
};

ContentReader? OpenContent()
{
    var s = LauncherSettings.Load();
    var usmap = ContentReader.ResolveUsmap(s.Usmap, game.BuildId);
    var oodle = s.OodleDll;
    if (usmap != null && oodle != null && File.Exists(oodle))
    {
        var r = new ContentReader(game, usmap, oodle, ContentPaths.ImageCache);
        if (r.CheckStock().ok) return r;
        r.Dispose();
    }
    var found = ToolsLocator.Discover(game, s, m => Console.Error.WriteLine(m), ignoreSettings: usmap != null);
    if (!found.Ok) { Console.Error.WriteLine("Mappings / Oodle not found (acrl config auto, or acrl mappings make)."); return null; }
    return new ContentReader(game, found.Usmap!, found.Oodle!, ContentPaths.ImageCache);
}
