using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Assets.Exports;
using CUE4Parse.UE4.Assets.Objects;
using CUE4Parse.UE4.Objects.StructUtils;
using CUE4Parse.UE4.Objects.UObject;

namespace AcrLauncher.Content;

/// <summary>One condition of a lock: the option at Target/Path holds Value (an enum number or 0/1).</summary>
public sealed record OptionRequirement(string Target, string Path, string Value);

/// <summary>
/// One of an option's conditional configurations (DA_&lt;Key&gt;Option.Configuration.ConditionalConfigurations):
/// when every requirement holds, the game locks the option, at <see cref="LockedValue"/> when it has one (else at
/// its current value). <see cref="Unavailable"/> is the game's bIsUnavailable (shown like a lock).
/// </summary>
public sealed record OptionLock(IReadOnlyList<OptionRequirement> Requirements, string? LockedValue, bool Unavailable);

public sealed partial class ContentReader
{
    /// <summary>
    /// The option's locks. The requirement and locked values are property bags (FInstancedPropertyBag) whose
    /// value bytes CUE4Parse skips, so they are read from the package bytes: each bag's descriptor ID (a GUID) is
    /// followed by its name (8 bytes), type (1), container types and flags (5), SerialSize (int32) and the value as
    /// an unversioned struct of one property: a uint16 fragment header (bit 7: has zeroes) then either a zero
    /// mask byte (bit 0 set: the value is 0/false) or the value byte. Bags are found in the asset's order.
    /// </summary>
    static List<OptionLock> ReadLocks(DefaultFileProvider p, string pkgPath, UObject main, List<string>? problems, string key)
    {
        var locks = new List<OptionLock>();
        if (!main.TryGetValue(out FStructFallback cfg, "Configuration")
            || !cfg.TryGetValue(out UScriptArray conds, "ConditionalConfigurations") || conds.Properties.Count == 0)
            return locks;
        if (!p.TrySaveAsset(pkgPath, out var raw) || raw == null) { problems?.Add($"option {key}: no package bytes for its locks"); return locks; }
        var cursor = 0;
        string? Value(object? bagValue)
        {
            var bag = bagValue switch { FScriptStruct ss => ss.StructType as FInstancedPropertyBag, FInstancedPropertyBag b => b, _ => null };
            if (bag == null || bag.PropertyDescs is not { Length: 1 } descs || bag.SerialSize <= 0) return null;
            var v = BagByte(raw, descs[0].ID, bag.SerialSize, ref cursor);
            return v?.ToString();
        }
        foreach (var c in conds.Properties)
        {
            if (c.GetValue(typeof(FStructFallback)) is not FStructFallback cond) continue;
            var reqs = new List<OptionRequirement>();
            var ok = true;
            if (cond.TryGetValue(out UScriptArray ra, "Requirements"))
                foreach (var r in ra.Properties)
                {
                    if (r.GetValue(typeof(FStructFallback)) is not FStructFallback req || !req.TryGetValue(out FStructFallback pr, "PropertyReference")) { ok = false; continue; }
                    var structName = pr.GetOrDefault<FPackageIndex>("Struct")?.Name ?? "";
                    var path = pr.GetOrDefault<FName[]>("Path")?.Select(n => n.Text).ToList() ?? [];
                    var value = Value(req.Properties.FirstOrDefault(x => x.Name.Text == "Value")?.Tag?.GenericValue);
                    var target = TargetOf(structName, path);
                    if (target == null || value == null) { ok = false; continue; }
                    reqs.Add(new OptionRequirement(target, string.Join(".", path), value));
                }
            if (!cond.TryGetValue(out FStructFallback conf, "Configuration")) continue;
            var lockedBag = conf.Properties.FirstOrDefault(x => x.Name.Text == "LockedValue")?.Tag?.GenericValue;
            string? locked = conf.GetOrDefault<bool>("bHasLockedValue") ? Value(lockedBag) : null;
            var isLocked = conf.GetOrDefault<bool>("bIsLocked");
            var unavailable = conf.GetOrDefault<bool>("bIsUnavailable");
            if (!ok || reqs.Count == 0) { problems?.Add($"option {key}: a lock condition couldn't be read"); continue; }
            if (isLocked || unavailable) locks.Add(new OptionLock(reqs, locked, unavailable));
        }
        return locks;
    }

    /// <summary>Where an option's struct lives for the launcher (and the mod): the Single Stage settings structs,
    /// or the driving aids inside GameOptions (path loses its "DrivingAids" head). Null for anything else.</summary>
    static string? TargetOf(string structName, List<string> path)
    {
        if (Targets.Contains(structName)) return structName;
        if (structName == "GameOptions" && path.Count > 1 && path[0] == "DrivingAids") { path.RemoveAt(0); return "DrivingAids"; }
        return null;
    }

    /// <summary>The value byte of a one-property bag whose descriptor has this ID, searched from <paramref name="cursor"/>.</summary>
    internal static int? BagByte(byte[] raw, CUE4Parse.UE4.Objects.Core.Misc.FGuid id, int serialSize, ref int cursor)
    {
        Span<byte> g = stackalloc byte[16];
        BitConverter.TryWriteBytes(g[0..4], id.A); BitConverter.TryWriteBytes(g[4..8], id.B);
        BitConverter.TryWriteBytes(g[8..12], id.C); BitConverter.TryWriteBytes(g[12..16], id.D);
        var at = raw.AsSpan(cursor).IndexOf(g);
        if (at < 0) return null;
        var pos = cursor + at + 16 + 8 + 1 + 5;
        if (pos + 4 + serialSize > raw.Length || BitConverter.ToInt32(raw, pos) != serialSize || serialSize < 3) return null;
        cursor = pos + 4 + serialSize;
        var d = pos + 4;
        var header = raw[d] | raw[d + 1] << 8;
        if ((header & 0x80) != 0) return (raw[d + 2] & 1) != 0 ? 0 : serialSize > 3 ? raw[d + 3] : null;
        return raw[d + 2];
    }
}
