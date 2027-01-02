using AcrLauncher.Core;

namespace AcrLauncher.Core.Tests;

public class TableModsTests
{
    [Theory]
    [InlineData("pakchunk0-Windows", 3)]
    [InlineData("pakchunk98-RallyCarCatalog_P", 103)]
    [InlineData("zz_pmvoice_P", 103)]
    [InlineData("zz_mod_1_P", 203)]   // _n_P: 100 × (n + 1)
    [InlineData("zz_mod_2_P", 303)]
    [InlineData(TableMods.Stem, 1003)]
    public void Pak_order_follows_the_engine_rule(string name, int order) => Assert.Equal(order, TableMods.PakOrder(name));

    [Fact]
    public void A_mod_packed_in_another_format_is_told_apart()
    {
        var f = new FakeGame();
        void Utoc(string path, byte version) => File.WriteAllBytes(path, [.. "-==--==--==--==-"u8, version, 0, 0, 0]);
        foreach (var n in new[] { "today_P", "z_Old_P", "odd_P" }) f.IoStoreSet(f.Game.ModsDir, n);
        Utoc(Path.Combine(f.Game.ModsDir, "today_P.utoc"), 8);
        Utoc(Path.Combine(f.Game.ModsDir, "z_Old_P.utoc"), 6);
        File.WriteAllText(Path.Combine(f.Game.ModsDir, "odd_P.utoc"), "not one");
        var global = Path.Combine(f.Game.PaksDir, "global.utoc");
        if (File.Exists(global)) File.Delete(global);
        Assert.False(IoStoreToc.OtherFormat(f.Game, f.Mod("z_Old_P"))); // the game's isn't known: no guess
        Utoc(global, 8);
        Assert.False(IoStoreToc.OtherFormat(f.Game, f.Mod("today_P")));
        Assert.True(IoStoreToc.OtherFormat(f.Game, f.Mod("z_Old_P")));
        Assert.False(IoStoreToc.OtherFormat(f.Game, f.Mod("odd_P")));
    }

