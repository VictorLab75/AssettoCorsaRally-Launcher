using System.Text;
using AcrLauncher.Core;
using CUE4Parse.Encryption.Aes;
using CUE4Parse.FileProvider;
using CUE4Parse.FileProvider.Objects;
using CUE4Parse.MappingsProvider.Usmap;
using CUE4Parse.UE4.Assets;
using CUE4Parse.UE4.IO.Objects;
using CUE4Parse.UE4.Objects.Core.Misc;
using CUE4Parse.UE4.Versions;
using CUE4Parse.UE4.VirtualFileSystem;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// Which of a mod's packages a check has to read at all. A package made for an older build can only be brought up when
/// it reads differently with that build's layouts than with this one's, so one made only of classes whose layout is
/// the same in every build the launcher knows needs nothing, whenever the mod was made. The package headers (in the
/// containers, no unpacking) say which classes those are; a stage mod's thousands of packages take seconds instead of
/// minutes of unpacking and reading (2026-12-15, Tossa: 4 min 35 s). Anything that can't be told is read as before.
/// </summary>
static class QuickScan
{
    /// <summary>The classes, structs and enums laid out differently in this build and an older one, or held by one
    /// that is; null when packages as a whole are versioned differently (everything is read then).</summary>
    public static HashSet<string>? Changed(Usmap now, IEnumerable<Usmap> older)
    {
        var all = new HashSet<string>(StringComparer.Ordinal);
        foreach (var was in older)
        {
            if (Versions(now) != Versions(was)) return null;
            var changed = new HashSet<string>(StringComparer.Ordinal);
            var heldBy = new Dictionary<string, List<string>>(StringComparer.Ordinal);
            foreach (var u in new[] { now, was })
                foreach (var (name, s) in u.Schemas)
                {
                    var other = u == now ? was : now;
                    var holds = new List<string>();
                    var mine = Own(u, s, holds);
                    if (!other.Schemas.TryGetValue(name, out var o) || Own(other, o, null) != mine) changed.Add(name);
                    foreach (var h in holds) (heldBy.TryGetValue(h, out var l) ? l : heldBy[h] = []).Add(name);
                }
            foreach (var u in new[] { now, was })
                foreach (var e in (IEnumerable<string>?)u.EnumMap?.Keys ?? [])
                    if (Enum(now, e) != Enum(was, e)) changed.Add(e);
            var next = new Queue<string>(changed);
            while (next.TryDequeue(out var c))
                foreach (var h in heldBy.GetValueOrDefault(c) ?? [])
                    if (changed.Add(h)) next.Enqueue(h);
            all.UnionWith(changed);
        }
        return all;
    }

    static string Versions(Usmap u) =>
        $"{u.FileVersionUE4}|{u.FileVersionUE5}|" + string.Join(",", (u.CustomVersionContainer ?? []).Select(v => v.Key + ":" + v.Version));

    static string Enum(Usmap u, string name) =>
        u.EnumMap != null && u.EnumMap.TryGetValue(name, out var e) ? string.Join(",", e.Values.Select(kv => kv.Key + "=" + kv.Value)) : "-";

    /// <summary>A class's or struct's own layout, what it holds by name (<paramref name="holds"/>).</summary>
    static string Own(Usmap u, UsmapSchema s, List<string>? holds)
    {
        var sb = new StringBuilder();
        void Name(string? n) { sb.Append(n); if (!string.IsNullOrEmpty(n)) holds?.Add(n); }
        void Type(UsmapPropertyData? d)
        {
            if (d == null) return;
            sb.Append(d.Type).Append('(');
            switch (d)
            {
                case UsmapStructData sd: Name(sd.StructType); break;
                case UsmapMapData md: Type(md.InnerType); sb.Append(','); Type(md.ValueType); break;
                case UsmapArrayData ad: Type(ad.InnerType); break;
                case UsmapEnumData ed: Name(ed.Name); Type(ed.InnerType); break;
            }
            sb.Append(')');
        }
        Name(s.SuperType);
        sb.Append(':').Append(s.PropCount);
        foreach (var p in s.Properties.OrderBy(kv => kv.Key).Select(kv => kv.Value))
        {
            sb.Append(';').Append(p.Name).Append('/').Append(p.SchemaIndex).Append('/').Append(p.ArrayIndex).Append('/').Append(p.ArraySize).Append('=');
            Type(p.PropertyData);
        }
        return sb.ToString();
    }

