using System.Diagnostics;
using AcrLauncher.Core;

namespace AcrLauncher.CarStudio;

/// <summary>
/// Runs the packaged Car Studio runtime (carstudio_rt.exe) on a car read from the player's own paks (<see cref="CarExport"/>;
/// nothing of the game ships with the studio): the pictures of the car cards.
/// </summary>
public sealed class StudioRunner
{
    /// <param name="Usmap">this game build's mappings</param>
    /// <param name="Oodle">the player's Oodle runtime</param>
    public sealed record Source(string PaksDir, string Usmap, string Oodle);

    /// <summary>The player's other mods, for a car whose files aren't all in the mod that lists it: those that are on
    /// first, in the game's order, each with the launcher's fix for it.</summary>
    public static IReadOnlyList<IReadOnlyList<string>> Others(IReadOnlyList<PakMod> all, IEnumerable<PakMod?> used)
    {
        var state = ModFixes.LoadState();
        var known = used.OfType<PakMod>().Select(m => m.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return all.Where(m => m.Set.IsIoStore && m.Set.IsComplete && !known.Contains(m.Id) && !ModFixes.IsFix(m) && !TableMods.IsOwn(m)
                              && !PacenoteEdits.IsOwn(m))
            .OrderByDescending(m => m.Enabled).ThenByDescending(m => TableMods.PakOrder(m.Name)).ThenByDescending(m => m.Name, StringComparer.OrdinalIgnoreCase)
            .Select(m => (IReadOnlyList<string>)new[] { m, FixOf(all, m, state) }.OfType<PakMod>()
                .Select(x => x.Files.First(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase))).ToList()).ToList();
    }

    /// <summary>The launcher's fix of a mod, when there is one and it is on.</summary>
    public static PakMod? FixOf(IReadOnlyList<PakMod> all, PakMod mod) => FixOf(all, mod, ModFixes.LoadState());

