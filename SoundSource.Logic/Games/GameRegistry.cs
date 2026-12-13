using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// The games the application knows. Adding a game whose files one of the existing modules
/// already reads is one entry here; a game with its own packaging or encryption needs a module
/// (see <see cref="GameDetect"/> for how that is recognised and explained).
/// </summary>
public static class GameRegistry
{
    public const string MarvelRivalsId = "marvel-rivals";
    public const string AnyWwiseId = "wwise-folder";
    public const string AnyFmodId = "fmod-folder";

    private const Capability Folder =
        Capability.Browse | Capability.Preview | Capability.Extract | Capability.Replace |
        Capability.Build | Capability.Install | Capability.Projects;

    public static IReadOnlyList<GameProfile> All { get; } =
    [
        new()
        {
            Id = MarvelRivalsId, Name = "Marvel Rivals", Engine = AudioEngine.Wwise,
            Support = SupportLevel.Full,
            Capabilities = (Capability)~0,
            Summary = "Wwise banks inside Unreal .pak/IoStore files (AES key and mappings needed). " +
                      "Builds a ready-to-install ~mods .pak.",
            Adapter = GameAdapter.MarvelRivals,
            KnownInstallDirs = SteamGame("MarvelRivals"),
            InstallFolderNames = ["MarvelRivals", "Marvel Rivals"],
        },
        new()
        {
            Id = "dispatch", Name = "Dispatch", Engine = AudioEngine.Fmod,
            // Rebuilt banks were loaded by the game's own FMOD Studio runtime, sample data and
            // all, and FMOD read the replaced sound back byte for byte. Not yet heard in a match.
            Support = SupportLevel.Supported, Capabilities = Folder,
            Summary = "FMOD Studio .bank files shipped loose (unencrypted FSB5, Vorbis). " +
                      "Builds replacement .bank files.",
            AudioSubfolder = Path.Combine("Dispatch", "Content", "FMOD", "Desktop"),
            KnownInstallDirs = SteamGame("Dispatch"),
            InstallFolderNames = ["Dispatch", "Dispatch Demo"],
            Missing = ["Tested in-game loading", "Original Vorbis compression (rebuilt as PCM16)"],
        },
        new()
        {
            Id = "civilization-vi", Name = "Sid Meier's Civilization VI", Engine = AudioEngine.Wwise,
            Support = SupportLevel.Experimental, Capabilities = Folder,
            Summary = "Wwise .bnk and .wem shipped loose, with SoundbanksInfo names. " +
                      "Builds replacement .bnk and .wem files.",
            AudioSubfolder = Path.Combine("Base", "Platforms", "Windows", "audio"),
            KnownInstallDirs =
            [
                .. SteamGame("Sid Meier's Civilization VI"),
                @"C:\Program Files\Epic Games\SidMeiersCivilizationVI",
                @"D:\Epic Games\SidMeiersCivilizationVI",
            ],
            InstallFolderNames = ["SidMeiersCivilizationVI", "Sid Meier's Civilization VI"],
            Missing = ["Tested in-game loading"],
        },
        new()
        {
            Id = "cyberpunk-2077", Name = "Cyberpunk 2077", Engine = AudioEngine.Wwise,
            Support = SupportLevel.Experimental, Capabilities = Folder, Adapter = GameAdapter.Cyberpunk,
            Summary = "Wwise sounds inside REDengine .archive files, named through the game's bank list. " +
                      @"Builds one mod archive for archive\pc\mod; the game's own files are never changed.",
            InstallFolderNames = ["Cyberpunk 2077"],
            InstallMarker = @"archive\pc\content\audio_2_soundbanks.archive",
            KnownInstallDirs =
            [
                .. SteamGame("Cyberpunk 2077"),
                @"C:\Program Files (x86)\GOG Galaxy\Games\Cyberpunk 2077",
                @"C:\Program Files\Epic Games\Cyberpunk2077",
            ],
            Missing = ["Voice lines (Opus packs, .opuspak)", "Tested in-game loading"],
        },
        new()
        {
            Id = "minecraft-bedrock", Name = "Minecraft (Bedrock, Windows)", Engine = AudioEngine.Fmod,
            // A rebuilt .fsb was loaded by the game's own fmod.dll (2.02) and read back as the
            // replacement, sample for sample. Not yet heard in the game.
            Support = SupportLevel.Supported, Capabilities = Folder,
            Summary = "One FMOD FSB5 file per sound (FADPCM) in the built-in resource packs. Builds replacement .fsb files.",
            AudioSubfolder = Path.Combine("data", "resource_packs"),
            InstallFolderNames = ["Content", "Minecraft for Windows"],
            InstallMarker = Path.Combine("data", "resource_packs", "vanilla", "sounds"),
            KnownInstallDirs = [.. XboxGame("Minecraft for Windows")],
            Missing = ["Tested in-game loading", "Original FADPCM compression (rebuilt as PCM16)"],
        },
        new()
        {
            Id = AnyFmodId, Name = "Other FMOD game (folder)", Engine = AudioEngine.Fmod, IsGeneric = true,
            Support = SupportLevel.Experimental, Capabilities = Folder,
            Summary = "Any folder of FMOD Studio .bank or FSB5 .fsb files that are not encrypted.",
        },
        new()
        {
            Id = AnyWwiseId, Name = "Other Wwise game (folder)", Engine = AudioEngine.Wwise, IsGeneric = true,
            Support = SupportLevel.Experimental, Capabilities = Folder,
            Summary = "Any folder of loose Wwise .bnk and .wem files (not .pck packages or game archives).",
        },
    ];

    public static GameProfile Find(string id) =>
        All.FirstOrDefault(p => p.Id.Equals(id ?? "", StringComparison.OrdinalIgnoreCase));

    public static GameProfile Default => Find(MarvelRivalsId);

    // ---- Steam and Epic libraries -----------------------------------------------------------

    private static IReadOnlyList<string> SteamGame(string folder) =>
        SteamLibraries().Select(l => Path.Combine(l, "steamapps", "common", folder)).ToList();

    private static IEnumerable<string> XboxGame(string folder)
    {
        foreach (var d in "CDEFG")
        {
            yield return $@"{d}:\XboxGames\{folder}\Content";
        }
    }

    private static List<string> _libraries;

    /// <summary>Every Steam library on this machine, from Steam's own libraryfolders.vdf.</summary>
    public static IReadOnlyList<string> SteamLibraries()
    {
        if (_libraries is not null) return _libraries;
        var found = new List<string>();
        var roots = new[]
        {
            @"C:\Program Files (x86)\Steam", @"C:\Program Files\Steam",
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".steam", "steam"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".local", "share", "Steam"),
        };
        foreach (var root in roots)
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                found.Add(root);
                var vdf = Path.Combine(root, "steamapps", "libraryfolders.vdf");
                if (!File.Exists(vdf)) continue;
                foreach (var line in File.ReadLines(vdf))
                {
                    var t = line.Trim();
                    if (!t.StartsWith("\"path\"", StringComparison.OrdinalIgnoreCase)) continue;
                    var parts = t.Split('"', StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length >= 3) found.Add(parts[^1].Replace(@"\\", @"\"));
                }
            }
            catch { }
        }
        foreach (var drive in new[] { "D", "E", "F", "G" })
            found.Add($@"{drive}:\SteamLibrary");
        return _libraries = found.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }
}
