using System.Text;

namespace VAANI.Storage.Text;

/// <summary>
/// Deterministic Devanagari -> Roman transliteration used by cross-script knowledge search (WAVE2 item A3.6).
/// Pure, no model, no network. Written new for Vaani (no legacy source).
///
/// Output is the "marked" Roman form:
///  - long vowels are kept distinct as upper case A / I / U (so same-script keys can keep कल vs काल apart);
///    the cross-script key lower-cases them (see <see cref="PhoneticKey"/>);
///  - nukta is dropped (क़=क, ज़=ज, फ़=फ, ड़=ड, ढ़=ढ): people type both spellings, so both meet;
///  - anusvara / chandrabindu / any nasal before p,b become "n" (हिंदी = हिन्दी = "hindI", संबंध = सम्बन्ध);
///  - visarga is "h" at the end of a word and dropped inside one (नमः = namah, दुःख = dukh);
///  - inherent-schwa deletion: word-final schwa is dropped (घर = ghar) unless the word has only one syllable (न = na)
///    or ends in a conjunct whose last letter is र / य / व (मित्र = mitra); a medial schwa is dropped in the
///    context V C _ C V scanned right to left, never creating a three-consonant cluster
///    (नौकरी = naukrI, कमरा = kamrA, समझना = samajhnA, ज़िंदगी = jindagI). A chandrabindu only nasalises the
///    vowel before it (हँसना = hansnA); an anusvara counts as a consonant there (so ज़िंदगी keeps its schwa).
/// </summary>
public static class DevanagariTransliterator
{
    private enum Kind { Consonant, Vowel, Nasal, Visarga, Literal }

    private sealed class Element
    {
        public Kind Kind;
        public string Text = "";
        public char Letter;           // base consonant code point (for the r/y/v final rule)
        public string? Matra;          // consonant only: null = inherent schwa, "" = halant (killed), else matra text
        public bool SchwaDeleted;
        public bool VowelNasalisation; // chandrabindu: nasalises the vowel, is not a consonant

        public bool HasVowel => Kind switch
        {
            Kind.Vowel => true,
            Kind.Consonant => Matra is { Length: > 0 } || (Matra is null && !SchwaDeleted),
            _ => false
        };
    }

    public static bool IsDevanagari(char c) => c >= '\u0900' && c <= '\u097F';

    public static bool IsDevanagariConsonant(char c) =>
        (c >= '\u0915' && c <= '\u0939') || (c >= '\u0958' && c <= '\u095F');

    /// <summary>Transliterates one Devanagari token to the marked Roman form (see type summary).</summary>
    public static string ToMarkedRoman(string token)
    {
        if (string.IsNullOrEmpty(token)) return string.Empty;
        var els = Parse(token);
        DeleteSchwas(els);
        var sb = new StringBuilder(token.Length * 2);
        for (int i = 0; i < els.Count; i++)
        {
            var e = els[i];
            switch (e.Kind)
            {
                case Kind.Consonant:
                    sb.Append(e.Text);
                    if (e.Matra is null) { if (!e.SchwaDeleted) sb.Append('a'); }
                    else sb.Append(e.Matra);
                    break;
                case Kind.Vowel:
                case Kind.Literal:
                    sb.Append(e.Text);
                    break;
                case Kind.Nasal:
                    sb.Append('n');
                    break;
                case Kind.Visarga:
                    if (i == els.Count - 1) sb.Append('h');
                    break;
            }
        }
        return CanonicalNasal(sb.ToString());
    }

    /// <summary>A nasal before a labial is written m or n interchangeably (sambandh / sanbandh): canonical "n".</summary>
    internal static string CanonicalNasal(string s)
    {
        if (s.IndexOf('m') < 0) return s;
        var chars = s.ToCharArray();
        for (int i = 0; i + 1 < chars.Length; i++)
        {
            if (chars[i] == 'm' && (chars[i + 1] == 'p' || chars[i + 1] == 'b')) chars[i] = 'n';
        }
        return new string(chars);
    }

    private static List<Element> Parse(string token)
    {
        var els = new List<Element>(token.Length);
        foreach (var c in token)
        {
            if (c == '\u200C' || c == '\u200D' || c == '\u093C') continue; // ZWNJ, ZWJ, nukta (collapsed to base)

            var cons = Consonant(c);
            if (cons is not null)
            {
                els.Add(new Element { Kind = Kind.Consonant, Text = cons, Letter = BaseLetter(c) });
                continue;
            }

            var matra = Matra(c);
            if (matra is not null)
            {
                if (els.Count > 0 && els[^1].Kind == Kind.Consonant && els[^1].Matra is null)
                    els[^1].Matra = matra;
                else
                    els.Add(new Element { Kind = Kind.Vowel, Text = matra }); // stray matra: keep its sound
                continue;
            }

            if (c == '\u094D') // halant / virama
            {
                if (els.Count > 0 && els[^1].Kind == Kind.Consonant && els[^1].Matra is null) els[^1].Matra = "";
                continue;
            }

            if (c is '\u0900' or '\u0901' or '\u0902') { els.Add(new Element { Kind = Kind.Nasal, VowelNasalisation = c != '\u0902' }); continue; }
            if (c == '\u0903') { els.Add(new Element { Kind = Kind.Visarga }); continue; }

            var vowel = IndependentVowel(c);
            if (vowel is not null) { els.Add(new Element { Kind = Kind.Vowel, Text = vowel }); continue; }

            if (c >= '\u0966' && c <= '\u096F') { els.Add(new Element { Kind = Kind.Literal, Text = ((char)('0' + (c - '\u0966'))).ToString() }); continue; }
            if (char.IsAsciiLetterOrDigit(c)) { els.Add(new Element { Kind = Kind.Literal, Text = char.ToLowerInvariant(c).ToString() }); continue; }
            // avagraha, accents, other signs: no sound in the key
        }
        return els;
    }

