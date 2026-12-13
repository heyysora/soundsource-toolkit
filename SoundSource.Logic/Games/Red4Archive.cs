using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace SoundSource.Games;

/// <summary>
/// REDengine 4 .archive files (Cyberpunk 2077): read entries by path hash, and write new
/// archives for the game's archive\pc\mod folder.
///
/// Layout, checked against the game's own archives:
///   header (40 bytes): "RDAR", u32 version 12, u64 index offset, u32 index size,
///                      u64 debug offset, u32 debug size, u64 file size; zero padding to 0xAC
///   data:   each segment raw, or "KARK" + u32 raw size + Oodle Kraken data
///   index (4 KiB aligned): u32 8, u32 index size - 8, u64 CRC-64/XZ of everything from the
///          entry count on, u32 entries, u32 segments, u32 dependencies,
///          entries (56 bytes: u64 FNV-1a 64 of the lower-case path, i64 FILETIME,
///          u32 inline segments, u32 first segment, u32 end segment, u32 first dependency,
///          u32 end dependency, SHA-1 of the first segment as stored), segments (16 bytes:
///          u64 offset, u32 stored size, u32 size), dependencies (u64 each); file padded to 4 KiB.
/// Entries are sorted by hash.
/// </summary>
public sealed class Red4Archive : IDisposable
{
    public sealed record Entry(ulong Hash, long Timestamp, int FirstSegment, int EndSegment, byte[] Sha1);
    public sealed record Segment(long Offset, uint StoredSize, uint Size);

    public string Path { get; }
    public Dictionary<ulong, Entry> Entries { get; } = [];
    public List<Segment> Segments { get; } = [];
    private readonly FileStream _fs;

    public const uint Magic = 0x52414452; // "RDAR"
    private const int DataStart = 0xAC;

