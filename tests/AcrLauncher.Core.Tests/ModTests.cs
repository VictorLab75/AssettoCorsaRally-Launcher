using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

/// <summary>Builds a throwaway game folder; never touches the real install.</summary>
public sealed class FakeGame : IDisposable
{
    public string Root { get; } = Path.Combine(Path.GetTempPath(), "acrl-test-" + Guid.NewGuid().ToString("N"));
    public GameInstall Game { get; }

    public FakeGame()
    {
        Game = new GameInstall(Root, "123");
        Directory.CreateDirectory(Game.ModsDir);
        Directory.CreateDirectory(Game.Ue4ssModsDir);
        // a UE4SS of the player's: features that need one don't put the launcher's in (Ue4ssRuntime)
        File.WriteAllText(Path.Combine(Game.Ue4ssDir, "UE4SS.dll"), "stub");
    }

    public string Write(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public void IoStoreSet(string dir, string baseName)
    {
        foreach (var e in new[] { ".pak", ".utoc", ".ucas" }) Write(Path.Combine(dir, baseName + e), baseName + e);
    }

    public List<PakMod> Scan() => ModScanner.ScanAll(Game);
    public PakMod Mod(string id) => Scan().Single(m => m.Id == id);

    public void Dispose() { try { Directory.Delete(Root, true); } catch { } }
}

public class ModTwinsTests
{
    /// <summary>Real files on disk; what each set holds is given by its folder and name.</summary>
    static List<ModTwin> Find(FakeGame f, Func<PakMod, string[]> holds) => ModTwins.Find(f.Scan(), m => holds(m).ToHashSet());

    [Fact]
    public void A_new_version_beside_the_old_one_is_found_and_one_is_kept_on()
    {
        using var f = new FakeGame();
        var old = Path.Combine(f.Game.DisabledModsDir, "Stages", "Lake");
        var fresh = Path.Combine(f.Game.ModsDir, "Lake v2");
        foreach (var s in new[] { "Lake_P", "LakeExtra_P" }) { f.IoStoreSet(old, s); f.IoStoreSet(fresh, s); }
        foreach (var x in Directory.GetFiles(old)) File.SetLastWriteTime(x, DateTime.Now.AddDays(-3));
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "Other_P");

        var twin = Assert.Single(Find(f, m => ["a", "b", m.Name]));
        Assert.Equal(["Lake v2", "Stages/Lake"], twin.Copies.Select(c => c.Folder)); // newest first
        Assert.All(twin.Copies, c => Assert.Equal(2, c.Mods.Count));

        ModTwins.Keep(f.Game, twin, twin.Copies[1], () => false); // the old one, which was off
        Assert.Equal(["Stages/Lake/LakeExtra_P", "Stages/Lake/Lake_P"], f.Scan().Where(m => m.Folder != "Cars").Select(m => m.Id).Order(StringComparer.OrdinalIgnoreCase));
        Assert.All(f.Scan(), m => Assert.True(m.Enabled && m.Set.IsComplete));
        Assert.Empty(Find(f, m => ["a", "b", m.Name]));
    }

