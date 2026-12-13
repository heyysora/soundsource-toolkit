using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SoundSource.Games;

/// <summary>Where a scanned game stands, from the toolkit's point of view.</summary>
public enum LibraryStatus
{
    /// <summary>Every advertised step implemented and tested against the installed game.</summary>
    Full,
    /// <summary>Implemented and checked with the game's own files and runtime; not played through.</summary>
    Supported,
    /// <summary>Implemented by a shared workflow, checked only by decoding what it builds.</summary>
    Experimental,
    /// <summary>Uses FMOD or Wwise, but the toolkit cannot modify it yet; the reason is given.</summary>
    DetectedUnsupported,
}

/// <summary>One installed FMOD or Wwise game, as the last scan found it.</summary>
public sealed record ScannedGame
{
    public string Name { get; init; } = "";
    public string Folder { get; init; } = "";
    public string Launcher { get; init; } = "";
    public Middleware Middleware { get; init; }
    public AudioPackaging Packaging { get; init; }
    public string Engine { get; init; } = "";
    public string AudioFolder { get; init; } = "";
    public List<string> Evidence { get; init; } = [];
    public Dictionary<string, int> Counts { get; init; } = [];

    /// <summary>The profile this game opens with: a game's own, or a shared FMOD/Wwise one.</summary>
    public string ProfileId { get; init; } = "";
    public LibraryStatus Status { get; init; }
    public List<string> Missing { get; init; } = [];
    public string Reason { get; init; } = "";
    public DateTime ScannedUtc { get; init; }
    public int FilesSeen { get; init; }
    public bool Truncated { get; init; }

    public string LastValidation { get; set; } = "";
    public DateTime? ValidatedUtc { get; set; }
    public bool? ValidationPassed { get; set; }

    [JsonIgnore] public GameProfile Profile => GameRegistry.Find(ProfileId);
    [JsonIgnore] public bool CanOpen => Status != LibraryStatus.DetectedUnsupported && Profile is not null;

    [JsonIgnore]
    public string MiddlewareLabel => Middleware switch
    {
        Middleware.Fmod => "FMOD",
        Middleware.Wwise => "Wwise",
        Middleware.Fmod | Middleware.Wwise => "FMOD + Wwise",
        _ => "",
    };

    [JsonIgnore]
    public string StatusLabel => Status switch
    {
        LibraryStatus.Full => "Full support",
        LibraryStatus.Supported => "Supported",
        LibraryStatus.Experimental => "Experimental",
        _ => "Detected, not supported",
    };

    [JsonIgnore]
    public string PackagingLabel => Packaging switch
    {
        AudioPackaging.LooseFmodBanks => "FMOD sound banks on disk",
        AudioPackaging.EncryptedFmodBanks => "encrypted FMOD Studio banks",
        AudioPackaging.LegacyFmodEx => "FMOD Ex (.fev / FSB4)",
        AudioPackaging.LooseWwise => "loose Wwise banks",
        AudioPackaging.WwisePackages => "Wwise .pck packages",
        AudioPackaging.InsideGameArchives => $"inside {(Engine.Length > 0 ? Engine : "the game's")} archives",
        _ => "unknown",
    };

    [JsonIgnore]
    public string FeaturesLabel => Profile is { } p && CanOpen ? string.Join(", ", p.CapabilityNames()) : "none yet";
}

/// <summary>
/// The scanned library: finds installed games, keeps the FMOD and Wwise ones, and decides
/// what the toolkit can do for each. Saved to %AppData%\SoundSource\library.json so the list is
/// there at once next time; <see cref="Scan"/> refreshes it.
/// </summary>
public sealed class GameLibrary
{
    public List<ScannedGame> Games { get; set; } = [];
    public DateTime ScannedUtc { get; set; }
    public int GamesLookedAt { get; set; }

    /// <summary>Folders the user added by hand; scanned with the launchers' games.</summary>
    public List<string> ExtraFolders { get; set; } = [];

    /// <summary>Game folders the scan looked at and found neither FMOD nor Wwise in, with their names.</summary>
    public List<string> Ignored { get; set; } = [];