    public sealed class Result
    {
        /// <summary>The packages that need no reading: no class of theirs changed, and no material instance (its
        /// shaders follow every build).</summary>
        public HashSet<string> Untouched { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The others, where only the objects of <see cref="Changed"/> classes need reading (a stage's maps: a
        /// few of hundreds of objects). Those in neither are read whole.</summary>
        public HashSet<string> InPart { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>The changed classes, natives and blueprints, by name.</summary>
        public HashSet<string> Changed { get; init; } = [];
    }

    /// <summary>Null when it can't be told (no Oodle runtime): everything is read.</summary>
    public static Result? Scan(GameInstall game, PakMod mod, IReadOnlyCollection<string> paths, HashSet<string> changed,
        string usmapPath, string? oodleDll, CancellationToken ct)
    {
        if (oodleDll == null || !ContentReader.TryInitOodle(oodleDll, out _)) return null;
        var utoc = mod.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return null;
        var res = new Result { Changed = new(changed, StringComparer.Ordinal) };
        using var handles = new PakHandles(); // the mod's container: closed for certain, so its folder can be moved after
        using var p = new DefaultFileProvider(game.PaksDir, SearchOption.TopDirectoryOnly, new VersionContainer(EGame.GAME_UE5_6), StringComparer.OrdinalIgnoreCase);
        p.MappingsContainer = new FileUsmapTypeMappingsProvider(usmapPath, StringComparer.OrdinalIgnoreCase);
        foreach (var f in Directory.EnumerateFiles(game.PaksDir, "*.utoc"))
            if (ModScanner.IsStock(Path.GetFileNameWithoutExtension(f))) p.RegisterVfs(f);
        handles.Register(p, utoc);
        p.SubmitKey(new FGuid(), new FAesKey(new byte[32]));
        p.PostMount();
        ModConvert.Mark("  quick scan: game mounted");
        var own = Path.GetFileNameWithoutExtension(utoc);

        // a blueprint (the mod's or the game's) a package's objects are made of: what it and its parents hold
        var blueprints = new System.Collections.Concurrent.ConcurrentDictionary<IoPackage, bool>(ReferenceEqualityComparer.Instance);
        bool BlueprintSame(IoPackage b, int depth)
        {
            if (blueprints.TryGetValue(b, out var known)) return known;
            if (depth > 20) return false;
            var same = ChangedImports(b) is { Count: 0 };
            if (same)
                foreach (var i in b.ImportMap)
                {
                    if (!i.IsPackageImport) continue;
                    var r = b.ResolveObjectIndex(i);
                    if (r == null) { same = false; break; }
                    var cls = r.Class?.Name.Text ?? "";
                    if ((cls.EndsWith("GeneratedClass", StringComparison.Ordinal) || cls == "UserDefinedStruct")
                        && (r.Package is not IoPackage q || q != b && !BlueprintSame(q, depth + 1))) { same = false; break; }
                }
            return blueprints[b] = same;
        }
        // the changed classes and structs a package refers to; null when one can't be told
        HashSet<string>? ChangedImports(IoPackage k)
        {
            var found = new HashSet<string>(StringComparer.Ordinal);
            foreach (var i in k.ImportMap)
            {
                if (!i.IsScriptImport) continue;
                if (k.ResolveObjectIndex(i)?.Name.Text is not { } n) return null;
                if (n.StartsWith("Default__", StringComparison.Ordinal)) n = n["Default__".Length..];
                if (changed.Contains(n)) found.Add(n);
            }
            return found;
        }
        // true: nothing to read; false: objects to read, all of them told by their class's name; null: read it whole
        bool? Same(string rel)
        {
            if (!p.Files.TryGetValue(rel, out var file) || file is not VfsEntry { Vfs.Name: var vfs }
                || !Path.GetFileNameWithoutExtension(vfs).Equals(own, StringComparison.OrdinalIgnoreCase)) return null;
            if (p.LoadPackage(file) is not IoPackage k) return null;
            if (ChangedImports(k) is not { } refers) return null;
            var same = refers.Count == 0;
            foreach (var e in k.ExportMap)
            {
                if (e.ClassIndex.IsNull) return null;
                if (e.ClassIndex.IsScriptImport)
                {
                    var n = k.ResolveObjectIndex(e.ClassIndex)?.Name.Text;
                    if (n == null || n.Contains("MaterialInstanceConstant", StringComparison.Ordinal)) return null; // its shaders follow every build
                    refers.Remove(n);
                    if (changed.Contains(n)) same = false;
                }
                else if (e.ClassIndex.IsPackageImport)
                {
                    var r = k.ResolveObjectIndex(e.ClassIndex);
                    if (r?.Package is not IoPackage b) return null;
                    if (!BlueprintSame(b, 0)) { same = false; lock (res) res.Changed.Add(r.Name.Text); }
                }
                // a blueprint of its own: made of what the package and its parents hold
                if ((e.ClassIndex.IsExport || e.SuperIndex.IsPackageImport) && !BlueprintSame(k, 0)) return null;
            }
            // one that is no object's class (a struct held by an object of another class): which object, the header doesn't say
            return refers.Count > 0 ? null : same;
        }
        Parallel.ForEach(paths, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8), CancellationToken = ct }, rel =>
        {
            bool? same;
            try { same = Same(rel); } catch { return; } // read as before
            if (same is { } s) lock (res) (s ? res.Untouched : res.InPart).Add(rel);
        });
        ModConvert.Mark($"  quick scan: {paths.Count} packages looked at");
        return res;
    }
}
