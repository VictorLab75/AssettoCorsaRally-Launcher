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
}
