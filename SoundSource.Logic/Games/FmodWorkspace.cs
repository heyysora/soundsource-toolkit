using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// FMOD Studio banks and loose FSB5 files. Lists every sample by its FSB name, decodes through
/// vgmstream (which reads FSB5 Vorbis, PCM, ADPCM and the rest), and rebuilds a bank as 16-bit PCM
/// with the staged sounds swapped in -- sample order, names and loop points are kept, so the
/// bank's events still point at the same sounds.
/// </summary>
public sealed class FmodWorkspace : AudioWorkspace
{
    private readonly Dictionary<string, FmodBank> _banks = [];

    public FmodWorkspace(GameProfile profile, string root) : base(profile, root) { }

    public override void Load(Action<string> progress)
    {
        Items.Clear(); Containers.Clear(); Notes.Clear(); _banks.Clear();
        if (!Directory.Exists(Root)) throw new DirectoryNotFoundException($"The folder {Root} does not exist.");

        var files = Directory.EnumerateFiles(Root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 6 })
            .Where(f => FmodBank.IsBankFile(f) || FmodBank.IsFsbFile(f))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0) throw new InvalidDataException("No FMOD .bank or .fsb files in this folder.");

        int encrypted = 0, metadata = 0;
        var folders = new Dictionary<string, (int Count, string Codec)>();
        foreach (var file in files)
        {
            var rel = Path.GetRelativePath(Root, file);
            progress($"Reading {rel}…");
            FmodBank bank;
            try { bank = FmodBank.Locate(file); }
            catch (Exception ex) { Notes.Add($"{rel}: {ex.Message}"); continue; }

            if (!bank.HasAudio)
            {
                if (bank.Problem is null) metadata++;
                else { encrypted++; Notes.Add($"{rel}: {bank.Problem}"); Containers.Add(new AudioContainer(rel, Path.GetFileName(rel), 0, "encrypted")); }
                continue;
            }

            Fsb5 fsb;
            try { fsb = bank.ReadFsb(withData: false); }
            catch (Exception ex) { Notes.Add($"{rel}: {ex.Message}"); continue; }
            _banks[rel] = bank;
            // A game that ships one .fsb per sound (Minecraft) is browsed by folder, named by file.
            var single = fsb.Samples.Count == 1 && FmodBank.IsFsbFile(file);
            var container = rel;
            if (single)
            {
                container = Path.GetDirectoryName(rel) is { Length: > 0 } d ? d : "(top folder)";
                folders[container] = (folders.GetValueOrDefault(container).Count + 1, Fsb5.CodecName(fsb.Codec));
            }
            else
                Containers.Add(new AudioContainer(rel, Path.GetFileName(rel), fsb.Samples.Count, Fsb5.CodecName(fsb.Codec)));
            foreach (var s in fsb.Samples)
                Items.Add(new AudioItem
                {
                    Key = $"{rel}#{s.Index}",
                    Container = container,
                    File = rel,
                    Name = single ? Path.GetFileNameWithoutExtension(rel) : string.IsNullOrEmpty(s.Name) ? $"sample {s.Index}" : s.Name,
                    Id = "#" + s.Index,
                    Index = s.Index,
                    Codec = Fsb5.CodecName(fsb.Codec),
                    Channels = s.Channels,
                    SampleRate = s.SampleRate,
                    Seconds = s.Seconds,
                    Where = Path.GetFileName(rel),
                });
        }
        foreach (var (folder, (count, codec)) in folders.OrderBy(f => f.Key, StringComparer.OrdinalIgnoreCase))
            Containers.Add(new AudioContainer(folder, folder, count, codec));
        Containers.Sort((a, b) => string.Compare(a.Path, b.Path, StringComparison.OrdinalIgnoreCase));
        if (metadata > 0) Notes.Add($"{metadata} bank(s) hold only event metadata or strings, no audio.");
        if (encrypted > 0) Notes.Add($"{encrypted} bank(s) are encrypted and were skipped; they need a game-specific key module.");
    }

    public override string OriginalWav(AudioItem item)
    {
        var bank = _banks[item.File];
        var info = new FileInfo(bank.Path);
        return Cached(Key(bank.Path, info.Length, info.LastWriteTimeUtc.Ticks, item.Index),
                      temp => RunVgmstream("-s", (item.Index + 1).ToString(), "-o", temp, bank.Path));
    }

    protected override WorkspaceBuild BuildInto(IReadOnlyDictionary<string, string> staged, string outDir, Action<string> progress)
    {
        var written = new List<string>();
        var notes = new List<string>();
        int replaced = 0, failed = 0;

        foreach (var group in staged.GroupBy(kv => Find(kv.Key)!.File))
        {
            var rel = group.Key;
            var bank = _banks[rel];
            progress($"Rebuilding {rel}…");
            try
            {
                var fsb = bank.ReadFsb(withData: false);
                var byIndex = group.ToDictionary(kv => Find(kv.Key)!.Index, kv => kv.Value);

                // Every untouched sound is decoded in one vgmstream pass, then re-stored as PCM:
                // an FSB has one codec, and FMOD's Vorbis cannot be written here.
                var temp = Path.Combine(Path.GetTempPath(), "SoundSource", "fmodbuild", Guid.NewGuid().ToString("N")[..10]);
                Directory.CreateDirectory(temp);
                try
                {
                    var needOriginals = fsb.Samples.Any(s => !byIndex.ContainsKey(s.Index));
                    if (needOriginals)
                    {
                        progress($"Decoding the {fsb.Samples.Count - byIndex.Count} untouched sound(s) in {Path.GetFileName(rel)}…");
                        RunVgmstream("-S", "0", "-o", Path.Combine(temp, "?s.wav"), bank.Path);
                    }

                    long total = 0;
                    var samples = new List<Fsb5.Sample>();
                    foreach (var s in fsb.Samples)
                    {
                        WwiseWem.WavData pcm;
                        var isNew = byIndex.TryGetValue(s.Index, out var src);
                        if (isNew) pcm = ReplacementPcm(src);
                        else
                        {
                            var wav = Path.Combine(temp, $"{s.Index + 1}.wav");
                            if (!File.Exists(wav)) throw new InvalidDataException($"sample {s.Index} ({s.Name}) did not decode");
                            pcm = WwiseWem.ReadWav(File.ReadAllBytes(wav));
                        }
                        total += pcm.Pcm.Length;
                        if (total > int.MaxValue - (64L << 20))
                            throw new InvalidDataException("as 16-bit PCM this bank would pass 2 GB; split the replacements into a smaller bank or use a bank with fewer sounds");

                        var frames = (uint)(pcm.Pcm.Length / 2 / pcm.Channels);
                        var chunks = s.Chunks.Where(c => c.Type is not (Fsb5.ChunkVorbis or Fsb5.ChunkPeak or Fsb5.ChunkLoop)).ToList();
                        if (s.Loop is { } loop)
                        {
                            // A looping sound keeps looping: its own points if they still fit, the whole new sound otherwise.
                            var (start, end) = isNew || loop.End >= frames ? (0u, frames - 1) : loop;
                            chunks.Add(new Fsb5.Chunk(Fsb5.ChunkLoop, [.. BitConverter.GetBytes(start), .. BitConverter.GetBytes(end)]));
                        }
                        chunks.Add(Fsb5.PeakOf(pcm.Pcm));
                        samples.Add(new Fsb5.Sample
                        {
                            Index = s.Index, Name = s.Name, Channels = pcm.Channels, SampleRate = pcm.SampleRate,
                            SampleCount = frames, Chunks = chunks, Data = pcm.Pcm,
                        });
                        if (isNew) replaced++;
                    }

                    var newFsb = Fsb5.WritePcm16(fsb, samples);
                    var bytes = bank.WithFsb(newFsb);
                    var dest = Path.Combine(outDir, rel);
                    Directory.CreateDirectory(Path.GetDirectoryName(dest)!);
                    File.WriteAllBytes(dest, bytes);
                    written.Add(rel);
                    notes.Add($"{rel}: {byIndex.Count} replaced; stored as PCM16, {new FileInfo(bank.Path).Length / 1048576.0:0.#} MB -> {bytes.Length / 1048576.0:0.#} MB.");
                }
                finally
                {
                    try { Directory.Delete(temp, true); } catch { }
                }
            }
            catch (Exception ex)
            {
                failed += group.Count();
                notes.Add($"{rel}: not built: {ex.Message}");
            }
        }
        return new WorkspaceBuild(outDir, written, notes, replaced, failed);
    }
}