    private static void DeleteSchwas(List<Element> els)
    {
        int n = els.Count;
        if (n == 0) return;

        // Word-final schwa.
        var last = els[n - 1];
        if (last.Kind == Kind.Consonant && last.Matra is null)
        {
            bool vowelBefore = false;
            for (int i = 0; i < n - 1; i++) if (els[i].HasVowel) { vowelBefore = true; break; }
            bool conjunctRyv = n >= 2 && els[n - 2].Kind == Kind.Consonant && els[n - 2].Matra == "" &&
                               last.Letter is '\u0930' or '\u092F' or '\u0935';
            if (vowelBefore && !conjunctRyv) last.SchwaDeleted = true;
        }

        // Medial schwa: V C [a] C V, right to left.
        for (int i = n - 2; i >= 1; i--)
        {
            var e = els[i];
            if (e.Kind != Kind.Consonant || e.Matra is not null || e.SchwaDeleted) continue;
            var prev = els[i - 1];
            // chandrabindu only nasalises the vowel before it (हँसना = hansnA); an anusvara counts as a consonant
            // (ज़िंदगी keeps its schwa: jindagI, not jindgI)
            if (prev.Kind == Kind.Nasal && prev.VowelNasalisation && i >= 2) prev = els[i - 2];
            var next = els[i + 1];
            if (prev.HasVowel && next.Kind == Kind.Consonant && next.HasVowel) e.SchwaDeleted = true;
        }
    }

    private static char BaseLetter(char c) => c switch
    {
        '\u0958' => '\u0915', '\u0959' => '\u0916', '\u095A' => '\u0917', '\u095B' => '\u091C',
        '\u095C' => '\u0921', '\u095D' => '\u0922', '\u095E' => '\u092B', '\u095F' => '\u092F',
        _ => c
    };

    private static string? Consonant(char c) => BaseLetter(c) switch
    {
        '\u0915' => "k", '\u0916' => "kh", '\u0917' => "g", '\u0918' => "gh", '\u0919' => "n",
        '\u091A' => "ch", '\u091B' => "chh", '\u091C' => "j", '\u091D' => "jh", '\u091E' => "n",
        '\u091F' => "t", '\u0920' => "th", '\u0921' => "d", '\u0922' => "dh", '\u0923' => "n",
        '\u0924' => "t", '\u0925' => "th", '\u0926' => "d", '\u0927' => "dh", '\u0928' => "n", '\u0929' => "n",
        '\u092A' => "p", '\u092B' => "ph", '\u092C' => "b", '\u092D' => "bh", '\u092E' => "m",
        '\u092F' => "y", '\u0930' => "r", '\u0931' => "r", '\u0932' => "l", '\u0933' => "l", '\u0934' => "l",
        '\u0935' => "v", '\u0936' => "sh", '\u0937' => "sh", '\u0938' => "s", '\u0939' => "h",
        _ => null
    };

    private static string? Matra(char c) => c switch
    {
        '\u093E' => "A", '\u093F' => "i", '\u0940' => "I", '\u0941' => "u", '\u0942' => "U",
        '\u0943' => "ri", '\u0944' => "ri", '\u0945' => "e", '\u0946' => "e", '\u0947' => "e",
        '\u0948' => "ai", '\u0949' => "o", '\u094A' => "o", '\u094B' => "o", '\u094C' => "au",
        '\u0962' => "li", '\u0963' => "li",
        _ => null
    };

    private static string? IndependentVowel(char c) => c switch
    {
        '\u0905' => "a", '\u0906' => "A", '\u0907' => "i", '\u0908' => "I", '\u0909' => "u", '\u090A' => "U",
        '\u090B' => "ri", '\u090C' => "li", '\u090D' => "e", '\u090E' => "e", '\u090F' => "e", '\u0910' => "ai",
        '\u0911' => "o", '\u0912' => "o", '\u0913' => "o", '\u0914' => "au", '\u0960' => "ri", '\u0961' => "li",
        '\u0972' => "e", '\u0950' => "om",
        _ => null
    };
}
