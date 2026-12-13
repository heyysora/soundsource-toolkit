using System.Buffers.Binary;
using System.Text;

using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// FMOD's sample container, FSB version 5: the audio inside every FMOD Studio .bank and the
/// .fsb files older FMOD games ship loose.
///
/// The layout, as FMOD writes it and as vgmstream reads it:
///
///   0x00 "FSB5", u32 version (0 or 1), u32 sample count, u32 sample-header bytes,
///   u32 name-table bytes, u32 sample-data bytes, u32 codec, then the rest of a 0x3C (v1)
///   or 0x34 (v0) byte header, which is carried over untouched.
///
///   Each sample header is one u64 -- bit 0 "chunks follow", bits 1-4 a sample-rate index,
///   bits 5-6 a channel code, bits 7-33 the data offset in 32-byte units, bits 34-63 the
///   sample count -- followed by optional chunks, each a u32 (bit 0 "another follows",
///   bits 1-24 size, bits 25-31 type) and its body.
///
/// One FSB has ONE codec for every sample in it. That is why replacing a sound rebuilds the
/// whole container as 16-bit PCM: FMOD's Vorbis needs a setup header FMOD generates and this
/// tool cannot, so the untouched sounds are decoded and stored as PCM next to the new ones.
/// It plays the same, and costs size.
/// </summary>
public sealed class Fsb5
{
    public const uint CodecPcm16 = 2;

    public int Version { get; private set; } = 1;
    public uint Codec { get; private set; }
    /// <summary>The header bytes after the codec field, kept verbatim on a rewrite.</summary>
    public byte[] HeaderTail { get; private set; } = new byte[0x3C - 0x1C];
    public List<Sample> Samples { get; } = [];

    public sealed class Sample
    {
        public int Index { get; init; }
        public string Name { get; set; } = "";
        public int Channels { get; set; }
        public int SampleRate { get; set; }
        public uint SampleCount { get; set; }
        public List<Chunk> Chunks { get; set; } = [];
        public byte[] Data { get; set; } = [];
        public (uint Start, uint End)? Loop =>
            Chunks.FirstOrDefault(c => c.Type == ChunkLoop) is { Body.Length: >= 8 } l
                ? (BinaryPrimitives.ReadUInt32LittleEndian(l.Body), BinaryPrimitives.ReadUInt32LittleEndian(l.Body.AsSpan(4)))
                : null;
        public double Seconds => SampleRate > 0 ? (double)SampleCount / SampleRate : 0;
    }

    public sealed record Chunk(int Type, byte[] Body);

    public const int ChunkChannels = 1, ChunkFrequency = 2, ChunkLoop = 3, ChunkVorbis = 11, ChunkPeak = 13;

    private static readonly int[] Rates = [4000, 8000, 11000, 11025, 16000, 22050, 24000, 32000, 44100, 48000, 96000];
    private static readonly int[] ChannelCodes = [1, 2, 6, 8];

    public static string CodecName(uint codec) => codec switch
    {
        0 => "none", 1 => "PCM8", 2 => "PCM16", 3 => "PCM24", 4 => "PCM32", 5 => "PCM float",
        6 => "GC ADPCM", 7 => "IMA ADPCM", 8 => "VAG", 9 => "HEVAG", 10 => "XMA", 11 => "MPEG",
        12 => "CELT", 13 => "ATRAC9", 14 => "XWMA", 15 => "Vorbis", 16 => "FADPCM", 17 => "Opus",
        _ => $"codec {codec}",
    };

    /// <summary>Total bytes the container occupies, from its header's own sizes.</summary>
    public static long DeclaredLength(ReadOnlySpan<byte> b)
    {
        var version = BinaryPrimitives.ReadInt32LittleEndian(b[4..]);
        var baseSize = version == 0 ? 0x34 : 0x3C;
        return baseSize + (long)BinaryPrimitives.ReadUInt32LittleEndian(b[12..])
                        + BinaryPrimitives.ReadUInt32LittleEndian(b[16..])
                        + BinaryPrimitives.ReadUInt32LittleEndian(b[20..]);
    }

    public static bool IsFsb5(ReadOnlySpan<byte> b) => b.Length >= 0x3C && b[..4].SequenceEqual("FSB5"u8);

