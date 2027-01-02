using AcrLauncher.Content;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>Copying a full version's pacenotes onto a part of it that starts and ends partway along the same road.</summary>
public class PacenoteCopyTests
{
    static PacenoteCall C(double at, double len, string words) => new() { DistanceM = (float)at, LengthM = (float)len, Tokens = [.. words.Split(' ')] };
    /// <summary>A straight road; its distances start at from (metres of the full road).</summary>
    static StageRoad Road(double from, double length) => new() { Points = [.. Enumerable.Range(0, (int)(length / 10) + 1).Select(i => new[] { (float)(from + i * 10), 0f, 0f, i * 10f })] };

    // the full road: 2000 m, a call every 100 m; the part is driven from 500 to 1500 m of it
    static readonly StageRoad Full = Road(0, 2200), Part = Road(500, 1700);
    static List<PacenoteCall> FullGame() =>
        [.. Enumerable.Range(1, 18).Select(i => C(i * 100, 40, $"Left{i} Long")), C(1900, 8, "Finish Into Right4"), C(1908, 180, "Pause0.5s StopAtMarshals")];
    /// <summary>Its own start call at 90 (590 on the full road), the full road's calls 7 to 14, its own Finish and Stop.</summary>
    static List<PacenoteCall> PartGame(string word) =>
        [C(90, 60, "Right5 AroundBale"), .. Enumerable.Range(7, 8).Select(i => C(i * 100 - 500 + 2, 41, $"{word}{i} Long")), C(990, 6, "Over Finish"), C(996, 180, "Pause0.5s StopAtMarshals")];

    static void Check(List<PacenoteCall>? r, List<PacenoteCall> game)
    {
        Assert.NotNull(r);
        Assert.Equal("Right5 AroundBale", string.Join(' ', r[0].Tokens));
        Assert.Equal(["Over", "Finish"], r[^2].Tokens);
        Assert.Equal((game[^2].DistanceM, game[^1].DistanceM), (r[^2].DistanceM, r[^1].DistanceM));
        Assert.All(r.SkipLast(2), c => Assert.True(c.DistanceM < 989 && !c.Tokens.Contains("Finish")));
        Assert.True(r[1].DistanceM > 190); // the corner of its own start call is not said twice
        Assert.Contains(r, c => c.Tokens.SequenceEqual(["Edited"]));
        Assert.Equal(11, r.Count);
    }

    [Theory]
    [InlineData("Left")] // the game says the same on both: placed by the matching calls
    [InlineData("Kink")] // other words: placed by the road
    public void A_part_keeps_its_own_start_and_finish(string word)
    {
        var game = PartGame(word);
        var notes = FullGame();
        notes[9].Tokens = ["Edited"];
        notes.Insert(6, C(605, 10, "Right6")); // the full road's say on the part's start corner
        Check(PacenoteCopy.Apply(Full, notes, FullGame(), Part, game, game, out _), game);

        // over notes an older launcher made: finish lost, calls of the road past the line
        var bad = game.Take(9).Append(C(1050, 40, "Left15 Long")).Append(C(1150, 40, "Left16 Long")).ToList();
        Check(PacenoteCopy.Apply(Full, notes, FullGame(), Part, bad, game, out _), game);
    }

    [Fact]
    public void Calls_that_were_not_edited_land_on_the_games_own_spots()
    {
        var game = PartGame("Left");
        var r = PacenoteCopy.Apply(Full, FullGame(), FullGame(), Part, game, game, out var copied)!;
        Assert.Equal(8, copied);
        Assert.Equal(game.Select(c => (c.DistanceM, c.LengthM)), r.Select(c => (c.DistanceM, c.LengthM)));
    }

    [Fact]
    public void The_first_call_is_copied_when_both_start_at_the_same_place()
    {
        foreach (var word in new[] { "Left", "Kink" })
        {
            var game = Enumerable.Range(1, 8).Select(i => C(i * 100, 40, $"{word}{i} Long")).Append(C(890, 6, "Over Finish")).ToList();
            var notes = FullGame();
            notes[0].Tokens = ["Edited"];
            var r = PacenoteCopy.Apply(Full, notes, FullGame(), Road(0, 1500), game, game, out _)!;
            Assert.Equal(["Edited"], r[0].Tokens);
            Assert.Equal(9, r.Count);
        }
    }

    [Fact]
    public void The_other_direction_shares_nothing()
    {
        var back = new StageRoad { Points = [.. Enumerable.Range(0, 171).Select(i => new[] { 2200f - i * 10, 0f, 0f, i * 10f })] };
        Assert.Null(PacenoteCopy.Apply(Full, FullGame(), FullGame(), back, PartGame("Left"), PartGame("Left"), out _));
    }
}
