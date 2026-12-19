// 2026-12-14 (FW language class, owner acceptance run2: with the setting Hinglish the planner answered "भारत की राजधानी दिल्ली है!" and a sad-mood reply
// fully in Devanagari). A deterministic check of the SCRIPT of a reply against the person's language setting:
//   Hinglish -> Roman / Latin letters (a reply that is mostly Devanagari is wrong);
//   Hindi    -> Devanagari (a reply that is mostly Latin letters is wrong; English terms like "AI" or "PDF" inside Hindi are fine);
//   English  -> Latin letters (a reply that is mostly Devanagari is wrong).
// The check never rewrites text itself (no transliteration is guessed): the planner / self brain is asked ONCE more with a short instruction that names
// the script (RewriteReminder); a second wrong answer is kept and logged (the answer is still true, only its script is wrong).
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

public static class ReplyScript
{
    /// <summary>A reply needs at least this many letters before its script is judged (a short "OK" / "PDF" proves nothing).</summary>
    public const int MinLetters = 6;

    /// <summary>The share of letters in the wrong script above which a reply is in the wrong script.</summary>
    public const double WrongShare = 0.30;

    /// <summary>(Devanagari letters, Latin letters) of a text. Digits, punctuation, emoji and other scripts are not counted.</summary>
    public static (int Devanagari, int Latin) Count(string? text)
    {
        int d = 0, l = 0;
        foreach (var c in text ?? "")
        {
            if (c >= 'ऀ' && c <= 'ॿ') { if (char.IsLetter(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark) d++; }
            else if (char.IsAsciiLetter(c)) l++;
        }
        return (d, l);
    }

    /// <summary>True when <paramref name="text"/> is written in the wrong script for <paramref name="setting"/>. Auto / unknown = never wrong.</summary>
    public static bool Violates(string? text, LanguageCode setting)
    {
        var (d, l) = Count(text);
        var total = d + l;
        if (total < MinLetters) return false;
        return setting switch
        {
            LanguageCode.Hinglish or LanguageCode.English => (double)d / total > WrongShare,
            LanguageCode.Hindi => (double)l / total > 1 - WrongShare && d < MinLetters,
            _ => false,
        };
    }

    // ---- FX 2026-12-14 (acceptance run 3, report class: a Hinglish request got a 2-page ENGLISH report - the same Latin script, so the script check alone
    // passed). LANGUAGE check of a longer text: Hinglish and English are both Latin; Hinglish text is full of Hindi function words written in Roman.

    private static readonly HashSet<string> HinglishMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "hai", "hain", "ho", "hota", "hoti", "hote", "tha", "thi", "the", "ka", "ki", "ke", "ko", "se", "mein", "main", "par", "aur", "ya", "nahi", "nahin", "kya", "kyun", "kyunki",
        "yeh", "ye", "woh", "wo", "jo", "jab", "tab", "toh", "to", "bhi", "sirf", "liye", "lie", "karna", "karne", "karta", "karti", "karte", "kar", "sakte", "sakta", "sakti", "chahiye",
        "apne", "apni", "apna", "aap", "hum", "humein", "unke", "unki", "iska", "iski", "iske", "is", "us", "ek", "do", "teen", "bahut", "zyada", "kam", "accha", "achha", "sabse",
        "jaise", "jaisa", "agar", "lekin", "magar", "fir", "phir", "abhi", "kaise", "kaun", "kahan", "matlab", "wala", "wali", "wale", "raha", "rahi", "rahe", "gaya", "gayi", "diya",
    };

    // the ambiguous short words above that are ALSO English words are not counted as markers on their own
    private static readonly HashSet<string> AlsoEnglish = new(StringComparer.OrdinalIgnoreCase) { "the", "to", "do", "is", "us", "main", "ho", "par", "ya", "jo" };

    /// <summary>(Hinglish marker words, all Latin words) outside code blocks / inline code.</summary>
    public static (int Markers, int Words) HinglishShare(string? text)
    {
        var t = System.Text.RegularExpressions.Regex.Replace(text ?? "", @"```[\s\S]*?```|`[^`\n]*`", " ");
        int m = 0, w = 0;
        foreach (System.Text.RegularExpressions.Match x in System.Text.RegularExpressions.Regex.Matches(t, "[A-Za-z]+"))
        {
            w++;
            if (HinglishMarkers.Contains(x.Value) && !AlsoEnglish.Contains(x.Value)) m++;
        }
        return (m, w);
    }

    /// <summary>Minimum Latin words before the language of a text is judged.</summary>
    public const int LanguageMinWords = 30;

    /// <summary>True when <paramref name="text"/> is in the wrong LANGUAGE (script included) for the setting: wrong script (<see cref="Violates"/>), or
    /// Hinglish expected but at most 3 % Hindi function words (it is English), or English expected but more than 12 % (it is Hinglish).</summary>
    public static bool LanguageViolates(string? text, LanguageCode setting)
    {
        if (Violates(text, setting)) return true;
        var (m, w) = HinglishShare(text);
        if (w < LanguageMinWords) return false;
        var share = (double)m / w;
        return setting switch
        {
            LanguageCode.Hinglish => share <= 0.03,
            LanguageCode.English => share > 0.12,
            _ => false,
        };
    }

    /// <summary>The rewrite instruction for a long deliverable in the wrong language (names the language and the script; keeps structure and code).</summary>
    public static string LanguageRewriteInstruction(LanguageCode setting) => setting switch
    {
        LanguageCode.Hinglish => "Rewrite the text below in Hinglish: Hindi sentences written in Roman (Latin) letters, like \"Solar energy ek renewable source hai jo suraj se milti hai.\" "
            + "Keep every heading, list, number and fact; keep code blocks exactly as they are. Never use Devanagari. Output only the rewritten text.",
        LanguageCode.Hindi => "Rewrite the text below in Hindi written in Devanagari. Keep every heading, list, number and fact; keep code blocks exactly as they are. Output only the rewritten text.",
        LanguageCode.English => "Rewrite the text below in English. Keep every heading, list, number and fact; keep code blocks exactly as they are. Output only the rewritten text.",
        _ => "",
    };

    /// <summary>The one re-ask instruction (put IN FRONT of the same prompt): names the script, never the reply text.</summary>
    public static string RewriteReminder(LanguageCode setting) => setting switch
    {
        LanguageCode.Hinglish => "Reminder: your last answer was written in Devanagari, but the person's language setting is hinglish. Answer again with the SAME meaning, "
            + "written in Roman (Latin) letters only, like \"Bharat ki rajdhani Delhi hai.\" Never use Devanagari letters.",
        LanguageCode.Hindi => "Reminder: your last answer was written in Latin letters, but the person's language setting is hindi. Answer again with the SAME meaning, "
            + "written in Devanagari, like \"भारत की राजधानी दिल्ली है।\"",
        LanguageCode.English => "Reminder: your last answer was not in English, but the person's language setting is english. Answer again with the SAME meaning, in English.",
        _ => "",
    };
}
