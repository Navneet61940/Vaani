// Deterministic phonetic matcher for the wake name "Vaani" across Roman and Devanagari script (wave 2, A3.1).
// It is a CANDIDATE detector only: it says "the name was (probably) heard in this sentence". Whether the sentence is addressed to Vaani is
// decided by LanguagePolicy from the model packet (or, in degraded mode, from LanguageRules).
//
// Method: each token is reduced to a phonetic key, and the key must EQUAL "vaani" (edit distance 0 on the key).
//   Roman:      lower-case, diacritics dropped, "ee"->"i", "oo"->"u", repeated letters collapsed, "th"->"t", final "y" / "ie" -> "i".
//   Devanagari: a small transliteration (consonant + matra / virama / inherent 'a', schwa dropped at the word end, anusvara and
//               chandrabindu -> "n", nukta ignored, dental thа (थ) -> "t", retroflex letters upper-case so they never equal a dental),
//               then the same Roman normalisation.
// Accepted (key == "vani" after the collapsing below): vaani, VAANI, vani, vaanee, vaanie, vaanii, vaani's (token "vaani"), vaaniji,
//   वाणी, वानी, वाणि, वाणीं (and the same with zero-width joiners).
// Rejected on purpose (near misses that are real words or names, so no edit-distance tolerance is allowed on the key):
//   van, vanya, vanilla, vanish, vanity, bani, rani, vaan, वन, वनिता, बानी, रानी.
// Never throws; bounded to MaxChars of input.
using System.Globalization;
using System.Text;

namespace VAANI.Core.Language;

public enum WakeNameScript { None, Roman, Devanagari }

/// <summary>One token of the sentence: surface form (lower-case for Roman), phonetic key, script.</summary>
public sealed record WakeToken(string Surface, string Key, WakeNameScript Script);

/// <summary>Where (if anywhere) the wake name was heard. <c>HonorificGlued</c>: the token was "vaaniji".</summary>
public sealed record WakeNameHit(bool Found, int TokenIndex, WakeNameScript Script, bool HonorificGlued, IReadOnlyList<WakeToken> Tokens)
{
    public static WakeNameHit None { get; } = new(false, -1, WakeNameScript.None, false, []);
}

public static class WakeNameMatcher
{
    public const string NameKey = "vani";
    public const int MaxChars = 400;

    /// <summary>Finds the first token whose phonetic key is the wake name.</summary>
    public static WakeNameHit Find(string? text)
    {
        try
        {
            var tokens = Tokenize(text);
            for (var i = 0; i < tokens.Count; i++)
            {
                var k = tokens[i].Key;
                if (k == NameKey) return new WakeNameHit(true, i, tokens[i].Script, false, tokens);
                if (k == NameKey + "ji") return new WakeNameHit(true, i, tokens[i].Script, true, tokens);
            }
            return new WakeNameHit(false, -1, WakeNameScript.None, false, tokens);
        }
        catch (Exception)
        {
            return WakeNameHit.None;
        }
    }

    /// <summary>True when this single word sounds like the wake name.</summary>
    public static bool IsName(string? word)
    {
        var t = Tokenize(word);
        return t.Count == 1 && t[0].Key == NameKey;
    }

    /// <summary>Splits into letter tokens (marks stay with their letter), splitting also where the script changes. Zero-width chars dropped.</summary>
    public static IReadOnlyList<WakeToken> Tokenize(string? text)
    {
        var list = new List<WakeToken>();
        if (string.IsNullOrEmpty(text)) return list;
        var s = text.Length > MaxChars ? text[..MaxChars] : text;
        s = s.Normalize(NormalizationForm.FormC);

        var sb = new StringBuilder();
        var script = WakeNameScript.None;
        void Flush()
        {
            if (sb.Length > 0)
            {
                var surface = sb.ToString();
                list.Add(new WakeToken(script == WakeNameScript.Roman ? surface.ToLowerInvariant() : surface, Key(surface, script), script));
                sb.Clear();
            }
            script = WakeNameScript.None;
        }

        foreach (var ch in s)
        {
            if (ch is '​' or '‌' or '‍' or '﻿') continue;
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            var isMark = cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            var isLetter = char.IsLetter(ch);
            if (!isLetter && !isMark) { Flush(); continue; }
            var chScript = IsDevanagari(ch) ? WakeNameScript.Devanagari : WakeNameScript.Roman;
            if (isMark && sb.Length > 0) { sb.Append(ch); continue; }   // a mark always belongs to the current token
            if (sb.Length > 0 && chScript != script) Flush();
            script = chScript;
            sb.Append(ch);
        }
        Flush();
        return list;
    }

