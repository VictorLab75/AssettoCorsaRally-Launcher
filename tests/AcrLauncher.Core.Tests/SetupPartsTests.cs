using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The parts a setup can be given: discs by wheel, calipers by disc, pads by caliper.</summary>
public class SetupPartsTests
{
    static SetupOption O(string raw, string name) => new(raw, name);

    static SetupLabels Labels()
    {
        var l = new SetupLabels();
        var r = new CarSetupRanges();
        r.Lists["Gearbox.GearboxMain.GearsSet"] = [O("(GearsSets:A)", "1"), O("(GearsSets:B)", "2")];
        r.SurfaceLists["Gravel"] = new(StringComparer.OrdinalIgnoreCase) { ["Gearbox.GearboxMain.GearsSet"] = [O("(GearsSets:B)", "2")] };
        r.Discs["Tarmac"] = new(StringComparer.OrdinalIgnoreCase) { ["Front"] = [O("(Discs:Big)", "376"), O("(Discs:Small)", "310")], ["Rear"] = [O("(Discs:Small)", "310")] };
        l.Ranges["Car"] = r;
        l.PartsFor["(Discs:Big)"] = [O("(Calipers:Six)", "6x34.9")];
        l.PartsFor["(Discs:Small)"] = [O("(Calipers:Four)", "4x38.1"), O("(Calipers:Six)", "6x34.9")];
        l.PartsFor["(Calipers:Six)"] = [O("(Pads:P1_Soft)", "Soft"), O("(Pads:P1_Medium)", "Medium")];
        l.PartsFor["(Calipers:Four)"] = [O("(Pads:P2_Soft)", "Soft"), O("(Pads:P2_Medium)", "Medium")];
        foreach (var o in l.PartsFor.Values.SelectMany(v => v)) l.PartNames[o.Raw] = o.Name;
        return l;
    }

    static readonly Dictionary<string, string> Setup = new()
    {
        ["Brakes.FrontLeft.Disc"] = "(Discs:Small)", ["Brakes.FrontLeft.Caliper"] = "(Calipers:Four)",
        ["Brakes.FrontLeft.PadCompound"] = "(Pads:P2_Medium)",
    };

    [Fact]
    public void Choices_follow_the_wheel_the_disc_and_the_caliper()
    {
        var l = Labels();
        string[] Names(string key, string? surface) => l.OptionsFor("Car", key, surface, Setup.GetValueOrDefault).Select(o => o.Name).ToArray();
        Assert.Equal(["376", "310"], Names("Brakes.FrontLeft.Disc", "Tarmac"));
        Assert.Equal(["310"], Names("Brakes.RearLeft.Disc", "Tarmac"));
        Assert.Empty(Names("Brakes.FrontLeft.Disc", "Snow"));
        Assert.Equal(["4x38.1", "6x34.9"], Names("Brakes.FrontLeft.Caliper", "Tarmac"));
        Assert.Equal(["Soft", "Medium"], Names("Brakes.FrontLeft.PadCompound", "Tarmac"));
        Assert.Equal(["1", "2"], Names("Gearbox.GearboxMain.GearsSet", "Tarmac"));
        Assert.Equal(["2"], Names("Gearbox.GearboxMain.GearsSet", "Gravel"));
        Assert.Empty(l.OptionsFor("Other", "Brakes.FrontLeft.Disc", "Tarmac", Setup.GetValueOrDefault));
    }

    [Fact]
    public void A_new_disc_takes_a_caliper_and_pads_that_fit()
    {
        // the four-piston caliper doesn't fit the big disc; its medium pads give way to the new caliper's medium ones
        Assert.Equal([("Brakes.FrontLeft.Caliper", "(Calipers:Six)"), ("Brakes.FrontLeft.PadCompound", "(Pads:P1_Medium)")],
            Labels().Follow("Brakes.FrontLeft.Disc", "(Discs:Big)", Setup.GetValueOrDefault));
        Assert.Equal([("Brakes.FrontLeft.PadCompound", "(Pads:P1_Medium)")],
            Labels().Follow("Brakes.FrontLeft.Caliper", "(Calipers:Six)", Setup.GetValueOrDefault));
        // what still fits stays, and pads or gears take nothing along
        Assert.Empty(Labels().Follow("Brakes.FrontLeft.Disc", "(Discs:Small)", Setup.GetValueOrDefault));
        Assert.Empty(Labels().Follow("Brakes.FrontLeft.PadCompound", "(Pads:P2_Soft)", Setup.GetValueOrDefault));
        Assert.Empty(Labels().Follow("Gearbox.GearboxMain.GearsSet", "(GearsSets:B)", Setup.GetValueOrDefault));
    }

    [Theory]
    [InlineData("Other.Electronic.TCS", 1)]
    [InlineData("Other.Electronic.ABS", 1)]
    [InlineData("Other.Electronic.ThrottleMap", 1)]
    [InlineData("Other.Electronic.EngineMap", 0)]
    [InlineData("Wheels.FrontLeft.Toe", 0)]
    public void Maps_are_shown_as_the_game_numbers_them(string key, int added) => Assert.Equal(added, SetupLabels.ShownFrom(key));
}
