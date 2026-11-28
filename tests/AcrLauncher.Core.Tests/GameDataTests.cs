using System.Text;
using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

public class PlayerSaveTests
{
    static void FStr(List<byte> b, string s)
    {
        var bytes = Encoding.UTF8.GetBytes(s);
        b.AddRange(BitConverter.GetBytes(bytes.Length + 1));
        b.AddRange(bytes);
        b.Add(0);
    }

    /// <summary>One result laid out like the game writes it.</summary>
    static void Result(List<byte> b, string id, byte medal, bool time, byte[] value, DateTime when)
    {
        FStr(b, id);
        b.Add(medal);
        FStr(b, "/Script/acr");
        FStr(b, time ? "RaceEventChallengeResultDataTime" : "RaceEventChallengeResultDataPosition");
        b.AddRange([0, 0, 0, 0, 0, 0x32, 0, 0, 0]);
        FStr(b, "Value");
        FStr(b, time ? "FloatProperty" : "IntProperty");
        b.AddRange([0, 0, 0, 0, 0, 4, 0, 0, 0, 0]);
        b.AddRange(value);
        FStr(b, "None");
        b.AddRange(BitConverter.GetBytes(when.Ticks));
    }

    static void Crew(List<byte> b, string guid, string name, string? country)
    {
        FStr(b, guid);
        FStr(b, name);
        if (country != null) FStr(b, country); else b.AddRange([0, 0, 0, 0, 0, 1, 0, 0, 0, 0]);
    }

    [Fact]
    public void Reads_results_medals_and_crew()
    {
        var b = new List<byte>("GVAS"u8.ToArray());
        b.AddRange(new byte[40]);
        var when = new DateTime(2026, 11, 17, 16, 0, 0);
        Result(b, "MiniCooperS_Tarmac_Test1", 2, true, BitConverter.GetBytes(410.807f), when);
        Result(b, "Saverne_Full_R_SS", 1, false, BitConverter.GetBytes(1), when);
        b.AddRange(new byte[12]);
        Crew(b, "9FD84A464E581467C5EEC0ABC303B46A", "Ada", null);
        Crew(b, "B00AFAC14526AFAAD3797F9DF7A899A3", "Driver", "France");
        Crew(b, "B46F13334EE1C47FF60245AD4FAEC3DD", "Bea", null);
        Crew(b, "29E63D37493570C3A64BB0AA7D2D0E5D", "Notes", "Wales");

        var s = PlayerSave.Parse(b.ToArray());
        Assert.Equal(2, s.Results.Count);
        var t = s.Results["MiniCooperS_Tarmac_Test1"];
        Assert.Equal(Medal.Silver, t.Medal);
        Assert.Equal(410.807, t.Seconds);
        Assert.Equal(when, t.When);
        var p = s.Results["Saverne_Full_R_SS"];
        Assert.Equal(Medal.Gold, p.Medal);
        Assert.Equal(1, p.Position);
        Assert.Null(p.Seconds);
        Assert.Equal("Ada Driver", s.Driver?.Name);
        Assert.Equal("France", s.Driver?.Country);
        Assert.Equal("Bea Notes", s.CoDriver?.Name);
        Assert.Equal("Wales", s.CoDriver?.Country);
    }

    static void Run(List<byte> b, string car, string cls, int ms, int pen, int[] sectors, DateTime when)
    {
        FStr(b, car); FStr(b, cls); FStr(b, "EWeatherType::WT_CLEAR");
        b.AddRange(BitConverter.GetBytes(ms)); b.AddRange(BitConverter.GetBytes(pen));
        b.AddRange(BitConverter.GetBytes(sectors.Length));
        foreach (var s in sectors) b.AddRange(BitConverter.GetBytes(s));
        b.AddRange(BitConverter.GetBytes(when.Ticks));
    }