    public static Fsb5 Parse(ReadOnlySpan<byte> b, bool withData = true)
    {
        if (!IsFsb5(b)) throw new InvalidDataException("not an FSB5 container (no FSB5 header; it may be encrypted)");
        var f = new Fsb5
        {
            Version = BinaryPrimitives.ReadInt32LittleEndian(b[4..]),
            Codec = BinaryPrimitives.ReadUInt32LittleEndian(b[0x18..]),
        };
        if (f.Version is not (0 or 1)) throw new InvalidDataException($"FSB5 version {f.Version} is not one this reads");
        var count = BinaryPrimitives.ReadInt32LittleEndian(b[8..]);
        var shs = BinaryPrimitives.ReadInt32LittleEndian(b[12..]);
        var nts = BinaryPrimitives.ReadInt32LittleEndian(b[16..]);
        var ds = BinaryPrimitives.ReadInt32LittleEndian(b[20..]);
        var baseSize = f.Version == 0 ? 0x34 : 0x3C;
        if (baseSize + (long)shs + nts + (withData ? ds : 0) > b.Length)
            throw new InvalidDataException("FSB5 header declares more bytes than the file holds");
        f.HeaderTail = b[0x1C..baseSize].ToArray();

        var at = baseSize;
        var offsets = new List<long>();
        for (var i = 0; i < count; i++)
        {
            var h = BinaryPrimitives.ReadUInt64LittleEndian(b[at..]); at += 8;
            var more = (h & 1) != 0;
            var rateIdx = (int)((h >> 1) & 0xF);
            var s = new Sample
            {
                Index = i,
                SampleRate = rateIdx < Rates.Length ? Rates[rateIdx] : 44100,
                Channels = ChannelCodes[(int)((h >> 5) & 3)],
                SampleCount = (uint)((h >> 34) & 0x3FFFFFFF),
            };
            offsets.Add((long)((h >> 7) & 0x07FFFFFF) << 5);
            while (more)
            {
                var c = BinaryPrimitives.ReadUInt32LittleEndian(b[at..]); at += 4;
                more = (c & 1) != 0;
                var size = (int)((c >> 1) & 0xFFFFFF);
                var type = (int)((c >> 25) & 0x7F);
                var body = b.Slice(at, size).ToArray(); at += size;
                s.Chunks.Add(new Chunk(type, body));
                if (type == ChunkChannels && size >= 1) s.Channels = body[0];
                if (type == ChunkFrequency && size >= 4) s.SampleRate = BinaryPrimitives.ReadInt32LittleEndian(body);
            }
            f.Samples.Add(s);
        }

        var names = baseSize + shs;
        if (nts > 0)
            for (var i = 0; i < count; i++)
            {
                var o = names + BinaryPrimitives.ReadInt32LittleEndian(b[(names + i * 4)..]);
                var end = o;
                while (end < names + nts && b[end] != 0) end++;
                f.Samples[i].Name = Encoding.UTF8.GetString(b[o..end]);
            }

        if (withData)
        {
            var data = baseSize + shs + nts;
            for (var i = 0; i < count; i++)
            {
                var start = offsets[i];
                var end = i + 1 < count ? offsets[i + 1] : ds;
                if (start > end || end > ds) throw new InvalidDataException($"sample {i}: data offsets out of order");
                f.Samples[i].Data = b.Slice((int)(data + start), (int)(end - start)).ToArray();
            }
        }
        return f;
    }

