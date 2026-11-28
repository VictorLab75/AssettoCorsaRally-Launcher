using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

public class CarUpdateTests
{
    static Dictionary<string, string> D(params (string K, string V)[] kv) => kv.ToDictionary(x => x.K, x => x.V);

    [Fact]
    public void The_source_is_the_stock_car_with_most_settings_alike()
    {
        var mod = D(("MassKG", "1002"), ("SteerData.SteerLock", "270"), ("SteerData.CFactor", "0.0756"), ("FFBMultiplier", "0.0095"), ("TorsionalRigidity", "32000"));
        var stock = new Dictionary<string, Dictionary<string, string>>
        {
            ["/Game/A"] = D(("MassKG", "1097.42"), ("SteerData.SteerLock", "270"), ("SteerData.CFactor", "0.0756"), ("FFBMultiplier", "0.0095"), ("TorsionalRigidity", "32000")),
            ["/Game/B"] = D(("MassKG", "900"), ("SteerData.SteerLock", "270"), ("SteerData.CFactor", "0.05"), ("FFBMultiplier", "0.013"), ("TorsionalRigidity", "25000")),
        };
        var s = CarUpdate.FindSource(mod, stock)!;
        Assert.Equal("/Game/A", s.Car);
        Assert.True(CarUpdate.Clear(s));
    }

    [Fact]
    public void Two_stock_cars_alike_are_not_told_apart()
    {
        var mod = D(("X", "1"), ("Y", "2"), ("Z", "3"));
        var stock = new Dictionary<string, Dictionary<string, string>> { ["/Game/A"] = D(("X", "1"), ("Y", "2"), ("Z", "3")), ["/Game/B"] = D(("X", "1"), ("Y", "2"), ("Z", "3")) };
        Assert.False(CarUpdate.Clear(CarUpdate.FindSource(mod, stock)!));
    }

    [Fact]
    public void A_dump_flattens_settings_and_skips_references()
    {
        const string json = """
        [{"Type":"AcrCarData","Name":"DA_X","Properties":{
          "MassKG":1097.42,"UseAltInertiaDef":true,"ScreenName":"X",
          "SteerData":{"SteerLock":270.0,"PowersteeringModel":{"A":1.028}},
          "DefaultCompound":{"Table":"TireCompounds","Row":"TarmacSoft"},
          "CarAvatarClass":{"ObjectName":"BC_X","ObjectPath":"/Game/X.0"},
          "Wheels":[1,2]}},
         {"Type":"Other","Name":"Y","Properties":{"A":1}}]
        """;
        var (name, v) = Assert.Single(StockCars.FromExportsJson(json));
        Assert.Equal("DA_X", name);
        Assert.Equal("1097.42", v["MassKG"]);
        Assert.Equal("true", v["UseAltInertiaDef"]);
        Assert.Equal("270", v["SteerData.SteerLock"]);
        Assert.Equal("1.028", v["SteerData.PowersteeringModel.A"]);
        Assert.Equal("TarmacSoft", v["DefaultCompound.Row"]);
        Assert.Equal("2", v["Wheels[1]"]);
        Assert.DoesNotContain(v.Keys, k => k.StartsWith("CarAvatarClass"));
    }
}
