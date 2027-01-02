using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>The probe mods' keys: keys.txt written by each mod, keys-user.txt by the launcher, and the clash check.</summary>
public class Ue4ssKeysTests
{
    static string Mod(string root, string name, string kind, params string[] rows)
    {
        var dir = Path.Combine(root, name);
        Directory.CreateDirectory(dir);
        File.WriteAllLines(Path.Combine(dir, ModKeys.KeysFile),
            [$"# {name} keys, written by the mod at every game start: do not edit.", $"# kind: {kind}", "# id | default keys | what it does", .. rows]);
        return dir;
    }

    static string Root() => Path.Combine(Path.GetTempPath(), "acrl-keys-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Keys_are_read_like_the_mods_read_them()
    {
        Assert.Equal("CONTROL+SHIFT+F7", Ue4ssKeys.Parse("shift+control+F7")![0].Canon);
        Assert.Equal(["PAGE_UP", "ADD"], Ue4ssKeys.Parse("PAGE_UP, ADD")!.Select(c => c.Key));
        Assert.Empty(Ue4ssKeys.Parse("NONE")!);
        Assert.Equal("SHIFT", Ue4ssKeys.Parse("SHIFT")![0].Canon);       // Shift alone: bound by key code in the mod
        Assert.Null(Ue4ssKeys.Parse("F25"));                            // not a UE4SS key: the mod keeps its default
        Assert.Null(Ue4ssKeys.Parse("WIN+F7"));                         // not a modifier
        Assert.Equal("Ctrl+Num 7 / PgUp", Ue4ssKeys.Pretty(Ue4ssKeys.Parse("CONTROL+NUM_SEVEN, PAGE_UP")!));
        Assert.True(Ue4ssKeys.SameKeys("ADD, PAGE_UP", "PAGE_UP,ADD"));
    }

    [Fact]
    public void Wheel_buttons_only_go_to_a_mod_that_reads_them()
    {
        var root = Root();
        try
        {
            var button = Ue4ssKeys.WheelKey("044f_b66e", 12);
            Assert.Equal("GenericUSBController_Button12_044F_B66E", button);         // the game's own name
            var dir = Mod(root, "Dash", "plain", "als | F7 | Anti-lag");
            File.WriteAllLines(Path.Combine(dir, ModKeys.KeysFile), ["# kind: plain", "# wheel: yes", "als | F7 | Anti-lag", "launch | F8 | Launch"]);
            var k = ModKeys.Load(dir, "Dash")!;
            Assert.True(k.Wheel);
            k.Actions[0].User = Ue4ssKeys.Spec([.. k.Actions[0].Combos, new KeyCombo(button, [])]);
            k.SaveUser();
            Assert.Contains("als = F7, " + button, File.ReadAllText(Path.Combine(dir, ModKeys.UserFile)));
            var back = ModKeys.Load(dir, "Dash")!;
            Assert.Equal(["F7", button], back.Actions[0].Combos.Select(c => c.Key));
            Assert.True(back.Actions[0].Combos[1].IsWheel);
            Assert.False(back.Actions[0].IsDefault);

            back.Actions[1].User = button;                          // the same button twice in one mod
            Assert.Contains(Ue4ssKeys.Clashes(back, []), c => c.ActionId == "launch" && c.Reason == KeyClashReason.SameMod);

            var other = Mod(root, "FreeCam", "yields", "mode | F4 | Cycle mode");
            File.WriteAllText(Path.Combine(other, ModKeys.UserFile), "mode = " + button + "\n");
            var f = ModKeys.Load(other, "FreeCam")!;
            Assert.False(f.Wheel);
            Assert.Equal("F4", f.Actions[0].Pretty);                // like the mod: default kept
            Assert.Null(Ue4ssKeys.Parse("CONTROL+" + button, wheel: true));
            Assert.Null(Ue4ssKeys.Parse("GenericUSBController_Button12", wheel: true));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Player_keys_are_saved_apart_from_the_mods_file_and_a_bad_one_falls_back()
    {
        var root = Root();
        try
        {
            var dir = Mod(root, "FreeCam", "yields", "mode | F4 | Cycle mode", "faster | PAGE_UP, ADD | Faster");
            var k = ModKeys.Load(dir, "FreeCam")!;
            Assert.Equal(KeysKind.Yields, k.Kind);
            Assert.Equal("Cycle mode", k.Actions[0].Description);
            Assert.True(k.Actions.All(a => a.IsDefault));

            k.Actions[0].User = "CONTROL+F4";
            k.Actions[1].User = "ADD, PAGE_UP";                  // same keys as the default: not written
            k.SaveUser();
            var back = ModKeys.Load(dir, "FreeCam")!;
            Assert.Equal("Ctrl+F4", back.Actions[0].Pretty);
            Assert.Null(back.Actions[1].User);
            Assert.Contains("mode = CONTROL+F4", File.ReadAllText(Path.Combine(dir, ModKeys.UserFile)));

            File.WriteAllText(Path.Combine(dir, ModKeys.UserFile), "mode = F99\n");
            Assert.Equal("F4", ModKeys.Load(dir, "FreeCam")!.Actions[0].Pretty);   // like the mod: default kept

            back.Actions[0].User = null;
            back.SaveUser();                                       // all back to default: no file left
            Assert.False(File.Exists(Path.Combine(dir, ModKeys.UserFile)));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Clashes_warn_only_where_one_mod_is_quiet_while_the_other_acts()
    {
        var root = Root();
        try
        {
            var hub = ModKeys.Load(Mod(root, "AcrProbeHub", "core", "next | F12 | Next probe", "help | F9 | Keys"), "AcrProbeHub")!;
            var tool = ModKeys.Load(Mod(root, "AcrReplayCamTool", "hub", "delete | SUBTRACT | Delete", "night | F6 | Night"), "AcrReplayCamTool")!;
            var carfx = ModKeys.Load(Mod(root, "AcrCarFxProbe", "hub", "fields | F6 | Fields", "values | F9 | Values"), "AcrCarFxProbe")!;
            var cam = ModKeys.Load(Mod(root, "FreeCam", "yields", "slower | PAGE_DOWN, SUBTRACT | Slower", "mode | F6 | Mode"), "FreeCam")!;
            var other = ModKeys.Load(Mod(root, "Other", "plain", "x | CONTROL+F5 | X"), "Other")!;
            ModKeys[] all = [hub, tool, carfx, cam, other];

            var c = Ue4ssKeys.Clashes(carfx, all);
            Assert.Contains(c, x => x.ActionId == "fields" && x.Reason == KeyClashReason.BothHubProbes && x.WarningOnly);
            Assert.Contains(c, x => x.ActionId == "fields" && x.Reason == KeyClashReason.Yields && x.WarningOnly);
            Assert.Contains(c, x => x.ActionId == "values" && x.Reason == KeyClashReason.Hub && !x.WarningOnly);

            Assert.Contains(Ue4ssKeys.Clashes(hub, all), x => x.ActionId == "next" && x.Reason == KeyClashReason.Steam && x.WarningOnly);
            Assert.Contains(Ue4ssKeys.Clashes(other, all, Ue4ssKeys.RestartCombo("F5", true, false, false)),
                x => x.Reason == KeyClashReason.QuickLaunchRestart && !x.WarningOnly);

            other.Actions[0].User = "F6";                           // a plain mod on a hub probe's key: a real clash
            Assert.Contains(Ue4ssKeys.Clashes(other, all), x => x.Reason == KeyClashReason.OtherMod && !x.WarningOnly);
            cam.Actions[1].User = "PAGE_DOWN";                       // the same key twice in one mod
            Assert.Contains(Ue4ssKeys.Clashes(cam, all), x => x.Reason == KeyClashReason.SameMod);
        }
        finally { Directory.Delete(root, true); }
    }
}
