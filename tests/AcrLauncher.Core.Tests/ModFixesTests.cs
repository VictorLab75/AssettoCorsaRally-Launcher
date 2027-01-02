using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class ModFixesTests
{
    const string CarId = "pakchunk98-Lancia_P";

    static FakeGame Setup(bool withFix = false, bool fixOff = false)
    {
        var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, CarId);
        if (withFix)
            f.IoStoreSet(Path.Combine(fixOff ? f.Game.DisabledModsDir : f.Game.ModsDir, ModFixes.Folder), "AcrLauncherFix-pakchunk98-Lancia_9_P");
        return f;
    }

    static ModFixes.State Checked(FakeGame f, string build, ModFixes.Verdict verdict, string? fingerprint = null) => new()
    {
        Version = ModFixes.CheckVersion,
        BuildId = build,
        Mods =
        {
            [CarId] = new ModFixes.Entry
            {
                Fingerprint = fingerprint ?? ModFixes.Fingerprint(f.Mod(CarId)),
                Verdict = verdict,
                Fix = verdict == ModFixes.Verdict.Fixed ? "AcrLauncherFix-pakchunk98-Lancia_9_P" : null,
            },
        },
    };

    [Fact]
    public void The_fix_loads_after_the_mod()
    {
        using var f = Setup();
        var stem = ModFixes.StemFor(f.Mod(CarId));
        Assert.Equal("AcrLauncherFix-pakchunk98-Lancia_9_P", stem);
        Assert.True(TableMods.PakOrder(stem) > TableMods.PakOrder(CarId));
    }

    [Fact]
    public void A_mod_never_checked_is_checked()
    {
        using var f = Setup();
        var st = ModFixes.Decide(f.Scan(), null, "123");
        Assert.Equal(ModFixes.Need.Unchecked, st.Need);
        Assert.Equal([CarId], st.Mods.Select(m => m.Id));
    }

    [Fact]
    public void A_mod_made_for_this_build_needs_nothing()
    {
        using var f = Setup();
        Assert.Equal(ModFixes.Need.None, ModFixes.Decide(f.Scan(), Checked(f, "123", ModFixes.Verdict.Current), "123").Need);
    }

    [Fact]
    public void A_game_update_checks_every_mod_again()
    {
        using var f = Setup(withFix: true);
        var st = ModFixes.Decide(f.Scan(), Checked(f, "122", ModFixes.Verdict.Fixed), "123");
        Assert.Equal(ModFixes.Need.Unchecked, st.Need);
        Assert.Single(st.Stale); // the old build's fix goes
    }

    [Fact]
    public void A_changed_mod_is_checked_again()
    {
        using var f = Setup();
        Assert.Equal(ModFixes.Need.Unchecked, ModFixes.Decide(f.Scan(), Checked(f, "123", ModFixes.Verdict.Current, fingerprint: "0:0"), "123").Need);
    }

    [Fact]
    public void A_fixed_mod_with_its_fix_in_place_needs_nothing()
    {
        using var f = Setup(withFix: true);
        var st = ModFixes.Decide(f.Scan(), Checked(f, "123", ModFixes.Verdict.Fixed), "123");
        Assert.Equal(ModFixes.Need.None, st.Need);
        Assert.Empty(st.Stale);
    }

    [Fact]
    public void A_missing_fix_is_made_again()
    {
        using var f = Setup();
        Assert.Equal(ModFixes.Need.Unchecked, ModFixes.Decide(f.Scan(), Checked(f, "123", ModFixes.Verdict.Fixed), "123").Need);
    }

    [Fact]
    public void A_fix_whose_mod_is_off_is_removed()
    {
        using var f = Setup(withFix: true);
        var state = Checked(f, "123", ModFixes.Verdict.Fixed);
        ModStore.SetEnabled(f.Game, f.Mod(CarId), false, () => false);
        var st = ModFixes.Decide(f.Scan(), state, "123");
        Assert.Equal(ModFixes.Need.StaleFix, st.Need);
        Assert.Single(st.Stale);
    }

    [Fact]
    public void A_fix_the_player_switched_off_stays_off()
    {
        using var f = Setup(withFix: true, fixOff: true);
        var st = ModFixes.Decide(f.Scan(), Checked(f, "123", ModFixes.Verdict.Fixed), "123");
        Assert.Equal(ModFixes.Need.None, st.Need); // not made again
        Assert.Empty(st.Stale);                     // and not removed
    }

    /// <summary>The same files on record under another folder (the player moved or renamed the mod's folder by hand).</summary>
    static ModFixes.State Moved(FakeGame f, ModFixes.Verdict verdict)
    {
        var s = Checked(f, "123", verdict);
        s.Mods = new(StringComparer.OrdinalIgnoreCase) { ["Old folder/" + CarId] = s.Mods[CarId] };
        return s;
    }

    [Theory]
    [InlineData(ModFixes.Verdict.Current)]
    [InlineData(ModFixes.Verdict.CantFix)]
    [InlineData(ModFixes.Verdict.Fixed)]
    public void A_mod_whose_folder_was_renamed_is_not_checked_again(ModFixes.Verdict verdict)
    {
        using var f = Setup(withFix: verdict == ModFixes.Verdict.Fixed);
        var st = ModFixes.Decide(f.Scan(), Moved(f, verdict), "123");
        Assert.Equal(ModFixes.Need.None, st.Need);
        Assert.Empty(st.Stale);
    }

    [Fact]
    public void A_moved_mod_that_also_changed_is_checked()
    {
        using var f = Setup();
        var s = Moved(f, ModFixes.Verdict.Current);
        s.Mods["Old folder/" + CarId].Fingerprint = "0:0";
        Assert.Equal(ModFixes.Need.Unchecked, ModFixes.Decide(f.Scan(), s, "123").Need);
    }

    [Fact]
    public void Another_mod_with_the_same_size_and_time_is_checked()
    {
        using var f = Setup();
        var s = Checked(f, "123", ModFixes.Verdict.Current);
        s.Mods = new(StringComparer.OrdinalIgnoreCase) { ["pakchunk98-Other_P"] = s.Mods[CarId] };
        Assert.Equal(ModFixes.Need.Unchecked, ModFixes.Decide(f.Scan(), s, "123").Need);
    }

    [Fact]
    public void Fixes_and_the_merged_tables_are_never_checked()
    {
        using var f = Setup(withFix: true);
        f.IoStoreSet(TableMods.Dir(f.Game), TableMods.Stem);
        Assert.Equal([CarId], ModFixes.Candidates(f.Scan()).Select(m => m.Id));
    }

    [Fact]
    public void Older_mappings_are_listed_newest_first()
    {
        using var f = new FakeGame();
        var dir = Path.Combine(f.Root, "mappings");
        Directory.CreateDirectory(dir);
        foreach (var b in new[] { "25170642", "26756580", "9000000", "notabuild" }) File.WriteAllText(Path.Combine(dir, b + ".usmap"), "");
        Assert.Equal(["26756580", "25170642", "9000000"], ModFixes.KnownMappings(dir).Select(x => x.Build));
    }

    [Fact]
    public void State_round_trips()
    {
        using var f = Setup();
        var path = Path.Combine(f.Root, "mod_fixes.json");
        var keep = ModFixes.StatePath;
        try
        {
            ModFixes.StatePath = path;
            ModFixes.SaveState(Checked(f, "123", ModFixes.Verdict.Fixed));
            var back = ModFixes.LoadState()!;
            Assert.Equal("123", back.BuildId);
            Assert.Equal(ModFixes.Verdict.Fixed, back.Mods[CarId.ToUpperInvariant()].Verdict); // ids compare without case
        }
        finally { ModFixes.StatePath = keep; }
    }

    [Fact]
    public void A_mod_whose_check_closed_the_launcher_is_left_alone_until_tried_again()
    {
        using var f = Setup();
        var before = ModFixes.StatePath;
        ModFixes.StatePath = Path.Combine(f.Game.Root, "launcher", "mod_fixes.json");
        try
        {
            var m = f.Mod(CarId);
            ModFixes.Need Need(string build = "123") => ModCheckGuard.Without(ModFixes.Decide(f.Scan(), null, build), build).Need;
            Assert.Null(ModCheckGuard.AtStart(crashed: true)); // nothing was being checked
            ModCheckGuard.Begin(m, "123");
            ModCheckGuard.End();
            Assert.Null(ModCheckGuard.AtStart(crashed: true)); // the check was over
            ModCheckGuard.Begin(m, "123");
            Assert.Null(ModCheckGuard.AtStart(crashed: false)); // closed by the player during it
            Assert.Equal(ModFixes.Need.Unchecked, Need());

            ModCheckGuard.Begin(m, "123");
            Assert.Equal(m.Name, ModCheckGuard.AtStart(crashed: true));
            Assert.Null(ModCheckGuard.AtStart(crashed: true)); // said once
            Assert.Equal(ModFixes.Need.None, Need());
            Assert.Equal(ModFixes.Need.Unchecked, Need("124")); // the game was updated
            ModCheckGuard.TryAgain();
            Assert.Equal(ModFixes.Need.Unchecked, Need());

            ModCheckGuard.LeaveAlone(m, "123"); // out of memory, the launcher still there
            Assert.Equal(ModFixes.Need.None, Need());
        }
        finally { ModFixes.StatePath = before; }
    }
}