    /// <summary>
    /// Rebuild as 16-bit PCM. Every sample's <see cref="Sample.Data"/> must already be
    /// interleaved little-endian PCM16 of its <see cref="Sample.Channels"/>.
    /// </summary>
    public static byte[] WritePcm16(Fsb5 template, IReadOnlyList<Sample> samples)
    {
        var headers = new MemoryStream();
        var dataOffsets = new List<long>();
        long dataPos = 0;
        foreach (var s in samples)
        {
            dataOffsets.Add(dataPos);
            dataPos += Pad32(s.Data.Length);
        }

        Span<byte> u64 = stackalloc byte[8];
        Span<byte> u32 = stackalloc byte[4];
        for (var i = 0; i < samples.Count; i++)
        {
            var s = samples[i];
            var chunks = s.Chunks.Where(c => c.Type is not (ChunkVorbis or ChunkChannels or ChunkFrequency)).ToList();
            var rateIdx = Array.IndexOf(Rates, s.SampleRate);
            var chanCode = Array.IndexOf(ChannelCodes, s.Channels);
            if (rateIdx < 0)
            {
                chunks.Insert(0, new Chunk(ChunkFrequency, BitConverter.GetBytes(s.SampleRate)));
                rateIdx = Array.IndexOf(Rates, 44100);
            }
            if (chanCode < 0)
            {
                chunks.Insert(0, new Chunk(ChunkChannels, [(byte)s.Channels]));
                chanCode = 0;
            }
            if (dataOffsets[i] >> 5 > 0x07FFFFFF) throw new InvalidDataException("rebuilt FSB5 is too large (over 4 GB of sample data)");
            ulong h = (chunks.Count > 0 ? 1UL : 0)
                    | ((ulong)rateIdx << 1)
                    | ((ulong)chanCode << 5)
                    | ((ulong)(dataOffsets[i] >> 5) << 7)
                    | ((ulong)(s.SampleCount & 0x3FFFFFFF) << 34);
            BinaryPrimitives.WriteUInt64LittleEndian(u64, h);
            headers.Write(u64);
            for (var c = 0; c < chunks.Count; c++)
            {
                var ch = chunks[c];
                uint word = (c + 1 < chunks.Count ? 1u : 0) | ((uint)ch.Body.Length << 1) | ((uint)ch.Type << 25);
                BinaryPrimitives.WriteUInt32LittleEndian(u32, word);
                headers.Write(u32);
                headers.Write(ch.Body);
            }
        }

        var baseSize = template.Version == 0 ? 0x34 : 0x3C;
        var names = new MemoryStream();
        var strings = new MemoryStream();
        if (samples.Any(s => !string.IsNullOrEmpty(s.Name)))
        {
            foreach (var s in samples)
            {
                names.Write(BitConverter.GetBytes((uint)(samples.Count * 4 + strings.Length)));
                strings.Write(Encoding.UTF8.GetBytes(s.Name ?? ""));
                strings.WriteByte(0);
            }
            strings.WriteTo(names);
            // FMOD pads the header block so sample data starts on a 32-byte boundary.
            while ((baseSize + headers.Length + names.Length) % 32 != 0) names.WriteByte(0);
        }
        else
        {
            while ((baseSize + headers.Length) % 32 != 0) headers.WriteByte(0);
        }

        var outp = new MemoryStream();
        outp.Write("FSB5"u8);
        outp.Write(BitConverter.GetBytes(template.Version));
        outp.Write(BitConverter.GetBytes(samples.Count));
        outp.Write(BitConverter.GetBytes((uint)headers.Length));
        outp.Write(BitConverter.GetBytes((uint)names.Length));
        outp.Write(BitConverter.GetBytes((uint)dataPos));
        outp.Write(BitConverter.GetBytes(CodecPcm16));
        var tail = new byte[baseSize - 0x1C];
        Array.Copy(template.HeaderTail, tail, Math.Min(tail.Length, template.HeaderTail.Length));
        outp.Write(tail);
        headers.WriteTo(outp);
        names.WriteTo(outp);
        foreach (var s in samples)
        {
            outp.Write(s.Data);
            for (var p = s.Data.Length; p < Pad32(s.Data.Length); p++) outp.WriteByte(0);
        }
        return outp.ToArray();
    }

    private static long Pad32(long n) => (n + 31) & ~31L;

    /// <summary>The peak-volume chunk FMOD writes: the loudest sample as a float of full scale.</summary>
    public static Chunk PeakOf(byte[] pcm16)
    {
        var peak = 0;
        for (var i = 0; i + 1 < pcm16.Length; i += 2)
            peak = Math.Max(peak, Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm16.AsSpan(i))));
        return new Chunk(ChunkPeak, BitConverter.GetBytes(peak / 32768f));
    }
}

/// <summary>
/// An FMOD Studio .bank: a RIFF "FEV " file of event metadata whose "SND " chunk carries the
/// FSB5 audio, padded so the FSB starts on a 32-byte boundary of the file. A bank whose SND
/// chunk has no FSB5 header is encrypted (FMOD lets a game set a key), and is reported as such
/// rather than read as noise.
/// </summary>
public sealed class FmodBank
{
    public string Path { get; private init; } = "";
    public long FsbOffset { get; private init; } = -1;
    public long FsbLength { get; private init; }
    public string Problem { get; private init; }
    public bool HasAudio => FsbOffset >= 0;

    private long _sndChunk = -1;

    public static bool IsBankFile(string p) => p.EndsWith(".bank", StringComparison.OrdinalIgnoreCase);
    public static bool IsFsbFile(string p) => p.EndsWith(".fsb", StringComparison.OrdinalIgnoreCase);