    /// <summary>retoc stops at a package without a name, whatever it is asked to unpack (report JTKCTS).</summary>
    [Theory]
    [InlineData((byte)0x8, 0, false)]
    [InlineData((byte)0x8, 1, false)]
    [InlineData((byte)0x8, 3, true)]
    [InlineData((byte)0xA, 3, true)]  // a list encrypted with the game's key
    [InlineData((byte)0, 3, false)]   // no list at all: retoc passes over it
    public void A_mod_with_a_package_missing_from_its_file_list_is_told_apart(byte flags, int packages, bool unlisted)
    {
        using var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, "mod_P");
        File.Move(IoStoreTocTests.Utoc(flags, (flags & 2) != 0, chunks: packages), Path.Combine(f.Game.ModsDir, "mod_P.utoc"), true);
        Assert.Equal(unlisted, IoStoreToc.Unlisted(f.Mod("mod_P")));
        Assert.Equal(unlisted, IoStoreToc.StopsRetoc(f.Game, f.Mod("mod_P")));
    }

    [Fact]
    public void A_mod_with_missing_files_is_left_out()
    {
        using var f = new FakeGame();
        var game = new GameInstall(f.Root, "a build of this test's own"); // the game's file list is kept per build
        void Set(string dir, string name, string file)
        {
            f.IoStoreSet(dir, name);
            File.Move(IoStoreTocTests.Utoc(0x8, false, file), Path.Combine(dir, name + ".utoc"), true);
        }
        Set(game.PaksDir, "pakchunk0-Windows", "acr/Content/Data/DT_X.uasset");
        foreach (var n in new[] { "whole", "half" })
        {
            Set(game.ModsDir, n + "Tables_P", "acr/Content/Data/DT_X.uasset");
            Set(game.ModsDir, n + "Stage_P", "acr/Content/Levels/" + n + ".umap");
        }
        List<string> Read()
        {
            var mods = ModScanner.ScanAll(game);
            var names = TableMods.Find(game, mods).Select(t => t.Mod.Name).Concat(TableMods.FindLevels(game, mods).Select(l => l.Mod.Name)).Order().ToList();
            Assert.Equal(names, ModFixes.Candidates(mods).Select(m => m.Name).Order());
            Assert.Equal(names, mods.Where(m => m.Readable).Select(m => m.Name).Order());
            return names;
        }
        Assert.Equal(["halfStage_P", "halfTables_P", "wholeStage_P", "wholeTables_P"], Read());
        foreach (var n in new[] { "halfTables_P", "halfStage_P" })
            foreach (var e in new[] { ".pak", ".ucas" }) File.Delete(Path.Combine(game.ModsDir, n + e));
        Assert.Equal(["wholeStage_P", "wholeTables_P"], Read());
    }

    [Fact]
    public void The_merged_pak_loads_after_ordinary_mods() =>
        Assert.True(TableMods.PakOrder(TableMods.Stem) > TableMods.PakOrder("pakchunk98-RallyCarCatalog_P"));

    [Theory]
    [InlineData("acr/Content/Data/Database/Main/CarSelection/DT_Cars", true)]
    [InlineData("acr/Content/Data/Audio/PrivateIntegrationData/FMBL_BankLookup", true)]
    [InlineData("acr/Content/Cars/Yaris/SK_Yaris", false)]
    public void Tables_are_DT_and_FMBL_assets(string path, bool table) => Assert.Equal(table, TableMods.IsTable(path));

    static (FakeGame Game, List<TableMods.TableMod> Found) Setup()
    {
        var f = new FakeGame();
        f.IoStoreSet(f.Game.ModsDir, "pakchunk98-Catalog_P");
        var found = new List<TableMods.TableMod> { new(f.Mod("pakchunk98-Catalog_P"), ["acr/Content/X/DT_Cars"]) };
        return (f, found);
    }

    static TableMods.State Merged(string build, IEnumerable<TableMods.TableMod> mods, int version = TableMods.MergeVersion) => new()
    {
        Version = version,
        BuildId = build,
        Mods = mods.ToDictionary(m => m.Mod.Id, m => m.Fingerprint, StringComparer.OrdinalIgnoreCase),
    };

    const string Variants = "acr/Content/Data/Database/Main/TrackSelection/DT_TracksVariants", Tracks = "acr/Content/Data/Database/Main/TrackSelection/DT_Tracks",
        Liveries = "acr/Content/Data/Database/Main/Customization/DT_Liveries";

    static AcrLauncher.Content.TableMerge.Copy Copy(string mod, string table, bool sound, params string[]? rows) => new(mod, mod, table, () => sound, () => rows);

    [Fact]
    public void A_list_that_cant_be_merged_but_holds_everything_is_used_as_it_is()
    {
        var (asIs, noStages) = AcrLauncher.Content.TableMerge.Unsure(
            [Copy("semetin", Variants, true, "S1"), Copy("builder", Variants, false, "game", "s1", "B1"), Copy("builder", Tracks, true, "B")], _ => ["Game"]);
        Assert.Equal("builder", asIs[Variants]);
        Assert.Single(asIs);
        Assert.Empty(noStages);
    }

    [Fact]
    public void A_stage_list_that_cant_be_merged_and_lacks_others_leaves_its_mods_stages_out_whole()
    {
        // S1 isn't in the builder's; its Tracks can't be used as it is either then: half a stage crashes the game
        var (asIs, noStages) = AcrLauncher.Content.TableMerge.Unsure(
            [Copy("semetin", Variants, true, "S1"), Copy("builder", Variants, false, "Game", "B1"), Copy("builder", Tracks, false, "Game", "B"),
             Copy("builder", Liveries, false, "Game", "L")], _ => ["Game"]);
        Assert.Equal(["builder"], noStages);
        Assert.Equal([Liveries], asIs.Keys);
    }

    [Fact]
    public void A_copy_that_doesnt_load_last_or_cant_be_read_at_all_isnt_used_as_it_is()
    {
        var (asIs, noStages) = AcrLauncher.Content.TableMerge.Unsure(
            [Copy("old", Variants, false, "Game", "S1", "O"), Copy("new", Variants, true, "S1"), Copy("car", Liveries, false, null)], _ => ["Game"]);
        Assert.Empty(asIs);
        Assert.Equal(["old"], noStages);
    }

    [Fact]
    public void Up_to_date_merge_needs_nothing()
    {
        var (f, found) = Setup();
        using var _ = f;
        Assert.Equal(TableMods.Need.None, TableMods.Decide(found, true, Merged("123", found), "123"));
    }

    [Fact]
    public void A_game_update_asks_for_a_new_merge()
    {
        var (f, found) = Setup();
        using var _ = f;
        Assert.Equal(TableMods.Need.GameUpdated, TableMods.Decide(found, true, Merged("122", found), "123"));
    }

    [Fact]
    public void Never_merged_or_pak_missing()
    {
        var (f, found) = Setup();
        using var _ = f;
        Assert.Equal(TableMods.Need.NotMerged, TableMods.Decide(found, true, null, "123"));
        Assert.Equal(TableMods.Need.NotMerged, TableMods.Decide(found, false, Merged("123", found), "123"));
    }

    [Fact]
    public void A_changed_or_added_mod_asks_for_a_new_merge()
    {
        var (f, found) = Setup();
        using var _ = f;
        var state = Merged("123", found);
        File.SetLastWriteTimeUtc(found[0].Mod.Files.First(x => x.EndsWith(".utoc")), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(TableMods.Need.ModsChanged, TableMods.Decide(found, true, state, "123"));

        f.IoStoreSet(f.Game.ModsDir, "zz_Other_P");
        var two = found.Append(new TableMods.TableMod(f.Mod("zz_Other_P"), ["acr/Content/X/DT_Cars"])).ToList();
        Assert.Equal(TableMods.Need.ModsChanged, TableMods.Decide(two, true, Merged("123", found), "123"));
    }

    [Fact]
    public void A_pak_from_an_older_merge_asks_for_a_new_merge()
    {
        var (f, found) = Setup();
        using var _ = f;
        Assert.Equal(TableMods.Need.LauncherUpdated, TableMods.Decide(found, true, Merged("123", found, version: 0), "123"));
        Assert.Equal(TableMods.Need.LauncherUpdated, TableMods.Decide(found, true, Merged("123", found, version: TableMods.MergeVersion - 1), "123"));
        // a game update says more than a launcher update
        Assert.Equal(TableMods.Need.GameUpdated, TableMods.Decide(found, true, Merged("122", found, version: 0), "123"));
    }

    [Fact]
    public void A_leftover_merged_pak_without_table_mods_is_flagged()
    {
        Assert.Equal(TableMods.Need.OwnPakLeft, TableMods.Decide([], true, null, "123"));
        Assert.Equal(TableMods.Need.None, TableMods.Decide([], false, null, "123"));
    }

    [Fact]
    public void State_round_trips_in_a_test_folder()
    {
        var before = TableMods.StatePath;
        var dir = Path.Combine(Path.GetTempPath(), "acrl-tables-" + Guid.NewGuid().ToString("N"));
        try
        {
            TableMods.StatePath = Path.Combine(dir, "tables_merge.json");
            TableMods.SaveState(new TableMods.State { Version = TableMods.MergeVersion, BuildId = "26756580", Mods = { ["a/b_P"] = "1:2" }, Tables = ["acr/Content/X/DT_Cars"] });
            var s = TableMods.LoadState()!;
            Assert.Equal("26756580", s.BuildId);
            Assert.Equal(TableMods.MergeVersion, s.Version);
            Assert.Equal("1:2", s.Mods["A/B_P"]); // ids compare case-insensitively after loading too
            Assert.Equal(["acr/Content/X/DT_Cars"], s.Tables);
        }
        finally { TableMods.StatePath = before; try { Directory.Delete(dir, true); } catch { } }
    }
}

