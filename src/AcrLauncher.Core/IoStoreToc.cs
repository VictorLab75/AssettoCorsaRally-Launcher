using System.Collections.Concurrent;
using System.Text;

namespace AcrLauncher.Core;

/// <summary>
/// Reads the file list (directory index) of an IoStore container's .utoc, without touching the .ucas.
/// Layout follows UE5's FIoStoreTocHeader / FIoStoreTocResource / FIoDirectoryIndexResource.
/// </summary>
public static class IoStoreToc
{
    static readonly byte[] Magic = Encoding.ASCII.GetBytes("-==--==--==--==-");
    const uint None = 0xFFFFFFFF;
    // EIoContainerFlags: Compressed 1, Encrypted 2, Signed 4, Indexed 8 (a compressed mod is not encrypted).
    const byte FlagEncrypted = 0x2, FlagSigned = 0x4, FlagIndexed = 0x8;

    /// <param name="Sizes">each file's chunk size, uncompressed (a package: its header and exports, no bulk data).</param>
    /// <param name="Unlisted">how many packages it holds that its file list doesn't name.</param>
    public sealed record Result(string MountPoint, IReadOnlyList<string> Files, string? Error, IReadOnlyList<long>? Sizes = null, int Unlisted = 0)
    {
        public static Result Fail(string e) => new("", [], e);
    }

    /// <summary>The error of a container packed without a file list (the game's global.utoc): nothing went wrong.</summary>
    public const string NoFileList = "container has no file list";

    /// <summary>The container format's version (EIoStoreTocVersion; 8 for the game's UE 5.6), or null when it can't be read.</summary>
    public static int? Version(string utocPath)
    {
        try
        {
            using var s = File.OpenRead(utocPath);
            var head = new byte[17];
            s.ReadExactly(head);
            return head.AsSpan(0, 16).SequenceEqual(Magic) ? head[16] : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    /// <summary>
    /// The mod is packed in another container format than the game (made with an older Unreal). The game loads it, but retoc
    /// opens no folder holding both: one such mod staged beside the others made every one of them unreadable (2026-12-24,
    /// "Cannot create composite container for containers of different versions"). A format that can't be read is no reason.
    /// </summary>
    public static bool OtherFormat(GameInstall game, PakMod mod) =>
        Version(Path.Combine(game.PaksDir, "global.utoc")) is { } games &&
        mod.Files.Any(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase) && Version(f) is { } v && v != games);

    /// <summary>
    /// A package is missing from the mod's file list. The game loads it, but retoc stops at it whatever it is asked to
    /// unpack ("FPackageId(…) has no path name entry"): one such mod staged beside the others made every one of them
    /// unreadable (report JTKCTS, 2026-12-28).
    /// </summary>
    public static bool Unlisted(PakMod mod) => mod.Files.Any(f =>
    {
        if (!f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase)) return false;
        var fi = new FileInfo(f);
        return fi.Exists && _unlisted.GetOrAdd((f, fi.Length, fi.LastWriteTimeUtc.Ticks), k => Read(k.Path).Unlisted > 0);
    });
    // asked for every mod each time a mod is unpacked: read once
    static readonly ConcurrentDictionary<(string Path, long Length, long Written), bool> _unlisted = new();

    /// <summary>retoc can't open a folder holding this mod: it stays out while the others are read.</summary>
    public static bool StopsRetoc(GameInstall game, PakMod mod) => OtherFormat(game, mod) || Unlisted(mod);

