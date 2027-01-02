using AcrLauncher.Core;
using Xunit;

namespace AcrLauncher.Core.Tests;

public class CarPicturesTests
{
    [Fact]
    public void PicturesOf_gives_the_liveries_the_default_one_and_the_cars_own()
    {
        var all = Extras.PicturesOf("/Game/M/T_Evo", "Evo", "Lancer Evo", [("A", "a.png"), ("B", "b.png"), ("C", null)], "A", "car.png").ToList();
        Assert.Equal(["A=a.png", "*default=a.png", "B=b.png", "*car=car.png"], all.Select(p => p.Livery + "=" + p.File));
        Assert.All(all, p => Assert.Equal("/Game/M/T_Evo.T_Evo", p.Texture));
        // only a picture for the car itself (default livery without one): shown whatever the livery
        var own = Assert.Single(Extras.PicturesOf("/Game/M/T_P.T_P", "Puma", "Puma", [("A", null)], "A", "car.png"));
        Assert.Equal(("*car", "/Game/M/T_P.T_P"), (own.Livery, own.Texture));
        Assert.Empty(Extras.PicturesOf("/Game/M/T_P.T_P", "Puma", "Puma", [("A", null)], "A", null));
    }

    [Fact]
    public void WritePictures_copies_a_picture_listed_twice_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "acrl-carpics-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(root);
            var a = Path.Combine(root, "a.png"); File.WriteAllBytes(a, [1]);
            Extras.WritePictures(root, [new("/Game/T.T", "Evo", "A", a, "Lancer"), new("/Game/T.T", "Evo", Extras.DefaultLivery, a, "Lancer")]);
            var dir = Path.Combine(root, Extras.PicturesDir);
            Assert.Equal(["/Game/T.T\tEvo\tA\tEvo/A.png\tLancer", "/Game/T.T\tEvo\t*default\tEvo/A.png\tLancer"], File.ReadAllLines(Path.Combine(dir, "index.txt")).Skip(1));
            Assert.Single(Directory.GetFiles(Path.Combine(dir, "Evo")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }

    [Fact]
    public void WritePictures_copies_indexes_and_cleans_up()
    {
        var root = Path.Combine(Path.GetTempPath(), "acrl-carpics-" + Guid.NewGuid().ToString("N"));
        try
        {
            var src = Path.Combine(root, "src");
            Directory.CreateDirectory(src);
            var a = Path.Combine(src, "a.png"); File.WriteAllBytes(a, [1, 2, 3]);
            var b = Path.Combine(src, "b.webp"); File.WriteAllBytes(b, [4]);
            var mod = Path.Combine(root, "mod");
            Extras.WritePictures(mod, [
                new("T_Hyundai20", "HyundaiI20NRally2", "usergen_Pepe Lopez 2026", a),
                new("T_Hyundai20", "HyundaiI20NRally2", "OtherRow", b),          // not a picture the game loads: left out
                new("T_X", "CarX", "Row:1", Path.Combine(src, "missing.png")), // missing file: left out
            ]);
            var dir = Path.Combine(mod, Extras.PicturesDir);
            var lines = File.ReadAllLines(Path.Combine(dir, "index.txt"));
            Assert.Equal(2, lines.Length);
            Assert.Equal("T_Hyundai20\tHyundaiI20NRally2\tusergen_Pepe Lopez 2026\tHyundaiI20NRally2/usergen_Pepe Lopez 2026.png", lines[1]);
            Assert.True(File.Exists(Path.Combine(dir, "HyundaiI20NRally2", "usergen_Pepe Lopez 2026.png")));

            Extras.WritePictures(mod, []);
            Assert.Single(File.ReadAllLines(Path.Combine(dir, "index.txt")));
            Assert.False(Directory.Exists(Path.Combine(dir, "HyundaiI20NRally2")));
        }
        finally { try { Directory.Delete(root, true); } catch { } }
    }
}
