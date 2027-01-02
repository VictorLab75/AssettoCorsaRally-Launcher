using UAssetAPI;
using UAssetAPI.ExportTypes;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;

namespace AcrLauncher.Content;

/// <summary>
/// An empty list (array or set) saved as "zero" in the unversioned layout is read by UAssetAPI 1.1.0 without an element
/// type, and writing it then ends in a NullReferenceException. ACR Builder's stages have one (DT_TracksVariants, an empty
/// DataLayers set): its table looked unreadable and its rows were lost (Discord reports 956AFM and 9J2V2R, 2026-12-27).
/// </summary>
internal static class EmptyLists
{
    /// <summary>Gives those lists a type while the asset is written: <c>using (EmptyLists.Typed(a)) a.Write(…);</c>. Which
    /// one doesn't matter, nothing of it is written. Taken off again after, so the rows still compare as they were read.</summary>
    public static IDisposable Typed(UAsset a)
    {
        var found = new List<ArrayPropertyData>();
        foreach (var e in a.Exports)
        {
            if (e is NormalExport n) Find(n.Data, found);
            if (e is DataTableExport t) Find(t.Table?.Data, found);
        }
        return new Fill(a, found);
    }

    internal static void Find(IEnumerable<PropertyData?>? all, List<ArrayPropertyData> found)
    {
        foreach (var p in all ?? [])
            switch (p)
            {
                case ArrayPropertyData l:
                    if (l.ArrayType == null && (l.Value == null || l.Value.Length == 0)) found.Add(l);
                    else Find(l.Value, found);
                    break;
                case StructPropertyData s: Find(s.Value, found); break;
                case MapPropertyData m when m.Value != null: Find(m.Value.Keys, found); Find(m.Value.Values, found); break;
                case OptionalPropertyData { Value: { } v }: Find([v], found); break;
            }
    }

    sealed class Fill : IDisposable
    {
        readonly List<ArrayPropertyData> _lists;
        public Fill(UAsset a, List<ArrayPropertyData> lists)
        {
            _lists = lists;
            foreach (var l in lists) l.ArrayType = FName.DefineDummy(a, "StructProperty");
        }
        public void Dispose() { foreach (var l in _lists) l.ArrayType = null; }
    }
}
