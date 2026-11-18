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
    public void Install_refuses_without_ue4ss()
    {
        using var f = new FakeGame();
        Directory.Delete(f.Game.Ue4ssModsDir);
        Assert.Throws<InvalidOperationException>(() => QuickLaunch.InstallMod(f.Game, Bundle(f, "-- v1")));
    }
}
