using System.Buffers.Binary;
using System.IO.Compression;
using AcrLauncher.Core;
using BCnEncoder.Decoder;
using BCnEncoder.Shared;

namespace AcrLauncher.Content;

/// <summary>
/// Which car a livery was painted for, from its picture: the paint of each car is laid out in its own way, and the game
/// ships that layout for its cars (acr\Content\LiveryTemplates\&lt;car&gt;\&lt;car&gt;_Body.png, the body's wireframe).
/// On the right layout the painter's colors change in the gaps between the panels and along their borders; on another
/// car's they cross them anywhere. Tried on 33 liveries (14 of players, 19 of the game's): 26 of the 30 for a car with a template
/// came first, and every answer past <see cref="Gap"/> was right (docs/DEVELOPMENT.md).
/// </summary>
public static class LiveryMatch
{
    const int N = 1024;
    /// <summary>How far ahead of the second car the first has to be: the furthest a wrong one got was 0.015.</summary>
    public const double Gap = 0.02;

    /// <summary>The bins of the distance to the nearest panel border, in 1/1024 of the picture (outside the panels: above 0).</summary>
    static readonly float[] Bins = [-30, -16, -9, -6, -4, -3, -2, -1, 1, 2, 3, 4, 5, 6, 8, 10, 13, 17, 24, 40];
    /// <summary>What a color change there says for the car (log-odds, learned on those liveries): across the border, slanted, along it.</summary>
    static readonly double[] Weights =
    [
        0.10, 0.21, 0.06, 0.13, 0.14, 0.12, -0.12, -0.18, 0.08, -0.38, -0.36, -0.06, -0.61, -0.57, -0.13, -0.67, -0.60, -0.29,
        -0.74, -0.73, -0.30, -0.78, -0.77, 0.15, -0.80, -0.85, 0.38, -0.71, -0.97, 0.52, -0.58, -0.80, 0.60, -0.44, -0.57, 0.53,
        -0.41, -0.44, 0.47, -0.33, -0.37, 0.46, -0.29, -0.27, 0.45, -0.24, -0.17, 0.29, -0.20, -0.07, 0.35, -0.15, -0.02, 0.17,
        -0.10, -0.08, -0.13, 0.00, -0.12, -0.48, -0.21, -0.27, -0.55,
    ];

    /// <summary>A car's layout, per pixel: the bin of its distance to a border and the border's direction.</summary>
    internal sealed record Layout(string Name, byte[] Bin, float[] Cos, float[] Sin, double Usual);
    /// <summary>Where a livery's colors change, in what direction, and how much each place counts (less where there are many: logos).</summary>
    internal sealed record Edges(int[] At, float[] Cos, float[] Sin, float[] Weight, double Sum);

    // --- the liveries of an install ---

    public const string Body = "body_livery_albedo.dds";
    /// <summary>A solid archive is unpacked up to the livery to see it: not when it holds that much.</summary>
    const long MostToUnpack = 400L << 20;

