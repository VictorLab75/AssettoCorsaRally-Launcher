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
        Assert.Contains(Path.Combine(fg.Game.Win64Dir, CUE4Parse.Compression.OodleHelper.OodleFileName), list);
    }
}

public class BundledToolTests
{
    static string TempDir() => Path.Combine(Path.GetTempPath(), "acrl-tools-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void Writes_a_missing_tool_with_its_notices_then_leaves_it()
    {
        var dir = TempDir();
        try
        {
            var p = BundledTools.PlaceIn(dir, [1, 2, 3], new Dictionary<string, byte[]> { ["acr-mappings.LICENSE-MIT.txt"] = [9] }, out var o);
            Assert.Equal(BundledTools.Outcome.Written, o);
            Assert.Equal([1, 2, 3], File.ReadAllBytes(p!));
            Assert.True(File.Exists(Path.Combine(dir, "acr-mappings.LICENSE-MIT.txt")));
            BundledTools.PlaceIn(dir, [1, 2, 3], null, out o);
            Assert.Equal(BundledTools.Outcome.AlreadyCurrent, o);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Replaces_its_own_old_copy_but_never_the_users()
    {
        var dir = TempDir();
        try
        {
            BundledTools.PlaceIn(dir, [1], null);
            var p = BundledTools.PlaceIn(dir, [2], null, out var o);   // launcher updated: its own copy is replaced
            Assert.Equal(BundledTools.Outcome.Replaced, o);
            Assert.Equal([2], File.ReadAllBytes(p!));

            File.WriteAllBytes(p!, [7, 7]);                             // the user drops in their own build
            BundledTools.PlaceIn(dir, [3], null, out o);
            Assert.Equal(BundledTools.Outcome.KeptUsersCopy, o);
            Assert.Equal([7, 7], File.ReadAllBytes(p!));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_user_copy_already_there_on_first_start_is_kept()
    {
        var dir = TempDir();
        Directory.CreateDirectory(dir);
        try
        {
            var p = Path.Combine(dir, MappingsMaker.ToolExe);
            File.WriteAllBytes(p, [5]);
            BundledTools.PlaceIn(dir, [1], null, out var o);
            Assert.Equal(BundledTools.Outcome.KeptUsersCopy, o);
            Assert.Equal([5], File.ReadAllBytes(p));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_launcher_build_carries_the_tool()
    {
        // The private acr repo's release exe is expected on Windows; elsewhere only when a mappings tool was available.
        if (!OperatingSystem.IsWindows() && !BundledTools.BuildExpectsBundle) return;
        Assert.True(BundledTools.HasBundle);
    }

    [Fact]
    public void Uses_the_platform_tool_name_and_marks_it_executable_on_unix()
    {
        Assert.Equal(OperatingSystem.IsWindows() ? "acr-mappings.exe" : "acr-mappings", MappingsMaker.ToolExe);
        var dir = TempDir();
        try
        {
            var p = BundledTools.PlaceIn(dir, [1], null);
            Assert.Equal(Path.Combine(dir, MappingsMaker.ToolExe), p);
            if (!OperatingSystem.IsWindows())
                Assert.True(File.GetUnixFileMode(p!).HasFlag(UnixFileMode.UserExecute));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Tool_candidates_include_the_platform_name_and_both_names_on_unix()
    {
        string[] names = OperatingSystem.IsWindows()
            ? ["acr-mappings.exe"]
            : ["acr-mappings", "acr-mappings.exe"];
        var list = MappingsMaker.ToolCandidates(new LauncherSettings()).ToList();
        var app = AppContext.BaseDirectory;
        foreach (var name in names)
        {
            Assert.Contains(Path.Combine(app, name), list);
            Assert.Contains(Path.Combine(app, "tools", name), list);
            Assert.Contains(Path.Combine(app, "tools", "acr-mappings", name), list);
            Assert.Contains(Path.Combine(BundledTools.StoreToolsDir, name), list);
        }
        var pathDir = (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)
            .FirstOrDefault(d => d.Length > 0);
        if (pathDir != null)
            foreach (var name in names)
                Assert.Contains(Path.Combine(pathDir.Trim('"'), name), list);
        if (OperatingSystem.IsWindows())
            Assert.DoesNotContain(Path.Combine(app, "acr-mappings"), list);
    }
}

public class ModConvertFileCompareTests
{
    [Fact]
    public void Compares_a_stream_with_a_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-same-" + Guid.NewGuid().ToString("N"));
        try
        {
            File.WriteAllBytes(path, [1, 2, 3, 4]);
            Assert.True(ModConvert.SameAsFile(path, new MemoryStream([1, 2, 3, 4])));
            Assert.False(ModConvert.SameAsFile(path, new MemoryStream([1, 2, 3, 5])));
            Assert.False(ModConvert.SameAsFile(path, new MemoryStream([1, 2, 3])));
            Assert.False(ModConvert.SameAsFile(path + ".missing", new MemoryStream([1, 2, 3, 4])));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Compares_large_visible_and_hidden_buffers()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-same-" + Guid.NewGuid().ToString("N"));
        var data = new byte[200_000];
        new Random(7).NextBytes(data);
        try
        {
            File.WriteAllBytes(path, data);
            Assert.True(ModConvert.SameAsFile(path, new MemoryStream(data, 0, data.Length, writable: true, publiclyVisible: true)));
            Assert.True(ModConvert.SameAsFile(path, new MemoryStream(data, 0, data.Length, writable: true, publiclyVisible: false)));
            var changed = (byte[])data.Clone();
            changed[^1] ^= 1;
            Assert.False(ModConvert.SameAsFile(path, new MemoryStream(changed, 0, changed.Length, writable: true, publiclyVisible: true)));
        }
        finally { File.Delete(path); }
    }
}

public class ModConvertFilterTests
{
    static HashSet<string> Set(params string[] paths) => paths.ToHashSet(StringComparer.OrdinalIgnoreCase);

    [Fact]
    public void Uses_a_folder_filter_only_when_every_staged_package_in_it_is_the_mods()
    {
        var a = "acr/Content/Env/Map/Meshes/A.uasset";
        var b = "acr/Content/Env/Map/Meshes/B.uasset";
        var stock = "acr/Content/Env/Map/Meshes/Stock.uasset";
        var sibling = "acr/Content/Env/Map/Meshes2/C.uasset";

        Assert.Equal(["acr/Content/Env/Map/Meshes/"], ModConvert.ExtractFilters([a, b], Set(a, b, sibling)));
        Assert.Equal(["A.uasset", "B.uasset"], ModConvert.ExtractFilters([a, b], Set(a, b, stock)));
    }

    [Fact]
    public void Falls_back_to_file_names_without_a_complete_inventory()
    {
        var a = "acr/Content/Env/Map/Meshes/A.uasset";
        Assert.Equal(["A.uasset", "C.umap"], ModConvert.ExtractFilters([a, "acr/Content/Foo/C.umap"], null));
    }

    [Fact]
    public void Falls_back_for_single_file_folders_and_root_packages()
    {
        var a = "acr/Content/Env/Map/Meshes/A.uasset";
        var root = "Root.umap";
        Assert.Equal(["A.uasset"], ModConvert.ExtractFilters([a], Set(a)));
        Assert.Equal(["Root.umap"], ModConvert.ExtractFilters([root], Set(root)));
        Assert.Equal(["A.uasset", "Root.umap"], ModConvert.ExtractFilters([a, root], Set(a, root)));
    }

    [Fact]
    public void Retries_a_failed_folder_filter_with_its_package_file_names()
    {
        var a = "acr/Content/Env/Map/Meshes/A.uasset";
        var b = "acr/Content/Env/Map/Meshes/B.uasset";
        var c = "acr/Content/Other/C.uasset";
        Assert.Equal(["A.uasset", "B.uasset"], ModConvert.FileFiltersForFolders([a, b, c], ["acr/Content/Env/Map/Meshes/"]));
        Assert.Equal(["A.uasset", "B.uasset"], ModConvert.FileFiltersForFolders([a, b, c], ["acr/Content/Env/Map/Meshes/", "C.uasset"]));
        Assert.Empty(ModConvert.FileFiltersForFolders([a, b, c], ["C.uasset"]));
    }

    [Fact]
    public void Only_global_may_lack_a_stock_file_list()
    {
        Assert.True(ModConvert.IsKnownEmptyStockContainer(Path.Combine("paks", "global.utoc"), "container has no file list"));
        Assert.False(ModConvert.IsKnownEmptyStockContainer(Path.Combine("paks", "pakchunk0-Windows.utoc"), "container has no file list"));
        Assert.False(ModConvert.IsKnownEmptyStockContainer(Path.Combine("paks", "global.utoc"), "not a .utoc"));
        Assert.False(ModConvert.IsKnownEmptyStockContainer(Path.Combine("paks", "global.utoc"), null));
    }

    [Fact]
    public void A_mod_utoc_that_cannot_be_listed_makes_its_packages_unknown()
    {
        var dir = Path.Combine(Path.GetTempPath(), "acrl-path-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var utoc = Path.Combine(dir, "m.utoc");
        try
        {
            File.WriteAllText(utoc, "not a utoc");
            var mod = new PakMod
            {
                Id = "m",
                Enabled = true,
                Directory = dir,
                Set = new PakSet { BaseName = "m", Files = [utoc] },
            };
            var (paths, known) = ModConvert.PackagePaths(mod);
            Assert.False(known);
            Assert.Empty(paths);
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class AutoMappingsTests
{
    [Fact]
    public void Makes_only_for_a_build_without_fitting_mappings_once()
    {
        var s = new LauncherSettings();
        Assert.True(MappingsMaker.ShouldAutoMake(s, "200", mappingsFit: false, toolFound: true));
        Assert.False(MappingsMaker.ShouldAutoMake(s, "200", mappingsFit: true, toolFound: true));   // nothing to do
        Assert.False(MappingsMaker.ShouldAutoMake(s, "200", mappingsFit: false, toolFound: false)); // no tool
        Assert.False(MappingsMaker.ShouldAutoMake(s, null, mappingsFit: false, toolFound: true));   // unknown build

        s.AutoMappingsTriedBuild = "200";                                                          // tried (or "Not now")
        Assert.False(MappingsMaker.ShouldAutoMake(s, "200", mappingsFit: false, toolFound: true));
        Assert.True(MappingsMaker.ShouldAutoMake(s, "201", mappingsFit: false, toolFound: true));  // next update: again

        s.AutoMakeMappings = false;                                                                // turned off
        Assert.False(MappingsMaker.ShouldAutoMake(s, "201", mappingsFit: false, toolFound: true));
    }

    [Fact]
    public void Old_settings_files_get_the_feature_on()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-s-" + Guid.NewGuid().ToString("N") + ".json");
        try
        {
            File.WriteAllText(path, """{ "Usmap": "x" }""");
            Assert.True(LauncherSettings.Load(path).AutoMakeMappings);
        }
        finally { File.Delete(path); }
    }
}
