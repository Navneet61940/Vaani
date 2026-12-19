// Text side of the accuracy score: normaliser, Devanagari transliteration, edit distance, scorer. Pure and deterministic.
using System.Globalization;
using System.Text;

namespace VAANI.MicLab.Core;

/// <summary>
/// Normalises text before WER / CER. Rules, applied in this order (also in docs/MICLAB.md, "Normaliser rules (ML-a)"):
/// 1. Unicode NFC (so a precomposed nukta letter and base + nukta compare equal).
/// 2. Lower-case (invariant culture): only Latin has case.
/// 3. Devanagari digits U+0966..U+096F become ASCII 0..9.
/// 4. Optional (<see cref="NormalizeOptions.TransliterateDevanagari"/>, default off): Devanagari becomes Roman via <see cref="DevanagariTransliterator"/>.
/// 5. Apostrophes (' U+2019 U+2018 U+02BC) and zero-width joiners (U+200C U+200D) are deleted without a space ("don't" = "dont").
/// 6. Every other character that is not a letter, digit or combining mark (Devanagari matras and viram are combining marks) becomes a space: ASCII and Unicode
///    punctuation, symbols, the Devanagari danda U+0964 and double danda U+0965.
/// 7. Optional (<see cref="NormalizeOptions.SpellOutNumerals"/>, default off): a run of ASCII digits becomes English words ("9" = "nine", "120" = "one hundred twenty").
/// 8. Whitespace runs collapse to one space; the ends are trimmed.
/// Not done: no stemming, no spelling variants (kal/kl), no number-word unification across languages, no abbreviation expansion.
/// </summary>
public static class TextNormalizer
{
    public static string Normalize(string text, NormalizeOptions? o = null)
    {
        o ??= new NormalizeOptions();
        if (string.IsNullOrEmpty(text)) return "";
        var s = text.Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var sb = new StringBuilder(s.Length);
        foreach (var c in s) sb.Append(c is >= '०' and <= '९' ? (char)('0' + (c - '०')) : c);
        s = sb.ToString();
        if (o.TransliterateDevanagari) s = DevanagariTransliterator.ToRoman(s);
        sb.Clear();
        foreach (var c in s)
        {
            if (c is '\'' or '’' or '‘' or 'ʼ' or '‌' or '‍') continue;
            if (char.IsLetterOrDigit(c)) { sb.Append(c); continue; }
            var cat = CharUnicodeInfo.GetUnicodeCategory(c);
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark) { sb.Append(c); continue; }
            sb.Append(' ');
        }
        s = sb.ToString();
        if (o.SpellOutNumerals) s = SpellOut(s);
        return string.Join(' ', s.Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static string SpellOut(string s)
    {
        var sb = new StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            if (s[i] is >= '0' and <= '9')
            {
                int j = i; while (j < s.Length && s[j] is >= '0' and <= '9') j++;
                var digits = s[i..j];
                sb.Append(digits.Length <= 9 ? Words(long.Parse(digits, CultureInfo.InvariantCulture)) : string.Join(' ', digits.Select(d => Words(d - '0'))));
                i = j;
            }
            else { sb.Append(s[i]); i++; }
        }
        return sb.ToString();
    }

    private static readonly string[] Small = { "zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten", "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen" };
    private static readonly string[] Tens = { "", "", "twenty", "thirty", "forty", "fifty", "sixty", "seventy", "eighty", "ninety" };

    private static string Words(long n)
    {
        if (n < 20) return Small[n];
        if (n < 100) return Tens[n / 10] + (n % 10 == 0 ? "" : " " + Small[n % 10]);
        if (n < 1000) return Small[n / 100] + " hundred" + (n % 100 == 0 ? "" : " " + Words(n % 100));
        if (n < 1_000_000) return Words(n / 1000) + " thousand" + (n % 1000 == 0 ? "" : " " + Words(n % 1000));
        return Words(n / 1_000_000) + " million" + (n % 1_000_000 == 0 ? "" : " " + Words(n % 1_000_000));
    }
}

/// <summary>
/// Simple deterministic Devanagari to Roman table for scoring Hinglish. Consonants carry an inherent "a"; matras replace it; the virama removes it;
/// anusvara and chandrabindu give "n", visarga "h"; nukta forms (q, z, f, r, rh, kh, g); the inherent "a" is dropped at the END of a word only.
/// Limits (stated, not hidden): no schwa deletion inside words (Devanagari "कमला" gives "kamala", people write "kamla"); no ITRANS / ISO 15919 fidelity;
/// long vowels are doubled (aa, ee, oo); a Roman spelling can have several accepted forms (kal / kl, hai / hain, aap / ap), so WER for Hinglish is
/// approximate and only meaningful as a comparison between runs, not as an absolute number.
/// </summary>
public static class DevanagariTransliterator
{
    private static readonly Dictionary<char, string> Independent = new()
    {
        ['अ'] = "a", ['आ'] = "aa", ['इ'] = "i", ['ई'] = "ee", ['उ'] = "u", ['ऊ'] = "oo", ['ऋ'] = "ri", ['ए'] = "e", ['ऐ'] = "ai",
        ['ओ'] = "o", ['औ'] = "au", ['ऑ'] = "o", ['ऍ'] = "e", ['ऎ'] = "e", ['ऒ'] = "o",
    };