    [Fact]
    public void Reads_the_personal_leaderboards_best_first()
    {
        var b = new List<byte>("GVAS"u8.ToArray());
        b.AddRange(new byte[40]);
        b.AddRange([0x03, 0, 0, 0, 0x02, 0x17, 0, 0]); // whatever comes before the map
        var when = new DateTime(2026, 11, 12, 17, 9, 0);
        b.AddRange(BitConverter.GetBytes(2));
        FStr(b, "WelesS3HafrenNorthFullForward");
        b.AddRange(BitConverter.GetBytes(2));
        Run(b, "ToyotaGRYarisRally2LF", "Rally2", 491842, 14000, [0, 120000, 130000], when);
        Run(b, "SkodaFabiaRSRally2", "Rally2", 435941, 3874, [0, 110000, 120000], when);
        FStr(b, "AlsaceS4SaverneShort1Reverse");
        b.AddRange(BitConverter.GetBytes(1));
        Run(b, "AlfaRomeoGTA1300", "H3", 175114, 0, [0, 82574], when);
        b.AddRange(new byte[16]);

        var s = PlayerSave.Parse(b.ToArray());
        Assert.Equal(2, s.Leaderboards.Count);
        var hn = s.Leaderboards["WelesS3HafrenNorthFullForward"];
        Assert.Equal(["SkodaFabiaRSRally2", "ToyotaGRYarisRally2LF"], hn.Select(r => r.Car));
        Assert.Equal(3874, hn[0].PenaltyMs);
        Assert.Equal(when, hn[0].When);
        Assert.Equal([0, 82574], s.Leaderboards["AlsaceS4SaverneShort1Reverse"][0].SectorsMs);
    }

    [Fact]
    public void Refuses_a_file_that_is_not_a_save() =>
        Assert.Throws<InvalidDataException>(() => PlayerSave.Parse("nope"u8.ToArray()));

    [Fact]
    public void Formats_race_times_like_the_game() =>
        Assert.Equal("06:33.000", RaceTime.Format(393));
}

public class GameIniTests
{
    const string Sample = """
        ;METADATA=(Diff=true, UseCommands=true)
        [Internationalization]
        Culture=en-US

        [/Script/dmengine.DMGameUserSettings]
        bUseVSync=False
        ResolutionSizeX=1920
        ResolutionSizeY=1080
        FullscreenMode=1
        FrameRateLimit=60.000000

        [Other]
        Keep=1
        """;

    [Fact]
    public void Edits_keys_and_keeps_everything_else()
    {
        var ini = GameIni.Parse(Sample);
        var v = new VideoSettings(ini);
        Assert.Equal((1920, 1080, 1, false, 60.0), (v.Width, v.Height, v.WindowMode, v.VSync, v.FrameRateLimit));

        v.Width = 2560; v.Height = 1440; v.WindowMode = 0; v.VSync = true; v.FrameRateLimit = 0; v.Hdr = true;
        v.Apply(ini);
        var text = ini.ToString();
        Assert.Contains(";METADATA=(Diff=true, UseCommands=true)", text);
        Assert.Contains("Culture=en-US", text);
        Assert.Contains("[Other]", text);
        Assert.Contains("Keep=1", text);

        var back = new VideoSettings(GameIni.Parse(text));
        Assert.Equal((2560, 1440, 0, true, true, 0.0), (back.Width, back.Height, back.WindowMode, back.VSync, back.Hdr, back.FrameRateLimit));
        // a new key lands in its own section, not after [Other]
        Assert.True(text.IndexOf("bUseHDRDisplayOutput", StringComparison.Ordinal) < text.IndexOf("[Other]", StringComparison.Ordinal));
        Assert.Equal("1", GameIni.Parse(text).Get("Other", "Keep"));
    }

    [Fact]
    public void Creates_a_missing_section()
    {
        var ini = GameIni.Parse("[A]\nx=1");
        ini.Set("B", "y", "2");
        Assert.Equal("2", GameIni.Parse(ini.ToString()).Get("B", "y"));
        Assert.Equal("1", ini.Get("A", "x"));
    }
}

public class ChallengeTests
{
    static Challenge Make(Dictionary<Medal, double>? secs = null, Dictionary<Medal, int>? pos = null) =>
        new("X", "G", 0, "X", "", "", "TimeAttack", "Time Attack", "T", "C", "WT_CLEAR", 32400,
            secs ?? [], pos ?? [], []);