public class TableModsNameTests
{
    [Fact]
    public void The_old_zz_name_is_still_the_launchers_own_pak()
    {
        using var f = new FakeGame();
        f.IoStoreSet(TableMods.Dir(f.Game), "zz_AcrLauncherTables_9_P");
        f.IoStoreSet(TableMods.Dir(f.Game), TableMods.Stem);
        Assert.All(f.Scan(), m => Assert.True(TableMods.IsOwn(m)));
        Assert.DoesNotContain("zz_", TableMods.Stem);
    }

    [Fact]
    public void A_versioned_copy_s_full_enum_names_are_shortened_to_the_game_s()
    {
        // pakchunk99-Registro_9_P: "Could not serialize EnumProperty value EWeatherType::WT_CLEAR as ByteProperty"
        const string E = "UAssetAPI.PropertyTypes.Objects.EnumPropertyData, UAssetAPI";
        var row = Newtonsoft.Json.Linq.JObject.Parse($$"""
            { "Value": [
              { "$type": "{{E}}", "EnumType": "EWeatherType", "Value": "EWeatherType::WT_CLEAR" },
              { "$type": "{{E}}", "EnumType": "EWeatherType", "Value": "EWeatherType::WT_STORM" },
              { "ArrayType": "EnumProperty", "Value": [ { "$type": "{{E}}", "EnumType": null, "Value": "EWeatherType::WT_LIGHT_RAIN" } ] },
              { "$type": "{{E}}", "EnumType": "EOther", "Value": "EOther::A" },
              { "$type": "{{E}}", "EnumType": "EFull", "Value": "EFull::A" },
              { "$type": "{{E}}", "EnumType": "EWeatherType", "Value": "WT_HEAVY_RAIN" },
              { "$type": "{{E}}", "EnumType": "EWeatherType", "Value": "EWeatherType::WT_UNKNOWN" }
            ] }
            """);
        string[] weather = ["WT_CLEAR", "WT_LIGHT_RAIN", "WT_HEAVY_RAIN", "WT_STORM"];
        AcrLauncher.Content.TableMerge.ShortEnumNames(row, e => e switch
        {
            "EWeatherType" => weather,
            "EFull" => ["EFull::A", "A"], // the mappings list the full name: left as it is
            _ => null,                    // an enum the mappings don't know: left as it is
        });
        var v = (Newtonsoft.Json.Linq.JArray)row["Value"]!;
        Assert.Equal("WT_CLEAR", v[0]["Value"]!.ToString());
        Assert.Equal("WT_STORM", v[1]["Value"]!.ToString());
        // a map's or an array's element is written as a name, full in the game's tables too (DT_Cars)
        Assert.Equal("EWeatherType::WT_LIGHT_RAIN", v[2]["Value"]![0]!["Value"]!.ToString());
        Assert.Equal("EOther::A", v[3]["Value"]!.ToString());
        Assert.Equal("EFull::A", v[4]["Value"]!.ToString());
        Assert.Equal("WT_HEAVY_RAIN", v[5]["Value"]!.ToString());
        Assert.Equal("EWeatherType::WT_UNKNOWN", v[6]["Value"]!.ToString());
    }