    private static readonly Dictionary<char, string> Matra = new()
    {
        ['ा'] = "aa", ['ि'] = "i", ['ी'] = "ee", ['ु'] = "u", ['ू'] = "oo", ['ृ'] = "ri", ['े'] = "e", ['ै'] = "ai",
        ['ो'] = "o", ['ौ'] = "au", ['ॉ'] = "o", ['ॅ'] = "e", ['ॆ'] = "e", ['ॊ'] = "o",
    };

    private static readonly Dictionary<char, string> Consonant = new()
    {
        ['क'] = "k", ['ख'] = "kh", ['ग'] = "g", ['घ'] = "gh", ['ङ'] = "ng", ['च'] = "ch", ['छ'] = "chh", ['ज'] = "j", ['झ'] = "jh", ['ञ'] = "ny",
        ['ट'] = "t", ['ठ'] = "th", ['ड'] = "d", ['ढ'] = "dh", ['ण'] = "n", ['त'] = "t", ['थ'] = "th", ['द'] = "d", ['ध'] = "dh", ['न'] = "n",
        ['प'] = "p", ['फ'] = "ph", ['ब'] = "b", ['भ'] = "bh", ['म'] = "m", ['य'] = "y", ['र'] = "r", ['ल'] = "l", ['व'] = "v",
        ['श'] = "sh", ['ष'] = "sh", ['स'] = "s", ['ह'] = "h", ['ळ'] = "l",
    };

    /// <summary>Base consonant + nukta U+093C.</summary>
    private static readonly Dictionary<char, string> Nukta = new()
    {
        ['क'] = "q", ['ख'] = "kh", ['ग'] = "g", ['ज'] = "z", ['ड'] = "r", ['ढ'] = "rh", ['फ'] = "f", ['य'] = "y",
    };

    private const char Virama = '्', NuktaMark = '़', Anusvara = 'ं', Chandrabindu = 'ँ', Visarga = 'ः';

    public static bool ContainsDevanagari(string text)
    {
        if (string.IsNullOrEmpty(text)) return false;
        foreach (var c in text) if (c is >= 'ऀ' and <= 'ॿ') return true;
        return false;
    }

    private static bool IsDevaWordChar(char c) => c is >= 'ऀ' and <= 'ॣ' || c is >= '०' and <= 'ॿ';