    /// <summary>By the name on record (two mods can share a cleaned-up name: the second's fix is numbered); the usual
    /// name for a mod that isn't on record.</summary>
    static PakMod? FixOf(IReadOnlyList<PakMod> all, PakMod mod, ModFixes.State? state)
    {
        var name = state != null && ModFixes.Find(state, mod, all) is { } e ? e.Fix : ModFixes.StemFor(mod);
        return name == null ? null : all.FirstOrDefault(m => ModFixes.IsFix(m) && m.Enabled && m.Set.IsIoStore && m.Set.IsComplete && m.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    int _running;
    public bool Running => Volatile.Read(ref _running) == 1;

    /// <summary>A Car Studio folder picked by hand.</summary>
    public static string? PickedFolder { get; set; }

    /// <summary>The Car Studio that came with the launcher ("CarStudio" next to it), or null.</summary>
    public static string? Bundled => Path.Combine(AppContext.BaseDirectory, "CarStudio") is var d && CarStudioPackage.IsStudio(d) ? d : null;

    /// <summary>The Car Studio to run: the launcher's own, the ACRL_CARSTUDIO variable, the downloaded one
    /// (<see cref="CarStudioPackage"/>), or a folder picked before; null when there is none.</summary>
    public static string? Find() => Bundled
        ?? new[] { Environment.GetEnvironmentVariable("ACRL_CARSTUDIO"), CarStudioPackage.InstalledId() == CarStudioPackage.Current.Id ? CarStudioPackage.DefaultDir : null, PickedFolder }
            .FirstOrDefault(CarStudioPackage.IsStudio);

    /// <summary>A car card's 3/4 picture, in a livery of the car's own list or of the player's (a folder), or in its standard
    /// one (neither). Returns the picture, in a work folder the next one clears.</summary>
    public async Task<string> PictureAsync(Source source, string carId, IReadOnlyList<PakMod?> mods, IReadOnlyList<PakMod> all, string? liveryRow, string? userLivery,
        bool nightPods, string store, Action<double> progress, CancellationToken ct)
    {
        var studio = Find() ?? throw new InvalidOperationException(L.T("Car Studio isn't installed."));
        var work = Path.Combine(store, "studio", string.Join("_", carId.Split(FileNames.Invalid)) + "-picture");
        var last = Stopwatch.StartNew();
        var renders = await Task.Run(() => RenderAsync(source, carId, mods, studio, work,
            o => o with { Views = ["34"], Others = Others(all, mods), LiveryRow = liveryRow, UserLivery = userLivery, NightPods = nightPods },
            (_, f) => { if (last.ElapsedMilliseconds > 150) { last.Restart(); progress(f); } }, ct), ct);
        try
        {
            var png = Path.Combine(renders, "34", carId + ".png");
            if (!File.Exists(png)) throw new InvalidOperationException("Car Studio finished without a picture.");
            var made = Path.Combine(work, "picture.png");
            File.Copy(png, made, true);
            return made;
        }
        finally { DropExport(work); }
    }

    /// <summary>The car's exported files, gone once rendered or given up. What can't be deleted now goes at the car's
    /// next render.</summary>
    internal static void DropExport(string work)
    {
        try { DeleteDir(Path.Combine(work, "export")); } catch { }
    }

    internal static void DeleteDir(string d)
    {
        if (Directory.Exists(d)) Directory.Delete(d, true);
    }

    /// <summary>Exports the car and runs Car Studio on it in <paramref name="work"/> (cleared first); the renders' folder.
    /// One at a time.</summary>
    public async Task<string> RenderAsync(Source source, string carId, IEnumerable<PakMod?> mods, string studio, string work,
        Func<CarExport.Options, CarExport.Options> with, Action<string, double> say, CancellationToken ct)
    {
        if (Interlocked.Exchange(ref _running, 1) == 1) throw new InvalidOperationException(L.T("A render is already running."));
        try { return await Render(source, carId, mods, studio, work, with, say, ct); }
        finally { Volatile.Write(ref _running, 0); }
    }

    static async Task<string> Render(Source source, string carId, IEnumerable<PakMod?> mods, string studio, string work,
        Func<CarExport.Options, CarExport.Options> with, Action<string, double> say, CancellationToken ct)
    {
        var passes = 0;
        var frac = 0.0;
        void Say(string s, double f) { frac = Math.Clamp(f, 0, 1); say(s, frac); }
        DeleteDir(work);
        Directory.CreateDirectory(work);
        // the car's own containers (its launcher fix after it); the stock paks are mounted by the exporter
        var files = new List<string>();
        foreach (var m in mods.OfType<PakMod>())
        {
            var tocs = m.Files.Where(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)).ToList();
            files.AddRange(tocs);
            files.AddRange(m.Files.Where(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase)
                                              && !tocs.Any(t => Path.ChangeExtension(t, ".pak").Equals(f, StringComparison.OrdinalIgnoreCase))));
        }
        // progress: reading the car 0-20 %, starting the studio 20-25 %, the passes 25-97 %, the pictures to 100 %
        var job = Path.Combine(work, "export", "job.json");
        // a studio that can wait for its job starts up while the car is read (about 5 s saved)
        var waits = File.ReadAllText(Path.Combine(studio, "studio_data.json")).Contains("\"waits\": true");
        using var p = new Process();
        try
        {
            if (waits) StartStudio();
            await Export();
            if (!waits) StartStudio();
            Say("Starting Car Studio…", 0.2);
            await p.WaitForExitAsync(ct);
        }
        catch
        {
            // a killed studio holds its files a moment longer
            try { p.Kill(true); p.WaitForExit(5000); } catch { }
            DropExport(work);
            throw;
        }

        async Task Export()
        {
            Say("Reading the car from its pak…", 0.02);
            var exportLines = 0;
            await Task.Run(() => new CarExport(with(new CarExport.Options(source.PaksDir, files, source.Usmap, source.Oodle, carId,
                Path.Combine(work, "export"), Path.Combine(studio, "studio_data.json"))),
                m => Say(m, 0.02 + 0.18 * (1 - 1.0 / (1 + Interlocked.Increment(ref exportLines) / 40.0)))).RunAsync(ct), ct);
            ct.ThrowIfCancellationRequested();
        }

        void StartStudio()
        {
            // the game exe itself, not the carstudio_rt.exe stub: a Shipping stub doesn't pass stdout on (the progress lines)
            var exe = new[] { @"carstudio_rt\Binaries\Win64\carstudio_rt-Win64-Shipping.exe", @"carstudio_rt\Binaries\Win64\carstudio_rt.exe", "carstudio_rt.exe" }
                .Select(e => Path.Combine(studio, e)).First(File.Exists);
            var psi = new ProcessStartInfo(exe)
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true,
                WorkingDirectory = studio,
            };
            foreach (var a in new[] { "/Game/CarStudio/Levels/L_Studio", "-CSJob=" + job.Replace('\\', '/'), "-RenderOffscreen", "-windowed",
                                      "-resx=1280", "-resy=720", "-unattended", "-log", "-abslog=" + Path.Combine(work, "studio.log") })
                psi.ArgumentList.Add(a);
            if (waits) psi.ArgumentList.Add("-CSWait=" + Environment.ProcessId);
            p.OutputDataReceived += (_, e) =>
            {
                var i = e.Data?.IndexOf("CSRT ", StringComparison.Ordinal) ?? -1;
                if (i < 0) return;
                var msg = e.Data![(i + 5)..];
                var f = frac;
                // "render 3/7 Car (variant '_NoGlass')": that pass starts; "render 3 done": it is over; "post wrote": a picture
                var m = System.Text.RegularExpressions.Regex.Match(msg, @"^render (\d+)/(\d+)");
                var d = System.Text.RegularExpressions.Regex.Match(msg, @"^render (\d+) done");
                if (m.Success) { passes = int.Parse(m.Groups[2].Value); f = 0.25 + 0.72 * (int.Parse(m.Groups[1].Value) - 1) / passes; }
                else if (d.Success && passes > 0) f = 0.25 + 0.72 * int.Parse(d.Groups[1].Value) / passes;
                else if (msg.StartsWith("post wrote", StringComparison.Ordinal)) f = Math.Min(0.995, f + 0.007);
                Say("Car Studio: " + msg, f);
            };
            p.ErrorDataReceived += (_, _) => { };
            p.StartInfo = psi;
            if (!p.Start()) throw new InvalidOperationException("Car Studio did not start.");
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
        }

        var renders = Path.Combine(work, "export", "renders");
        var done = Path.Combine(renders, "csrt_done.txt");
        var report = Path.Combine(renders, "csrt_report.txt");
        if (!File.Exists(done) || File.ReadAllText(done).Trim() != "ok")
        {
            var tail = File.Exists(report) ? string.Join(" / ", File.ReadAllLines(report).TakeLast(3).Select(l => l.Trim())) : "no report (see " + Path.Combine(work, "studio.log") + ")";
            DropExport(work);
            throw new InvalidOperationException("Car Studio failed: " + tail);
        }
        return renders;
    }
}