    [Fact]
    public void Other_mods_with_the_same_name_are_left_alone()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "A"), "pakchunk99-Mods_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "B"), "pakchunk99-Mods_P");
        Assert.Empty(Find(f, m => [m.Folder + "1", m.Folder + "2", "shared", m.Folder + "3"]));
    }

    [Fact]
    public void Copies_that_are_all_off_ask_nothing()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "A"), "X_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "B"), "X_P");
        Assert.Empty(Find(f, _ => ["a"]));
    }

    [Fact]
    public void A_stage_under_two_names_and_a_copy_in_the_same_folder_are_found()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Stages", "V1"), "StageV1_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Stages", "V2"), "StageV2_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Stages", "Light"), "StageLight_P"); // changes the same level, little else
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "Car_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "Car_P - Copy");
        var found = Find(f, m => m.Folder == "Cars" ? ["car"] : m.Name == "StageLight_P" ? ["Levels/S.umap"] : ["Levels/S.umap", "x", "y", "z", m.Name]);
        Assert.Equal(["Car_P", "StageV1_P"], found.Select(t => t.Name).Select(n => n == "StageV2_P" ? "StageV1_P" : n));
        Assert.All(found, t => Assert.Equal(2, t.Copies.Count));
        Assert.NotEqual(found[0].Key, found[1].Key);
    }

    [Fact]
    public void A_copy_deleted_meanwhile_is_no_error()
    {
        using var f = new FakeGame();
        var gone = Path.Combine(f.Game.ModsDir, "A");
        f.IoStoreSet(gone, "X_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "B"), "X_P");
        var twin = Assert.Single(Find(f, _ => ["a"]));
        var before = twin.Key;
        Directory.Delete(gone, true);
        Assert.NotEqual(before, twin.Key); // read again on every scan: it threw, and the box stayed with dead buttons
        Assert.Empty(Find(f, _ => ["a"]));
    }

    [Fact]
    public void Nothing_is_deleted_while_the_game_runs()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "A"), "X_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "B"), "X_P");
        var twin = Assert.Single(Find(f, _ => ["a"]));
        Assert.Throws<ModOperationException>(() => ModTwins.Keep(f.Game, twin, twin.Copies[0], () => true));
        Assert.Equal(2, f.Scan().Count);
    }
}

public class ScanTests
{
    [Fact]
    public void Every_set_is_a_mod_with_a_logical_id()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "pakchunk98-Yaris_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "pakchunk98-Other_P");
        f.IoStoreSet(f.Game.ModsDir, "zz_Loose_P");
        f.Write(Path.Combine(f.Game.ModsDir, "Cars", "readme.txt"));
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked", "Turini Copy"), "pakchunk97-TuriniCopy_P");

        var mods = f.Scan().ToDictionary(m => m.Id);

        Assert.Equal(["Cars/pakchunk98-Other_P", "Cars/pakchunk98-Yaris_P", "Repacked/Turini Copy/pakchunk97-TuriniCopy_P", "zz_Loose_P"],
            mods.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray());
        Assert.Equal(3, mods["Cars/pakchunk98-Yaris_P"].Files.Count());
        Assert.DoesNotContain(mods.Values.SelectMany(m => m.Files), p => p.EndsWith("readme.txt"));
        Assert.False(mods["Repacked/Turini Copy/pakchunk97-TuriniCopy_P"].Enabled);
        Assert.Equal("Repacked/Turini Copy", mods["Repacked/Turini Copy/pakchunk97-TuriniCopy_P"].Folder);
    }

    [Fact]
    public void Incomplete_iostore_set_is_flagged()
    {
        using var f = new FakeGame();
        var dir = Path.Combine(f.Game.ModsDir, "Broken");
        f.Write(Path.Combine(dir, "a_P.pak"));
        f.Write(Path.Combine(dir, "a_P.utoc"));
        var mod = Assert.Single(f.Scan());
        Assert.Contains(mod.Warnings, w => w.Contains(".ucas"));
    }

    [Fact]
    public void Missing_roots_scan_empty()
    {
        using var f = new FakeGame();
        Assert.Empty(f.Scan());
    }
}

public class TreeTests
{
    [Fact]
    public void Folder_with_several_mods_is_a_group_and_single_mod_folder_is_a_mod()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "yaris_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "other_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Skip Intro"), "zz_SkipIntro_P");
        f.IoStoreSet(f.Game.ModsDir, "zz_Loose_P");
        // Repacked: subfolder mods, split between enabled and disabled
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Repacked", "Registry"), "reg_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked", "Turini Copy"), "turini_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked", "Elatia Copy"), "elatia_P");

        var top = ModTree.Build(f.Scan()).ToDictionary(n => n.Name);

        Assert.Equal(["Cars", "Repacked", "Skip Intro", "zz_Loose_P"], top.Keys.Order(StringComparer.OrdinalIgnoreCase).ToArray());

