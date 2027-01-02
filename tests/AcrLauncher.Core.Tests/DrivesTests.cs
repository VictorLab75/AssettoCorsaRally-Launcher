using System.Net;

namespace AcrLauncher.Core.Tests;

public class DrivesTests
{
    [Fact]
    public void Room_is_asked_of_the_folder_not_of_the_root_on_Linux()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.Equal(dir, Drives.NameOf(Path.Combine(dir, "not", "yet"), windows: false)); // the nearest one there
            Assert.Equal(Path.GetPathRoot(dir), Drives.NameOf(dir, windows: true));
            Assert.True(Drives.Of(dir).AvailableFreeSpace > 0);
        }
        finally { Directory.Delete(dir, true); }
    }

    sealed class NoHost(string host) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct) =>
            throw new HttpRequestException(HttpRequestError.NameResolutionError, $"No such host is known. ({host}:443)");
    }

    [Fact]
    public async Task An_address_that_sends_on_to_nowhere_is_told_from_a_lost_connection()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Task<string?> Get(string host) => Downloads.GetAsync("https://www.example.com/mod/a.zip", Path.Combine(dir, "a.zip"), 10, "00", null, default, new NoHost(host));
            Assert.Equal(Downloads.BadAddress, await Get("cdn-host"));
            Assert.StartsWith("download failed: ", await Get("www.example.com")); // no internet: the player's side
        }
        finally { Directory.Delete(dir, true); }
    }
}
