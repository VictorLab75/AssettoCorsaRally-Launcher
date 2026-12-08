using System.IO.Compression;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class ModOrganizerTests
{
    static ModCategory ByName(PakMod m) =>
        m.Name.Contains("Car", StringComparison.OrdinalIgnoreCase) ? ModCategory.Car :
        m.Name.Contains("Stage", StringComparison.OrdinalIgnoreCase) ? ModCategory.Stage : ModCategory.Misc;

    [Fact]
    public void Mods_are_sorted_into_category_folders_on_and_off()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, "zz_FastCar_P");                                   // loose set
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Repacked"), "pakchunk97-TuriniStage_P"); // a folder, on
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked"), "pakchunk97-OtherStage_P"); // the same folder, off
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars", "Yaris"), "pakchunk98-YarisCar_P");   // already sorted
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars", "Wrong"), "pakchunk98-SomeStage_P");  // in the wrong category

        var plan = ModOrganizer.Plan(f.Scan(), detect: ByName);
        Assert.Equal(["Cars/Wrong → Stages/Wrong", "Repacked → Stages/Repacked", "zz_FastCar_P → Cars/zz_FastCar_P"],
            plan.Select(m => $"{m.From} → {m.To}").ToArray());

        var (done, skipped) = ModOrganizer.Apply(f.Game, plan, () => false);
        Assert.Equal(3, done.Count);
        Assert.Empty(skipped);
        var ids = f.Scan().Select(m => m.Id + (m.Enabled ? "" : " (off)")).Order(StringComparer.OrdinalIgnoreCase).ToArray();
        Assert.Equal(["Cars/Yaris/pakchunk98-YarisCar_P", "Cars/zz_FastCar_P",
            "Stages/Repacked/pakchunk97-OtherStage_P (off)", "Stages/Repacked/pakchunk97-TuriniStage_P", "Stages/Wrong/pakchunk98-SomeStage_P"], ids);
        Assert.Empty(ModOrganizer.Plan(f.Scan(), detect: ByName));
    }

    [Fact]
    public void The_players_category_wins_and_a_taken_target_is_skipped()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Pack"), "pakchunk98-ACar_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Misc", "Pack"), "pakchunk98-Other_P");
        var overrides = new Dictionary<string, ModCategory>(StringComparer.OrdinalIgnoreCase) { ["Pack"] = ModCategory.Misc };
        var plan = ModOrganizer.Plan(f.Scan(), overrides, ByName);
        var mv = Assert.Single(plan);
        Assert.Equal("Misc/Pack", mv.To);
        var (done, skipped) = ModOrganizer.Apply(f.Game, plan, () => false);
        Assert.Empty(done);
        Assert.Single(skipped);
        Assert.True(File.Exists(Path.Combine(f.Game.ModsDir, "Pack", "pakchunk98-ACar_P.pak")));
    }

    [Fact]
    public void The_game_running_moves_nothing()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, "zz_FastCar_P");
        var (done, skipped) = ModOrganizer.Apply(f.Game, ModOrganizer.Plan(f.Scan(), detect: ByName), () => true);
        Assert.Empty(done);
        Assert.Single(skipped);
    }

    [Fact]
    public void Settings_follow_the_moved_ids()
    {
        var moves = new List<ModOrganizer.Move> { new("Repacked", "Stages/Repacked", ModCategory.Stage, true), new("zz_A_P", "Cars/zz_A_P", ModCategory.Car, false) };
        var s = new LauncherSettings
        {
            HomeCar = "Yaris@zz_A_P",
            HomeStage = "Turini@Repacked/pakchunk97-T_P",
            RecentStages = ["Turini@Repacked/pakchunk97-T_P", "Stock@"],
        };
        s.Categories["Repacked"] = ModCategory.Stage;
        s.Expanded["group:Repacked"] = true;
        s.CarImages["livery:Yaris@zz_A_P/Blue"] = "x.png";
        s.ModProfiles.Add(new ModProfile { Name = "p", Paks = ["Repacked/pakchunk97-T_P", "Other/X"] });

        ModOrganizer.Remap(s, moves);

        Assert.Equal("Yaris@Cars/zz_A_P", s.HomeCar);
        Assert.Equal("Turini@Stages/Repacked/pakchunk97-T_P", s.HomeStage);
        Assert.Equal(["Turini@Stages/Repacked/pakchunk97-T_P", "Stock@"], s.RecentStages);
        Assert.True(s.Categories.ContainsKey("Stages/Repacked"));
        Assert.True(s.Expanded.ContainsKey("group:Stages/Repacked"));
        Assert.True(s.CarImages.ContainsKey("livery:Yaris@Cars/zz_A_P/Blue"));
        Assert.Equal(["Stages/Repacked/pakchunk97-T_P", "Other/X"], s.ModProfiles[0].Paks);
    }
}

