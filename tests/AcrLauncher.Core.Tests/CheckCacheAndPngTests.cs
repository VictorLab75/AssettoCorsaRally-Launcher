using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The remembered mod check, and pictures written a strip at a time.</summary>
public class CheckCacheAndPngTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("acrl-checks").FullName;
    public void Dispose() => Directory.Delete(_dir, true);

    string Touch(string name, string text)
    {
        var f = Path.Combine(_dir, name);
        Directory.CreateDirectory(Path.GetDirectoryName(f)!);
        File.WriteAllText(f, text);
        return f;
    }

    [Fact]
    public void The_check_runs_again_only_when_something_changed()
    {
        var kept = ModCheckCache.Path;
        ModCheckCache.Path = Path.Combine(_dir, "cache", "mod-checks.json");
        try
        {
            var runs = 0;
            Dictionary<string, ModCheck> Run() { runs++; return new() { ["a"] = new ModCheck([new CheckItem("Minimap", false, "none", Main: false)]) }; }
            var first = ModCheckCache.Get("k1", Run);
            var again = ModCheckCache.Get("k1", Run);
            Assert.Equal(1, runs);
            Assert.Equal(first["a"].Items, again["a"].Items);
            ModCheckCache.Get("k2", Run);
            Assert.Equal(2, runs);
            File.WriteAllText(ModCheckCache.Path, "{ broken");
            ModCheckCache.Get("k2", Run);
            Assert.Equal(3, runs);
        }
        finally { ModCheckCache.Path = kept; }
    }

    [Fact]
    public void The_key_follows_the_mods_files_and_switches()
    {
        var pak = Touch("~mods/a.pak", "one");
        var usmap = Touch("m.usmap", "m");
        var game = new GameInstall(_dir, "1");
        PakMod Mod(bool on = true) => new() { Id = "a", Enabled = on, Directory = "", Set = new PakSet { BaseName = "a", Files = [pak] } };
        string Key(bool on = true) => ModCheckCache.KeyOf(game, usmap, [Mod(on)]);
        var key = Key();
        Assert.Equal(key, Key());
        Assert.NotEqual(key, Key(on: false));
        File.WriteAllText(pak, "longer");
        Assert.NotEqual(key, Key());
    }

    [Theory]
    [InlineData(1, 1, 4)]
    [InlineData(300, 7, 4)]
    [InlineData(700, 513, 128)] // more than one data chunk
    public void A_picture_written_in_strips_reads_back_the_same(int w, int h, int step)
    {
        var px = new byte[w * h * 4];
        new Random(5).NextBytes(px);
        var whole = Path.Combine(_dir, "whole.png");
        var strips = Path.Combine(_dir, "strips.png");
        Png.Write(whole, px, w, h);
        Png.Write(strips, w, h, step, (y, rows) => px.AsSpan(y * w * 4, rows * w * 4));
        foreach (var f in new[] { whole, strips })
        {
            var (rgba, rw, rh) = Png.Read(f);
            Assert.Equal((w, h), (rw, rh));
            Assert.Equal(px, rgba);
        }
    }
}
