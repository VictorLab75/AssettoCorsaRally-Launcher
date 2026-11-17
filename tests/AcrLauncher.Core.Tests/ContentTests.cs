using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

public class PngTests
{
    [Fact]
    public void Writes_a_valid_png_header_and_converts_bgra()
    {
        var px = Png.BgraToRgba([10, 20, 30, 255, 1, 2, 3, 4]); // two BGRA pixels
        Assert.Equal(new byte[] { 30, 20, 10, 255, 3, 2, 1, 4 }, px);

        var path = Path.Combine(Path.GetTempPath(), "acrl-png-" + Guid.NewGuid().ToString("N") + ".png");
        try
        {
            Png.Write(path, px, 2, 1);
            var b = File.ReadAllBytes(path);
            Assert.Equal(new byte[] { 0x89, (byte)'P', (byte)'N', (byte)'G' }, b[..4]);
            Assert.Equal("IHDR", System.Text.Encoding.ASCII.GetString(b, 12, 4));
            Assert.Equal(2, b[19]);  // width (big-endian low byte)
            Assert.Equal(1, b[23]);  // height
            Assert.Equal("IEND", System.Text.Encoding.ASCII.GetString(b, b.Length - 8, 4));
        }
        finally { File.Delete(path); }
    }
}

public class UsmapTests
{
    [Fact]
    public void Resolves_a_file_or_the_build_file_in_a_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-usmap-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var f = Path.Combine(dir, "123.usmap");
            File.WriteAllText(f, "x");
            Assert.Equal(f, ContentReader.ResolveUsmap(f, null));
            Assert.Equal(f, ContentReader.ResolveUsmap(dir, "123"));
            Assert.Null(ContentReader.ResolveUsmap(dir, "999")); // other build: no silent mismatch
            Assert.Null(ContentReader.ResolveUsmap(null, "123"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ToolsLocatorTests
{
    [Fact]
    public void Usmap_candidates_put_the_setting_then_the_store_first_then_dumper_folders()
    {
        using var fg = new FakeGame();
        var set = fg.Write(Path.Combine(fg.Root, "maps", "123.usmap"));
        var dumped = fg.Write(Path.Combine(fg.Game.Win64Dir, "dump.usmap"));
        var s = new LauncherSettings { Usmap = Path.GetDirectoryName(set) };

        var list = ToolsLocator.UsmapCandidates(fg.Game, s).ToList();
        Assert.Equal(set, list[0]);
        Assert.Equal(Path.Combine(ToolsLocator.MappingsStore, "123.usmap"), list[1]);
        Assert.Contains(dumped, list);
        Assert.True(list.IndexOf(dumped) > 1);
    }

    [Fact]
    public void Oodle_candidates_start_with_the_setting_and_include_the_game_folder()
    {
        using var fg = new FakeGame();
        var s = new LauncherSettings { OodleDll = @"X:\mine\oodle-data-shared.dll" };
        var list = ToolsLocator.OodleCandidates(fg.Game, s).Take(40).ToList();
        Assert.Equal(s.OodleDll, list[0]);
        Assert.Contains(Path.Combine(fg.Game.Win64Dir, "oodle-data-shared.dll"), list);
    }
}
