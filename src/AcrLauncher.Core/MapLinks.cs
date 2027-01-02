using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace AcrLauncher.Core;

public readonly record struct GeoPoint(double Lat, double Lon);

/// <summary>A stop of an itinerary: a place on the globe, or a name still to be looked up.</summary>
public sealed record MapStop(GeoPoint? At, string Name = "");

/// <summary>What a map link, a file or a few typed points say about a road.</summary>
/// <param name="Source">"Google Maps", "GPX"…</param>
/// <param name="Stops">the points to drive through, in order: the road between them is still to be found.</param>
/// <param name="Lines">roads drawn point by point (files): nothing to find.</param>
public sealed record MapRoad(string Source, IReadOnlyList<MapStop> Stops, IReadOnlyList<MapLine> Lines)
{
    public bool IsDrawn => Lines.Count > 0;
}

public sealed record MapLine(string Name, IReadOnlyList<GeoPoint> Points);

/// <summary>The link can't be used; the message is for the user.</summary>
public sealed class MapLinkException(string message) : Exception(message);

/// <summary>
/// Reads a road out of what map sites give: the address of an itinerary (Google Maps, Mapy, Apple Maps, OpenStreetMap,
/// Bing, HERE, GraphHopper, BRouter), a file (GPX, KML, KMZ, GeoJSON, csv of lat,lon) or points typed by hand. Only the
/// address itself is read, never the site's pages; short links and My Maps need one request (<see cref="MapServices"/>).
/// </summary>
public static partial class MapLinks
{
    const StringComparison Ci = StringComparison.OrdinalIgnoreCase;