public class ModProfileTests
{
    [Fact]
    public void A_profile_switches_only_what_differs()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "A"), "a_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "B"), "b_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "C"), "c_P");
        Directory.CreateDirectory(Path.Combine(f.Game.Ue4ssModsDir, "Ue1"));
        Directory.CreateDirectory(Path.Combine(f.Game.Ue4ssModsDir, "Ue2"));
        File.WriteAllLines(Ue4ssMods.ModsTxt(f.Game), ["Ue1 : 1", "Ue2 : 0"]);

        var saved = ModProfiles.Capture(" Mine ", f.Scan(), Ue4ssMods.List(f.Game));
        Assert.Equal("Mine", saved.Name);
        Assert.Equal(["A/a_P", "B/b_P"], saved.Paks);
        Assert.Equal(["Ue1"], saved.Ue4ss);

        var p = new ModProfile { Name = "Other", Paks = ["A/a_P", "C/c_P", "Gone/g_P"], Ue4ss = ["Ue2"] };
        var d = ModProfiles.Diff(p, f.Scan(), Ue4ssMods.List(f.Game));
        Assert.Equal(["C/c_P"], d.TurnOn.Select(m => m.Id));
        Assert.Equal(["B/b_P"], d.TurnOff.Select(m => m.Id));
        Assert.Equal(["Gone/g_P"], d.Missing);
        Assert.Equal(2, d.Ue4ss.Count);

        ModProfiles.Apply(f.Game, p, () => false);
        Assert.Equal(["A/a_P", "C/c_P"], f.Scan().Where(m => m.Enabled).Select(m => m.Id).Order());
        Assert.Equal(["Ue2"], Ue4ssMods.List(f.Game).Where(u => u.Enabled).Select(u => u.Name));
        Assert.True(ModProfiles.Diff(p, f.Scan(), Ue4ssMods.List(f.Game)).None);
    }
}

