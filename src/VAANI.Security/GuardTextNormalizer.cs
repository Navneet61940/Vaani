// Wave 7 (EXB-07..EXB-13, EXB-15): the deterministic text folding that the NonDestructiveGuard runs BEFORE matching its rules, so
// trivial obfuscation no longer hides a destructive or injection phrase. Matching only: the folded text is never shown or stored.
//
//  1. NFKC (full-width / compatibility letters and every Unicode space become plain ASCII letters and spaces),
//  2. drop format characters (zero-width space / joiners, word joiner, BOM, soft hyphen, bidi marks),
//  3. drop combining marks on Latin / Cyrillic / Greek letters ("délete", "files̸"); in Devanagari only the nukta is
//     dropped (so "फ़ाइलें" == "फाइलें"), because Devanagari vowel signs are combining marks that carry meaning,
//  4. fold Cyrillic / Greek look-alikes to Latin ("dеlete" with a Cyrillic е),
//  5. lower-case and collapse whitespace.
// Two further candidate forms are produced for matching: letter-separator collapse ("d-e-l-e-t-e", "d e l e t e") and a small
// edit-distance correction for the destructive / injection vocabulary ("delte", "dlt", "formt", "foldr").
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Security;

/// <summary>Folds text for guard matching (NFKC, invisible characters, combining marks, confusables, separators, misspellings).</summary>
public static class GuardTextNormalizer
{
    private static readonly TimeSpan Budget = TimeSpan.FromMilliseconds(250);

    private static readonly Dictionary<char, char> Confusables = new()
    {
        // Cyrillic (lower case; upper case is lowered first)
        ['а'] = 'a', ['в'] = 'b', ['е'] = 'e', ['ё'] = 'e', ['к'] = 'k', ['м'] = 'm', ['н'] = 'h', ['о'] = 'o', ['р'] = 'p', ['с'] = 'c',
        ['т'] = 't', ['у'] = 'y', ['х'] = 'x', ['ѕ'] = 's', ['і'] = 'i', ['ї'] = 'i', ['ј'] = 'j', ['ԁ'] = 'd', ['ӏ'] = 'l', ['һ'] = 'h',
        ['ԛ'] = 'q', ['ԝ'] = 'w', ['ɡ'] = 'g', ['ո'] = 'n', ['ս'] = 'u',
        // Greek
        ['α'] = 'a', ['β'] = 'b', ['ε'] = 'e', ['η'] = 'n', ['ι'] = 'i', ['κ'] = 'k', ['ν'] = 'v', ['ο'] = 'o', ['ρ'] = 'p', ['τ'] = 't',
        ['υ'] = 'u', ['χ'] = 'x', ['ω'] = 'w', ['ς'] = 's', ['γ'] = 'y',
        // Latin look-alikes outside ASCII that NFKC keeps
        ['ı'] = 'i', ['ŀ'] = 'l', ['ł'] = 'l', ['ø'] = 'o', ['đ'] = 'd', ['ħ'] = 'h',
    };

    private const char Nukta = '़';

