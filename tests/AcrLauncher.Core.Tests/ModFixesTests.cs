using AcrLauncher.Content;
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
    public void Link_makes_a_hard_link()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-link-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var from = Path.Combine(dir, "from.bin");
            var to = Path.Combine(dir, "to.bin");
            File.WriteAllText(from, "a");
            TableMerge.Link(from, to);
            File.WriteAllText(from, "b");
            Assert.Equal("b", File.ReadAllText(to));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }
}
