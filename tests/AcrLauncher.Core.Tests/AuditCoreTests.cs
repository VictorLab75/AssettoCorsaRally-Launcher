using System.IO.Compression;
using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class AuditInstallTests
{
    static string Zip(FakeGame f, string name, params string[] entries)
    {
        var path = Path.Combine(f.Root, name);
        using var z = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var e in entries)
            using (var w = new StreamWriter(z.CreateEntry(e).Open())) w.Write("new " + e);
        return path;
    }

    static List<string> Marked(FakeGame f) => Directory.EnumerateFiles(f.Root, "*.acrl-*", SearchOption.AllDirectories).ToList();

    [Fact]
    public void One_dropped_container_file_brings_its_whole_set()
    {
        using var f = new FakeGame();
        var dir = Path.Combine(f.Root, "Downloads");
        f.IoStoreSet(dir, "a_P");
        f.IoStoreSet(dir, "b_P");
        var plan = ModInstaller.Plan(Path.Combine(dir, "a_P.utoc"), f.Game, f.Scan(), []);
        Assert.Equal(["a_P.pak", "a_P.ucas", "a_P.utoc"], Assert.Single(plan.Items).Files.Order(StringComparer.Ordinal));

        Assert.Empty(ModInstaller.Install(plan, f.Game, isGameRunning: () => false).Problems);
        Assert.True(Assert.Single(f.Scan()).Set.IsComplete);
        Assert.Empty(Marked(f));
    }

    [Fact]
    public void Half_a_container_set_is_refused()
    {
        using var f = new FakeGame();
        var pak = f.Write(Path.Combine(f.Root, "Downloads", "a_P.pak"));
        f.Write(Path.Combine(f.Root, "Downloads", "a_P.utoc"));
        Assert.Contains(".ucas", Assert.Throws<ModOperationException>(() => ModInstaller.Plan(pak, f.Game, f.Scan(), [])).Message);

        // in an archive: the rest of it still goes in
        var zip = Zip(f, "Two.zip", "One/a_P.pak", "One/a_P.utoc", "Two/b_P.pak", "Two/b_P.utoc", "Two/b_P.ucas");
        var r = ModInstaller.Install(ModInstaller.Plan(zip, f.Game, f.Scan(), []), f.Game, isGameRunning: () => false);
        Assert.Contains(".ucas", Assert.Single(r.Problems));
        Assert.Equal("b_P", Assert.Single(f.Scan()).Name);
    }

    [Fact]
    public void A_pak_alone_does_not_update_a_whole_set()
    {
        using var f = new FakeGame();
        f.IoStoreSet(Path.Combine(f.Game.ModsDir, "A"), "a_P");
        var pak = f.Write(Path.Combine(f.Root, "Downloads", "a_P.pak"), "new");
        var r = ModInstaller.Install(ModInstaller.Plan(pak, f.Game, f.Scan(), []), f.Game, isGameRunning: () => false);
        Assert.Single(r.Problems);
        Assert.Equal("a_P.pak", File.ReadAllText(Path.Combine(f.Game.ModsDir, "A", "a_P.pak")));
    }

    [Fact]
    public void An_update_of_several_sets_puts_each_where_it_is_installed()
    {
        using var f = new FakeGame();
        var on = Path.Combine(f.Game.ModsDir, "Cars", "A");
        var off = Path.Combine(f.Game.DisabledModsDir, "Stages", "B");
        f.IoStoreSet(on, "a_P");
        f.IoStoreSet(off, "b_P");
        var zip = Zip(f, "Pack.zip", "a_P.pak", "a_P.utoc", "a_P.ucas", "b_P.pak", "b_P.utoc", "b_P.ucas");
        var r = ModInstaller.Install(ModInstaller.Plan(zip, f.Game, f.Scan(), []), f.Game, isGameRunning: () => false);
        Assert.Empty(r.Problems);
        Assert.Equal(["Cars/A/a_P", "Stages/B/b_P"], f.Scan().Select(m => m.Id).Order(StringComparer.Ordinal));
        Assert.Equal("new a_P.ucas", File.ReadAllText(Path.Combine(on, "a_P.ucas")));
        Assert.Equal("new b_P.ucas", File.ReadAllText(Path.Combine(off, "b_P.ucas")));
        Assert.Empty(Marked(f));
    }

    [Fact]
    public void A_mods_loose_sound_banks_go_into_the_games_fmod_folder_but_never_over_its_own()
    {
        using var f = new FakeGame();
        var banks = ModInstaller.BanksDir(f.Game);
        var stock = f.Write(Path.Combine(banks, "EngExh", "General", "Stock.bank"), "stock");
        var zip = Zip(f, "Evo.zip", "Evo/acr/Content/Paks/e_P.pak", "Evo/acr/Content/Paks/e_P.utoc", "Evo/acr/Content/Paks/e_P.ucas",
            "Evo/acr/Content/FMOD/Desktop/Evo8/Evo8_Exhaust.bank", "Evo/acr/Content/FMOD/Desktop/EngExh/General/Stock.bank");
        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
        var b = Assert.Single(plan.Items, i => i.Kind == InstallKind.Banks);
        Assert.Equal(["EngExh/General/Stock.bank", "Evo8/Evo8_Exhaust.bank"], b.Files.Order(StringComparer.Ordinal));

        var r = ModInstaller.Install(plan, f.Game, isGameRunning: () => false);
        Assert.Contains("Stock.bank", Assert.Single(r.Problems));
        Assert.Equal("stock", File.ReadAllText(stock));
        Assert.Equal("new Evo/acr/Content/FMOD/Desktop/Evo8/Evo8_Exhaust.bank", File.ReadAllText(Path.Combine(banks, "Evo8", "Evo8_Exhaust.bank")));
        Assert.Single(f.Scan());
        Assert.Single(r.Installed);

        // an update of the mod replaces its own bank
        var zip2 = Zip(f, "Evo2.zip", "acr/Content/FMod/Desktop/Evo8/Evo8_Exhaust.bank");
        Assert.Empty(ModInstaller.Install(ModInstaller.Plan(zip2, f.Game, f.Scan(), []), f.Game, isGameRunning: () => false).Problems);
        Assert.Equal("new acr/Content/FMod/Desktop/Evo8/Evo8_Exhaust.bank", File.ReadAllText(Path.Combine(banks, "Evo8", "Evo8_Exhaust.bank")));
        Assert.Empty(Marked(f));
    }

    const string Bank = "EngExh/General/FMB_Car.bank", BankInZip = "acr/Content/FMod/Desktop/" + Bank;

    /// <summary>The game's list of its loose files, as Unreal writes it: path, tab, date.</summary>
    static void GameList(FakeGame f, params string[] banks) => f.Write(Path.Combine(f.Game.Root, GameBanks.ListName),
        string.Concat(banks.Select(b => $"acr/Content/FMod/Desktop/{b}\t2026-11-06T02:19:54.577Z\r\n").Prepend("Engine/Binaries/Win64/tbb12.dll\t2026-10-01T07:57:17.468Z\r\n")));

    static InstallResult PutIn(FakeGame f, string zip) =>
        ModInstaller.Install(ModInstaller.Plan(zip, f.Game, f.Scan(), []), f.Game, isGameRunning: () => false);

    static string Installed(FakeGame f, string text) =>
        f.Write(Path.Combine(ModInstaller.BanksDir(f.Game), "EngExh", "General", "FMB_Car.bank"), text);

    [Fact]
    public void A_bank_the_games_list_names_is_never_replaced()
    {
        using var f = new FakeGame();
        GameList(f, "ENGEXH/General/fmb_car.bank"); // told apart whatever the case
        var bank = Installed(f, "stock");
        var r = PutIn(f, Zip(f, "Car.zip", BankInZip));
        Assert.Equal(L.F("{0}: {1} would replace the game's own sound bank; left out", "Car", Bank), Assert.Single(r.Problems));
        Assert.Empty(r.Installed); // nothing of it went in
        Assert.Equal("stock", File.ReadAllText(bank));
        Assert.Empty(Marked(f));
    }

    [Fact]
    public void An_older_mod_bank_in_the_games_folder_is_replaced()
    {
        using var f = new FakeGame();
        GameList(f, "EngExh/General/FMB_Stock.bank");
        var bank = Installed(f, "older");
        var r = PutIn(f, Zip(f, "Car.zip", BankInZip));
        Assert.Empty(r.Problems);
        Assert.Equal(["Car"], r.Installed);
        Assert.Equal("new " + BankInZip, File.ReadAllText(bank));
        Assert.Empty(Marked(f));
    }

    [Fact]
    public void A_bank_already_there_as_it_is_is_left_alone()
    {
        using var f = new FakeGame();
        GameList(f, Bank); // even the game's own: nothing to say
        var bank = Installed(f, "new " + BankInZip);
        var date = new DateTime(2020, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(bank, date);
        var r = PutIn(f, Zip(f, "Car.zip", BankInZip));
        Assert.Empty(r.Problems);
        Assert.Equal(["Car"], r.Installed);
        Assert.Equal(date, File.GetLastWriteTimeUtc(bank));
    }

    [Theory]
    [InlineData(false, null)]                                // no list
    [InlineData(true, null)]                                 // a list with no bank
    [InlineData(true, "Master/General/FMB_Master.bank")]     // none in this folder
    public void A_bank_in_the_games_folder_stays_when_it_cant_be_told_whose_it_is(bool list, string? named)
    {
        using var f = new FakeGame();
        if (list) GameList(f, named == null ? [] : [named]);
        var bank = Installed(f, "whose");
        var r = PutIn(f, Zip(f, "Car.zip", BankInZip));
        Assert.Equal(L.F("{0}: {1} is already in the game and may be the game's own sound bank; left out", "Car", Bank), Assert.Single(r.Problems));
        Assert.Empty(r.Installed);
        Assert.Equal("whose", File.ReadAllText(bank));
    }

    [Fact]
    public void A_bank_spelled_in_another_case_is_the_same_bank()
    {
        using var f = new FakeGame();
        GameList(f, "EngExh/General/FMB_Stock.bank");
        var bank = Installed(f, "older");
        var zip = "acr/Content/FMod/Desktop/engexh/general/fmb_car.bank";
        Assert.Empty(PutIn(f, Zip(f, "Car.zip", zip)).Problems);
        Assert.Equal("new " + zip, File.ReadAllText(bank));
        Assert.Equal([bank], Directory.EnumerateFiles(ModInstaller.BanksDir(f.Game), "*", SearchOption.AllDirectories).ToList()); // one, spelled as it was
    }

    [Fact]
    public void A_bank_swap_stopped_half_way_gets_the_old_banks_back()
    {
        using var f = new FakeGame();
        var bank = Installed(f, "new");
        f.Write(bank + ".acrl-old", "old");
        var samples = f.Write(Path.ChangeExtension(bank, ".assets.bank"), "old");
        f.Write(samples + ".acrl-new", "new");
        Assert.True(ModInstaller.RestoreInterrupted(f.Game, () => false));
        Assert.Equal("old", File.ReadAllText(bank));
        Assert.Equal("old", File.ReadAllText(samples));
        Assert.Empty(Marked(f));
    }

    [Fact]
    public void An_archive_entry_never_leads_out_of_the_mods_folder()
    {
        using var f = new FakeGame();
        var zip = Zip(f, "Evil.zip", "Mod/Scripts/main.lua", "Mod/../../../evil.txt", "Mod/Scripts/../../evil2.txt");
        var plan = ModInstaller.Plan(zip, f.Game, f.Scan(), []);
        Assert.Equal(["Scripts/main.lua"], Assert.Single(plan.Items).Files);

        // a plan made otherwise: refused when it goes in
        var src = Path.Combine(f.Root, "src");
        f.Write(Path.Combine(src, "main.lua"));
        f.Write(Path.Combine(f.Root, "evil.txt"));
        Directory.CreateDirectory(f.Game.Ue4ssDir);
        var hand = new InstallPlan { Source = src };
        hand.Items.Add(new InstallItem { Kind = InstallKind.Pak, Name = "M", Files = ["../evil.txt"] });
        Assert.Single(ModInstaller.Install(hand, f.Game, isGameRunning: () => false).Problems);
        Assert.False(File.Exists(Path.Combine(f.Game.ModsDir, "evil.txt")));
    }

    [Fact]
    public void An_install_stopped_half_way_gets_the_old_files_back()
    {
        using var f = new FakeGame();
        var dir = Path.Combine(f.Game.ModsDir, "A");
        f.Write(Path.Combine(dir, "a_P.pak"), "new");
        f.Write(Path.Combine(dir, "a_P.pak.acrl-old"), "old");
        f.Write(Path.Combine(dir, "a_P.ucas.acrl-old"), "old");
        f.Write(Path.Combine(dir, "a_P.ucas.acrl-new"), "new");
        f.Write(Path.Combine(dir, "a_P.utoc"), "old");
        f.Write(Path.Combine(dir, "a_P.utoc.acrl-new"), "new");
        // a finished one whose old file couldn't be deleted: left as it is
        f.Write(Path.Combine(dir, "b_P.pak"), "new");
        f.Write(Path.Combine(dir, "b_P.pak.acrl-old"), "old");

        Assert.False(ModInstaller.RestoreInterrupted(f.Game, () => true));
        Assert.True(ModInstaller.RestoreInterrupted(f.Game, () => false));
        foreach (var e in new[] { ".pak", ".ucas", ".utoc" }) Assert.Equal("old", File.ReadAllText(Path.Combine(dir, "a_P" + e)));
        Assert.Equal("new", File.ReadAllText(Path.Combine(dir, "b_P.pak")));
        Assert.Equal("b_P.pak.acrl-old", Path.GetFileName(Assert.Single(Marked(f))));
    }
}

