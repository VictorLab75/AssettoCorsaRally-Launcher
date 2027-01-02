using AcrLauncher.Core;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.UE4.IO;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;

namespace AcrLauncher.Content;

/// <summary>
/// The packages a mod's container holds and the ones they import, from its container header (no package is read).
/// The mod check unpacks a mod next to the game and the other mods it imports from, instead of next to every mod: each
/// retoc run reads every container it's given, and with a few hundred mods that cost more than the unpacking itself
/// (about 5 ms per mod container a run, 2026-12-21).
/// </summary>
internal static class ContainerImports
{
    /// <param name="Own">the packages it holds.</param>
    /// <param name="Imports">the packages they import that it doesn't hold.</param>
    public sealed record Header(HashSet<FPackageId> Own, HashSet<FPackageId> Imports);

    /// <summary>Null when it can't be read (no Oodle runtime, no IoStore container): the mod is then staged with every mod.</summary>
    public static Header? Read(PakMod mod, string? oodleDll)
    {
        var utoc = mod.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null || oodleDll == null || !ContentReader.TryInitOodle(oodleDll, out _)) return null;
        try
        {
            using var handles = new PakHandles();
            using var p = new DefaultFileProvider(Path.GetDirectoryName(utoc)!, SearchOption.TopDirectoryOnly,
                new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
            handles.Register(p, utoc);
            p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
            var (own, imports, any) = (new HashSet<FPackageId>(), new HashSet<FPackageId>(), false);
            foreach (var io in p.MountedVfs.OfType<IoStoreReader>())
                if (io.ContainerHeader is { } h)
                {
                    any = true;
                    own.UnionWith(h.PackageIds);
                    foreach (var e in h.StoreEntries) imports.UnionWith(e.ImportedPackages);
                }
            if (!any) return null;
            imports.ExceptWith(own);
            return new Header(own, imports);
        }
        catch { return null; }
    }

    /// <summary>
    /// The mods (of <paramref name="others"/>) the mod's packages import from, and those theirs import from. Null when
    /// the mod's own header can't be read: every one is needed then. One whose header can't be read is always needed.
    /// </summary>
    public static HashSet<PakMod>? Needed(PakMod mod, IReadOnlyList<PakMod> others, Func<PakMod, Header?> header)
    {
        if (header(mod) is not { } h) return null;
        var needed = new HashSet<PakMod>();
        var wanted = new HashSet<FPackageId>(h.Imports);
        for (var grew = true; grew;)
        {
            grew = false;
            foreach (var m in others)
            {
                if (needed.Contains(m)) continue;
                var o = header(m);
                if (o != null && !o.Own.Overlaps(wanted)) continue;
                needed.Add(m);
                var before = wanted.Count;
                if (o != null) wanted.UnionWith(o.Imports);
                if (wanted.Count > before) grew = true;
            }
        }
        return needed;
    }
}