    [Fact]
    public void Medal_from_times_and_positions()
    {
        var ta = Make(new() { [Medal.Gold] = 393, [Medal.Silver] = 453, [Medal.Bronze] = 510 });
        Assert.Equal(Medal.Gold, ta.MedalFor(393, null));
        Assert.Equal(Medal.Silver, ta.MedalFor(410.807, null));
        Assert.Equal(Medal.None, ta.MedalFor(600, null));
        var ss = Make(pos: new() { [Medal.Gold] = 1, [Medal.Silver] = 5, [Medal.Bronze] = 15 });
        Assert.Equal(Medal.Silver, ss.MedalFor(null, 3));
        Assert.Equal(Medal.Bronze, ss.MedalFor(null, 15));
    }
}

public class CarSetupTests
{
    static void FStr(List<byte> b, string s)
    {
        if (s.Length == 0) { b.AddRange(BitConverter.GetBytes(0)); return; }
        b.AddRange(BitConverter.GetBytes(s.Length + 1));
        b.AddRange(Encoding.ASCII.GetBytes(s));
        b.Add(0);
    }

    static void Setup(List<byte> b, string car, string name, string author, params (string k, string v)[] values)
    {
        b.AddRange(BitConverter.GetBytes(2)); b.Add(0xFF); b.AddRange(BitConverter.GetBytes(1));
        FStr(b, name); FStr(b, author); b.AddRange(BitConverter.GetBytes(new DateTime(2026, 9, 24, 17, 40, 0).Ticks));
        FStr(b, "0.6.0.100866"); FStr(b, car); FStr(b, "Saverne");
        b.AddRange(BitConverter.GetBytes(1)); FStr(b, "Tarmac");
        b.AddRange(BitConverter.GetBytes(0));
        b.AddRange(BitConverter.GetBytes(1)); FStr(b, "SingleStage_Tag");
        b.AddRange(BitConverter.GetBytes(values.Length));
        foreach (var (k, v) in values) { FStr(b, k); FStr(b, v); }
    }

    /// <summary>A save laid out like the game's: header, "CarSetupsSaveGameData", size, version, cars.</summary>
    static byte[] Sample()
    {
        var b = new List<byte>("GVAS"u8.ToArray());
        b.AddRange(new byte[30]);
        FStr(b, "/Script/dmengine.SaveGameSlot");
        b.AddRange(new byte[12]);
        FStr(b, "CarSetupsSaveGameData");
        var body = new List<byte>();
        body.AddRange(BitConverter.GetBytes(1)); // version
        body.AddRange(BitConverter.GetBytes(2)); // cars
        FStr(body, "SkodaFabiaRSRally2"); body.AddRange(BitConverter.GetBytes(1));
        Setup(body, "SkodaFabiaRSRally2", "Fabia 01", "", ("Wheels.FrontLeft.Camber", "-3.300000"), ("Brakes.FrontLeft.Disc", "(Discs:X_300mm)"));
        FStr(body, "Peugeot306IIMaxiKitCar"); body.AddRange(BitConverter.GetBytes(1));
        Setup(body, "Peugeot306IIMaxiKitCar", "306 Alsace", "ViKtor", ("Axles.Front.ARBStiffness", "4150.000000"));
        b.AddRange(BitConverter.GetBytes(body.Count));
        b.AddRange(body);
        return b.ToArray();
    }

    [Fact]
    public void Reads_the_save_and_writes_it_back_byte_for_byte()
    {
        var d = Sample();
        var f = CarSetupFile.Parse(d);
        Assert.True(f.CanWrite);
        Assert.Equal(2, f.Setups.Count);
        var fabia = f.Find("SkodaFabiaRSRally2", "fabia 01")!;
        Assert.Equal("-3.300000", fabia.Get("Wheels.FrontLeft.Camber"));
        Assert.Equal(["Tarmac"], fabia.Surfaces);
        Assert.Equal(new DateTime(2026, 9, 24, 17, 40, 0), fabia.Saved);
        Assert.Equal("ViKtor", f.Find("Peugeot306IIMaxiKitCar", "306 Alsace")!.Author);
        Assert.Equal(d, f.ToBytes());
    }