    public static bool IsLink(string text) => Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) && u.Scheme is "http" or "https";

    /// <summary>Adds the "https://" people leave out ("maps.app.goo.gl/x").</summary>
    public static string Clean(string text)
    {
        text = text.Trim().Trim('"', '<', '>');
        return !text.Contains("://") && !text.Contains(' ') && !text.Contains('\n') && BareLink().IsMatch(text) ? "https://" + text : text;
    }

    static string Host(Uri u) => u.Host.StartsWith("www.", Ci) ? u.Host[4..].ToLowerInvariant() : u.Host.ToLowerInvariant();

    /// <summary>A link that only leads to the real one: followed once, its target read.</summary>
    public static bool IsShort(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u)) return false;
        var (host, path) = (Host(u), u.AbsolutePath);
        return host is "maps.app.goo.gl" or "goo.gl" or "maps.apple"
            || host is "osm.org" or "openstreetmap.org" && path.StartsWith("/go/", Ci)
            || IsMapy(host) && path.StartsWith("/s/", Ci)
            || host == "maps.apple.com" && path.StartsWith("/p/", Ci);
    }

    static bool IsMapy(string host) => host is "mapy.com" or "mapy.cz" || host.EndsWith(".mapy.com", Ci) || host.EndsWith(".mapy.cz", Ci);
    static bool IsGoogle(string host) => GoogleHost().IsMatch(host);

    /// <summary>The file a Google My Maps link's map can be had as, null for other links.</summary>
    public static string? MyMapsKml(string link)
    {
        if (!Uri.TryCreate(link, UriKind.Absolute, out var u) || !IsGoogle(Host(u)) || !u.AbsolutePath.Contains("/maps/d/", Ci)) return null;
        return Get(Query(u), "mid") is { Length: > 0 } mid ? "https://www.google.com/maps/d/kml?forcekml=1&mid=" + Uri.EscapeDataString(mid) : null;
    }

    public static bool IsRallyMaps(string link) =>
        Uri.TryCreate(link, UriKind.Absolute, out var u) && Host(u) is "rally-maps.com" or "rallyekarte.de" or "rajdtrasa.pl";

    /// <summary>The rally or stage a rally-maps.com address is about ("…/Rallye-Monte-Carlo-2020" → "Rallye Monte Carlo 2020").</summary>
    public static string RallyMapsName(string link)
    {
        var last = new Uri(link).AbsolutePath.Trim('/').Split('/').LastOrDefault(s => s.Length > 0) ?? "";
        return Uri.UnescapeDataString(last).Replace('-', ' ').Trim();
    }

    /// <summary>Reads an itinerary's address (not a short link) or typed points.</summary>
    public static MapRoad Read(string text)
    {
        text = Clean(text);
        if (text.Length == 0) throw new MapLinkException(L.T("Paste a link first."));
        if (!IsLink(text)) return Typed(text);
        var u = new Uri(text);
        var host = Host(u);
        var q = Query(u);
        if (host == "consent.google.com" && Get(q, "continue") is { } go) return Read(go);
        if (IsRallyMaps(text))
            throw new MapLinkException(L.T("rally-maps.com doesn't let other programs read its maps. Open the page, then make the same route in Google Maps or Mapy and paste that link here."));
        var (name, stops) =
            IsGoogle(host) ? ("Google Maps", Google(u, q)) :
            IsMapy(host) ? ("Mapy", Mapy(q)) :
            host == "maps.apple.com" ? ("Apple Maps", Apple(q)) :
            host is "openstreetmap.org" or "osm.org" ? ("OpenStreetMap", Osm(q)) :
            host == "bing.com" ? ("Bing Maps", Bing(q)) :
            (host, Other(u, q));
        if (stops.Count < 2)
            throw new MapLinkException(L.F("No itinerary was found in this {0} link. Make a route with a start and a finish, then copy its link.", name));
        return new MapRoad(name, stops, []);
    }

    // --- typed points: one per line, or parted by ; | → ---

    static MapRoad Typed(string text)
    {
        var parts = text.Split(['\n', '\r', ';', '|', '→'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2) throw new MapLinkException(L.T("Paste a route link, or at least a start and a finish, one per line."));
        return new MapRoad(L.T("the points you typed"), parts.Select(Stop).ToList(), []);
    }

    static MapStop Stop(string s)
    {
        s = s.Trim();
        return Pair(s) is { } p ? new(p) : new(null, s);
    }

    /// <summary>"43.979, 7.409" (also with N/S/E/W after the numbers), null for anything else.</summary>
    internal static GeoPoint? Pair(string s)
    {
        var m = PairText().Match(s.Trim());
        if (!m.Success) return null;
        double lat = N(m.Groups[1].Value), lon = N(m.Groups[3].Value);
        if (m.Groups[2].Value is "S" or "s") lat = -lat;
        if (m.Groups[4].Value is "W" or "w") lon = -lon;
        return Good(lat, lon);
    }

    static GeoPoint? Good(double lat, double lon) => Math.Abs(lat) <= 85 && Math.Abs(lon) <= 180 && (lat != 0 || lon != 0) ? new GeoPoint(lat, lon) : null;
    static double N(string s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : double.NaN;

    static List<(string Key, string Value)> Query(Uri u) => u.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries)
        .Select(p => p.Split('=', 2)).Select(p => (Un(p[0]), p.Length > 1 ? Un(p[1]) : "")).ToList();
    static string Un(string s) => Uri.UnescapeDataString(s.Replace('+', ' '));
    static string? Get(List<(string Key, string Value)> q, string key) => q.Where(x => x.Key.Equals(key, Ci)).Select(x => x.Value).FirstOrDefault();

    // --- Google Maps ---

    /// <summary>A node of the address's "data=": "!1m5" holds the next five fields, "!1d7.3" is a number.</summary>
    internal sealed record Field(int Id, char Type, string Value, List<Field> Children)
    {
        public bool Is(int id, char type) => Id == id && Type == type;
    }

    internal static List<Field> Fields(string data)
    {
        var flat = data.Split('!', StringSplitOptions.RemoveEmptyEntries).Select(t => FieldText().Match(t)).Where(m => m.Success)
            .Select(m => (Id: int.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture), Type: m.Groups[2].Value[0], Value: m.Groups[3].Value)).ToList();
        var i = 0;
        List<Field> Take(int end, int depth)
        {
            var list = new List<Field>();
            while (i < end)
            {
                var (id, type, value) = flat[i++];
                var kids = type == 'm' && depth < 30 && int.TryParse(value, out var n) && n > 0 ? Take(Math.Min(end, i + Math.Min(n, flat.Count)), depth + 1) : [];
                list.Add(new Field(id, type, value, kids));
            }
            return list;
        }
        return Take(flat.Count, 0);
    }

    /// <summary>"!1d(lon)!2d(lat)" right below a node.</summary>
    static GeoPoint? LonLat(Field? f)
    {
        var x = f?.Children.FirstOrDefault(c => c.Is(1, 'd'));
        var y = f?.Children.FirstOrDefault(c => c.Is(2, 'd'));
        return x != null && y != null ? Good(N(y.Value), N(x.Value)) : null;
    }

    static List<MapStop> Google(Uri u, List<(string Key, string Value)> q)
    {
        if (Get(q, "link") is { } inner && IsLink(inner) && !inner.Contains("link=", Ci)) return Read(inner).Stops.ToList();
        // the documented form: /maps/dir/?api=1&origin=…&waypoints=a|b&destination=…
        if (Get(q, "destination") is { } to)
            return new[] { Get(q, "origin") ?? "" }.Concat((Get(q, "waypoints") ?? "").Split('|')).Append(to)
                .Select(s => s.StartsWith("via:", Ci) ? s[4..] : s).Where(s => s.Trim().Length > 0).Select(Stop).ToList();
        // the old form: ?saddr=…&daddr=a to:b
        if (Get(q, "daddr") is { } da)
            return new[] { Get(q, "saddr") ?? "" }.Concat(da.Split("to:")).Where(s => s.Trim().Length > 0).Select(Stop).ToList();

        var path = u.AbsolutePath;
        var dir = path.IndexOf("/dir/", Ci);
        if (dir < 0) return [];
        var parts = path[(dir + 5)..].Split('/');
        var data = parts.FirstOrDefault(p => p.StartsWith("data=", Ci));
        var named = parts.TakeWhile(p => !p.StartsWith('@') && !p.StartsWith("data=", Ci) && !p.StartsWith("am=", Ci)).Select(p => Un(p).Trim()).ToList();
        while (named.Count > 0 && named[^1].Length == 0) named.RemoveAt(named.Count - 1);
        // the route: !4m…!4m…, one "!1m…" per stop in the order of the path ("!1m0": the path says it all), each with its
        // place "!2m2!1d!2d" and the points the road was dragged through after it, "!3m4!1m2!1d!2d"
        var route = data == null ? null : Fields(Uri.UnescapeDataString(data[5..])).Where(f => f.Is(4, 'm')).SelectMany(f => f.Children).FirstOrDefault(f => f.Is(4, 'm'));
        var blocks = route?.Children.Where(f => f.Is(1, 'm')).ToList() ?? [];
        var stops = new List<MapStop>();
        for (var i = 0; i < Math.Max(named.Count, blocks.Count); i++)
        {
            var text = i < named.Count ? named[i] : "";
            var block = i < blocks.Count ? blocks[i] : null;
            var typed = Pair(text);
            var at = typed ?? LonLat(block?.Children.FirstOrDefault(c => c.Is(2, 'm')));
            if (at != null || text.Length > 0) stops.Add(new MapStop(at, typed == null ? text : ""));
            foreach (var via in block?.Children.Where(c => c.Is(3, 'm')) ?? [])
                if (LonLat(via.Children.FirstOrDefault(c => c.Is(1, 'm'))) is { } p) stops.Add(new MapStop(p));
        }
        return stops;
    }

    // --- Mapy ---

    const string MapyDigits = "0ABCD2EFGH4IJKLMN6OPQRST8UVWXYZ-1abcd3efgh5ijklmn7opqrst9uvwxyz.";

    /// <summary>The points of Mapy's "rc=": each number is whole (5 characters) or the step from the last one (2 or 3).</summary>
    internal static List<GeoPoint> MapyPoints(string rc)
    {
        var list = new List<GeoPoint>();
        var i = 0;
        int Take(int n)
        {
            var v = 0;
            for (; n > 0; n--)
            {
                var d = i < rc.Length ? MapyDigits.IndexOf(rc[i++]) : -1;
                if (d < 0) throw new FormatException("rc");
                v = v << 6 | d;
            }
            return v;
        }
        int[] at = [0, 0];
        var axis = 0;
        while (i < rc.Length)
        {
            var n = Take(1);
            if ((n & 48) == 48) at[axis] = (n & 15) << 24 | Take(4);
            else if ((n & 32) != 0) at[axis] += ((n & 15) << 12 | Take(2)) - (1 << 15);
            else at[axis] += ((n & 31) << 6 | Take(1)) - (1 << 10);
            if (axis == 1 && Good(at[1] * 180.0 / (1 << 28) - 90, at[0] * 360.0 / (1 << 28) - 180) is { } p) list.Add(p);
            axis ^= 1;
        }
        return list;
    }

    static List<MapStop> Mapy(List<(string Key, string Value)> q)
    {
        if (Get(q, "end") is { } end && Get(q, "start") is { } start) // the documented link: "lon,lat"
            return new[] { start }.Concat((Get(q, "waypoints") ?? "").Split(';')).Append(end).Select(LonFirst).OfType<GeoPoint>().Select(p => new MapStop(p)).ToList();
        try { return MapyPoints(Get(q, "rc") ?? "").Select(p => new MapStop(p)).ToList(); }
        catch (FormatException) { return []; }
    }

    static GeoPoint? LonFirst(string s) => s.Split(',') is { Length: >= 2 } p ? Good(N(p[1]), N(p[0])) : null;

    // --- the others ---

    static List<MapStop> Apple(List<(string Key, string Value)> q)
    {
        var from = Get(q, "source") ?? Get(q, "saddr") ?? "";
        var to = Get(q, "destination") ?? Get(q, "daddr") ?? "";
        return new[] { from }.Concat(q.Where(x => x.Key.Equals("waypoint", Ci)).Select(x => x.Value)).Concat(to.Split("to:"))
            .Where(s => s.Trim().Length > 0).Select(Stop).ToList();
    }

    static List<MapStop> Osm(List<(string Key, string Value)> q) => Get(q, "route") is { } r
        ? r.Split(';').Where(s => s.Length > 0).Select(Stop).ToList()
        : new[] { Get(q, "from") ?? "", Get(q, "to") ?? "" }.Where(s => s.Length > 0).Select(Stop).ToList();

    /// <summary>Bing: "rtp=pos.43.9_7.4_Name~pos…" or "adr.Place name".</summary>
    static List<MapStop> Bing(List<(string Key, string Value)> q) => (Get(q, "rtp") ?? "").Split('~').Select(s =>
    {
        if (s.StartsWith("adr.", Ci)) return new MapStop(null, s[4..]);
        var p = s.StartsWith("pos.", Ci) ? s[4..].Split('_') : [];
        return p.Length >= 2 && Good(N(p[0]), N(p[1])) is { } at ? new MapStop(at) : null;
    }).OfType<MapStop>().ToList();

    /// <summary>GraphHopper "point=", OSRM "loc=", BRouter "lonlats=", HERE "/r/drive/lat,lon/lat,lon", any other
    /// address that holds "lat,lon" pairs.</summary>
    static List<MapStop> Other(Uri u, List<(string Key, string Value)> q)
    {
        var listed = q.Where(x => x.Key is "point" or "loc").Select(x => Pair(x.Value)).OfType<GeoPoint>().Select(p => new MapStop(p)).ToList();
        if (listed.Count >= 2) return listed;
        var all = Un(u.AbsoluteUri);
        if (LonLats().Match(all) is { Success: true } m)
            return m.Groups[1].Value.Split([';', '|']).Select(LonFirst).OfType<GeoPoint>().Select(p => new MapStop(p)).ToList();
        return AnyPair().Matches(all).Select(x => Good(N(x.Groups[1].Value), N(x.Groups[2].Value))).OfType<GeoPoint>().Select(p => new MapStop(p)).ToList();
    }

    // --- files ---

    public static readonly string[] FileExtensions = [".gpx", ".kml", ".kmz", ".geojson", ".json", ".csv"];

    public static MapRoad ReadFile(string path) => ReadFile(File.ReadAllBytes(path), Path.GetExtension(path).ToLowerInvariant());

    public static MapRoad ReadFile(byte[] bytes, string ext)
    {
        List<MapLine> lines;
        try
        {
            if (bytes is [0x50, 0x4B, ..]) // a kmz: the kml zipped
            {
                using var zip = new System.IO.Compression.ZipArchive(new MemoryStream(bytes));
                var doc = zip.Entries.FirstOrDefault(e => e.Name.EndsWith(".kml", Ci)) ?? throw new MapLinkException(L.T("No road was found in this file."));
                using var s = doc.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                (bytes, ext) = (ms.ToArray(), ".kml");
            }
            lines = ext switch
            {
                ".gpx" => Gpx(Xml(bytes)),
                ".kml" or ".kmz" => Kml(Xml(bytes)),
                ".csv" => Csv(Encoding.UTF8.GetString(bytes)),
                _ => GeoJson(bytes),
            };
        }
        catch (Exception e) when (e is System.Xml.XmlException or JsonException or InvalidDataException or InvalidOperationException)
        { throw new MapLinkException(L.T("No road was found in this file.")); }
        lines = lines.Where(l => l.Points.Count >= 2).ToList();
        if (lines.Count == 0) throw new MapLinkException(L.T("No road was found in this file."));
        return new MapRoad(ext.TrimStart('.').ToUpperInvariant(), [], lines);
    }

    static XDocument Xml(byte[] b)
    {
        // no DTD, nothing fetched: the file comes from anywhere
        using var r = System.Xml.XmlReader.Create(new MemoryStream(b), new() { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null });
        return XDocument.Load(r);
    }

    static string NameOf(XElement e) => e.Elements().FirstOrDefault(x => x.Name.LocalName == "name")?.Value.Trim() ?? "";

    static List<MapLine> Gpx(XDocument d)
    {
        static IReadOnlyList<GeoPoint> Pts(IEnumerable<XElement> e) =>
            e.Select(p => Good(N((string?)p.Attribute("lat") ?? ""), N((string?)p.Attribute("lon") ?? ""))).OfType<GeoPoint>().ToList();
        var all = d.Descendants().ToList();
        return all.Where(e => e.Name.LocalName == "trk").Select(e => new MapLine(NameOf(e), Pts(e.Descendants().Where(p => p.Name.LocalName == "trkpt"))))
            .Concat(all.Where(e => e.Name.LocalName == "rte").Select(e => new MapLine(NameOf(e), Pts(e.Elements().Where(p => p.Name.LocalName == "rtept"))))).ToList();
    }

    static List<MapLine> Kml(XDocument d) => d.Descendants().Where(e => e.Name.LocalName == "Placemark").SelectMany(p =>
        p.Descendants().Where(e => e.Name.LocalName == "LineString").Select(l => new MapLine(NameOf(p),
            (l.Elements().FirstOrDefault(x => x.Name.LocalName == "coordinates")?.Value ?? "").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                .Select(LonFirst).OfType<GeoPoint>().ToList()))).ToList();

    static List<MapLine> GeoJson(byte[] b)
    {
        var lines = new List<MapLine>();
        static List<GeoPoint> Pts(JsonElement a) => a.EnumerateArray().Where(p => p.ValueKind == JsonValueKind.Array && p.GetArrayLength() >= 2)
            .Select(p => Good(p[1].GetDouble(), p[0].GetDouble())).OfType<GeoPoint>().ToList();
        void Walk(JsonElement e, string name)
        {
            if (e.ValueKind == JsonValueKind.Array) { foreach (var x in e.EnumerateArray()) Walk(x, name); return; }
            if (e.ValueKind != JsonValueKind.Object) return;
            if (e.TryGetProperty("properties", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String) name = n.GetString()!;
            if (e.TryGetProperty("type", out var t) && t.ValueKind == JsonValueKind.String && e.TryGetProperty("coordinates", out var c) && c.ValueKind == JsonValueKind.Array)
            {
                if (t.GetString() == "LineString") lines.Add(new MapLine(name, Pts(c)));
                else if (t.GetString() == "MultiLineString") foreach (var l in c.EnumerateArray()) lines.Add(new MapLine(name, Pts(l)));
            }
            foreach (var k in new[] { "features", "geometry", "geometries" }) if (e.TryGetProperty(k, out var v)) Walk(v, name);
        }
        using var doc = JsonDocument.Parse(b);
        Walk(doc.RootElement, "");
        return lines;
    }

    /// <summary>A table with lat/latitude and lon/lng/longitude columns (or two plain columns in that order).</summary>
    static List<MapLine> Csv(string text)
    {
        var rows = text.TrimStart('﻿').Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select(r => r.Split([',', ';', '\t'], StringSplitOptions.TrimEntries)).ToList();
        if (rows.Count < 2) return [];
        var head = rows[0].Select(h => h.Trim('"').ToLowerInvariant()).ToList();
        int lat = head.FindIndex(h => h is "lat" or "latitude"), lon = head.FindIndex(h => h is "lon" or "lng" or "long" or "longitude");
        if (lat < 0 || lon < 0)
        {
            if (double.IsNaN(N(rows[0][0]))) throw new MapLinkException(L.T("The table needs a \"lat\" and a \"lon\" column."));
            (lat, lon) = (0, 1);
        }
        return [new MapLine("", rows.Where(r => r.Length > Math.Max(lat, lon)).Select(r => Good(N(r[lat]), N(r[lon]))).OfType<GeoPoint>().ToList())];
    }

    [GeneratedRegex(@"^(www\.)?[a-z0-9-]+(\.[a-z0-9-]+)+/", RegexOptions.IgnoreCase)] private static partial Regex BareLink();
    [GeneratedRegex(@"^(maps\.|www\.)?google\.[a-z]{2,3}(\.[a-z]{2})?$")] private static partial Regex GoogleHost();
    [GeneratedRegex(@"^(-?\d{1,3}(?:\.\d+)?)\s*°?\s*([NSns])?\s*[,\s]\s*(-?\d{1,3}(?:\.\d+)?)\s*°?\s*([EWew])?$")] private static partial Regex PairText();
    [GeneratedRegex(@"^(\d{1,9})([a-z])(.*)$", RegexOptions.Singleline)] private static partial Regex FieldText();
    [GeneratedRegex(@"lonlats=([-\d.,;|]+)")] private static partial Regex LonLats();
    [GeneratedRegex(@"(?<![\d.])(-?\d{1,2}\.\d{3,})\s*,\s*(-?\d{1,3}\.\d{3,})")] private static partial Regex AnyPair();
}
