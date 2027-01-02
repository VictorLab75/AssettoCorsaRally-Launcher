using AcrLauncher.Content;
using AcrLauncher.Core;
using static AcrLauncher.Core.TableMods;

namespace AcrLauncher.Core.Tests;

/// <summary>The launcher's merged stage tables beside ACR Daily's own stage list.</summary>
public class AcrDailyTablesTests
{
    const string Tracks = "acr/Content/Data/Database/Main/TrackSelection/DT_Tracks";
    const string Cars = "acr/Content/Data/Database/Main/CarSelection/DT_Cars";

    static PakMod Pak(string id) => new()
    {
        Id = id, Enabled = true, Directory = "", Set = new PakSet { BaseName = id[(id.LastIndexOf('/') + 1)..], Files = [] },
    };
    static TableMod T(string id, params string[] tables) => new(Pak(id), tables);
    static LevelMod L(string id) => new(Pak(id), ["acr/Content/Levels/X"]);
    static string[] Ids(MergePlan p) => p.Found.Select(t => t.Mod.Id).ToArray();

    [Fact]
    public void Without_acr_daily_everything_is_merged_as_before()
    {
        List<TableMod> all = [T("London_P", Tracks), T("Stages/Mine_P", Tracks), T("zz_acrdaily_stagelist_999_P", Tracks)];
        var p = Share(all, [], daily: false, failed: false);
        Assert.Equal(Sharing.None, p.Sharing);
        Assert.Same(all, p.Found);
        Assert.Equal(StemAfter(all), p.Stem);
    }

    static List<TableMod> Mixed => [T("London_P", Tracks), T("Pack_P", Tracks, Cars), T("Stages/Mine_P", Tracks), T("Cars/Car_3000_P", Cars),
        T("zz_acrdaily_stagelist_999_P", Tracks), T("zz_acrdaily_carlist_9000_P", Cars), T("pakchunk99-Tables_Stagegen_9999_P", Tracks)];

    [Fact]
    public void Acr_daily_lists_its_own_stages_and_the_launcher_adds_the_others()
    {
        var p = Share(Mixed, [L("London_P"), L("Stages/New_P")], daily: true, failed: false);
        Assert.Equal(Sharing.StagesListed, p.Sharing);
        Assert.Equal(["Pack_P", "Stages/Mine_P", "Cars/Car_3000_P"], Ids(p));
        Assert.Equal([Cars], p.Found[0].Tables); // its car is still the launcher's to merge
        Assert.Equal(["Stages/New_P"], p.Levels.Select(l => l.Mod.Id));
        Assert.Equal(7, p.All.Count);            // still known, so that two copies of a table are never read together
        // over every car mod, under ACR Daily's car list
        Assert.InRange(PakOrder(p.Stem), PakOrder("Car_3000_P") + 1, PakOrder("zz_acrdaily_carlist_9000_P") - 1);
    }

    [Fact]
    public void When_its_list_cant_be_made_the_launcher_holds_every_stage()
    {
        var p = Share(Mixed, [L("London_P")], daily: true, failed: true);
        Assert.Equal(Sharing.Split, p.Sharing);
        Assert.Equal(["London_P", "Pack_P", "Stages/Mine_P", "Cars/Car_3000_P"], Ids(p));
        Assert.Equal([Tracks, Cars], p.Found[1].Tables);
        Assert.Single(p.Levels);
        // one stage mod needs no list: only its car list failed
        Assert.Equal(Sharing.StagesListed, Share([T("London_P", Tracks), T("Cars/Car_P", Cars)], [L("London_P")], daily: true, failed: true).Sharing);
    }

    [Fact]
    public void The_paks_load_around_acr_dailys_stage_list()
    {
        Assert.True(PakOrder(StagePak) < PakOrder("zz_acrdaily_stagelist_999_P"));
        Assert.True(IsOwn(Pak(StagePak)));
        Assert.NotEqual(StagePak, StemAfter([T("a_997_P", Cars)])); // never the stage pak's name for the other one
        // a stage mod over ACR Daily's list hides it anyway: one pak over everything but its car list, and nothing of its read
        var p = Share([.. Mixed, T("Stages/High_1200_P", Tracks)], [], daily: true, failed: false);
        Assert.Equal(Sharing.None, p.Sharing);
        Assert.Equal(5, p.Found.Count);
        Assert.DoesNotContain(p.Found, t => t.Mod.Name.StartsWith("zz_acrdaily_") || t.Mod.Name.Contains("Stagegen"));
        Assert.InRange(PakOrder(p.Stem), PakOrder("Car_3000_P") + 1, PakOrder("zz_acrdaily_carlist_9000_P") - 1);
        var low = Share([T("Stages/High_998_P", Tracks), T("zz_acrdaily_stagelist_999_P", Tracks)], [], daily: true, failed: false);
        Assert.True(PakOrder(low.Stem) > PakOrder("zz_acrdaily_stagelist_999_P"));
    }

