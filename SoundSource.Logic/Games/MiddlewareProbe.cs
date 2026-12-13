using System.Buffers;
using System.Text;

namespace SoundSource.Games;

[Flags]
public enum Middleware { None = 0, Fmod = 1, Wwise = 2 }

/// <summary>Where a game keeps its FMOD or Wwise audio, which decides how it can be modded.</summary>
public enum AudioPackaging
{
    Unknown,
    /// <summary>FMOD Studio .bank files on disk with readable FSB5 inside.</summary>
    LooseFmodBanks,
    /// <summary>FMOD Studio .bank files on disk whose FSB5 is encrypted with a per-game key.</summary>
    EncryptedFmodBanks,
    /// <summary>FMOD Ex era: .fev event files and FSB4 sound banks.</summary>
    LegacyFmodEx,
    /// <summary>Wwise .bnk and .wem files on disk.</summary>
    LooseWwise,
    /// <summary>Wwise AKPK file packages (.pck), possibly beside loose files.</summary>
    WwisePackages,
    /// <summary>The audio is inside the engine's own archives (Unreal .pak/.utoc, Unity bundles, ...).</summary>
    InsideGameArchives,
}

/// <summary>
/// Looks inside an install folder for FMOD and Wwise. Evidence comes from three places, in
/// order of how much it proves: the audio files themselves (checked by their magic, not just
/// their extension: .pck is also Godot's, .bank and .bnk are used by other engines), the
/// middleware's runtime libraries, and -- for games that link the middleware statically and
/// keep their audio inside archives, as most Unreal games do -- the names the middleware
/// leaves in the game's executable.
/// </summary>
public static class MiddlewareProbe
{
    public sealed record Result
    {
        public Middleware Middleware { get; init; }
        public AudioPackaging Packaging { get; init; }
        public string AudioFolder { get; init; } = "";
        public Dictionary<string, int> Counts { get; init; } = new(StringComparer.OrdinalIgnoreCase);
        public List<string> Evidence { get; init; } = [];
        public string Engine { get; init; } = "";
        public int FilesSeen { get; init; }
        public bool Truncated { get; init; }

        public string MiddlewareLabel => Middleware switch
        {
            Middleware.Fmod => "FMOD",
            Middleware.Wwise => "Wwise",
            Middleware.Fmod | Middleware.Wwise => "FMOD + Wwise",
            _ => "neither",
        };
    }

    private sealed class Tally
    {
        public readonly Dictionary<string, List<string>> ByExt = new(StringComparer.OrdinalIgnoreCase);
        public readonly List<string> FmodLibs = [], WwiseLibs = [], Exes = [];
        public bool UnrealPaks, UnityData, FmodPluginDir, WwisePluginDir;
        public int Files;
        public bool Truncated;
    }

    private static readonly HashSet<string> Collected = new(StringComparer.OrdinalIgnoreCase)
    {
        ".bank", ".fsb", ".fev", ".bnk", ".wem", ".pck", ".pak", ".utoc", ".ucas", ".assets", ".bundle", ".resource", ".archive",
    };