public class ModInstallerTests
{
    static string Zip(FakeGame f, string name, params string[] entries)
    {
        var path = Path.Combine(f.Root, name);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var e in entries)
            using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write(e);
        return path;
    }

    [Fact]
    public void An_archive_with_all_three_kinds_installs_each_where_the_game_reads_it()
    {
        using var f = new FakeGame();
        var liveries = Path.Combine(f.Root, "Liveries");
        Directory.CreateDirectory(Path.Combine(liveries, "AlpineA110"));
        var zip = Zip(f, "Big Pack.zip",
            "MyMod/~mods/pakchunk98-X_P.pak", "MyMod/~mods/pakchunk98-X_P.utoc", "MyMod/~mods/pakchunk98-X_P.ucas",
            "MyUe/Scripts/main.lua", "MyUe/enabled.txt",
            "Liveries/AlpineA110/Blue/livery.json", "Liveries/AlpineA110/Blue/icon.png",
            "readme.txt");

        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), ["AlpineA110"]);
        Assert.True(plan.IsArchive);
        Assert.Equal(1, plan.Ignored);
        var pak = Assert.Single(plan.Items, i => i.Kind == InstallKind.Pak);
        var ue = Assert.Single(plan.Items, i => i.Kind == InstallKind.Ue4ss);
        var liv = Assert.Single(plan.Items, i => i.Kind == InstallKind.Livery);
        Assert.Equal("MyMod", pak.Name);
        Assert.Null(pak.Updates);
        Assert.Equal("MyUe", ue.Name);
        Assert.Equal(["Scripts/main.lua", "enabled.txt"], ue.Files.Order(StringComparer.Ordinal));
        Assert.Equal("Blue", liv.Name);
        Assert.Equal("AlpineA110", liv.Car);

        var r = ModInstaller.Install(plan, f.Game, _ => ModCategory.Car, isGameRunning: () => false, liveriesRoot: liveries);
        Assert.Empty(r.Problems);
        Assert.Equal(3, r.Installed.Count);
        Assert.Equal("Cars/MyMod/pakchunk98-X_P", Assert.Single(f.Scan()).Id);
        Assert.True(File.Exists(Path.Combine(f.Game.Ue4ssModsDir, "MyUe", "Scripts", "main.lua")));
        Assert.Contains(Ue4ssMods.List(f.Game), u => u.Name == "MyUe" && u.Enabled);
        Assert.True(File.Exists(Path.Combine(liveries, "AlpineA110", "Blue", "livery.json")));
        Assert.False(Directory.Exists(Path.Combine(f.Game.Root, "AcrLauncher-install")));
    }

    [Fact]
    public void A_newer_version_of_an_installed_mod_replaces_it_where_it_is()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Stages", "Old Name"), "pakchunk97-T_P");
        var zip = Zip(f, "T v2.zip", "pakchunk97-T_P.pak", "pakchunk97-T_P.utoc", "pakchunk97-T_P.ucas");
        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
        var item = Assert.Single(plan.Items);
        Assert.Equal("Stages/Old Name/pakchunk97-T_P", item.Updates);

        var r = ModInstaller.Install(plan, f.Game, isGameRunning: () => false);
        Assert.Empty(r.Problems);
        var mod = Assert.Single(f.Scan());
        Assert.False(mod.Enabled); // stays off
        Assert.Equal("pakchunk97-T_P.pak", File.ReadAllText(Path.Combine(f.Game.DisabledModsDir, "Stages", "Old Name", "pakchunk97-T_P.pak")));
    }

    [Fact]
    public void Nothing_goes_in_while_the_game_runs()
    {
        using var f = new FakeGame();
        var zip = Zip(f, "A.zip", "a_P.pak", "a_P.utoc", "a_P.ucas");
        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
        Assert.Throws<ModOperationException>(() => ModInstaller.Install(plan, f.Game, isGameRunning: () => true));
        Assert.Empty(f.Scan());
    }

    [Fact]
    public void Two_versions_of_one_mod_in_an_archive_only_the_first_is_picked()
    {
        using var f = new FakeGame();
        var zip = Zip(f, "Choice.zip", "Soft/a_P.pak", "Soft/a_P.utoc", "Soft/a_P.ucas", "Hard/a_P.pak", "Hard/a_P.utoc", "Hard/a_P.ucas");
        var plan = ModInstaller.Plan(zip, f.Game, [], []);
        Assert.Equal(2, plan.Items.Count);
        Assert.Single(plan.Items, i => i.Selected);
    }
}

public class LiveryTests
{
    [Fact]
    public void Liveries_switch_off_with_an_underscore_and_on_again()
    {
        using var f = new FakeGame();
        var root = Path.Combine(f.Root, "Liveries");
        f.Write(Path.Combine(root, "AlpineA110", "Blue", "livery.json"));
        f.Write(Path.Combine(root, "AlpineA110", "_Red", "livery.json"));
        Directory.CreateDirectory(Path.Combine(root, "Hyundaii20NRally2"));

        Assert.Equal(["AlpineA110", "Hyundaii20NRally2"], Liveries.Cars(root));
        var list = Liveries.List(root).OrderBy(l => l.Name).ToList();
        Assert.Equal(["Blue", "Red"], list.Select(l => l.Name));
        Assert.True(list[0].Enabled);
        Assert.False(list[1].Enabled);

        var off = Liveries.SetEnabled(list[0], false, () => false);
        Assert.Equal("_Blue", Path.GetFileName(off));
        Assert.Throws<ModOperationException>(() => Liveries.SetEnabled(list[1], true, () => true)); // game running
        Liveries.SetEnabled(list[1], true, () => false);
        Assert.Equal(["Red"], Liveries.List(root).Where(l => l.Enabled).Select(l => l.Name));
    }

    [Theory]
    [InlineData("HyundaiI20NRally2", "Hyundaii20NRally2")]
    [InlineData("alpinea110", "AlpineA110")]
    [InlineData("Unknown", null)]
    public void Car_folders_match_without_case(string name, string? car) =>
        Assert.Equal(car, Liveries.MatchCar(name, ["AlpineA110", "Hyundaii20NRally2"]));

    [Theory]
    [InlineData("My: Livery?", "My_ Livery_")]
    [InlineData("_hidden", "hidden")]
    [InlineData("  ", "Livery")]
    public void Livery_names_become_folder_names(string name, string safe) => Assert.Equal(safe, Liveries.SafeName(name));
}

