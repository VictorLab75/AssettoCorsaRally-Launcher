using System.Text;
using AcrLauncher.Content;
using AcrLauncher.Core;
using CUE4Parse.UE4.Objects.Core.Math;

namespace AcrLauncher.Core.Tests;

/// <summary>Rally weekends, the restart key, pacenotes and the input save readers. Nothing here touches the real
/// %LOCALAPPDATA% files: every write goes to a temp folder.</summary>
public class FeatureTests
{
    static string Temp()
    {
        var d = Path.Combine(Path.GetTempPath(), "acrl-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    // --- rally weekends ---

    static RallyStage S(int day, string track = "T") => new() { Day = day, Track = track };

    [Fact]
    public void Rally_calendar_checks()
    {
        Assert.Null(RallyLimits.Problem([S(1), S(1), S(2), S(3)]));
        Assert.NotNull(RallyLimits.Problem([]));
        Assert.NotNull(RallyLimits.Problem([S(1, "")]));
        Assert.NotNull(RallyLimits.Problem([S(2), S(1)]));      // out of day order
        Assert.NotNull(RallyLimits.Problem([S(1), S(3)]));      // empty day 2
        Assert.NotNull(RallyLimits.Problem([S(1), S(5)]));      // more days than the game allows
        Assert.Null(RallyLimits.Problem([S(1), S(1), S(1), S(1), S(1)])); // the stock Alsace preset has 5 on a day
    }

    [Fact]
    public void Rally_request_lines()
    {
        var lines = RallyLimits.RequestLines([
            new RallyStage { Day = 1, Track = "A", ServicePark = true, Weather = "5", StartSeconds = 36000 },
            new RallyStage { Day = 2, Track = "B", ServicePark = false },
        ]).ToList();
        Assert.Equal(["1|A|1|5|36000", "2|B|0||"], lines);
        Assert.Empty(RallyLimits.RequestLines([new RallyStage { Day = 1, Track = "A|B" }])); // a | would shift the fields
    }

    [Fact]
    public void Quick_mode_goes_in_the_request()
    {
        var ta = QuickLaunch.RequestLines("Car", "Stage", mode: QuickMode.TimeAttack);
        Assert.Contains("mode=timeattack", ta);
        var rally = QuickLaunch.RequestLines("Car", null, mode: QuickMode.Rally("Preset1", "Mine", [S(1, "X")]));
        Assert.Contains("mode=rally", rally);
        Assert.Contains("rally_preset=Preset1", rally);
        Assert.Contains("rstage=1|X|1||", rally);
        Assert.DoesNotContain(QuickLaunch.RequestLines("Car", "Stage"), l => l.StartsWith("mode=", StringComparison.Ordinal) && l != "mode=single");
    }

    [Fact]
    public void Restart_key_config()
    {
        Assert.Equal(["key=F5", "ctrl=1", "shift=0", "alt=0"], RestartKey.ConfigLines("F5", true, false, false));
        Assert.Empty(RestartKey.ConfigLines("NOT_A_KEY", false, false, false));
        Assert.Empty(RestartKey.ConfigLines(null, false, false, false));
        var dir = Temp();
        try
        {
            var cfg = Path.Combine(dir, "restart.txt");
            RestartKey.WriteConfig("F6", false, false, true, cfg);
            Assert.Equal("key=F6", File.ReadAllLines(cfg)[0]);
            RestartKey.WriteConfig(null, false, false, false, cfg);
            Assert.False(File.Exists(cfg));
            var flag = Path.Combine(dir, "restart.flag");
            RestartKey.Signal(flag);
            Assert.True(File.Exists(flag));
        }
        finally { Directory.Delete(dir, true); }
    }

    // --- pacenotes ---

    static PacenoteCall C(float at, params string[] tokens) => new() { DistanceM = at, LengthM = 20, Tokens = [.. tokens] };

    [Fact]
    public void Pacenote_checks()
    {
        var words = new HashSet<string> { "Left3", "Dist40" };
        Assert.Null(PacenoteEdits.Problem([C(10, "Left3"), C(50, "Dist40")], words, 1000));
        Assert.NotNull(PacenoteEdits.Problem([], words));
        Assert.NotNull(PacenoteEdits.Problem([C(50, "Left3"), C(10, "Left3")], words));   // road order
        Assert.NotNull(PacenoteEdits.Problem([C(10)], words));                           // says nothing
        Assert.NotNull(PacenoteEdits.Problem([C(10, "Right9")], words));                 // not a game word
        Assert.NotNull(PacenoteEdits.Problem([C(2000, "Left3")], words, 1000));          // past the road
        Assert.NotNull(PacenoteEdits.Problem([C(-1, "Left3")], words));
    }

    [Fact]
    public void Pacenote_edits_save_and_load()
    {
        var dir = Temp();
        try
        {
            var e = new PacenoteEdit { Table = "/Game/Data/Pacenote/Tables/DT_PacenoteX.DT_PacenoteX", Variant = "XFullForward", Calls = [C(1, "Left3")] };
            PacenoteEdits.Save(e, dir);
            var back = PacenoteEdits.Load(e.Table, e.Name, dir);
            Assert.NotNull(back);
            Assert.True(back!.Calls[0].SameAs(e.Calls[0]));
            Assert.Single(PacenoteEdits.All(dir));
            Assert.Equal("DT_PacenoteX", PacenoteEdits.TableName(e.Table));
            PacenoteEdits.Delete(e.Table, e.Name, dir);
            Assert.Empty(PacenoteEdits.All(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Road_line_is_sampled_in_metres_with_its_distance()
    {
        // a straight 100 m spline (cm, tangents along it): the distance along it ends at 100 m
        var keys = new List<(FVector, FVector, FVector)>
        {
            (new FVector(0, 0, 0), new FVector(10000, 0, 0), new FVector(10000, 0, 0)),
            (new FVector(10000, 0, 0), new FVector(10000, 0, 0), new FVector(10000, 0, 0)),
        };
        var road = ContentReader.Sample(keys, false);
        Assert.Equal(100, road.LengthM, 1);
        var (x, y, heading) = road.At(25);
        Assert.Equal(25, x, 1);
        Assert.Equal(0, y, 3);
        Assert.Equal(0, heading, 3);
        Assert.Equal(100, road.At(500).X, 1); // clamped to the end
    }

    // --- voice pacenotes ---

    static PacenoteVoice Voice() => new([
        ("Left3", "Directions"), ("Right4", "Directions"), ("RightHP", "Directions"), ("Tightens", "TurnDetails"),
        ("Tighten2", "TurnDetails"), ("Dist100", "Distances"), ("Dist150", "Distances"), ("Over", "Conjunctions"),
        ("Crest", "RoadDetails"), ("OverCrest", "RoadDetails"), ("Into", "Conjunctions"), ("DontCut", "Warnings"),
        ("Short", "TurnDetails"), ("ShortMale", "TurnDetails"), ("EventCount3", "Events"), ("Pause1s", "Pauses"),
    ]);

    [Fact]
    public void Spoken_forms_come_from_the_row_names()
    {
        Assert.Equal(["left three"], PacenoteVoice.SpokenForms("Left3"));
        Assert.Equal(["right hairpin"], PacenoteVoice.SpokenForms("RightHP"));
        Assert.Equal(["dont cut"], PacenoteVoice.SpokenForms("DontCut"));
        Assert.Equal(["one hundred fifty", "one hundred and fifty"], PacenoteVoice.SpokenForms("Dist150"));
        Assert.Equal("one hundred thirty", PacenoteVoice.NumberWords(130, false));
        Assert.Equal(["left", "three", "one", "hundred"], PacenoteVoice.Words("Left 3, uh, 100!"));
    }

    [Fact]
    public void Speech_turns_into_game_words()
    {
        var v = Voice();
        Assert.Equal(14, v.Count); // events and pauses aren't said; Dist150 has two spoken forms; ShortMale says "short"
        var w = v.Match("Left three tightens, one hundred over crest into right hairpin, don't cut.");
        Assert.Equal(["Left3", "Tightens", "Dist100", "OverCrest", "Into", "RightHP", "DontCut"], w.Select(x => x.Token));
        Assert.All(w, x => Assert.False(x.Replaced));
        Assert.Equal(["Right4", "Tighten2", "Dist150"], v.Match("write for tightens to, one hundred and fifty").Select(x => x.Token));
        // a word too far off still becomes the closest game word, marked as replaced
        var far = v.Match("left three banana");
        Assert.Equal("Left3", far[0].Token);
        Assert.False(far[0].Replaced);
        Assert.True(far[1].Replaced);
        Assert.Equal("banana", far[1].Heard);
        Assert.Equal("Crest", v.Match("crust")[0].Token);
        var kept = v.Match("short banana, over crest");
        Assert.Equal("Short", kept[0].Token);
        Assert.True(kept[1].Replaced);
        Assert.Equal("OverCrest", kept[2].Token);
        Assert.Empty(v.Match("  uh, um "));
    }

    [Fact]
    public void Whisper_marks_are_dropped() =>
        Assert.Equal("left three", VoiceTranscriber.Clean(" [BLANK_AUDIO] left (wind) three *music*"));

    sealed class FakeServer(byte[] file) : HttpMessageHandler
    {
        public List<long?> Ranges { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var from = req.Headers.Range?.Ranges.First().From;
            Ranges.Add(from);
            var body = from is { } f ? file[(int)f..] : file;
            return Task.FromResult(new HttpResponseMessage(from == null ? System.Net.HttpStatusCode.OK : System.Net.HttpStatusCode.PartialContent)
                { Content = new ByteArrayContent(body) });
        }
    }

    [Fact]
    public async Task Model_download_resumes_and_checks_the_checksum()
    {
        var file = new byte[300_000];
        new Random(4).NextBytes(file);
        var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(file)).ToLowerInvariant();
        var m = new WhisperModel("t", "t.bin", file.Length, sha, "Test");
        var dir = Temp();
        try
        {
            File.WriteAllBytes(Path.Combine(dir, "t.bin.part"), file[..100_000]); // a stopped download
            var server = new FakeServer(file);
            Assert.Null(await WhisperModels.DownloadAsync(m, null, default, dir, server, "http://test/t.bin"));
            Assert.Equal([100_000L], server.Ranges);
            Assert.True(WhisperModels.IsInstalled(m, dir));
            Assert.False(File.Exists(Path.Combine(dir, "t.bin.part")));

            var bad = m with { Id = "b", File = "b.bin", Sha256 = new string('0', 64) };
            Assert.NotNull(await WhisperModels.DownloadAsync(bad, null, default, dir, new FakeServer(file), "http://test/b.bin"));
            Assert.False(File.Exists(Path.Combine(dir, "b.bin")));
            Assert.False(File.Exists(Path.Combine(dir, "b.bin.part")));
            WhisperModels.Delete(m, dir);
            Assert.False(WhisperModels.IsInstalled(m, dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    // --- input saves ---

    static byte[] FStr(string s)
    {
        var b = Encoding.ASCII.GetBytes(s);
        return [.. BitConverter.GetBytes(b.Length + 1), .. b, 0];
    }

    [Fact]
    public void Bindings_of_the_current_profile_are_read()
    {
        var f = new List<byte>();
        f.AddRange(new byte[16]);
        f.AddRange(FStr("InputUserSettings.Profiles.Current2")); // the current profile, before the profile list
        void Profile(string id, params (string Action, string Key)[] entries)
        {
            f.AddRange(FStr("/Script/acr.AcrEnhancedPlayerMappableKeyProfile"));
            f.AddRange(FStr("Profile_" + id));
            f.AddRange(BitConverter.GetBytes(entries.Length));
            foreach (var (a, k) in entries)
            {
                f.AddRange(FStr(a)); f.AddRange(FStr(k)); f.AddRange(FStr("RawInput")); f.AddRange(FStr("SteeringWheel"));
                f.Add(5); f.AddRange(BitConverter.GetBytes(0)); f.Add(0);
            }
            f.AddRange(FStr("InputUserSettings.Profiles." + id));
        }
        Profile("Default");
        Profile("Current2", ("gas", "GenericUSBController_Axis3_DDFD_6011"), ("GearUp", "GenericUSBController_Button10_044F_B660"));
        var dir = Temp();
        try
        {
            var path = Path.Combine(dir, "EnhancedInputUserSettings.sav");
            File.WriteAllBytes(path, f.ToArray());
            var b = InputSaves.ReadBindings(path);
            Assert.NotNull(b);
            Assert.Equal("Current2", b!.Value.Profile);
            Assert.Equal(2, b.Value.Bindings.Count);
            Assert.Equal("DDFD_6011", b.Value.Bindings[0].Usb);
            Assert.Equal("Axis3", b.Value.Bindings[0].UsbInput);
            Assert.Equal("Wheel", b.Value.Bindings[0].DeviceText);
            Assert.Null(InputSaves.ReadBindings(Path.Combine(dir, "missing.sav")));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Wheel_settings_follow_the_co_driver()
    {
        var f = new List<byte>();
        f.AddRange(new byte[8]);
        f.AddRange(FStr("PlayerSaveGameData"));
        f.AddRange(BitConverter.GetBytes(1000)); // payload size
        f.AddRange(BitConverter.GetBytes(0x57)); f.AddRange(BitConverter.GetBytes(0));
        f.AddRange(FStr("en-US"));
        f.AddRange(Encoding.ASCII.GetBytes("dPPP\0P\u001ePP")); // other options, not read
        f.AddRange(FStr("Phil_Mills_UK")); f.AddRange(FStr("Early")); f.AddRange(BitConverter.GetBytes(1));
        foreach (var (name, type) in InputSaves.WheelFields)
            f.AddRange(type == 'b' ? BitConverter.GetBytes(0) : BitConverter.GetBytes(name == "SteerLock" ? 540f : 0.5f));
        var dir = Temp();
        try
        {
            var path = Path.Combine(dir, "PlayerDataSaveSlot.sav");
            File.WriteAllBytes(path, f.ToArray());
            var w = InputSaves.ReadWheelSettings(path);
            Assert.NotNull(w);
            Assert.Equal(InputSaves.WheelFields.Length, w!.Count);
            Assert.Equal(("SteerLock", "540"), w[0]);
            Assert.Equal(("bUseSteerSoftLock", "off"), w[2]);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_minus_zero_before_the_wheel_settings_is_no_name()
    {
        // 00 00 00 80 read as a string's length has no positive: it failed the whole Devices page
        byte[] f = [.. new byte[8], .. FStr("PlayerSaveGameData"), .. BitConverter.GetBytes(1000), .. BitConverter.GetBytes(-0f), .. BitConverter.GetBytes(int.MinValue), .. new byte[64]];
        var dir = Temp();
        try
        {
            var path = Path.Combine(dir, "PlayerDataSaveSlot.sav");
            File.WriteAllBytes(path, f);
            Assert.Null(InputSaves.ReadWheelSettings(path));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_picked_folder_leads_to_the_game()
    {
        var dir = Temp();
        try
        {
            var lib = Path.Combine(dir, "Games");
            var root = Path.Combine(lib, "steamapps", "common", "Assetto Corsa Rally");
            var win64 = Path.Combine(root, "acr", "Binaries", "Win64");
            Directory.CreateDirectory(Path.Combine(root, "acr", "Content", "Paks", "~mods"));
            Directory.CreateDirectory(win64);
            Assert.Null(GameLocator.FromPicked(root)); // what a move leaves behind: folders, no game
            File.WriteAllText(Path.Combine(win64, "acr.exe"), "");
            File.WriteAllText(Path.Combine(lib, "steamapps", $"appmanifest_{GameInstall.SteamAppId}.acf"), "\"AppState\" { \"buildid\" \"123\" }");
            foreach (var picked in new[] { root, root + Path.DirectorySeparatorChar, win64, Path.Combine(root, "acr", "Content", "Paks", "~mods"), lib, Path.Combine(lib, "steamapps"), Path.Combine(lib, "steamapps", "common") })
                Assert.Equal(new GameInstall(root, "123"), GameLocator.FromPicked(picked));
            Assert.Null(GameLocator.FromPicked(dir));
            Assert.Null(GameLocator.FromPicked(Path.Combine(dir, "nothing")));
            Assert.Null(GameLocator.FromPicked(Path.GetPathRoot(dir)!));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_car_is_installed_when_a_switched_on_mod_has_its_files()
    {
        const string bc = "acr/Content/Data/Vehicles/X/BC_X.uasset";
        Assert.Equal(bc, CarEntry.PackageOf("/Game/Data/Vehicles/X/BC_X.BC_X_C"));
        Assert.Null(CarEntry.PackageOf("None"));
        Dictionary<string, HashSet<string>> P(params (string Id, string[] Files)[] mods) => mods.ToDictionary(m => m.Id, m => new HashSet<string>(m.Files, StringComparer.OrdinalIgnoreCase));
        CarEntry Car(IReadOnlyList<string>? files) => new("X", "X", "", "", null, new ContentSource("registry", true), []) { FilesIn = files };
        var list = ("registry", new[] { "acr/Content/Data/Database/Main/CarSelection/DT_Cars.uasset" });

        var gone = Car(CarEntry.ModsWith(bc, _ => false, P(list)));
        Assert.False(gone.Installed(_ => true)); // listed, its own mod deleted
        var there = Car(CarEntry.ModsWith(bc, _ => false, P(list, ("car", [bc]))));
        Assert.True(there.Installed(_ => true));
        Assert.False(there.Installed(id => id != "car")); // switched off
        Assert.True(Car(CarEntry.ModsWith(bc, _ => true, P(list))).Installed(_ => false)); // the game's own files
        Assert.True(Car(CarEntry.ModsWith(null, _ => false, P(list))).Installed(_ => false)); // can't be told: left alone
        Assert.True(Car(CarEntry.ModsWith(bc, _ => false, P(list, ("unread", [])))).Installed(_ => true));
    }

    [Fact]
    public void A_report_tells_the_games_last_crashes()
    {
        var dir = Directory.CreateTempSubdirectory("acrl-crashes").FullName;
        try
        {
            var now = new DateTime(2026, 12, 26, 22, 0, 0);
            void Crash(string name, double daysAgo, string error)
            {
                var f = Path.Combine(Directory.CreateDirectory(Path.Combine(dir, name)).FullName, "CrashContext.runtime-xml");
                File.WriteAllText(f, $"<FGenericCrashContext><LoginId>LOGIN1</LoginId><EpicAccountId>EPIC1</EpicAccountId><MachineId>PC1</MachineId><CommandLine>-secret</CommandLine>" +
                    $"<ErrorMessage>{error}</ErrorMessage><RHI.AdapterName>Card A</RHI.AdapterName><PCallStack>\n\nacr 0x1 + 2 \nUE4SS 0x3 + 4 \n</PCallStack> & not valid XML");
                File.SetLastWriteTime(f, now.AddDays(-daysAgo));
            }
            Assert.Equal("", GameCrashes.Read(Path.Combine(dir, "none"), now));
            Crash("old", 8, "too old");
            Assert.Equal("", GameCrashes.Read(dir, now));
            Crash("a", 2, "the one before");
            Crash("b", 1, "reading address &lt;0x10&gt;");
            Directory.CreateDirectory(Path.Combine(dir, "empty"));
            var t = GameCrashes.Read(dir, now);
            Assert.Contains("last 7 days: 2", t);
            Assert.Contains("  ErrorMessage: reading address <0x10>", t);
            Assert.Contains("  RHI.AdapterName: Card A", t);
            Assert.Contains("    UE4SS 0x3 + 4", t);
            Assert.True(t.IndexOf("0x10", StringComparison.Ordinal) < t.IndexOf("the one before", StringComparison.Ordinal)); // the last one first
            foreach (var no in new[] { "LOGIN1", "EPIC1", "PC1", "secret", "too old" }) Assert.DoesNotContain(no, t);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_report_names_the_processor() => Assert.Matches(@"^.+, AVX2 (yes|no)$", ProblemReport.Processor());

    [Fact]
    public void Control_profiles_copy_the_input_files_only()
    {
        var saves = Temp(); var store = Temp();
        try
        {
            File.WriteAllText(Path.Combine(saves, "EnhancedInputUserSettings.sav"), "bindings A");
            File.WriteAllText(Path.Combine(saves, "InputPresetMine.sav"), "preset");
            File.WriteAllText(Path.Combine(saves, "PlayerDataSaveSlot.sav"), "progress");
            if (GameProcess.IsRunning()) return; // the profile functions refuse while the game runs
            Assert.Null(InputProfiles.Save("Wheel", saves, store));
            Assert.Equal(2, InputProfiles.List(store).Single().Files);
            Assert.False(File.Exists(Path.Combine(store, "Wheel", "PlayerDataSaveSlot.sav")));
            File.WriteAllText(Path.Combine(saves, "EnhancedInputUserSettings.sav"), "bindings B");
            Assert.Null(InputProfiles.Restore("Wheel", saves, store));
            Assert.Equal("bindings A", File.ReadAllText(Path.Combine(saves, "EnhancedInputUserSettings.sav")));
            Assert.Equal("bindings B", File.ReadAllText(Path.Combine(saves, "EnhancedInputUserSettings.sav.launcher-before-restore")));
            Assert.Equal("progress", File.ReadAllText(Path.Combine(saves, "PlayerDataSaveSlot.sav")));
            Assert.NotNull(InputProfiles.Save("  ", saves, store));
        }
        finally { Directory.Delete(saves, true); Directory.Delete(store, true); }
    }
}
