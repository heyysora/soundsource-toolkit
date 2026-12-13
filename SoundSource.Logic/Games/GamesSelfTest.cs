using SoundSource.Core;
using System.Buffers.Binary;
using System.Text;

namespace SoundSource.Games;

/// <summary>
/// The game layer's checks. <see cref="Run"/> needs no game: it builds FMOD banks and Wwise banks
/// of its own and checks every step through vgmstream, an independent reader. <see cref="RealGame"/>
/// does the same against an installed game's own files, building into a temporary folder and never
/// touching the install.
/// </summary>
public static class GamesSelfTest
{
    private static int _fails;
    private static void Check(string what, bool ok, string detail = null)
    {
        _out($"  {(ok ? "ok  " : "FAIL")}  {what}" + (detail is null ? "" : $"   {detail}"));
        if (!ok) _fails++;
    }

    private static int Done()
    {
        Console.WriteLine();
        Console.WriteLine(_fails == 0 ? "ALL CHECKS PASSED" : $"{_fails} CHECK(S) FAILED");
        return _fails == 0 ? 0 : 1;
    }

    /// <summary>SoundSource --games</summary>
    public static int List()
    {
        foreach (var p in GameRegistry.All)
        {
            var found = p.DetectInstall();
            Console.WriteLine($"{p.Name}  [{p.EngineLabel}, {p.SupportLabel}]  id={p.Id}");
            Console.WriteLine($"    {p.Summary}");
            Console.WriteLine($"    can: {string.Join(", ", p.CapabilityNames())}");
            if (!p.IsGeneric) Console.WriteLine($"    install: {found ?? "not found"}");
        }
        return 0;
    }

    /// <summary>SoundSource --inspect &lt;folder&gt;</summary>
    public static int Inspect(string folder)
    {
        var r = GameDetect.Inspect(folder);
        Console.WriteLine(r.Text);
        Console.WriteLine(r.SuggestedProfileId is null ? "No module fits." : $"Suggested profile: {GameRegistry.Find(r.SuggestedProfileId)?.Name}");
        return r.Workable ? 0 : 1;
    }

    /// <summary>SoundSource --folderlist &lt;profile&gt; &lt;folder&gt; [container]</summary>
    public static int FolderList(string profileId, string folder, string container)
    {
        var profile = GameRegistry.Find(profileId);
        if (profile is null || profile.IsMarvelRivals) { Console.WriteLine("Unknown folder profile: " + profileId); return 2; }
        var ws = AudioWorkspace.Open(profile, folder);
        ws.Load(_ => { });
        foreach (var n in ws.Notes) Console.WriteLine("note: " + n);
        foreach (var i in ws.In(container))
            Console.WriteLine($"{i.Key}\t{i.Name}\t{i.Length}\t{i.Format}{(i.CannotReplace is null ? "" : "\t(cannot replace)")}");
        return 0;
    }

    /// <summary>SoundSource --folderbuild &lt;profile&gt; &lt;folder&gt; &lt;out&gt; key=audio ...</summary>
    public static int FolderBuild(string profileId, string folder, string outDir, List<string> pairs)
    {
        var profile = GameRegistry.Find(profileId);
        if (profile is null || profile.IsMarvelRivals) { Console.WriteLine("Unknown folder profile: " + profileId); return 2; }
        var ws = AudioWorkspace.Open(profile, folder);
        ws.Load(Console.WriteLine);
        var staged = new Dictionary<string, string>();
        foreach (var p in pairs)
        {
            var eq = p.LastIndexOf('=');
            if (eq <= 0) { Console.WriteLine($"Expected key=file, got {p}"); return 2; }
            staged[p[..eq]] = p[(eq + 1)..];
        }
        var r = ws.Build(staged, outDir, Console.WriteLine);
        Console.WriteLine(r.Summary);
        foreach (var n in r.Notes) Console.WriteLine("  " + n);
        return r.Failed == 0 ? 0 : 1;
    }

    // ---- synthetic audio -------------------------------------------------------------------------

    private static WwiseWem.WavData Tone(int rate, int channels, double seconds, double hz)
    {
        var frames = (int)(rate * seconds);
        var pcm = new byte[frames * channels * 2];
        for (var f = 0; f < frames; f++)
            for (var c = 0; c < channels; c++)
            {
                var v = (short)(Math.Sin(2 * Math.PI * hz * (c + 1) * f / rate) * 12000);
                BinaryPrimitives.WriteInt16LittleEndian(pcm.AsSpan((f * channels + c) * 2), v);
            }
        return new WwiseWem.WavData(rate, (short)channels, 16, pcm);
    }