    static PakMod Pak(string id) => new()
    {
        Id = id, Enabled = true, Directory = "", Set = new PakSet { BaseName = id[(id.LastIndexOf('/') + 1)..], Files = [] },
    };
    static TableMods.LevelMod Stage(string id) => new(Pak(id), ["acr/Content/Levels/X"]);
    static TableMods.State Merged(params TableMods.LevelMod[] seen) => new()
    {
        Version = TableMods.MergeVersion, BuildId = "1", Tables = ["t"],
        Levels = seen.ToDictionary(l => l.Mod.Id, l => l.Fingerprint),
    };

    [Fact]
    public void A_stage_the_merge_has_not_looked_at_asks_for_a_merge()
    {
        var a = Stage("Stages/Cicekly/pakchunk99-X_P");
        Assert.Equal(TableMods.Need.StagesWithoutEntry, TableMods.Decide([], false, null, "1", [a]));
        Assert.Equal(TableMods.Need.StagesWithoutEntry, TableMods.Decide([], true, Merged(), "1", [a]));
        Assert.Equal(TableMods.Need.None, TableMods.Decide([], true, Merged(a), "1", [a]));
        // looked at, nothing could be made of it: no pak, and no nagging
        var none = Merged(a); none.Tables = [];
        Assert.Equal(TableMods.Need.None, TableMods.Decide([], false, none, "1", [a]));
    }

