using SoundSource.Core;

namespace SoundSource.Games;

public enum AudioEngine { Wwise, Fmod }

/// <summary>
/// Which code reads and rebuilds a game's audio. Games that keep their FMOD or Wwise files on
/// disk share an engine's folder adapter; a game with its own packaging gets its own.
/// </summary>
public enum GameAdapter { Folder, MarvelRivals, Cyberpunk }

/// <summary>How far a profile's support goes, said plainly in the game picker.</summary>
public enum SupportLevel
{
    /// <summary>Every workflow, tested against the shipped game.</summary>
    Full,
    /// <summary>Browse, preview, extract and build; the build is checked against the game's own
    /// files but a modded game has not been played.</summary>
    Supported,
    /// <summary>Works on the formats it recognises; built mods are untested in the game.</summary>
    Experimental,
    /// <summary>Recognised, not workable without a dedicated module (encryption, a custom
    /// package format). Listed so the picker can say why instead of failing on load.</summary>
    NeedsModule,
}

[Flags]
public enum Capability
{
    None = 0,
    Browse = 1, Preview = 2, Extract = 4, Replace = 8, Build = 16, Install = 32,
    MuteAndVolume = 64, EventEditing = 128, ModMerge = 256, PatchTracking = 512,
    VoiceLines = 1024, Projects = 2048, TestBuilds = 4096,
}

/// <summary>
/// What the application needs to know about a game to work with its audio. A profile is data
/// plus three small hooks; the engine work lives in the workspace it opens. Marvel Rivals is a
/// profile too, but its workspace is the original toolkit, which the main window hosts directly.
/// </summary>
public sealed record GameProfile
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public required AudioEngine Engine { get; init; }
    public required SupportLevel Support { get; init; }
    public required Capability Capabilities { get; init; }
    /// <summary>One line: what is read and what a build writes.</summary>
    public required string Summary { get; init; }
    /// <summary>The audio folder inside an install, relative, for profiles that know it.</summary>
    public string AudioSubfolder { get; init; } = "";
    /// <summary>Folders to try when nothing has been chosen yet.</summary>
    public IReadOnlyList<string> KnownInstallDirs { get; init; } = [];
    /// <summary>True for the original pak-based toolkit, which has its own workspace.</summary>
    public bool IsMarvelRivals => Id == GameRegistry.MarvelRivalsId;
    /// <summary>True for the "any game" entries that take a folder rather than an install.</summary>
    public bool IsGeneric { get; init; }

    public bool Can(Capability c) => (Capabilities & c) == c;

    /// <summary>What this game's support still lacks, for the library's "Missing" column.</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];

    /// <summary>Folder names that identify this game's install, beside its known paths.</summary>
    public IReadOnlyList<string> InstallFolderNames { get; init; } = [];

    /// <summary>A file or folder, relative to the install, that only this game has.</summary>
    public string InstallMarker { get; init; } = "";

    public GameAdapter Adapter { get; init; } = GameAdapter.Folder;

    /// <summary>Whether a scanned install folder is this game.</summary>
    public bool MatchesInstall(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return false;
        var full = System.IO.Path.GetFullPath(folder).TrimEnd('\\', '/');
        if (KnownInstallDirs.Any(d => { try { return System.IO.Path.GetFullPath(d).TrimEnd('\\', '/').Equals(full, StringComparison.OrdinalIgnoreCase); } catch { return false; } }))
            return true;
        var name = System.IO.Path.GetFileName(full);
        return InstallFolderNames.Any(n => n.Equals(name, StringComparison.OrdinalIgnoreCase)) &&
               (string.IsNullOrEmpty(AudioSubfolder) || Directory.Exists(System.IO.Path.Combine(full, AudioSubfolder))) &&
               (string.IsNullOrEmpty(InstallMarker) || System.IO.Path.Exists(System.IO.Path.Combine(full, InstallMarker)));
    }

    public string SupportLabel => Support switch
    {
        SupportLevel.Full => "Full support",
        SupportLevel.Supported => "Supported",
        SupportLevel.Experimental => "Experimental",
        _ => "Needs a module",
    };

    public string EngineLabel => Engine == AudioEngine.Wwise ? "Wwise" : "FMOD";

    /// <summary>The operations the picker lists, in the order a user meets them.</summary>
    public IEnumerable<string> CapabilityNames()
    {
        var names = new (Capability C, string Name)[]
        {
            (Capability.Browse, "Browse"), (Capability.Preview, "Preview"), (Capability.Extract, "Extract"),
            (Capability.Replace, "Replace"), (Capability.TestBuilds, "Test builds"), (Capability.Build, "Build mod"),
            (Capability.Install, "Install"), (Capability.MuteAndVolume, "Mute and volume"),
            (Capability.EventEditing, "Event editing"), (Capability.ModMerge, "Mod merging"),
            (Capability.PatchTracking, "Patch tracking"), (Capability.VoiceLines, "Voice lines"),
            (Capability.Projects, "Projects"),
        };
        return names.Where(n => Can(n.C)).Select(n => n.Name);
    }

    /// <summary>The folder audio is read from, given an install or audio folder the user chose.</summary>
    public string AudioDirFor(string chosen)
    {
        if (string.IsNullOrWhiteSpace(chosen) || string.IsNullOrEmpty(AudioSubfolder)) return chosen;
        var inside = System.IO.Path.Combine(chosen, AudioSubfolder);
        return Directory.Exists(inside) ? inside : chosen;
    }

    /// <summary>The first known install that exists, or null.</summary>
    public string DetectInstall()
    {
        foreach (var d in KnownInstallDirs)
            try
            {
                if (Directory.Exists(AudioDirFor(d)) && Directory.Exists(d) &&
                    (string.IsNullOrEmpty(InstallMarker) || System.IO.Path.Exists(System.IO.Path.Combine(d, InstallMarker))))
                    return d;
            }
            catch { }
        // Wherever a launcher installed it.
        try { return LauncherScan.Cached().FirstOrDefault(g => MatchesInstall(g.Folder))?.Folder; }
        catch { return null; }
    }
}
