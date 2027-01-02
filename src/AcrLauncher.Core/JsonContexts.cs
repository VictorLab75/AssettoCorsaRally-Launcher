using System.Text.Json;
using System.Text.Json.Serialization;

namespace AcrLauncher.Core;

/// <summary>
/// The launcher's JSON files, read and written by generated code instead of reflection: the published launcher is
/// trimmed, and reflection over trimmed types is what the trim warnings (IL2026) were about. One context per file
/// format, so each keeps the options it always had (settings: enums as names; the state files: enums as numbers).
/// </summary>
[JsonSourceGenerationOptions(WriteIndented = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(LauncherSettings))]
internal partial class SettingsJson : JsonSerializerContext;

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(ModFixes.State), TypeInfoPropertyName = "ModFixesState")]
[JsonSerializable(typeof(TableMods.State), TypeInfoPropertyName = "TableModsState")]
[JsonSerializable(typeof(PacenoteEdit))]
[JsonSerializable(typeof(CarSetupFile.Share))]
[JsonSerializable(typeof(UpdateCheck.Release[]))]
[JsonSerializable(typeof(ModCatalog.Catalog), TypeInfoPropertyName = "ModCatalogCatalog")]
[JsonSerializable(typeof(ModCatalog.Entry), TypeInfoPropertyName = "ModCatalogEntry")]
[JsonSerializable(typeof(ModCatalog.Download), TypeInfoPropertyName = "ModCatalogDownload")]
[JsonSerializable(typeof(List<ModCatalog.Entry>), TypeInfoPropertyName = "ModCatalogEntryList")]
[JsonSerializable(typeof(ModLibraryService.Vote))]
[JsonSerializable(typeof(ModLibraryService.Rating))]
[JsonSerializable(typeof(ModLibraryService.RatingList))]
internal partial class CoreJson : JsonSerializerContext;

/// <summary>Small helpers for the generated contexts.</summary>
public static class JsonFiles
{
    /// <summary>A JSON object of string values (sidecar notes), written without reflection.</summary>
    public static string Object(IEnumerable<(string Key, string? Value)> values, bool indented = true)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, new JsonWriterOptions { Indented = indented }))
        {
            w.WriteStartObject();
            foreach (var (k, v) in values) w.WriteString(k, v);
            w.WriteEndObject();
        }
        return System.Text.Encoding.UTF8.GetString(ms.ToArray());
    }
}
