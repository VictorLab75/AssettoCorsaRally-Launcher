using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>The launcher and ACR Daily in the same game: neither undoes what the other installed.</summary>
public class AcrDailyTests
{
    static string Manifest(FakeGame f) => Path.Combine(f.Game.Win64Dir, "ue4ss", AcrDaily.Ue4ssManifest);
    static void Daily(FakeGame f, string whose) => f.Write(Manifest(f), "{\"ue4ss\": \"" + whose + "\", \"build\": \"x.zip\", \"files\": {}}");
    static void DailyRewritesModsTxt(FakeGame f) => File.WriteAllText(Ue4ssMods.ModsTxt(f.Game), "ACRDailyGhosts : 1\n");
    static void Mod(FakeGame f, string name) => f.Write(Path.Combine(f.Game.Ue4ssModsDir, name, "Scripts", "main.lua"), "--");

    [Fact]
    public void A_mod_stays_on_when_acr_daily_rewrites_mods_txt_and_can_be_switched_off()
    {
        using var f = new FakeGame();
        Daily(f, "ours");
        Mod(f, "MyMod");
        Ue4ssMods.SetEnabled(f.Game, "MyMod", true);
        DailyRewritesModsTxt(f);
        Assert.True(Ue4ssMods.IsOn(f.Game, "MyMod"));
        Assert.True(Ue4ssMods.List(f.Game).Single(m => m.Name == "MyMod").Enabled);

        Ue4ssMods.SetEnabled(f.Game, "MyMod", false);
        DailyRewritesModsTxt(f);
        Assert.False(Ue4ssMods.IsOn(f.Game, "MyMod"));
    }

    [Fact]
    public void Extras_go_off_after_acr_daily_rewrote_mods_txt()
    {
        using var f = new FakeGame();
        Daily(f, "ours");
        var src = Path.Combine(f.Root, "extras");
        f.Write(Path.Combine(src, "Scripts", "main.lua"), "--");
        f.Write(Path.Combine(src, ModKeys.KeysFile), "");
        var s = new LauncherSettings { ExtraSkipTitles = true };
        Extras.Apply(f.Game, s, src);
        DailyRewritesModsTxt(f);
        Assert.True(Ue4ssMods.IsOn(f.Game, Extras.ModName));
        s.ExtraSkipTitles = false;
        Extras.Apply(f.Game, s, src);
        Assert.False(Ue4ssMods.IsOn(f.Game, Extras.ModName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("theirs")]
    public void Without_acr_dailys_ue4ss_no_enabled_txt_is_written(string? whose)
    {
        using var f = new FakeGame();
        if (whose != null) Daily(f, whose);
        Mod(f, "MyMod");
        Ue4ssMods.SetEnabled(f.Game, "MyMod", true);
        Assert.False(File.Exists(Path.Combine(f.Game.Ue4ssModsDir, "MyMod", "enabled.txt")));
        Assert.True(Ue4ssMods.IsOn(f.Game, "MyMod"));
    }

    [Fact]
    public void Ue4ss_stays_while_acr_daily_uses_it()
    {
        using var f = new FakeGame();
        f.Write(Path.Combine(f.Game.Win64Dir, "ue4ss", Ue4ssRuntime.MarkerName), "ue4ss/UE4SS.dll");
        Daily(f, "theirs");
        Assert.False(Ue4ssRuntime.Remove(f.Game));
        Assert.True(Ue4ssRuntime.Present(f.Game));

        File.Delete(Manifest(f)); // ACR Daily took its mod out
        Assert.True(Ue4ssRuntime.Remove(f.Game));
        Assert.False(Ue4ssRuntime.Present(f.Game));
    }

    [Fact]
    public void Acr_dailys_paks_are_not_sorted_and_go_back_if_they_were()
    {
        using var f = new FakeGame();
        f.Write(Path.Combine(f.Game.ModsDir, "ACRDaily-community.json"),
            """{"acrdaily-london": {"version": 2, "files": ["zz_acrxs_london_P.pak", "zz_acrxs_london_P.ucas", "zz_acrxs_london_P.utoc"]}}""");
        f.Write(Path.Combine(f.Game.ModsDir, "ACRDaily-added.json"), """{"x": {"name": "Tossa", "files": ["tossa_P.utoc"]}}""");
        f.Write(Path.Combine(f.Game.ModsDir, "ACRDaily-broken.json"), "{");
        f.IoStoreSet(f.Game.ModsDir, "zz_acrxs_london_P");
        f.IoStoreSet(f.Game.ModsDir, "zz_acrdaily_stagelist_999_P");
        f.IoStoreSet(f.Game.ModsDir, "pakchunk99-SG418302L6000Elatia_Stagegen_9_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Stages"), "tossa_P");   // sorted by an earlier launcher
        f.IoStoreSet(f.Game.ModsDir, "MyStage_P");                         // the player's own

        List<ModOrganizer.Move> Plan() => ModOrganizer.Plan(f.Scan(), detect: _ => ModCategory.Stage, othersPaks: AcrDaily.PakNames(f.Game));
        var plan = Plan();
        Assert.Equal(["MyStage_P → Stages/MyStage_P", "Stages/tossa_P → tossa_P"], plan.Select(m => $"{m.From} → {m.To}"));
        var (done, skipped) = ModOrganizer.Apply(f.Game, plan, () => false);
        Assert.Equal(2, done.Count);
        Assert.Empty(skipped);
        Assert.True(File.Exists(Path.Combine(f.Game.ModsDir, "tossa_P.utoc")));
        Assert.Empty(Plan());
    }
}
