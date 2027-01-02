using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class CategoryTests
{
    // Paths taken from the real mods on the dev install (one or two per mod).
    [Theory]
    [InlineData(ModCategory.Car, "acr/Content/Mods/WrcgRally1/FordPumaRally1/Equipment/x.uasset",
                                 "acr/Content/Data/Vehicles/ToyotaGRYarisRecce/DA_ToyotaGRYarisRecce.uasset",
                                 "acr/Content/Data/Audio/PrivateIntegrationData/FMBL_BankLookup.uasset")]
    [InlineData(ModCategory.Stage, "acr/Content/MyStages/poland_02_route_02/Maps/L_RallyPoland02R02.umap")]
    [InlineData(ModCategory.Stage, "acr/Content/Data/Database/Main/TrackSelection/DT_Tracks.uasset")] // registry-only pack
    [InlineData(ModCategory.Codriver, "acr/Content/Data/Pacenote/Config/DA_PacenoteAudioConfig.uasset",
                                      "acr/Content/Data/Audio/PrivateIntegrationData/FMBL_BankLookup.uasset")]
    [InlineData(ModCategory.Misc, "acr/Content/Data/UI/Widgets/WB_LogoSplashScreen.uasset")]
    [InlineData(ModCategory.Misc)]
    public void Detects_from_package_paths(ModCategory expected, params string[] paths) =>
        Assert.Equal(expected, ModCategories.Detect(paths.Select(p => "../../../" + p)));

    static PakMod M(string id) => new()
    {
        Id = id, Enabled = true, Directory = "x",
        Set = new PakSet { BaseName = id.Split('/')[^1], Files = [] },
    };

    [Fact]
    public void Group_takes_the_most_common_non_misc_category_and_overrides_win()
    {
        var mods = new[] { M("Repacked/Registry/reg"), M("Repacked/Turini/t"), M("Repacked/Elatia/e"), M("Skip/s") };
        var detected = new Dictionary<string, ModCategory>
        {
            ["Repacked/Registry/reg"] = ModCategory.Misc, ["Repacked/Turini/t"] = ModCategory.Stage,
            ["Repacked/Elatia/e"] = ModCategory.Stage, ["Skip/s"] = ModCategory.Misc,
        };
        var tree = ModTree.Build(mods).ToDictionary(n => n.Name);
        ModCategory Detect(PakMod m) => detected[m.Id];

        Assert.Equal(ModCategory.Stage, ModCategories.Of(tree["Repacked"], null, Detect));
        Assert.Equal(ModCategory.Misc, ModCategories.Of(tree["Skip"], null, Detect));

        var overrides = new Dictionary<string, ModCategory> { ["Skip"] = ModCategory.Codriver, ["Repacked"] = ModCategory.Misc };
        Assert.Equal(ModCategory.Codriver, ModCategories.Of(tree["Skip"], overrides, Detect));
        Assert.Equal(ModCategory.Misc, ModCategories.Of(tree["Repacked"], overrides, Detect));
    }

    [Fact]
    public void Settings_round_trip_and_survive_a_broken_file()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-settings-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            var s = LauncherSettings.Load(path);
            s.Categories["Cars"] = ModCategory.Car;
            s.Expanded["group:Repacked"] = true;
            s.Save();

            var back = LauncherSettings.Load(path);
            Assert.Equal(ModCategory.Car, back.Categories["cars"]); // case-insensitive keys
            Assert.True(back.Expanded["group:Repacked"]);
            Assert.Contains("\"Car\"", File.ReadAllText(path));     // enums saved by name

            File.WriteAllText(path, "{ not json");
            Assert.Empty(LauncherSettings.Load(path).Categories);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { } }
    }

    [Fact]
    public void Experimental_features_are_off_by_default_even_where_the_old_default_was_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), "acrl-settings-" + Guid.NewGuid().ToString("N"), "settings.json");
        try
        {
            Assert.False(LauncherSettings.Load(path).ShowExperimental);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "{ \"ShowExperimentalPages\": true }"); // a file 0.1.1 saved
            var s = LauncherSettings.Load(path);
            Assert.False(s.ShowExperimental);

            s.ShowExperimental = true; // switched on by the player: stays on
            s.Save();
            Assert.True(LauncherSettings.Load(path).ShowExperimental);
        }
        finally { try { Directory.Delete(Path.GetDirectoryName(path)!, true); } catch { } }
    }
}

