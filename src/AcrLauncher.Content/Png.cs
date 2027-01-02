using System.Buffers.Binary;
using System.IO.Compression;

namespace AcrLauncher.Content;

/// <summary>Minimal RGBA8 PNG writer (no external imaging library).</summary>
public static class Png
{
    /// <remarks>Straight to the file: no copy of the pixels on the way (a stage backdrop has 66 MB of them).</remarks>
    public static void Write(string path, ReadOnlySpan<byte> rgba, int width, int height)
    {
        if (rgba.Length < width * height * 4) throw new ArgumentException("pixel buffer too small");
        using var w = new Writer(path, width, height);
        w.Rows(rgba[..(width * height * 4)]);
        w.Done();
    }

    /// <summary>The pixels of <c>rows</c> rows from row <c>y</c> on.</summary>
    public delegate ReadOnlySpan<byte> Strip(int y, int rows);

    /// <summary>The same for pixels made <paramref name="step"/> rows at a time: the whole picture is never in memory.</summary>
    public static void Write(string path, int width, int height, int step, Strip strip)
    {
        using var w = new Writer(path, width, height);
        for (var y = 0; y < height; y += step)
        {
            var rows = Math.Min(step, height - y);
            w.Rows(strip(y, rows)[..(rows * width * 4)]);
        }
        w.Done();
    }

    /// <summary>One PNG being written; the file takes its name once it is whole (<see cref="Done"/>).</summary>
    sealed class Writer : IDisposable
    {
        readonly string _path, _tmp;
        readonly int _stride;
        readonly FileStream _file;
        readonly MemoryStream _packed = new();
        readonly ZLibStream _zip;
        bool _done;

        public Writer(string path, int width, int height)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            (_path, _tmp, _stride) = (path, path + ".tmp", width * 4);
            _file = File.Create(_tmp);
            _zip = new ZLibStream(_packed, CompressionLevel.Fastest, leaveOpen: true);
            _file.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);
            var ihdr = new byte[13];
            BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
            BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
            ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
            Chunk(_file, "IHDR", ihdr);
        }

        public void Rows(ReadOnlySpan<byte> rgba)
        {
            for (var at = 0; at < rgba.Length; at += _stride)
            {
                _zip.WriteByte(0); // filter: none
                _zip.Write(rgba.Slice(at, _stride));
                if (_packed.Length >= 1 << 20) Flush();
            }
        }

        void Flush()
        {
            if (_packed.Length == 0) return;
            Chunk(_file, "IDAT", _packed.GetBuffer().AsSpan(0, (int)_packed.Length));
            _packed.SetLength(0);
        }

        public void Done()
        {
            _zip.Dispose();
            Flush();
            Chunk(_file, "IEND", []);
            _file.Dispose();
            File.Move(_tmp, _path, overwrite: true);
            _done = true;
        }

        public void Dispose()
        {
            if (_done) return;
            _zip.Dispose();
            _file.Dispose();
            try { File.Delete(_tmp); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    static void Chunk(Stream s, string type, ReadOnlySpan<byte> data)
    {
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b4, data.Length);
        s.Write(b4);
        Span<byte> name = stackalloc byte[4];
        System.Text.Encoding.ASCII.GetBytes(type, name);
        s.Write(name);
        s.Write(data);
        BinaryPrimitives.WriteUInt32BigEndian(b4, ~Crc32(data, Crc32(name, 0xFFFFFFFFu)));
        s.Write(b4);
    }

    static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc32(ReadOnlySpan<byte> d, uint c)
    {
        foreach (var b in d) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c;
    }

    /// <summary>Reads an 8-bit RGBA or RGB PNG (not interlaced) as RGBA8: what Car Studio and our own writer make.</summary>
    public static (byte[] Rgba, int Width, int Height) Read(string path)
    {
        var b = File.ReadAllBytes(path);
        if (b.Length < 33 || b[0] != 0x89 || b[1] != (byte)'P') throw new InvalidDataException("not a PNG: " + path);
        int w = 0, h = 0, type = 0;
        using var idat = new MemoryStream();
        for (var p = 8; p + 8 <= b.Length;)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(p));
            var t = System.Text.Encoding.ASCII.GetString(b, p + 4, 4);
            var d = b.AsSpan(p + 8, len);
            if (t == "IHDR")
            {
                w = BinaryPrimitives.ReadInt32BigEndian(d);
                h = BinaryPrimitives.ReadInt32BigEndian(d[4..]);
                type = d[9];
                if (d[8] != 8 || type is not (2 or 6) || d[12] != 0)
                    throw new InvalidDataException("unsupported PNG (8-bit RGB/RGBA, not interlaced): " + path);
            }
            else if (t == "IDAT") idat.Write(d);
            else if (t == "IEND") break;
            p += 12 + len;
        }
        var bpp = type == 6 ? 4 : 3;
        var stride = w * bpp;
        var raw = new byte[(stride + 1) * h];
        idat.Position = 0;
        using (var z = new ZLibStream(idat, CompressionMode.Decompress)) z.ReadExactly(raw);
        var px = new byte[stride * h];
        var zero = new byte[stride];
        for (var y = 0; y < h; y++)
        {
            var f = raw[y * (stride + 1)];
            var src = raw.AsSpan(y * (stride + 1) + 1, stride);
            var row = px.AsSpan(y * stride, stride);
            ReadOnlySpan<byte> up = y > 0 ? px.AsSpan((y - 1) * stride, stride) : zero;
            for (var x = 0; x < stride; x++)
            {
                int a = x >= bpp ? row[x - bpp] : 0, c = up[x], ul = x >= bpp ? up[x - bpp] : 0;
                row[x] = (byte)(src[x] + f switch
                {
                    0 => 0, 1 => a, 2 => c, 3 => (a + c) >> 1,
                    4 => Paeth(a, c, ul),
                    _ => throw new InvalidDataException("bad PNG filter"),
                });
            }
        }
        if (bpp == 4) return (px, w, h);
        var rgba = new byte[w * h * 4];
        for (int i = 0, j = 0; i < px.Length; i += 3, j += 4) { rgba[j] = px[i]; rgba[j + 1] = px[i + 1]; rgba[j + 2] = px[i + 2]; rgba[j + 3] = 255; }
        return (rgba, w, h);
    }

    static int Paeth(int a, int b, int c)
    {
        int p = a + b - c, pa = Math.Abs(p - a), pb = Math.Abs(p - b), pc = Math.Abs(p - c);
        return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
    }

    /// <summary>BGRA8 (UE's PF_B8G8R8A8) to RGBA8, in place.</summary>
    public static byte[] BgraToRgba(byte[] px)
    {
        for (var i = 0; i + 3 < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return px;
    }
}