        var cars = top["Cars"];
        Assert.True(cars.IsGroup);
        Assert.Equal(["other_P", "yaris_P"], cars.Children.Select(c => c.Name).ToArray());
        Assert.True(cars.Enabled);

        var skip = top["Skip Intro"];
        Assert.False(skip.IsGroup);           // one set: shown as the folder
        Assert.Equal("Skip Intro", skip.Path);

        var repacked = top["Repacked"];
        Assert.True(repacked.IsGroup);
        Assert.Null(repacked.Enabled);        // mixed
        Assert.Equal(["Elatia Copy", "Registry", "Turini Copy"], repacked.Children.Select(c => c.Name).ToArray());
        Assert.All(repacked.Children, c => Assert.False(c.IsGroup));
        Assert.Equal("Repacked/Turini Copy", repacked.Children.Single(c => c.Name == "Turini Copy").Path);

        Assert.False(top["zz_Loose_P"].IsGroup);
    }

    [Fact]
    public void Folder_holding_one_folder_is_shown_merged()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Pack", "Inner"), "a_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Pack", "Inner"), "b_P");
        var node = Assert.Single(ModTree.Build(f.Scan()));
        Assert.Equal("Pack/Inner", node.Name);
        Assert.Equal("Pack/Inner", node.Path);
        Assert.True(node.IsGroup);
        Assert.Equal(2, node.Children.Count);
    }

    [Fact]
    public void Select_by_group_path_or_mod_id()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Repacked", "A"), "a_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Repacked", "B"), "b_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "RepackedOther"), "c_P");
        var mods = f.Scan();
        Assert.Equal(2, ModTree.Select(mods, "Repacked").Count);   // not RepackedOther
        Assert.Single(ModTree.Select(mods, "Repacked/A"));
        Assert.Single(ModTree.Select(mods, "Repacked/B/b_P"));
        Assert.Empty(ModTree.Select(mods, "Nope"));
    }
}

public class StoreTests
{
    static readonly Func<bool> NotRunning = () => false;

    [Fact]
    public void Disable_then_enable_round_trips_and_leaves_other_files()
    {
        using var f = new FakeGame();
        var dir = Path.Combine(f.Game.ModsDir, "Stage X");
        f.IoStoreSet(dir, "pakchunk99-X_P");
        f.Write(Path.Combine(dir, "notes.txt"));

        ModStore.SetEnabled(f.Game, f.Mod("Stage X/pakchunk99-X_P"), false, NotRunning);

        Assert.True(File.Exists(Path.Combine(f.Game.DisabledModsDir, "Stage X", "pakchunk99-X_P.ucas")));
        Assert.False(File.Exists(Path.Combine(dir, "pakchunk99-X_P.ucas")));
        Assert.True(File.Exists(Path.Combine(dir, "notes.txt"))); // non-pak files stay, so the folder stays

        ModStore.SetEnabled(f.Game, f.Mod("Stage X/pakchunk99-X_P"), true, NotRunning);
        Assert.Equal("pakchunk99-X_P.ucas", File.ReadAllText(Path.Combine(dir, "pakchunk99-X_P.ucas")));
        Assert.False(Directory.Exists(Path.Combine(f.Game.DisabledModsDir, "Stage X"))); // emptied folder removed
        Assert.True(Directory.Exists(f.Game.DisabledModsDir)); // store root kept
    }

    [Fact]
    public void Group_toggle_moves_every_member_and_fixes_a_mixed_group()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Repacked", "Registry"), "reg_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked", "Turini Copy"), "turini_P");
        f.IoStoreSet(Path.Combine(f.Game.DisabledModsDir, "Repacked", "Elatia Copy"), "elatia_P");

        var group = ModTree.Build(f.Scan()).Single(n => n.Name == "Repacked");
        ModStore.SetEnabled(f.Game, group.AllMods, true, NotRunning);
        Assert.True(ModTree.Build(f.Scan()).Single(n => n.Name == "Repacked").Enabled);
        Assert.False(Directory.Exists(Path.Combine(f.Game.DisabledModsDir, "Repacked")));

