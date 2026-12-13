using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace SoundSource.Games;

/// <summary>One installed game as a launcher (or the user) reports it.</summary>
public sealed record InstalledGame(string Name, string Folder, string Launcher);

/// <summary>
/// Finds installed games from what each launcher writes down about them: Steam's library
/// manifests, Epic's .item manifests, GOG's, Ubisoft's and EA's registry keys, Riot's product
/// settings, Xbox's XboxGames folders and Battle.net's uninstall entries. Nothing here opens a
/// game file; <see cref="MiddlewareProbe"/> does that afterwards.
/// </summary>
public static class LauncherScan
{
    private static List<InstalledGame> _cached;

    /// <summary>The launchers' games, read once per run.</summary>
    public static List<InstalledGame> Cached() => _cached ??= All();

    public static List<InstalledGame> All(IEnumerable<string> extraFolders = null)
    {
        var found = new List<InstalledGame>();
        void Try(Func<IEnumerable<InstalledGame>> source)
        {
            try { found.AddRange(source()); } catch { }
        }
        Try(Steam);
        Try(Epic);
        Try(Gog);
        Try(Ubisoft);
        Try(Ea);
        Try(Riot);
        Try(Xbox);
        Try(BattleNet);
        Try(GameFolders);
        foreach (var f in extraFolders ?? [])
            if (Directory.Exists(f)) found.Add(new InstalledGame(Path.GetFileName(f.TrimEnd('\\', '/')), f, "Added by you"));

        // One entry per folder. Epic lists every DLC against the main game's folder, and Steam
        // lists the Half-Life 2 episodes against one; the shortest name is the game's.
        return found
            .Where(g => !string.IsNullOrWhiteSpace(g.Folder) && Directory.Exists(g.Folder))
            .Select(g => g with { Folder = Path.GetFullPath(g.Folder.Replace('/', Path.DirectorySeparatorChar)).TrimEnd('\\', '/') })
            .GroupBy(g => g.Folder, StringComparer.OrdinalIgnoreCase)
            .Select(grp => grp.OrderBy(g => g.Launcher == "Added by you" ? 1 : 0).ThenBy(g => g.Name.Length).First())
            .OrderBy(g => g.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    // ---- Steam ---------------------------------------------------------------------------

    public static IEnumerable<InstalledGame> Steam()
    {
        foreach (var lib in GameRegistry.SteamLibraries())
        {
            var apps = Path.Combine(lib, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var acf in Directory.EnumerateFiles(apps, "appmanifest_*.acf"))
            {
                string text;
                try { text = File.ReadAllText(acf); } catch { continue; }
                var name = Vdf(text, "name");
                var dir = Vdf(text, "installdir");
                if (string.IsNullOrEmpty(dir)) continue;
                if (name.Contains("Redistributable", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Proton", StringComparison.OrdinalIgnoreCase) ||
                    name.StartsWith("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase)) continue;
                yield return new InstalledGame(name, Path.Combine(apps, "common", dir), "Steam");
            }
        }
    }

    private static string Vdf(string text, string key) =>
        Regex.Match(text, "\"" + key + "\"\\s+\"([^\"]*)\"", RegexOptions.IgnoreCase).Groups[1].Value;

    // ---- Epic ----------------------------------------------------------------------------

    public static IEnumerable<InstalledGame> Epic()
    {
        var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                               "Epic", "EpicGamesLauncher", "Data", "Manifests");
        if (!Directory.Exists(dir)) yield break;
        foreach (var item in Directory.EnumerateFiles(dir, "*.item"))
        {
            JsonElement j;
            try { j = JsonDocument.Parse(File.ReadAllText(item)).RootElement; } catch { continue; }
            string S(string k) => j.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : "";
            var app = S("AppName");
            var main = S("MainGameAppName");
            if (main.Length > 0 && !main.Equals(app, StringComparison.OrdinalIgnoreCase)) continue; // a DLC
            yield return new InstalledGame(S("DisplayName"), S("InstallLocation"), "Epic Games");
        }
    }

    // ---- Registry-based launchers ----------------------------------------------------------

    private static IEnumerable<(string Key, Func<string, string> Value)> Subkeys(RegistryKey root, string path)
    {
        if (!OperatingSystem.IsWindows()) yield break;
        using var key = root.OpenSubKey(path);
        if (key is null) yield break;
        foreach (var name in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(name);
            if (sub is null) continue;
            var values = sub.GetValueNames().ToDictionary(v => v, v => sub.GetValue(v)?.ToString() ?? "", StringComparer.OrdinalIgnoreCase);
            yield return (name, v => values.GetValueOrDefault(v) ?? "");
        }
    }

    public static IEnumerable<InstalledGame> Gog()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (_, v) in Subkeys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\GOG.com\Games"))
        {
            // DLCs share the game's folder and name it in their own entry; the dedupe keeps one.
            if (v("dependsOn").Length > 0) continue;
            yield return new InstalledGame(v("gameName"), v("path"), "GOG");
        }
    }

    public static IEnumerable<InstalledGame> Ubisoft()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var (_, v) in Subkeys(Registry.LocalMachine, @"SOFTWARE\WOW6432Node\Ubisoft\Launcher\Installs"))
        {
            var dir = v("InstallDir");
            if (dir.Length > 0) yield return new InstalledGame(Path.GetFileName(dir.TrimEnd('/', '\\')), dir, "Ubisoft Connect");
        }
    }

    public static IEnumerable<InstalledGame> Ea()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var root in new[] { @"SOFTWARE\WOW6432Node\Electronic Arts", @"SOFTWARE\WOW6432Node\EA Games" })
            foreach (var (name, v) in Subkeys(Registry.LocalMachine, root))
            {
                var dir = v("Install Dir");
                if (dir.Length == 0) dir = v("InstallDir");
                if (dir.Length > 0) yield return new InstalledGame(name, dir, "EA app");
            }
    }

    public static IEnumerable<InstalledGame> BattleNet()
    {
        if (!OperatingSystem.IsWindows()) yield break;
        foreach (var root in new[] { @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall",
                                     @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall" })
            foreach (var (_, v) in Subkeys(Registry.LocalMachine, root))
            {
                if (!v("Publisher").Contains("Blizzard", StringComparison.OrdinalIgnoreCase)) continue;
                var name = v("DisplayName");
                if (name.Equals("Battle.net", StringComparison.OrdinalIgnoreCase)) continue;
                var dir = v("InstallLocation");
                if (dir.Length > 0) yield return new InstalledGame(name, dir, "Battle.net");
            }
    }

    // ---- Folders people keep games in, outside any launcher -------------------------------------

    public static IEnumerable<InstalledGame> GameFolders()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed) continue;
            foreach (var name in new[] { "Games", "GOG Games", "Epic Games" })
            {
                var root = Path.Combine(drive.RootDirectory.FullName, name);
                if (!Directory.Exists(root)) continue;
                foreach (var game in Directory.EnumerateDirectories(root))
                    if (Directory.EnumerateFiles(game, "*.exe", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true }).Any())
                        yield return new InstalledGame(Path.GetFileName(game), game, "Game folder");
            }
        }
    }

    // ---- Riot and Xbox -------------------------------------------------------------------------

    public static IEnumerable<InstalledGame> Riot()
    {
        var meta = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Riot Games", "Metadata");
        if (!Directory.Exists(meta)) yield break;
        foreach (var yaml in Directory.EnumerateFiles(meta, "*.product_settings.yaml", SearchOption.AllDirectories))
        {
            string text;
            try { text = File.ReadAllText(yaml); } catch { continue; }
            var dir = Regex.Match(text, "product_install_full_path:\\s*\"([^\"]+)\"").Groups[1].Value;
            if (dir.Length == 0) continue;
            var parts = Path.GetFileName(yaml).Split('.');
            var name = parts[0].Replace('_', ' ') + (parts.Length > 2 && !parts[1].Equals("live", StringComparison.OrdinalIgnoreCase) ? " (" + parts[1].ToUpperInvariant() + ")" : "");
            if (name.Equals("Riot Client", StringComparison.OrdinalIgnoreCase)) continue;
            yield return new InstalledGame(System.Globalization.CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name.ToLowerInvariant()) switch
            {
                var n when n.StartsWith("League Of Legends") => n.Replace("League Of Legends", "League of Legends"),
                var n => n,
            }, dir, "Riot Client");
        }
    }

    public static IEnumerable<InstalledGame> Xbox()
    {
        foreach (var drive in DriveInfo.GetDrives())
        {
            if (drive.DriveType != DriveType.Fixed) continue;
            var root = Path.Combine(drive.RootDirectory.FullName, "XboxGames");
            if (!Directory.Exists(root)) continue;
            foreach (var game in Directory.EnumerateDirectories(root))
            {
                var name = Path.GetFileName(game);
                if (name.Equals("GameSave", StringComparison.OrdinalIgnoreCase)) continue;
                var content = Path.Combine(game, "Content");
                yield return new InstalledGame(name, Directory.Exists(content) ? content : game, "Xbox");
            }
        }
    }
}
