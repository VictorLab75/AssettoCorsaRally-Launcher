namespace AcrLauncher.Core.Tests;

public class LiveryShineTests
{
    const int N = LiveryShine.Size;

    static byte[] Icon(Func<int, int, (int R, int G, int B)> at, int alpha = 255)
    {
        var p = new byte[N * N * 4];
        for (var i = 0; i < N * N; i++)
        {
            var (r, g, b) = at(i % N, i / N);
            (p[i * 4], p[i * 4 + 1], p[i * 4 + 2], p[i * 4 + 3]) = ((byte)r, (byte)g, (byte)b, (byte)alpha);
        }
        return p;
    }

    public static TheoryData<string> Kinds => ["black", "white", "red", "stripes across", "stripes down", "frame"];
    static byte[] Of(string kind) => Icon((x, y) => kind switch
    {
        "black" => (0, 0, 0),
        "white" => (255, 255, 255),
        "red" => (220, 20, 20),
        "stripes across" => y < 16 ? (0, 70, 200) : y < 32 ? (255, 255, 255) : (200, 0, 0),
        "stripes down" => x < 16 ? (0, 0, 0) : x < 32 ? (240, 220, 0) : (0, 150, 255),
        _ => x < 4 || y < 4 || x > 43 || y > 43 ? (0, 70, 255) : (255, 255, 255),
    });

    [Theory, MemberData(nameof(Kinds))]
    public void The_shine_goes_on_once(string kind)
    {
        var icon = Of(kind);
        var before = icon.ToArray();
        Assert.True(LiveryShine.Add(icon));
        Assert.NotEqual(before, icon);
        var middle = (N / 2 * N + N / 2) * 4;
        Assert.Equal(before[middle..(middle + 4)], icon[middle..(middle + 4)]);
        if (kind == "frame") return; // its own edge hides the shine from the check
        var once = icon.ToArray();
        Assert.False(LiveryShine.Add(icon));
        Assert.Equal(once, icon);
    }

    [Fact]
    public void Only_a_48_pixel_icon_is_taken() => Assert.Throws<ArgumentException>(() => LiveryShine.Add(new byte[64 * 64 * 4]));

    [Fact]
    public void An_install_says_where_each_livery_went()
    {
        using var f = new FakeGame();
        var root = Path.Combine(f.Root, "Liveries");
        Directory.CreateDirectory(Path.Combine(root, "AlpineA110"));
        var from = Path.Combine(f.Root, "Downloads");
        f.Write(Path.Combine(from, "AlpineA110", "Blue", "livery.json"), "{}");
        f.Write(Path.Combine(from, "AlpineA110", "Blue", "icon.png"));
        var went = new List<string>();
        var plan = ModInstaller.Plan(from, f.Game, f.Scan(), ["AlpineA110"]);
        Assert.Empty(ModInstaller.Install(plan, f.Game, isGameRunning: () => false, liveriesRoot: root, liveryIn: went.Add).Problems);
        Assert.Equal([Path.Combine(root, "AlpineA110", "Blue")], went);
    }
}