    public Red4Archive(string path)
    {
        Path = path;
        _fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16, FileOptions.RandomAccess);
        Span<byte> h = stackalloc byte[40];
        _fs.ReadExactly(h);
        if (BinaryPrimitives.ReadUInt32LittleEndian(h) != Magic) throw new InvalidDataException($"{System.IO.Path.GetFileName(path)} is not a REDengine archive");
        var indexAt = (long)BinaryPrimitives.ReadUInt64LittleEndian(h[8..]);
        var indexSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(h[16..]);
        var idx = new byte[indexSize];
        _fs.Position = indexAt;
        _fs.ReadExactly(idx);
        var nEntries = BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(16));
        var nSegments = BinaryPrimitives.ReadInt32LittleEndian(idx.AsSpan(20));
        var o = 28;
        for (var i = 0; i < nEntries; i++, o += 56)
        {
            var e = idx.AsSpan(o, 56);
            var hash = BinaryPrimitives.ReadUInt64LittleEndian(e);
            Entries[hash] = new Entry(hash, BinaryPrimitives.ReadInt64LittleEndian(e[8..]),
                                      BinaryPrimitives.ReadInt32LittleEndian(e[20..]), BinaryPrimitives.ReadInt32LittleEndian(e[24..]),
                                      e[36..56].ToArray());
        }
        for (var i = 0; i < nSegments; i++, o += 16)
            Segments.Add(new Segment((long)BinaryPrimitives.ReadUInt64LittleEndian(idx.AsSpan(o)),
                                     BinaryPrimitives.ReadUInt32LittleEndian(idx.AsSpan(o + 8)),
                                     BinaryPrimitives.ReadUInt32LittleEndian(idx.AsSpan(o + 12))));
    }

    public void Dispose() => _fs.Dispose();

    public bool Has(ulong hash) => Entries.ContainsKey(hash);

    /// <summary>The first segment's first bytes as stored (for magic checks without decompressing).</summary>
    public byte[] Peek(ulong hash, int count)
    {
        var s = Segments[Entries[hash].FirstSegment];
        var b = new byte[Math.Min(count, (int)s.StoredSize)];
        lock (_fs) { _fs.Position = s.Offset; _fs.ReadExactly(b); }
        return b;
    }

    public bool IsStoredRaw(ulong hash) { var s = Segments[Entries[hash].FirstSegment]; return s.StoredSize == s.Size; }

    public long SizeOf(ulong hash)
    {
        var e = Entries[hash];
        long n = 0;
        for (var i = e.FirstSegment; i < e.EndSegment; i++) n += Segments[i].Size;
        return n;
    }

    /// <summary>The entry's whole content, decompressed. <paramref name="oodleDll"/> is needed only for compressed entries.</summary>
    public byte[] Read(ulong hash, string oodleDll = null)
    {
        var e = Entries[hash];
        using var ms = new MemoryStream();
        for (var i = e.FirstSegment; i < e.EndSegment; i++)
        {
            var s = Segments[i];
            var stored = new byte[s.StoredSize];
            lock (_fs) { _fs.Position = s.Offset; _fs.ReadExactly(stored); }
            if (s.StoredSize == s.Size) { ms.Write(stored); continue; }
            if (BinaryPrimitives.ReadUInt32LittleEndian(stored) != 0x4B52414B) // "KARK"
                throw new InvalidDataException("unknown compression in archive segment");
            ms.Write(Oodle.Decompress(oodleDll, stored.AsSpan(8), (int)BinaryPrimitives.ReadUInt32LittleEndian(stored.AsSpan(4))));
        }
        return ms.ToArray();
    }

    // ---- writing -------------------------------------------------------------------------------

    /// <summary>Write an archive of raw (uncompressed) entries.</summary>
    public static void Write(string path, IReadOnlyDictionary<ulong, byte[]> files)
    {
        var sorted = files.OrderBy(kv => kv.Key).ToList();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.ReadWrite))
        {
            fs.Write(new byte[DataStart]);
            var offsets = new List<long>();
            foreach (var (_, data) in sorted) { offsets.Add(fs.Position); fs.Write(data); }
            var indexAt = Align(fs.Position, 4096);
            fs.Write(new byte[indexAt - fs.Position]);

            var body = new MemoryStream();
            var bw = new BinaryWriter(body);
            bw.Write(sorted.Count); bw.Write(sorted.Count); bw.Write(0);
            var now = DateTime.UtcNow.ToFileTimeUtc();
            for (var i = 0; i < sorted.Count; i++)
            {
                bw.Write(sorted[i].Key); bw.Write(now); bw.Write(0); bw.Write(i); bw.Write(i + 1); bw.Write(0); bw.Write(0);
                bw.Write(SHA1.HashData(sorted[i].Value));
            }
            for (var i = 0; i < sorted.Count; i++)
            {
                bw.Write((ulong)offsets[i]); bw.Write((uint)sorted[i].Value.Length); bw.Write((uint)sorted[i].Value.Length);
            }
            bw.Flush();
            var bodyBytes = body.ToArray();
            var index = new byte[16 + bodyBytes.Length];
            BinaryPrimitives.WriteUInt32LittleEndian(index, 8);
            BinaryPrimitives.WriteUInt32LittleEndian(index.AsSpan(4), (uint)(index.Length - 8));
            BinaryPrimitives.WriteUInt64LittleEndian(index.AsSpan(8), Crc64Xz(bodyBytes));
            bodyBytes.CopyTo(index, 16);
            fs.Write(index);
            var end = Align(fs.Position, 4096);
            fs.Write(new byte[end - fs.Position]);

            var header = new byte[40];
            BinaryPrimitives.WriteUInt32LittleEndian(header, Magic);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4), 12);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(8), (ulong)indexAt);
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), (uint)index.Length);
            BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(32), (ulong)end);
            fs.Position = 0;
            fs.Write(header);
        }
        File.Move(tmp, path, overwrite: true);
    }

    private static long Align(long v, long a) => (v + a - 1) / a * a;

    // ---- hashes ---------------------------------------------------------------------------------

    /// <summary>FNV-1a 64 of a resource path, the way the game names archive entries.</summary>
    public static ulong PathHash(string path)
    {
        var h = 0xcbf29ce484222325UL;
        foreach (var b in Encoding.UTF8.GetBytes(path.ToLowerInvariant().Replace('/', '\\')))
        {
            h ^= b;
            h *= 0x100000001b3UL;
        }
        return h;
    }

    private static readonly ulong[] CrcTable = BuildCrcTable();

    private static ulong[] BuildCrcTable()
    {
        var t = new ulong[256];
        for (ulong i = 0; i < 256; i++)
        {
            var c = i;
            for (var k = 0; k < 8; k++) c = (c & 1) != 0 ? (c >> 1) ^ 0xC96C5795D7870F42UL : c >> 1;
            t[i] = c;
        }
        return t;
    }

    /// <summary>CRC-64/XZ (reflected ECMA-182, init and final xor all ones).</summary>
    public static ulong Crc64Xz(ReadOnlySpan<byte> data)
    {
        var c = ulong.MaxValue;
        foreach (var b in data) c = CrcTable[(byte)(c ^ b)] ^ (c >> 8);
        return c ^ ulong.MaxValue;
    }

    // ---- Oodle, from the game's own library ------------------------------------------------------

    private static class Oodle
    {
        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        private delegate long DecompressFn(byte[] comp, long compLen, byte[] raw, long rawLen, int fuzz, int crc, int verbose,
                                           IntPtr decBase, long decSize, IntPtr cb, IntPtr cbData, IntPtr mem, long memSize, int phase);

        private static readonly Dictionary<string, DecompressFn> Loaded = new(StringComparer.OrdinalIgnoreCase);

        public static byte[] Decompress(string dll, ReadOnlySpan<byte> comp, int rawLen)
        {
            if (string.IsNullOrEmpty(dll) || !File.Exists(dll))
                throw new InvalidOperationException("this archive entry is Oodle-compressed and the game's Oodle library was not found");
            DecompressFn fn;
            lock (Loaded)
                if (!Loaded.TryGetValue(dll, out fn))
                    Loaded[dll] = fn = Marshal.GetDelegateForFunctionPointer<DecompressFn>(NativeLibrary.GetExport(NativeLibrary.Load(dll), "OodleLZ_Decompress"));
            var raw = new byte[rawLen];
            var input = comp.ToArray();
            var n = fn(input, input.Length, raw, rawLen, 1, 0, 0, IntPtr.Zero, 0, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, 0, 3);
            if (n != rawLen) throw new InvalidDataException("Oodle could not decompress an archive entry");
            return raw;
        }
    }
}
