using System.Text.Json.Serialization;

namespace AcrLauncher.Content;

/// <summary>Content's JSON caches, by generated code (the launcher is published trimmed; see Core's JsonContexts).</summary>
[JsonSerializable(typeof(StagePacenoteSource))]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string>>), TypeInfoPropertyName = "StockCarsFile")]
[JsonSerializable(typeof(Dictionary<string, string?>), TypeInfoPropertyName = "MaterialIndex")]
[JsonSerializable(typeof(ModLayouts))]
[JsonSerializable(typeof(ModCheckCache.File), TypeInfoPropertyName = "ModCheckFile")]
internal partial class ContentJson : JsonSerializerContext;

/// <summary>The same, written indented.</summary>
[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(Dictionary<string, Dictionary<string, string>>), TypeInfoPropertyName = "StockCarsFile")]
internal partial class ContentJsonIndented : JsonSerializerContext;
