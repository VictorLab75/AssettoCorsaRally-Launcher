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
        s.CarImages[CustomImages.StageKey("Turini", "Repacked/pakchunk97-T_P")] = "y.png";
        s.ModProfiles.Add(new ModProfile { Name = "p", Paks = ["Repacked/pakchunk97-T_P", "Other/X"] });

        ModOrganizer.Remap(s, moves);

        Assert.Equal("Yaris@Cars/zz_A_P", s.HomeCar);
        Assert.Equal("Turini@Stages/Repacked/pakchunk97-T_P", s.HomeStage);
        Assert.Equal(["Turini@Stages/Repacked/pakchunk97-T_P", "Stock@"], s.RecentStages);
        Assert.True(s.Categories.ContainsKey("Stages/Repacked"));
        Assert.True(s.Expanded.ContainsKey("group:Stages/Repacked"));
        Assert.True(s.CarImages.ContainsKey("livery:Yaris@Cars/zz_A_P/Blue"));
        Assert.Equal("y.png", s.CarImages[CustomImages.StageKey("Turini", "Stages/Repacked/pakchunk97-T_P")]);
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

    /// <summary>Balti Racing's zips: each stage with a list of the same name, which lists that stage only.</summary>
    [Fact]
    public void Stages_whose_lists_share_a_name_each_keep_their_own()
    {
        using var f = new FakeGame();
        const string list = "pakchunk98-RallyStagesList_9_P";
        // what a list holds: the tables every list has, the rally's logo, and its own stage's pictures (its name is in its .utoc)
        IEnumerable<string> Holds(PakSet s)
        {
            var stage = File.ReadAllText(s.Files.Single(x => x.EndsWith(".utoc"))).Split(' ')[0];
            return new[] { "DT_Tracks", "DT_Levels", "T_Logo", $"T_{stage}_Map", $"T_{stage}_Photo", $"T_{stage}_Lobby" }.Select(n => $"../../../acr/Content/BR/{n}.uasset");
        }
        string Stage(string name, string version)
        {
            var path = Path.Combine(f.Root, name + ".zip");
            File.Delete(path);
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var set in new[] { $"pakchunk97-{name}_P", list })
                foreach (var e in new[] { ".pak", ".utoc", ".ucas" })
                    using (var w = new StreamWriter(z.CreateEntry($"{name}/Copy into the game/{set}{e}").Open())) w.Write($"{name} {version}");
            return path;
        }
        string? Install(string zip)
        {
            var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
            var r = ModInstaller.Install(plan, f.Game, _ => ModCategory.Stage, isGameRunning: () => false, filesOf: Holds);
            Assert.Empty(r.Problems);
            return Assert.Single(plan.Items).Updates;
        }
        string[] Installed() => f.Scan().Select(m => $"{m.Id} = {File.ReadAllText(m.Files.Single(x => x.EndsWith(".utoc")))}").Order(StringComparer.Ordinal).ToArray();

        Assert.Null(Install(Stage("Ouninpohja", "1")));
        Assert.Null(Install(Stage("Fafe", "1")));
        Assert.Equal([
            "Stages/Fafe/pakchunk97-Fafe_P = Fafe 1", "Stages/Fafe/pakchunk98-RallyStagesList~Fafe_9_P = Fafe 1",
            "Stages/Ouninpohja/pakchunk97-Ouninpohja_P = Ouninpohja 1", $"Stages/Ouninpohja/{list} = Ouninpohja 1"], Installed());
        Assert.Equal(TableMods.PakOrder(list), TableMods.PakOrder("pakchunk98-RallyStagesList~Fafe_9_P"));

        // a new version of either: its own list is replaced, the other one stays
        Assert.StartsWith("Stages/Fafe/", Install(Stage("Fafe", "2")));
        Assert.StartsWith("Stages/Ouninpohja/", Install(Stage("Ouninpohja", "2")));
        Assert.Equal([
            "Stages/Fafe/pakchunk97-Fafe_P = Fafe 2", "Stages/Fafe/pakchunk98-RallyStagesList~Fafe_9_P = Fafe 2",
            "Stages/Ouninpohja/pakchunk97-Ouninpohja_P = Ouninpohja 2", $"Stages/Ouninpohja/{list} = Ouninpohja 2"], Installed());

        // as 0.1.21 left them, in one folder with the last one's list: installing the other again brings its list back
        foreach (var d in Directory.GetDirectories(Path.Combine(f.Game.ModsDir, "Stages"))) Directory.Delete(d, true);
        var both = Path.Combine(f.Game.ModsDir, "Stages", "Copy into the game");
        foreach (var (set, stage) in new[] { ("pakchunk97-Ouninpohja_P", "Ouninpohja"), ("pakchunk97-Fafe_P", "Fafe"), (list, "Fafe") })
            foreach (var e in new[] { ".pak", ".utoc", ".ucas" }) f.Write(Path.Combine(both, set + e), stage + " 1");
        Assert.NotNull(Install(Stage("Ouninpohja", "2")));
        Assert.Equal([
            "Stages/Copy into the game/pakchunk97-Fafe_P = Fafe 1", "Stages/Copy into the game/pakchunk97-Ouninpohja_P = Ouninpohja 2",
            $"Stages/Copy into the game/{list} = Fafe 1", "Stages/Copy into the game/pakchunk98-RallyStagesList~Ouninpohja_9_P = Ouninpohja 2"], Installed().OrderBy(x => x.Contains('~')).ToArray());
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

    /// <summary>The Toyota GR Yaris Rally1: three sets in 1.0, then one, without "pakchunk98-" in its name. Each fake set lists its files in its .utoc.</summary>
    [Theory]
    [InlineData(true, "pakchunk98-Yaris_P")]
    [InlineData(false, "pakchunk98-Yaris_P")]
    [InlineData(true, "Yaris_P")]
    public void The_old_files_of_a_mod_go_when_its_new_version_has_others(bool on, string newName)
    {
        using var f = new FakeGame();
        static IEnumerable<string> Holds(PakSet s) => File.ReadAllText(s.Files.Single(x => x.EndsWith(".utoc"))).Split(' ').Select(n => $"../../../acr/Content/{n}.uasset");
        void Put(string dir, string set, string holds) { foreach (var e in new[] { ".pak", ".utoc", ".ucas" }) f.Write(Path.Combine(dir, set + e), holds); }
        string Pack(string name, params (string Set, string Holds)[] sets)
        {
            var path = Path.Combine(f.Root, name + ".zip");
            using var z = ZipFile.Open(path, ZipArchiveMode.Create);
            foreach (var (set, holds) in sets)
                foreach (var e in new[] { ".pak", ".utoc", ".ucas" })
                    using (var w = new StreamWriter(z.CreateEntry($"acr/Content/Paks/~mods/Cars/Yaris/{set}{e}").Open())) w.Write(holds);
            return path;
        }
        var root = on ? f.Game.ModsDir : f.Game.DisabledModsDir;
        var dir = Path.Combine(root, "Cars", "My Yaris");
        const string main = "BC_Yaris DA_Yaris SM_Body Data/DT_Cars", tyres = "DA_Tyre Data/DT_Tires", diff = "Data/DT_DiffRamps";
        (string, string)[] v1 = [("pakchunk98-Yaris_P", main), ("pakchunk100-YarisTires_P", tyres), ("pakchunk99-YarisDiff_P", diff)];
        foreach (var (set, holds) in v1) Put(dir, set, holds);
        // not the mod's: a patch over it, an add-on with a file of its own, one named otherwise, and another mod of a like name elsewhere
        Put(dir, "Yaris_9_P", "DA_Yaris");
        Put(dir, "YarisSkin_P", "DA_Yaris T_MySkin");
        Put(dir, "Other_P", "DA_Yaris");
        Put(Path.Combine(root, "Cars", "Else"), "pakchunk97-Yaris_P", "BC_Else SM_Else Data/DT_Cars");
        Put(Path.Combine(root, "Cars", "Far"), "YarisDamp_P", "DA_Tyre");
        f.Write(Path.Combine(dir, "readme.txt"));
        string[] kept = ["Cars/Else/pakchunk97-Yaris_P", "Cars/Far/YarisDamp_P", "Cars/My Yaris/Other_P", "Cars/My Yaris/YarisSkin_P", "Cars/My Yaris/Yaris_9_P"];
        string[] Ids() => f.Scan().Select(m => m.Id).Order(StringComparer.Ordinal).ToArray();
        InstallResult Install(string zip, out string? updates)
        {
            var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
            updates = Assert.Single(plan.Items).Updates;
            var r = ModInstaller.Install(plan, f.Game, _ => ModCategory.Car, isGameRunning: () => false, filesOf: Holds);
            Assert.Empty(r.Problems);
            Assert.All(f.Scan(), m => Assert.Equal(on, m.Enabled)); // on or off, as it was
            Assert.Empty(Directory.EnumerateFiles(f.Root, "*.acrl-*", SearchOption.AllDirectories));
            Assert.True(File.Exists(Path.Combine(dir, "readme.txt")));
            return r;
        }

        // one pak: the three old ones go, in the folder where they were
        var r = Install(Pack("v2", (newName, $"{main} {tyres} {diff} SM_New")), out var was);
        Assert.Equal(newName == "Yaris_P" ? null : "Cars/My Yaris/pakchunk98-Yaris_P", was); // two mods have the older name: not told beforehand
        Assert.Equal(kept.Append($"Cars/My Yaris/{newName}").Order(StringComparer.Ordinal), Ids());
        if (newName == "Yaris_P") Assert.Equal(("Cars/My Yaris/pakchunk98-Yaris_P", "Cars/My Yaris/Yaris_P"), (Assert.Single(r.Renamed).From, r.Renamed[0].To));
        else Assert.Empty(r.Renamed);

        // back to 1.0: the one pak goes, the three are back
        Install(Pack("v1", v1), out _);
        Assert.Equal(kept.Concat(v1.Select(s => $"Cars/My Yaris/{s.Item1}")).Order(StringComparer.Ordinal), Ids());
    }

    [Fact]
    public void An_old_file_held_open_stops_the_update_and_everything_stays()
    {
        using var f = new FakeGame();
        static IEnumerable<string> Holds(PakSet s) => ["../../../acr/Content/A.uasset"];
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars", "T"), "pakchunk98-T_P");
        var zip = Zip(f, "T.zip", "T_P.pak", "T_P.utoc", "T_P.ucas");
        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
        Assert.Equal("Cars/T/pakchunk98-T_P", Assert.Single(plan.Items).Updates);
        using (new FileStream(Path.Combine(f.Game.ModsDir, "Cars", "T", "pakchunk98-T_P.ucas"), FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            if (!OperatingSystem.IsWindows()) return; // an open file can be renamed there
            Assert.Single(ModInstaller.Install(plan, f.Game, isGameRunning: () => false, filesOf: Holds).Problems);
        }
        Assert.True(Assert.Single(f.Scan()).Set.IsComplete);
        Assert.Equal("Cars/T/pakchunk98-T_P", f.Scan()[0].Id);
        Assert.Equal(3, Directory.GetFiles(Path.Combine(f.Game.ModsDir, "Cars", "T")).Length);
    }

    [Fact]
    public void A_mod_is_known_under_its_name_with_and_without_pakchunk()
    {
        Assert.True(ModInstaller.SameName("pakchunk98-ToyotaGRYarisRally1_P", "ToyotaGRYarisRally1_P"));
        Assert.False(ModInstaller.SameName("ToyotaGRYarisRally1_9_P", "ToyotaGRYarisRally1_P"));
        Assert.False(ModInstaller.SameName("pakchunk100-ToyotaGRYarisRally1Tires_P", "ToyotaGRYarisRally1_P"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void An_install_tells_how_far_it_is(bool archive)
    {
        using var f = new FakeGame();
        var src = Zip(f, "Two.zip", "One/a_P.pak", "One/a_P.utoc", "One/a_P.ucas", "Two/b_P.pak", "Two/b_P.utoc", "Two/b_P.ucas");
        if (!archive) { var dir = Path.Combine(f.Root, "Two"); ZipFile.ExtractToDirectory(src, dir); src = dir; }
        var plan = ModInstaller.Plan(src, f.Game, f.Scan(), []);
        var seen = new List<InstallProgress>();
        var r = ModInstaller.Install(plan, f.Game, progress: seen.Add, isGameRunning: () => false);
        Assert.Empty(r.Problems);
        Assert.Equal(2, f.Scan().Count);
        Assert.Equal(seen.Select(p => p.Done).Order(), seen.Select(p => p.Done)); // never backwards
        Assert.All(seen, p => Assert.InRange(p.Done, 0, 1));
        Assert.True(seen[^1].Done > 0.9);
        Assert.Equal(archive, seen.Any(p => p.Unpacking));
        Assert.Contains(seen, p => !p.Unpacking && p.Name == "One");
        if (!archive) Assert.True(File.Exists(Path.Combine(src, "One", "a_P.pak"))); // a folder is copied, not emptied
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

public class MappingsDeniedTests
{
    [Theory]
    [InlineData("Error: OpenProcess(2644, VM_READ|QUERY_INFORMATION): Accès refusé. (0x80070005)", true)]
    [InlineData("Error: OpenProcess(2644, VM_READ|QUERY_INFORMATION): The parameter is incorrect. (0x80070057)", false)]
    [InlineData("Error: writing the file: Access is denied. (0x80070005)", false)]
    public async Task A_game_run_as_administrator_is_told_from_other_errors(string said, bool denied)
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var tool = Path.Combine(dir, "tool.cmd");
            File.WriteAllText(Path.Combine(dir, "said.txt"), said);
            File.WriteAllText(tool, "@type \"%~dp0said.txt\" 1>&2\r\n@exit /b 1\r\n");
            var r = await AcrLauncher.Content.MappingsMaker.MakeAsync(new GameInstall(dir, "1"), new LauncherSettings(), tool, cacheDir: Path.Combine(dir, "cache"), force: true);
            Assert.False(r.Ok);
            Assert.Equal(denied, r.Denied);
            Assert.Equal(denied, !r.Message.Contains("exit 1"));
        }
        finally { Directory.Delete(dir, true); }
    }
}

public class ProblemReportTests
{
    sealed class Server(System.Net.HttpStatusCode code, string answer) : HttpMessageHandler
    {
        public HttpRequestMessage? Got; public byte[]? Body;
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r, CancellationToken ct)
        {
            (Got, Body) = (r, await r.Content!.ReadAsByteArrayAsync(ct));
            return new(code) { Content = new StringContent(answer) };
        }
    }

    [Fact]
    public async Task A_report_is_sent_with_the_note_and_a_refusal_is_said()
    {
        var zip = Path.GetTempFileName();
        try
        {
            File.WriteAllBytes(zip, [0x50, 0x4b, 3, 4]);
            var s = new Server(System.Net.HttpStatusCode.OK, "{\"id\":\"K3F9QX\"}");
            Assert.Equal(("K3F9QX", null), await ProblemReport.SendAsync(zip, " é\r\nb ", true, default, s));
            Assert.Equal("%C3%A9%0Ab", s.Got!.Headers.GetValues("x-report-note").Single());
            Assert.Equal("1", s.Got.Headers.GetValues("x-report-crash").Single());
            Assert.Equal(4, s.Body!.Length);
            // the Discord name first, kept even when it is the Windows user name; without a message too
            foreach (var (note, sent) in new[] { ("it closed", $"From: {Environment.UserName}\n\nit closed"), ("", $"From: {Environment.UserName}") })
            {
                await ProblemReport.SendAsync(zip, note, false, default, s, $" {Environment.UserName}\r\n");
                Assert.Equal(sent, Uri.UnescapeDataString(s.Got!.Headers.GetValues("x-report-note").Single()));
            }
            await ProblemReport.SendAsync(zip, "hi", false, default, s, "  ");
            Assert.Equal("hi", s.Got!.Headers.GetValues("x-report-note").Single());
            foreach (var (code, answer) in new[] { (System.Net.HttpStatusCode.TooManyRequests, "{}"), (System.Net.HttpStatusCode.ServiceUnavailable, "{}"), (System.Net.HttpStatusCode.BadGateway, ""), (System.Net.HttpStatusCode.OK, "<html>"), (System.Net.HttpStatusCode.OK, "{}") })
            {
                var (id, error) = await ProblemReport.SendAsync(zip, "", false, default, new Server(code, answer));
                Assert.Null(id);
                Assert.False(string.IsNullOrEmpty(error));
            }
        }
        finally { File.Delete(zip); }
    }

    [Fact]
    public void Steam_accounts_and_the_rating_number_are_taken_out()
    {
        var t = ProblemReport.Anonymize("id 76561190000000000, \"CatalogVoter\": \"0123456789abcdef0123456789abcdef\", 1", @"C:\Users\Zed", "Zed");
        Assert.Equal("id <steam id>, \"CatalogVoter\": \"\", 1", t);
    }

    [Fact]
    public void The_actions_log_keeps_the_crashed_session_and_its_end()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        string Read(string f)
        {
            using var s = new FileStream(Path.Combine(dir, f), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            return new StreamReader(s).ReadToEnd();
        }
        try
        {
            ActionLog.Start(dir);
            using (ActionLog.During("merging")) ActionLog.Add("two\nlines");
            ActionLog.Status("Picture 1 of 20");
            ActionLog.Status("Picture 2 of 20");
            var log = Read("actions.log"); // while it is being written
            Assert.Contains("merging…", log);
            Assert.Contains("merging: ended", log);
            Assert.Contains("two lines", log);
            Assert.Contains("Picture 1", log);
            Assert.DoesNotContain("Picture 2", log);

            ActionLog.Start(dir); // no End: it crashed
            ActionLog.LastOneCrashed();
            ActionLog.End();
            ActionLog.Add("after the end");
            ActionLog.Start(dir);
            Assert.Contains("two lines", Read("actions.crashed.log"));
            Assert.Contains("closed", Read("actions.previous.log"));
            Assert.DoesNotContain("after the end", Read("actions.previous.log"));

            ActionLog.Start(dir, maxBytes: 4000);
            for (var i = 0; i < 500; i++) ActionLog.Add($"line {i}.");
            Assert.InRange(new FileInfo(Path.Combine(dir, "actions.log")).Length, 1000, 4500);
            Assert.Contains("line 499.", Read("actions.log"));
            Assert.Matches(@"^\d\d:\d\d:", Read("actions.log"));
        }
        finally { ActionLog.End(); Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_crash_is_noticed_once_and_a_normal_end_is_not_one()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            Assert.False(CrashWatch.Start(dir));
            var mine = Directory.GetFiles(dir).Single();
            var gone = Path.Combine(dir, "2147483646.txt"); // no such process
            File.Copy(mine, gone);
            Assert.True(CrashWatch.Start(dir));
            Assert.False(CrashWatch.Start(dir));
            File.WriteAllText(gone, "another copy|0.0.1");
            Assert.False(CrashWatch.Start(dir));
            File.Copy(mine, gone);
            File.SetLastWriteTime(gone, DateTime.Now.AddMilliseconds(-Environment.TickCount64).AddHours(-1)); // the PC was restarted since
            Assert.False(CrashWatch.Start(dir));
            CrashWatch.End();
            Assert.Empty(Directory.GetFiles(dir));
        }
        finally { CrashWatch.End(); Directory.Delete(dir, true); }
    }

    static byte[] SaveWithCar(string car, string firstOption = "StartingTime")
    {
        static byte[] S(string s) => [.. BitConverter.GetBytes(s.Length + 1), .. System.Text.Encoding.ASCII.GetBytes(s), 0];
        byte[] body = [87, 0, 0, 0, 1, 0, 8, 0, 0, 0, 1, .. S("AlsaceS2MunsterFullReverse"), .. S(car), 3, 0, 0, 0,
            .. S("/Script/acr.WeatherOptions/" + firstOption), .. S("(TimeSeconds=32400.000000)"), .. S(car), 1, 2, 3];
        return [.. "GVAS"u8, 9, 9, .. S("PlayerSaveGameData"), .. BitConverter.GetBytes(body.Length), .. body];
    }

    [Fact]
    public void A_last_car_that_is_gone_becomes_a_stock_car()
    {
        // longer, shorter and as long: only the name and the two sizes change, the car's other mentions stay
        foreach (var gone in new[] { "ToyotaGRYarisRally2LF", "X7R1", "AcrXsPeugeot208R5" })
        {
            var save = SaveWithCar(gone);
            var made = LastCar.With(save, LastCar.Fallback)!;
            Assert.Equal(LastCar.Fallback, LastCar.Read(made));
            Assert.Equal(save.Length + LastCar.Fallback.Length - gone.Length, made.Length);
            Assert.Equal(save, LastCar.With(made, gone));
        }
        // the weather options come in any order (report GXDCS6: Preset first)
        foreach (var first in new[] { "Preset", "TimeSpeed" })
        {
            var save = SaveWithCar("AudiQuattroS1E2", first);
            Assert.Equal("AudiQuattroS1E2", LastCar.Read(save));
            Assert.Equal(LastCar.Fallback, LastCar.Read(LastCar.With(save, LastCar.Fallback)!));
            Assert.Equal(save, LastCar.With(LastCar.With(save, LastCar.Fallback)!, "AudiQuattroS1E2"));
        }
        // not laid out as known: left alone
        var odd = SaveWithCar("X7R1");
        Assert.Null(LastCar.With([.. odd, 0], LastCar.Fallback));
        Assert.Null(LastCar.With(odd[..^1], LastCar.Fallback));
        Assert.Null(LastCar.With(odd, "not a row!"));

        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "PlayerDataSaveSlot.sav");
            string[] stock = ["AlpineA110", "HyundaiI20NRally2"];
            Assert.Null(LastCar.Repair(stock, [], path)); // no save
            File.WriteAllBytes(path, SaveWithCar("FordFocusWRC01"));
            Assert.Null(LastCar.Repair([], [], path)); // the cars aren't known
            Assert.Null(LastCar.Repair(stock, ["fordfocuswrc01"], path)); // still there
            Assert.Equal(SaveWithCar("FordFocusWRC01"), File.ReadAllBytes(path));
            Assert.Equal("FordFocusWRC01", LastCar.Repair(stock, [], path));
            Assert.Equal("HyundaiI20NRally2", LastCar.Read(path));
            Assert.Equal(SaveWithCar("FordFocusWRC01"), File.ReadAllBytes(path + ".lastcar.bak"));
            Assert.Null(LastCar.Repair(stock, [], path)); // once
        }
        finally { Directory.Delete(dir, true); }
    }

    /// <summary>A save with the lists of the cars and locations used last, before the selected car.</summary>
    static byte[] SaveWithUsed(string selected, params (string Car, int Day)[] used)
    {
        static byte[] S(string s) => [.. BitConverter.GetBytes(s.Length + 1), .. System.Text.Encoding.ASCII.GetBytes(s), 0];
        static byte[] L((string Name, int Day)[] l) => [.. BitConverter.GetBytes(l.Length), .. l.SelectMany(e => (byte[])[.. S(e.Name), .. BitConverter.GetBytes(new DateTime(2026, 12, e.Day).Ticks)])];
        byte[] body = [87, 0, 0, 0, 0, 0, 0, 0, .. L(used), .. L([("Greece", 26), ("Wales", 3)]), 7, 0, 0, .. S("GreeceS4LoutrakiFullForward"), .. S(selected), 3, 0, 0, 0,
            .. S("/Script/acr.WeatherOptions/StartingTime"), .. S("(TimeSeconds=32400.000000)"), 1, 2, 3];
        return [.. "GVAS"u8, 9, 9, .. S("PlayerSaveGameData"), .. BitConverter.GetBytes(body.Length), .. body];
    }

    [Fact]
    public void The_menu_shows_the_car_used_last_so_that_one_is_repaired_too()
    {
        var dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            var path = Path.Combine(dir, "PlayerDataSaveSlot.sav");
            string[] stock = ["AlpineA110", "HyundaiI20NRally2"];
            string? Fix(byte[] save, params string[] mods) { File.WriteAllBytes(path, save); return LastCar.Repair(stock, mods, path); }

            // gone in both, the stock car driven before, then never driven (it is added)
            Assert.Equal("Gone", Fix(SaveWithUsed("Gone", ("AlpineA110", 5), ("Gone", 20), ("HyundaiI20NRally2", 2))));
            Assert.Equal(("HyundaiI20NRally2", "HyundaiI20NRally2"), (LastCar.Read(path), LastCar.ReadMenu(path)));
            Assert.Equal("Gone", Fix(SaveWithUsed("Gone", ("Gone", 20))));
            Assert.Equal(("HyundaiI20NRally2", "HyundaiI20NRally2"), (LastCar.Read(path)!.Replace("Hyundaii20", "HyundaiI20"), LastCar.ReadMenu(path)!.Replace("Hyundaii20", "HyundaiI20")));
            Assert.Null(LastCar.Repair(stock, [], path)); // once

            // gone in one of them only: the other one's car stays
            Assert.Equal("Gone", Fix(SaveWithUsed("AlpineA110", ("AlpineA110", 5), ("Gone", 20))));
            Assert.Equal(("AlpineA110", "AlpineA110"), (LastCar.Read(path), LastCar.ReadMenu(path)));
            Assert.Equal("Gone", Fix(SaveWithUsed("Gone", ("AlpineA110", 5), ("Mod", 20)), "Mod"));
            Assert.Equal(("Mod", "Mod"), (LastCar.Read(path), LastCar.ReadMenu(path)));

            // nothing gone: not touched
            var fine = SaveWithUsed("Mod", ("AlpineA110", 25), ("Mod", 20));
            Assert.Null(Fix(fine, "mod"));
            Assert.Equal(fine, File.ReadAllBytes(path));
            // only the date changes when the car is in the list
            var made = LastCar.With(fine, "Mod")!;
            Assert.Equal(fine.Length, made.Length);
            Assert.InRange(fine.Zip(made).Count(b => b.First != b.Second), 1, 8);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Only_one_launcher_opens_at_a_time()
    {
        // each launcher on a thread of its own: a mutex belongs to its thread
        static T On<T>(Func<T> f) { T r = default!; var t = new Thread(() => r = f()); t.Start(); t.Join(); return r; }
        var name = "AcrTest." + Guid.NewGuid().ToString("N");
        using var first = SingleInstance.Claim(name)!;
        Assert.NotNull(first);
        Assert.Null(On(() => SingleInstance.Claim(name))); // still starting
        var shown = 0;
        first.Show = () => { shown++; return Task.CompletedTask; };
        Assert.Null(On(() => SingleInstance.Claim(name)));
        Assert.Null(On(() => SingleInstance.Claim(name)));
        Assert.Equal(2, shown);
        first.Show = () => new TaskCompletionSource().Task; // frozen: nobody is locked out
        Assert.NotNull(On(() => SingleInstance.Claim(name, TimeSpan.FromSeconds(1))));
        first.Dispose(); // closed: the next one opens at once
        Assert.True(On(() => { using var next = SingleInstance.Claim(name, TimeSpan.FromSeconds(5)); return next != null; }));
    }

    [Fact]
    public void Windows_crash_notes_keep_neither_the_pc_nor_the_account()
    {
        const string e = "<Event xmlns='x'><System><EventID>1000</EventID><TimeCreated SystemTime='2026-12-24T09:14:00Z'/><Computer>MY-PC</Computer><Security UserID='S-1-5'/></System><EventData><Data Name='AppName'>{0}</Data><Data>bad&amp;.dll</Data></EventData></Event>";
        var t = CrashWatch.Pick(e.Replace("{0}", "AcrLauncher.exe") + e.Replace("{0}", "other.exe"));
        Assert.Equal(new[] { "2026-12-24T09:14:00Z", "  AcrLauncher.exe", "  bad&.dll" }, t.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')));
    }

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
