using System.Buffers.Binary;
using System.Text.Json;
using System.Xml.Linq;

using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// A game that ships Wwise audio as loose files: .bnk banks with embedded media, and streamed
/// .wem files beside them. Names come from the SoundbanksInfo .xml/.json files Wwise writes
/// next to the banks, when the game shipped them.
///
/// A replacement is encoded in the codec the original uses -- Vorbis, PCM or IMA ADPCM -- because
/// the bank declares the codec and the game decodes what the bank says. Embedded media go through
/// the same bank rebuild Marvel Rivals uses (<see cref="BnkBuilder"/>); streamed ones are written
/// as new .wem files.
/// </summary>
public sealed class WwiseFolderWorkspace : AudioWorkspace
{
    private sealed record Source(string File, uint MediaId, bool Embedded, long Offset, int Size);
    private readonly Dictionary<string, Source> _sources = [];

    public WwiseFolderWorkspace(GameProfile profile, string root) : base(profile, root) { }

    public override void Load(Action<string> progress)
    {
        Items.Clear(); Containers.Clear(); Notes.Clear(); _sources.Clear();
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"The folder {Root} does not exist.");

        var all = Directory.EnumerateFiles(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 }).ToList();
        var banks = all.Where(f => f.EndsWith(".bnk", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        var wems = all.Where(f => f.EndsWith(".wem", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (banks.Count + wems.Count == 0) throw new InvalidDataException("No Wwise .bnk or .wem files in this folder.");
        if (all.Any(f => f.EndsWith(".pck", StringComparison.OrdinalIgnoreCase)))
            Notes.Add("This folder also has .pck file packages; the sounds inside them are not listed (they need a package module).");

        progress("Reading sound names…");
        var names = ReadNames(all);

        foreach (var bank in banks)
        {
            var rel = Path.GetRelativePath(Root, bank);
            progress($"Reading {rel}…");
            byte[] bytes;
            List<BnkBuilder.Section> sections;
            try { bytes = File.ReadAllBytes(bank); sections = BnkBuilder.ReadSections(bytes); }
            catch (Exception ex) { Notes.Add($"{rel}: {ex.Message}"); continue; }

            var didx = sections.FirstOrDefault(s => s.Tag == "DIDX");
            var data = sections.FirstOrDefault(s => s.Tag == "DATA");
            if (didx is null || data is null) { Containers.Add(new AudioContainer(rel, Path.GetFileName(rel), 0, "no embedded audio")); continue; }

            var dataStart = SectionStart(bytes, "DATA");
            var entries = BnkBuilder.ReadDidx(didx.Body);
            Containers.Add(new AudioContainer(rel, Path.GetFileName(rel), entries.Count, ""));
            foreach (var e in entries)
            {
                if (e.Offset + (long)e.Size > data.Body.Length) continue;
                var head = data.Body.AsSpan((int)e.Offset, (int)Math.Min(e.Size, 4096)).ToArray();
                var key = $"{rel}|{e.Id}";
                _sources[key] = new Source(bank, e.Id, true, dataStart + e.Offset, (int)e.Size);
                Items.Add(Item(key, rel, e.Id, names, head, e.Size, Path.GetFileName(rel)));
            }
        }

        var loose = wems.GroupBy(w => Path.GetDirectoryName(Path.GetRelativePath(Root, w)) ?? "").ToList();
        foreach (var folder in loose)
        {
            var container = string.IsNullOrEmpty(folder.Key) ? "Loose .wem" : Path.Combine(folder.Key, "(loose .wem)");
            var count = 0;
            foreach (var w in folder)
            {
                if (!uint.TryParse(Path.GetFileNameWithoutExtension(w), out var id)) continue;
                var rel = Path.GetRelativePath(Root, w);
                byte[] head;
                long size;
                try
                {
                    using var fs = File.OpenRead(w);
                    size = fs.Length;
                    head = new byte[Math.Min(4096, size)];
                    fs.ReadExactly(head);
                }
                catch { continue; }
                var key = "wem|" + rel;
                _sources[key] = new Source(w, id, false, 0, (int)size);
                Items.Add(Item(key, container, id, names, head, size, rel));
                count++;
            }
            if (count > 0) Containers.Add(new AudioContainer(container, string.IsNullOrEmpty(folder.Key) ? "Loose .wem" : folder.Key + " (loose)", count, "streamed"));
        }
        if (names.Count == 0)
            Notes.Add("No SoundbanksInfo files were found, so sounds are listed by media id.");
    }

    internal static AudioItem Item(string key, string container, uint id, Dictionary<uint, string> names, byte[] head, long size, string where)
    {
        var info = BnkBuilder.Inspect(head);
        var codec = CodecOf(info.FormatTag);
        double? seconds = null;
        try { seconds = BnkBuilder.Seconds(head); } catch { }
        if (info.FormatTag == 0x0002 && info.SampleRate > 0 && info.Channels > 0)
            seconds = size / (double)(WwiseAdpcm.BlockBytes * info.Channels) * WwiseAdpcm.SamplesPerBlock / info.SampleRate;
        return new AudioItem
        {
            Key = key, Container = container, Id = id.ToString(),
            Name = names.TryGetValue(id, out var n) ? n : $"media {id}",
            Codec = codec, Channels = info.Channels, SampleRate = (int)info.SampleRate,
            Seconds = seconds, Bytes = size, Where = where,
            CannotReplace = codec is "Vorbis" or "PCM" or "IMA ADPCM" ? null
                          : $"its codec ({codec}) has no encoder here; Vorbis, PCM and IMA ADPCM sounds can be replaced",
        };
    }

    private static string CodecOf(ushort tag) => tag switch
    {
        0xFFFF => "Vorbis",
        0x0001 or 0xFFFE => "PCM",
        0x0002 => "IMA ADPCM",
        0x3040 or 0x3041 => "Opus",
        0x0166 => "XMA2",
        0x0000 => "unknown",
        _ => $"format 0x{tag:X4}",
    };

    private static long SectionStart(byte[] bnk, string tag)
    {
        var p = 0;
        while (p + 8 <= bnk.Length)
        {
            var size = BinaryPrimitives.ReadInt32LittleEndian(bnk.AsSpan(p + 4));
            if (System.Text.Encoding.ASCII.GetString(bnk, p, 4) == tag) return p + 8;
            p += 8 + size;
        }
        return -1;
    }

    /// <summary>media id -> the source file name Wwise recorded (e.g. "SFX\Ambience\Wind.wav").</summary>
    private Dictionary<uint, string> ReadNames(List<string> files)
    {
        var names = new Dictionary<uint, string>();
        void Add(string id, string name)
        {
            if (uint.TryParse(id, out var i) && !string.IsNullOrWhiteSpace(name) && !names.ContainsKey(i))
                names[i] = Path.ChangeExtension(name.Replace('/', '\\'), null);
        }
        foreach (var x in files.Where(f => f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var fs = File.OpenRead(x);
                var buf = new byte[256];
                var n = fs.Read(buf, 0, buf.Length);
                if (!System.Text.Encoding.UTF8.GetString(buf, 0, n).Contains("SoundBanksInfo")) continue;
                fs.Position = 0;
                var doc = XDocument.Load(fs);
                foreach (var f in doc.Descendants("File"))
                    Add((string)f.Attribute("Id"), (string)f.Element("ShortName") ?? (string)f.Element("Path"));
            }
            catch { }
        }
        foreach (var j in files.Where(f => Path.GetFileName(f).Equals("SoundbanksInfo.json", StringComparison.OrdinalIgnoreCase)))
        {
            try
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(j));
                void Walk(JsonElement e)
                {
                    if (e.ValueKind == JsonValueKind.Object)
                    {
                        if (e.TryGetProperty("Id", out var id) && e.TryGetProperty("ShortName", out var sn) &&
                            (e.TryGetProperty("Language", out _) || e.TryGetProperty("Path", out _)))
                            Add(id.ToString(), sn.GetString());
                        foreach (var p in e.EnumerateObject()) Walk(p.Value);
                    }
                    else if (e.ValueKind == JsonValueKind.Array)
                        foreach (var a in e.EnumerateArray()) Walk(a);
                }
                Walk(doc.RootElement);
            }
            catch { }
        }
        return names;
    }

    private byte[] Bytes(string key)
    {
        var s = _sources[key];
        if (!s.Embedded) return File.ReadAllBytes(s.File);
        using var fs = File.OpenRead(s.File);
        fs.Position = s.Offset;
        var b = new byte[s.Size];
        fs.ReadExactly(b);
        return b;
    }

    public override string OriginalWav(AudioItem item)
    {
        var s = _sources[item.Key];
        var info = new FileInfo(s.File);
        return Cached(Key(s.File, info.Length, info.LastWriteTimeUtc.Ticks, s.MediaId, s.Offset), temp =>
        {
            var wem = temp + ".wem";
            File.WriteAllBytes(wem, Bytes(item.Key));
            try { RunVgmstream("-o", temp, wem); }
            finally { try { File.Delete(wem); } catch { } }
        });
    }

    /// <summary>The replacement, encoded the way the sound it replaces is.</summary>
    public static byte[] EncodeLike(string codec, string file)
    {
        var pcm = ReplacementPcm(file);
        return codec switch
        {
            "Vorbis" => VorbisWemEncoder.Encode(pcm),
            "PCM" => WwiseWem.Write(pcm),
            "IMA ADPCM" => WwiseAdpcm.Encode(pcm),
            _ => throw new NotSupportedException($"no encoder for {codec}"),
        };
    }

    protected override WorkspaceBuild BuildInto(IReadOnlyDictionary<string, string> staged, string outDir, Action<string> progress)
    {
        var written = new List<string>();
        var notes = new List<string>();
        int replaced = 0, failed = 0;

        var encoded = new Dictionary<string, byte[]>();
        foreach (var (key, file) in staged)
        {
            var item = Find(key)!;
            if (item.CannotReplace is not null) { failed++; notes.Add($"{item.Name}: {item.CannotReplace}"); continue; }
            progress($"Encoding {Path.GetFileName(file)} as {item.Codec}…");
            try { encoded[key] = EncodeLike(item.Codec, file); }
            catch (Exception ex) { failed++; notes.Add($"{Path.GetFileName(file)}: {ex.Message}"); }
        }

        foreach (var group in encoded.GroupBy(kv => _sources[kv.Key].File))
        {
            var src = _sources[group.First().Key];
            var rel = Path.GetRelativePath(Root, src.File);
            var dest = Path.Combine(outDir, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
            if (!src.Embedded)
            {
                File.WriteAllBytes(dest, group.First().Value);
                written.Add(rel); replaced++;
                continue;
            }
            progress($"Rebuilding {rel}…");
            var swaps = group.ToDictionary(kv => _sources[kv.Key].MediaId, kv => kv.Value);
            var result = BnkBuilder.Build(File.ReadAllBytes(src.File), swaps);
            if (result.Replaced == 0) { failed += swaps.Count; notes.Add($"{rel}: nothing replaced ({string.Join(" ", result.Notes)})"); continue; }
            File.WriteAllBytes(dest, result.Bytes);
            written.Add(rel);
            replaced += result.Replaced;
            notes.Add($"{rel}: {result.Replaced} replaced.");
        }
        return new WorkspaceBuild(outDir, written, notes, replaced, failed);
    }
}
