using AcrLauncher.Content;
using Xunit;

namespace AcrLauncher.Core.Tests;

public class DrivingAidsTests
{
    static GameOptionDef Def(string target, string path, string? gameDefault) =>
        new("K", "Page", "Label", "", target, path, OptionKind.Enum, [new("0", "Manual"), new("1", "Automatic")]) { Default = gameDefault };

    /// <summary>Quick launch used to start the driving aids at the game's defaults and send them: each one put the
    /// gearbox back to automatic, whatever the player had set in the game.</summary>
    [Fact]
    public void Driving_aids_start_at_the_players_own_setting_never_a_default()
    {
        var read = new Dictionary<string, string> { ["DrivingAids|Transmission"] = "1", ["RaceOptions|Penalty"] = "1" };
        Assert.Null(Def("DrivingAids", "Transmission", null).StartValue(read));
        Assert.Null(Def("DrivingAids", "Transmission", "1").StartValue(read));
        Assert.Equal("1", Def("RaceOptions", "Penalty", null).StartValue(read));
        Assert.Equal("0", Def("RaceOptions", "Penalty", "0").StartValue(read));
        Assert.Null(Def("RaceOptions", "Other", null).StartValue(read));
    }
}