        ModStore.SetEnabled(f.Game, ModTree.Select(f.Scan(), "Repacked"), false, NotRunning);
        Assert.False(ModTree.Build(f.Scan()).Single(n => n.Name == "Repacked").Enabled);
        Assert.False(Directory.Exists(Path.Combine(f.Game.ModsDir, "Repacked")));
        Assert.Equal(3, Directory.GetFiles(Path.Combine(f.Game.DisabledModsDir, "Repacked"), "*", SearchOption.AllDirectories).Length / 3);
    }

    [Fact]
    public void Group_toggle_is_all_or_nothing()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "G", "A"), "a_P");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "G", "B"), "b_P");
        f.Write(Path.Combine(f.Game.DisabledModsDir, "G", "B", "b_P.ucas"), "old"); // clash on the second member

        Assert.Throws<ModOperationException>(() => ModStore.SetEnabled(f.Game, ModTree.Select(f.Scan(), "G"), false, NotRunning));
        Assert.True(File.Exists(Path.Combine(f.Game.ModsDir, "G", "A", "a_P.ucas"))); // first member not moved either
    }

    [Fact]
    public void Loose_set_moves_to_store_root()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, "zz_SkipIntro_P");
        ModStore.SetEnabled(f.Game, f.Mod("zz_SkipIntro_P"), false, NotRunning);
        Assert.True(File.Exists(Path.Combine(f.Game.DisabledModsDir, "zz_SkipIntro_P.utoc")));
        Assert.True(Directory.Exists(f.Game.ModsDir)); // ~mods itself never removed
    }

    [Fact]
    public void Refuses_while_game_runs()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "M"), "m_P");
        Assert.Throws<ModOperationException>(() => ModStore.SetEnabled(f.Game, f.Mod("M/m_P"), false, () => true));
        Assert.True(f.Mod("M/m_P").Enabled);
    }

    [Fact]
    public void Locked_file_rolls_back()
    {
        if (!OperatingSystem.IsWindows()) return; // relies on Windows share locks
        using var f = new FakeGame();
        var dir = Path.Combine(f.Game.ModsDir, "M");
        f.IoStoreSet(dir, "m_P");
        var mod = f.Mod("M/m_P");
        // Files move in name order (.pak, .ucas, .utoc); lock the last one.
        using (new FileStream(Path.Combine(dir, "m_P.utoc"), FileMode.Open, FileAccess.Read, FileShare.None))
            Assert.Throws<ModOperationException>(() => ModStore.SetEnabled(f.Game, mod, false, NotRunning));
        Assert.Equal(3, Directory.GetFiles(dir).Length);
    }
}

public class PaksRootTests
{
    static readonly Func<bool> NotRunning = () => false;