    [Fact]
    public void A_stage_with_a_made_entry_that_goes_asks_for_a_merge()
    {
        var a = Stage("Stages/A/a_P"); var b = Stage("Stages/B/b_P");
        var s = Merged(a, b); s.Stages["AFull"] = a.Mod.Id;
        Assert.Equal(TableMods.Need.None, TableMods.Decide([], true, s, "1", [a, b]));
        Assert.Equal(TableMods.Need.None, TableMods.Decide([], true, s, "1", [a])); // b had an entry of its own
        Assert.Equal(TableMods.Need.StagesChanged, TableMods.Decide([], true, s, "1", [b]));
        Assert.Equal(TableMods.Need.StagesChanged, TableMods.Decide([], true, s, "2", [a, b]));
        Assert.Equal(TableMods.Need.OwnPakLeft, TableMods.Decide([], true, s, "1", []));
    }

    [Theory]
    [InlineData("Stages/Cicekly/pakchunk99-WrcgZZStage_tk_ss2_P", "Cicekly")]
    [InlineData("zzz_My_Stage_100_P", "My Stage")]
    [InlineData("Stages/pakchunk99-Foo_P", "Foo")]
    public void Stage_names(string id, string name) => Assert.Equal(name, TableMods.StageName(id));

    [Fact]
    public void A_rally_two_mods_share_keeps_both_mods_stages()
    {
        static string Ref(string table, string row) =>
            $$"""{"StructType":"DBReference","Name":"0","Value":[{"Name":"Table","Value":"{{table}}"},{"Name":"Row","Value":"{{row}}"}]}""";
        static Newtonsoft.Json.Linq.JToken Row(string tracks, string events) => Newtonsoft.Json.Linq.JToken.Parse(
            $$"""{"Name":"CoteOpale","Value":[{"$type":"SetPropertyData","Name":"Tracks","Value":[{{tracks}}]},{"$type":"SetPropertyData","Name":"RaceEventTypes","Value":[{{events}}]}]}""");
        var table = Newtonsoft.Json.Linq.JObject.Parse("""{"Imports":[],"Exports":[]}""");
        var known = new Dictionary<string, HashSet<string>> { ["Tracks"] = ["Camiers", "Frencq"] };
        var later = Row(Ref("Tracks", "Frencq"), "");
        var kept = AcrLauncher.Content.TableMerge.KeepStages(table,
            Row(Ref("Tracks", "Camiers") + "," + Ref("Tracks", "Frencq") + "," + Ref("Tracks", "Gone"), Ref("RaceEventTypes", "FreePractice")), later, known);
        Assert.Equal(["Tracks: Camiers"], kept);
        Assert.Equal(2, later["Value"]![0]!["Value"]!.Count());
        Assert.Empty(later["Value"]![1]!["Value"]!); // the events are the later mod's to say
    }

