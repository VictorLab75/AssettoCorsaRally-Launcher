using AcrLauncher.Content;
using AcrLauncher.Core;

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
  acrl ue4ss                     UE4SS mods and their mods.txt state
  acrl ue4ss-set <name> on|off   switch a UE4SS mod
  acrl launch                    start the game through Steam

options: --game <install folder>  (default: ACR_GAME_DIR, then Steam libraries)
""";

var argList = args.ToList();
string? gameArg = null;
var gi = argList.IndexOf("--game");
if (gi >= 0 && gi + 1 < argList.Count) { gameArg = argList[gi + 1]; argList.RemoveRange(gi, 2); }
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
            var tops = ModTree.Build(ModScanner.ScanAll(game)).Select(n => (n, cat: ModCategories.Of(n, overrides))).ToList();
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
                    Console.WriteLine($"   {c.Row,-34} {c.Name,-28} {c.Manufacturer,-14} {c.Class,-8} {c.Year}  images: {string.Join(",", c.Images.Select(i => i.Kind))}");
            }
            foreach (var g in cat.Stages.GroupBy(c => c.Source.ToString()))
            {
                Console.WriteLine($"\n== Stages from {g.Key}{(g.First().Source.Enabled ? "" : " (disabled)")}: {g.Count()}");
                foreach (var st in g)
                    Console.WriteLine($"   {st.Row,-40} {st.TrackName} – {st.StageName}  {st.LengthKm} km {st.Surface}  images: {string.Join(",", st.Images.Select(i => i.Kind))}");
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
