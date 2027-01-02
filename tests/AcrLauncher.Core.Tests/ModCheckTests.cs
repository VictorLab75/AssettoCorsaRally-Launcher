using AcrLauncher.Content;

namespace AcrLauncher.Core.Tests;

/// <summary>The dot of the mod manager: what a car or stage mod should bring.</summary>
public class ModCheckTests
{
    const string Level = "acr/Content/Levels/X", Pics = "/Game/Data/UITextures/X/", Car = "acr/Content/Data/Vehicles/MyCar/";

    static PakMod Mod(string id, bool on = true) => new()
    {
        Id = id, Enabled = on, Directory = "", Set = new PakSet { BaseName = id.Split('/')[^1], Files = [id + ".pak", id + ".utoc", id + ".ucas"] },
    };

    static ContentImage Img(string kind, string mod, string? path = null) => new(kind, path ?? Pics + "T_" + kind + ".T_" + kind, new ContentSource(mod, true));

    static StageEntry Stage(string mod, params ContentImage[] images) =>
        new("XFull", "X", "X Full", "X", "X", 5, "Gravel", new ContentSource(mod, true), images)
        {
            LocationName = "Rally X", CountryName = "France", LocationDescription = "Text", Elevation = (10, 90), RoadWidth = 4, Sectors = 2, Difficulty = 3, Level = Level,
        };

    static readonly string[] Kinds = ["Variant", "Lobby", "Map", "Elevation", "Location", "LocationLogo"];
    static string File(string kind) => "acr/Content/Data/UITextures/X/T_" + kind + ".uasset";

    static Dictionary<string, ModCheck> Run(ContentCatalog cat, IReadOnlyList<PakMod> mods, Dictionary<string, string[]> paths, string[]? names = null,
        (string, string)[]? links = null, string[]? banks = null, params (string Id, string Row)[] rows) => new ModChecks
    {
        Catalog = cat, Mods = mods, Paths = paths.ToDictionary(p => p.Key, p => p.Value.ToHashSet(StringComparer.OrdinalIgnoreCase)),
        InGame = p => p.Contains("/Stock/"), Rows = rows.ToLookup(r => r.Id, r => r.Row), NamesIn = (_, _) => names ?? [],
        Links = (_, _) => links ?? [], BankInstalled = b => banks?.Contains(b) == true,
        LevelLinks = (m, level) => [.. (links ?? []).Where(l => l.Item1.StartsWith(level) && paths[m.Id].Contains(l.Item1))],
        Mentions = (_, package, name) => (names ?? []).Contains(package + "#" + name),
        Textures = m => [.. paths[m.Id].Where(p => p.EndsWith(".ubulk")).Select(p => (Path.GetFileNameWithoutExtension(p), p.Contains("Big") ? 85L << 20 : 1))],
        SizeOf = (m, p) => p.Contains("Same") ? 1 : m.Id.Length, WeatherRows = new HashSet<string> { "Alsace" },
        Presets = new Dictionary<string, string> { ["MyPresets"] = "acr/Content/Data/CarSetups/DA_MyCarPresets.uasset" },
        Gears = new Dictionary<string, string> { ["OtherSet0"] = "acr/Content/Stock/Other_GearSet_0.uasset", ["MySet0"] = Car + "DA_MyCar_GearSet_0.uasset" },
        Verdict = m => m.Name == "old" ? ModFixes.Verdict.CantFix : null,
    }.Run();

    [Fact]
    public void A_whole_stage_is_ok_even_when_its_menu_rows_are_in_another_mod()
    {
        var cat = new ContentCatalog();
        cat.Stages.Add(Stage("menu", [.. Kinds.Select(k => Img(k, "menu"))]));
        var r = Run(cat, [Mod("menu"), Mod("level"), Mod("voices")],
            new() { ["menu"] = [.. Kinds.Select(File)], ["level"] = [Level + ".umap"], ["voices"] = ["acr/Content/Data/Pacenote/A.uasset"] }, rows: ("menu", "stage:XFull"));
        Assert.True(r["menu"].Ok);
        Assert.True(r["level"].Ok);
        Assert.False(r.ContainsKey("voices")); // neither a car nor a stage: no dot
    }

    [Fact]
    public void What_a_stage_lacks_is_named()
    {
        var cat = new ContentCatalog();
        // the game's blank plate and a map that isn't in any mod
        cat.Stages.Add(Stage("m", [.. Kinds.Select(k => k == "LocationLogo" ? Img(k, "m", "/Game/Stock/T_RallyPlateGeneric.T_RallyPlateGeneric") : Img(k, "m"))]) with { Elevation = null });
        var c = Run(cat, [Mod("m")], new() { ["m"] = [Level + ".umap", .. Kinds.Where(k => k != "Map").Select(File)] }, rows: ("m", "stage:XFull"))["m"];
        Assert.False(c.Ok);
        Assert.Equal(["Rally plate", "Menu pictures", "Stage data"], c.Items.Where(i => !i.Met && i.Main).Select(i => i.Label));
        Assert.Equal("map", c.Items.Single(i => i.Label == "Menu pictures").Detail);
    }