    [Fact]
    public void Rallies_of_the_same_name_become_one()
    {
        static string Ref(string name, string table, string row) =>
            $$"""{"StructType":"DBReference","Name":"{{name}}","Value":[{"Name":"Table","Value":"{{table}}"},{"Name":"Row","Value":"{{row}}"}]}""";
        static string Rally(string row, string name, string country, string track) =>
            $$"""{"Name":"{{row}}","Value":[{"Name":"Name","CultureInvariantString":"{{name}}","Value":null},{{Ref("Country", "Countries", country)}},{"$type":"SetPropertyData","Name":"Tracks","Value":[{{Ref("0", "Tracks", track)}} ] } ] }""";
        static Newtonsoft.Json.Linq.JObject Table(params string[] rows) => Newtonsoft.Json.Linq.JObject.Parse(
            $$"""{"Imports":[],"Exports":[{"$type":"UAssetAPI.ExportTypes.DataTableExport, UAssetAPI","OuterIndex":0,"Table":{"Data":[{{string.Join(",", rows)}} ] } } ] }""");
        var doc = Table(Rally("CoteOpale", "Rallye du Touquet", "France", "Camiers"), Rally("Other", "Rallye du Touquet", "Belgium", "X"),
            Rally("Touquet", "Rallye du Touquet", "France", "Crequy"));
        var rows = (Newtonsoft.Json.Linq.JArray)doc["Exports"]![0]!["Table"]!["Data"]!;
        var same = AcrLauncher.Content.TableMerge.SameRallies(rows, new AcrLauncher.Content.TableMerge.Report());
        Assert.Equal("Touquet", Assert.Single(same).Value);
        AcrLauncher.Content.TableMerge.JoinRallies("DT_TracksLocations", doc, same);
        Assert.Equal(["Other", "Touquet"], rows.Select(r => (string)r["Name"]!));
        Assert.Equal(2, rows[1]["Value"]![2]!["Value"]!.Count());
        var tracks = Table($$"""{"Name":"Camiers","Value":[{{Ref("Location", "TracksLocations", "CoteOpale")}}]}""");
        AcrLauncher.Content.TableMerge.JoinRallies("DT_Tracks", tracks, same);
        Assert.Equal("Touquet", (string?)tracks.SelectToken("Exports[0].Table.Data[0].Value[0].Value[1].Value"));
    }

    [Fact]
    public void An_empty_list_without_a_type_has_one_while_its_table_is_written()
    {
        static UAssetAPI.UnrealTypes.FName N(string s) => UAssetAPI.UnrealTypes.FName.DefineDummy(null, s);
        var empty = new UAssetAPI.PropertyTypes.Objects.SetPropertyData(N("Value")) { ArrayType = null, Value = [] };
        var named = new UAssetAPI.PropertyTypes.Objects.ArrayPropertyData(N("Other")) { ArrayType = N("IntProperty"), Value = [] };
        var row = new UAssetAPI.PropertyTypes.Structs.StructPropertyData(N("Row")) { Value =
            [new UAssetAPI.PropertyTypes.Structs.StructPropertyData(N("DataLayers")) { Value = [empty, named] }] };
        var asset = new UAssetAPI.UAsset(UAssetAPI.UnrealTypes.EngineVersion.VER_UE5_6)
            { Exports = [new UAssetAPI.ExportTypes.NormalExport { Data = [row] }] };
        using (AcrLauncher.Content.EmptyLists.Typed(asset))
        {
            Assert.NotNull(empty.ArrayType);
            Assert.Equal("IntProperty", named.ArrayType.ToString());
        }
        Assert.Null(empty.ArrayType);
    }

    [Fact]
    public void The_merged_pak_loads_after_every_table_mod()
    {
        static TableMods.TableMod T(string n) => new(Pak(n), []);
        Assert.Equal(TableMods.Stem, TableMods.StemAfter([T("a_P"), T("b_8_P")]));
        foreach (var high in new[] { "a_9_P", "b_20_P", "zzz_c_100_P" })
        {
            var stem = TableMods.StemAfter([T("a_P"), T(high)]);
            Assert.True(TableMods.PakOrder(stem) > TableMods.PakOrder(high));
            Assert.True(TableMods.IsOwn(Pak(stem)));
        }
        Assert.True(TableMods.IsOwn(Pak("zz_AcrLauncherTables_9_P")));
        Assert.False(TableMods.IsOwn(Pak("AcrLauncherTablesX_9_P")));
    }
}
