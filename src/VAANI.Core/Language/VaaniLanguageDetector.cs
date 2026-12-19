using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Core.Language;

public static partial class VaaniLanguageDetector
{
    private static readonly HashSet<string> HinglishMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "kya", "hai", "hain", "karo", "kar", "karna", "mera", "meri", "mere", "tum", "aap",
        "bhai", "bro", "samjhao", "batao", "bata", "kaise", "kyu", "kyun", "nahi", "mat",
        "abhi", "aaj", "kal", "chalo", "thik", "theek", "accha", "acha", "mein", "me", "se",
        "ko", "ke", "ka", "ki", "aur", "par", "pe", "wala", "wali", "chahiye", "chahta",
        "namaste", "shukriya", "dhanyawad", "haan", "han", "kuch", "sab", "pura", "hatao",
        "band", "kholo", "dikhao", "likho", "padho", "sunao", "bolo"
    };

    [GeneratedRegex(@"[\u0900-\u097F]", RegexOptions.Compiled)]
    private static partial Regex DevanagariRegex();

    [GeneratedRegex(@"[A-Za-z]+", RegexOptions.Compiled)]
    private static partial Regex LatinWordRegex();

    public static LanguageCode Detect(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return LanguageCode.English;

        var hasDevanagari = DevanagariRegex().IsMatch(text);
        var latinWords = LatinWordRegex().Matches(text).Select(m => m.Value).ToList();

        if (hasDevanagari)
        {
            // Mixed Devanagari + significant English words -> Hinglish, otherwise Hindi
            return latinWords.Count >= 3 ? LanguageCode.Hinglish : LanguageCode.Hindi;
        }

        if (latinWords.Count == 0) return LanguageCode.English;

        var hinglishHits = latinWords.Count(w => HinglishMarkers.Contains(w));
        if (hinglishHits >= 2 || (latinWords.Count <= 4 && hinglishHits >= 1))
        {
            return LanguageCode.Hinglish;
        }

        return LanguageCode.English;
    }

    public static string ToDisplayCode(LanguageCode code) => code switch
    {
        LanguageCode.Hindi => "hi",
        LanguageCode.Hinglish => "hinglish",
        _ => "en"
    };
}