    /// <summary>The phonetic key of one token (see header). The key of the name is "vani" (repeated letters collapse).</summary>
    public static string Key(string token, WakeNameScript script)
    {
        if (string.IsNullOrEmpty(token)) return "";
        var raw = script == WakeNameScript.Devanagari ? Transliterate(token).Replace('N', 'n') : StripLatin(token);   // the retroflex n of वाणी is the name's n
        return NormalizeRoman(raw);
    }

    private static bool IsDevanagari(char c) => c >= 'ऀ' && c <= 'ॿ';

    private static string StripLatin(string s)
    {
        var d = s.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(d.Length);
        foreach (var ch in d)
        {
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) continue;
            sb.Append(char.ToLowerInvariant(ch));
        }
        return sb.ToString();
    }

    private static string NormalizeRoman(string s)
    {
        // order matters: vowel digraphs first ("koonti" must not collapse to "konti"), then repeats, then "th", then the word end
        s = s.Replace("ee", "i", StringComparison.Ordinal).Replace("oo", "u", StringComparison.Ordinal);
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
            if (sb.Length == 0 || sb[^1] != ch) sb.Append(ch);
        s = sb.ToString().Replace("th", "t", StringComparison.Ordinal);
        if (s.Length > 2 && s.EndsWith("ie", StringComparison.Ordinal)) s = s[..^2] + "i";
        else if (s.Length > 1 && s.EndsWith('y')) s = s[..^1] + "i";
        return s;
    }

    // ---- Devanagari -> rough Roman (only what the key needs; retroflex letters upper-case so they never equal a dental) ----

    private static readonly Dictionary<char, string> Consonants = new()
    {
        ['क'] = "k", ['ख'] = "kh", ['ग'] = "g", ['घ'] = "gh", ['ङ'] = "ng",
        ['च'] = "ch", ['छ'] = "chh", ['ज'] = "j", ['झ'] = "jh", ['ञ'] = "ny",
        ['ट'] = "T", ['ठ'] = "TH", ['ड'] = "D", ['ढ'] = "DH", ['ण'] = "N",
        ['त'] = "t", ['थ'] = "t", ['द'] = "d", ['ध'] = "dh", ['न'] = "n",
        ['प'] = "p", ['फ'] = "ph", ['ब'] = "b", ['भ'] = "bh", ['म'] = "m",
        ['य'] = "y", ['र'] = "r", ['ल'] = "l", ['व'] = "v", ['श'] = "sh",
        ['ष'] = "sh", ['स'] = "s", ['ह'] = "h", ['ळ'] = "L",
    };

    private static readonly Dictionary<char, string> Matras = new()
    {
        ['ा'] = "aa", ['ि'] = "i", ['ी'] = "i", ['ु'] = "u", ['ू'] = "u", ['ृ'] = "ri",
        ['े'] = "e", ['ै'] = "ai", ['ो'] = "o", ['ौ'] = "au", ['ॅ'] = "e", ['ॉ'] = "o",
    };

    private static readonly Dictionary<char, string> Vowels = new()
    {
        ['अ'] = "a", ['आ'] = "aa", ['इ'] = "i", ['ई'] = "i", ['उ'] = "u", ['ऊ'] = "u", ['ऋ'] = "ri",
        ['ए'] = "e", ['ऐ'] = "ai", ['ओ'] = "o", ['औ'] = "au", ['ऑ'] = "o",
    };

    private const char Virama = '्', Nukta = '़', Anusvara = 'ं', Chandrabindu = 'ँ', Visarga = 'ः';

    private static string Transliterate(string token)
    {
        // NFC decomposes the nukta letters (U+0958..U+095F are composition exclusions) into base + nukta; the nukta is dropped, so they
        // read as their base consonant
        var chars = token.Where(c => c != Nukta).ToArray();
        var sb = new StringBuilder(chars.Length * 2);
        for (var i = 0; i < chars.Length; i++)
        {
            var c = chars[i];
            if (Consonants.TryGetValue(c, out var cons))
            {
                sb.Append(cons);
                var next = i + 1 < chars.Length ? chars[i + 1] : '\0';
                if (next == '\0') break;                          // schwa dropped at the end of the word
                if (Matras.ContainsKey(next) || next == Virama) continue;
                sb.Append('a');                                   // inherent vowel
            }
            else if (Matras.TryGetValue(c, out var m)) sb.Append(m);
            else if (Vowels.TryGetValue(c, out var v)) sb.Append(v);
            else if (c is Anusvara or Chandrabindu) sb.Append('n');
            else if (c == Visarga) sb.Append('h');
            else if (c == Virama) { }
            else sb.Append('?');                                  // any other sign: kept as a non-letter so it can never match the name
        }
        return sb.ToString();
    }
}
