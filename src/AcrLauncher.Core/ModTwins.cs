using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace AcrLauncher.Core;

/// <summary>One copy of a mod that is installed more than once.</summary>
public sealed record ModCopy(string Folder, bool Enabled, IReadOnlyList<PakMod> Mods)
{
    public DateTime Modified { get; } = Mods.SelectMany(m => m.Files).Select(File.GetLastWriteTime).DefaultIfEmpty().Max();
    public long SizeBytes => Mods.Sum(m => m.SizeBytes);
}

/// <summary>A mod installed more than once (a new version put in beside the old one, in another folder), at least one copy on.</summary>
public sealed record ModTwin(string Name, IReadOnlyList<ModCopy> Copies)
{
    /// <summary>These very copies: changes when one is switched, replaced or removed ("keep them all" is remembered under it).</summary>
    public string Key => string.Join("|", Copies.SelectMany(c => c.Mods).OrderBy(m => m.Id, StringComparer.OrdinalIgnoreCase).ThenBy(m => m.Enabled)
        .Select(m => $"{m.Id}:{(m.Enabled ? 1 : 0)}:{m.SizeBytes}:{m.Files.Max(f => File.GetLastWriteTimeUtc(f).Ticks)}")).ToLowerInvariant();
}

public static class ModTwins
{
    static readonly Regex CopyMark = new(@"\s*(- (Copy|Copie|Kopie|Copia|Kopia|Cópia)( \(\d+\))?|\(\d+\))$", RegexOptions.IgnoreCase);
    static readonly ConcurrentDictionary<(string, long, DateTime), IReadOnlySet<string>> Cache = new();

    /// <summary>The set's name without the mark Windows gives a second copy ("X_P - Copy", "X_P (1)").</summary>
    static string NameOf(PakMod m) => CopyMark.Replace(m.Name, "");

    /// <summary>
    /// The mods there more than once. Two sets are the same mod when they have one name and hold largely the same game files
    /// (modders reuse names like "pakchunk99-Mods_P": the name alone says nothing), or, both on under different names, when
    /// they hold the same stage level and largely the same files. The launcher's own mods are left out, and so are copies that
    /// are all off: the game loads none of them.
    /// </summary>
    /// <param name="files">the game files of a set (default: read from its .utoc); empty when they can't be told.</param>
    public static List<ModTwin> Find(IEnumerable<PakMod> mods, Func<PakMod, IReadOnlySet<string>>? files = null)
    {
        files ??= FilesOf;
        var all = mods.Where(m => !ModStore.IsLaunchers(m)).ToList();
        var groups = new List<List<PakMod>>();
        foreach (var g in all.GroupBy(NameOf, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            foreach (var m in g)
                if (groups.FirstOrDefault(x => NameOf(x[0]).Equals(g.Key, StringComparison.OrdinalIgnoreCase) && Same(x[0], m, files)) is { } mine) mine.Add(m);
                else groups.Add([m]);
        // a stage whose new version has another name: two of them on fight over one level
        var named = groups.Where(g => g.Count > 1).SelectMany(g => g).ToHashSet();
        var levels = new Dictionary<string, List<PakMod>>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in all.Where(m => m.Enabled && !named.Contains(m)))
            foreach (var l in files(m).Where(f => f.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) && !f.Contains("/_Generated_/", StringComparison.OrdinalIgnoreCase)))
                (levels.TryGetValue(l, out var list) ? list : levels[l] = []).Add(m);
        var paired = new HashSet<PakMod>();
        foreach (var first in levels.Values.Where(l => l.Count > 1).SelectMany(l => l.Select(m => (m, l))))
        {
            if (paired.Contains(first.m)) continue;
            var a = files(first.m);
            var same = first.l.Where(m => m != first.m && !paired.Contains(m) && Shared(a, files(m)) * 2 >= Math.Max(a.Count, files(m).Count)).ToList();
            if (same.Count == 0) continue;
            groups.Add([first.m, .. same]);
            paired.Add(first.m); paired.UnionWith(same);
        }

        // sets of one mod (a folder with several containers) are one question
        return groups.Where(g => g.Count > 1 && g.Any(m => m.Enabled))
            .GroupBy(g => string.Join("|", g.Select(m => $"{m.Directory}").Order(StringComparer.OrdinalIgnoreCase)), StringComparer.OrdinalIgnoreCase)
            .SelectMany(same => same.First().Select(m => m.Directory).Distinct(StringComparer.OrdinalIgnoreCase).Count() == same.First().Count
                ? [same.SelectMany(g => g).GroupBy(m => m.Directory, StringComparer.OrdinalIgnoreCase).Select(d => d.ToList()).ToList()]
                : same.Select(g => g.Select(m => new List<PakMod> { m }).ToList())) // two copies in one folder: by file
            .Select(copies => new ModTwin(NameOf(copies[0][0]), copies.Select(c => new ModCopy(c[0].Folder, c.Any(m => m.Enabled), c))
                .OrderByDescending(c => c.Modified).ThenByDescending(c => c.Enabled).ToList()))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static bool Same(PakMod a, PakMod b, Func<PakMod, IReadOnlySet<string>> files)
    {
        var (fa, fb) = (files(a), files(b));
        // no file list: only a plain copy is sure to be the same mod
        if (fa.Count == 0 || fb.Count == 0) return fa.Count == fb.Count && a.SizeBytes == b.SizeBytes;
        return Shared(fa, fb) * 2 >= Math.Min(fa.Count, fb.Count);
    }

    static int Shared(IReadOnlySet<string> a, IReadOnlySet<string> b) => a.Count <= b.Count ? a.Count(b.Contains) : b.Count(a.Contains);

    static IReadOnlySet<string> FilesOf(PakMod m)
    {
        var utoc = m.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return new HashSet<string>();
        var fi = new FileInfo(utoc);
        return Cache.GetOrAdd((fi.FullName, fi.Length, fi.LastWriteTimeUtc),
            _ => IoStoreToc.PathsOf(m.Set).Select(p => p.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase));
    }

    /// <summary>Keeps one copy, switched on, and deletes the others for good (nothing is deleted when one of them can't be).</summary>
    public static void Keep(GameInstall game, ModTwin twin, ModCopy keep, Func<bool>? isGameRunning = null)
    {
        if (!twin.Copies.Contains(keep)) throw new ArgumentException("not a copy of this mod", nameof(keep));
        if (keep.Mods.SelectMany(m => m.Files).FirstOrDefault(f => !File.Exists(f)) is { } gone)
            throw new ModOperationException(L.F("Nothing was deleted: {0}", gone));
        ModStore.Delete(game, twin.Copies.Where(c => c != keep).SelectMany(c => c.Mods), isGameRunning);
        ModStore.SetEnabled(game, keep.Mods, true, isGameRunning);
    }
}