    [Fact]
    public void Another_mods_older_entry_of_a_level_isnt_counted()
    {
        // a registry with a copy of all the tables of its author's game: an entry of this level from before its pictures were renamed
        var cat = new ContentCatalog();
        cat.Stages.Add(Stage("m", [.. Kinds.Select(k => Img(k, "m"))]));
        cat.Stages.Add(Stage("registry") with { Row = "OldXFull" });
        var paths = new Dictionary<string, string[]> { ["m"] = [Level + ".umap", .. Kinds.Select(File)], ["registry"] = [], ["rows"] = [] };
        (string, string)[] rows = [("m", "stage:XFull"), ("registry", "stage:OldXFull")];
        foreach (var on in new[] { false, true })
            Assert.True(Run(cat, [Mod("m"), Mod("registry", on)], paths, rows: rows)["m"].Ok);

        // no entry of its own: the one of a mod that is on, before the one of a mod that is off
        cat.Stages[0] = Stage("rows", [.. Kinds.Select(k => Img(k, "m"))]);
        rows[0] = ("rows", "stage:XFull");
        Assert.True(Run(cat, [Mod("m"), Mod("rows"), Mod("registry", false)], paths, rows: rows)["m"].Ok);
        Assert.False(Run(cat, [Mod("m"), Mod("rows", false), Mod("registry")], paths, rows: rows)["m"].Ok);
    }

    [Fact]
    public void A_level_without_a_menu_entry_is_bad()
    {
        var c = Run(new ContentCatalog(), [Mod("m")], new() { ["m"] = [Level + ".umap", "acr/Content/Levels/X/_Generated_/A.umap"] })["m"];
        Assert.False(c.Ok);
        Assert.Contains(c.Items, i => i.Label == "Entry in the stage menu" && !i.Met);
    }

    [Fact]
    public void A_car_needs_its_sound_bank_but_not_its_dirt_maps()
    {
        var cat = new ContentCatalog();
        string[] kinds = ["Car", "Top", "Back", "Left"];
        cat.Cars.Add(new CarEntry("MyCar", "My Car", "Ford", "Rally2", 2019, new ContentSource("c", true), [.. kinds.Select(k => Img(k, "c"))])
        { VehicleId = "MyCar", Liveries = [new LiveryEntry("L", "L", Img("Car", "c"), false)] });
        var bc = Car + "BC_MyCar.uasset";
        var paths = new Dictionary<string, string[]> { ["c"] = [bc, "acr/Content/V/SK_Body.uasset", "acr/Content/V/MI_Paint.uasset", "acr/Content/V/T_MyDust_M.uasset", "acr/Content/V/T_NoDamage.uasset", .. kinds.Select(File)] };
        (string, string)[] links = [(bc, "acr/Content/V/SK_Body.uasset"), ("acr/Content/V/SK_Body.uasset", "acr/Content/V/MI_Paint.uasset"),
            ("acr/Content/V/MI_Paint.uasset", "acr/Content/V/T_MyDust_M.uasset"), ("acr/Content/V/MI_Paint.uasset", "acr/Content/V/T_NoDamage.uasset")];
        string[] names = ["/Game/Banks/EngExh/General/FMB_MyCar", "/Game/Banks/EngExh/General/FMB_MyCarAssets"];

        var ok = Run(cat, [Mod("c")], paths, names, links, ["FMB_MyCar.bank", "FMB_MyCar.assets.bank"], ("c", "car:MyCar"))["c"];
        Assert.True(ok.Ok);
        Assert.Equal("mud, damage", ok.Items.Single(i => i.Label == "Dust, mud and damage maps").Detail);
        Assert.False(ok.Items.Single(i => i.Label == "Parts that come off").Met);

        var silent = Run(cat, [Mod("c")], paths, names, links, ["FMB_MyCar.bank"], ("c", "car:MyCar"))["c"];
        Assert.False(silent.Ok);
        Assert.Equal("missing: FMB_MyCar.assets.bank", silent.Items.Single(i => i.Label == "Sound bank (FMOD)").Detail);
    }

    [Fact]
    public void A_part_held_by_a_mod_that_is_off_is_named()
    {
        var cat = new ContentCatalog();
        cat.Stages.Add(Stage("menu", [.. Kinds.Select(k => Img(k, "menu"))]));
        var r = Run(cat, [Mod("menu"), Mod("level", on: false)], new() { ["menu"] = [.. Kinds.Select(File)], ["level"] = [Level + ".umap"] }, rows: ("menu", "stage:XFull"));
        Assert.Equal("in level, which is off", r["menu"].Items.Single(i => i.Label == "Stage itself (level)").Detail);
        Assert.True(r["level"].Ok); // off: checked with all the mods, those on and those off
    }

