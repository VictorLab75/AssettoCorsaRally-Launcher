using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class PacenotePakTests
{
    [Theory]
    [InlineData("semetin_30_P")]
    [InlineData("tramosmenu_41_P")]
    [InlineData("biskupice_31_P")]
    public void PacenotesLoadAfterAModdedStage(string mod) =>
        Assert.True(TableMods.PakOrder(PacenoteEdits.Stem) > TableMods.PakOrder(mod));
}
