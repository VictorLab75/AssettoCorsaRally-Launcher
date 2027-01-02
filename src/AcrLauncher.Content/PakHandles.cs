using CUE4Parse.FileProvider;
using CUE4Parse.UE4.Readers;
using Microsoft.Win32.SafeHandles;

namespace AcrLauncher.Content;

/// <summary>
/// Opens a mod's container for CUE4Parse with file handles of our own, so closing them is certain. CUE4Parse (1.2.2)
/// keeps the .utoc's handle after the provider is disposed, and those of archives it cloned for a read, until the
/// garbage collector finds them: the mod's folder couldn't be moved meanwhile (a tune installed over an installed one
/// failed with "Access denied", 2026-12-15). The .utoc is read into memory here; the .ucas files share one handle each.
/// </summary>
public sealed class PakHandles : IDisposable
{
    readonly List<SafeFileHandle> _open = [];

    public void Register(DefaultFileProvider p, string utoc) =>
        p.RegisterVfs(utoc, [new MemoryStream(File.ReadAllBytes(utoc))], f =>
        {
            var h = File.OpenHandle(f, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, FileOptions.RandomAccess);
            lock (_open) _open.Add(h);
            return new FStreamArchive(f, new HandleStream(h), p.Versions);
        });

    public void Dispose()
    {
        lock (_open) { foreach (var h in _open) h.Dispose(); _open.Clear(); }
    }

    /// <summary>A read position of its own over a shared handle: CUE4Parse clones it for reads side by side. It reads whole
    /// 16-byte blocks, and some mods' .ucas stops inside the last one: the file goes on with zeros to the end of it (the
    /// last package of such a file couldn't be read, Créquy's pacenotes cell, 2026-12-21).</summary>
    sealed class HandleStream(SafeFileHandle h) : Stream, ICloneable
    {
        readonly long _length = (RandomAccess.GetLength(h) + 15) & ~15L;
        public object Clone() => new HandleStream(h) { Position = Position };
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get; set; }
        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));
        public override int Read(Span<byte> buffer) 
        {
            var n = RandomAccess.Read(h, buffer, Position);
            if (n == 0 && Position < _length) buffer[..(n = (int)Math.Min(buffer.Length, _length - Position))].Clear();
            Position += n;
            return n;
        }
        public override long Seek(long offset, SeekOrigin origin) => Position = origin switch
        {
            SeekOrigin.Begin => offset, SeekOrigin.Current => Position + offset, _ => _length + offset,
        };
        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
