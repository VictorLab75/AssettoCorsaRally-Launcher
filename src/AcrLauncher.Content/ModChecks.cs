using System.Text;
using AcrLauncher.Core;

namespace AcrLauncher.Content;

/// <summary>One requirement of a mod: met or not, and if not what is missing. The ones that aren't <c>Main</c> are shown
/// but don't make the mod a bad one.</summary>
public sealed record CheckItem(string Label, bool Met, string Detail, bool Main = true);

/// <summary>What a car or stage mod should bring, checked. Ok: every main requirement is met.</summary>
public sealed record ModCheck(IReadOnlyList<CheckItem> Items)
{
    public bool Ok => Items.All(i => i.Met || !i.Main);
    /// <summary>The optional ones are met too.</summary>
    public bool Whole => Items.All(i => i.Met);
}

/// <summary>
/// Checks each car and stage mod against what the game needs to show and run it. Made from what the content read already
/// holds (the menu tables' rows, the file lists of the containers), plus the name list of each mod car's blueprint for its
/// sound bank and the containers' import lists for its maps, parts and what a level places: no picture, mesh or level is
/// opened, so it costs milliseconds. A mod is checked with the others that are on:
/// its menu rows or pictures may be in another container (a registry pak). One that is off is checked with all of them.
/// </summary>
public sealed class ModChecks
{
    /// <summary>Pictures that only fill a place: the game's blanks, as the launcher's made entries use them.</summary>
    static readonly string[] Blanks = ["/T_EmptyTexture", "/T_DefaultBackground", "/T_RallyPlateGeneric", "/T_Sostitution"];
    const string Vehicles = "acr/Content/Data/Vehicles/";
    /// <summary>A texture's streamed pixels from here on: 8192 x 8192 (BC1, the smallest format, takes 42 MB with its mips).</summary>
    internal const long Oversized = 40L << 20;

    public required ContentCatalog Catalog { get; init; }
    public required IReadOnlyList<PakMod> Mods { get; init; }
    /// <summary>Mod id → the packages it holds ("acr/Content/X.uasset").</summary>
    public required IReadOnlyDictionary<string, HashSet<string>> Paths { get; init; }
    public required Func<string, bool> InGame { get; init; }
    /// <summary>The "car:row" / "stage:row" entries each mod's own tables add, by mod id.</summary>
    public required ILookup<string, string> Rows { get; init; }
    /// <summary>The package names a car blueprint refers to (mod, package path), null if it can't be read.</summary>
    public required Func<PakMod, string, IReadOnlyCollection<string>?> NamesIn { get; init; }
    /// <summary>What each package of a mod reached from one of them imports: (package, imported package). Only the mod's own
    /// packages are followed.</summary>
    public required Func<PakMod, string, IReadOnlyList<(string From, string To)>> Links { get; init; }
    /// <summary>Whether a bank file ("FMB_X.bank") is installed.</summary>
    public required Func<string, bool> BankInstalled { get; init; }
    /// <summary>What a level and its streamed cells import, in one mod: (package, imported package).</summary>
    public required Func<PakMod, string, IReadOnlyList<(string From, string To)>> LevelLinks { get; init; }
    /// <summary>Whether a package's name list holds a name (read from the start of the package only).</summary>
    public required Func<PakMod, string, string, bool> Mentions { get; init; }
    /// <summary>The textures of a mod with their streamed size, the large ones.</summary>
    public required Func<PakMod, IReadOnlyList<(string Name, long Size)>> Textures { get; init; }
    /// <summary>The size of a package in a mod: the same file in two mods doesn't clash.</summary>
    public required Func<PakMod, string, long> SizeOf { get; init; }
    /// <summary>The rows of DT_WeatherConfigurations, the game's and the mods'.</summary>
    public required IReadOnlySet<string> WeatherRows { get; init; }
    /// <summary>DT_CarsPresets / DT_GearsSets row → the package it names, the game's and the mods'.</summary>
    public required IReadOnlyDictionary<string, string> Presets { get; init; }
    public required IReadOnlyDictionary<string, string> Gears { get; init; }
    /// <summary>What the mod update check found for this build of the game; null: not checked yet.</summary>
    public required Func<PakMod, ModFixes.Verdict?> Verdict { get; init; }