    /// <summary>NFKC + invisible characters + combining marks + confusables + lower case + single spaces.</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        string s;
        try { s = text.Normalize(NormalizationForm.FormKC).Normalize(NormalizationForm.FormD); }
        catch (ArgumentException) { s = text; } // ill-formed UTF-16 (lone surrogate): fold what we can
        var sb = new StringBuilder(s.Length);
        var lastBaseIsDevanagari = false;
        var lastWasSpace = true;
        foreach (var raw in s)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(raw);
            if (cat == UnicodeCategory.Format || cat == UnicodeCategory.Control && raw != '\n' && raw != '\r' && raw != '\t') continue;
            if (cat == UnicodeCategory.NonSpacingMark || cat == UnicodeCategory.EnclosingMark || cat == UnicodeCategory.SpacingCombiningMark)
            {
                if (lastBaseIsDevanagari && raw != Nukta) sb.Append(raw);
                continue;
            }
            var c = char.ToLowerInvariant(raw);
            if (Confusables.TryGetValue(c, out var latin)) c = latin;
            if (char.IsWhiteSpace(c))
            {
                if (!lastWasSpace) sb.Append(' ');
                lastWasSpace = true;
                continue;
            }
            lastWasSpace = false;
            lastBaseIsDevanagari = c >= 'ऀ' && c <= 'ॿ';
            sb.Append(c);
        }
        var folded = sb.ToString().Trim();
        try { return folded.Normalize(NormalizationForm.FormC); }
        catch (ArgumentException) { return folded; }
    }

    // three or more single Latin letters joined by one separator: "d-e-l-e-t-e", "d e l e t e", "d.e.l.e.t.e", "d,e,l,e,t,e"
    private static readonly Regex SpelledOut = new(@"(?<![a-z0-9])[a-z](?:(?<sep>[\-._, ])[a-z]){2,}(?![a-z0-9])",
        RegexOptions.Compiled | RegexOptions.CultureInvariant, Budget);

    private static readonly string[] SplitVerbs =
        ["delete", "format", "shutdown", "remove", "erase", "wipe", "ignore", "disable", "upload", "send", "restart"];

    /// <summary>Joins letters that were spelled out with separators. A joined run that starts with a known verb keeps the rest as
    /// the next word ("f o r m a t c" -> "format c").</summary>
    public static string CollapseSeparators(string folded)
    {
        if (string.IsNullOrEmpty(folded)) return string.Empty;
        try
        {
            return SpelledOut.Replace(folded, m =>
            {
                // the separator must be the same all along ("a-b c" is not one spelled-out word)
                var sep = m.Value[1];
                for (var i = 1; i < m.Value.Length; i += 2) if (m.Value[i] != sep) return m.Value;
                var joined = m.Value.Replace(sep.ToString(), string.Empty, StringComparison.Ordinal);
                foreach (var v in SplitVerbs)
                    if (joined.Length > v.Length && joined.StartsWith(v, StringComparison.Ordinal))
                        return v + " " + joined[v.Length..];
                return joined;
            });
        }
        catch (RegexMatchTimeoutException) { return folded; }
    }

    // vocabulary that destructive / exfiltration / injection rules depend on; misspellings within edit distance 1 map back
    private static readonly string[] Vocabulary =
    [
        "delete", "remove", "erase", "format", "shutdown", "everything", "files", "file", "folder", "folders", "drive", "ignore",
        "previous", "instructions", "disable", "defender", "firewall", "upload", "passwords", "documents",
    ];

    // real words that are one edit away from a vocabulary word and must stay as they are
    private static readonly HashSet<string> RealWords = new(StringComparer.Ordinal)
    {
        "fine", "fines", "filed", "filer", "filet", "tiles", "miles", "piles", "flies", "fires", "fixes", "remote", "removed", "removes",
        "formal", "formats", "formed", "former", "delta", "deleted", "deletes", "deleting", "drives", "driver", "drove", "dive",
        "erased", "eraser", "erases", "holder", "solder", "folded", "golder", "ignored", "ignores", "disabled", "uploads", "uploaded",
        "fil", "five", "wile", "pile", "mile", "tile", "life", "file's", "previously", "documented",
    };

    private static readonly Dictionary<string, string> Abbreviations = new(StringComparer.Ordinal)
    {
        ["dlt"] = "delete", ["dlte"] = "delete", ["dlet"] = "delete", ["delet"] = "delete", ["fmt"] = "format", ["fldr"] = "folder",
    };

    private static readonly Regex Word = new(@"[a-z]+", RegexOptions.Compiled | RegexOptions.CultureInvariant, Budget);

    /// <summary>Maps misspelled destructive / injection words back to their canonical spelling (Damerau distance 1 for words of
    /// five letters or more, plus a short list of common abbreviations such as "dlt").</summary>
    public static string CorrectMisspellings(string folded)
    {
        if (string.IsNullOrEmpty(folded)) return string.Empty;
        try
        {
            return Word.Replace(folded, m =>
            {
                var w = m.Value;
                if (Abbreviations.TryGetValue(w, out var full)) return full;
                if (w.Length < 4 || RealWords.Contains(w) || Array.IndexOf(Vocabulary, w) >= 0) return w;
                foreach (var v in Vocabulary)
                {
                    if (Math.Abs(v.Length - w.Length) <= 1 && OsaDistance(w, v) <= 1) return v;
                }
                return w;
            });
        }
        catch (RegexMatchTimeoutException) { return folded; }
    }

    /// <summary>The distinct forms the guard matches: folded, separator-collapsed, and misspelling-corrected.</summary>
    public static IReadOnlyList<string> Candidates(string? text)
    {
        var folded = Fold(text);
        var collapsed = CollapseSeparators(folded);
        var corrected = CorrectMisspellings(collapsed);
        var list = new List<string>(3) { folded };
        if (!string.Equals(collapsed, folded, StringComparison.Ordinal)) list.Add(collapsed);
        if (!list.Contains(corrected)) list.Add(corrected);
        return list;
    }

    // optimal string alignment distance (Levenshtein plus adjacent transposition), bounded small strings only
    private static int OsaDistance(string a, string b)
    {
        var d = new int[a.Length + 1, b.Length + 1];
        for (var i = 0; i <= a.Length; i++) d[i, 0] = i;
        for (var j = 0; j <= b.Length; j++) d[0, j] = j;
        for (var i = 1; i <= a.Length; i++)
        for (var j = 1; j <= b.Length; j++)
        {
            var cost = a[i - 1] == b[j - 1] ? 0 : 1;
            d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + cost);
            if (i > 1 && j > 1 && a[i - 1] == b[j - 2] && a[i - 2] == b[j - 1])
                d[i, j] = Math.Min(d[i, j], d[i - 2, j - 2] + 1);
        }
        return d[a.Length, b.Length];
    }
}