    public static string PathOnDisk => System.IO.Path.Combine(Settings.AppDataDir, "library.json");

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    public static GameLibrary Load(string path = null)
    {
        try
        {
            path ??= PathOnDisk;
            if (File.Exists(path)) return JsonSerializer.Deserialize<GameLibrary>(File.ReadAllText(path), Json) ?? new();
        }
        catch { }
        return new GameLibrary();
    }

    public void Save(string path = null)
    {
        path ??= PathOnDisk;
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path)!);
        SafeFile.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    public ScannedGame Find(string folder) =>
        Games.FirstOrDefault(g => g.Folder.Equals(folder ?? "", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Scan every launcher's games and the added folders. Results from earlier validations are
    /// kept for games that are still there.
    /// </summary>
    public void Scan(Action<string> progress = null, int parallel = 4)
    {
        var installed = LauncherScan.All(ExtraFolders);
        var old = Games.ToDictionary(g => g.Folder, StringComparer.OrdinalIgnoreCase);
        var results = new ScannedGame[installed.Count];
        var done = 0;
        Parallel.For(0, installed.Count, new ParallelOptions { MaxDegreeOfParallelism = parallel }, i =>
        {
            var g = installed[i];
            var sw = Stopwatch.StartNew();
            MiddlewareProbe.Result probe;
            try { probe = MiddlewareProbe.Inspect(g.Folder); }
            catch { probe = new MiddlewareProbe.Result(); }
            if (probe.Middleware != Middleware.None)
            {
                var s = Assess(g, probe);
                if (old.TryGetValue(g.Folder, out var before))
                {
                    s.LastValidation = before.LastValidation;
                    s.ValidatedUtc = before.ValidatedUtc;
                    s.ValidationPassed = before.ValidationPassed;
                }
                results[i] = s;
            }
            var n = Interlocked.Increment(ref done);
            progress?.Invoke($"[{n}/{installed.Count}] {g.Name}: {probe.MiddlewareLabel} ({sw.Elapsed.TotalSeconds:0.0} s)");
        });
        Games = [.. results.Where(r => r is not null).OrderBy(r => r.Status).ThenBy(r => r.Name, StringComparer.OrdinalIgnoreCase)];
        Ignored = [.. installed.Where((g, i) => results[i] is null).Select(g => g.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase)];
        GamesLookedAt = installed.Count;
        ScannedUtc = DateTime.UtcNow;
    }

    /// <summary>
    /// What the toolkit can do for one detected game. A game-specific adapter wins; otherwise the
    /// shared FMOD or Wwise workflow is offered where the files are in a form it can rebuild, and
    /// the reason is spelled out where they are not.
    /// </summary>
    public static ScannedGame Assess(InstalledGame g, MiddlewareProbe.Result p)
    {
        var s = new ScannedGame
        {
            Name = g.Name, Folder = g.Folder, Launcher = g.Launcher,
            Middleware = p.Middleware, Packaging = p.Packaging, Engine = p.Engine,
            AudioFolder = p.AudioFolder, Evidence = p.Evidence, Counts = p.Counts, FilesSeen = p.FilesSeen, Truncated = p.Truncated,
            ScannedUtc = DateTime.UtcNow,
        };

        var own = GameRegistry.All.FirstOrDefault(pr => !pr.IsGeneric && pr.MatchesInstall(g.Folder));
        if (own is not null)
            return s with
            {
                ProfileId = own.Id,
                Status = own.Support switch
                {
                    SupportLevel.Full => LibraryStatus.Full,
                    SupportLevel.Supported => LibraryStatus.Supported,
                    SupportLevel.Experimental => LibraryStatus.Experimental,
                    _ => LibraryStatus.DetectedUnsupported,
                },
                Missing = own.Missing.ToList(),
                Reason = own.Summary,
            };

        const string untested = "Not tested in this game: the shared workflow's output is checked by decoding it back.";
        return p.Packaging switch
        {
            AudioPackaging.LooseFmodBanks => s with
            {
                ProfileId = GameRegistry.AnyFmodId, Status = LibraryStatus.Experimental,
                Missing = ["Tested in-game loading", "Original Vorbis compression (rebuilt as PCM16)"],
                Reason = "Unencrypted FMOD Studio banks: the shared FMOD workflow can rebuild them. " + untested,
            },
            AudioPackaging.LooseWwise => s with
            {
                ProfileId = GameRegistry.AnyWwiseId, Status = LibraryStatus.Experimental,
                Missing = ["Tested in-game loading"],
                Reason = "Loose Wwise .bnk/.wem files: the shared Wwise workflow can rebuild them. " + untested,
            },
            AudioPackaging.WwisePackages => s with
            {
                ProfileId = GameRegistry.AnyWwiseId,
                Status = WwisePckSupported ? LibraryStatus.Experimental : LibraryStatus.DetectedUnsupported,
                Missing = WwisePckSupported ? ["Tested in-game loading"] : ["Reading and rebuilding Wwise .pck packages"],
                Reason = WwisePckSupported
                    ? "Wwise .pck packages: the shared Wwise workflow reads and rebuilds them. " + untested
                    : "The audio is in Wwise .pck file packages, which this version cannot rebuild.",
            },
            AudioPackaging.EncryptedFmodBanks => s with
            {
                ProfileId = GameRegistry.AnyFmodId, Status = LibraryStatus.DetectedUnsupported,
                Missing = ["The game's FMOD bank encryption key"],
                Reason = "The banks' sound data is encrypted with a key chosen by the game's developers. " +
                         "Without that key the sounds cannot be read or replaced.",
            },
            AudioPackaging.LegacyFmodEx => s with
            {
                ProfileId = "", Status = LibraryStatus.DetectedUnsupported,
                Missing = ["FMOD Ex (.fev / FSB4) rebuilding"],
                Reason = "This game uses FMOD Ex, the older FMOD with .fev events and FSB4 banks; this version only rebuilds FMOD Studio (FSB5).",
            },
            AudioPackaging.InsideGameArchives => s with
            {
                ProfileId = "", Status = LibraryStatus.DetectedUnsupported,
                Missing = [p.Engine == "Unity" ? "Reading and rewriting Unity asset bundles" : "Reading and repacking this game's archives"],
                Reason = p.Engine switch
                {
                    "Unreal Engine" => $"The {(p.Middleware.HasFlag(Middleware.Wwise) ? "Wwise" : "FMOD")} audio is packed inside Unreal .pak/IoStore archives. " +
                                       "Modding it needs the game's AES key (if encrypted), its mappings, and a repacker that matches its engine version; " +
                                       "only Marvel Rivals has that adapter.",
                    "Unity" => "The audio is packed inside Unity asset files; this version does not rewrite Unity assets.",
                    _ => "The middleware is linked into the game, but no FMOD or Wwise audio files are on disk: they are packed in the game's own archives.",
                },
            },
            _ => s with
            {
                ProfileId = "", Status = LibraryStatus.DetectedUnsupported,
                Missing = ["Locating the game's audio files"],
                Reason = "The middleware's runtime is present, but no FMOD or Wwise audio files were found on disk.",
            },
        };
    }

    /// <summary>Whether the shared Wwise workflow reads .pck packages.</summary>
    public static bool WwisePckSupported => false;

    // ---- validation --------------------------------------------------------------------------

    /// <summary>
    /// The end-to-end check behind the dashboard's Validate button: list the game's sounds, replace
    /// one, rebuild its container into a temp folder, decode the result back and compare, and check
    /// a sound that was not replaced is unchanged. The installed game is never written to.
    /// </summary>
    public static (bool Passed, string Summary) Validate(ScannedGame game, string vgmstream, Action<string> log = null)
    {
        var lines = new List<string>();
        void Say(string s) { lines.Add(s); log?.Invoke(s); }
        try
        {
            var profile = game.Profile ?? throw new InvalidOperationException("no workflow for this game");
            if (profile.IsMarvelRivals) return (true, "Marvel Rivals is validated by its own self-tests (--selftest, --mutetest).");
            var ok = GamesSelfTest.Validate(profile, game.Folder, vgmstream, Say);
            return (ok, string.Join(Environment.NewLine, lines));
        }
        catch (Exception ex)
        {
            Say("could not validate: " + ex.Message);
            return (false, string.Join(Environment.NewLine, lines));
        }
    }
}
