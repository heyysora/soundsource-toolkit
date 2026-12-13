namespace SoundSource;

/// <summary>
/// What the filter box above the list means, kept out of the window so it can be checked
/// without one (<c>--soundfilter</c>).
///
/// One word behaves exactly as the box always did: a row is kept when the word appears in
/// its event, subtitle, media id, .bnk, notes or category, or names its test number. More
/// than one word narrows instead of failing: "ult groot" keeps the rows that mention both,
/// wherever each one is, where the old box looked for the literal phrase "ult groot" and
/// found nothing. A phrase in double quotes is still matched as written, and a word with a
/// leading minus drops the rows that have it.
/// </summary>
public static class SoundFilter
{
    /// <summary>One piece of a query: the text, and whether it removes rather than keeps.</summary>
    public readonly record struct Term(string Text, bool Exclude);

    /// <summary>
    /// The query split into terms. Whitespace separates them; a double-quoted run is one term
    /// however many spaces it holds, and an unclosed quote runs to the end. A minus in front of
    /// a word or a quote excludes it; a minus on its own is just a minus to look for.
    /// </summary>
    public static List<Term> Parse(string query)
    {
        var terms = new List<Term>();
        if (string.IsNullOrWhiteSpace(query)) return terms;

        var q = query.Trim();
        var i = 0;
        while (i < q.Length)
        {
            if (char.IsWhiteSpace(q[i])) { i++; continue; }

            var exclude = false;
            if (q[i] == '-' && i + 1 < q.Length && !char.IsWhiteSpace(q[i + 1]))
            {
                exclude = true;
                i++;
            }

            string text;
            if (q[i] == '"')
            {
                var close = q.IndexOf('"', i + 1);
                text = close < 0 ? q[(i + 1)..] : q[(i + 1)..close];
                i = close < 0 ? q.Length : close + 1;
            }
            else
            {
                var start = i;
                while (i < q.Length && !char.IsWhiteSpace(q[i])) i++;
                text = q[start..i];
            }

            if (text.Length > 0) terms.Add(new Term(text, exclude));
        }
        return terms;
    }

    /// <summary>The rows the query keeps, in the order they came.</summary>
    public static IEnumerable<SoundRow> Apply(IEnumerable<SoundRow> rows, string query)
    {
        var terms = Parse(query);
        return terms.Count == 0 ? rows : rows.Where(r => Matches(r, terms));
    }

    public static bool Matches(SoundRow row, string query) => Matches(row, Parse(query));

    public static bool Matches(SoundRow row, IReadOnlyList<Term> terms)
    {
        foreach (var t in terms)
            if (Hit(row, t.Text) == t.Exclude) return false;
        return true;
    }

    /// <summary>Whether one term appears anywhere a reader would look for it on this row.</summary>
    private static bool Hit(SoundRow r, string term) =>
        Has(r.Display, term) ||
        Has(r.Subtitle, term) ||
        r.MediaId.ToString().Contains(term, StringComparison.Ordinal) ||
        Has(r.Bank, term) ||
        Has(r.Notes, term) ||
        Has(r.Category, term) ||
        Has(r.CategoryEnglish, term) ||
        // Clips are spoken zero-padded, so "042" and "#42" both find test number 42.
        (int.TryParse(term.TrimStart('#'), out var n) && r.TestNumber == n);

    private static bool Has(string field, string term) =>
        !string.IsNullOrEmpty(field) && field.Contains(term, StringComparison.OrdinalIgnoreCase);

    // ---- the check ---------------------------------------------------------

    /// <summary>SoundSource --soundfilter</summary>
    public static int SelfTest()
    {
        void W(string s) => Console.WriteLine(s);
        var fails = 0;
        void Check(string what, bool ok, string detail = null)
        {
            W($"  {(ok ? "ok  " : "FAIL")}  {what}" + (detail is null ? "" : $"   {detail}"));
            if (!ok) fails++;
        }

        SoundRow Row(uint id, string evt, string sub = "", string bank = "bnk_vo", string notes = "",
                     string cat = "", string catEn = null, int? test = null) =>
            new() { MediaId = id, EventName = evt, Subtitle = sub, Bank = bank, Notes = notes,
                    Category = cat, CategoryEnglish = catEn, TestNumber = test };

        var rows = new List<SoundRow>
        {
            Row(1001, "Play_Groot_Ult", "I am Groot!", notes: "loud one"),
            Row(1002, "Play_Groot_Kill", "We are Groot.", cat: "语音", catEn: "Voice"),
            Row(1003, "Play_Rocket_Ult", "Light 'em up!", bank: "bnk_rocket", test: 42),
            Row(2004, "Play_Footstep", "", bank: "bnk_sfx", cat: "脚步"),
        };
        string Ids(string q) => string.Join(",", Apply(rows, q).Select(r => r.MediaId));

        W("parsing");
        Check("empty query is no terms", Parse("   ").Count == 0);
        Check("words split on whitespace", Parse("a  b\tc").Select(t => t.Text).SequenceEqual(["a", "b", "c"]));
        Check("a quoted phrase is one term", Parse("\"i am\" groot").Select(t => t.Text).SequenceEqual(["i am", "groot"]));
        Check("an unclosed quote runs to the end", Parse("\"i am groot").Single().Text == "i am groot");
        Check("a leading minus excludes", Parse("-ult") is [{ Text: "ult", Exclude: true }]);
        Check("a lone minus is text", Parse("-") is [{ Text: "-", Exclude: false }]);

        W("");
        W("matching");
        Check("nothing typed keeps every row", Ids("") == "1001,1002,1003,2004", Ids(""));
        Check("one word works as it always did", Ids("groot") == "1001,1002", Ids("groot"));
        Check("case is ignored", Ids("GROOT") == "1001,1002", Ids("GROOT"));
        Check("media id", Ids("1003") == "1003", Ids("1003"));
        Check("several words narrow, wherever each one is", Ids("ult groot") == "1001", Ids("ult groot"));
        Check("a quoted phrase is matched as written", Ids("\"we are\"") == "1002", Ids("\"we are\""));
        Check("a minus drops rows", Ids("ult -rocket") == "1001", Ids("ult -rocket"));
        Check("notes are searched", Ids("loud") == "1001", Ids("loud"));
        Check("the .bnk is searched", Ids("bnk_sfx") == "2004", Ids("bnk_sfx"));
        Check("the game's Chinese category is searched", Ids("脚步") == "2004", Ids("脚步"));
        Check("the English category is searched", Ids("voice") == "1002", Ids("voice"));
        Check("a test number, padded or hashed", Ids("#042") == "1003" && Ids("42") == "1003", Ids("#042"));
        Check("a word nothing has keeps nothing", Ids("nothing matches this") == "", Ids("nothing matches this"));

        W("");
        W(fails == 0 ? "ALL CHECKS PASSED" : $"{fails} CHECK(S) FAILED");
        return fails == 0 ? 0 : 1;
    }
}
