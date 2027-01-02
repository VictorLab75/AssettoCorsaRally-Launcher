using System.IO.Compression;

namespace AcrLauncher.Content;

/// <summary>Bale: a chicane's bales; Gantry: a part of a start/finish gantry (both only in a variant's own layers).</summary>
public enum SceneryKind : byte { Conifer, Tree, Bush, Building, Fence, Car, Block, Bale, Gantry }

/// <summary>What the ground of the scenery map is at a spot.</summary>
public enum SceneryGround : byte { None, Terrain, Roadside, Gravel, Tarmac, Snow, Water }

/// <summary>Something standing on a stage. X, Y: where (metres; a plant's trunk, else the middle); HalfX, HalfY: half its
/// size along its own axes, turned by Yaw (radians); Height in metres (a gantry's: of its top above the ground); Layers: index in <see cref="StageScenery.LayerSets"/>;
/// OverRoad: a tree whose crown reaches over the road, or a building or big object the road runs through.</summary>
public readonly record struct SceneryObject(SceneryKind Kind, byte Layers, bool OverRoad, float X, float Y, float HalfX, float HalfY, float Height, float Yaw);

/// <summary>
/// The surroundings of a stage's road for the Pacenotes map, as the level has them: trees, buildings, fences and cars, and
/// the ground from above (kind and light per pixel) in tiles of three finenesses. Colours are the map's business. One per
/// level: every variant shares it (<see cref="LayerSets"/> tell a variant's own objects). A few MB on disk.
/// </summary>
public sealed class StageScenery
{
    public const int TilePx = 256;
    /// <summary>Metres per pixel of each fineness: near the road, the whole corridor, overview.</summary>
    public static readonly double[] MPerPx = [0.25, 1, 4];
    const string Magic = "ACRSCN4";

    /// <summary>The data layers an object can belong to together; none: always there.</summary>
    public List<string[]> LayerSets { get; init; } = [];
    public SceneryObject[] Objects { get; init; } = [];
    /// <summary>Per fineness: tile → its packed pixels.</summary>
    public Dictionary<(int X, int Y), byte[]>[] Tiles { get; init; } = [[], [], []];

    internal static byte Pixel(SceneryGround g, double shade) => (byte)((int)g << 5 | (int)Math.Clamp(Math.Round((shade - 0.4) / 1.1 * 31), 0, 31));
    /// <summary>A pixel's ground and light (1 = flat ground).</summary>
    public static (SceneryGround Ground, double Shade) Of(byte pixel) => ((SceneryGround)(pixel >> 5), 0.4 + (pixel & 31) * 1.1 / 31);

    /// <summary>A tile's pixels, row by row (256 × 256), or null when there is none.</summary>
    public byte[]? Pixels(int level, int x, int y)
    {
        if (!Tiles[level].TryGetValue((x, y), out var packed)) return null;
        var px = new byte[TilePx * TilePx];
        using var b = new BrotliStream(new MemoryStream(packed), CompressionMode.Decompress);
        b.ReadExactly(px);
        return px;
    }

    readonly Dictionary<(int, int), byte[]?> _open = [];

    /// <summary>The road surface at a spot (metres), within a metre: gravel, tarmac or snow; None when no road shows there.</summary>
    public SceneryGround RoadAt(double x, double y)
    {
        var m = MPerPx[1];
        int ix = (int)Math.Floor(x / m), iy = (int)Math.Floor(y / m);
        Span<int> votes = stackalloc int[8];
        for (var dy = -1; dy <= 1; dy++)
            for (var dx = -1; dx <= 1; dx++)
            {
                int px = ix + dx, py = iy + dy, tx = px >> 8, ty = py >> 8;
                if (!_open.TryGetValue((tx, ty), out var tile)) _open[(tx, ty)] = tile = Pixels(1, tx, ty);
                if (tile == null) continue;
                var g = Of(tile[(py & 255) * TilePx + (px & 255)]).Ground;
                if (g is SceneryGround.Gravel or SceneryGround.Tarmac or SceneryGround.Snow) votes[(int)g]++;
            }
        var best = SceneryGround.None;
        foreach (var g in new[] { SceneryGround.Gravel, SceneryGround.Tarmac, SceneryGround.Snow })
            if (votes[(int)g] > 0 && (best == SceneryGround.None || votes[(int)g] > votes[(int)best])) best = g;
        return best;
    }

