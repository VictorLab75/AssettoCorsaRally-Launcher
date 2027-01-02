using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

// Only the install is tested: the request file lives in the real %LOCALAPPDATA% and the game would read it.
public class QuickLaunchTests
{
    static string Bundle(FakeGame f, string lua)
    {
        var dir = Path.Combine(f.Root, "bundle", QuickLaunch.ModName);
        f.Write(Path.Combine(dir, "Scripts", "main.lua"), lua);
        return dir;
    }

    [Fact]
    public void Install_copies_the_mod_and_switches_it_on_keeping_other_lines()
    {
        using var f = new FakeGame();
        var txt = f.Write(Ue4ssMods.ModsTxt(f.Game), "FreeCam : 1\nKeybinds : 1\n");
        var done = QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"));
        Assert.Equal("quick launch mod installed", done);
        Assert.Equal("-- v1", File.ReadAllText(Path.Combine(f.Game.Ue4ssModsDir, QuickLaunch.ModName, "Scripts", "main.lua")));
        Assert.Equal(["FreeCam : 1", "AcrQuickLaunch : 1", "Keybinds : 1"], File.ReadAllLines(txt));
    }

    [Fact]
    public void Install_again_does_nothing_and_updates_a_changed_mod()
    {
        using var f = new FakeGame();
        QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"));
        Assert.Equal("", QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1")));
        Assert.Equal("quick launch mod installed", QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v2")));
    }

    [Fact]
    public void Install_switches_a_disabled_mod_back_on()
    {
        using var f = new FakeGame();
        QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"));
        Ue4ssMods.SetEnabled(f.Game, QuickLaunch.ModName, false);
        Assert.Equal("quick launch mod switched on", QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1")));
        Assert.Contains("AcrQuickLaunch : 1", File.ReadAllLines(Ue4ssMods.ModsTxt(f.Game)));
    }

    [Fact]
    public void Request_lists_event_livery_and_options_and_drops_bad_values()
    {
        var lines = QuickLaunch.RequestLines("SkodaFabiaRSRally2", "GreeceS4LoutrakiFullForward", true, false,
            [new("WeatherOptions", "Preset", "Weather", "5"), new("DrivingAids", "bABSEnabled", "Bool", "1"),
             new("RaceOptions", "CarDamage.Wear", "Enum", "1|2")],
            livery: "SkodaFabiaRSRally2_UserLivery", created: 100);
        Assert.Equal(["car=SkodaFabiaRSRally2", "stage=GreeceS4LoutrakiFullForward", "livery=SkodaFabiaRSRally2_UserLivery",
            "skip_splash=1", "quit_on_exit=0", "opt=WeatherOptions|Preset|Weather|5", "opt=DrivingAids|bABSEnabled|Bool|1",
            "created=100"], lines);
        Assert.Equal("event=Saverne_Full_R_SS", QuickLaunch.RequestLines(null, null, eventId: "Saverne_Full_R_SS")[0]);
    }

    [Fact]
    public void Request_asks_for_unknown_defaults_and_the_mod_answer_is_read()
    {
        var lines = QuickLaunch.RequestLines("Car", "Stage", created: 1,
            asks: [new("RaceOptions", "Respawn.ManualRespawn", "Enum", ""), new("Drive|Aids", "x", "Bool", "")]);
        Assert.Equal("ask=RaceOptions|Respawn.ManualRespawn|Enum", Assert.Single(lines, l => l.StartsWith("ask=")));

        var file = Path.Combine(Path.GetTempPath(), $"acrl-defaults-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllLines(file, ["RaceOptions|Respawn.ManualRespawn|1", "DrivingAids|bABSEnabled|0", "broken line", "A||1"]);
            var d = QuickLaunch.ReadGameDefaults(file);
            Assert.Equal(2, d.Count);
            Assert.Equal("1", d["RaceOptions|Respawn.ManualRespawn"]);
            Assert.Equal("0", d["drivingaids|bABSEnabled"]);
            Assert.Empty(QuickLaunch.ReadGameDefaults(file + ".missing"));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public void A_level_is_written_with_a_dot_and_lost_settings_are_found_in_the_log()
    {
        Assert.Equal("0.25", AcrLauncher.Content.ContentReader.Level(0.25));
        Assert.Equal("0", AcrLauncher.Content.ContentReader.Level(0));
        Assert.Contains("opt=WeatherOptions|StartingWetness|Percent|0.3", QuickLaunch.RequestLines("Car", "Stage", created: 1,
            options: [new("WeatherOptions", "StartingWetness", "Percent", "0.3")]));
        Assert.Equal(["WeatherOptions.Preset"], QuickLaunch.NotSet([
            "2026-12-17 00:00:00 WeatherOptions.Preset = 6: was 0, now 6",
            "2026-12-17 00:00:09 NOT SET WeatherOptions.Preset asked 6, is 0",
            "2026-12-17 00:00:09 settings check (left for the stage): 24 of 25 race settings in place"]));
    }

    [Fact]
    public void Snow_is_allowed_unless_the_game_says_no()
    {
        var f = new AcrLauncher.Content.WeatherForecastData();
        f.SnowAllowed["Greece"] = false;
        f.SnowAllowed["Wales"] = true;
        Assert.False(f.AllowsSnow("greece"));
        Assert.True(f.AllowsSnow("Wales"));
        Assert.True(f.AllowsSnow("A mod's own rally"));
    }

    /// <summary>A stand-in of the shipped UE4SS files (Ue4ssRuntime's bundle layout).</summary>
    static string Runtime(FakeGame f)
    {
        var dir = Path.Combine(f.Root, "bundle", "UE4SS-runtime");
        f.Write(Path.Combine(dir, "dwmapi.dll"), "loader");
        f.Write(Path.Combine(dir, "ue4ss", "UE4SS.dll"), "ue4ss");
        f.Write(Path.Combine(dir, "ue4ss", "UE4SS-settings.ini"), "[General]");
        f.Write(Path.Combine(dir, "ue4ss", "Mods", "shared", "UEHelpers", "UEHelpers.lua"), "-- helpers");
        f.Write(Path.Combine(dir, "SOURCE.txt"), "note");
        return dir;
    }

    static void NoUe4ss(FakeGame f) => Directory.Delete(Path.Combine(f.Game.Win64Dir, "ue4ss"), true);

    [Fact]
    public void Install_puts_ue4ss_in_when_the_game_has_none()
    {
        using var f = new FakeGame();
        NoUe4ss(f);
        var done = QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"), Runtime(f));
        Assert.StartsWith("UE4SS " + Ue4ssRuntime.Version + " installed", done);
        Assert.True(File.Exists(Path.Combine(f.Game.Win64Dir, "dwmapi.dll")));
        Assert.True(File.Exists(Path.Combine(f.Game.Win64Dir, "ue4ss", "UE4SS.dll")));
        Assert.False(File.Exists(Path.Combine(f.Game.Win64Dir, "SOURCE.txt")));
        Assert.Contains("AcrQuickLaunch : 1", File.ReadAllLines(Ue4ssMods.ModsTxt(f.Game)));
        Assert.True(Ue4ssRuntime.InstalledByLauncher(f.Game));
    }

    [Fact]
    public void A_ue4ss_of_the_players_is_left_alone_in_either_layout()
    {
        using var f = new FakeGame();
        Assert.Equal("", Ue4ssRuntime.Ensure(f.Game, Runtime(f)));           // FakeGame has one in Win64\ue4ss
        Assert.False(File.Exists(Path.Combine(f.Game.Win64Dir, "dwmapi.dll")));

        NoUe4ss(f);                                                           // the older flat layout
        f.Write(Path.Combine(f.Game.Win64Dir, "UE4SS.dll"), "flat");
        Directory.CreateDirectory(Path.Combine(f.Game.Win64Dir, "Mods"));
        Assert.Equal(f.Game.Win64Dir, f.Game.Ue4ssDir);
        Assert.Equal(Path.Combine(f.Game.Win64Dir, "Mods"), f.Game.Ue4ssModsDir);
        Assert.Equal("", Ue4ssRuntime.Ensure(f.Game, Runtime(f)));
        Assert.False(Directory.Exists(Path.Combine(f.Game.Win64Dir, "ue4ss")));
        Assert.DoesNotContain("UE4SS", QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"), Runtime(f)));
        Assert.True(File.Exists(Path.Combine(f.Game.Win64Dir, "Mods", QuickLaunch.ModName, "Scripts", "main.lua")));
        Assert.False(Ue4ssRuntime.Remove(f.Game));                            // not the launcher's: nothing to remove
        Assert.True(File.Exists(Path.Combine(f.Game.Win64Dir, "UE4SS.dll")));
    }

    [Fact]
    public void Another_tools_dwmapi_is_not_replaced()
    {
        using var f = new FakeGame();
        NoUe4ss(f);
        f.Write(Path.Combine(f.Game.Win64Dir, "dwmapi.dll"), "someone else's");
        Assert.Throws<InvalidOperationException>(() => Ue4ssRuntime.Ensure(f.Game, Runtime(f)));
        Assert.Equal("someone else's", File.ReadAllText(Path.Combine(f.Game.Win64Dir, "dwmapi.dll")));
        Assert.False(Ue4ssRuntime.Present(f.Game));
    }

    [Fact]
    public void Remove_takes_out_only_what_the_launcher_put_in()
    {
        using var f = new FakeGame();
        NoUe4ss(f);
        QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1"), Runtime(f));
        Assert.True(Ue4ssRuntime.Remove(f.Game));
        Assert.False(Ue4ssRuntime.Present(f.Game));
        Assert.False(File.Exists(Path.Combine(f.Game.Win64Dir, "dwmapi.dll")));
        Assert.False(Directory.Exists(Path.Combine(f.Game.Ue4ssModsDir, "shared")));
        Assert.True(File.Exists(Path.Combine(f.Game.Ue4ssModsDir, QuickLaunch.ModName, "Scripts", "main.lua"))); // the mods stay
        Assert.True(File.Exists(Ue4ssMods.ModsTxt(f.Game)));
        Assert.False(Ue4ssRuntime.InstalledByLauncher(f.Game));
    }
}
