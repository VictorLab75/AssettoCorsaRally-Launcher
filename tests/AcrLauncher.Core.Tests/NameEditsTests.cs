using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The user's own names for cars, brands, classes and stages (launcher only).</summary>
public class NameEditsTests
{
    static CarEntry Car(string row, string brand, string cls, int order) =>
        new(row, row + " name", brand, cls, 2000, ContentSource.Stock, []) { ManufacturerName = brand + " name", ClassName = cls + " name", ClassOrder = order };
    static StageEntry Stage(string row, string track, string location, params ContentImage[] images) =>
        new(row, row, row + " name", track, track + " name", 5, "", ContentSource.Stock, images) { LocationRow = location, LocationName = location + " name", CountryName = "France" };
    static ContentImage Flag(string path) => new("Flag", path, ContentSource.Stock);

    [Fact]
    public void Shared_names_reach_every_car_and_one_car_can_differ()
    {
        var names = new Dictionary<string, string>();
        CarEntry[] cars = [Car("A", "Protech", "Evo2", 5), Car("B", "Protech", "Evo2", 5), Car("C", "Ford", "Rally2", 2)];
        NameEdits.SetShared(names, NameEdits.Brand("Protech"), NameEdits.CarBrand("A"), " Porsche ", "Protech name", all: true);
        NameEdits.SetShared(names, NameEdits.Class("Evo2"), NameEdits.CarClass("A"), "WRC 2002-2006", "Evo2 name", all: true);
        NameEdits.SetShared(names, NameEdits.Class("Evo2"), NameEdits.CarClass("B"), "Rally2 name", "Evo2 name", all: false);
        var got = NamedContent.Cars(cars, names);
        Assert.Equal(["Porsche", "Porsche", "Ford name"], got.Select(c => c.ManufacturerName));
        Assert.Equal(["WRC 2002-2006", "Rally2 name", "Rally2 name"], got.Select(c => c.ClassName));
        Assert.Equal([5, 2, 2], got.Select(c => c.ClassOrder)); // moved to Rally2: sorts with it
        Assert.Equal(["A", "B", "C"], got.Select(c => c.Row));
        Assert.Equal(["Protech", "Protech", "Ford"], got.Select(c => c.Manufacturer));
    }

    [Theory]
    [InlineData("")]
    [InlineData("  ")]
    [InlineData("Game")]
    public void Empty_or_the_games_name_removes_the_edit(string typed)
    {
        var names = new Dictionary<string, string> { ["car:A"] = "Mine" };
        NameEdits.Set(names, "car:A", typed, "Game");
        Assert.Empty(names);
    }

    [Fact]
    public void One_cars_class_can_go_back_to_the_games_name_under_a_renamed_class()
    {
        var names = new Dictionary<string, string> { [NameEdits.Class("Evo2")] = "WRC" };
        NameEdits.SetShared(names, NameEdits.Class("Evo2"), NameEdits.CarClass("A"), "Evo2 name", "Evo2 name", all: false);
        Assert.Equal("Evo2 name", NamedContent.Cars([Car("A", "x", "Evo2", 1)], names)[0].ClassName);
    }

    [Fact]
    public void Stage_country_covers_the_rally_and_brings_its_flag()
    {
        var names = new Dictionary<string, string> { [NameEdits.Country("Alsace")] = "italy", [NameEdits.Stage("S1")] = "Mine" };
        var flags = new Dictionary<string, ContentImage>(StringComparer.OrdinalIgnoreCase) { ["Italy"] = Flag("it") };
        var a = NamedContent.Stage(Stage("S1", "T1", "Alsace", Flag("fr")), names, flags);
        var b = NamedContent.Stage(Stage("S2", "T2", "Alsace", Flag("fr")), names, flags);
        var other = NamedContent.Stage(Stage("S3", "T3", "Monza", Flag("fr")), names, flags);
        Assert.Equal(("Mine", "italy", "it"), (a.StageName, a.CountryName, a.Images.Single().AssetPath));
        Assert.Equal(("S2 name", "italy"), (b.StageName, b.CountryName));
        Assert.Equal(("France", "fr"), (other.CountryName, other.Images.Single().AssetPath));
        names[NameEdits.Country("Alsace")] = "Atlantis"; // no such flag in the game: none, never France's
        Assert.Empty(NamedContent.Stage(Stage("S1", "T1", "Alsace", Flag("fr")), names, flags).Images);
    }

    [Fact]
    public void A_stage_without_a_rally_keeps_its_country_under_its_main_stage()
    {
        var names = new Dictionary<string, string> { [NameEdits.Country("Test")] = "Italy" };
        Assert.Equal("Italy", NamedContent.Stage(Stage("S", "Test", ""), names, new Dictionary<string, ContentImage>()).CountryName);
        Assert.Equal("France", NamedContent.Stage(Stage("S", "Other", ""), names, new Dictionary<string, ContentImage>()).CountryName);
    }

    [Fact]
    public void A_livery_is_renamed_for_its_car_only()
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        NameEdits.Set(names, NameEdits.Livery("AlpineA110", "usergen_test3"), " Monte 73 ", "test3");
        Assert.Equal("Monte 73", NameEdits.Get(names, NameEdits.Livery("alpinea110", "usergen_test3"), "test3"));
        Assert.Equal("test3", NameEdits.Get(names, NameEdits.Livery("LanciaDelta", "usergen_test3"), "test3"));
        NameEdits.Set(names, NameEdits.Livery("AlpineA110", "usergen_test3"), "", "test3"); // emptied: the folder's name again
        Assert.Empty(names);
    }

    [Fact]
    public void Names_survive_the_settings_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-names-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            var s = LauncherSettings.Load(path);
            s.Names["Car:A"] = "Mine";
            s.Save();
            Assert.Equal("Mine", LauncherSettings.Load(path).Names["car:a"]);
            File.WriteAllText(path, "{\"Names\": null}");
            Assert.Empty(LauncherSettings.Load(path).Names);
        }
        finally { File.Delete(path); }
    }
}