    // the containers of one stage look at the same level and cells: each is read once
    readonly Dictionary<(string, string), IReadOnlyList<(string From, string To)>> _levels = [];
    readonly Dictionary<(string, string, string), bool> _mentions = [];
    readonly Dictionary<(string, string), IReadOnlyCollection<string>?> _names = [];

    static V Once<K, V>(Dictionary<K, V> known, K key, Func<V> read) where K : notnull => known.TryGetValue(key, out var v) ? v : known[key] = read();

    public Dictionary<string, ModCheck> Run()
    {
        var all = new Dictionary<string, ModCheck>(StringComparer.OrdinalIgnoreCase);
        var cars = Catalog.Cars.Where(c => !c.Source.IsStock).ToList();
        var stages = Catalog.Stages.Where(s => !s.Source.IsStock).ToList();
        foreach (var mod in Mods)
        {
            if (ModStore.IsLaunchers(mod)) continue;
            var paths = Paths.GetValueOrDefault(mod.Id) ?? [];
            var rows = Rows[mod.Id].ToHashSet(StringComparer.OrdinalIgnoreCase);
            var vehicles = paths.Select(BlueprintOf).OfType<string>().Where(v => !InGame(Blueprint(v))).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var levels = paths.Where(p => p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && !p.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase) && !InGame(p))
                .Select(p => p[..^5]).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var myCars = EntriesOf(mod, cars, c => rows.Contains("car:" + c.Row), c => c.VehicleId, vehicles, c => c.Source);
            var myStages = EntriesOf(mod, stages, s => rows.Contains("stage:" + s.Row) || s.Source.ModId == mod.Id, s => s.Level, levels, s => s.Source);
            var missing = mod.Set.MissingParts().ToList();
            var files = new CheckItem(L.T("All of its files are there"), missing.Count == 0, missing.Count == 0 ? "" : L.F("missing: {0}", string.Join(", ", missing)));

            var items = new List<CheckItem>();
            if (vehicles.Count > 0 || myCars.Count > 0) items.AddRange(Cars(mod, myCars, vehicles));
            if (levels.Count > 0 || myStages.Count > 0) items.AddRange(Stages(mod, myStages, levels));
            if (items.Count > 0) items.AddRange(Any(mod, paths));
            if (items.Count > 0 || missing.Count > 0) all[mod.Id] = new ModCheck([files, .. items]);
        }
        return all;
    }

    /// <summary>What can be said of any mod: that it goes with this game and the other mods, and isn't heavier than it has to be.</summary>
    IEnumerable<CheckItem> Any(PakMod mod, HashSet<string> paths)
    {
        if (Verdict(mod) is { } v)
            yield return new(L.T("Made for this version of the game"), v != ModFixes.Verdict.CantFix, v == ModFixes.Verdict.CantFix ? L.T("the game changed since, and the launcher can't adapt it") : "", false);

        // the tables are merged by the launcher, and the containers of one folder are one mod's parts and patches
        var mine = paths.Where(p => !p.StartsWith("acr/Content/Data/Database/", StringComparison.OrdinalIgnoreCase) 
            && !Name(p).StartsWith("DT_", StringComparison.OrdinalIgnoreCase) && !Name(p).StartsWith("FMBL_", StringComparison.OrdinalIgnoreCase)).ToList();
        var clash = Mods.Where(m => m != mod && m.Enabled && !ModStore.IsLaunchers(m) && (Folder(m) == null || Folder(m) != Folder(mod)))
            .Select(m => (m.Name, N: Paths.GetValueOrDefault(m.Id) is { } other ? mine.Count(p => other.Contains(p) && SizeOf(mod, p) != SizeOf(m, p)) : 0)).Where(x => x.N > 0).ToList();
        yield return new(L.T("No clash with your other mods"), clash.Count == 0,
            clash.Count == 0 ? "" : L.F("other versions of the same files in {0}", string.Join(", ", clash.OrderByDescending(c => c.N).Take(3).Select(c => c.Name)) + (clash.Count > 3 ? $" +{clash.Count - 3}" : "")), false);

        var heavy = Textures(mod).Where(t => t.Size >= Oversized && !t.Name.StartsWith("SVT_", StringComparison.OrdinalIgnoreCase)).OrderByDescending(t => t.Size).Select(t => t.Name).ToList();
        yield return new(L.T("Texture sizes"), heavy.Count == 0,
            heavy.Count == 0 ? "" : L.F("8K or more: {0}", string.Join(", ", heavy.Take(3)) + (heavy.Count > 3 ? $" +{heavy.Count - 3}" : "")), false);
    }

    /// <summary>"Stages/Crequy/x_P" → "Stages/Crequy"; null for a mod that lies in a category folder or loose.</summary>
    static string? Folder(PakMod m) => m.Id.Split('/') is { Length: > 2 } p ? p[0] + "/" + p[1] : null;

    /// <summary>The mods a mod's parts may come from: itself, and those that are on (all of them for one that is off).</summary>
    IEnumerable<PakMod> Pool(PakMod mod) => Mods.Where(m => m == mod || m.Enabled || !mod.Enabled).OrderBy(m => m != mod);

    bool Held(PakMod mod, string package) => InGame(package) || Pool(mod).Any(m => Paths.GetValueOrDefault(m.Id)?.Contains(package) == true);

    /// <summary>"" when a package is there; else that it isn't, or which switched-off mod has it.</summary>
    string Lacks(PakMod mod, string package) => Held(mod, package) ? ""
        : Mods.FirstOrDefault(m => Paths.GetValueOrDefault(m.Id)?.Contains(package) == true) is { } off ? L.F("in {0}, which is off", off.Name) : L.T("not found");

    IEnumerable<CheckItem> Cars(PakMod mod, List<CarEntry> cars, HashSet<string> vehicles)
    {
        var listed = cars.Select(c => c.VehicleId).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var lost = vehicles.Where(v => !listed.Contains(v)).ToList();
        var names = cars.Select(c => (c.Name, Id: c.VehicleId)).Concat(lost.Select(v => (Name: v, Id: (string?)v))).ToList();
        var n = names.Count;
        yield return Item(L.T("Entry in the car menu"), n, [.. lost.Select(v => (v, L.T("none"))),
            .. cars.Select(c => (c.Name, Parts((c.Manufacturer != "", L.T("brand")), (c.Class != "", L.T("class")))))]);
        yield return Item(L.T("Car data (blueprint)"), n, cars.Select(c => (c.Name, c.VehicleId != null ? Lacks(mod, Blueprint(c.VehicleId)) : L.T("not found"))));
        yield return Item(L.T("Sound bank (FMOD)"), n, names.Where(c => c.Id != null).Select(c => (c.Name, Sound(mod, c.Id!))));
        yield return Item(L.T("Menu pictures"), n, cars.Select(c => (c.Name, Pictures(mod, c.Images,
            ("Car", L.T("main picture")), ("Top", L.T("top view")), ("Back", L.T("rear view")), ("Left", L.T("side view"))))));
        yield return Item(L.T("Liveries"), n, cars.Select(c => (c.Name, c.Liveries.Count > 0 ? "" : L.T("none"))));
        var fx = names.Where(c => c.Id != null).Select(c => (c.Name, Fx: BodyOf(mod, c.Id!))).ToList();
        yield return Item(L.T("Dust, mud and damage maps"), n, fx.Select(c => (c.Name, Parts((c.Fx.Dust, L.T("dust")), (c.Fx.Mud, L.T("mud")), (c.Fx.Damage, L.T("damage"))))), main: false);
        yield return Item(L.T("Rain drops on the windscreen"), n, fx.Select(c => (c.Name, c.Fx.Rain ? "" : L.T("the glass isn't set up for them"))), main: false);
        yield return Item(L.T("Parts that come off"), n, fx.Select(c => (c.Name, c.Fx.Loose ? "" : L.T("none"))), main: false);
        yield return Item(L.T("Body that deforms"), n, fx.Select(c => (c.Name, c.Fx.Bends ? "" : L.T("uses another car's shape"))), main: false);
        var refs = cars.Where(c => c.VehicleId != null && !InGame(Blueprint(c.VehicleId))).ToList();
        yield return Item(L.T("Default setups"), n, refs.Select(c => (c.Name, SetupsOf(mod, c))), main: false);
        yield return Item(L.T("Gears"), n, refs.Select(c => (c.Name, GearsOf(mod, c.VehicleId!))), main: false);
        yield return Item(L.T("Wipers"), n, fx.Select(c => (c.Name, c.Fx.Wipers)), main: false);
        yield return Item(L.T("Driver"), n, fx.Select(c => (c.Name, c.Fx.Driver)), main: false);
        yield return Item(L.T("Dashboard"), n, fx.Select(c => (c.Name, c.Fx.Dash)), main: false);
        yield return Item(L.T("Livery pictures"), n, cars.Select(c => (c.Name,
            c.Liveries.Count(l => l.Icon == null || !Shown(mod, l.Icon)) is var k and > 0 ? L.F("{0} of {1} missing", k, c.Liveries.Count) : "")), main: false);
        yield return Item(L.T("Model year and brand logo"), n, cars.Select(c => (c.Name,
            Parts((c.Year != null, L.T("model year")), (c.BrandLogo != null && Shown(mod, c.BrandLogo), L.T("brand logo"))))), main: false);
    }

    /// <summary>
    /// A mod's menu entries: its own ones, and for a level (car) of it that has none, those of other mods: of its folder, else
    /// of the ones that are on, else of the ones that are off. Only the nearest ones: another mod's registry may hold a copy of
    /// all the tables of its author's game, with older entries of this very level.
    /// </summary>
    List<T> EntriesOf<T>(PakMod mod, List<T> all, Func<T, bool> own, Func<T, string?> part, HashSet<string> parts, Func<T, ContentSource> source)
    {
        int Far(T e) => own(e) ? 0 : Mods.FirstOrDefault(m => m.Id.Equals(source(e).ModId, StringComparison.OrdinalIgnoreCase)) is not { } by ? 2
            : Folder(by) != null && Folder(by) == Folder(mod) ? 1 : by.Enabled ? 2 : 3;
        var found = all.Select(e => (Entry: e, Part: part(e), Far: Far(e))).Where(x => x.Far == 0 || x.Part != null && parts.Contains(x.Part)).ToList();
        var nearest = found.Where(x => x.Part != null).GroupBy(x => x.Part!, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.Min(x => x.Far), StringComparer.OrdinalIgnoreCase);
        return [.. found.Where(x => x.Far == 0 || x.Far == nearest[x.Part!]).Select(x => x.Entry)];
    }

    IEnumerable<CheckItem> Stages(PakMod mod, List<StageEntry> stages, HashSet<string> levels)
    {
        var listed = stages.Select(s => s.Level).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        // a level none of the rows names: a sub-level or an unused one when the mod has rows of its own
        var lost = stages.Count > 0 ? [] : levels.Where(l => !listed.Contains(l)).Select(l => l[(l.LastIndexOf('/') + 1)..]).ToList();
        var n = stages.Count + lost.Count;
        yield return Item(L.T("Entry in the stage menu"), n, lost.Select(l => (l, L.T("none"))));
        if (stages.Count == 0) yield break; // nothing else can be said without one
        IEnumerable<(string, string)> Each(Func<StageEntry, string> f) => stages.Select(s => (s.StageName, f(s)));
        yield return Item(L.T("Stage itself (level)"), n, Each(s => s.Level == null ? L.T("not found") : Lacks(mod, s.Level + ".umap")));
        yield return Item(L.T("Location"), n, Each(s => Parts((s.LocationName != "", L.T("rally")), (s.CountryName != "", L.T("country")))));
        yield return Item(L.T("Rally plate"), n, Each(s => Pictures(mod, s.Images, ("LocationLogo", L.T("none"))) == "" ? "" : L.T("none")));
        yield return Item(L.T("Menu pictures"), n, Each(s => Pictures(mod, s.Images, ("Variant", L.T("stage picture")), ("Lobby", L.T("lobby picture")),
            ("Map", L.T("map")), ("Elevation", L.T("height profile")), ("Location", L.T("rally picture")))));
        yield return Item(L.T("Stage data"), n, Each(s => Parts((s.LengthKm != null, L.T("length")), (s.Surface != "", L.T("surface")),
            (s.Elevation != null, L.T("elevation")), (s.RoadWidth != null, L.T("road width")), (s.Sectors > 0, L.T("sectors")), (s.Difficulty != null, L.T("difficulty")))));
        yield return Item(L.T("Description"), n, Each(s => s.LocationDescription.Trim() != "" ? "" : L.T("none")));

        // what the level places, in all its parts: a level of the game's (a new variant of it) has everything
        var seen = new Dictionary<string, LevelParts>(StringComparer.OrdinalIgnoreCase);
        LevelParts? In(StageEntry s) => s.Level == null || InGame(s.Level + ".umap") || !Held(mod, s.Level + ".umap") ? null
            : seen.TryGetValue(s.Level, out var p) ? p : seen[s.Level] = PartsOf(mod, s.Level, stages.Count(x => x.Level == s.Level));
        IEnumerable<(string, string)> Placed(Func<StageEntry, LevelParts, string> f) => Each(s => In(s) is { } p ? f(s, p) : "");
        yield return Item(L.T("Pacenotes"), n, Placed((_, p) => p.Notes), main: false);
        yield return Item(L.T("Start and finish"), n, Placed((_, p) => Parts((p.Start, L.T("start")), (p.Finish, L.T("finish")))), main: false);
        yield return Item(L.T("Timing and respawn points"), n, Placed((_, p) => Parts((p.Sectors, L.T("timing sectors")), (p.Respawn, L.T("respawn points")))), main: false);
        yield return Item(L.T("Weather"), n, Placed((s, p) => Parts((p.Weather, L.T("no weather in the level")), (WeatherRows.Contains(s.WeatherLocation), L.T("no weather chosen for it")))), main: false);
        yield return Item(L.T("Collisions"), n, Placed((_, p) => Parts((p.Colliders, L.T("no colliders")), (p.Damage, L.T("hits don't damage the car")))), main: false);
    }

    sealed record LevelParts(string Notes, bool Start, bool Finish, bool Sectors, bool Respawn, bool Weather, bool Colliders, bool Damage);

    /// <summary>
    /// What a level places, from what it and its streamed cells import (docs/SDK/03-systems 03, 04, 05): the pacenote tables, the
    /// start and finish triggers, the weather, the baked colliders and the actor that turns hits into damage. The sector and
    /// respawn actors are the game's own classes, which aren't packages: they are looked for by name in the cells that hold
    /// the rest of a route, and the colliders' asset, which the level names without importing it, in the level.
    /// </summary>
    LevelParts PartsOf(PakMod mod, string level, int variants)
    {
        var links = Pool(mod).Where(m => !ModStore.IsLaunchers(m)).SelectMany(m => Once(_levels, (m.Id, level), () => LevelLinks(m, level)).Select(l => (Mod: m, l.From, l.To, Name: Name(l.To)))).ToList();
        bool Has(string name) => links.Any(l => l.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        var tables = links.Where(l => l.Name.StartsWith("DT_Pacenote", StringComparison.OrdinalIgnoreCase)).DistinctBy(l => l.To, StringComparer.OrdinalIgnoreCase).ToList();
        var own = tables.Where(t => !InGame(t.To) || Level(t.Name) is { Length: > 3 } of && Name(level).Contains(of, StringComparison.OrdinalIgnoreCase)).ToList();
        var notes = tables.Count == 0 ? L.T("none") : own.Count == 0 ? L.T("those of another stage")
            : own.Count < variants ? L.F("{0} of {1} missing", variants - own.Count, variants) : "";

        var route = links.Where(l => l.Name.StartsWith("DT_Pacenote", StringComparison.OrdinalIgnoreCase) || l.Name.Contains("StartSequenceTrigger", StringComparison.OrdinalIgnoreCase)
            || l.Name.Contains("RespawnWall", StringComparison.OrdinalIgnoreCase) || l.From.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && !l.From.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase))
            .Select(l => (l.Mod, l.From)).Distinct().ToList();
        bool Named(string name) => route.Any(r => Once(_mentions, (r.Mod.Id, r.From, name), () => Mentions(r.Mod, r.From, name)));
        return new(notes, Has("BC_StartSequenceTrigger") && Has("BC_CompleStartTargetPoint"), Has("BC_EndSequenceTrigger"), Named("RaceSector"), Named("RespawnPlanes"),
            Has("BC_WeatherActor"), Named("BakedData"), Has("BP_CollisionInspector"));

        // "DT_PacenoteBolleneCut1Forward" → "Bollene"
        static string Level(string table)
        {
            var s = table["DT_Pacenote".Length..];
            foreach (var w in new[] { "Forward", "Reverse" }) if (s.EndsWith(w, StringComparison.OrdinalIgnoreCase)) s = s[..^w.Length];
            s = s.TrimEnd("0123456789".ToCharArray());
            foreach (var w in new[] { "Full", "Short", "Cut" }) if (s.EndsWith(w, StringComparison.OrdinalIgnoreCase)) s = s[..^w.Length];
            return s;
        }
    }

    /// <summary>The setups the game loads for a car that hasn't been tuned: its own, not another car's.</summary>
    string SetupsOf(PakMod mod, CarEntry car) => car.SetupPresets == null || !Presets.TryGetValue(car.SetupPresets, out var p) ? L.T("none")
        : Lacks(mod, p) is { Length: > 0 } gone ? gone : InGame(p) ? L.T("uses another car's") : "";

    /// <summary>The gear sets a car's data names must be its own ones.</summary>
    string GearsOf(PakMod mod, string vehicle)
    {
        var bc = Blueprint(vehicle);
        if (Holder(mod, bc) is not { } holder) return "";
        var data = Links(holder, bc).Where(l => l.From.Equals(bc, StringComparison.OrdinalIgnoreCase) && Name(l.To).Equals("DA_" + vehicle, StringComparison.OrdinalIgnoreCase)).Select(l => l.To).FirstOrDefault();
        if (data == null) return ""; // it drives as another car altogether, or names its data otherwise: nothing to say
        if (InGame(data)) return L.T("uses another car's");
        var sets = (Once(_names, (holder.Id, data), () => NamesIn(holder, data)) ?? []).Where(Gears.ContainsKey).Select(x => Gears[x]).ToList();
        return sets.Count == 0 || sets.Any(s => !InGame(s) && Held(mod, s)) ? "" : L.T("uses another car's");
    }

    PakMod? Holder(PakMod mod, string package) => Pool(mod).FirstOrDefault(m => Paths.GetValueOrDefault(m.Id)?.Contains(package) == true && !ModStore.IsLaunchers(m));

    /// <summary>The car's own sound banks its blueprint names must be installed; one that uses a game car's sound is fine.</summary>
    string Sound(PakMod mod, string vehicle)
    {
        var bc = Blueprint(vehicle);
        if (InGame(bc)) return "";
        if (Holder(mod, bc) is not { } holder) return "";
        if (Once(_names, (holder.Id, bc), () => NamesIn(holder, bc)) is not { } names) return L.T("can't be read");
        var gone = names.Where(x => x.StartsWith("/Game/Banks/", StringComparison.OrdinalIgnoreCase)).Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(x => !InGame("acr/Content/" + x["/Game/".Length..] + ".uasset")).Select(x => BankFile(x[(x.LastIndexOf('/') + 1)..])).Where(f => !BankInstalled(f)).ToList();
        return gone.Count == 0 ? "" : L.F("missing: {0}", string.Join(", ", gone));
    }

    sealed record Body(bool Dust, bool Mud, bool Damage, bool Rain, bool Loose, bool Bends, string Wipers = "", string Driver = "", string Dash = "");

    /// <summary>
    /// What the car's body can show, from what its packages import (docs/SDK/06-cars 03, 04, 12): the dirt and damage maps
    /// its own materials use (painted for its own UVs: a material without them has the game's placeholder); the windscreen's
    /// "Windows" slot and droplet sockets; the parts list its blueprint names; a collision skin of its own. A car that has no
    /// mesh of its own wears a game car's body: nothing to say.
    /// </summary>
    Body BodyOf(PakMod mod, string vehicle)
    {
        var fine = new Body(true, true, true, true, true, true);
        var bc = Blueprint(vehicle);
        if (InGame(bc) || Holder(mod, bc) is not { } holder) return fine;
        var links = Links(holder, bc);
        var own = Paths[holder.Id];
        var mine = links.Select(l => l.To).Where(own.Contains).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (!mine.Any(p => Name(p).StartsWith("SK_", StringComparison.OrdinalIgnoreCase) || Name(p).StartsWith("SM_", StringComparison.OrdinalIgnoreCase))) return fine;

        var maps = links.Where(l => Name(l.From).StartsWith("M", StringComparison.OrdinalIgnoreCase) && own.Contains(l.To)).Select(l => Name(l.To))
            .Concat(own.Where(p => p.Contains(vehicle, StringComparison.OrdinalIgnoreCase)).Select(Name)) // a livery's material may be the one that uses them
            .Where(t => t.StartsWith("T_", StringComparison.OrdinalIgnoreCase) && !t.StartsWith("T_No", StringComparison.Ordinal)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        bool Map(string what) => maps.Any(t => t.Contains(what, StringComparison.OrdinalIgnoreCase));

        var glass = mine.Where(p => Name(p).StartsWith("SM_", StringComparison.OrdinalIgnoreCase)
            && new[] { "window", "glass", "windsh" }.Any(w => Name(p).Contains(w, StringComparison.OrdinalIgnoreCase))).ToList();
        var rain = glass.Count == 0 || glass.Any(g => Once(_names, (holder.Id, g), () => NamesIn(holder, g)) is { } n && n.Contains("Windows") && n.Contains("WindshieldOrigin"));

        var parts = links.Where(l => l.From.Equals(bc, StringComparison.OrdinalIgnoreCase)).Select(l => l.To).ToList();
        // its own part, or which other car's it borrows: the blueprint names one or the other
        string Own(Func<string, bool> part) => parts.Where(p => part(Name(p))).ToList() is { Count: > 0 } found
            ? found.Any(own.Contains) ? "" : L.T("uses another car's") : L.T("none");
        return new(Map("dust"), Map("mud"), Map("damage"), rain,
            parts.Any(p => Name(p).EndsWith("_DetachableParts", StringComparison.OrdinalIgnoreCase)),
            parts.Any(p => Name(p).Contains("ColliderSkin", StringComparison.OrdinalIgnoreCase) && own.Contains(p)),
            Own(p => p.StartsWith("SK_Wiper", StringComparison.OrdinalIgnoreCase)),
            Own(p => p.StartsWith("AB_", StringComparison.OrdinalIgnoreCase) && p.Contains("Driver", StringComparison.OrdinalIgnoreCase)
                && !p.Contains("CoDriver", StringComparison.OrdinalIgnoreCase) && !p.Contains("Seatbelt", StringComparison.OrdinalIgnoreCase)),
            Own(p => p.StartsWith("WB_Gauge", StringComparison.OrdinalIgnoreCase)));
    }

    static string Name(string package) => Path.GetFileNameWithoutExtension(package);

    /// <summary>"FMB_X" → "FMB_X.bank"; its samples' "FMB_XAssets" → "FMB_X.assets.bank".</summary>
    internal static string BankFile(string asset) =>
        asset.EndsWith("Assets", StringComparison.Ordinal) ? asset[..^"Assets".Length] + ".assets.bank" : asset + ".bank";

    string Pictures(PakMod mod, IReadOnlyList<ContentImage> images, params (string Kind, string Label)[] kinds) =>
        Parts([.. kinds.Select(k => (images.Any(i => i.Kind == k.Kind && Shown(mod, i)), k.Label))]);

    /// <summary>The picture exists and isn't one of the game's blanks.</summary>
    bool Shown(PakMod mod, ContentImage i)
    {
        var p = i.AssetPath.Split('.')[0];
        if (!p.StartsWith("/Game/", StringComparison.OrdinalIgnoreCase)) return true; // the engine's or a plugin's: not listed here
        return !Blanks.Any(b => p.EndsWith(b, StringComparison.OrdinalIgnoreCase)) && Held(mod, "acr/Content/" + p["/Game/".Length..] + ".uasset");
    }

    static string Parts(params (bool Met, string Label)[] parts) => string.Join(", ", parts.Where(p => !p.Met).Select(p => p.Label));

    /// <summary>One line for all of a mod's cars or stages: what is missing, named by car or stage unless all miss the same.</summary>
    internal static CheckItem Item(string label, int count, IEnumerable<(string Name, string Missing)> each, bool main = true)
    {
        var bad = each.Where(e => e.Missing != "").ToList();
        if (bad.Count == 0) return new(label, true, "", main);
        var detail = bad.Count >= count && bad.Select(b => b.Missing).Distinct().Count() == 1 ? bad[0].Missing
            : string.Join("; ", bad.Take(3).Select(b => $"{b.Name}: {b.Missing}")) + (bad.Count > 3 ? $"; +{bad.Count - 3}" : "");
        return new(label, false, detail, main);
    }

    static string Blueprint(string vehicle) => $"{Vehicles}{vehicle}/BC_{vehicle}.uasset";

    static string? BlueprintOf(string path)
    {
        if (!path.StartsWith(Vehicles, StringComparison.OrdinalIgnoreCase)) return null;
        var slash = path.IndexOf('/', Vehicles.Length);
        if (slash < 0) return null;
        var id = path[Vehicles.Length..slash];
        return path.Equals(Blueprint(id), StringComparison.OrdinalIgnoreCase) ? id : null;
    }

    /// <summary>The bank files installed: loose under acr\Content\FMod, or packed in a mod's .pak (its file list ends the file).</summary>
    public static Func<string, bool> InstalledBanks(GameInstall game, IReadOnlyList<PakMod> mods)
    {
        var loose = new Lazy<HashSet<string>>(() =>
        {
            var dir = Path.Combine(game.PaksDir, "..", "FMod");
            return Directory.Exists(dir) ? Directory.EnumerateFiles(dir, "*.bank", SearchOption.AllDirectories).Select(f => Path.GetFileName(f)).ToHashSet(StringComparer.OrdinalIgnoreCase) : [];
        });
        var lists = new Lazy<List<byte[]>>(() => [.. mods.SelectMany(m => m.Files).Where(f => f.EndsWith(".pak", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).Length > 4096).Select(End)]);
        return file => loose.Value.Contains(file) || lists.Value.Any(l => l.AsSpan().IndexOf(Encoding.ASCII.GetBytes(file)) >= 0);
    }

    static byte[] End(string pak)
    {
        try
        {
            using var s = new FileStream(pak, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            s.Seek(-Math.Min(s.Length, 1 << 20), SeekOrigin.End);
            var b = new byte[s.Length - s.Position];
            s.ReadExactly(b);
            return b;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return []; }
    }
}
