namespace VAANI.Storage.Text;

/// <summary>
/// Conservative stemming for knowledge search (WAVE2 item A3.6). Pure and deterministic.
///
/// Latin (English + Roman Hindi), only on all-ASCII-letter tokens of length >= 4:
///  - Roman-Hindi plural: -iyon / -iyan / -iyaan -> -i (naukriyon, kahaniyan -> naukri, kahani).
///    -on / -en / -wala are NOT stripped on Latin text: person, open, garden, seven would be damaged, and
///    "doodhwala" is not "doodh".
///  - English plural: -sses -> -ss, -ies -> -i (length > 4, else -ie), -es after s/x/z/ch/sh, else -s; a final -s is
///    kept after ss / us / is / as (class, bus, this, vishwas, vikas: "this" must not become Hinglish "thi").
///  - English -eed / -ed / -ing (Porter step 1b): "-eed" only loses "d" when the stem has a vowel-consonant pair
///    (agreed -> agree, but speed / need stay); -ed / -ing only when what is left has a vowel and >= 3 letters
///    (used, doing, sing, thing, bring stay); then at/bl/iz + e, an undoubled final double consonant except l/s/z,
///    or + e after a short consonant-vowel-consonant stem (hoping -> hope, hopping -> hop, filing -> file,
///    filling -> fill, making -> make, running -> run).
///  - Final consonant + y -> i (study / studies / studied all -> studi; day stays).
///  - -er / -ly / -ion and other derivational suffixes are NOT touched.
///
/// Devanagari (on the Devanagari string, before transliteration), only when at least two consonant letters remain:
///  ियों / ियाँ / ियां -> ी, ाओं / ाएँ / ाएं -> ा, ुओं -> ु, एँ / एं / ों / ें -> (nothing).
///  (नौकरियों -> नौकरी, घरों -> घर, बातें -> बात; में / हैं stay). Final ा / े of masculine nouns is NOT stripped:
///  कमरा (room) would meet कमर (waist).
/// </summary>
public static class LightStemmer
{
    private static readonly (string Suffix, string Replacement)[] DevanagariSuffixes =
    {
        ("\u093F\u092F\u094B\u0902", "\u0940"), // ियों -> ी
        ("\u093F\u092F\u093E\u0901", "\u0940"), // ियाँ -> ी
        ("\u093F\u092F\u093E\u0902", "\u0940"), // ियां -> ी
        ("\u093E\u0913\u0902", "\u093E"),       // ाओं -> ा
        ("\u093E\u090F\u0901", "\u093E"),       // ाएँ -> ा
        ("\u093E\u090F\u0902", "\u093E"),       // ाएं -> ा
        ("\u0941\u0913\u0902", "\u0941"),       // ुओं -> ु
        ("\u090F\u0901", ""),                   // एँ
        ("\u090F\u0902", ""),                   // एं
        ("\u094B\u0902", ""),                   // ों
        ("\u0947\u0902", ""),                   // ें
    };

    public static string StemDevanagari(string token)
    {
        foreach (var (suffix, repl) in DevanagariSuffixes)
        {
            if (!token.EndsWith(suffix, StringComparison.Ordinal)) continue;
            var candidate = token[..^suffix.Length] + repl;
            int consonants = 0;
            foreach (var c in candidate) if (DevanagariTransliterator.IsDevanagariConsonant(c)) consonants++;
            return consonants >= 2 ? candidate : token;
        }
        return token;
    }

    /// <summary>Stems a lower-case Latin token. Tokens with digits or fewer than 4 letters are returned unchanged.</summary>
    public static string StemLatin(string w)
    {
        if (w.Length < 4) return w;
        foreach (var c in w) if (c < 'a' || c > 'z') return w;

        // Roman-Hindi plural
        foreach (var suf in new[] { "iyaan", "iyon", "iyan" })
        {
            if (w.EndsWith(suf, StringComparison.Ordinal) && w.Length - suf.Length >= 2)
                return w[..^suf.Length] + "i";
        }

        // English plural (step 1a, conservative)
        if (w.EndsWith("sses", StringComparison.Ordinal)) w = w[..^2];
        else if (w.EndsWith("ies", StringComparison.Ordinal)) w = w.Length > 4 ? w[..^3] + "i" : w[..^1];
        else if (w.EndsWith("es", StringComparison.Ordinal) && w.Length - 2 >= 3 &&
                 (w[^3] is 's' or 'x' or 'z' || w.EndsWith("ches", StringComparison.Ordinal) || w.EndsWith("shes", StringComparison.Ordinal)))
            w = w[..^2];
        else if (w.EndsWith('s') && !w.EndsWith("ss", StringComparison.Ordinal) && !w.EndsWith("us", StringComparison.Ordinal) &&
                 !w.EndsWith("is", StringComparison.Ordinal) && !w.EndsWith("as", StringComparison.Ordinal) && w.Length - 1 >= 3)
            w = w[..^1];

        // -eed / -ed / -ing (step 1b)
        if (w.EndsWith("eed", StringComparison.Ordinal))
        {
            if (Measure(w[..^3]) > 0) w = w[..^1];
        }
        else
        {
            string? stem = null;
            if (w.EndsWith("ing", StringComparison.Ordinal)) stem = w[..^3];
            else if (w.EndsWith("ed", StringComparison.Ordinal)) stem = w[..^2];
            if (stem is not null && stem.Length >= 3 && HasVowel(stem))
            {
                w = stem;
                if (w.EndsWith("at", StringComparison.Ordinal) || w.EndsWith("bl", StringComparison.Ordinal) || w.EndsWith("iz", StringComparison.Ordinal))
                    w += "e";
                else if (w.Length >= 2 && w[^1] == w[^2] && IsConsonant(w, w.Length - 1) && w[^1] is not ('l' or 's' or 'z'))
                    w = w[..^1];
                else if (Measure(w) == 1 && EndsCvc(w))
                    w += "e";
            }
        }

        // consonant + y -> i
        if (w.Length > 2 && w[^1] == 'y' && IsConsonant(w, w.Length - 2)) w = w[..^1] + "i";
        return w;
    }

    private static bool IsConsonant(string w, int i)
    {
        var c = w[i];
        if (c is 'a' or 'e' or 'i' or 'o' or 'u') return false;
        if (c == 'y') return i == 0 || !IsConsonant(w, i - 1);
        return true;
    }

    private static bool HasVowel(string w)
    {
        for (int i = 0; i < w.Length; i++) if (!IsConsonant(w, i)) return true;
        return false;
    }

    /// <summary>Porter measure m: the number of vowel-consonant sequences.</summary>
    private static int Measure(string w)
    {
        int m = 0, i = 0, n = w.Length;
        while (i < n && IsConsonant(w, i)) i++;
        while (i < n)
        {
            while (i < n && !IsConsonant(w, i)) i++;
            if (i >= n) break;
            while (i < n && IsConsonant(w, i)) i++;
            m++;
        }
        return m;
    }

    private static bool EndsCvc(string w)
    {
        int n = w.Length;
        if (n < 3) return false;
        return IsConsonant(w, n - 3) && !IsConsonant(w, n - 2) && IsConsonant(w, n - 1) && w[^1] is not ('w' or 'x' or 'y');
    }
}