    [Fact]
    public void What_a_level_places_is_read_from_its_cells()
    {
        var cat = new ContentCatalog();
        cat.Stages.Add(Stage("m", [.. Kinds.Select(k => Img(k, "m"))]) with { WeatherLocation = "Alsace" });
        const string cell = Level + "/_Generated_/A.umap", map = Level + ".umap";
        var paths = new Dictionary<string, string[]> { ["m"] = [map, cell, "acr/Content/Data/Pacenote/DT_PacenoteXFull.uasset", .. Kinds.Select(File)] };
        (string, string)[] links = [(map, "acr/Content/Stock/BC_WeatherActor.uasset"), (map, "acr/Content/Stock/BP_CollisionInspector.uasset"),
            (cell, "acr/Content/Stock/BC_StartSequenceTrigger.uasset"), (cell, "acr/Content/Stock/BC_CompleStartTargetPoint.uasset"),
            (cell, "acr/Content/Stock/BC_EndSequenceTrigger.uasset"), (cell, "acr/Content/Data/Pacenote/DT_PacenoteXFull.uasset")];
        string[] names = [map + "#BakedData", cell + "#RaceSector", cell + "#RespawnPlanes"];
        var whole = Run(cat, [Mod("m")], paths, names, links, rows: ("m", "stage:XFull"))["m"];
        Assert.All(whole.Items, i => Assert.True(i.Met, i.Label + ": " + i.Detail));

        // the game's notes for another stage, no finish, no damage, no respawn points: told, but still a good mod
        links[^1] = (cell, "acr/Content/Stock/DT_PacenoteMunsterFullForward.uasset");
        var poor = Run(cat, [Mod("m")], paths, names[..2], [.. links.Where(l => !l.Item2.Contains("End") && !l.Item2.Contains("Inspector"))], rows: ("m", "stage:XFull"))["m"];
        Assert.True(poor.Ok);
        Assert.False(poor.Whole);
        Assert.True(whole.Whole);
        Assert.Equal(["Pacenotes: those of another stage", "Start and finish: finish", "Timing and respawn points: respawn points", "Collisions: hits don't damage the car"],
            poor.Items.Where(i => !i.Met).Select(i => i.Label + ": " + i.Detail));
    }

    [Fact]
    public void A_car_is_told_what_it_borrows()
    {
        var cat = new ContentCatalog();
        cat.Cars.Add(new CarEntry("MyCar", "My Car", "Ford", "Rally2", 2019, new ContentSource("c", true), []) { VehicleId = "MyCar", SetupPresets = "MyPresets" });
        string bc = Car + "BC_MyCar.uasset", da = Car + "DA_MyCar.uasset", body = "acr/Content/V/SK_Body.uasset", wipers = "acr/Content/V/SK_Wipers.uasset";
        var paths = new Dictionary<string, string[]> { ["c"] = [bc, da, body, wipers, "acr/Content/Data/CarSetups/DA_MyCarPresets.uasset", Car + "DA_MyCar_GearSet_0.uasset"] };
        (string, string)[] links = [(bc, da), (bc, body), (bc, wipers), (bc, "acr/Content/Stock/AB_DriverOther.uasset"), (bc, "acr/Content/Stock/AB_CoDriverOther.uasset")];
        string Of(ModCheck c, string label) => c.Items.Single(i => i.Label == label).Detail;

        var c = Run(cat, [Mod("c")], paths, ["OtherSet0"], links, rows: ("c", "car:MyCar"))["c"];
        Assert.Equal(("", "uses another car's", "", "uses another car's", "none"), (Of(c, "Default setups"), Of(c, "Gears"), Of(c, "Wipers"), Of(c, "Driver"), Of(c, "Dashboard")));
        Assert.Equal("", Of(Run(cat, [Mod("c")], paths, ["OtherSet0", "MySet0"], links, rows: ("c", "car:MyCar"))["c"], "Gears"));
    }

    [Fact]
    public void Clashes_heavy_textures_and_outdated_mods_are_told()
    {
        string[] held = [Level + ".umap", "acr/Content/A/T_Wall.uasset", "acr/Content/A/T_Same.uasset", "acr/Content/A/T_Big.ubulk", "acr/Content/Data/Database/Main/DT_Cars.uasset"];
        var paths = new Dictionary<string, string[]>
        {
            ["Stages/One/old"] = held, ["Stages/One/patch"] = [held[1]], // the patch of the same mod: no clash
            ["Stages/Two/other_P"] = [held[1], held[2]], ["Stages/Three/same_P"] = [held[2], held[4]],
        };
        var c = Run(new ContentCatalog(), [.. paths.Keys.Select(k => Mod(k))], paths)["Stages/One/old"];
        string Of(string label) => c.Items.Single(i => i.Label == label).Detail;
        Assert.Equal("other versions of the same files in other_P", Of("No clash with your other mods"));
        Assert.Equal("8K or more: T_Big", Of("Texture sizes"));
        Assert.Equal("the game changed since, and the launcher can't adapt it", Of("Made for this version of the game"));
    }
}