    /// <summary>Looks at the body picture of the plan's liveries whose car the names didn't settle; a clear match is set as a guess.</summary>
    public static void Guess(InstallPlan plan, GameInstall game, IReadOnlyList<string> cars, Dictionary<string, object>? shared = null)
    {
        var open = plan.Items.Where(i => i.Kind == InstallKind.Livery && (i.Car == null || i.CarGuessed)).ToList();
        var files = new Dictionary<string, InstallItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var i in open)
            if (i.Files.FirstOrDefault(f => f.Equals(Body, StringComparison.OrdinalIgnoreCase)) is { } f)
                files[i.SourceDir.Length == 0 ? f : i.SourceDir + "/" + f] = i;
        if (files.Count == 0 || plan.IsArchive && plan.Items.Sum(i => i.SizeBytes) > MostToUnpack) return;
        List<Layout> layouts;
        if (shared != null && shared.TryGetValue("layouts", out var was)) layouts = (List<Layout>)was;
        else
        {
            layouts = Layouts(TemplatesDir(game));
            shared?.Add("layouts", layouts);
        }
        if (layouts.Count < 2) return;
        ModInstaller.Read(plan, files.Keys, (path, data) =>
        {
            if (Match(data, layouts) is not { } template || LiveryCars.OfTemplate(template, cars) is not { } car) return;
            var item = files[path];
            (item.Car, item.CarGuessed) = (car, true);
        });
    }

    public static string TemplatesDir(GameInstall game) => Path.Combine(game.Root, "acr", "Content", "LiveryTemplates");

    /// <summary>The template a body picture (.dds) fits clearly better than the others, or null.</summary>
    internal static string? Match(byte[] dds, IReadOnlyList<Layout> layouts)
    {
        var s = Scores(dds, layouts);
        return s.Count > 1 && s[0].Score - s[1].Score >= Gap ? s[0].Name : null;
    }

    internal static List<(string Name, double Score)> Scores(byte[] dds, IReadOnlyList<Layout> layouts)
    {
        if (Small(dds) is not { } px || EdgesOf(px) is not { Sum: > 0 } e) return [];
        return layouts.Select(l => (l.Name, Score(e, l))).OrderByDescending(x => x.Item2).ToList();
    }

    static double Score(Edges e, Layout l)
    {
        double sum = 0;
        for (int i = 0; i < e.At.Length; i++)
        {
            var at = e.At[i];
            var c = e.Cos[i] * l.Cos[at] + e.Sin[i] * l.Sin[at];
            sum += e.Weight[i] * Weights[l.Bin[at] * 3 + Math.Min((int)(c * c * 3), 2)];
        }
        return sum / e.Sum - l.Usual;
    }

    // --- the templates ---

    internal static List<Layout> Layouts(string dir)
    {
        if (!Directory.Exists(dir)) return [];
        var files = Directory.EnumerateDirectories(dir).Select(d => Path.Combine(d, Path.GetFileName(d) + "_Body.png")).Where(File.Exists).ToList();
        // half the cores, some 60 MB each
        return files.AsParallel().AsOrdered().WithDegreeOfParallelism(Math.Clamp(Environment.ProcessorCount / 2, 1, 6)).Select(f =>
        {
            try { return LayoutOf(Path.GetFileName(Path.GetDirectoryName(f)!), f); }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException) { return null; }
        }).OfType<Layout>().ToList();
    }

    static Layout LayoutOf(string name, string png)
    {
        const int M = 2 * N;
        var line = PngGray(png, M);
        // the panels are what the wireframe closes off from the picture's border
        var outside = new bool[M * M];
        var todo = new Stack<int>();
        void Visit(int i) { if (!outside[i] && line[i] < 10) { outside[i] = true; todo.Push(i); } }
        for (int i = 0; i < M; i++) { Visit(i); Visit((M - 1) * M + i); Visit(i * M); Visit(i * M + M - 1); }
        while (todo.TryPop(out var i))
        {
            var x = i % M;
            if (x > 0) Visit(i - 1);
            if (x < M - 1) Visit(i + 1);
            if (i >= M) Visit(i - M);
            if (i < M * (M - 1)) Visit(i + M);
        }
        var gap = new bool[N * N];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                var a = (2 * y * M) + 2 * x;
                gap[y * N + x] = (outside[a] ? 1 : 0) + (outside[a + 1] ? 1 : 0) + (outside[a + M] ? 1 : 0) + (outside[a + M + 1] ? 1 : 0) >= 2;
            }
        float[] to = Distance(gap, true), from = Distance(gap, false);
        for (int i = 0; i < to.Length; i++) to[i] = gap[i] ? to[i] : -from[i];
        var (gx, gy) = Slope(Blur(to, 1f));
        var bin = new byte[N * N];
        var area = new double[Bins.Length + 1];
        for (int i = 0; i < to.Length; i++)
        {
            byte b = 0;
            while (b < Bins.Length && to[i] >= Bins[b]) b++;
            bin[i] = b;
            area[b]++;
            Unit(ref gx[i], ref gy[i]);
        }
        double usual = 0;
        for (int b = 0; b < area.Length; b++) usual += area[b] / (N * N) * (Weights[b * 3] + Weights[b * 3 + 1] + Weights[b * 3 + 2]) / 3;
        return new Layout(name, bin, gx, gy, usual);
    }

    static void Unit(ref float x, ref float y)
    {
        var l = MathF.Sqrt(x * x + y * y);
        if (l > 0) { x /= l; y /= l; } else (x, y) = (1, 0);
    }

    /// <summary>The distance of each pixel of a kind to the nearest one of the other kind (exact: Felzenszwalb's two passes).</summary>
    static float[] Distance(bool[] map, bool kind)
    {
        const float Far = 1e12f;
        var d = new float[N * N];
        for (int i = 0; i < d.Length; i++) d[i] = map[i] == kind ? Far : 0;
        var f = new float[N]; var v = new int[N]; var z = new float[N + 1];
        void Line(int start, int step)
        {
            for (int q = 0; q < N; q++) f[q] = d[start + q * step];
            int k = 0;
            v[0] = 0; z[0] = float.NegativeInfinity; z[1] = float.PositiveInfinity;
            for (int q = 1; q < N; q++)
            {
                double s;
                while (true)
                {
                    int p = v[k];
                    s = ((double)f[q] + (double)q * q - f[p] - (double)p * p) / (2.0 * (q - p));
                    if (s > z[k] || k == 0) break;
                    k--;
                }
                if (s <= z[k]) { v[k] = q; z[k + 1] = float.PositiveInfinity; continue; } // k is 0 here
                v[++k] = q; z[k] = (float)s; z[k + 1] = float.PositiveInfinity;
            }
            k = 0;
            for (int q = 0; q < N; q++)
            {
                while (z[k + 1] < q) k++;
                var t = q - v[k];
                d[start + q * step] = (float)Math.Min(Far, (double)t * t + f[v[k]]);
            }
        }
        for (int x = 0; x < N; x++) Line(x, N);
        for (int y = 0; y < N; y++) Line(y * N, 1);
        for (int i = 0; i < d.Length; i++) d[i] = MathF.Sqrt(Math.Min(d[i], 4f * N * N));
        return d;
    }

    // --- the livery ---

    static Edges? EdgesOf(float[][] planes)
    {
        var best = new float[N * N]; var bx = new float[N * N]; var by = new float[N * N];
        foreach (var p in planes)
        {
            var (gx, gy) = Slope(Blur(p, 0.7f));
            for (int i = 0; i < best.Length; i++)
            {
                var m = gx[i] * gx[i] + gy[i] * gy[i];
                if (m > best[i]) (best[i], bx[i], by[i]) = (m, gx[i], gy[i]);
            }
        }
        var at = new List<int>();
        var sums = new int[(N + 1) * (N + 1)]; // of the changes above and left
        for (int y = 0; y < N; y++)
            for (int x = 0, row = 0; x < N; x++)
            {
                if (best[y * N + x] > 0.08f * 0.08f) { at.Add(y * N + x); row++; }
                sums[(y + 1) * (N + 1) + x + 1] = sums[y * (N + 1) + x + 1] + row;
            }
        if (at.Count == 0) return null;
        var (c, s, w) = (new float[at.Count], new float[at.Count], new float[at.Count]);
        double sum = 0;
        for (int i = 0; i < at.Count; i++)
        {
            int y = at[i] / N, x = at[i] % N;
            (c[i], s[i]) = (bx[at[i]], by[at[i]]);
            Unit(ref c[i], ref s[i]);
            int y0 = Math.Max(0, y - 12), y1 = Math.Min(N, y + 13), x0 = Math.Max(0, x - 12), x1 = Math.Min(N, x + 13);
            var near = sums[y1 * (N + 1) + x1] - sums[y0 * (N + 1) + x1] - sums[y1 * (N + 1) + x0] + sums[y0 * (N + 1) + x0];
            sum += w[i] = 1f / (0.04f + (float)near / ((y1 - y0) * (x1 - x0)));
        }
        return new Edges([.. at], c, s, w, sum);
    }

    static (float[] X, float[] Y) Slope(float[] a)
    {
        float[] gx = new float[a.Length], gy = new float[a.Length];
        for (int y = 0; y < N; y++)
            for (int x = 0; x < N; x++)
            {
                int i = y * N + x;
                if (x > 0 && x < N - 1) gx[i] = a[i + 1] - a[i - 1];
                if (y > 0 && y < N - 1) gy[i] = a[i + N] - a[i - N];
            }
        return (gx, gy);
    }

    static float[] Blur(float[] a, float sigma)
    {
        int r = (int)(4 * sigma + 0.5f);
        var k = new float[2 * r + 1];
        float all = 0;
        for (int i = -r; i <= r; i++) all += k[i + r] = MathF.Exp(-i * i / (2 * sigma * sigma));
        for (int i = 0; i < k.Length; i++) k[i] /= all;
        float[] Pass(float[] from, int step, int across)
        {
            var o = new float[from.Length];
            for (int l = 0; l < N; l++)
                for (int q = 0; q < N; q++)
                {
                    float sum = 0;
                    for (int i = -r; i <= r; i++) sum += k[i + r] * from[l * across + Math.Clamp(q + i, 0, N - 1) * step];
                    o[l * across + q * step] = sum;
                }
            return o;
        }
        return Pass(Pass(a, 1, N), N, 1);
    }

    // --- the files ---

    /// <summary>A .dds as 1024 x 1024 red, green, blue (times alpha) and alpha, 0 to 1; null when it isn't a square of at least that in a format known here.</summary>
    static float[][]? Small(byte[] f)
    {
        if (f.Length < 148 || BinaryPrimitives.ReadUInt32LittleEndian(f) != 0x20534444) return null;
        int I(int at) => BinaryPrimitives.ReadInt32LittleEndian(f.AsSpan(at));
        int h = I(12), w = I(16), mips = Math.Max(1, I(28)), at = 128;
        if (w != h || w < N || w > 16384 || w % N != 0) return null;
        CompressionFormat? bc = null;
        var bgra = false;
        if ((I(80) & 4) != 0)
        {
            var code = System.Text.Encoding.ASCII.GetString(f, 84, 4);
            var dxgi = 0;
            if (code == "DX10") { dxgi = I(128); at = 148; }
            switch (code, dxgi)
            {
                case ("DXT1", _) or (_, 71 or 72): bc = CompressionFormat.Bc1WithAlpha; break;
                case ("DXT3", _) or (_, 74 or 75): bc = CompressionFormat.Bc2; break;
                case ("DXT5", _) or (_, 77 or 78): bc = CompressionFormat.Bc3; break;
                case (_, 98 or 99): bc = CompressionFormat.Bc7; break;
                case (_, 28 or 29): break;
                case (_, 87 or 91): bgra = true; break;
                default: return null;
            }
        }
        else if (I(88) == 32) bgra = I(92) == 0xFF0000;
        else return null;
        long Size(int s) => bc == null ? 4L * s * s : (long)(s / 4) * (s / 4) * (bc == CompressionFormat.Bc1WithAlpha ? 8 : 16);
        // the small copy the file may hold is as good, and much faster to read
        for (; w > N && mips > 1 && at + Size(w) + Size(w / 2) <= f.Length; mips--) { at += (int)Size(w); w /= 2; }
        if (at + Size(w) > f.Length) return null;

        int k = w / N, stride = (int)(Size(w) / (w / 4)); // the bytes of 4 rows
        var o = new[] { new float[N * N], new float[N * N], new float[N * N], new float[N * N] };
        Parallel.For(0, N / 4, new ParallelOptions { MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8) }, strip =>
        {
            var rows = 4 * k;
            var data = f.AsSpan(at + strip * k * stride, k * stride);
            byte[] px;
            if (bc is { } format)
                px = System.Runtime.InteropServices.MemoryMarshal.AsBytes(
                    new BcDecoder { Options = { IsParallel = false } }.DecodeRaw(data.ToArray(), w, rows, format).AsSpan()).ToArray();
            else px = data.ToArray();
            int r = bgra ? 2 : 0, b = 2 - r;
            var part = 1f / (255f * k * k);
            for (int y = 0; y < rows; y++)
                for (int x = 0; x < w; x++)
                {
                    int s = (y * w + x) * 4, d = (strip * 4 + y / k) * N + x / k;
                    float a = px[s + 3] / 255f, m = a * part;
                    o[0][d] += px[s + r] * m; o[1][d] += px[s + 1] * m; o[2][d] += px[s + b] * m; o[3][d] += px[s + 3] * part;
                }
        });
        return o;
    }

    /// <summary>A .png's brightness at <paramref name="size"/> x size, read row by row (8 or 16 bits a channel, not interlaced: the game's templates have 16).</summary>
    static byte[] PngGray(string path, int size)
    {
        using var f = File.OpenRead(path);
        var head = new byte[33];
        f.ReadExactly(head);
        int I(int at) => BinaryPrimitives.ReadInt32BigEndian(head.AsSpan(at));
        if (I(0) != unchecked((int)0x89504E47) || head[24] is not (8 or 16) || head[28] != 0) throw new NotSupportedException("this kind of .png");
        int w = I(16), h = I(20), n = head[25] switch { 0 => 1, 2 => 3, 4 => 2, 6 => 4, _ => throw new NotSupportedException("this kind of .png") };
        if (w != h || w < size || w > 16384 || w % size != 0) throw new NotSupportedException("this size of .png");
        using var zip = new ZLibStream(new Idat(f), CompressionMode.Decompress);
        // of 16 bits the first 8 are enough
        int wide = head[24] / 8, step = n * wide, k = w / size, stride = w * step;
        var (row, last) = (new byte[stride], new byte[stride]);
        var sums = new int[size];
        var o = new byte[size * size];
        for (int y = 0; y < h; y++)
        {
            var filter = zip.ReadByte();
            zip.ReadExactly(row);
            switch (filter)
            {
                case 0: break;
                case 1: for (int i = step; i < stride; i++) row[i] += row[i - step]; break;
                case 2: for (int i = 0; i < stride; i++) row[i] += last[i]; break;
                case 3: for (int i = 0; i < stride; i++) row[i] += (byte)(((i < step ? 0 : row[i - step]) + last[i]) / 2); break;
                case 4:
                    for (int i = 0; i < stride; i++)
                    {
                        int a = i < step ? 0 : row[i - step], b = last[i], c = i < step ? 0 : last[i - step], p = a + b - c;
                        int pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
                        row[i] += (byte)(pa <= pb && pa <= pc ? a : pb <= pc ? b : c);
                    }
                    break;
                default: throw new InvalidDataException("damaged .png");
            }
            for (int x = 0; x < w; x++) sums[x / k] += n < 3 ? row[x * step] : (row[x * step] * 299 + row[x * step + wide] * 587 + row[x * step + 2 * wide] * 114) / 1000;
            if (y % k == k - 1)
            {
                for (int x = 0; x < size; x++) o[y / k * size + x] = (byte)(sums[x] / (k * k));
                Array.Clear(sums);
            }
            (row, last) = (last, row);
        }
        return o;
    }

    /// <summary>The packed pixels of a .png: its IDAT chunks, one after the other.</summary>
    sealed class Idat(Stream file) : Stream
    {
        int _left;
        bool _started, _end;
        public override int Read(byte[] buffer, int offset, int count)
        {
            var head = new byte[8];
            while (_left == 0 && !_end)
            {
                if (_started) file.Seek(4, SeekOrigin.Current); // the last chunk's checksum
                file.ReadExactly(head);
                var size = BinaryPrimitives.ReadInt32BigEndian(head);
                if (size < 0) throw new InvalidDataException("damaged .png");
                if (head.AsSpan(4).SequenceEqual("IDAT"u8)) { _left = size; _started = true; }
                else if (_started || head.AsSpan(4).SequenceEqual("IEND"u8)) _end = true;
                else file.Seek(size + 4L, SeekOrigin.Current);
            }
            if (_end) return 0;
            var n = file.Read(buffer, offset, Math.Min(count, _left));
            if (n == 0) throw new EndOfStreamException();
            _left -= n;
            return n;
        }
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
