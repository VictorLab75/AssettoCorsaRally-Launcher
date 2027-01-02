using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using AcrLauncher.Core;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.Core.i18N;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>How a setting is edited: a number, a whole number, on/off, or a pick from a game list (parts, gears).</summary>
public enum SetupValueKind { Unknown, Float, Integer, Bool, List }

/// <summary>A setup setting's name, unit, help text and kind, from the game's DA_CarSetupDefinition.</summary>
public sealed record SetupValueLabel(string Name, string Unit, string Description, SetupValueKind Kind);

/// <summary>A car's allowed range for one setting, from its DA_&lt;car&gt;Presets. A bound the game data doesn't give
/// is null (not guessed).</summary>
public sealed record SetupRange(SetupValueKind Kind, double? Min, double? Max, double? Step)
{
    /// <summary>A surface override replaces the fields it gives.</summary>
    public SetupRange Over(SetupRange? o) => o == null ? this : new(Kind, o.Min ?? Min, o.Max ?? Max, o.Step ?? Step);
}

/// <summary>One part or ratio a setting can be set to: the value as the save stores it ("(Pads:Type01_Soft)") and
/// the name the game shows ("Soft").</summary>
public sealed record SetupOption(string Raw, string Name);

public sealed class CarSetupRanges
{
    public Dictionary<string, SetupRange> Base { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Surface ("Gravel") → settings whose range differs on it.</summary>
    public Dictionary<string, Dictionary<string, SetupRange>> Surfaces { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Part and gear settings → what the car's presets allow (gear sets, ratios, ramps, master cylinders).</summary>
    public Dictionary<string, List<SetupOption>> Lists { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Surface → lists that differ on it.</summary>
    public Dictionary<string, Dictionary<string, List<SetupOption>>> SurfaceLists { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Surface → "Front" / "Rear" → the discs that fit the wheel the car runs on it.</summary>
    public Dictionary<string, Dictionary<string, List<SetupOption>>> Discs { get; } = new(StringComparer.OrdinalIgnoreCase);

    public SetupRange? For(string key, string? surface)
    {
        var b = Base.GetValueOrDefault(key);
        var o = surface != null && Surfaces.TryGetValue(surface, out var s) ? s.GetValueOrDefault(key) : null;
        return b == null ? o : b.Over(o);
    }
}

/// <summary>Names the game shows for setup sections ("Brakes", "Front Left") and settings ("Camber", "°"), keyed by
/// the parts of a setting key ("Wheels.FrontLeft.Camber"); units are the game's for the stored value. Plus each stock
/// car's ranges and the left/right pairs the game keeps equal.</summary>
public sealed class SetupLabels
{
    public Dictionary<string, string> Groups { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>What a group is about, in the game's words (its setup page shows a tab's at the right).</summary>
    public Dictionary<string, string> GroupTexts { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, SetupValueLabel> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>The tags a setup can be given ("Soft_Tag" → "Soft"), in the game's order (DT_MiscTypes).</summary>
    public List<KeyValuePair<string, string>> Tags { get; } = [];
    /// <summary>Car row → surfaces the game ships a preset for.</summary>
    public Dictionary<string, List<string>> PresetSurfaces { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Car row → allowed ranges.</summary>
    public Dictionary<string, CarSetupRanges> Ranges { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Settings the game treats as one left/right pair (SymmetricalSettings).</summary>
    public List<(string A, string B)> Symmetric { get; } = [];
    /// <summary>Car row → surface ("Tarmac") → the game's default setup on it, in the car's setting order. A value the
    /// game data doesn't give (worked out at run time, or an engine default) is null.</summary>
    public Dictionary<string, Dictionary<string, List<KeyValuePair<string, string?>>>> Defaults { get; } =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Setting key ("Differentials.Centre.LSDPreload") → its path in the car's PhysicsCarSetup (DA_CarSetupDefinition
    /// Reference.Path), as the game maps them.</summary>
    public Dictionary<string, string> PhysicsPaths { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>A part or ratio as the save stores it → the name the game shows.</summary>
    public Dictionary<string, string> PartNames { get; internal set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Disc → the calipers that fit it, caliper → the pads that fit it (as the save stores them).</summary>
    public Dictionary<string, List<SetupOption>> PartsFor { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>What a part or gear setting can be set to, as in the game: discs by the surface's wheel, calipers by
    /// the wheel's disc, pads by its caliper, the rest from the car's own lists. Empty when the game data gives none.
    /// </summary>
    /// <param name="get">the setup's current values</param>
    public IReadOnlyList<SetupOption> OptionsFor(string car, string key, string? surface, Func<string, string?> get)
    {
        if (!Ranges.TryGetValue(car, out var r)) return [];
        if (WheelPart(key) is { } w)
        {
            if (w.Part == "Disc")
                return surface != null && r.Discs.TryGetValue(surface, out var axles) && axles.TryGetValue(w.Axle, out var discs) ? discs : [];
            return get(w.Prefix + (w.Part == "Caliper" ? "Disc" : "Caliper")) is { Length: > 0 } on && PartsFor.TryGetValue(on, out var fit) ? fit : [];
        }
        if (surface != null && r.SurfaceLists.TryGetValue(surface, out var own) && own.TryGetValue(key, out var ol)) return ol;
        return r.Lists.GetValueOrDefault(key) ?? [];
    }

    /// <summary>What the game's screen adds to a stored number: it stores TCS, ABS and throttle map 0 and shows 1. The
    /// engine map is shown as stored (1 is 1 in a setup the game saved).</summary>
    public static int ShownFrom(string key) => key is "Other.Electronic.TCS" or "Other.Electronic.ABS" or "Other.Electronic.ThrottleMap" ? 1 : 0;

    /// <summary>"Brakes.FrontLeft.Disc" → ("Brakes.FrontLeft.", "Front", "Disc"); null for other settings.</summary>
    public static (string Prefix, string Axle, string Part)? WheelPart(string key)
    {
        var p = key.Split('.');
        return p.Length == 3 && p[0] == "Brakes" && p[2] is "Disc" or "Caliper" or "PadCompound"
            && (p[1].StartsWith("Front") || p[1].StartsWith("Rear"))
            ? (p[0] + "." + p[1] + ".", p[1].StartsWith("Front") ? "Front" : "Rear", p[2]) : null;
    }

    /// <summary>The settings a new disc or caliper changes with it, in order: a caliper (or pad) that doesn't fit gives
    /// way to the one of the same name, else the first that fits.</summary>
    public List<(string Key, string Raw)> Follow(string key, string raw, Func<string, string?> get)
    {
        var list = new List<(string, string)>();
        if (WheelPart(key) is not { Part: "Disc" or "Caliper" } w) return list;
        var on = raw;
        foreach (var part in w.Part == "Disc" ? new[] { "Caliper", "PadCompound" } : ["PadCompound"])
        {
            if (get(w.Prefix + part) is not { } have || !PartsFor.TryGetValue(on, out var fit) || fit.Count == 0) break;
            if (!fit.Any(o => o.Raw.Equals(have, StringComparison.OrdinalIgnoreCase)))
            {
                var name = PartNames.GetValueOrDefault(have);
                have = (fit.FirstOrDefault(o => o.Name == name) ?? fit[0]).Raw;
                list.Add((w.Prefix + part, have));
            }
            on = have;
        }
        return list;
    }

    public string? Partner(string key) =>
        Symmetric.FirstOrDefault(p => p.A == key).B ?? Symmetric.FirstOrDefault(p => p.B == key).A;
}

public sealed partial class ContentReader
{
    const string SetupDir = "acr/Content/Data/CarSetups/";

    /// <summary>The setup labels and units from the stock containers; each car's ranges and game defaults from its
    /// presets (stock cars: the stock containers; modded cars: their mod). <paramref name="mods"/>: the mods to look
    /// in (default: those <see cref="Read"/> opened).</summary>
    public SetupLabels ReadSetupLabels() => ReadSetupLabels(null);

    public SetupLabels ReadSetupLabels(IEnumerable<PakMod>? mods)
    {
        var labels = new SetupLabels();
        lock (_lock)
        {
            var p = _stock.Value;
            var units = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); // setting key → PhysicsCarSetup path
            foreach (var (row, r) in Table(p, Db + "Common/DT_Units") ?? [])
                units[row] = Fix(Text(r, "Postfix") ?? "");
            foreach (var (row, r) in Table(p, Db + "Customization/DT_MiscTypes") ?? [])
                labels.Tags.Add(new(row, Fix(Text(r, "Name") ?? row)));

            if (p.TryLoadPackage(SetupDir + "DA_CarSetupDefinition.uasset", out var pkg) && pkg != null)
            {
                var def = pkg.GetExports().FirstOrDefault(e => e.ExportType == "CarSetupDefinition");
                if (def != null)
                {
                    foreach (var (key, o) in ObjectMap(def, "GroupTypes"))
                    {
                        if (o.TryGetValue(out FText name, "Name")) labels.Groups[key] = Fix(name.Text);
                        if (o.TryGetValue(out FText about, "Description")) labels.GroupTexts[key] = Plain(Fix(about.Text));
                    }
                    foreach (var (key, o) in ObjectMap(def, "ValueTypes"))
                    {
                        var name = o.TryGetValue(out FText n, "Name") ? Fix(n.Text) : key;
                        var desc = o.TryGetValue(out FText d, "Description") ? Plain(Fix(d.Text)) : "";
                        var unit = o.TryGetValue(out FStructFallback u, "Unit") && u.TryGetValue(out FName ur, "Row")
                                   && units.TryGetValue(ur.Text, out var postfix) ? postfix : "";
                        labels.Values[key] = new SetupValueLabel(name, unit, desc, KindOf(o.ExportType));
                    }
                    foreach (var (key, o) in ObjectMap(def, "Groups")) WalkDefinition(o, key, paths);
                    foreach (var kv in paths) labels.PhysicsPaths[kv.Key] = kv.Value;
                    if (def.TryGetValue(out UScriptArray sym, "SymmetricalSettings"))
                        foreach (var e in sym.Properties)
                            if (Struct(e?.GenericValue) is { } s && Field(s, "A") is { } a && Field(s, "B") is { } b)
                                labels.Symmetric.Add((a, b));
                }
            }

            // Car row <- vehicle folder: DT_Cars.Asset is /Game/Data/Vehicles/<folder>/BC_..., the presets' CarData is
            // /Game/Data/Vehicles/<folder>/DA_.... A modded car's row is often in another mod's copy of DT_Cars (a car
            // catalogue mod) than the mod holding the car, so the map takes every container's table, the game's first.
            // switched-on mods only, as the Library shows them: a switched-off mod's car isn't in the game
            var modList = (mods ?? _modsById.Values).Where(m => m.Enabled).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ToList();
            var providers = new List<CUE4Parse.FileProvider.DefaultFileProvider>();
            foreach (var mod in modList)
            {
                try { providers.Add(OpenMod(mod)); } catch { /* unreadable container: skipped */ }
            }
            var carByFolder = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var q in providers.Prepend(p))
            {
                try
                {
                    foreach (var (row, r) in Table(q, TCars) ?? [])
                        if (r.TryGetValue(out FSoftObjectPath sp, "Asset") && VehicleFolder(sp.AssetPathName.Text) is { } folder)
                            carByFolder.TryAdd(folder, row);
                }
                catch { /* a table that doesn't read under this build's mappings: skipped */ }
            }

            var parts = new PartTables(providers.Prepend(p).ToList());
            labels.PartNames = parts.Names;
            foreach (var (disc, row) in parts.Rows("Discs"))
                if (parts.List(RowRef(row, "SupportedCalipers")) is { Count: > 0 } l) labels.PartsFor[$"(Discs:{disc})"] = l;
            foreach (var (caliper, row) in parts.Rows("Calipers"))
                if (parts.List(RowRef(row, "SupportedPads")) is { Count: > 0 } l) labels.PartsFor[$"(Calipers:{caliper})"] = l;

            ReadPresets(p, labels, paths, parts, carByFolder, k => k.StartsWith(SetupDir, StringComparison.OrdinalIgnoreCase));
            // Modded cars ship their presets with the car (Data/Vehicles/<car>/DA_<car>Presets, listed in a copy of
            // DT_CarsPresets); a stock car's presets stay the game's.
            foreach (var q in providers)
            {
                try
                {
                    ReadPresets(q, labels, paths, parts, carByFolder, k => k.StartsWith("acr/Content/Data/", StringComparison.OrdinalIgnoreCase)
                                                                     && Path.GetFileName(k).StartsWith("DA_", StringComparison.OrdinalIgnoreCase));
                }
                catch { /* a mod whose presets don't read keeps no game defaults */ }
            }
        }
        return labels;
    }

    /// <summary>The game's part and gear tables, with the rows mods add (a car mod brings its own gear sets and wheels
    /// in its copies). Each table is read when first asked for.</summary>
    sealed class PartTables(List<CUE4Parse.FileProvider.DefaultFileProvider> providers)
    {
        readonly Dictionary<string, Dictionary<string, FStructFallback>> _tables = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Names { get; } = new(StringComparer.OrdinalIgnoreCase);
        // the two names the game's tables don't carry themselves
        static string Asset(string table) => table switch
        {
            "LSDRampAngles" => "DT_DiffRamps",
            "LSDRampAnglesLists" => "DT_DiffRampsLists",
            _ => "DT_" + table,
        };

        public Dictionary<string, FStructFallback> Rows(string table)
        {
            if (_tables.TryGetValue(table, out var have)) return have;
            var rows = new Dictionary<string, FStructFallback>(StringComparer.OrdinalIgnoreCase);
            var dir = Db + (table == "TireCompounds" ? "Common/" : "Customization/");
            foreach (var q in providers)
            {
                try { foreach (var (k, v) in Table(q, dir + Asset(table)) ?? []) rows.TryAdd(k, v); }
                catch { /* a copy that doesn't read under this build's mappings: skipped */ }
            }
            return _tables[table] = rows;
        }

        public FStructFallback? Row((string Table, string Row)? r) => r is { } x ? Rows(x.Table).GetValueOrDefault(x.Row) : null;

        /// <summary>A "…Lists" row's values with their names; a value whose row is missing is left out.</summary>
        public List<SetupOption> List((string Table, string Row)? list) =>
            Row(list) is { } r && r.TryGetValue(out UScriptArray a, "Values") ? Options(a) : [];

        public List<SetupOption> Options(UScriptArray a)
        {
            var l = new List<SetupOption>();
            foreach (var e in a.Properties)
                if (Reference(e?.GenericValue) is { } v && Row(v) is { } row && !l.Any(o => o.Raw == Raw(v)))
                {
                    var o = new SetupOption(Raw(v), row.TryGetValue(out FText n, "Name") && Fix(n.Text) is { Length: > 0 } name ? name : v.Row);
                    l.Add(o);
                    Names[o.Raw] = o.Name;
                }
            return l;
        }

        static string Raw((string Table, string Row) v) => $"({v.Table}:{v.Row})";
    }

    /// <summary>A database reference { Table, Row }; null when it's empty.</summary>
    static (string Table, string Row)? Reference(object? v) =>
        Struct(v) is { } s && s.TryGetValue(out FName row, "Row") && !row.IsNone && s.TryGetValue(out FName table, "Table") && !table.IsNone
            ? (table.Text, row.Text) : null;
    static (string Table, string Row)? RowRef(FStructFallback s, string name) => Reference(Prop(s, name));

    /// <summary>What a list setting's range allows: its database list, or the values written in it.</summary>
    static List<SetupOption> ListOf(UObject range, PartTables parts)
    {
        if (range.TryGetValue(out FStructFallback list, "List") && parts.List(Reference(list)) is { Count: > 0 } l) return l;
        return range.TryGetValue(out UScriptArray a, "Values") ? parts.Options(a) : [];
    }

    /// <summary>The wheel (DT_Wheels row) a car runs on a surface, from its wheel set: the first tyre of that surface's
    /// type (the soft one in every stock car).</summary>
    static FStructFallback? WheelOn(UObject carData, string surface, string axle, PartTables parts)
    {
        if (parts.Row(Reference(Prop(carData, "SupportedWheels"))) is not { } set || !set.TryGetValue(out UScriptMap map, "Wheels")) return null;
        foreach (var (k, v) in map.Properties)
        {
            if (parts.Row(Reference(k?.GenericValue)) is not { } tyre) continue;
            var type = Prop(tyre, "Type");
            if ((Reference(type)?.Row ?? type?.ToString()) == surface) return parts.Row(Reference(Prop(v?.GenericValue, axle)));
        }
        return null;
    }

    static double? Num(object? o) => o switch { float f => Math.Round(f, 6), double d => d, int i => i, _ => null };
    static int Count(object? o) => o is UScriptArray a ? a.Properties.Count : 0;

    /// <summary>The ranges the game takes from the car's own data instead of its presets (their Constraints): brake
    /// bias, the proportioning valve, the electronic maps.</summary>
    static void ConstraintRanges(UObject presets, UObject car, CarSetupRanges ranges)
    {
        foreach (var (key, c) in ObjectMap(presets, "Constraints"))
        {
            if (!ranges.Base.TryGetValue(key, out var was)) continue;
            double? B(string n) => Num(Walk(car, "BrakesData." + n));
            SetupRange? now = c.ExportType switch
            {
                "CarSettingConstraintFrontBias" => new(was.Kind, B("MinBias"), B("MaxBias"), was.Step ?? B("CockpitBiasAdjustStep")),
                "CarSettingConstraintProportioningValve" => new(was.Kind, B("PropValvePressureMin"), B("PropValvePressureMax"), was.Step),
                "CarSettingConstraintElectronicMap" => Prop(c, "MapType")?.ToString()?.Split("::")[^1] switch
                {
                    // maps count from 0 in the data; the game's screen shows 1 for the lowest TCS, ABS and throttle map
                    "ABS" => Maps("abs.Settings"),
                    "TC1" => Maps("TractionControl.Settings"),
                    "Throttle" => Maps("EngineData.ThrottleMaps"),
                    null => Maps("EngineData.Maps"), // the engine map: the type's default, so not written
                    _ => null,
                },
                _ => null,
            };
            SetupRange? Maps(string path) => Count(Walk(car, path)) is var n and > 0 ? new(was.Kind, 0, n - 1, 1) : null;
            if (now != null) ranges.Base[key] = now;
        }
    }

    /// <summary>A default the presets leave out. The game's files leave out a value equal to the engine's own default,
    /// and brake parts not in a preset are the ones on the wheel; checked against setups the game saved. Null when
    /// neither says it.</summary>
    static string? LeftOut(string key, SetupRange range, string surface, UObject? car, UObject? physics, string? gearsSet, PartTables parts)
    {
        var leaf = key.Split('.')[^1];
        if (leaf is "AdditionalLights" or "ABS" or "TCS" or "EngineMap" or "ThrottleMap") return "0";
        if (leaf == "FFBPlayerMultiplier") return "1.000000";
        if (SetupLabels.WheelPart(key) is { } w)
            return car != null && WheelOn(car, surface, w.Axle, parts) is { } wheel
                ? Setting(Prop(wheel, w.Part == "PadCompound" ? "Pad" : w.Part)) : null;
        if (leaf == "MasterCylinder") return car == null ? null : Setting(Prop(car, "DefaultMasterCylindersSet"));
        if (leaf == "GearPrimary")
        {
            // the primary gear of the setup's gear set
            if (gearsSet == null || !parts.Rows("GearsSets").TryGetValue(gearsSet, out var gs) || !gs.TryGetValue(out FSoftObjectPath data, "Data")) return null;
            try { return data.TryLoad(out UObject set) ? Setting(Walk(set, "Data.PrimaryGear")) : null; } catch { return null; }
        }
        // no anti-roll bar, where the car allows none
        return physics != null && leaf == "ARBStiffness" && range is { Kind: SetupValueKind.Float, Min: 0 } ? "0.000000" : null;
    }

    /// <summary>Every DA_…Presets (CarSetupPresets) in a container the filter allows: the car's ranges, preset
    /// surfaces and default values. A car that already has presets (stock first) keeps them.</summary>
    void ReadPresets(CUE4Parse.FileProvider.DefaultFileProvider p, SetupLabels labels, Dictionary<string, string> paths,
        PartTables parts, Dictionary<string, string> carByFolder, Func<string, bool> where)
    {
        {

            foreach (var f in p.Files.Keys.Where(k => where(k) && k.EndsWith("Presets.uasset", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                if (!p.TryLoadPackage(f, out var pp) || pp == null) continue;
                var presets = pp.GetExports().FirstOrDefault(e => e.ExportType == "CarSetupPresets");
                if (presets == null) continue;
                FPackageIndex? cd = presets.TryGetValue(out FPackageIndex cdi, "CarData") ? cdi : null;
                string? folder = null;
                try { folder = VehicleFolder(cd?.ResolvedObject?.GetPathName() ?? ""); } catch { }
                if (folder == null && cd?.ResolvedObject?.Name.Text is { } dn) folder = dn.StartsWith("DA_") ? dn[3..] : dn;
                // a mod car's data can sit in another container: the presets' own folder (Data/Vehicles/<car>/) then
                folder ??= VehicleFolder(f);
                if (folder == null || !carByFolder.TryGetValue(folder, out var car) || labels.Ranges.ContainsKey(car)) continue;

                UObject? carData = null;
                try { carData = cd?.Load(); } catch { /* in another container: the ranges it gives stay open */ }
                var ranges = new CarSetupRanges();
                foreach (var (key, o) in ObjectMap(presets, "Ranges"))
                    if (RangeOf(o) is { } rg)
                    {
                        ranges.Base[key] = rg;
                        if (rg.Kind == SetupValueKind.List && ListOf(o, parts) is { Count: > 0 } l) ranges.Lists[key] = l;
                    }
                if (carData != null) ConstraintRanges(presets, carData, ranges);
                var surfaces = new List<string>();
                UObject? physics = null;
                if (presets.TryGetValue(out FPackageIndex phi, "PhysicsCarSetup")) { try { physics = phi.Load(); } catch { } }
                var keys = ranges.Base.Keys.ToList(); // the settings this car has (the game saves exactly these)
                var defaults = new Dictionary<string, List<KeyValuePair<string, string?>>>(StringComparer.OrdinalIgnoreCase);
                if (presets.TryGetValue(out UScriptMap map, "SurfacePresets"))
                    foreach (var (k, v) in map.Properties)
                    {
                        if (Struct(k?.GenericValue) is not { } s || !s.TryGetValue(out FName row, "Row") || row.IsNone) continue;
                        surfaces.Add(row.Text);
                        if (v?.GenericValue is not FPackageIndex vi) continue;
                        UObject? variant = null;
                        try { variant = vi.Load(); } catch { }
                        if (variant == null) continue;
                        var over = new Dictionary<string, SetupRange>(StringComparer.OrdinalIgnoreCase);
                        var lists = new Dictionary<string, List<SetupOption>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (key, o) in ObjectMap(variant, "RangesOverrides"))
                            if (RangeOf(o) is { } rg)
                            {
                                over[key] = rg;
                                if (rg.Kind == SetupValueKind.List && ListOf(o, parts) is { Count: > 0 } l) lists[key] = l;
                            }
                        if (lists.Count > 0) ranges.SurfaceLists[row.Text] = lists;
                        if (carData != null)
                        {
                            var discs = new Dictionary<string, List<SetupOption>>(StringComparer.OrdinalIgnoreCase);
                            foreach (var axle in new[] { "Front", "Rear" })
                                if (WheelOn(carData, row.Text, axle, parts) is { } wheel && parts.List(RowRef(wheel, "SupportedDiscs")) is { Count: > 0 } l)
                                    discs[axle] = l;
                            if (discs.Count > 0) ranges.Discs[row.Text] = discs;
                        }
                        if (over.Count > 0) ranges.Surfaces[row.Text] = over;

                        // default values: the car's physics setup, with this surface's value overrides on top
                        var values = new Dictionary<string, UObject>(StringComparer.OrdinalIgnoreCase);
                        foreach (var (key, o) in ObjectMap(variant, "ValuesOverrides")) values[key] = o;
                        string? Written(string k) => values.TryGetValue(k, out var ov) ? Setting(Prop(ov, "Value")) ?? Zero(ov)
                            : physics != null && paths.TryGetValue(k, out var path) ? Setting(Walk(physics, path)) : null;
                        // an override with no value written is that type's zero
                        static string? Zero(UObject o) => KindOf(o.ExportType) switch
                        {
                            SetupValueKind.Float => "0.000000", SetupValueKind.Integer or SetupValueKind.Bool => "0", _ => null,
                        };
                        var gearsSet = Written("Gearbox.GearboxMain.GearsSet") is { } g && g.IndexOf(':') is var at and > 0 ? g[(at + 1)..^1] : null;
                        defaults[row.Text] = keys.Select(k => new KeyValuePair<string, string?>(k,
                            Written(k) ?? LeftOut(k, ranges.For(k, row.Text)!, row.Text, carData, physics, gearsSet, parts))).ToList();
                    }
                labels.Defaults[car] = defaults;
                labels.PresetSurfaces[car] = surfaces;
                labels.Ranges[car] = ranges;
            }
        }
    }

    /// <summary>DA_CarSetupDefinition: Groups → Definitions → … → CarSettingDefinitionValue { Reference.Path }.</summary>
    static void WalkDefinition(UObject o, string key, Dictionary<string, string> paths)
    {
        if (o.TryGetValue(out UScriptMap _, "Definitions"))
        {
            foreach (var (k, child) in ObjectMap(o, "Definitions")) WalkDefinition(child, key + "." + k, paths);
            return;
        }
        if (o.TryGetValue(out FStructFallback reference, "Reference") && Field(reference, "Path") is { Length: > 0 } path)
            paths[key] = path;
    }

    static object? Prop(object? o, string name) => o switch
    {
        UObject u => u.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue,
        _ when Struct(o) is { } s => s.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue,
        _ => null,
    };

    /// <summary>"DampersSetupData[0].Slow.Bump" from an object; null when a step isn't there (left at its default).</summary>
    static object? Walk(object? o, string path)
    {
        foreach (Match m in PathPart().Matches(path))
        {
            if (o == null) return null;
            if (m.Groups[2].Success)
            {
                var i = int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture);
                o = o is UScriptArray a && i < a.Properties.Count ? a.Properties[i]?.GenericValue : null;
            }
            else o = Prop(o, m.Groups[1].Value);
        }
        return o;
    }

    /// <summary>A physics value written the way the setup save stores it: "-1.700000", "6", "1", "(Discs:Row)".</summary>
    static string? Setting(object? v) => v switch
    {
        null => null,
        float f => f.ToString("F6", CultureInfo.InvariantCulture),
        double d => d.ToString("F6", CultureInfo.InvariantCulture),
        bool b => b ? "1" : "0",
        int i => i.ToString(CultureInfo.InvariantCulture),
        byte by => by.ToString(CultureInfo.InvariantCulture),
        _ when Struct(v) is { } s => s.TryGetValue(out FName row, "Row") && !row.IsNone && s.TryGetValue(out FName table, "Table") && !table.IsNone
            ? $"({table.Text}:{row.Text})" : null,
        _ => null,
    };

    [GeneratedRegex(@"([^.\[\]]+)|\[(\d+)\]")] private static partial Regex PathPart();

    internal static string? VehicleFolder(string path)
    {
        const string v = "/Data/Vehicles/";
        var i = path.IndexOf(v, StringComparison.OrdinalIgnoreCase);
        if (i < 0) return null;
        var rest = path[(i + v.Length)..];
        var slash = rest.IndexOf('/');
        return slash > 0 ? rest[..slash] : null;
    }

    static SetupValueKind KindOf(string exportType) => exportType switch
    {
        _ when exportType.EndsWith("Float") => SetupValueKind.Float,
        _ when exportType.EndsWith("Integer") => SetupValueKind.Integer,
        _ when exportType.EndsWith("Bool") => SetupValueKind.Bool,
        _ when exportType.Contains("DBReference") || exportType.EndsWith("FloatSet") => SetupValueKind.List,
        _ => SetupValueKind.Unknown,
    };

    /// <summary>CarSettingOverrideRange{Float,Integer,Bool,DBReference…} → range; a bound the asset leaves out stays null (but the lower one is 0 then).</summary>
    static SetupRange? RangeOf(UObject o)
    {
        var kind = KindOf(o.ExportType);
        double? F(string n) => kind == SetupValueKind.Integer
            ? (o.TryGetValue(out int i, n) ? i : null)
            : (o.TryGetValue(out float f, n) ? Math.Round(f, 6) : null);
        return kind switch
        {
            SetupValueKind.Float or SetupValueKind.Integer => new SetupRange(kind, F("Min") ?? 0, F("Max"), F("Step")), // no Min written = 0 (never written as 0 in any car)
            SetupValueKind.Bool or SetupValueKind.List => new SetupRange(kind, null, null, null),
            _ => null,
        };
    }

    static string? Field(FStructFallback s, string name) =>
        s.Properties.FirstOrDefault(p => p.Name.Text == name)?.Tag?.GenericValue?.ToString();

    /// <summary>A map property of object references → (key, loaded object).</summary>
    static IEnumerable<(string key, UObject obj)> ObjectMap(UObject o, string name)
    {
        if (!o.TryGetValue(out UScriptMap map, name)) yield break;
        foreach (var (k, v) in map.Properties)
        {
            var key = k?.GenericValue?.ToString();
            if (key == null || v?.GenericValue is not FPackageIndex idx) continue;
            UObject? obj = null;
            try { obj = idx.Load(); } catch { }
            if (obj != null) yield return (key, obj);
        }
    }

    /// <summary>Some strings in the game data are UTF-8 read as Latin-1 ("Â°", "â€™"); undo that when it decodes.</summary>
    static string Fix(string s)
    {
        if (!s.Any(c => c >= 0x80) || s.Any(c => c > 0xFF && !Cp1252.Contains(c))) return s;
        try
        {
            var bytes = s.Select(c => Cp1252.IndexOf(c) is var i and >= 0 ? (byte)(0x80 + i) : (byte)c).ToArray();
            return new UTF8Encoding(false, true).GetString(bytes);
        }
        catch { return s; }
    }

    // Windows-1252 0x80–0x9F (the game's text uses these for "â€™"); unused slots are left as NUL.
    const string Cp1252 = "\u20AC\0\u201A\u0192\u201E\u2026\u2020\u2021\u02C6\u2030\u0160\u2039\u0152\0\u017D\0" +
                          "\0\u2018\u2019\u201C\u201D\u2022\u2013\u2014\u02DC\u2122\u0161\u203A\u0153\0\u017E\u0178";
}