    public static Result Inspect(string folder, int maxFiles = 400_000)
    {
        var t = new Tally();
        Walk(folder, t, maxFiles);

        var ev = new List<string>();
        var mw = Middleware.None;
        int Count(string ext) => t.ByExt.TryGetValue(ext, out var l) ? l.Count : 0;
        IEnumerable<string> Files(string ext) => t.ByExt.TryGetValue(ext, out var l) ? l : [];

        // FMOD Studio banks: RIFF....FEV
        var fmodBanks = Files(".bank").Where(IsFmodBank).ToList();
        var fsb5 = Files(".fsb").Where(f => Magic(f, "FSB5")).ToList();
        var fsb4 = Files(".fsb").Where(f => Magic(f, "FSB4") || Magic(f, "FSB3")).ToList();
        var fev = Files(".fev").ToList();
        // Wwise: BKHD at 0 (or after nothing else), AKPK, RIFF/RIFX....WAVE with a Wwise codec.
        var bnk = Files(".bnk").Where(f => Magic(f, "BKHD")).ToList();
        var wem = Files(".wem").ToList();
        var akpk = Files(".pck").Where(f => Magic(f, "AKPK")).ToList();

        if (fmodBanks.Count > 0) { mw |= Middleware.Fmod; ev.Add($"{fmodBanks.Count:N0} FMOD Studio .bank file(s)"); }
        if (fsb5.Count > 0) { mw |= Middleware.Fmod; ev.Add($"{fsb5.Count:N0} FSB5 sound bank(s)"); }
        if (fsb4.Count + fev.Count > 0) { mw |= Middleware.Fmod; ev.Add($"{fsb4.Count + fev.Count:N0} FMOD Ex file(s) (.fev / FSB4)"); }
        if (t.FmodLibs.Count > 0) { mw |= Middleware.Fmod; ev.Add("FMOD runtime: " + string.Join(", ", t.FmodLibs.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4))); }
        if (t.FmodPluginDir) { mw |= Middleware.Fmod; ev.Add("Unreal FMOD Studio plugin folder"); }
        if (bnk.Count > 0) { mw |= Middleware.Wwise; ev.Add($"{bnk.Count:N0} Wwise .bnk file(s)"); }
        if (wem.Count > 0) { mw |= Middleware.Wwise; ev.Add($"{wem.Count:N0} Wwise .wem file(s)"); }
        if (akpk.Count > 0) { mw |= Middleware.Wwise; ev.Add($"{akpk.Count:N0} Wwise .pck package(s)"); }
        if (t.WwiseLibs.Count > 0) { mw |= Middleware.Wwise; ev.Add("Wwise runtime: " + string.Join(", ", t.WwiseLibs.Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase).Take(4))); }
        if (t.WwisePluginDir) { mw |= Middleware.Wwise; ev.Add("Unreal Wwise plugin folder"); }

        // Statically linked and packed away: only the executable knows.
        if (mw == Middleware.None && t.Exes.Count > 0)
        {
            foreach (var exe in t.Exes.OrderByDescending(SizeOf).Take(2))
            {
                var found = ScanExecutable(exe);
                if (found != Middleware.None)
                {
                    mw |= found;
                    ev.Add($"{(found.HasFlag(Middleware.Wwise) ? "Wwise" : "FMOD")} code inside {Path.GetFileName(exe)}");
                }
            }
        }

        var redArchives = Files(".archive").Take(400).Count(f => Magic(f, "RDAR"));
        if (redArchives > 0) ev.Add($"{redArchives:N0} REDengine .archive file(s)");
        var engine = t.UnrealPaks ? "Unreal Engine" : t.UnityData ? "Unity" : redArchives > 0 ? "REDengine 4" : "";
        var packaging = AudioPackaging.Unknown;
        string audioFolder = "";
        if (mw.HasFlag(Middleware.Fmod))
        {
            if (fmodBanks.Count > 0 || fsb5.Count > 0)
            {
                var sample = fmodBanks.Concat(fsb5).OrderBy(SizeOf).Take(6).ToList();
                int encrypted = 0, readable = 0;
                foreach (var f in sample)
                {
                    try
                    {
                        var located = FmodBank.Locate(f);
                        if (located.HasAudio) readable++;
                        else if (located.Problem is not null) encrypted++;
                    }
                    catch { }
                }
                // Encrypted only when no checked bank could be read: games mix metadata-only
                // banks in, and a few encrypted banks beside readable ones still leave most work.
                packaging = encrypted > 0 && readable == 0 ? AudioPackaging.EncryptedFmodBanks : AudioPackaging.LooseFmodBanks;
                if (encrypted > 0) ev.Add($"{encrypted} of {sample.Count} banks checked have encrypted sound data");
                audioFolder = CommonFolder(fmodBanks.Concat(fsb5));
            }
            else if (fsb4.Count + fev.Count > 0) { packaging = AudioPackaging.LegacyFmodEx; audioFolder = CommonFolder(fsb4.Concat(fev)); }
            else if (engine.Length > 0) packaging = AudioPackaging.InsideGameArchives;
        }
        if (mw.HasFlag(Middleware.Wwise) && packaging is AudioPackaging.Unknown or AudioPackaging.InsideGameArchives)
        {
            if (akpk.Count > 0) { packaging = AudioPackaging.WwisePackages; audioFolder = CommonFolder(akpk.Concat(bnk)); }
            else if (bnk.Count + wem.Count > 0) { packaging = AudioPackaging.LooseWwise; audioFolder = CommonFolder(bnk.Concat(wem)); }
            else if (engine.Length > 0 || t.ByExt.ContainsKey(".pak")) packaging = AudioPackaging.InsideGameArchives;
        }

        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
        {
            [".bank"] = fmodBanks.Count, [".fsb"] = fsb5.Count + fsb4.Count, [".fev"] = fev.Count,
            [".bnk"] = bnk.Count, [".wem"] = wem.Count, [".pck"] = akpk.Count,
            [".pak"] = Count(".pak"), [".utoc"] = Count(".utoc"),
        };
        return new Result
        {
            Middleware = mw, Packaging = packaging, AudioFolder = audioFolder, Counts = counts,
            Evidence = ev, Engine = engine, FilesSeen = t.Files, Truncated = t.Truncated,
        };
    }

    // ---- walking -----------------------------------------------------------------------------

    private static readonly HashSet<string> SkipDirs = new(StringComparer.OrdinalIgnoreCase)
    {
        "__Installer", "_CommonRedist", "CommonRedist", "Redist", "redistributables", "DirectX", "vcredist",
        "EasyAntiCheat", "BattlEye", "dotnet", ".git", "shadercache", "Logs", "Saved", "Crashpad", "CrashReportClient",
    };

    private static void Walk(string root, Tally t, int maxFiles)
    {
        var stack = new Stack<(string Dir, int Depth)>();
        stack.Push((root, 0));
        while (stack.Count > 0)
        {
            var (dir, depth) = stack.Pop();
            var name = Path.GetFileName(dir);
            if (depth > 0 && SkipDirs.Contains(name)) continue;
            if (name.Equals("FMODStudio", StringComparison.OrdinalIgnoreCase) || name.Equals("FMOD", StringComparison.OrdinalIgnoreCase) && dir.Contains("Plugins", StringComparison.OrdinalIgnoreCase))
                t.FmodPluginDir = true;
            if ((name.Equals("Wwise", StringComparison.OrdinalIgnoreCase) || name.Equals("WwiseSoundEngine", StringComparison.OrdinalIgnoreCase)) && dir.Contains("Plugins", StringComparison.OrdinalIgnoreCase))
                t.WwisePluginDir = true;
            if (name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase)) t.UnityData = true;
            IEnumerable<string> entries;
            try { entries = Directory.EnumerateFileSystemEntries(dir); } catch { continue; }
            try
            {
                foreach (var e in entries)
                {
                    FileAttributes attrs;
                    try { attrs = File.GetAttributes(e); } catch { continue; }
                    if (attrs.HasFlag(FileAttributes.Directory))
                    {
                        if (!attrs.HasFlag(FileAttributes.ReparsePoint) && depth < 10) stack.Push((e, depth + 1));
                        continue;
                    }
                    if (++t.Files > maxFiles) { t.Truncated = true; return; }
                    var file = Path.GetFileName(e);
                    var ext = Path.GetExtension(file);
                    if (Collected.Contains(ext))
                    {
                        if (!t.ByExt.TryGetValue(ext, out var l)) t.ByExt[ext] = l = [];
                        if (l.Count < 200_000) l.Add(e);
                        if (ext is ".pak" or ".utoc" or ".PAK") t.UnrealPaks |= dir.Contains("Content", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (ext.Equals(".dll", StringComparison.OrdinalIgnoreCase) || ext.Equals(".so", StringComparison.OrdinalIgnoreCase))
                    {
                        if (file.StartsWith("fmod", StringComparison.OrdinalIgnoreCase) || file.StartsWith("libfmod", StringComparison.OrdinalIgnoreCase))
                            t.FmodLibs.Add(e);
                        else if (file.StartsWith("AkSoundEngine", StringComparison.OrdinalIgnoreCase) || file.StartsWith("AkUnitySoundEngine", StringComparison.OrdinalIgnoreCase) ||
                                 file.StartsWith("libAkSoundEngine", StringComparison.OrdinalIgnoreCase))
                            t.WwiseLibs.Add(e);
                        else if (file.Equals("UnityPlayer.dll", StringComparison.OrdinalIgnoreCase)) t.UnityData = true;
                    }
                    else if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase) && depth <= 4 && !IsHelperExe(file))
                        t.Exes.Add(e);
                }
            }
            catch { }
        }
    }

    private static bool IsHelperExe(string file) =>
        file.Contains("crash", StringComparison.OrdinalIgnoreCase) || file.Contains("unins", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("setup", StringComparison.OrdinalIgnoreCase) || file.Contains("redist", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("launcher", StringComparison.OrdinalIgnoreCase) || file.Contains("report", StringComparison.OrdinalIgnoreCase) ||
        file.Contains("anticheat", StringComparison.OrdinalIgnoreCase) || file.StartsWith("UE4Prereq", StringComparison.OrdinalIgnoreCase);

    // ---- evidence checks -----------------------------------------------------------------------

    private static long SizeOf(string f) { try { return new FileInfo(f).Length; } catch { return 0; } }

    private static bool Magic(string file, string magic)
    {
        try
        {
            using var s = File.OpenRead(file);
            Span<byte> b = stackalloc byte[4];
            return s.Read(b) == 4 && Encoding.ASCII.GetString(b) == magic;
        }
        catch { return false; }
    }

    private static bool IsFmodBank(string file)
    {
        try
        {
            using var s = File.OpenRead(file);
            Span<byte> b = stackalloc byte[12];
            return s.Read(b) == 12 && b[..4].SequenceEqual("RIFF"u8) && b[8..12].SequenceEqual("FEV "u8);
        }
        catch { return false; }
    }

    private static string CommonFolder(IEnumerable<string> files)
    {
        string common = null;
        foreach (var f in files)
        {
            var d = Path.GetDirectoryName(f) ?? "";
            if (common is null) { common = d; continue; }
            while (common.Length > 0 && !(d.Equals(common, StringComparison.OrdinalIgnoreCase) || d.StartsWith(common + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)))
                common = Path.GetDirectoryName(common) ?? "";
        }
        return common ?? "";
    }

    private static readonly byte[][] WwiseMarks = [.. new[] { "AkSoundEngine", "AK::SoundEngine", "CAkBankMgr", "AkAudioDevice", "UAkGameplayStatics" }.Select(Encoding.ASCII.GetBytes)];
    private static readonly byte[][] FmodMarks = [.. new[] { "FMOD::Studio", "FMOD Studio", "fmod_studio", "FMODStudioModule", "UFMODBlueprintStatics" }.Select(Encoding.ASCII.GetBytes)];

    /// <summary>Reads an executable for the names the middleware's code leaves behind.</summary>
    public static Middleware ScanExecutable(string exe, long maxBytes = 512L << 20)
    {
        var found = Middleware.None;
        var buf = ArrayPool<byte>.Shared.Rent(8 << 20);
        try
        {
            using var s = new FileStream(exe, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 16);
            const int overlap = 64;
            int carried = 0;
            long read = 0;
            while (read < maxBytes)
            {
                var n = s.Read(buf, carried, buf.Length - carried);
                if (n <= 0) break;
                read += n;
                var span = buf.AsSpan(0, carried + n);
                foreach (var m in WwiseMarks) if (span.IndexOf(m) >= 0) { found |= Middleware.Wwise; break; }
                foreach (var m in FmodMarks) if (span.IndexOf(m) >= 0) { found |= Middleware.Fmod; break; }
                if (found == (Middleware.Fmod | Middleware.Wwise)) break;
                carried = Math.Min(overlap, span.Length);
                span[^carried..].CopyTo(buf);
            }
        }
        catch { }
        finally { ArrayPool<byte>.Shared.Return(buf); }
        return found;
    }
}
