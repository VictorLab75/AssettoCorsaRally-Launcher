using System.Text.RegularExpressions;
using Newtonsoft.Json.Linq;

namespace AcrLauncher.Content;

/// <summary>Keeps an edited table's name map whole (UAssetAPI JSON): every name its rows use is in it.</summary>
static partial class UassetNames
{
    [GeneratedRegex(@"^(.*)_(0|[1-9][0-9]*)$")]
    private static partial Regex FNameNumRe();

    /// <summary>FName keeps a trailing _&lt;number&gt; (no leading zero) apart: "X_0" is stored as "X" + 1.</summary>
    static string FNameBase(string n) => FNameNumRe().Match(n) is { Success: true } m ? m.Groups[1].Value : n;

    static void Add(JObject doc, params string[] names)
    {
        if (doc["NameMap"] is not JArray nm) return;
        var have = nm.Select(x => (string?)x).OfType<string>().ToHashSet(StringComparer.Ordinal);
        foreach (var n in names)
            foreach (var x in new[] { n, FNameBase(n) })
                if (have.Add(x)) nm.Add(x);
    }

    /// <summary>Every FName of an edited table (name values, soft paths, struct names, export and import names).</summary>
    public static void Collect(JObject doc)
    {
        var found = new List<string>();
        void Walk(JToken o)
        {
            if (o is JObject obj)
            {
                var t = (string?)obj["$type"] ?? "";
                if (t.Contains("NamePropertyData") && obj["Value"]?.Type == JTokenType.String) found.Add((string)obj["Value"]!);
                if (t.Contains("FTopLevelAssetPath"))
                    foreach (var k in new[] { "PackageName", "AssetName" })
                        if (obj[k]?.Type == JTokenType.String) found.Add((string)obj[k]!);
                if (t.Contains("StructPropertyData") && obj["Name"]?.Type == JTokenType.String) found.Add((string)obj["Name"]!);
                foreach (var pr in obj.Properties())
                    if (pr.Value is JObject or JArray) Walk(pr.Value);
            }
            else if (o is JArray a) foreach (var v in a) if (v is JObject or JArray) Walk(v);
        }
        Walk(doc["Exports"]!);
        foreach (var e in doc["Exports"] as JArray ?? []) if ((string?)e["ObjectName"] is { } n) found.Add(n);
        foreach (var im in doc["Imports"] as JArray ?? [])
            foreach (var k in new[] { "ObjectName", "ClassName", "ClassPackage" })
                if ((string?)im[k] is { } n) found.Add(n);
        Add(doc, [.. found]);
        // retoc to-zen keeps only the first NamesReferencedFromExportDataCount names for export data: names added at
        // the end would read back wrong in game, so all count
        if (doc["NameMap"] is JArray nm) doc["NamesReferencedFromExportDataCount"] = nm.Count;
    }
}
