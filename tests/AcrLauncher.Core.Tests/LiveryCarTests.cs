using System.IO.Compression;
using AcrLauncher.Content;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class LiveryCarTests
{
    static readonly string[] Cars =
    [
        "AlfaRomeoGTA1300", "AlpineA110", "AudiQuattroGr4", "AudiQuattroS1E2", "BMWM3E30Evo", "CitroenXsaraWRC", "Fiat124Abarth", "Fiat131Abarth",
        "FordFocusWRC01", "Hyundaii20NRally2", "JJSEvo8FullBuild", "LanciaDeltaIntegraleEvo", "LanciaDeltaS4", "LanciaDeltaS4Evo2", "LanciaFulviaHF",
        "LanciaRally037Evo2", "LanciaStratosHF", "MiniCooperS1275", "Peugeot206", "Peugeot208Rally4", "Peugeot306IIMaxiKitCar", "SkodaFabiaRSRally2",
        "SubaruImprezaS3", "SubaruImprezaWRC98", "ToyotaCelicaST205ACv2", "ToyotaYarisRally2", "VWPoloGTIR5",
    ];
    static string? Title(string c) => c switch
    {
        "JJSEvo8FullBuild" => "Mitsubishi Lancer Evo VIII", "VWPoloGTIR5" => "Volkswagen Polo GTI R5", "LanciaDeltaS4" => "Lancia Delta S4 Group B",
        "AlfaRomeoGTA1300" => "Alfa Romeo Giulia GTA 1300 Junior", _ => null,
    };

    [Theory]
    [InlineData("Raul Hernandez Skoda Fabia 2024", "SkodaFabiaRSRally2")]
    [InlineData("skodafabia_camilli", "SkodaFabiaRSRally2")]
    [InlineData("Škoda Fabia RS", "SkodaFabiaRSRally2")]
    [InlineData("i20n-margaillan-touquet-2026 hyundai", "Hyundaii20NRally2")]
    [InlineData("xsara-sordo-monte-carlo-2006-2026-11-18", "CitroenXsaraWRC")]
    [InlineData("Stratos Alitalia", "LanciaStratosHF")]
    [InlineData("Peugeot 206 Gronholm", "Peugeot206")]
    [InlineData("Peugeot_306_Maxi", "Peugeot306IIMaxiKitCar")]
    [InlineData("Alpine A110 Andruet 1973", "AlpineA110")]
    [InlineData("Fiat 131 Alitalia", "Fiat131Abarth")]
    [InlineData("Lancia 037 Martini", "LanciaRally037Evo2")]
    [InlineData("Delta Integrale Martini", "LanciaDeltaIntegraleEvo")]
    [InlineData("Lancer Marlboro", "JJSEvo8FullBuild")]
    [InlineData("Audi S1 Pikes Peak", "AudiQuattroS1E2")]
    [InlineData("Ford Focus McRae", "FordFocusWRC01")]
    public void A_car_named_in_the_livery_is_sure(string name, string car)
    {
        var f = LiveryCars.Find([name], Cars, Title);
        Assert.Equal(car, f.Car);
        Assert.True(f.Sure);
    }

    [Theory]
    [InlineData("Kevin Van Deijne Skoda", "SkodaFabiaRSRally2")] // the brand alone
    [InlineData("delta-s4-evo2-martini", "LanciaDeltaS4Evo2")]
    [InlineData("Martini Delta S4 Evo 2 with plates", "LanciaDeltaS4Evo2")]
    [InlineData("Yaris Rally1 Rovanpera", "ToyotaYarisRally2")]  // another class
    [InlineData("Polo WRC Ogier", "VWPoloGTIR5")]
    public void A_car_hinted_at_is_a_guess(string name, string car)
    {
        var f = LiveryCars.Find([name], Cars, Title);
        Assert.Equal(car, f.Car);
        Assert.False(f.Sure);
    }

    [Fact]
    public void Several_cars_that_fit_are_offered_and_the_next_name_settles_them()
    {
        var f = LiveryCars.Find(["Subaru Impreza 555"], Cars, Title);
        Assert.Null(f.Car);
        Assert.Equal(["SubaruImprezaS3", "SubaruImprezaWRC98"], f.Fit);
        Assert.Equal(["LanciaDeltaS4", "LanciaDeltaS4Evo2"], LiveryCars.Find(["Lancia Delta S4 Esso"], Cars, Title).Fit);

        var g = LiveryCars.Find(["Lancia Martini", "Stratos pack"], Cars, Title);
        Assert.Equal("LanciaStratosHF", g.Car);
        Assert.True(LiveryCars.Find(["Blue", "Celica pack"], Cars, Title) is { Car: "ToyotaCelicaST205ACv2", Sure: true });
    }

    [Theory]
    [InlineData("Pepe Lopez 2026")]
    [InlineData("Livery_v2")]
    [InlineData("Martini Evo 2")]
    [InlineData("Rally Monte Carlo WRC 1998")]
    [InlineData("Red Bull")]
    public void A_name_without_a_car_says_nothing(string name) => Assert.Null(LiveryCars.Find([name], Cars, Title).Car);

    [Theory]
    [InlineData("LanciaDeltaS4GroupB", "LanciaDeltaS4")]
    [InlineData("LanciaDeltaS4Evo2", "LanciaDeltaS4Evo2")]
    [InlineData("HyundaiI20NRally2", "Hyundaii20NRally2")]
    [InlineData("Peugeot306IIMaxi", "Peugeot306IIMaxiKitCar")]
    [InlineData("ToyotaCorolla", null)]
    public void A_template_finds_its_car(string template, string? car) => Assert.Equal(car, LiveryCars.OfTemplate(template, Cars));

    [Fact]
    public void A_plan_takes_the_car_from_the_archive_the_folders_or_what_it_was_dropped_from()
    {
        using var f = new FakeGame();
        string Zip(string name, params string[] entries)
        {
            var path = Path.Combine(f.Root, name);
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var e in entries) using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write(e);
            return path;
        }
        InstallItem One(string source) => Assert.Single(ModInstaller.Plan(source, f.Game, [], Cars, Title).Items);

        Assert.True(One(Zip("Stratos Alitalia.zip", "body_livery_albedo.dds", "icon.png")) is { Car: "LanciaStratosHF", CarGuessed: false });
        Assert.True(One(Zip("pack.zip", "Skoda one/icon.png")) is { Car: "SkodaFabiaRSRally2", CarGuessed: true, CarsThatFit: ["SkodaFabiaRSRally2"] });
        Assert.True(One(Zip("Peugeot.zip", "Red/icon.png")) is { Car: null, CarGuessed: false, CarsThatFit.Count: 3 });
        Assert.True(One(Zip("LanciaDeltaS4.zip", "Esso/icon.png")) is { Car: "LanciaDeltaS4", CarGuessed: false });
        // out of the game's own folder, "Focus" in its name or not
        var dir = Path.Combine(f.Root, "Liveries", "Peugeot206", "Like the Focus");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "icon.png"), "x");
        Assert.True(One(dir) is { Car: "Peugeot206", CarGuessed: false, Name: "Like the Focus" });
        Assert.Equal("Peugeot206", One(Path.Combine(dir, "icon.png")).Car);
    }

    // --- the picture ---

    /// <summary>Panels drawn as outlines (a made-up template), and the .dds of a livery painted on them.</summary>
    static (byte[] Rgba, byte[] Dds) Draw(int seed)
    {
        const int S = 2048;
        var r = new Random(seed);
        var (wire, paint) = (new byte[S * S * 4], new byte[S * S * 4]);
        for (int i = 3; i < wire.Length; i += 4) { wire[i] = 255; paint[i] = 255; paint[i - 1] = 30; }
        for (int row = 0; row < 7; row++)
            for (int x = r.Next(20, 120); x < S - 300;)
            {
                int w = r.Next(90, 280), h = r.Next(120, 250), y = 20 + row * 285;
                var c = (byte)r.Next(120, 255);
                for (int yy = y - 14; yy < y + h + 14; yy++)
                    for (int xx = x - 14; xx < x + w + 14; xx++)
                    {
                        int at = (yy * S + xx) * 4;
                        (paint[at], paint[at + 1]) = (c, (byte)(255 - c));
                        if (yy < y || xx < x || yy >= y + h || xx >= x + w) continue;
                        if (yy - y < 3 || xx - x < 3 || y + h - yy <= 3 || x + w - xx <= 3) wire[at] = wire[at + 1] = wire[at + 2] = 200;
                    }
                x += w + r.Next(50, 120);
            }
        var dds = new byte[128 + paint.Length];
        void I(int at, uint v) => System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(dds.AsSpan(at), v);
        I(0, 0x20534444); I(4, 124); I(12, S); I(16, S); I(28, 1); I(76, 32); I(80, 0x41); I(88, 32); I(92, 0xFF); I(96, 0xFF00); I(100, 0xFF0000); I(104, 0xFF000000);
        paint.CopyTo(dds, 128);
        return (wire, dds);
    }

    [Fact]
    public void A_livery_is_matched_to_the_template_it_was_painted_on()
    {
        using var f = new FakeGame();
        var dir = LiveryMatch.TemplatesDir(f.Game);
        string[] cars = ["CarA", "CarB", "CarC"];
        var dds = new List<byte[]>();
        for (int i = 0; i < cars.Length; i++)
        {
            var (wire, d) = Draw(i + 1);
            Png.Write(Path.Combine(dir, cars[i], cars[i] + "_Body.png"), wire, 2048, 2048);
            dds.Add(d);
        }
        var zip = Path.Combine(f.Root, "pack.zip");
        using (var z = ZipFile.Open(zip, ZipArchiveMode.Create))
            for (int i = 0; i < cars.Length; i++)
                using (var s = z.CreateEntry($"No {i}/body_livery_albedo.dds").Open()) s.Write(dds[i]);
        var plan = ModInstaller.Plan(zip, f.Game, [], cars);
        Assert.All(plan.Items, i => Assert.Null(i.Car));
        LiveryMatch.Guess(plan, f.Game, cars);
        Assert.Equal(cars, plan.Items.OrderBy(i => i.Name).Select(i => i.Car));
        Assert.All(plan.Items, i => Assert.True(i.CarGuessed));

        // painted for none of them, or no picture at all: still to be picked
        Assert.Null(LiveryMatch.Match(Draw(9).Dds, LiveryMatch.Layouts(dir)));
        Assert.Null(LiveryMatch.Match([1, 2, 3], LiveryMatch.Layouts(dir)));
    }

    /// <summary>The real thing: ACRL_LIVERIES = folders (";" between) with &lt;car&gt;\&lt;livery&gt;\body_livery_albedo.dds; does nothing without it.</summary>
    [Fact]
    public void Real_liveries_are_matched_or_left_unsure()
    {
        if (Environment.GetEnvironmentVariable("ACRL_LIVERIES") is not { Length: > 0 } roots || Environment.GetEnvironmentVariable("ACRL_GAME") is not { Length: > 0 } game) return;
        var clock = System.Diagnostics.Stopwatch.StartNew();
        var layouts = LiveryMatch.Layouts(Path.Combine(game, "acr", "Content", "LiveryTemplates"));
        var lines = new List<string> { $"{layouts.Count} templates in {clock.ElapsedMilliseconds} ms" };
        var wrong = 0;
        foreach (var file in roots.Split(';').SelectMany(r => Directory.EnumerateFiles(r, "body_livery_albedo.dds", SearchOption.AllDirectories)))
        {
            clock.Restart();
            var s = LiveryMatch.Scores(File.ReadAllBytes(file), layouts);
            var folder = Path.GetFileName(Path.GetDirectoryName(Path.GetDirectoryName(file)))!;
            var car = s.Count == 0 ? null : LiveryCars.OfTemplate(s[0].Name, Cars);
            var gap = s.Count < 2 ? 0 : s[0].Score - s[1].Score;
            var sure = gap >= LiveryMatch.Gap;
            if (sure && car != folder) wrong++;
            lines.Add($"{(sure ? car == folder ? "right " : "WRONG " : car == folder ? "unsure (right first)" : "unsure")}  {folder} / {Path.GetFileName(Path.GetDirectoryName(file))}: {car} gap {gap:0.000} top {(s.Count > 0 ? s[0].Score : 0):0.000}  {clock.ElapsedMilliseconds} ms");
        }
        if (Environment.GetEnvironmentVariable("ACRL_LIVERIES_OUT") is { Length: > 0 } o) File.WriteAllLines(o, lines);
        Assert.Equal(0, wrong);
    }
}
