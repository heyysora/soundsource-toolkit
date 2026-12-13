using System.Buffers.Binary;
using System.Text.Json;
using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// Cyberpunk 2077's sound effects and music: Wwise .wem and .bnk resources inside the game's
/// REDengine archives (archive\pc\content and archive\pc\ep1, audio_*.archive).
///
/// Entries are named by the FNV-1a 64 hash of their path. Bank paths come from the bank list
/// the game ships in audio_1_general; streamed sounds live at
/// base\sound\soundbanks\media\&lt;media id&gt;.wem, so hashing every id a bank mentions names the
/// sounds that bank uses. Sounds no listed bank mentions keep their hash as their name; they
/// can still be replaced, because the game finds entries by hash.
///
/// A build is one new archive, archive\pc\mod\SoundSource_audio.archive, holding the replaced
/// .wem files (and any bank whose embedded media changed) under the same hashes. The game loads
/// archive\pc\mod by itself, so installing adds one file and changes none of the game's.
/// Replacements are written as Wwise PCM in the exact layout of the PCM sounds the game ships.
/// Voice lines (lang_*_voice.archive) are Opus packs (.opuspak) and are not covered.
/// </summary>
public sealed class CyberpunkWorkspace : AudioWorkspace
{
    public const string ModArchive = @"archive\pc\mod\SoundSource_audio.archive";
    public const string MediaPath = @"base\sound\soundbanks\media\";

    private sealed record Source(Red4Archive Archive, ulong Hash, ulong BankHash, uint MediaId, int Offset, int Size);
    private readonly Dictionary<string, Source> _sources = [];
    private readonly List<Red4Archive> _archives = [];
    private readonly Dictionary<ulong, string> _bankNames = [];

    /// <summary>A built mod archive read on top of the game's, for checking a build.</summary>
    public string Overlay { get; init; }

    public CyberpunkWorkspace(GameProfile profile, string root) : base(profile, root) { }

    public override bool ReplacesShippedFiles => false;

    private string OodleDll => Path.Combine(Root, "bin", "x64", "oo2ext_7_win64.dll");

