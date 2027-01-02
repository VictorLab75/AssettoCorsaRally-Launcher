using System.Net;
using System.Text.Json;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>What the launcher says to the Mod library's server, and what it makes of the answers.</summary>
public class ModLibraryServiceTests
{
    sealed class Fake(HttpStatusCode code, string answer) : HttpMessageHandler
    {
        public string? Url, Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            Url = r.RequestUri!.AbsoluteUri;
            Body = r.Content == null ? null : await r.Content.ReadAsStringAsync(ct);
            return new(code) { Content = new StringContent(answer) };
        }
    }
    const string Service = "https://lib.example.org/";

    [Fact]
    public async Task Vote_gives_the_new_average_and_a_refusal_is_said()
    {
        var f = new Fake(HttpStatusCode.OK, "{\"average\":3.5,\"votes\":2}");
        var voter = ModLibraryService.NewVoter();
        Assert.Matches("^[0-9a-f]{32}$", voter);
        var (r, e) = await ModLibraryService.VoteAsync(Service, new() { Mod = "a", Voter = voter, Stars = 4 }, default, f);
        Assert.Null(e);
        Assert.Equal((3.5, 2), (r!.Average, r.Votes));
        foreach (var code in new[] { HttpStatusCode.TooManyRequests, HttpStatusCode.InternalServerError })
        {
            (r, e) = await ModLibraryService.VoteAsync(Service, new(), default, new Fake(code, "{}"));
            Assert.Null(r);
            Assert.False(string.IsNullOrEmpty(e));
        }
    }

    [Fact]
    public async Task Ratings_are_read_and_a_bad_answer_is_no_ratings()
    {
        var all = await ModLibraryService.RatingsAsync(Service, default, new Fake(HttpStatusCode.OK, "{\"ratings\":{\"x\":{\"average\":4,\"votes\":1}}}"));
        Assert.Equal(4, all!["X"].Average);
        Assert.Null(await ModLibraryService.RatingsAsync(Service, default, new Fake(HttpStatusCode.OK, "<html>")));
        Assert.Null(await ModLibraryService.RatingsAsync(Service, default, new Fake(HttpStatusCode.NotFound, "")));
        Assert.Null(await ModLibraryService.RatingsAsync(null, default));
    }

    [Theory]
    [InlineData("https://a.b", true)]
    [InlineData("http://127.0.0.1:8798", true)]
    [InlineData("http://a.b", false)]
    [InlineData("", false)]
    [InlineData(null, false)]
    public async Task Only_a_safe_address_is_used(string? service, bool ok)
    {
        Assert.Equal(ok, ModLibraryService.Address(service, "v1/vote") != null);
        if (!ok) Assert.NotNull((await ModLibraryService.VoteAsync(service, new(), default)).Error);
    }
}