    internal static byte[] Pack(byte[] px)
    {
        var ms = new MemoryStream();
        using (var b = new BrotliStream(ms, new BrotliCompressionOptions { Quality = 6 }, true)) b.Write(px);
        return ms.ToArray();
    }

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var tmp = file + "." + Environment.ProcessId + ".tmp";
        using (var w = new BinaryWriter(File.Create(tmp)))
        {
            w.Write(Magic);
            w.Write(LayerSets.Count);
            foreach (var s in LayerSets) { w.Write(s.Length); foreach (var l in s) w.Write(l); }
            // the objects value by value, to the decimetre: like next to like packs well
            var ms = new MemoryStream();
            using (var o = new BinaryWriter(ms, System.Text.Encoding.UTF8, true))
            {
                foreach (var x in Objects) o.Write((byte)((int)x.Kind | (x.OverRoad ? 128 : 0)));
                foreach (var x in Objects) o.Write(x.Layers);
                foreach (var f in new Func<SceneryObject, double>[] { x => x.X, x => x.Y })
                {
                    var last = 0;
                    foreach (var x in Objects) { var v = (int)Math.Round(f(x) * 10); o.Write(v - last); last = v; }
                }
                foreach (var f in new Func<SceneryObject, double>[] { x => x.HalfX * 20, x => x.HalfY * 20, x => x.Height * 10, x => Turn(x.Yaw) * 65535 })
                    foreach (var x in Objects) o.Write((ushort)Math.Clamp(Math.Round(f(x)), 0, 65535));
            }
            var packed = Pack(ms.ToArray());
            w.Write(Objects.Length); w.Write((int)ms.Length); w.Write(packed.Length); w.Write(packed);
            foreach (var level in Tiles)
            {
                w.Write(level.Count);
                foreach (var ((x, y), px) in level.OrderBy(t => t.Key)) { w.Write(x); w.Write(y); w.Write(px.Length); w.Write(px); }
            }
        }
        File.Move(tmp, file, true);
    }

    static double Turn(double yaw) { var t = yaw / (2 * Math.PI) % 1; return t < 0 ? t + 1 : t; }

    /// <summary>The scenery kept in a file, or null when it can't be used (cut short, another version's).</summary>
    public static StageScenery? Load(string file)
    {
        try
        {
            using var r = new BinaryReader(new MemoryStream(File.ReadAllBytes(file)));
            if (r.ReadString() != Magic) return null;
            var sets = new List<string[]>();
            for (var n = r.ReadInt32(); n > 0; n--)
            {
                var s = new string[r.ReadInt32()];
                for (var i = 0; i < s.Length; i++) s[i] = r.ReadString();
                sets.Add(s);
            }
            var objects = new SceneryObject[r.ReadInt32()];
            var raw = new byte[r.ReadInt32()];
            using (var b = new BrotliStream(new MemoryStream(r.ReadBytes(r.ReadInt32())), CompressionMode.Decompress)) b.ReadExactly(raw);
            using (var o = new BinaryReader(new MemoryStream(raw)))
            {
                var kind = o.ReadBytes(objects.Length);
                var layers = o.ReadBytes(objects.Length);
                int[] Places() { var a = new int[objects.Length]; var last = 0; for (var i = 0; i < a.Length; i++) a[i] = last += o.ReadInt32(); return a; }
                ushort[] Sizes() { var a = new ushort[objects.Length]; for (var i = 0; i < a.Length; i++) a[i] = o.ReadUInt16(); return a; }
                int[] x = Places(), y = Places();
                ushort[] hx = Sizes(), hy = Sizes(), h = Sizes(), yaw = Sizes();
                for (var i = 0; i < objects.Length; i++)
                    objects[i] = new((SceneryKind)(kind[i] & 127), layers[i], kind[i] > 127, x[i] / 10f, y[i] / 10f, hx[i] / 20f, hy[i] / 20f, h[i] / 10f,
                        (float)(yaw[i] / 65535.0 * 2 * Math.PI));
            }
            var tiles = new Dictionary<(int X, int Y), byte[]>[MPerPx.Length];
            for (var l = 0; l < tiles.Length; l++)
            {
                tiles[l] = [];
                for (var n = r.ReadInt32(); n > 0; n--)
                {
                    int tx = r.ReadInt32(), ty = r.ReadInt32(), len = r.ReadInt32();
                    var px = r.ReadBytes(len);
                    if (px.Length != len) return null;
                    tiles[l][(tx, ty)] = px;
                }
            }
            return new StageScenery { LayerSets = sets, Objects = objects, Tiles = tiles };
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or ArgumentException or OverflowException or InvalidOperationException or UnauthorizedAccessException) { return null; }
    }
}