    public static Result Read(string utocPath)
    {
        try
        {
            using var s = File.OpenRead(utocPath);
            using var r = new BinaryReader(s);
            if (!r.ReadBytes(16).SequenceEqual(Magic)) return Result.Fail("not a .utoc");
            var version = r.ReadByte();
            r.ReadByte(); r.ReadUInt16();
            var headerSize = r.ReadUInt32();
            var entryCount = r.ReadUInt32();
            var blockCount = r.ReadUInt32();
            var blockEntrySize = r.ReadUInt32();
            var methodCount = r.ReadUInt32();
            var methodLength = r.ReadUInt32();
            r.ReadUInt32(); // compression block size
            var dirIndexSize = r.ReadUInt32();
            r.ReadUInt32(); // partition count
            r.ReadUInt64(); // container id
            r.ReadBytes(16); // encryption key guid
            var flags = r.ReadByte();
            r.ReadByte(); r.ReadUInt16();
            var seedsCount = r.ReadUInt32();
            r.ReadUInt64(); // partition size
            var noHashCount = r.ReadUInt32();

            if ((flags & FlagIndexed) == 0 || dirIndexSize == 0) return Result.Fail(NoFileList);
            var encrypted = (flags & FlagEncrypted) != 0;

            long pos = headerSize;
            pos += entryCount * 12L;            // chunk ids
            if (pos + entryCount * 10L > s.Length) return Result.Fail("chunk list out of range");
            s.Position = headerSize;
            var ids = r.ReadBytes((int)(entryCount * 12L));
            s.Position = pos;
            var lengths = r.ReadBytes((int)(entryCount * 10L));
            pos += entryCount * 10L;            // offset + length (5 + 5 bytes, big-endian)
            if (version >= 4) pos += seedsCount * 4L;   // perfect hash seeds
            if (version >= 5) pos += noHashCount * 4L;  // chunks without perfect hash
            pos += blockCount * (long)blockEntrySize;   // compression blocks
            pos += methodCount * (long)methodLength;    // compression method names
            if ((flags & FlagSigned) != 0)
            {
                s.Position = pos;
                var hashSize = r.ReadInt32();
                pos += 4 + hashSize * 2L + blockCount * 20L;
            }
            if (pos + dirIndexSize > s.Length) return Result.Fail("file list out of range");
            s.Position = pos;
            var index = r.ReadBytes((int)dirIndexSize);
            if (!encrypted) return ReadIndex(new BinaryReader(new MemoryStream(index)), lengths, ids);
            // The game's containers use an all-zero AES-256 key (the content reader submits the same); a mod packed
            // with it (e.g. one built with the game's own settings) has its file list encrypted with that key.
            if (index.Length % 16 != 0) return Result.Fail("file list is encrypted");
            try
            {
                using var aes = System.Security.Cryptography.Aes.Create();
                aes.Key = new byte[32];
                var plain = aes.DecryptEcb(index, System.Security.Cryptography.PaddingMode.None);
                return ReadIndex(new BinaryReader(new MemoryStream(plain)), lengths, ids);
            }
            catch (Exception ex) when (ex is IOException or EndOfStreamException or ArgumentException or IndexOutOfRangeException)
            {
                return Result.Fail("file list is encrypted (not with the game's key)");
            }
        }
        catch (Exception ex) when (ex is IOException or EndOfStreamException or UnauthorizedAccessException or ArgumentException)
        {
            return Result.Fail(ex.Message);
        }
    }

    static Result ReadIndex(BinaryReader r, byte[] lengths, byte[] ids)
    {
        long Length(uint chunk)
        {
            var i = (long)chunk * 10 + 5;
            if (i + 5 > lengths.Length) return -1;
            long v = 0;
            for (var k = 0; k < 5; k++) v = (v << 8) | lengths[i + k];
            return v;
        }
        var mount = ReadFString(r);
        var dirs = ReadArray(r, () => (name: r.ReadUInt32(), child: r.ReadUInt32(), sibling: r.ReadUInt32(), file: r.ReadUInt32()));
        var files = ReadArray(r, () => (name: r.ReadUInt32(), next: r.ReadUInt32(), data: r.ReadUInt32()));
        var strings = ReadArray(r, () => ReadFString(r));
        var listed = new HashSet<long>();
        // a chunk id's last byte is its type (EIoChunkType): 1 = ExportBundleData, a package
        int Missing() => Enumerable.Range(0, ids.Length / 12).Count(i => ids[i * 12 + 11] == 1 && !listed.Contains(i));
        if (dirs.Count == 0) return new Result(mount, [], null, null, Missing());

        var outFiles = new List<string>();
        var sizes = new List<long>();
        var guard = 0;
        void Walk(uint d, string path)
        {
            if (++guard > 1_000_000) throw new IOException("file list loops");
            var e = dirs[(int)d];
            var here = e.name == None ? path : path + strings[(int)e.name] + "/";
            for (var f = e.file; f != None; f = files[(int)f].next)
            {
                outFiles.Add(here + strings[(int)files[(int)f].name]);
                sizes.Add(Length(files[(int)f].data));
                listed.Add(files[(int)f].data);
            }
            for (var c = e.child; c != None; c = dirs[(int)c].sibling) Walk(c, here);
        }
        Walk(0, "");
        return new Result(mount, outFiles, null, sizes, Missing());
    }

    static List<T> ReadArray<T>(BinaryReader r, Func<T> item)
    {
        var n = r.ReadInt32();
        if (n < 0 || n > 10_000_000) throw new IOException("bad array length");
        var list = new List<T>(n);
        for (var i = 0; i < n; i++) list.Add(item());
        return list;
    }

    static string ReadFString(BinaryReader r)
    {
        var len = r.ReadInt32();
        if (len == 0) return "";
        if (len > 0)
        {
            if (len > 65536) throw new IOException("bad string");
            var b = r.ReadBytes(len);
            return Encoding.UTF8.GetString(b, 0, len - 1);
        }
        if (-len > 65536) throw new IOException("bad string");
        var w = r.ReadBytes(-len * 2);
        return Encoding.Unicode.GetString(w, 0, (-len - 1) * 2);
    }

    /// <summary>Package paths of a set, mount point included ("../../../acr/Content/Cars/...").</summary>
    public static IEnumerable<string> PathsOf(PakSet set)
    {
        var utoc = set.Files.FirstOrDefault(f => f.EndsWith(".utoc", StringComparison.OrdinalIgnoreCase));
        if (utoc == null) return [];
        var res = Read(utoc);
        return res.Files.Select(f => res.MountPoint + f);
    }
}