    /// <summary>Find the FSB inside a .bank (or a loose .fsb) without reading the audio.</summary>
    public static FmodBank Locate(string path)
    {
        using var fs = File.OpenRead(path);
        var head = new byte[12];
        if (fs.Read(head, 0, 12) < 12) return new FmodBank { Path = path, Problem = "file is too short" };

        if (head.AsSpan(0, 4).SequenceEqual("FSB5"u8))
        {
            fs.Position = 0;
            var h = new byte[0x3C];
            fs.ReadExactly(h);
            return new FmodBank { Path = path, FsbOffset = 0, FsbLength = Fsb5.DeclaredLength(h) };
        }
        if (!head.AsSpan(0, 4).SequenceEqual("RIFF"u8) || !head.AsSpan(8, 4).SequenceEqual("FEV "u8))
            return new FmodBank { Path = path, Problem = "not an FMOD Studio bank (no RIFF FEV header)" };

        long p = 12;
        var hdr = new byte[8];
        while (p + 8 <= fs.Length)
        {
            fs.Position = p;
            fs.ReadExactly(hdr);
            var size = BinaryPrimitives.ReadUInt32LittleEndian(hdr.AsSpan(4));
            if (hdr.AsSpan(0, 4).SequenceEqual("SND "u8))
            {
                var probe = new byte[(int)Math.Min(size, 64 + 0x3C)];
                fs.Position = p + 8;
                fs.ReadExactly(probe);
                for (var i = 0; i + 0x3C <= probe.Length; i++)
                    if (probe.AsSpan(i, 4).SequenceEqual("FSB5"u8))
                        return new FmodBank
                        {
                            Path = path, FsbOffset = p + 8 + i, _sndChunk = p,
                            FsbLength = Fsb5.DeclaredLength(probe.AsSpan(i)),
                        };
                return new FmodBank
                {
                    Path = path,
                    Problem = "its audio is encrypted or in an unknown wrapper (the SND chunk has no FSB5 header); " +
                              "this game needs its FMOD key, which is a dedicated compatibility module",
                };
            }
            p += 8 + size + (size & 1);
        }
        return new FmodBank { Path = path, Problem = null };   // metadata-only bank (e.g. Master.strings.bank)
    }

    public Fsb5 ReadFsb(bool withData = true)
    {
        if (!HasAudio) throw new InvalidOperationException(Problem ?? "this bank holds no audio");
        using var fs = File.OpenRead(Path);
        fs.Position = FsbOffset;
        var buf = new byte[withData ? FsbLength : Math.Min(FsbLength, ReadHeaderBytes(fs))];
        fs.Position = FsbOffset;
        fs.ReadExactly(buf);
        return Fsb5.Parse(buf, withData);
    }

    private long ReadHeaderBytes(FileStream fs)
    {
        var h = new byte[0x3C];
        fs.Position = FsbOffset;
        fs.ReadExactly(h);
        var baseSize = BinaryPrimitives.ReadInt32LittleEndian(h.AsSpan(4)) == 0 ? 0x34 : 0x3C;
        return baseSize + BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(12)) + BinaryPrimitives.ReadUInt32LittleEndian(h.AsSpan(16));
    }

    /// <summary>
    /// The whole file with its FSB swapped for <paramref name="fsb"/>: the SND chunk is resized,
    /// the FSB re-aligned to 32 bytes of the file, any chunk after SND moved along, and the RIFF
    /// size corrected. A loose .fsb is simply the new FSB.
    /// </summary>
    public byte[] WithFsb(byte[] fsb)
    {
        var file = File.ReadAllBytes(Path);
        if (_sndChunk < 0) return fsb;

        var sndSize = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)_sndChunk + 4));
        var sndEnd = _sndChunk + 8 + sndSize + (sndSize & 1);
        var trailingInSnd = (_sndChunk + 8 + sndSize) - (FsbOffset + FsbLength);   // bytes after the FSB inside SND
        var pad = (int)((32 - (_sndChunk + 8) % 32) % 32);

        using var o = new MemoryStream();
        o.Write(file, 0, (int)_sndChunk);
        o.Write("SND "u8);
        var newSize = (uint)(pad + fsb.Length + Math.Max(0, trailingInSnd));
        o.Write(BitConverter.GetBytes(newSize));
        o.Write(new byte[pad]);
        o.Write(fsb);
        if (trailingInSnd > 0) o.Write(file, (int)(FsbOffset + FsbLength), (int)trailingInSnd);
        if ((newSize & 1) != 0) o.WriteByte(0);
        if (sndEnd < file.Length) o.Write(file, (int)sndEnd, (int)(file.Length - sndEnd));
        var result = o.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(4), (uint)(result.Length - 8));
        PatchSoundTable(result, _sndChunk, FsbOffset, _sndChunk + 8 + pad, fsb.Length);
        return result;
    }

    /// <summary>
    /// Studio banks list where each FSB sits in an "SNDH" chunk -- a u32 header, then (offset,
    /// size) pairs in file terms -- and both FMOD and vgmstream locate the audio through it. A
    /// rebuilt FSB changes size, so its entry has to say so.
    /// </summary>
    private static void PatchSoundTable(byte[] file, long before, long oldOffset, long newOffset, long newSize)
    {
        var span = file.AsSpan(0, (int)before);
        var at = span.IndexOf("SNDH"u8);
        if (at < 0) return;
        var size = BinaryPrimitives.ReadInt32LittleEndian(span[(at + 4)..]);
        for (var e = at + 8 + 4; e + 8 <= at + 8 + size; e += 8)
            if (BinaryPrimitives.ReadUInt32LittleEndian(span[e..]) == oldOffset)
            {
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(e), (uint)newOffset);
                BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(e + 4), (uint)newSize);
                return;
            }
        throw new InvalidDataException("the bank's SNDH table has no entry for its FSB; this bank layout needs a dedicated module");
    }
}
