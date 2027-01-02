using System.Net;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class AuditToolsTests
{
    // --- Mod presentation: the author's variants when the road is read from the finished stage mod ---

    static StageRoadLine MapRoad() => StageRoadLine.FromGeo([new(44, 7), new(44.01, 7.02), new(44.03, 7.02)]);

    /// <summary>The same road as a level has it: another zero point, and one route per direction.</summary>
    static List<StageRoadLine> ModRoads()
    {
        var m = MapRoad();
        var pts = Enumerable.Range(0, m.Count).Select(m.At).Select(p => (X: p.X + 5000, Y: p.Y - 3000, Z: p.Z + 12)).ToList();
        static StageRoadLine Line(IEnumerable<(double X, double Y, double Z)> all) => new() { Xyz = all.SelectMany(p => new[] { p.X, p.Y, p.Z }).ToArray() };
        return [Line(pts), Line(Enumerable.Reverse(pts))];
    }

    static PresentationProject FromMap() => new()
    {
        Name = "X", Roads = [MapRoad()],
        Variants =
        [
            new() { Id = "Reverse", Name = "Up", Reverse = true, Weather = "Wales" },
            new() { Id = "Forward", Name = "Down", Difficulty = 7, Tyres = "GravelOnly" },
            new() { Id = "Variant3", Name = "Short", FromKm = 0.5, ToKm = 1 },
        ],
    };

    [Fact]
    public void TheVariantsOfAMapRoadAreKnownAgainInTheStageMod()
    {
        var p = FromMap();
        var (up, down, small) = (p.Variants[0], p.Variants[1], p.Variants[2]);
        for (var again = 0; again < 2; again++) // and when the mod is read a second time
        {
            p.TakeRoutes(ModRoads(), ["Full Forward", "Full Reverse"], "Stage");
            Assert.Equal(new[] { down, up, small }, p.Variants);
        }
        Assert.Equal(("Forward", "Down", 7, "GravelOnly", 0, false), (down.Id, down.Name, down.Difficulty, down.Tyres, down.Road, down.Reverse));
        Assert.Equal(("Reverse", "Up", "Wales", 1, false), (up.Id, up.Name, up.Weather, up.Road, up.Reverse));
        Assert.Equal((0, 0.5, 1.0), (small.Road, small.FromKm, small.ToKm)); // none of the routes: kept as it is
    }

    [Fact]
    public void AnIdThatMatchesComesFirst()
    {
        var p = FromMap();
        p.Variants[2].Id = "FullForward";
        var small = p.Variants[2];
        p.TakeRoutes(ModRoads(), ["Full Forward", "Full Reverse"], "Stage");
        Assert.Same(small, p.Variants[0]);
        Assert.Equal((0.0, 0.0), (small.FromKm, small.ToKm));
        Assert.Equal(3, p.Variants.Count);
    }

    [Fact]
    public void NewRoutesGetNamesAndIdsOfTheirOwn()
    {
        var p = new PresentationProject { Name = "X" };
        p.TakeRoutes(ModRoads(), ["Cut 1", "Cut-1"], "Stage");
        Assert.Equal(["Cut 1", "Cut-1"], p.Variants.Select(v => v.Name));
        Assert.Equal(["Stage - Cut 1", "Stage - Cut-1"], p.Variants.Select(v => v.StageName));
        Assert.Equal(2, p.Variants.Select(v => v.Id).Distinct().Count()); // their pictures are named after it
    }

    // --- a map server that never answers ---

    sealed class Server(Func<HttpRequestMessage, HttpResponseMessage> answer) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) => Task.FromResult(answer(r));
    }

    static MapServices Silent(Action onAsk) => new(["routing = http://r", "places = http://p", "heights = http://h"], new Server(r =>
    {
        if (r.RequestUri!.AbsolutePath == "/route")
            return new(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"trip":{"legs":[{"shape":"SHAPE"}]}}""".Replace("SHAPE", MapServices.Encode([new(44, 7), new(44.01, 7.02)]).Replace("\\", "\\\\"))),
            };
        onAsk();
        throw new TaskCanceledException("timeout");
    }), TimeSpan.Zero);

    [Fact]
    public async Task ASilentServerDoesNotCostTheRoad()
    {
        var p = new PresentationProject { Name = "X", From = "Typed", Country = "France" };
        var notes = await RoadFinder.FillAsync(p, Silent(() => { }), MapLinks.Read("44,7\n44.01,7.02"), 0, _ => { }, default);
        Assert.Equal(3, notes.Count); // surface, heights, places
        Assert.Single(p.Roads);
        Assert.Equal(("Typed", "France"), (p.From, p.Country));
    }

    [Fact]
    public async Task StopStillStops()
    {
        using var stop = new CancellationTokenSource();
        var p = new PresentationProject { Name = "X" };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            RoadFinder.FillAsync(p, Silent(stop.Cancel), MapLinks.Read("44,7\n44.01,7.02"), 0, _ => { }, stop.Token));
        Assert.Empty(p.Roads);
    }

    // --- pacenote layouts ---

    [Fact]
    public void ALayoutIsNotSavedOverAnother()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-tests-" + Guid.NewGuid().ToString("N"));
        const string table = "/Game/Data/Pacenote/Tables/DT_PacenoteX";
        try
        {
            PacenoteEdits.Save(new PacenoteEdit { Table = table, Name = "a_b" }, dir);
            PacenoteEdits.Save(new PacenoteEdit { Table = table, Name = "" }, dir);
            Assert.Null(PacenoteEdits.InTheWay(table, "new", null, dir));
            Assert.Null(PacenoteEdits.InTheWay(table, "A_B", "a_b", dir)); // the open one
            Assert.Equal("a_b", PacenoteEdits.InTheWay(table, "a_b", "new", dir)?.Name);
            Assert.Equal("a_b", PacenoteEdits.InTheWay(table, "a/b", null, dir)?.Name); // the same file
            Assert.Equal("a_b", PacenoteEdits.InTheWay(table, "a/b", "a_b", dir)?.Name);
            Assert.Equal("", PacenoteEdits.InTheWay(table, "", null, dir)?.Name); // the game's notes over "My notes"
        }
        finally { if (Directory.Exists(dir)) Directory.Delete(dir, true); }
    }
}