    [Fact]
    public void The_stage_pak_is_replaced_only_when_it_changed()
    {
        using var f = new FakeGame();
        string In(string ext) => Path.Combine(f.Game.ModsDir, StagePak + ext);
        string Build(string content)
        {
            var dir = Path.Combine(f.Root, "work", "built");
            foreach (var e in PakSet.Extensions) f.Write(Path.Combine(dir, StagePak + e), content);
            return dir;
        }
        f.Write(In(".utoc.acrdaily-off"), "parked");
        Assert.True(TableMerge.InstallStagePak(f.Game, Build("1")));
        Assert.False(File.Exists(In(".utoc.acrdaily-off")));
        var old = DateTime.UtcNow.AddDays(-1);
        File.SetLastWriteTimeUtc(In(".utoc"), old);
        Assert.False(TableMerge.InstallStagePak(f.Game, Build("1")));
        Assert.Equal(old, File.GetLastWriteTimeUtc(In(".utoc"))); // the same file: ACR Daily's list stays up to date
        Assert.True(TableMerge.InstallStagePak(f.Game, Build("2")));
        Assert.Equal("2", File.ReadAllText(In(".ucas")));
        Assert.True(TableMerge.InstallStagePak(f.Game, null));
        Assert.Empty(Directory.EnumerateFiles(f.Game.ModsDir, StagePak + "*"));
        Assert.False(TableMerge.InstallStagePak(f.Game, null));
    }

    static string App(FakeGame f, string flag = "--rebuild-lists")
    {
        var exe = Path.Combine(f.Root, "ACR-Daily.exe");
        f.Write(exe, "x");
        var file = Path.Combine(f.Root, "app.json");
        f.Write(file, new System.Text.Json.Nodes.JsonObject { ["exe"] = exe, ["version"] = "0.2.31.6", ["rebuildLists"] = flag }.ToJsonString());
        AcrDaily.TestAppFile.Value = file;
        return exe;
    }

    [Fact]
    public void Only_an_acr_daily_that_knows_the_command_is_asked()
    {
        using var f = new FakeGame();
        AcrDaily.TestAppFile.Value = Path.Combine(f.Root, "none.json");
        Assert.Null(AcrDaily.Find());
        var exe = App(f);
        Assert.Equal(exe, AcrDaily.Find()!.Exe);
        File.Delete(exe);                       // taken off this PC
        Assert.Null(AcrDaily.Find());
        App(f, "--something-else");
        Assert.Null(AcrDaily.Find());
        f.Write(AcrDaily.TestAppFile.Value!, "{ not json");
        Assert.Null(AcrDaily.Find());
    }

    [Fact]
    public async Task Acr_daily_is_asked_only_after_something_changed()
    {
        using var f = new FakeGame();
        App(f);
        int asked = 0;
        var says = AcrDaily.Answer.Busy;
        AcrDaily.TestRebuild.Value = () => { asked++; return says; };
        Assert.NotNull(AcrDaily.ListsDue(f.Game));
        Assert.True((await DailyLists.UpdateAsync(f.Game, null, default)).Busy);
        Assert.NotNull(AcrDaily.ListsDue(f.Game)); // no answer: asked again
        says = AcrDaily.Answer.Right;
        Assert.False((await DailyLists.UpdateAsync(f.Game, null, default)).Busy);
        Assert.Null(AcrDaily.ListsDue(f.Game));
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Stages"), "New_P");
        Assert.NotNull(AcrDaily.ListsDue(f.Game));
        Assert.Equal(2, asked);
        Assert.False(AcrDaily.ListsFailed(f.Game));
    }

    [Fact]
    public void A_failed_list_counts_only_while_none_is_in_the_game()
    {
        using var f = new FakeGame();
        App(f);
        AcrDaily.Record(f.Game, AcrDaily.Find()!, AcrDaily.Answer.Failed);
        Assert.True(AcrDaily.ListsFailed(f.Game));
        f.IoStoreSet(f.Game.ModsDir, "zz_acrdaily_stagelist_999_P");
        Assert.False(AcrDaily.ListsFailed(f.Game));
        Assert.Equal(Sharing.StagesListed, Plan(f.Game, []).Sharing);
    }
}
