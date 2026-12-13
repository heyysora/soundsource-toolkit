using SoundSource.Core;

namespace SoundSource.Games;

/// <summary>
/// Looks at a folder and says what audio it holds and which module can work with it -- or why
/// none can yet. This is what keeps the application honest about "FMOD games": an FMOD game is
/// workable when its banks are plain FSB5, and the answer for the others is a sentence naming
/// what is missing, not a load that fails halfway.
/// </summary>
public static class GameDetect
{
    public sealed record Report(string Folder, string SuggestedProfileId, bool Workable,
                                IReadOnlyList<string> Lines, IReadOnlyDictionary<string, int> Counts)
    {
        public string Text => string.Join(Environment.NewLine, Lines);
    }

    private static readonly string[] Interesting =
        [".bnk", ".wem", ".pck", ".bank", ".fsb", ".pak", ".utoc", ".ucas", ".fev", ".fsb4"];

    public static Report Inspect(string folder, int maxFiles = 200_000)
    {
        var lines = new List<string>();
        var counts = Interesting.ToDictionary(e => e, _ => 0, StringComparer.OrdinalIgnoreCase);
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
            return new Report(folder, null, false, ["That folder does not exist."], counts);

        var banks = new List<string>();
        var seen = 0;
        try
        {
            foreach (var f in Directory.EnumerateFiles(folder, "*", new EnumerationOptions
                     { RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 8 }))
            {
                if (++seen > maxFiles) break;
                var ext = Path.GetExtension(f);
                if (counts.ContainsKey(ext)) counts[ext]++;
                if (ext.Equals(".bank", StringComparison.OrdinalIgnoreCase) && banks.Count < 12) banks.Add(f);
            }
        }
        catch (Exception ex) { lines.Add("Could not read every subfolder: " + ex.Message); }

        int C(string e) => counts[e];
        string suggested = null;
        var workable = false;

        if (C(".bank") + C(".fsb") > 0)
        {
            var plain = 0; var encrypted = 0; var metaOnly = 0;
            foreach (var b in banks)
            {
                var l = FmodBank.Locate(b);
                if (l.HasAudio) plain++; else if (l.Problem is null) metaOnly++; else encrypted++;
            }
            lines.Add($"FMOD: {C(".bank")} .bank and {C(".fsb")} .fsb file(s).");
            if (banks.Count > 0)
                lines.Add($"  Of {banks.Count} bank(s) checked: {plain} readable, {metaOnly} metadata only, {encrypted} encrypted or unknown.");
            if (plain > 0 || C(".fsb") > 0) { suggested = GameRegistry.AnyFmodId; workable = true; }
            else if (encrypted > 0)
                lines.Add("  These banks need the game's FMOD encryption key. That is a dedicated module " +
                          "(the key, and confirmation the game accepts re-keyed banks), not something a folder profile can do.");
        }
        if (C(".fsb4") + C(".fev") > 0)
            lines.Add($"FMOD Ex (pre-Studio): {C(".fev")} .fev, {C(".fsb4")} .fsb4. Not supported: FSB4 and FEV1 need their own reader and writer.");

        if (C(".bnk") + C(".wem") > 0)
        {
            lines.Add($"Wwise: {C(".bnk")} .bnk and {C(".wem")} .wem file(s).");
            suggested ??= GameRegistry.AnyWwiseId;
            workable = true;
        }
        if (C(".pck") > 0)
            lines.Add($"Wwise file packages: {C(".pck")} .pck. Not read yet: the sounds inside a .pck need an " +
                      "unpacker and a repacker (a dedicated module). Loose .bnk/.wem next to them are still usable.");
        if (C(".pak") + C(".utoc") > 0)
            lines.Add($"Unreal archives: {C(".pak")} .pak, {C(".utoc")} .utoc. Audio inside them needs that game's AES key, " +
                      "mappings and its own mod packaging, which today exists only for Marvel Rivals.");

        if (lines.Count == 0)
            lines.Add("No Wwise or FMOD audio files found here. Choose the game's install folder, or the folder its audio sits in.");
        else if (!workable)
            lines.Add("Nothing here is workable with the current modules.");

        foreach (var known in GameRegistry.All.Where(p => !p.IsGeneric && !p.IsMarvelRivals))
            if (!string.IsNullOrEmpty(known.AudioSubfolder) &&
                (Directory.Exists(Path.Combine(folder, known.AudioSubfolder)) ||
                 folder.TrimEnd('\\', '/').EndsWith(known.AudioSubfolder, StringComparison.OrdinalIgnoreCase)))
            {
                suggested = known.Id;
                lines.Insert(0, $"This looks like {known.Name}.");
            }

        return new Report(folder, suggested, workable, lines, counts);
    }
}