    [Fact]
    public void Stock_containers_are_never_listed_but_other_paks_root_files_are()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.PaksDir, "pakchunk0-Windows");
        f.IoStoreSet(f.Game.PaksDir, "pakchunk12optional-Windows");
        f.Write(Path.Combine(f.Game.PaksDir, "global.utoc"));
        f.Write(Path.Combine(f.Game.PaksDir, "global.ucas"));
        f.IoStoreSet(f.Game.PaksDir, "zz_RootMod_P");
        f.IoStoreSet(Path.Combine(f.Game.PaksDir, "LogicMods"), "MyBp");
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "Cars"), "car_P");

        Assert.Equal(["Cars/car_P", "[Paks]/LogicMods/MyBp", "[Paks]/zz_RootMod_P"],
            f.Scan().Select(m => m.Id).Order(StringComparer.OrdinalIgnoreCase).ToArray());
    }

    [Fact]
    public void Paks_root_mod_round_trips_through_its_own_store_folder_with_same_id()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.PaksDir, "pakchunk0-Windows");
        f.IoStoreSet(f.Game.PaksDir, "zz_RootMod_P");
        f.IoStoreSet(Path.Combine(f.Game.PaksDir, "LogicMods"), "MyBp");

        foreach (var id in new[] { "[Paks]/zz_RootMod_P", "[Paks]/LogicMods/MyBp" })
        {
            ModStore.SetEnabled(f.Game, f.Mod(id), false, NotRunning);
            var off = f.Mod(id);
            Assert.False(off.Enabled);
            Assert.StartsWith(Path.Combine(f.Game.DisabledModsDir, "[Paks]"), off.Directory);
        }
        Assert.False(File.Exists(Path.Combine(f.Game.PaksDir, "zz_RootMod_P.ucas")));
        Assert.False(Directory.Exists(Path.Combine(f.Game.PaksDir, "LogicMods")));
        Assert.True(File.Exists(Path.Combine(f.Game.PaksDir, "pakchunk0-Windows.ucas"))); // stock untouched
        Assert.True(Directory.Exists(f.Game.PaksDir));

        foreach (var id in new[] { "[Paks]/zz_RootMod_P", "[Paks]/LogicMods/MyBp" })
            ModStore.SetEnabled(f.Game, f.Mod(id), true, NotRunning);

        Assert.True(File.Exists(Path.Combine(f.Game.PaksDir, "zz_RootMod_P.ucas")));
        Assert.True(File.Exists(Path.Combine(f.Game.PaksDir, "LogicMods", "MyBp.utoc")));
        Assert.DoesNotContain(f.Scan(), m => !m.Enabled);
    }

    [Fact]
    public void Hand_built_stock_mod_is_refused()
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.PaksDir, "pakchunk0-Windows");
        var fake = new PakMod
        {
            Id = "[Paks]/pakchunk0-Windows", Enabled = true, Directory = f.Game.PaksDir,
            Set = new PakSet { BaseName = "pakchunk0-Windows", Files = Directory.GetFiles(f.Game.PaksDir) },
        };
        Assert.Throws<ModOperationException>(() => ModStore.SetEnabled(f.Game, fake, false, NotRunning));
        Assert.Equal(3, Directory.GetFiles(f.Game.PaksDir).Length);
    }
}

public class Ue4ssTests
{
    const string Txt = """
        Rally1Effects : 1
        FreeCam : 0
        ; a comment
        Keybinds : 1
        """;

    [Fact]
    public void Launcher_folders_group_ue4ss_mods_without_moving_them()
    {
        using var f = new FakeGame();
        f.Write(Ue4ssMods.ModsTxt(f.Game), Txt);
        foreach (var n in new[] { "Rally1Effects", "FreeCam" })
            Directory.CreateDirectory(Path.Combine(f.Game.Ue4ssModsDir, n));
        Ue4ssMods.SetFolder(f.Game, "FreeCam", @" Debug\ Probes/ ");
        Ue4ssMods.SetFolder(f.Game, "Rally1Effects", "Visual");
        var mods = Ue4ssMods.List(f.Game).ToDictionary(m => m.Name);
        Assert.Equal("Debug/Probes", mods["FreeCam"].Folder);
        Assert.Equal("Visual", mods["Rally1Effects"].Folder);
        Assert.True(Directory.Exists(Path.Combine(f.Game.Ue4ssModsDir, "FreeCam"))); // the mod stays where UE4SS loads it

        Ue4ssMods.SetFolder(f.Game, "Rally1Effects", " ");
        mods = Ue4ssMods.List(f.Game).ToDictionary(m => m.Name);
        Assert.Equal("", mods["Rally1Effects"].Folder);
        Assert.Equal("Debug/Probes", mods["FreeCam"].Folder);
    }