    [Fact]
    public void Adds_under_a_free_name_next_to_the_cars_other_setups()
    {
        var f = CarSetupFile.Parse(Sample());
        var copy = f.Add(f.Find("SkodaFabiaRSRally2", "Fabia 01")!);
        Assert.Equal("Fabia 01 (2)", copy.Name);
        Assert.Equal(1, f.Setups.IndexOf(copy));
        var again = CarSetupFile.Parse(f.ToBytes());
        Assert.Equal(["Fabia 01", "Fabia 01 (2)"], again.ForCar("SkodaFabiaRSRally2").Select(s => s.Name));
        f.Setups.Remove(copy);
        Assert.Equal(Sample(), f.ToBytes());
    }

    [Fact]
    public void Names_outside_ascii_survive_a_write()
    {
        var f = CarSetupFile.Parse(Sample());
        f.Setups[0].Name = "Été sec – Saverne";
        Assert.Equal("Été sec – Saverne", CarSetupFile.Parse(f.ToBytes()).Setups[0].Name);
    }

    [Fact]
    public void Share_file_round_trips_and_refuses_other_json()
    {
        var s = CarSetupFile.Parse(Sample()).Setups[1];
        var back = CarSetupFile.FromShareJson(CarSetupFile.ToShareJson(s));
        Assert.Equal(s.Car, back.Car);
        Assert.Equal(s.Values, back.Values);
        Assert.Equal((s.Unknown1, s.Unknown2, s.Unknown3), (back.Unknown1, back.Unknown2, back.Unknown3));
        Assert.Throws<InvalidDataException>(() => CarSetupFile.FromShareJson("""{"Format":"other","Setup":{}}"""));
        Assert.EndsWith(".acrsetup", CarSetupFile.ShareFileName(new CarSetup { Car = "A", Name = "b/c?" }));
        Assert.DoesNotContain('?', CarSetupFile.ShareFileName(new CarSetup { Car = "A", Name = "b/c?" }));
    }

    [Fact]
    public void Save_keeps_backups_and_refuses_a_file_changed_on_disk()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-setups-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path = Path.Combine(dir, "CarSetupsDataSaveSlot.sav");
            File.WriteAllBytes(path, Sample());
            var f = CarSetupFile.TryLoad(path, out _)!;
            f.Setups[0].Name = "Renamed";
            f.Save();
            Assert.Equal(Sample(), File.ReadAllBytes(path + ".launcher.bak"));
            Assert.Equal(Sample(), File.ReadAllBytes(path + ".launcher.prev"));
            Assert.Equal("Renamed", CarSetupFile.TryLoad(path, out _)!.Setups[0].Name);

            File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(5)); // the game saved meanwhile
            f.Setups[0].Name = "Again";
            Assert.Throws<IOException>(f.Save);
            Assert.Equal("Renamed", CarSetupFile.TryLoad(path, out _)!.Setups[0].Name);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Refuses_a_save_without_setups() =>
        Assert.Throws<InvalidDataException>(() => CarSetupFile.Parse("GVAS\0\0\0\0"u8.ToArray()));
}

public class SetupValueTests
{
    [Fact]
    public void Snaps_to_the_games_step_and_bounds()
    {
        // Fabia front ARB: 2250..17450 step 1900
        Assert.Equal(4150, SetupValue.Snap(4500, 2250, 17450, 1900, false));
        Assert.Equal(17450, SetupValue.Snap(99999, 2250, 17450, 1900, false));
        // springs below the range come back to its minimum
        Assert.Equal(30000, SetupValue.Snap(25000, 30000, 60000, 5000, false));
        // camber: only a minimum in the game data
        Assert.Equal(-4.5, SetupValue.Snap(-6, -4.5, null, null, false));
        Assert.Equal(1.234567, SetupValue.Snap(1.2345671, -4.5, null, null, false));
        // toe step 0.0001 without float noise
        Assert.Equal(0.0012, SetupValue.Snap(0.00118, -0.01, 0.01, 0.0001, false));
        Assert.Equal(7, SetupValue.Snap(7.4, 2, 8, null, true));
    }

    [Fact]
    public void Writes_numbers_like_the_game() 
    {
        Assert.Equal("-3.300000", SetupValue.Format(-3.3, false));
        Assert.Equal("25000.000000", SetupValue.Format(25000, false));
        Assert.Equal("6", SetupValue.Format(6, true));
    }
}
