using System.Buffers.Binary;
using System.IO.Compression;

namespace AcrLauncher.CarStudio;

/// <summary>Minimal RGBA8 PNG writer (no external imaging library).</summary>
// copy of AcrLauncher.Content.Png (this library does not depend on Content)
internal static class PngWriter
{
    public static void Write(string path, byte[] rgba, int width, int height)
    {
        if (rgba.Length < width * height * 4) throw new ArgumentException("pixel buffer too small");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var f = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 20)) Write(f, rgba, width, height);
        File.Move(tmp, path, overwrite: true);
    }

    static void Write(Stream ms, byte[] rgba, int width, int height)
    {
        ms.Write([0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A]);

        var ihdr = new byte[13];
        BinaryPrimitives.WriteInt32BigEndian(ihdr, width);
        BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), height);
        ihdr[8] = 8; ihdr[9] = 6; // 8-bit RGBA
        Chunk(ms, "IHDR", ihdr);

        // written as it is compressed, an IDAT chunk per buffer: a 4096 texture is 64 MB, several are made at once
        using (var idat = new BufferedStream(new IdatStream(ms), 1 << 18))
        using (var z = new ZLibStream(idat, CompressionLevel.Fastest, leaveOpen: true))
            for (var y = 0; y < height; y++)
            {
                z.WriteByte(0); // filter: none
                z.Write(rgba, y * width * 4, width * 4);
            }
        Chunk(ms, "IEND", []);
    }

    sealed class IdatStream(Stream to) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) { if (count > 0) Chunk(to, "IDAT", buffer[offset..(offset + count)]); }
        public override void Write(ReadOnlySpan<byte> buffer) { if (buffer.Length > 0) Chunk(to, "IDAT", buffer.ToArray()); }
        public override void Flush() { }
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    static void Chunk(Stream s, string type, byte[] data)
    {
        Span<byte> b4 = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(b4, data.Length);
        s.Write(b4);
        var td = new byte[4 + data.Length];
        System.Text.Encoding.ASCII.GetBytes(type, td);
        data.CopyTo(td, 4);
        s.Write(td);
        BinaryPrimitives.WriteUInt32BigEndian(b4, Crc32(td));
        s.Write(b4);
    }

    static readonly uint[] Table = Enumerable.Range(0, 256).Select(n =>
    {
        var c = (uint)n;
        for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
        return c;
    }).ToArray();

    static uint Crc32(byte[] d)
    {
        var c = 0xFFFFFFFFu;
        foreach (var b in d) c = Table[(c ^ b) & 0xFF] ^ (c >> 8);
        return c ^ 0xFFFFFFFFu;
    }

    /// <summary>BGRA8 (UE's PF_B8G8R8A8) to RGBA8, in place.</summary>
    public static byte[] BgraToRgba(byte[] px)
    {
        for (var i = 0; i + 3 < px.Length; i += 4) (px[i], px[i + 2]) = (px[i + 2], px[i]);
        return px;
    }
}
