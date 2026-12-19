using System.Collections.Concurrent;
using System.Text;

namespace VAANI.Storage.Text;

public enum TokenScript { Latin, Devanagari, Other }

/// <summary>Variant keys of one search token. Exact equality is handled by the caller, not here.</summary>
/// <param name="Script">Latin (a-z), Devanagari, or Other (digits only, or a token mixing both scripts).</param>
/// <param name="SameScriptKeys">Compared only with tokens of the SAME script.</param>
/// <param name="CrossScriptKeys">Compared only with tokens of the OTHER script (Latin vs Devanagari).</param>
public sealed record TokenKeys(TokenScript Script, string[] SameScriptKeys, string[] CrossScriptKeys);

/// <summary>
/// Cross-script phonetic keys for knowledge search (WAVE2 item A3.6). Pure, deterministic, no model, no network.
///
/// Two tiers, because one collapse level cannot serve both scripts without false positives:
///
/// 1. Same-script key (Latin vs Latin, Devanagari vs Devanagari): light only.
///    Latin = lower case + <see cref="LightStemmer.StemLatin"/>. No respelling: seen/sin, wet/vet, dinner/diner,
///    bat/baat, kal/kaal, pakka/paka stay apart (English minimal pairs would otherwise become hits).
///    Devanagari = <see cref="DevanagariTransliterator.ToMarkedRoman"/> (nukta dropped, anusvara = nasal consonant,
///    vowel length KEPT) of the token and of its <see cref="LightStemmer.StemDevanagari"/> stem: so ज़िंदगी/जिंदगी,
///    हिंदी/हिन्दी, घर/घरों meet, but कल/काल and दिन/दीन stay apart.
///
/// 2. Cross-script key (Latin vs Devanagari only): Roman spelling does not encode vowel length or gemination
///    reliably, so this tier collapses them. Both sides go through <see cref="Canonical"/>:
///    lower case; ee -> i, oo -> u; ph -> f, ck -> k, q -> k, z -> j, w -> v; chh -> ch; m before p/b -> n;
///    every doubled letter -> one (aa -> a, ii -> i, kk -> k, ...); chch -> ch.
///    Aspiration (k/kh, t/th, d/dh, s/sh) and the diphthongs ai / au are NOT collapsed:
///    kal/khal, ghar/gaur, naukri/nakri, dal/dil stay apart.
///    Accepted consequences, by design: Roman "kal" meets both कल and काल, "pakka" meets पक्का and पका
///    (the Roman spelling cannot tell them apart). An English word that sounds like a Hindi word also meets it
///    (the / थे, man / मन): such hits are scored below exact matches (see KnowledgeLibraryService).
///    ड़ / ढ़ collapse to d / dh (ladka = लड़का); the Roman spelling "larka" does not meet.
/// </summary>
public static class PhoneticKey
{
    private const int CacheLimit = 200_000;
    private static readonly ConcurrentDictionary<string, TokenKeys> Cache = new(StringComparer.Ordinal);

    /// <summary>Keys of a token that is already lower case (as produced by the knowledge tokenizer). Cached.</summary>
    public static TokenKeys For(string token)
    {
        if (Cache.TryGetValue(token, out var keys)) return keys;
        keys = Compute(token);
        if (Cache.Count >= CacheLimit) Cache.Clear(); // bounded memory; results do not depend on the cache
        Cache[token] = keys;
        return keys;
    }

    /// <summary>
    /// True when two different tokens count as spelling variants of each other: same script -> a same-script key is
    /// shared; Latin vs Devanagari -> a cross-script key is shared. Identical tokens are an exact match, not a variant.
    /// This is the pairwise form of the rule KnowledgeLibraryService applies through its key index.
    /// </summary>
    public static bool AreVariants(string a, string b)
    {
        a = a.ToLowerInvariant();
        b = b.ToLowerInvariant();
        if (string.Equals(a, b, StringComparison.Ordinal)) return false;
        var ka = For(a);
        var kb = For(b);
        if (ka.Script == TokenScript.Other || kb.Script == TokenScript.Other) return false;
        return ka.Script == kb.Script
            ? ka.SameScriptKeys.Intersect(kb.SameScriptKeys, StringComparer.Ordinal).Any()
            : ka.CrossScriptKeys.Intersect(kb.CrossScriptKeys, StringComparer.Ordinal).Any();
    }

    public static TokenScript ScriptOf(string token)
    {
        bool latin = false, dev = false;
        foreach (var c in token)
        {
            if (char.IsAsciiLetter(c)) latin = true;
            else if (DevanagariTransliterator.IsDevanagari(c) && !(c >= '\u0966' && c <= '\u096F')) dev = true;
        }
        if (latin && dev) return TokenScript.Other;
        if (dev) return TokenScript.Devanagari;
        return latin ? TokenScript.Latin : TokenScript.Other;
    }

    public static TokenKeys Compute(string token)
    {
        var lower = token.ToLowerInvariant();
        switch (ScriptOf(lower))
        {
            case TokenScript.Latin:
            {
                var stem = LightStemmer.StemLatin(lower);
                return new TokenKeys(TokenScript.Latin,
                    Distinct(lower, stem),
                    Distinct(Canonical(lower), Canonical(stem)));
            }
            case TokenScript.Devanagari:
            {
                var raw = DevanagariTransliterator.ToMarkedRoman(lower);
                var stemDev = LightStemmer.StemDevanagari(StripJoiners(lower));
                var stem = DevanagariTransliterator.ToMarkedRoman(stemDev);
                return new TokenKeys(TokenScript.Devanagari,
                    Distinct(raw, stem),
                    Distinct(Canonical(raw), Canonical(stem)));
            }
            default:
                return new TokenKeys(TokenScript.Other, Array.Empty<string>(), Array.Empty<string>());
        }
    }

    /// <summary>The cross-script canonical form of a Roman string (see type summary for each rule).</summary>
    public static string Canonical(string roman)
    {
        if (roman.Length == 0) return roman;
        var s = roman.ToLowerInvariant()
            .Replace("ee", "i", StringComparison.Ordinal)
            .Replace("oo", "u", StringComparison.Ordinal)
            .Replace("ph", "f", StringComparison.Ordinal)
            .Replace("ck", "k", StringComparison.Ordinal)
            .Replace('q', 'k')
            .Replace('z', 'j')
            .Replace('w', 'v')
            .Replace("chh", "ch", StringComparison.Ordinal);
        s = DevanagariTransliterator.CanonicalNasal(s);

        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (sb.Length > 0 && sb[^1] == c) continue;
            sb.Append(c);
        }
        s = sb.ToString();
        while (s.Contains("chch", StringComparison.Ordinal)) s = s.Replace("chch", "ch", StringComparison.Ordinal);
        return s;
    }

    private static string StripJoiners(string s) =>
        s.IndexOf('\u200C') < 0 && s.IndexOf('\u200D') < 0 ? s : s.Replace("\u200C", "").Replace("\u200D", "");

    private static string[] Distinct(string a, string b) =>
        string.Equals(a, b, StringComparison.Ordinal) ? (a.Length == 0 ? Array.Empty<string>() : new[] { a }) : new[] { a, b };
}
