using Newtonsoft.Json;
using UAssetAPI;
using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;
using UAssetAPI.UnrealTypes;
using UAssetAPI.Unversioned;

namespace AcrLauncher.Content;

/// <summary>
/// UE's TOptional property (FOptionalProperty), which UAssetAPI 1.1.0 has no type for: without it, a table with one
/// (DT_Tracks.FixedWeatherOptions, DT_TracksVariants.ElevationAtStart) can't be read row by row. UAssetAPI finds it on
/// its own: its property registry takes every PropertyData type of the assemblies that reference it.
/// Layout (FOptionalProperty::SerializeItem): a 32-bit "is set", then the value as an element (no tag), when set. The
/// inner type comes from the usmap (an optional is listed there like an array: one inner type). Checked 2026-11-20 on
/// build 26756580: the game's (unversioned) and a mod's (tagged) DT_Tracks and DT_TracksVariants read the values
/// CUE4Parse reads and write back byte for byte.
/// </summary>
public sealed class OptionalPropertyData : PropertyData<PropertyData>
{
    static readonly FString Type = new("OptionalProperty");

    /// <summary>From the usmap when read; not needed to write (the value carries its own type).</summary>
    [JsonIgnore] public FName? InnerType;
    [JsonIgnore] public FName? InnerStructType;

    public OptionalPropertyData(FName name) : base(name) { }
    public OptionalPropertyData() { }

    public override FString PropertyType => Type;

    void Resolve(UAsset asset)
    {
        if (InnerType != null) return;
        if (asset.Mappings != null && asset.Mappings.TryGetPropertyData(Name, Ancestry, asset, out UsmapArrayData d))
        {
            InnerType = FName.DefineDummy(asset, d.InnerType.Type.ToString());
            if (d.InnerType is UsmapStructData s) InnerStructType = FName.DefineDummy(asset, s.StructType);
        }
        if (InnerType == null) throw new InvalidOperationException($"No inner type for the optional property {Name} (not in the mappings).");
    }

    public override void Read(AssetBinaryReader reader, bool includeHeader, long leng1, long leng2 = 0,
        PropertySerializationContext serializationContext = PropertySerializationContext.Normal)
    {
        Resolve(reader.Asset);
        if (includeHeader && !reader.Asset.HasUnversionedProperties) ReadEndPropertyTag(reader);
        if (reader.ReadInt32() == 0) { Value = null; return; }
        var v = MainSerializer.TypeToClass(InnerType, Name, Ancestry, Name, null, reader.Asset, null, 0,
            EPropertyTagFlags.None, ArrayIndex, false, false, null);
        if (v is StructPropertyData s) s.StructType = InnerStructType;
        v.Read(reader, false, Math.Max(0, leng1 - 4), 0, PropertySerializationContext.Array);
        Value = v;
    }

    public override int Write(AssetBinaryWriter writer, bool includeHeader,
        PropertySerializationContext serializationContext = PropertySerializationContext.Normal)
    {
        if (includeHeader && !writer.Asset.HasUnversionedProperties) WriteEndPropertyTag(writer);
        var start = writer.BaseStream.Position;
        writer.Write(Value != null ? 1 : 0);
        Value?.Write(writer, false, PropertySerializationContext.Array);
        return (int)(writer.BaseStream.Position - start);
    }

    protected override void HandleCloned(PropertyData res)
    {
        if (res is OptionalPropertyData o) o.Value = (PropertyData?)Value?.Clone();
    }
}