public class AuditCoreTests
{
    static string Temp()
    {
        var d = Path.Combine(Path.GetTempPath(), "acrl-audit-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(d);
        return d;
    }

    [Fact]
    public void A_damaged_settings_file_gives_the_copy_before_it_or_says_so()
    {
        var dir = Temp();
        var path = Path.Combine(dir, "settings.json");
        try
        {
            var s = LauncherSettings.Load(path);
            Assert.Null(s.LoadProblem); // no file yet: a first start
            s.HomeCar = "A"; s.Save();
            s.HomeCar = "B"; s.Save();

            File.WriteAllText(path, "{ not json");
            s = LauncherSettings.Load(path);
            Assert.Equal("A", s.HomeCar);
            Assert.Null(s.LoadProblem);
            s.Save(); // the damaged file doesn't become the good copy
            Assert.Contains("\"A\"", File.ReadAllText(path + ".prev"));

            File.WriteAllText(path, "{ not json");
            File.Delete(path + ".prev");
            s = LauncherSettings.Load(path);
            Assert.NotNull(s.LoadProblem);
            Assert.Null(s.HomeCar);
            Assert.DoesNotContain("LoadProblem", SavedText(s, path));
        }
        finally { Directory.Delete(dir, true); }
    }

    static string SavedText(LauncherSettings s, string path) { s.Save(); return File.ReadAllText(path); }

    [Fact]
    public void A_settings_file_held_by_another_program_is_not_overwritten()
    {
        var dir = Temp();
        var path = Path.Combine(dir, "settings.json");
        try
        {
            File.WriteAllText(path, "{ \"HomeCar\": \"Mine\" }");
            LauncherSettings s;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None)) s = LauncherSettings.Load(path);
            Assert.NotNull(s.LoadProblem);
            s.Save();
            Assert.Equal("Mine", LauncherSettings.Load(path).HomeCar);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Theory]
    [InlineData(@"C:\Users\Éric Dupé\x")]
    [InlineData("C:/Users/Éric Dupé/x")]
    [InlineData(@"""C:\\Users\\Éric Dupé\\x""")]
    [InlineData(@"""C:\\Users\\\u00C9ric Dup\u00E9\\x""")]
    [InlineData(@"""C:\\Users\\\u00c9ric Dup\u00e9\\x""")]
    [InlineData(@"""D:\\\u00C9ric Dup\u00E9\\x""")]
    public void The_user_name_is_taken_out_of_json_too(string text)
    {
        var t = ProblemReport.Anonymize(text, @"C:\Users\Éric Dupé", "Éric Dupé");
        Assert.DoesNotContain("ric", t);
        Assert.Matches("%USERPROFILE%|<user>", t);
    }