public class IoStoreTocTests
{
    [Fact]
    public void Rejects_non_utoc_files()
    {
        var p = Path.GetTempFileName();
        try
        {
            File.WriteAllText(p, "hello");
            Assert.NotNull(IoStoreToc.Read(p).Error);
        }
        finally { File.Delete(p); }
    }

    /// <summary>A minimal .utoc: one file at the root, with these container flags. Its chunks are packages; the file is the first one.</summary>
    internal static string Utoc(byte flags, bool encryptIndex, string file = "acr/Content/Data/DT_X.uasset", int chunks = 0)
    {
        var idx = new MemoryStream();
        var iw = new BinaryWriter(idx);
        void Str(string s) { var b = System.Text.Encoding.UTF8.GetBytes(s + "\0"); iw.Write(b.Length); iw.Write(b); }
        Str("../../../");
        iw.Write(1); iw.Write(0xFFFFFFFF); iw.Write(0xFFFFFFFF); iw.Write(0xFFFFFFFF); iw.Write(0u); // root dir
        iw.Write(1); iw.Write(0u); iw.Write(0xFFFFFFFF); iw.Write(0u);                               // one file
        iw.Write(1); Str(file);
        var index = idx.ToArray();
        if (encryptIndex)
        {
            Array.Resize(ref index, (index.Length + 15) / 16 * 16);
            using var aes = System.Security.Cryptography.Aes.Create();
            aes.Key = new byte[32];
            index = aes.EncryptEcb(index, System.Security.Cryptography.PaddingMode.None);
        }
        var s = new MemoryStream();
        var w = new BinaryWriter(s);
        w.Write(System.Text.Encoding.ASCII.GetBytes("-==--==--==--==-"));
        w.Write((byte)3); w.Write((byte)0); w.Write((ushort)0);
        w.Write(144u); w.Write((uint)chunks); w.Write(0u); w.Write(12u); w.Write(0u); w.Write(32u); w.Write(65536u);
        w.Write((uint)index.Length); w.Write(1u); w.Write(0UL); w.Write(new byte[16]);
        w.Write(flags); w.Write((byte)0); w.Write((ushort)0); w.Write(0u); w.Write(0UL); w.Write(0u);
        w.Write(new byte[144 - s.Length]);
        for (var i = 0; i < chunks; i++) { w.Write((ulong)i + 7); w.Write(new byte[] { 0, 0, 0, 1 }); } // 1: ExportBundleData
        w.Write(new byte[chunks * 10]);
        w.Write(index);
        var p = Path.Combine(Path.GetTempPath(), $"acrl-{Guid.NewGuid():N}.utoc");
        File.WriteAllBytes(p, s.ToArray());
        return p;
    }

    [Theory]
    [InlineData((byte)(0x1 | 0x8), false)] // compressed + indexed: a plain file list (e.g. a converted stage mod)
    [InlineData((byte)(0x2 | 0x8), true)]  // encrypted with the game's zero key
    public void Reads_the_file_list_of_compressed_and_zero_key_containers(byte flags, bool encrypted)
    {
        var p = Utoc(flags, encrypted);
        try
        {
            var r = IoStoreToc.Read(p);
            Assert.Null(r.Error);
            Assert.Equal("../../../", r.MountPoint);
            Assert.Equal(["acr/Content/Data/DT_X.uasset"], r.Files);
        }
        finally { File.Delete(p); }
    }
}