    [Fact]
    public void Lists_folders_with_mods_txt_state()
    {
        using var f = new FakeGame();
        f.Write(Ue4ssMods.ModsTxt(f.Game), Txt);
        foreach (var n in new[] { "Rally1Effects", "FreeCam", "NewMod", "shared" })
            Directory.CreateDirectory(Path.Combine(f.Game.Ue4ssModsDir, n));
        f.Write(Path.Combine(f.Game.Ue4ssModsDir, "NewMod", "enabled.txt"), "");

        var mods = Ue4ssMods.List(f.Game).ToDictionary(m => m.Name);
        Assert.Equal(3, mods.Count); // "shared" is not a mod
        Assert.True(mods["Rally1Effects"].Enabled);
        Assert.False(mods["FreeCam"].Enabled);
        Assert.True(mods["NewMod"].Enabled);
        Assert.False(mods["NewMod"].InModsTxt);
    }

    [Fact]
    public void Set_keeps_other_lines_and_inserts_before_keybinds()
    {
        using var f = new FakeGame();
        f.Write(Ue4ssMods.ModsTxt(f.Game), Txt);
        Directory.CreateDirectory(Path.Combine(f.Game.Ue4ssModsDir, "NewMod"));
        f.Write(Path.Combine(f.Game.Ue4ssModsDir, "NewMod", "enabled.txt"), "");

        Ue4ssMods.SetEnabled(f.Game, "FreeCam", true);
        Ue4ssMods.SetEnabled(f.Game, "NewMod", false);

        var lines = File.ReadAllLines(Ue4ssMods.ModsTxt(f.Game));
        Assert.Equal(["Rally1Effects : 1", "FreeCam : 1", "; a comment", "NewMod : 0", "Keybinds : 1"],
            lines.Select(l => l.Trim()).ToArray());
        Assert.False(Ue4ssMods.List(f.Game).Single(m => m.Name == "NewMod").Enabled);

        Ue4ssMods.SetEnabled(f.Game, "NewMod", true);
        Assert.True(File.Exists(Path.Combine(f.Game.Ue4ssModsDir, "NewMod", "enabled.txt")));
    }
}

public class VdfTests
{
    [Fact]
    public void Reads_manifest_values_and_library_paths()
    {
        const string acf = "\"AppState\"\n{\n\t\"appid\"\t\t\"3917090\"\n\t\"installdir\"\t\t\"Assetto Corsa Rally\"\n\t\"buildid\"\t\t\"25170642\"\n}";
        Assert.Equal("25170642", Vdf.ReadValue(acf, "buildid"));
        Assert.Equal("Assetto Corsa Rally", Vdf.ReadValue(acf, "installdir"));

        const string libs = "\"libraryfolders\"\n{\n\"0\"\n{\n\"path\"\t\t\"C:\\\\Program Files (x86)\\\\Steam\"\n}\n\"1\"\n{\n\"path\"\t\t\"E:\\\\SteamLibrary\"\n}\n}";
        Assert.Equal([@"C:\Program Files (x86)\Steam", @"E:\SteamLibrary"], Vdf.ReadAllValues(libs, "path").ToArray());
    }

    [Fact]
    public void FromFolder_reads_build_from_sibling_manifest()
    {
        using var f = new FakeGame();
        var steamapps = Path.Combine(f.Root, "steamapps");
        var root = Path.Combine(steamapps, "common", "Assetto Corsa Rally");
        Directory.CreateDirectory(root);
        File.WriteAllText(Path.Combine(steamapps, "appmanifest_3917090.acf"), "\"buildid\"\t\t\"42\"");
        Assert.Equal("42", GameInstall.FromFolder(root).BuildId);
    }

    [Fact]
    public void A_mod_there_on_and_off_counts_once_as_the_one_that_is_on()
    {
        static PakMod Mod(string id, bool on, string dir) => new() { Id = id, Enabled = on, Directory = dir, Set = new PakSet { BaseName = id.Split('/')[^1], Files = [] } };
        var one = ModScanner.OnePerId([Mod("[Paks]/Stage_P", false, "off"), Mod("[Paks]/stage_p", true, "on"), Mod("Cars/A_P", false, "off")]);
        Assert.Equal(["on", "off"], one.Select(m => m.Directory));
    }
}