    public override void Load(Action<string> progress)
    {
        Items.Clear(); Containers.Clear(); Notes.Clear(); _sources.Clear();
        foreach (var a in _archives) a.Dispose();
        _archives.Clear(); _bankNames.Clear();

        var files = new[] { @"archive\pc\content", @"archive\pc\ep1" }
            .Select(d => Path.Combine(Root, d))
            .Where(Directory.Exists)
            .SelectMany(d => Directory.EnumerateFiles(d, "audio_*.archive").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
            .ToList();
        if (files.Count == 0) throw new InvalidDataException(@"No archive\pc\content\audio_*.archive files: is this the Cyberpunk 2077 folder?");
        if (Overlay is not null) files.Add(Overlay);

        // Later archives win for the same hash (ep1 over the base game, a mod over both).
        var wems = new Dictionary<ulong, (Red4Archive A, byte[] Head)>();
        var banks = new Dictionary<ulong, Red4Archive>();
        var lists = new List<(Red4Archive A, ulong H)>();
        foreach (var f in files)
        {
            progress($"Reading {Path.GetFileName(f)}…");
            var a = new Red4Archive(f);
            _archives.Add(a);
            foreach (var h in a.Entries.Keys)
            {
                var head = a.Peek(h, 4096);
                if (head.Length >= 12 && head.AsSpan(0, 4).SequenceEqual("RIFF"u8) && head.AsSpan(8, 4).SequenceEqual("WAVE"u8)) wems[h] = (a, head);
                else if (head.Length >= 4 && head.AsSpan(0, 4).SequenceEqual("BKHD"u8)) banks[h] = a;
                else if (head.Length > 0 && head[0] == (byte)'[' && a.SizeOf(h) < 16 << 20) lists.Add((a, h));
            }
        }

        progress("Reading the bank list…");
        foreach (var (a, h) in lists)
        {
            try
            {
                using var doc = JsonDocument.Parse(a.Read(h, OodleDll));
                foreach (var b in doc.RootElement.EnumerateArray())
                    if (b.TryGetProperty("ResourcePath", out var rp) && b.TryGetProperty("Name", out var n))
                        _bankNames[Red4Archive.PathHash(rp.GetString() ?? "")] = n.GetString() ?? "";
            }
            catch { }
        }
        if (_bankNames.Count == 0) Notes.Add("The game's bank list was not found, so sounds are listed by hash.");

        // Name streamed sounds by the media ids their banks mention.
        var owner = new Dictionary<ulong, (string Bank, uint Id)>();
        var bankItems = new List<AudioItem>();
        var banksRead = 0;
        foreach (var (bh, a) in banks.OrderBy(b => _bankNames.GetValueOrDefault(b.Key) ?? "~", StringComparer.OrdinalIgnoreCase))
        {
            var bankName = _bankNames.TryGetValue(bh, out var bn) ? bn : $"bank {bh:x16}";
            byte[] bytes;
            List<BnkBuilder.Section> sections;
            try { bytes = a.Read(bh, OodleDll); sections = BnkBuilder.ReadSections(bytes); }
            catch { continue; }
            banksRead++;
            if (banksRead % 25 == 0) progress($"Reading banks… {banksRead:N0}");
            var hirc = sections.FirstOrDefault(s => s.Tag == "HIRC");
            var didx = sections.FirstOrDefault(s => s.Tag == "DIDX");
            if (hirc is not null)
            {
                var body = hirc.Body;
                var seen = new HashSet<uint>();
                for (var k = 0; k + 4 <= body.Length; k++)
                {
                    var id = BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(k));
                    if (id < 1000 || !seen.Add(id)) continue;
                    var wh = Red4Archive.PathHash(MediaPath + id + ".wem");
                    if (wems.ContainsKey(wh) && !owner.ContainsKey(wh)) owner[wh] = (bankName, id);
                }
            }
            if (didx is not null && sections.FirstOrDefault(s => s.Tag == "DATA") is { } data)
            {
                var dataStart = SectionStart(bytes, "DATA");
                foreach (var e in BnkBuilder.ReadDidx(didx.Body))
                {
                    if (e.Offset + (long)e.Size > data.Body.Length) continue;
                    var head = data.Body.AsSpan((int)e.Offset, (int)Math.Min(e.Size, 4096)).ToArray();
                    var key = $"cpb|{bh:x16}|{e.Id}";
                    _sources[key] = new Source(a, bh, bh, e.Id, (int)(dataStart + e.Offset), (int)e.Size);
                    bankItems.Add(Make(key, bankName + " (in bank)", e.Id.ToString(), e.Id.ToString(), head, e.Size, bankName + ".bnk"));
                }
            }
        }

        foreach (var (h, (a, head)) in wems)
        {
            var key = $"cp|{h:x16}";
            var named = owner.TryGetValue(h, out var o);
            _sources[key] = new Source(a, h, 0, named ? o.Id : 0, 0, (int)a.SizeOf(h));
            Items.Add(Make(key, named ? o.Bank : "(not in a listed bank)",
                           named ? o.Id.ToString() : $"sound {h:x16}", named ? o.Id.ToString() : $"h{h:x16}",
                           head, a.SizeOf(h), Path.GetFileName(a.Path)));
        }
        Items.Sort((x, y) => string.Compare(x.Container, y.Container, StringComparison.OrdinalIgnoreCase) is var c && c != 0 ? c
                             : string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase));
        Items.AddRange(bankItems);
        foreach (var g in Items.GroupBy(i => i.Container))
            Containers.Add(new AudioContainer(g.Key, g.Key, g.Count(), g.Key.EndsWith("(in bank)") ? "embedded in the bank" : "streamed"));
        Notes.Add($"{owner.Count:N0} of {wems.Count:N0} streamed sounds are named by their bank; the rest are listed by hash.");
        Notes.Add("Voice lines (lang_*_voice.archive) are Opus packs and are not listed.");
    }

    private static AudioItem Make(string key, string container, string name, string id, byte[] head, long size, string where)
    {
        var info = BnkBuilder.Inspect(head);
        double? seconds = null;
        try { seconds = BnkBuilder.Seconds(head); } catch { }
        return new AudioItem
        {
            Key = key, Container = container, Name = name, Id = id,
            Codec = info.Codec, Channels = info.Channels, SampleRate = (int)info.SampleRate,
            Seconds = seconds, Bytes = size, Where = where,
        };
    }

    private static int SectionStart(byte[] bnk, string tag)
    {
        var o = 0;
        while (o + 8 <= bnk.Length)
        {
            var len = BinaryPrimitives.ReadInt32LittleEndian(bnk.AsSpan(o + 4));
            if (System.Text.Encoding.ASCII.GetString(bnk, o, 4) == tag) return o + 8;
            o += 8 + len;
        }
        throw new InvalidDataException("no " + tag + " section");
    }

    private byte[] Bytes(Source s)
    {
        if (s.BankHash == 0) return s.Archive.Read(s.Hash, OodleDll);
        var bank = s.Archive.Read(s.BankHash, OodleDll);
        return bank.AsSpan(s.Offset, s.Size).ToArray();
    }

    public override string OriginalWav(AudioItem item)
    {
        var s = _sources[item.Key];
        var info = new FileInfo(s.Archive.Path);
        return Cached(Key(s.Archive.Path, info.Length, info.LastWriteTimeUtc.Ticks, s.Hash, s.MediaId), temp =>
        {
            var wem = temp + ".wem";
            File.WriteAllBytes(wem, Bytes(s));
            try { RunVgmstream("-o", temp, wem); }
            finally { try { File.Delete(wem); } catch { } }
        });
    }

    /// <summary>Wwise PCM, laid out exactly like the PCM .wem files Cyberpunk ships.</summary>
    public static byte[] PcmWem(WwiseWem.WavData w)
    {
        if (w.Bits != 16) throw new NotSupportedException("16-bit PCM only");
        int ch = w.Channels, align = ch * 2;
        uint mask = ch switch { 1 => 0x4, 2 => 0x3, 4 => 0x33, 6 => 0x3F, 8 => 0x63F, _ => 0 };
        var config = (uint)ch | (mask == 0 ? 0u : 1u << 8) | (mask << 12);
        var ms = new MemoryStream();
        var bw = new BinaryWriter(ms);
        void Tag(string t) => bw.Write(System.Text.Encoding.ASCII.GetBytes(t));
        Tag("RIFF"); bw.Write(0u); Tag("WAVE");
        Tag("fmt "); bw.Write(24u);
        bw.Write((ushort)0xFFFE); bw.Write((ushort)ch); bw.Write((uint)w.SampleRate); bw.Write((uint)(w.SampleRate * align));
        bw.Write((ushort)align); bw.Write((ushort)16); bw.Write((ushort)6); bw.Write((ushort)0); bw.Write(config);
        Tag("hash"); bw.Write(16u); bw.Write(System.Security.Cryptography.MD5.HashData(w.Pcm));
        Tag("junk"); bw.Write(12u); bw.Write(new byte[12]);
        Tag("data"); bw.Write((uint)w.Pcm.Length); bw.Write(w.Pcm);
        if ((w.Pcm.Length & 1) != 0) bw.Write((byte)0);
        bw.Flush();
        var b = ms.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), (uint)(b.Length - 8));
        return b;
    }

    protected override WorkspaceBuild BuildInto(IReadOnlyDictionary<string, string> staged, string outDir, Action<string> progress)
    {
        var notes = new List<string>();
        int replaced = 0, failed = 0;
        var entries = new Dictionary<ulong, byte[]>();
        var bankSwaps = new Dictionary<ulong, Dictionary<uint, byte[]>>();
        foreach (var (key, file) in staged)
        {
            var s = _sources[key];
            progress($"Encoding {Path.GetFileName(file)}…");
            byte[] wem;
            try { wem = PcmWem(ReplacementPcm(file)); }
            catch (Exception ex) { failed++; notes.Add($"{Path.GetFileName(file)}: {ex.Message}"); continue; }
            if (s.BankHash == 0) { entries[s.Hash] = wem; replaced++; }
            else
            {
                if (!bankSwaps.TryGetValue(s.BankHash, out var swaps)) bankSwaps[s.BankHash] = swaps = [];
                swaps[s.MediaId] = wem;
            }
        }
        foreach (var (bh, swaps) in bankSwaps)
        {
            var a = _sources.Values.First(v => v.BankHash == bh).Archive;
            progress($"Rebuilding {_bankNames.GetValueOrDefault(bh) ?? bh.ToString("x16")}.bnk…");
            var result = BnkBuilder.Build(a.Read(bh, OodleDll), swaps);
            if (result.Replaced == 0) { failed += swaps.Count; notes.Add($"{_bankNames.GetValueOrDefault(bh)}: nothing replaced"); continue; }
            entries[bh] = result.Bytes;
            replaced += result.Replaced;
        }
        var written = new List<string>();
        if (entries.Count > 0)
        {
            progress("Writing the mod archive…");
            Red4Archive.Write(Path.Combine(outDir, ModArchive), entries);
            written.Add(ModArchive);
            notes.Add(@"Installs as archive\pc\mod\SoundSource_audio.archive; the game's own files are not changed.");
        }
        return new WorkspaceBuild(outDir, written, notes, replaced, failed);
    }

    public override AudioWorkspace OpenBuilt(string outDir) =>
        new CyberpunkWorkspace(Profile, Root) { Overlay = Path.Combine(outDir, ModArchive) };
}