    public static string ToRoman(string text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var s = text.Normalize(NormalizationForm.FormC);
        var sb = new StringBuilder(s.Length + 8);
        for (int i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (Independent.TryGetValue(c, out var iv)) { sb.Append(iv); continue; }
            if (c == 'ॐ') { sb.Append("om"); continue; }
            if (c is >= '०' and <= '९') { sb.Append((char)('0' + (c - '०'))); continue; }
            if (c is '।' or '॥') { sb.Append('.'); continue; }
            if (c == Anusvara || c == Chandrabindu) { sb.Append('n'); continue; }
            if (c == Visarga) { sb.Append('h'); continue; }
            if (Matra.TryGetValue(c, out var mv)) { sb.Append(mv); continue; } // a stray matra (no consonant before it)
            if (c is Virama or NuktaMark) continue;
            if (Consonant.ContainsKey(c))
            {
                // ज्ञ is spoken "gya" in Hindi
                if (c == 'ज' && i + 2 < s.Length && s[i + 1] == Virama && s[i + 2] == 'ञ')
                {
                    sb.Append("gy"); i += 2;
                    AppendVowel(sb, s, ref i);
                    continue;
                }
                int j = i;
                string cons;
                if (j + 1 < s.Length && s[j + 1] == NuktaMark && Nukta.TryGetValue(c, out var nv)) { cons = nv; j++; }
                else if (j + 1 < s.Length && s[j + 1] == NuktaMark) { cons = Consonant[c]; j++; }
                else cons = Consonant[c];
                sb.Append(cons);
                i = j;
                AppendVowel(sb, s, ref i);
                continue;
            }
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>After a consonant ended at s[i]: appends the matra / inherent "a" / nothing (virama), advancing i over what was consumed.</summary>
    private static void AppendVowel(StringBuilder sb, string s, ref int i)
    {
        int n = i + 1;
        if (n < s.Length && s[n] == Virama) { i = n; return; }
        if (n < s.Length && Matra.TryGetValue(s[n], out var mv)) { sb.Append(mv); i = n; return; }
        // inherent "a": dropped only when the word ends here (next char is not part of a Devanagari word)
        var endsWord = n >= s.Length || !IsDevaWordChar(s[n]);
        if (!endsWord) sb.Append('a');
    }
}

/// <summary>Levenshtein edit distance with the substitution / deletion / insertion counts of one optimal alignment (ties prefer match/substitute, then delete, then insert).</summary>
public static class ErrorRate
{
    public static EditResult Wer(string normRef, string normHyp)
        => Align(Words(normRef), Words(normHyp));

    /// <summary>CER over characters with spaces removed.</summary>
    public static EditResult Cer(string normRef, string normHyp)
        => Align(Chars(normRef), Chars(normHyp));

    private static string[] Words(string s) => (s ?? "").Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);
    private static string[] Chars(string s)
    {
        var l = new List<string>();
        foreach (var c in s ?? "") if (!char.IsWhiteSpace(c)) l.Add(c.ToString());
        return l.ToArray();
    }

    private static EditResult Align(string[] r, string[] h)
    {
        int n = r.Length, m = h.Length;
        var d = new int[n + 1, m + 1];
        for (int i = 0; i <= n; i++) d[i, 0] = i;
        for (int j = 0; j <= m; j++) d[0, j] = j;
        for (int i = 1; i <= n; i++)
            for (int j = 1; j <= m; j++)
                d[i, j] = Math.Min(Math.Min(d[i - 1, j] + 1, d[i, j - 1] + 1), d[i - 1, j - 1] + (r[i - 1] == h[j - 1] ? 0 : 1));
        int sub = 0, del = 0, ins = 0, x = n, y = m;
        while (x > 0 || y > 0)
        {
            if (x > 0 && y > 0 && d[x, y] == d[x - 1, y - 1] + (r[x - 1] == h[y - 1] ? 0 : 1)) { if (r[x - 1] != h[y - 1]) sub++; x--; y--; }
            else if (x > 0 && d[x, y] == d[x - 1, y] + 1) { del++; x--; }
            else { ins++; y--; }
        }
        return new EditResult(sub, del, ins, n);
    }
}

public static class AccuracyScorer
{
    /// <summary>
    /// Hinglish: both sides are transliterated (Devanagari to Roman) before comparing. Other languages: if reference and hypothesis are in the same script
    /// (both Devanagari, or neither) they are compared as they are; if the scripts differ (for example a Hindi reference in Devanagari and a Roman hypothesis)
    /// both sides are transliterated. The comparison that was applied is stated in <see cref="AccuracyItem.Comparison"/>.
    /// </summary>
    public static AccuracyItem Score(ReferenceSentence r, string hypothesis, string? takeId, bool synthetic, TranscribeResult? result)
    {
        hypothesis ??= "";
        var refDev = DevanagariTransliterator.ContainsDevanagari(r.Text);
        var hypDev = DevanagariTransliterator.ContainsDevanagari(hypothesis);
        bool roman; string how;
        if (r.Language == LabLanguage.Hinglish) { roman = true; how = "Roman: both sides transliterated (Hinglish)"; }
        else if (refDev != hypDev) { roman = true; how = "Roman: both sides transliterated (script differs: reference " + (refDev ? "Devanagari" : "Roman") + ", hypothesis " + (hypDev ? "Devanagari" : "Roman") + ")"; }
        else { roman = false; how = refDev ? "Devanagari: compared as written" : "Roman/Latin: compared as written"; }
        var o = new NormalizeOptions(TransliterateDevanagari: roman);
        var nr = TextNormalizer.Normalize(r.Text, o);
        var nh = TextNormalizer.Normalize(hypothesis, o);
        return new AccuracyItem(r, hypothesis, nr, nh, ErrorRate.Wer(nr, nh), ErrorRate.Cer(nr, nh), takeId, synthetic, result, how);
    }

    /// <summary>Per-language mean WER / CER (mean of the sentence rates), overall = micro average (total errors / total reference words or characters), worst = highest WER first.</summary>
    public static AccuracySummary Summarize(IEnumerable<AccuracyItem> items, int worst = 5)
    {
        var list = (items ?? Array.Empty<AccuracyItem>()).ToList();
        var per = list.GroupBy(i => i.Reference.Language).OrderBy(g => g.Key)
            .Select(g => new LanguageAverage(g.Key, g.Count(), g.Average(i => i.Wer.Rate), g.Average(i => i.Cer.Rate))).ToList();
        var worstItems = list.OrderByDescending(i => i.Wer.Rate).ThenByDescending(i => i.Cer.Rate).Take(Math.Max(0, worst)).ToList();
        double Micro(Func<AccuracyItem, EditResult> f)
        {
            var d = list.Sum(i => f(i).Distance); var n = list.Sum(i => f(i).RefCount);
            return n == 0 ? (d == 0 ? 0 : 1) : d / (double)n;
        }
        return new AccuracySummary(list, per, worstItems, Micro(i => i.Wer), Micro(i => i.Cer));
    }
}
