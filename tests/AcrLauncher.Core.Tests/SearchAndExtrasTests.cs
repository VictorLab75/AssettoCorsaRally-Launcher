using AcrLauncher.Content;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class SearchAndExtrasTests
{
    [Theory]
    [InlineData("Citroën Xsara WRC · WRC · 2003", "citroen wrc", true)]
    [InlineData("Citroën Xsara WRC", "wrc xsa", true)]
    [InlineData("Citroën Xsara WRC", "xsara kit", false)]
    [InlineData("Citroën Xsara WRC", "  ", true)]
    public void A_search_finds_every_word_whatever_its_case_and_accents(string text, string query, bool found) =>
        Assert.Equal(found, TextSearch.Matches(text, query));

    [Fact]
    public void The_best_match_comes_first()
    {
        Assert.Equal(0, TextSearch.Rank("Peugeot 206 WRC", "", "peug"));
        Assert.Equal(1, TextSearch.Rank("Peugeot 206 WRC", "", "206"));
        Assert.Equal(2, TextSearch.Rank("Peugeot 206 WRC", "", "geot"));
        Assert.Equal(3, TextSearch.Rank("Peugeot 206 WRC", "Group A", "group"));
        Assert.Null(TextSearch.Rank("Peugeot 206 WRC", "Group A", "ford"));
    }

    [Theory]
    [InlineData("206 WRC", "Peugeot", "Peugeot 206 WRC")]
    [InlineData("Xsara WRC", "Citroën", "Citroën Xsara WRC")]
    [InlineData("CITROEN C4 WRC", "Citroën", "CITROEN C4 WRC")]
    [InlineData("LF Toyota GR Yaris", "Toyota", "LF Toyota GR Yaris")]
    [InlineData("Toyota GR Yaris - Recce", "Ford", "Toyota GR Yaris - Recce")]
    [InlineData("VW Polo GTI R5", "Volkswagen", "Volkswagen Polo GTI R5")]
    [InlineData("Mini Cooper S", "Mini", "Mini Cooper S")]
    [InlineData("Fordham Special", "Ford", "Ford Fordham Special")]
    [InlineData("131 Abarth", "", "131 Abarth")]
    public void The_manufacturer_is_in_front_of_the_model_once(string name, string brand, string full) =>
        Assert.Equal(full, NamedContent.FullName(name, brand, ["Peugeot", "Citroën", "Toyota", "Ford", "Volkswagen", "Mini"]));

    static void Ue4ss(FakeGame f, params string[] on)
    {
        var dir = f.Game.Ue4ssModsDir;
        foreach (var m in on.Append("FreeCam"))
        {
            Directory.CreateDirectory(Path.Combine(dir, m, "Scripts"));
            File.WriteAllText(Path.Combine(dir, m, "Scripts", "main.lua"), "-- " + m);
        }
        File.WriteAllLines(Ue4ssMods.ModsTxt(f.Game), on.Select(m => m + " : 1").Append("Keybinds : 1"));
    }

    static bool Enabled(FakeGame f) =>
        Ue4ssMods.ReadModsTxt(Ue4ssMods.ModsTxt(f.Game)).TryGetValue(Extras.ModName, out var on) && on;
    static string[] Config(FakeGame f) =>
        File.ReadAllLines(Path.Combine(Extras.ModDir(f.Game), "extras.txt")).Where(l => !l.StartsWith('#')).ToArray();

    [Fact]
    public void The_extras_are_installed_with_the_first_one_on_and_stay_out_of_the_mod_list()
    {
        using var f = new FakeGame();
        Ue4ss(f);
        var s = new LauncherSettings();
        Extras.Apply(f.Game, s);
        Assert.False(Directory.Exists(Extras.ModDir(f.Game))); // nothing on: nothing in the game

        s.ExtraSkipTitles = s.ExtraFreeCamera = true;
        Extras.Apply(f.Game, s);
        Assert.True(Enabled(f));
        Assert.Equal(["skip_titles=1", "free_camera=1"], Config(f));
        Assert.True(File.Exists(Path.Combine(Extras.ModDir(f.Game), "Scripts", "main.lua")));
        Assert.DoesNotContain(Ue4ssMods.List(f.Game), m => m.Name == Extras.ModName);
        Assert.Contains(ModKeys.Load(Extras.ModDir(f.Game), "x")!.Actions, a => a.Id == "camera_mode" && a.Default == "F4");

        // the player's keys stay when the launcher brings a newer version
        File.WriteAllText(Path.Combine(Extras.ModDir(f.Game), ModKeys.UserFile), "camera_mode = F2");
        File.WriteAllText(Path.Combine(Extras.ModDir(f.Game), "Scripts", "main.lua"), "-- old");
        Extras.Apply(f.Game, s);
        Assert.NotEqual("-- old", File.ReadAllText(Path.Combine(Extras.ModDir(f.Game), "Scripts", "main.lua")));
        Assert.Equal("F2", ModKeys.Load(Extras.ModDir(f.Game), "x")!.Actions.Single(a => a.Id == "camera_mode").User);

        s.ExtraSkipTitles = s.ExtraFreeCamera = false;
        Extras.Apply(f.Game, s);
        Assert.False(Enabled(f));
        Assert.Empty(Config(f));
    }

    [Fact]
    public void The_free_camera_gives_way_to_the_players_FreeCam_mod()
    {
        using var f = new FakeGame();
        Ue4ss(f, "FreeCam");
        var s = new LauncherSettings { ExtraFreeCamera = true };
        Extras.Apply(f.Game, s);
        Assert.Empty(Extras.Wanted(s, f.Game));
        Assert.False(Directory.Exists(Extras.ModDir(f.Game)));
        Ue4ssMods.SetEnabled(f.Game, "FreeCam", false);
        Extras.Apply(f.Game, s);
        Assert.Equal(["free_camera=1"], Config(f));
        Assert.True(Enabled(f));
    }
}
