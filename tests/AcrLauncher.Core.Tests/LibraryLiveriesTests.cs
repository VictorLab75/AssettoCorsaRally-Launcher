using System.IO.Compression;

namespace AcrLauncher.Core.Tests;

public class LibraryLiveriesTests
{
    static string Zip(string dir, string name, params string[] files)
    {
        var path = Path.Combine(dir, name);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var f in files) using (var s = z.CreateEntry(f).Open()) s.WriteByte(1);
        return path;
    }

    [Fact]
    public void A_library_livery_deleted_by_the_player_is_no_longer_there()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string[] cars = ["AlpineA110", "SkodaFabiaRSRally2"];
            var root = Path.Combine(dir, "Liveries");
            string Folder(string car, string name) => Path.Combine(root, car, name);
            var sure = LibraryLiveries.In(Zip(dir, "a.zip", "SkodaFabiaRSRally2/Taylor Gill/livery.json", "SkodaFabiaRSRally2/Taylor Gill/icon.png", "readme.txt"), cars)!;
            Assert.Equal(["SkodaFabiaRSRally2/Taylor Gill"], sure);
            var unsure = LibraryLiveries.In(Zip(dir, "b.zip", "Nice one/livery.json"), cars)!;
            Assert.Equal(["Nice one"], unsure);

            Assert.True(LibraryLiveries.AnyThere(sure, root)); // no liveries folder at all: can't tell
            foreach (var c in cars) Directory.CreateDirectory(Path.Combine(root, c));
            Assert.False(LibraryLiveries.AnyThere(sure, root));
            Directory.CreateDirectory(Folder("AlpineA110", "Taylor Gill")); // another car's
            Assert.False(LibraryLiveries.AnyThere(sure, root));
            Directory.CreateDirectory(Folder("SkodaFabiaRSRally2", "_Taylor Gill")); // switched off: still there
            Assert.True(LibraryLiveries.AnyThere(sure, root));

            Assert.False(LibraryLiveries.AnyThere(unsure, root));
            Directory.CreateDirectory(Folder("AlpineA110", "Nice one")); // whichever car the player picked
            Assert.True(LibraryLiveries.AnyThere(unsure, root));

            // two in one file: one of them is enough
            var two = LibraryLiveries.In(Zip(dir, "c.zip", "AlpineA110/One/livery.json", "AlpineA110/Two/livery.json"), cars)!;
            Assert.Equal(2, two.Count);
            Assert.False(LibraryLiveries.AnyThere(two, root));
            Directory.CreateDirectory(Folder("AlpineA110", "Two"));
            Assert.True(LibraryLiveries.AnyThere(two, root));

            Assert.Null(LibraryLiveries.In(Zip(dir, "d.zip", "readme.txt"), cars));
            Assert.Null(LibraryLiveries.In(Path.Combine(dir, "gone.zip"), cars));
        }
        finally { Directory.Delete(dir, true); }
    }
}
