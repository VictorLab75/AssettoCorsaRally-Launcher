using System.Formats.Tar;
using System.IO.Compression;

// pack <folder> <out.tar.br>: every file of the folder in one tar, compressed as a whole (solid) with Brotli at its
// highest quality and largest window. The setup reads it back with BrotliStream + TarReader (both in .NET itself).
if (args.Length != 2) { Console.Error.WriteLine("usage: pack <folder> <out.tar.br>"); return 1; }
var root = Path.GetFullPath(args[0]);
using var tar = new MemoryStream();
using (var w = new TarWriter(tar, TarEntryFormat.Pax, leaveOpen: true))
    foreach (var f in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        w.WriteEntry(f, Path.GetRelativePath(root, f).Replace(Path.DirectorySeparatorChar, '/'));
var src = tar.GetBuffer().AsSpan(0, (int)tar.Length);
var dst = new byte[src.Length + (1 << 20)];
using var enc = new BrotliEncoder(quality: 11, window: 24);
var status = enc.Compress(src, dst, out var read, out var written, isFinalBlock: true);
if (status != System.Buffers.OperationStatus.Done || read != src.Length) { Console.Error.WriteLine($"brotli: {status}"); return 2; }
File.WriteAllBytes(args[1], dst.AsSpan(0, written).ToArray());
Console.WriteLine($"{src.Length / 1048576.0:F1} MB tar -> {written / 1048576.0:F1} MB");
return 0;