    [Fact]
    public void The_first_bindings_are_kept_through_several_restores()
    {
        if (GameProcess.IsRunning()) return; // the profile functions refuse while the game runs
        var saves = Temp(); var store = Temp();
        try
        {
            var file = Path.Combine(saves, "EnhancedInputUserSettings.sav");
            File.WriteAllText(file, "wheel"); Assert.Null(InputProfiles.Save("Wheel", saves, store));
            File.WriteAllText(file, "pad"); Assert.Null(InputProfiles.Save("Pad", saves, store));
            File.WriteAllText(file, "mine");
            Assert.Null(InputProfiles.Restore("Wheel", saves, store));
            Assert.Null(InputProfiles.Restore("Pad", saves, store));
            Assert.Equal("mine", File.ReadAllText(file + ".launcher-original"));
            Assert.Equal("wheel", File.ReadAllText(file + ".launcher-before-restore"));
        }
        finally { Directory.Delete(saves, true); Directory.Delete(store, true); }
    }

    [Fact]
    public void Picking_the_stored_picture_or_a_missing_one_keeps_it()
    {
        var dir = Temp();
        try
        {
            var src = Path.Combine(dir, "a.png"); File.WriteAllBytes(src, [1]);
            var store = Path.Combine(dir, "store");
            var kept = CustomImages.Store(store, src, "car:x");
            Assert.Equal(kept, CustomImages.Store(store, kept, "car:x"));
            Assert.Throws<FileNotFoundException>(() => CustomImages.Store(store, Path.Combine(dir, "gone.jpg"), "car:x"));
            Assert.Equal(kept, Assert.Single(Directory.GetFiles(store)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_stock_list_with_an_unreadable_container_is_not_kept()
    {
        using var f = new FakeGame();
        f.Write(Path.Combine(f.Game.PaksDir, "pakchunk0-Windows.utoc"), "cut short");
        var game = new GameInstall(f.Root, Guid.NewGuid().ToString("N"));
        Assert.NotSame(TableMods.StockAssets(game), TableMods.StockAssets(game));
    }
}
