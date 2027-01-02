using System.Buffers.Binary;
using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace AcrLauncher.Core;

/// <summary>A stretch of road as the map data describes it.</summary>
public sealed record RoadEdge(double Km, string Surface, string Name, string Class = "");

/// <summary>Where a point lies: village or town, region, country.</summary>
public sealed record PlaceInfo(string Place, string Region, string Country);

/// <summary>
/// The free map services behind the road data: the road between points and its surface (Valhalla, FOSSGIS's server, map
/// data © OpenStreetMap contributors), place names (Nominatim) and heights (the Terrain Tiles on AWS Open Data). They
/// are asked only when the user reads a road, one request a second at most where the server asks for it, and get the
/// points of the road and nothing else. A server can be replaced in map-services.txt, next to the launcher's settings.
/// </summary>
public sealed class MapServices
{
    public const string Credit = "Map data © OpenStreetMap contributors (openstreetmap.org/copyright). Heights: Terrain Tiles on AWS Open Data.";

    readonly HttpClient _http;
    readonly string _routing, _places, _heights;
    readonly SemaphoreSlim _turn = new(1);
    readonly TimeSpan _gap;
    DateTime _last = DateTime.MinValue;

    /// <param name="config">lines "routing = https://…", "places = …", "heights = …" replacing the servers.</param>
    /// <param name="gap">time between two requests to the OpenStreetMap servers (their rule: one a second).</param>
    public MapServices(IEnumerable<string>? config = null, HttpMessageHandler? handler = null, TimeSpan? gap = null)
    {
        _gap = gap ?? TimeSpan.FromSeconds(1.1);
        _http = new HttpClient(handler ?? new HttpClientHandler { AllowAutoRedirect = false, AutomaticDecompression = DecompressionMethods.All }) { Timeout = TimeSpan.FromSeconds(40) };
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("AcrLauncher");
        var own = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var l in (config ?? []).Where(l => !l.TrimStart().StartsWith('#') && l.Contains('=')))
            own[l[..l.IndexOf('=')].Trim()] = l[(l.IndexOf('=') + 1)..].Trim();
        string At(string key, string def) => (own.GetValueOrDefault(key) is { } v && v.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? v : def).TrimEnd('/');
        _routing = At("routing", "https://valhalla1.openstreetmap.de");
        _places = At("places", "https://nominatim.openstreetmap.org");
        _heights = At("heights", "https://s3.amazonaws.com/elevation-tiles-prod/terrarium");
    }

    /// <summary>One request a second, one at a time: the rule of the two OpenStreetMap servers.</summary>
    async Task<string> Polite(Func<HttpRequestMessage> make, CancellationToken ct)
    {
        await _turn.WaitAsync(ct);
        try
        {
            var wait = _last + _gap - DateTime.UtcNow;
            if (wait > TimeSpan.Zero) await Task.Delay(wait, ct);
            using var r = await _http.SendAsync(make(), ct);
            var text = await r.Content.ReadAsStringAsync(ct);
            if (!r.IsSuccessStatusCode) throw new HttpRequestException(L.F("the map server answered {0}", (int)r.StatusCode), null, r.StatusCode);
            return text;
        }
        finally { _last = DateTime.UtcNow; _turn.Release(); }
    }

    // --- links that lead to others ---

    /// <summary>Follows a short link to the address it stands for (no page is loaded: only where it points).</summary>
    public async Task<string> FollowAsync(string link, CancellationToken ct)
    {
        var at = new Uri(link);
        for (var i = 0; i < 6 && MapLinks.IsShort(at.AbsoluteUri); i++)
        {
            using var r = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Get, at), HttpCompletionOption.ResponseHeadersRead, ct);
            if (r.Headers.Location is not { } next) break;
            var to = new Uri(at, next);
            if (to.Scheme is not ("https" or "http")) break;
            at = to;
        }
        if (!MapLinks.IsShort(at.AbsoluteUri)) return at.AbsoluteUri;
        throw new MapLinkException(L.T("This short link leads nowhere. Open it in your browser and copy the long address from there."));
    }

    /// <summary>A shared Google My Maps map, as its KML file.</summary>
    public async Task<byte[]> MyMapsAsync(string kml, CancellationToken ct)
    {
        var at = new Uri(kml);
        for (var i = 0; i < 4; i++)
        {
            using var r = await _http.SendAsync(new HttpRequestMessage(HttpMethod.Get, at), ct);
            if (r.Headers.Location is { } next) { at = new Uri(at, next); continue; }
            if (r.IsSuccessStatusCode && r.Content.Headers.ContentType?.MediaType != "text/html") return await r.Content.ReadAsByteArrayAsync(ct);
            break;
        }
        throw new MapLinkException(L.T("This My Maps map can't be read: its owner must share it with anyone who has the link."));
    }

    // --- the road ---

    static string Num(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);
    static JsonNode J(string s) => JsonValue.Create(s);
    static JsonNode J(double v) => JsonValue.Create(v);

    HttpRequestMessage Post(string path, JsonObject body) => new(HttpMethod.Post, $"{_routing}/{path}")
        { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };

    /// <summary>The road through the points, as cars drive it; on foot when no road a car may use joins them (closed
    /// forest roads). ByCar tells which.</summary>
    public async Task<(List<GeoPoint> Line, bool ByCar)> RouteAsync(IReadOnlyList<GeoPoint> stops, CancellationToken ct)
    {
        foreach (var costing in new[] { "auto", "pedestrian" })
        {
            var at = new JsonArray();
            for (var i = 0; i < stops.Count; i++)
                at.Add((JsonNode)new JsonObject { ["lat"] = J(stops[i].Lat), ["lon"] = J(stops[i].Lon), ["type"] = J(i == 0 || i == stops.Count - 1 ? "break" : "via") });
            var body = new JsonObject { ["locations"] = at, ["costing"] = J(costing), ["directions_type"] = J("none") };
            if (costing == "auto") body["costing_options"] = new JsonObject { ["auto"] = new JsonObject { ["use_tracks"] = J(1) } };
            string text;
            try { text = await Polite(() => Post("route", body), ct); }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.BadRequest) { continue; }
            using var d = JsonDocument.Parse(text);
            var line = new List<GeoPoint>();
            foreach (var leg in d.RootElement.GetProperty("trip").GetProperty("legs").EnumerateArray())
                foreach (var p in Decode(leg.GetProperty("shape").GetString()!))
                    if (line.Count == 0 || line[^1] != p) line.Add(p);
            if (line.Count >= 2) return (line, costing == "auto");
        }
        throw new MapLinkException(L.T("No road was found between these points. Check that the start and the finish lie on a road."));
    }

    /// <summary>Surface and name of the road under a line, stretch by stretch; empty when the server can't tell.</summary>
    public async Task<List<RoadEdge>> EdgesAsync(IReadOnlyList<GeoPoint> line, bool byCar, CancellationToken ct)
    {
        foreach (var match in new[] { "edge_walk", "map_snap" })
        {
            var body = new JsonObject
            {
                ["encoded_polyline"] = J(Encode(line)), ["costing"] = J(byCar ? "auto" : "pedestrian"), ["shape_match"] = J(match),
                ["filters"] = new JsonObject { ["attributes"] = new JsonArray(J("edge.surface"), J("edge.length"), J("edge.names"), J("edge.road_class")), ["action"] = J("include") },
            };
            try
            {
                using var d = JsonDocument.Parse(await Polite(() => Post("trace_attributes", body), ct));
                return d.RootElement.GetProperty("edges").EnumerateArray().Select(e => new RoadEdge(
                    e.TryGetProperty("length", out var l) ? l.GetDouble() : 0,
                    e.TryGetProperty("surface", out var s) ? s.GetString() ?? "" : "",
                    e.TryGetProperty("names", out var n) && n.GetArrayLength() > 0 ? n[0].GetString() ?? "" : "",
                    e.TryGetProperty("road_class", out var c) ? c.GetString() ?? "" : "")).ToList();
            }
            catch (HttpRequestException e) when (e.StatusCode == HttpStatusCode.BadRequest) { }
        }
        return [];
    }

    /// <summary>The game's surface for one of the map's ("paved_smooth" → Tarmac, "gravel" → Gravel).</summary>
    public static string GameSurface(string s) => s switch
    {
        "paved_smooth" or "paved" or "paved_rough" => "Tarmac",
        "compacted" or "dirt" or "gravel" or "path" => "Gravel",
        _ => "",
    };

    // --- places ---

    public async Task<GeoPoint?> FindAsync(string name, CancellationToken ct)
    {
        var url = $"{_places}/search?format=jsonv2&limit=1&q={Uri.EscapeDataString(name)}";
        using var d = JsonDocument.Parse(await Polite(() => new HttpRequestMessage(HttpMethod.Get, url), ct));
        if (d.RootElement.GetArrayLength() == 0) return null;
        double At(string k) => double.Parse(d.RootElement[0].GetProperty(k).GetString()!, CultureInfo.InvariantCulture);
        return new GeoPoint(At("lat"), At("lon"));
    }

    /// <summary>In English: these names go in the game's menu texts.</summary>
    public async Task<PlaceInfo?> PlaceAsync(GeoPoint p, CancellationToken ct)
    {
        var url = $"{_places}/reverse?format=jsonv2&zoom=14&accept-language=en&lat={Num(p.Lat)}&lon={Num(p.Lon)}";
        using var d = JsonDocument.Parse(await Polite(() => new HttpRequestMessage(HttpMethod.Get, url), ct));
        if (!d.RootElement.TryGetProperty("address", out var a)) return null;
        string First(params string[] keys) => keys.Select(k => a.TryGetProperty(k, out var v) ? v.GetString() : null).FirstOrDefault(v => !string.IsNullOrEmpty(v)) ?? "";
        return new PlaceInfo(First("hamlet", "village", "town", "suburb", "city", "municipality"), First("state", "region", "county"), First("country"));
    }

    // --- heights ---

    const int Zoom = 13; // about 10-14 m a pixel in Europe, finer than what the heights were measured at

    readonly Dictionary<(int, int), float[]> _tiles = [];

    /// <summary>The ground's height at each point, in metres (bilinear between the tiles' pixels); null without heights.</summary>
    public async Task<double[]?> HeightsAsync(IReadOnlyList<GeoPoint> points, CancellationToken ct)
    {
        var n = 1 << Zoom;
        var px = points.Select(p =>
        {
            var r = p.Lat * Math.PI / 180;
            return (X: (p.Lon + 180) / 360 * n * 256 - 0.5, Y: (1 - Math.Log(Math.Tan(r) + 1 / Math.Cos(r)) / Math.PI) / 2 * n * 256 - 0.5);
        }).ToList();
        static (int, int) Tile(int x, int y) => (x >> 8, y >> 8);
        var need = px.SelectMany(p => new[] { (0, 0), (1, 0), (0, 1), (1, 1) }.Select(o => Tile((int)Math.Floor(p.X) + o.Item1, (int)Math.Floor(p.Y) + o.Item2)))
            .Distinct().Where(t => !_tiles.ContainsKey(t)).ToList();
        if (need.Count > 400) return null;
        using var few = new SemaphoreSlim(4);
        var got = await Task.WhenAll(need.Select(async t =>
        {
            await few.WaitAsync(ct);
            try
            {
                using var r = await _http.GetAsync($"{_heights}/{Zoom}/{t.Item1}/{t.Item2}.png", ct);
                return (t, Heights: r.IsSuccessStatusCode ? Terrarium(await r.Content.ReadAsByteArrayAsync(ct)) : null);
            }
            finally { few.Release(); }
        }));
        foreach (var (t, h) in got) if (h != null) _tiles[t] = h;
        double? At(int x, int y) => _tiles.TryGetValue(Tile(x, y), out var h) ? h[(y & 255) * 256 + (x & 255)] : null;
        var z = new double[points.Count];
        for (var i = 0; i < z.Length; i++)
        {
            int x = (int)Math.Floor(px[i].X), y = (int)Math.Floor(px[i].Y);
            double u = px[i].X - x, v = px[i].Y - y;
            if (At(x, y) is not { } a || At(x + 1, y) is not { } b || At(x, y + 1) is not { } c || At(x + 1, y + 1) is not { } d) return null;
            z[i] = (a * (1 - u) + b * u) * (1 - v) + (c * (1 - u) + d * u) * v;
        }
        return z;
    }

    /// <summary>A height tile (256 x 256 PNG): metres = red x 256 + green + blue / 256 - 32768.</summary>
    internal static float[] Terrarium(byte[] png)
    {
        static InvalidDataException Bad() => new("height tile");
        int at = 8, channels = 0;
        const int size = 256;
        using var idat = new MemoryStream();
        while (at + 12 <= png.Length)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
            if (len < 0 || at + 12 + len > png.Length) throw Bad();
            var type = Encoding.ASCII.GetString(png, at + 4, 4);
            var body = png.AsSpan(at + 8, len);
            if (type == "IHDR")
            {
                channels = body[9] switch { 2 => 3, 6 => 4, _ => 0 };
                if (BinaryPrimitives.ReadInt32BigEndian(body) != size || BinaryPrimitives.ReadInt32BigEndian(body[4..]) != size || body[8] != 8 || channels == 0 || body[12] != 0) throw Bad();
            }
            else if (type == "IDAT") idat.Write(body);
            else if (type == "IEND") break;
            at += 12 + len;
        }
        if (channels == 0) throw Bad();
        idat.Position = 0;
        using var z = new ZLibStream(idat, CompressionMode.Decompress);
        var row = size * channels;
        byte[] last = new byte[row], line = new byte[row];
        var result = new float[size * size];
        for (var y = 0; y < size; y++)
        {
            var filter = z.ReadByte();
            z.ReadExactly(line);
            for (var i = 0; i < row; i++)
            {
                int a = i >= channels ? line[i - channels] : 0, b = last[i], c = i >= channels ? last[i - channels] : 0;
                int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                line[i] += (byte)(filter switch { 0 => 0, 1 => a, 2 => b, 3 => (a + b) / 2, 4 => pa <= pb && pa <= pc ? a : pb <= pc ? b : c, _ => throw Bad() });
            }
            for (var x = 0; x < size; x++) result[y * size + x] = line[x * channels] * 256f + line[x * channels + 1] + line[x * channels + 2] / 256f - 32768f;
            (last, line) = (line, last);
        }
        return result;
    }

    // --- encoded polylines, six decimals ---

    internal static List<GeoPoint> Decode(string s)
    {
        var list = new List<GeoPoint>();
        var i = 0;
        long lat = 0, lon = 0;
        long Next()
        {
            long v = 0;
            int shift = 0, b;
            do { b = s[i++] - 63; v |= (long)(b & 31) << shift; shift += 5; } while (b >= 32);
            return (v & 1) != 0 ? ~(v >> 1) : v >> 1;
        }
        while (i < s.Length) { lat += Next(); lon += Next(); list.Add(new GeoPoint(lat / 1e6, lon / 1e6)); }
        return list;
    }

    internal static string Encode(IReadOnlyList<GeoPoint> line)
    {
        var sb = new StringBuilder();
        long la = 0, lo = 0;
        void Put(long v)
        {
            v = v < 0 ? ~(v << 1) : v << 1;
            while (v >= 32) { sb.Append((char)((v & 31 | 32) + 63)); v >>= 5; }
            sb.Append((char)(v + 63));
        }
        foreach (var p in line)
        {
            long a = (long)Math.Round(p.Lat * 1e6), b = (long)Math.Round(p.Lon * 1e6);
            Put(a - la); Put(b - lo);
            (la, lo) = (a, b);
        }
        return sb.ToString();
    }
}