public class UpdateCheckTests
{
    [Theory]
    [InlineData("0.1.0-beta.2", "0.1.0-beta.10", -1)]
    [InlineData("0.1.0-beta.2", "0.1.0-rc.1", -1)]
    [InlineData("0.1.0-rc.1", "0.1.0", -1)]
    [InlineData("0.1.0", "0.1.1", -1)]
    [InlineData("0.0.8", "0.0.8", 0)]
    [InlineData("1.0", "0.9.9", 1)]
    [InlineData("0.1.0+abc", "0.1.0", 0)]
    public void Versions_compare_like_semver(string a, string b, int sign) => Assert.Equal(sign, Math.Sign(UpdateCheck.Compare(a, b)));

    static UpdateCheck.Release R(string tag, bool pre = false, bool draft = false) =>
        new() { Tag = tag, Url = "https://example.invalid/" + tag, Prerelease = pre, Draft = draft };

    [Fact]
    public void Release_users_hear_only_of_releases()
    {
        var releases = new[] { R("v0.1.0-beta.1", pre: true), R("v0.0.9"), R("tablemerger-9.0"), R("v0.2.0", draft: true) };
        Assert.Equal("0.0.9", UpdateCheck.Newest(releases, "0.0.8")?.Version);
        Assert.Null(UpdateCheck.Newest(releases, "0.0.9"));
    }

    [Fact]
    public void Beta_testers_hear_of_the_next_beta_too() =>
        Assert.Equal("0.1.0-beta.2", UpdateCheck.Newest([R("v0.1.0-beta.2", pre: true), R("v0.0.9")], "0.1.0-beta.1")?.Version);
}

public class ProblemReportTests
{
    [Fact]
    public void The_user_name_and_profile_are_taken_out()
    {
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var text = $"log at {profile}\\AppData\\x.log and {profile.Replace('\\', '/')}/y";
        var clean = ProblemReport.Anonymize(text);
        Assert.DoesNotContain(profile, clean, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("%USERPROFILE%\\AppData\\x.log", clean);
        if (Environment.UserName.Length >= 3)
            Assert.DoesNotContain(Environment.UserName, ProblemReport.Anonymize("user " + Environment.UserName + " here"), StringComparison.OrdinalIgnoreCase);
    }
}

public class SortedTreeTests
{
    [Fact]
    public void Mods_in_category_folders_stay_separate_entries()
    {
        using var f = new FakeGame();
        var m = f.Game.ModsDir;
        f.IoStoreSet(Path.Combine(m, "Cars"), "pakchunk98-LanciaYpsilonHFRally2_P");
        f.IoStoreSet(Path.Combine(m, "Cars"), "pakchunk98-WrcgYarisPrototype_P");
        f.IoStoreSet(Path.Combine(m, "Cars", "Toyota Celica ST205 (AC)"), "CelicaST205AC_P");
        f.IoStoreSet(Path.Combine(m, "Co-drivers", "Phil Mills Co-driver"), "pmvoice_P");
        f.IoStoreSet(Path.Combine(m, "Misc"), "pakchunk98-RallyCarCatalog_P");
        f.IoStoreSet(Path.Combine(m, "Misc", "Skip Intro"), "SkipIntro_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Stages", "GCStage"), "pakchunk98-GCStage_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Stages", "Poland v18"), "pakchunk98-PolandMikolajki_P");

        var top = ModTree.Build(f.Scan(), ModOrganizer.IsCategoryFolder);
        Assert.All(top, n => Assert.NotNull(n.Mod)); // no group made of a category folder
        var names = f.Scan().ToDictionary(x => x.Name, ModOrganizer.OwnFolder);
        Assert.Equal("", names["pakchunk98-LanciaYpsilonHFRally2_P"]);
        Assert.Equal("Toyota Celica ST205 (AC)", names["CelicaST205AC_P"]);
        Assert.Equal(["GCStage", "pakchunk98-LanciaYpsilonHFRally2_P", "pakchunk98-RallyCarCatalog_P", "pakchunk98-WrcgYarisPrototype_P",
            "Phil Mills Co-driver", "Poland v18", "Skip Intro", "Toyota Celica ST205 (AC)"], top.Select(n => n.Name));
    }
}
