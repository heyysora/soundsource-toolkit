namespace SoundSource.Games;

/// <summary>SoundSource --scan / --library: the game library from the command line.</summary>
public static class LibraryCli
{
    public static int Scan(List<string> args)
    {
        var lib = GameLibrary.Load();
        for (var k = 0; k < args.Count - 1; k++)
            if (args[k] == "--add" && Directory.Exists(args[k + 1]) && !lib.ExtraFolders.Contains(args[k + 1], StringComparer.OrdinalIgnoreCase))
                lib.ExtraFolders.Add(args[k + 1]);
        var t0 = DateTime.UtcNow;
        lib.Scan(Console.WriteLine);
        Console.WriteLine($"\nScanned {lib.GamesLookedAt} installed games in {(DateTime.UtcNow - t0).TotalSeconds:0} s.");
        if (args.Contains("--validate"))
        {
            Bundled.EnsureVgmstream(out _);
            foreach (var g in lib.Games.Where(g => g.CanOpen && !g.Profile.IsMarvelRivals))
            {
                Console.WriteLine($"\n== validating {g.Name}");
                var (ok, summary) = GameLibrary.Validate(g, null, Console.WriteLine);
                g.ValidationPassed = ok;
                g.ValidatedUtc = DateTime.UtcNow;
                g.LastValidation = summary;
            }
        }
        lib.Save();
        Print(lib);
        return 0;
    }

    public static int Print() { Print(GameLibrary.Load()); return 0; }

    private static void Print(GameLibrary lib)
    {
        Console.WriteLine($"\n{lib.Games.Count} FMOD/Wwise game(s) of {lib.GamesLookedAt} installed (scanned {lib.ScannedUtc:yyyy-MM-dd HH:mm} UTC)\n");
        foreach (var grp in lib.Games.GroupBy(g => g.Status))
        {
            Console.WriteLine($"-- {grp.First().StatusLabel}");
            foreach (var g in grp)
            {
                var v = g.ValidationPassed is null ? "not validated" : g.ValidationPassed.Value ? "validation passed" : "validation FAILED";
                Console.WriteLine($"  {g.Name}  [{g.MiddlewareLabel}; {g.PackagingLabel}; {g.Launcher}; {v}]");
                Console.WriteLine($"      {g.Folder}");
                Console.WriteLine($"      evidence: {string.Join("; ", g.Evidence)}");
                if (g.Missing.Count > 0) Console.WriteLine($"      missing: {string.Join("; ", g.Missing)}");
                if (g.Status == LibraryStatus.DetectedUnsupported) Console.WriteLine($"      why: {g.Reason}");
            }
        }
    }
}
