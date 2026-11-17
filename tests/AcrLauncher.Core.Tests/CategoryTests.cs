using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class CategoryTests
{
    // Paths taken from the real mods on the dev install (one or two per mod).
    [Theory]
    [InlineData(ModCategory.Car, "acr/Content/Mods/WrcgRally1/FordPumaRally1/Equipment/x.uasset",
                                 "acr/Content/Data/Vehicles/ToyotaGRYarisRecce/DA_ToyotaGRYarisRecce.uasset",
                                 "acr/Content/Data/Audio/PrivateIntegrationData/FMBL_BankLookup.uasset")]
    [InlineData(ModCategory.Stage, "acr/Content/EawrcStages/poland24_02_route_02/Maps/L_EawrcPoland02R02.umap")]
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
}