    private static byte[] Wav(WwiseWem.WavData d)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write("RIFF"u8); w.Write(36 + d.Pcm.Length); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write(d.Channels); w.Write(d.SampleRate);
        w.Write(d.SampleRate * d.Channels * 2); w.Write((short)(d.Channels * 2)); w.Write((short)16);
        w.Write("data"u8); w.Write(d.Pcm.Length); w.Write(d.Pcm);
        return ms.ToArray();
    }

    private static double Snr(byte[] reference, byte[] test)
    {
        var n = Math.Min(reference.Length, test.Length) / 2;
        double sig = 0, noise = 0;
        for (var i = 0; i < n; i++)
        {
            double a = BinaryPrimitives.ReadInt16LittleEndian(reference.AsSpan(i * 2));
            double b = BinaryPrimitives.ReadInt16LittleEndian(test.AsSpan(i * 2));
            sig += a * a; noise += (a - b) * (a - b);
        }
        return noise == 0 ? 999 : 10 * Math.Log10(sig / noise);
    }

    /// <summary>A minimal FMOD Studio bank: FMT and LIST chunks before a padded SND chunk.</summary>
    private static byte[] FevBank(byte[] fsb, int padBefore)
    {
        var ms = new MemoryStream();
        ms.Write("RIFF"u8); ms.Write(new byte[4]); ms.Write("FEV "u8);
        ms.Write("FMT "u8); ms.Write(BitConverter.GetBytes(8)); ms.Write(new byte[8]);
        ms.Write("LIST"u8); ms.Write(BitConverter.GetBytes(4 + padBefore)); ms.Write("PROJ"u8); ms.Write(new byte[padBefore]);
        if ((padBefore & 1) != 0) ms.WriteByte(0);   // RIFF pads an odd chunk to even
        var sndAt = ms.Length + 8;
        var pad = (int)((32 - sndAt % 32) % 32);
        ms.Write("SND "u8); ms.Write(BitConverter.GetBytes(pad + fsb.Length)); ms.Write(new byte[pad]); ms.Write(fsb);
        var b = ms.ToArray();
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(4), b.Length - 8);
        return b;
    }

    private static byte[] WwiseBank(params (uint Id, byte[] Wem)[] media)
    {
        var didx = new MemoryStream();
        var data = new MemoryStream();
        foreach (var (id, wem) in media)
        {
            while (data.Length % 16 != 0) data.WriteByte(0);
            didx.Write(BitConverter.GetBytes(id)); didx.Write(BitConverter.GetBytes((uint)data.Length)); didx.Write(BitConverter.GetBytes((uint)wem.Length));
            data.Write(wem);
        }
        var ms = new MemoryStream();
        void Section(string tag, byte[] body) { ms.Write(Encoding.ASCII.GetBytes(tag)); ms.Write(BitConverter.GetBytes(body.Length)); ms.Write(body); }
        Section("BKHD", [.. BitConverter.GetBytes(113u), .. BitConverter.GetBytes(12345u), .. new byte[8]]);
        Section("DIDX", didx.ToArray());
        Section("DATA", data.ToArray());
        return ms.ToArray();
    }

    private static byte[] Decode(string file, int subsong = 0)
    {
        var outWav = Path.Combine(Path.GetTempPath(), "ss-dec-" + Guid.NewGuid().ToString("N")[..8] + ".wav");
        var psi = new System.Diagnostics.ProcessStartInfo(AudioDecode.VgmstreamPath ?? Bundled.EnsureVgmstream(out _))
        { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        psi.ArgumentList.Add(AudioDecode.NoLoop);
        if (subsong > 0) { psi.ArgumentList.Add("-s"); psi.ArgumentList.Add(subsong.ToString()); }
        psi.ArgumentList.Add("-o"); psi.ArgumentList.Add(outWav); psi.ArgumentList.Add(file);
        using (var p = System.Diagnostics.Process.Start(psi)!) { p.StandardOutput.ReadToEnd(); p.StandardError.ReadToEnd(); p.WaitForExit(); }
        if (!File.Exists(outWav)) return [];
        var pcm = WwiseWem.ReadWav(File.ReadAllBytes(outWav)).Pcm;
        File.Delete(outWav);
        return pcm;
    }

    /// <summary>SoundSource --gametest</summary>
    public static int Run()
    {
        _fails = 0;
        var dir = Path.Combine(Path.GetTempPath(), "ss-games-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(dir);
        Bundled.EnsureVgmstream(out _);
        try
        {
            Console.WriteLine("profiles:");
            var ids = GameRegistry.All.Select(p => p.Id).ToList();
            Check("every profile id is unique", ids.Distinct().Count() == ids.Count);
            Check("Marvel Rivals is the default and keeps every capability",
                  GameRegistry.Default.IsMarvelRivals && GameRegistry.Default.Can(Capability.ModMerge | Capability.VoiceLines | Capability.Install));
            Check("both engines have a generic folder profile",
                  GameRegistry.Find(GameRegistry.AnyFmodId)?.Engine == AudioEngine.Fmod && GameRegistry.Find(GameRegistry.AnyWwiseId)?.Engine == AudioEngine.Wwise);
            Check("no profile but Rivals claims full support",
                  GameRegistry.All.Where(p => p.Support == SupportLevel.Full).All(p => p.IsMarvelRivals));

            Console.WriteLine("FSB5:");
            var a = Tone(44100, 1, 0.5, 440);
            var b = Tone(48000, 2, 0.3, 220);
            var c = Tone(32000, 1, 0.2, 660);
            var template = new Fsb5();
            var samples = new List<Fsb5.Sample>
            {
                new() { Index = 0, Name = "ui_click", Channels = 1, SampleRate = 44100, SampleCount = (uint)(a.Pcm.Length / 2), Data = a.Pcm },
                new() { Index = 1, Name = "music_loop", Channels = 2, SampleRate = 48000, SampleCount = (uint)(b.Pcm.Length / 4), Data = b.Pcm,
                        Chunks = [new Fsb5.Chunk(Fsb5.ChunkLoop, [.. BitConverter.GetBytes(100u), .. BitConverter.GetBytes(9000u)])] },
                new() { Index = 2, Name = "odd_rate", Channels = 1, SampleRate = 12345, SampleCount = (uint)(c.Pcm.Length / 2), Data = c.Pcm },
            };
            var fsb = Fsb5.WritePcm16(template, samples);
            var parsed = Fsb5.Parse(fsb);
            Check("writes and reads back three samples", parsed.Samples.Count == 3 && parsed.Codec == Fsb5.CodecPcm16);
            Check("names survive", parsed.Samples.Select(s => s.Name).SequenceEqual(["ui_click", "music_loop", "odd_rate"]));
            Check("rates and channels survive, including a rate outside FMOD's table",
                  parsed.Samples[0].SampleRate == 44100 && parsed.Samples[1].Channels == 2 && parsed.Samples[2].SampleRate == 12345,
                  string.Join(",", parsed.Samples.Select(s => $"{s.SampleRate}/{s.Channels}")));
            Check("the loop survives", parsed.Samples[1].Loop == (100u, 9000u));
            Check("sample data is byte-exact", parsed.Samples[1].Data.AsSpan(0, b.Pcm.Length).SequenceEqual(b.Pcm));

            var bankPath = Path.Combine(dir, "fmod", "Test.bank");
            Directory.CreateDirectory(Path.GetDirectoryName(bankPath)!);
            File.WriteAllBytes(bankPath, FevBank(fsb, 5));
            var located = FmodBank.Locate(bankPath);
            Check("finds the FSB inside a .bank, 32-byte aligned", located.HasAudio && located.FsbOffset % 32 == 0, located.FsbOffset.ToString());
            Check("swapping the FSB keeps it 32-byte aligned and the RIFF size right",
                  FmodBank.Locate(bankPath) is var lb && lb.WithFsb(fsb) is var again && again.AsSpan().SequenceEqual(File.ReadAllBytes(bankPath)));
            File.Delete(bankPath);
            // vgmstream checks a real bank's metadata chunks, which this stub does not carry, so the
            // decode checks read the same FSB as a loose .fsb; real banks are covered by --gamecheck.
            bankPath = Path.Combine(dir, "fmod", "Test.fsb");
            File.WriteAllBytes(bankPath, fsb);
            File.WriteAllBytes(Path.Combine(dir, "fmod", "Wrapped.bank"), FevBank(fsb, 5));
            Check("vgmstream reads sample 2 as written", Decode(bankPath, 2).AsSpan().SequenceEqual(b.Pcm));
            Check("vgmstream reads the odd-rate sample as written", Decode(bankPath, 3).AsSpan().SequenceEqual(c.Pcm));

            File.WriteAllBytes(Path.Combine(dir, "fmod", "Master.strings.bank"), [.. "RIFF"u8, .. BitConverter.GetBytes(4), .. "FEV "u8]);
            File.WriteAllBytes(Path.Combine(dir, "fmod", "Locked.bank"), FevBank(new byte[200], 0));
            var detect = GameDetect.Inspect(Path.Combine(dir, "fmod"));
            Check("the detector suggests the FMOD folder profile", detect.SuggestedProfileId == GameRegistry.AnyFmodId);
            Check("and says one bank is encrypted", detect.Text.Contains("1 encrypted"), detect.Lines.ElementAtOrDefault(1));

            Console.WriteLine("FMOD workspace:");
            var fw = AudioWorkspace.Open(GameRegistry.Find(GameRegistry.AnyFmodId), Path.Combine(dir, "fmod"));
            fw.Load(_ => { });
            Check("lists the named sounds of the .fsb and the .bank", fw.Items.Count == 6 && fw.In("Test.fsb").First().Name == "ui_click", string.Join(" / ", fw.Notes));
            Check("reports the encrypted bank rather than failing", fw.Notes.Any(n => n.Contains("Locked.bank")));
            var fsbItems = fw.In("Test.fsb").ToList();
            var orig = fw.OriginalWav(fsbItems[0]);
            Check("previews an original", WwiseWem.ReadWav(File.ReadAllBytes(orig)).Pcm.AsSpan().SequenceEqual(a.Pcm));
            var newSound = Tone(22050, 1, 0.4, 330);
            var srcWav = Path.Combine(dir, "replacement.wav");
            File.WriteAllBytes(srcWav, Wav(newSound));
            var outDir = Path.Combine(dir, "fmod-out");
            var build = fw.Build(new Dictionary<string, string> { [fsbItems[1].Key] = srcWav }, outDir, _ => { });
            Check("builds one bank with one replacement", build.Replaced == 1 && build.Failed == 0 && build.Written.Count == 1, build.Summary);
            var built = Path.Combine(outDir, "Test.fsb");
            var rebuilt = FmodBank.Locate(built).ReadFsb();
            Check("the rebuilt bank keeps order and names", rebuilt.Samples.Select(s => s.Name).SequenceEqual(["ui_click", "music_loop", "odd_rate"]));
            Check("the replaced sample is the new sound", Decode(built, 2).AsSpan().SequenceEqual(newSound.Pcm));
            Check("the untouched samples are unchanged", Decode(built, 1).AsSpan().SequenceEqual(a.Pcm) && Decode(built, 3).AsSpan().SequenceEqual(c.Pcm));
            Check("a looping sound still loops, over the new sound", rebuilt.Samples[1].Loop == (0u, (uint)(newSound.Pcm.Length / 2 - 1)));

            Console.WriteLine("Wwise:");
            var tone = Tone(44100, 2, 0.5, 300);
            var adpcm = WwiseAdpcm.Encode(tone);
            var adpcmFile = Path.Combine(dir, "adpcm.wem");
            File.WriteAllBytes(adpcmFile, adpcm);
            var adpcmBack = Decode(adpcmFile);
            var snr = Snr(tone.Pcm, adpcmBack);
            Check("IMA ADPCM decodes through vgmstream close to the source", snr > 25 && adpcmBack.Length >= tone.Pcm.Length, $"{snr:0.0} dB");
            Check("and is recognised as IMA ADPCM", BnkBuilder.Inspect(adpcm).FormatTag == 0x0002);

            var wdir = Path.Combine(dir, "wwise");
            Directory.CreateDirectory(Path.Combine(wdir, "English(US)"));
            var vorbis = VorbisWemEncoder.Encode(Tone(48000, 1, 0.4, 500));
            File.WriteAllBytes(Path.Combine(wdir, "Sfx.bnk"), WwiseBank((111, WwiseWem.Write(Tone(44100, 1, 0.2, 440))), (222, adpcm), (333, vorbis)));
            File.WriteAllBytes(Path.Combine(wdir, "English(US)", "444.wem"), WwiseAdpcm.Encode(Tone(22050, 1, 0.3, 200)));
            File.WriteAllText(Path.Combine(wdir, "Sfx.xml"),
                "<?xml version=\"1.0\"?><SoundBanksInfo><SoundBanks><SoundBank><IncludedMemoryFiles>" +
                "<File Id=\"111\"><ShortName>UI\\click.wav</ShortName></File></IncludedMemoryFiles></SoundBank></SoundBanks></SoundBanksInfo>");
            var ww = AudioWorkspace.Open(GameRegistry.Find(GameRegistry.AnyWwiseId), wdir);
            ww.Load(_ => { });
            Check("lists three embedded sounds and one streamed", ww.Items.Count == 4, ww.Items.Count.ToString());
            Check("names come from SoundbanksInfo", ww.Items.Any(i => i.Name == @"UI\click"));
            Check("codecs are read from each sound", string.Join(",", ww.Items.Select(i => i.Codec)) == "PCM,IMA ADPCM,Vorbis,IMA ADPCM",
                  string.Join(",", ww.Items.Select(i => i.Codec)));
            Check("previews an embedded ADPCM original", Snr(tone.Pcm, WwiseWem.ReadWav(File.ReadAllBytes(ww.OriginalWav(ww.Items[1]))).Pcm) > 25);

            var wout = Path.Combine(dir, "wwise-out");
            var staged = new Dictionary<string, string> { [ww.Items[1].Key] = srcWav, [ww.Items[2].Key] = srcWav, [ww.Items[3].Key] = srcWav };
            var wb = ww.Build(staged, wout, _ => { });
            Check("builds the bank and the loose wem", wb.Replaced == 3 && wb.Written.Count == 2, wb.Summary + " " + string.Join(" | ", wb.Notes));
            var rebuiltBank = File.ReadAllBytes(Path.Combine(wout, "Sfx.bnk"));
            var entries = BnkBuilder.ReadDidx(BnkBuilder.ReadSections(rebuiltBank).First(s => s.Tag == "DIDX").Body);
            Check("the rebuilt bank keeps all three media ids", entries.Select(e => e.Id).SequenceEqual([111u, 222u, 333u]));
            var w2 = AudioWorkspace.Open(GameRegistry.Find(GameRegistry.AnyWwiseId), wout);
            w2.Load(_ => { });
            Check("each replacement kept its sound's codec", string.Join(",", w2.Items.Select(i => i.Codec)) == "PCM,IMA ADPCM,Vorbis,IMA ADPCM",
                  string.Join(",", w2.Items.Select(i => i.Codec)));
            var back = WwiseWem.ReadWav(File.ReadAllBytes(w2.OriginalWav(w2.Items.First(i => i.Id == "222")))).Pcm;
            Check("the replaced ADPCM sound decodes as the new sound", Snr(newSound.Pcm, back) > 20, $"{Snr(newSound.Pcm, back):0.0} dB");

            Console.WriteLine("projects and install:");
            var proj = new FolderProject { Game = "x", Folder = wdir, Staged = new() { ["k"] = srcWav } };
            var pp = Path.Combine(dir, "p.json");
            proj.Save(pp);
            Check("a folder project saves and loads", FolderProject.Load(pp)?.Staged["k"] == srcWav);

            var fakeGame = Path.Combine(dir, "game");
            Directory.CreateDirectory(fakeGame);
            File.Copy(Path.Combine(wdir, "Sfx.bnk"), Path.Combine(fakeGame, "Sfx.bnk"));
            var gameId = "selftest-" + Guid.NewGuid().ToString("N")[..6];
            try
            {
                var vanilla = File.ReadAllBytes(Path.Combine(fakeGame, "Sfx.bnk"));
                FolderInstall.Install(gameId, wout, fakeGame);
                Check("install copies the build over the game", File.ReadAllBytes(Path.Combine(fakeGame, "Sfx.bnk")).SequenceEqual(rebuiltBank));
                FolderInstall.Install(gameId, wout, fakeGame);
                FolderInstall.Restore(gameId, fakeGame);
                Check("restore brings back the shipped file, even after installing twice",
                      File.ReadAllBytes(Path.Combine(fakeGame, "Sfx.bnk")).SequenceEqual(vanilla));
            }
            finally { try { Directory.Delete(FolderInstall.BackupDir(gameId), true); } catch { } }

            Console.WriteLine("Vorbis timing:");
            {
                var imp = new byte[44100 * 2];
                for (var i = 8000; i < 8400; i++)
                    BinaryPrimitives.WriteInt16LittleEndian(imp.AsSpan(i * 2), (short)(12000 * Math.Sin(2 * Math.PI * 700 * (i - 8000) / 44100.0) * Math.Sin(Math.PI * (i - 8000) / 400)));
                var lead = new byte[600];
                for (var i = 0; i < 300; i++) BinaryPrimitives.WriteInt16LittleEndian(lead.AsSpan(i * 2), (short)(8000 * Math.Sin(2 * Math.PI * 500 * i / 44100.0)));
                lead.CopyTo(imp, 0);
                var wp = Path.Combine(dir, "imp.wem");
                File.WriteAllBytes(wp, VorbisWemEncoder.Encode(new WwiseWem.WavData(44100, 1, 16, imp)));
                var impBack = Decode(wp);
                static int Peak(byte[] pcm, int from) { var best = from; for (var i = from; i < pcm.Length / 2; i++) if (Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(i * 2))) > Math.Abs((int)BinaryPrimitives.ReadInt16LittleEndian(pcm.AsSpan(best * 2)))) best = i; return best; }
                Check("a Vorbis replacement starts on time (no lost lead-in)", Math.Abs(Peak(impBack, 4000) - Peak(imp, 4000)) <= 2 && impBack.Length == imp.Length,
                      $"peak moved {Peak(impBack, 4000) - Peak(imp, 4000)} samples");
                Check("and keeps its first samples", Snr(lead, impBack.AsSpan(0, 600).ToArray()) > 10, $"{Snr(lead, impBack.AsSpan(0, 600).ToArray()):0.0} dB");
            }

            Console.WriteLine("REDengine archives (Cyberpunk 2077):");
            {
                Check("path hash is FNV-1a 64 of the lower-case path",
                      Red4Archive.PathHash("a") == 0xaf63dc4c8601ec8cUL && Red4Archive.PathHash(@"BASE\Sound\X.wem") == Red4Archive.PathHash(@"base\sound\x.wem"));
                Check("index checksum is CRC-64/XZ", Red4Archive.Crc64Xz("123456789"u8) == 0x995DC9BBDF1939FAUL);
                var pcmWem = CyberpunkWorkspace.PcmWem(b);
                var arcEntries = new Dictionary<ulong, byte[]>
                {
                    [Red4Archive.PathHash(CyberpunkWorkspace.MediaPath + "123.wem")] = pcmWem,
                    [Red4Archive.PathHash(@"base\sound\soundbanks\test.bnk")] = [1, 2, 3, 4, 5],
                };
                var ap = Path.Combine(dir, "cpbuild", CyberpunkWorkspace.ModArchive);
                Red4Archive.Write(ap, arcEntries);
                using (var ra = new Red4Archive(ap))
                    Check("a mod archive written here reads back entry for entry", arcEntries.All(kv => ra.Has(kv.Key) && ra.Read(kv.Key).AsSpan().SequenceEqual(kv.Value)));
                var bytes = File.ReadAllBytes(ap);
                var indexAt = (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(8));
                var indexSize = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(16));
                Check("its header, alignment and index checksum are what the game's own archives carry",
                      indexAt % 4096 == 0 && bytes.Length % 4096 == 0 && (long)BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(32)) == bytes.Length &&
                      BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan((int)indexAt + 8)) == Red4Archive.Crc64Xz(bytes.AsSpan((int)indexAt + 16, indexSize - 16)));
                var wemFile = Path.Combine(dir, "cp.wem");
                File.WriteAllBytes(wemFile, pcmWem);
                Check("a replacement in Cyberpunk's PCM layout decodes exactly", Decode(wemFile).AsSpan().SequenceEqual(b.Pcm));

                // An install that adds a file instead of replacing one, and its restore.
                var addGame = Path.Combine(dir, "cpgame");
                Directory.CreateDirectory(addGame);
                var addId = "selftest-add-" + Guid.NewGuid().ToString("N")[..6];
                try
                {
                    FolderInstall.Install(addId, Path.Combine(dir, "cpbuild"), addGame);
                    Check("installing a mod archive adds it to the game", File.Exists(Path.Combine(addGame, CyberpunkWorkspace.ModArchive)));
                    Check("restore knows it added one file", FolderInstall.BackedUp(addId) == 1);
                    FolderInstall.Restore(addId, addGame);
                    Check("restore removes what the install added", !File.Exists(Path.Combine(addGame, CyberpunkWorkspace.ModArchive)) && FolderInstall.BackedUp(addId) == 0);
                }
                finally { try { Directory.Delete(FolderInstall.BackupDir(addId), true); } catch { } }
            }

            Console.WriteLine("scanning and the library:");
            {
                var g1 = Path.Combine(dir, "scan", "FmodGame", "Content", "FMOD");
                Directory.CreateDirectory(g1);
                File.Copy(Path.Combine(dir, "fmod", "Wrapped.bank"), Path.Combine(g1, "Sfx.bank"));
                var p1 = MiddlewareProbe.Inspect(Path.Combine(dir, "scan", "FmodGame"));
                Check("finds FMOD Studio banks by their contents", p1.Middleware == Middleware.Fmod && p1.Packaging == AudioPackaging.LooseFmodBanks, p1.MiddlewareLabel);
                var s1 = GameLibrary.Assess(new InstalledGame("Fmod Game", Path.Combine(dir, "scan", "FmodGame"), "test"), p1);
                Check("offers the shared FMOD workflow, as experimental", s1.Status == LibraryStatus.Experimental && s1.ProfileId == GameRegistry.AnyFmodId);

                var g2 = Path.Combine(dir, "scan", "LockedGame");
                Directory.CreateDirectory(g2);
                File.Copy(Path.Combine(dir, "fmod", "Locked.bank"), Path.Combine(g2, "Sfx.bank"));
                var s2 = GameLibrary.Assess(new InstalledGame("Locked Game", g2, "test"), MiddlewareProbe.Inspect(g2));
                Check("encrypted FMOD banks: detected, not supported, and says why",
                      s2.Status == LibraryStatus.DetectedUnsupported && s2.Packaging == AudioPackaging.EncryptedFmodBanks && s2.Reason.Contains("key"), s2.Reason);

                var g3 = Path.Combine(dir, "scan", "UnrealWwise");
                Directory.CreateDirectory(Path.Combine(g3, "Game", "Content", "Paks"));
                File.WriteAllBytes(Path.Combine(g3, "Game", "Content", "Paks", "Game-Windows.pak"), new byte[64]);
                File.WriteAllBytes(Path.Combine(g3, "Game.exe"), [.. new byte[5000], .. "AkSoundEngine"u8, .. new byte[100]]);
                var s3 = GameLibrary.Assess(new InstalledGame("Unreal Wwise", g3, "test"), MiddlewareProbe.Inspect(g3));
                Check("Wwise linked into an Unreal game: found in the executable, not supported, and says why",
                      s3.Middleware == Middleware.Wwise && s3.Status == LibraryStatus.DetectedUnsupported && s3.Reason.Contains("Unreal"), s3.Reason);

                var g4 = Path.Combine(dir, "scan", "GodotGame");
                Directory.CreateDirectory(g4);
                File.WriteAllBytes(Path.Combine(g4, "game.pck"), [.. "GDPC"u8, .. new byte[60]]);
                File.WriteAllBytes(Path.Combine(g4, "sounds.bank"), new byte[64]);
                Check("other engines' .pck and .bank files are not mistaken for Wwise or FMOD", MiddlewareProbe.Inspect(g4).Middleware == Middleware.None);

                var lib = new GameLibrary { Games = [s1, s2, s3], GamesLookedAt = 4, Ignored = ["Godot Game"] };
                var lp = Path.Combine(dir, "library.json");
                lib.Save(lp);
                var libAgain = GameLibrary.Load(lp);
                Check("the library saves and loads", libAgain.Games.Count == 3 && libAgain.Games[1].Status == LibraryStatus.DetectedUnsupported && libAgain.Ignored.Count == 1);
            }
        }
        catch (Exception ex) { Check("ran without an exception", false, ex.ToString()); }
        finally { try { Directory.Delete(dir, true); } catch { } }
        return Done();
    }

    /// <summary>
    /// SoundSource --gamecheck &lt;profile id&gt; [folder] -- against a real game's files. Builds a
    /// replacement for one sound of the smallest container into a temp folder and checks the
    /// result decodes as the replacement while the rest of that container is unchanged.
    /// </summary>
    public static int RealGame(string profileId, string folder)
    {
        _fails = 0;
        var profile = GameRegistry.Find(profileId);
        if (profile is null || profile.IsMarvelRivals) { Console.WriteLine("Name a folder profile: " + string.Join(", ", GameRegistry.All.Where(p => !p.IsMarvelRivals).Select(p => p.Id))); return 2; }
        folder ??= profile.DetectInstall();
        if (folder is null) { Console.WriteLine($"{profile.Name} is not installed here; pass its folder."); return 2; }
        if (!Validate(profile, folder, null, Console.WriteLine)) _fails = Math.Max(_fails, 1);
        return Done();
    }

    private static readonly object Gate = new();
    private static Action<string> _out = Console.WriteLine;

    /// <summary>
    /// The whole workflow against an installed game, without writing to it: list the sounds,
    /// preview and extract one, replace another, rebuild its container into a temp folder, decode
    /// the result back, then deploy the build into a copy of the game's affected files with
    /// backups, and restore them. Used by --gamecheck and by the library's Validate button.
    /// </summary>
    public static bool Validate(GameProfile profile, string folder, string vgmstream, Action<string> log)
    {
        lock (Gate)
        {
            var keepOut = _out;
            var keepFails = _fails;
            var keepBackups = FolderInstall.BackupRoot;
            _out = log ?? Console.WriteLine;
            _fails = 0;
            var dir = Path.Combine(Path.GetTempPath(), "ss-gamecheck-" + Guid.NewGuid().ToString("N")[..8]);
            var passed = false;
            try
            {
                Bundled.EnsureVgmstream(out _);
                var ws = AudioWorkspace.Open(profile, folder);
                var t0 = DateTime.UtcNow;
                ws.Load(_ => { });
                _out($"{profile.Name}: {ws.Items.Count:N0} sounds in {ws.Containers.Count} containers, read in {(DateTime.UtcNow - t0).TotalSeconds:0.0} s");
                foreach (var n in ws.Notes.Take(5)) _out("  note: " + n);
                Check("browse: found sounds", ws.Items.Count > 0);
                var named = ws.Items.Count(i => !i.Name.StartsWith("media ") && !i.Name.StartsWith("sample ") && !i.Name.StartsWith("sound "));
                Check("browse: every sound has a name or an id", ws.Items.All(i => i.Name.Length > 0 && i.Id.Length > 0));
                _out($"  info  {named:N0} of {ws.Items.Count:N0} sounds have a recovered name or id from the game's own data");
                var replaceable = ws.Items.Count(i => i.CannotReplace is null);
                Check("replace: sounds can be replaced", replaceable > 0, $"{replaceable:N0} of {ws.Items.Count:N0}");
                if (_fails > 0) return false;

                // The smallest container with two replaceable sounds; one is replaced, the other must
                // come through unchanged. Two sounds in the same file when the game has such files.
                long SizeOf(AudioItem i) { var f = new FileInfo(Path.Combine(ws.Root, i.File)); return f.Exists ? f.Length : long.MaxValue; }
                var target = ws.Containers.Where(c => ws.In(c.Path).Count(i => i.CannotReplace is null) >= 2)
                                          .OrderBy(c => ws.In(c.Path).Min(SizeOf))
                                          .First();
                var inIt = ws.In(target.Path).Where(i => i.CannotReplace is null).OrderBy(SizeOf).ToList();
                if (inIt.Skip(1).FirstOrDefault(i => i.File == inIt[0].File && i.File.Length > 0) is { } sameFile)
                    inIt = [inIt[0], sameFile, .. inIt.Where(i => i != inIt[0] && i != sameFile)];
                _out($"  testing in {target.Path} ({target.Count} sounds): replacing \"{inIt[0].Name}\" ({inIt[0].Format})");
                var originalOther = File.ReadAllBytes(ws.OriginalWav(inIt[1]));
                Check("preview: decodes an original", originalOther.Length > 44);

                Directory.CreateDirectory(dir);
                var extracted = Path.Combine(dir, "extracted.wav");
                File.Copy(ws.OriginalWav(inIt[1]), extracted);
                Check("extract: writes a playable WAV", WwiseWem.ReadWav(File.ReadAllBytes(extracted)).Pcm.Length > 0);

                var newSound = Tone(inIt[0].SampleRate > 0 ? inIt[0].SampleRate : 44100, Math.Clamp(inIt[0].Channels, 1, 2), 1.0, 523);
                var src = Path.Combine(dir, "replacement.wav");
                File.WriteAllBytes(src, Wav(newSound));
                var outDir = Path.Combine(dir, "out");
                var build = ws.Build(new Dictionary<string, string> { [inIt[0].Key] = src }, outDir, _ => { });
                _out("  " + build.Summary + "  " + string.Join(" | ", build.Notes));
                Check("build: rebuilt the container", build.Replaced == 1 && build.Failed == 0);

                var outWs = ws.OpenBuilt(outDir);
                outWs.Load(_ => { });
                AudioItem Match(AudioItem it) => it.File.Length > 0
                    ? outWs.Items.FirstOrDefault(i => i.File == it.File && i.Id == it.Id)
                    : outWs.Items.FirstOrDefault(i => i.Id == it.Id && i.Container.EndsWith(Path.GetFileName(target.Path))) ?? outWs.Items.FirstOrDefault(i => i.Id == it.Id);
                var mine = Match(inIt[0]) ?? throw new InvalidDataException("the replaced sound is not in the build");
                var heard = WwiseWem.ReadWav(File.ReadAllBytes(outWs.OriginalWav(mine))).Pcm;
                var snr = Snr(newSound.Pcm, heard);
                Check("build: the rebuilt sound decodes as the replacement", snr > 15, $"{snr:0.0} dB ({mine.Codec})");
                var other = Match(inIt[1]);
                if (other is not null)
                {
                    var otherNow = WwiseWem.ReadWav(File.ReadAllBytes(outWs.OriginalWav(other))).Pcm;
                    var was = WwiseWem.ReadWav(originalOther).Pcm;
                    Check("build: an untouched sound in the same container is unchanged",
                          otherNow.AsSpan().SequenceEqual(was) || Snr(was, otherNow) > 60, profile.Engine == AudioEngine.Fmod ? "sample-identical" : "");
                }
                if (profile.Engine == AudioEngine.Fmod)
                    Check("build: the rebuilt file keeps its sample count and names",
                          outWs.Items.Where(i => i.File == inIt[0].File).Select(i => i.Name).SequenceEqual(ws.Items.Where(i => i.File == inIt[0].File).Select(i => i.Name)));

                // Deploy and restore, into a copy of just the files the build replaces.
                var mirror = Path.Combine(dir, "game");
                var built = Directory.EnumerateFiles(outDir, "*", SearchOption.AllDirectories).ToList();
                foreach (var b in built)
                {
                    var rel = Path.GetRelativePath(outDir, b);
                    var orig = Path.Combine(ws.Root, rel);
                    if (!File.Exists(orig)) continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(mirror, rel))!);
                    File.Copy(orig, Path.Combine(mirror, rel));
                }
                if (ws.ReplacesShippedFiles)
                    Check("deploy: every built file replaces a file the game ships",
                          built.All(b => File.Exists(Path.Combine(ws.Root, Path.GetRelativePath(outDir, b)))), string.Join(", ", built.Select(b => Path.GetRelativePath(outDir, b)).Take(3)));
                else
                    Check("deploy: the build only adds files beside the game's own",
                          built.All(b => !File.Exists(Path.Combine(ws.Root, Path.GetRelativePath(outDir, b)))), string.Join(", ", built.Select(b => Path.GetRelativePath(outDir, b)).Take(3)));
                FolderInstall.BackupRoot = Path.Combine(dir, "backups");
                var key = ws.GameKey;
                var installed = FolderInstall.Install(key, outDir, mirror);
                Check("deploy: installs the build over the game's files",
                      installed.Count == built.Count && built.All(b => File.ReadAllBytes(b).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(mirror, Path.GetRelativePath(outDir, b))))));
                bool BackupIsOriginal(string b)
                {
                    var rel = Path.GetRelativePath(outDir, b);
                    var orig = Path.Combine(ws.Root, rel);
                    return File.Exists(orig) ? File.ReadAllBytes(Path.Combine(FolderInstall.BackupDir(key), rel)).AsSpan().SequenceEqual(File.ReadAllBytes(orig)) : true;
                }
                bool RestoredAsShipped(string b)
                {
                    var rel = Path.GetRelativePath(outDir, b);
                    var orig = Path.Combine(ws.Root, rel);
                    return File.Exists(orig) ? File.ReadAllBytes(Path.Combine(mirror, rel)).AsSpan().SequenceEqual(File.ReadAllBytes(orig)) : !File.Exists(Path.Combine(mirror, rel));
                }
                Check("deploy: backs up each original first", built.All(BackupIsOriginal));
                FolderInstall.Install(key, outDir, mirror);
                Check("deploy: installing twice keeps the first backup", built.All(BackupIsOriginal));
                Check("restore: knows what to undo", FolderInstall.BackedUp(key) == built.Count, $"{FolderInstall.BackedUp(key)} file(s)");
                FolderInstall.Restore(key, mirror);
                Check("restore: puts every original back byte for byte, and removes what it added", built.All(RestoredAsShipped));

                Check("the install was not touched", !Directory.EnumerateFiles(ws.Root, "*", SearchOption.AllDirectories).Any(f => File.GetLastWriteTimeUtc(f) > t0));
            }
            catch (Exception ex) { Check("ran without an exception", false, ex.Message); }
            finally
            {
                FolderInstall.BackupRoot = keepBackups;
                try { Directory.Delete(dir, true); } catch { }
                passed = _fails == 0;
                _out(passed ? "VALIDATION PASSED" : $"{_fails} CHECK(S) FAILED");
                if (log is not null) { _fails = keepFails; }
                _out = keepOut;
            }
            return passed;
        }
    }
}
