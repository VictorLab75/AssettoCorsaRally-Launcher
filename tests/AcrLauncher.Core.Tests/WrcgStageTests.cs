using AcrLauncher.Content;
using Xunit;

namespace AcrLauncher.Core.Tests;

/// <summary>Stages imported from WRC Generations: their country and name read from the level's name.</summary>
public class WrcgStageTests
{
    [Theory]
    [InlineData("WrcgTkSS2", "Turkey", "Turkey SS2")]
    [InlineData("WrcgTkTKShort01", "Turkey", "Turkey Short 1")]
    [InlineData("WrcgFiFI2Short01", "FinlAnd", "Finland Short 1")]
    [InlineData("WrcgJpSS1Night", "Japan", "Japan SS1 Night")]
    [InlineData("WrcgArFernetBranca", "Argentina", "Argentina Fernet Branca")]
    [InlineData("WrcgMxAutodromoLeon", "Mexico", "Mexico Autodromo Leon")]
    [InlineData("WrcgMcSS3", "Monaco", "Monte Carlo SS3")]
    [InlineData("WrcgNzES2", "NewZealand", "New Zealand ES2")]
    [InlineData("WrcgItSRShort01", "Italy", "Italy SR Short 1")]
    public void Country_and_name_come_from_the_level(string level, string country, string name)
    {
        var w = StageEntries.Wrcg(level);
        Assert.NotNull(w);
        Assert.Equal(country, w.Value.Country.Country);
        Assert.Equal(name, StageEntries.WrcgName(w.Value.Country, w.Value.Stage));
    }

    [Theory]
    [InlineData("WrcgZZStage")]   // unknown country code
    [InlineData("Wrcg")]
    [InlineData("MonteCarloS1Bollene")]
    [InlineData("wrcgTkSS2")]
    public void Other_levels_are_not_wrcg(string level) => Assert.Null(StageEntries.Wrcg(level));

    [Fact]
    public void Every_country_is_a_row_of_the_games_countries_and_codes_are_unique()
    {
        // DT_Countries spells a few with a capital A ("FinlAnd", "PolAnd")
        Assert.Equal(StageEntries.WrcgCountries.Length, StageEntries.WrcgCountries.Select(c => c.Code).Distinct().Count());
        Assert.All(StageEntries.WrcgCountries, c => Assert.Matches("^[A-Z][a-z]$", c.Code));
        Assert.True(StageEntries.Made("AcrLauncherWrcgTk"));
        Assert.True(StageEntries.Made(StageEntries.Location));
        Assert.False(StageEntries.Made("Greece"));
    }
}
