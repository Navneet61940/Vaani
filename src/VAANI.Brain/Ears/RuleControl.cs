// DEGRADED MODE ONLY: the closed, tiny, clearly labelled (By = "rules") fallback used when the model is down, too slow or its answer is unusable.
// It recognises the plain, complete "stop everything" order and NOTHING else; every other turn gets null (judged as before). It is not routing.
// Ported from the earlier prototype core/voice-understand.mjs lines 24 (norm) and 93-111 (ALL_WORDS / WORK_WORDS / STOP_WORDS / REPORTED / ruleControl).
// Kept exactly: the word sets, lower-case + NFKC + non letter/mark/number -> space + collapse, <= 7 words, any blocking word -> null,
// stop && all && (work || words <= 3) -> stop_all with confidence 0.75.
// Bug fixes vs the prototype (A4b, 2026-12-12):
//   1. Negation was not blocked: "don't stop all tasks", "sab kaam band mat karo", "सब काम बंद मत करो" all fired stop_all in the prototype.
//      Negation words are added to the blocking set (see NegationWords).
//   2. More question words: "kyon", "क्यों", "kaise", "कैसे", "mean", "means" ("stop all tasks means?" fired in the prototype).
//   3. Zero-width joiners (U+200C / U+200D, also U+200B / U+FEFF) are dropped instead of turned into spaces, so a Devanagari word typed with
//      a joiner is not split in two.
//   4. The word sets are normalised with the same function as the input, so a nukta letter written precomposed (e.g. ख़ U+0959, which NFKC
//      decomposes) still matches.
// Deliberately NOT added: "na" / "ना" — in Hinglish it is mostly a polite tag ("band karo na" = "please stop"), not a negation; blocking it
// would make the fallback miss a real stop order. Same for "no" ("no, stop everything" is a real stop).
using System.Globalization;
using System.Text;

namespace VAANI.Brain.Ears;

public static class RuleControl
{
    public const string FallbackReason = "plain stop-everything order (fallback)";
    private const int MaxWords = 7;

    private static readonly HashSet<string> AllWords = Set(
        "all", "every", "everything", "sab", "sabhi", "saare", "saara", "sare", "poora", "pura", "सब", "सभी", "सारे", "सारा", "पूरा");

    private static readonly HashSet<string> WorkWords = Set(
        "task", "tasks", "work", "job", "jobs", "mission", "missions", "kaam", "kam", "काम", "टास्क", "things", "cheezein", "chizen", "चीज़ें");

    private static readonly HashSet<string> StopWords = Set(
        "stop", "cancel", "halt", "abort", "end", "kill", "ruko", "ruk", "rok", "band", "bandh", "khatam",
        "रुको", "रोको", "रोक", "बंद", "खत्म", "ख़त्म", "कैंसल", "स्टॉप");

    // prototype REPORTED set, unchanged. Note: "bola tha" and "kaha tha" are two-word entries; the check is per token, so they can never match.
    // They are harmless (the single words "bola" / "kaha" are in the set too) and are kept only to stay identical to the prototype source.
    private static readonly HashSet<string> ReportedOrQuestionWords = Set(
        "told", "said", "says", "tell", "asked", "bola", "bola tha", "kaha", "kaha tha", "bataya", "बोला", "कहा", "बताया",
        "what", "kya", "क्या", "why", "kyun", "kyu", "meaning", "matlab", "मतलब", "how", "if", "agar", "when", "kab");

    // Bug fix vs the prototype (see header 1 and 2): negation and the missing question words. "don't" normalises to "don" + "t".
    private static readonly HashSet<string> NegationWords = Set(
        "don", "dont", "not", "never", "mat", "मत", "nahi", "nahin", "nai", "नहीं", "नही",
        "kyon", "kyoon", "क्यों", "क्यूँ", "kaise", "कैसे", "mean", "means");

    /// <summary>Degraded-mode match of a plain stop-everything order; null for everything else (never throws).</summary>
    public static EarsPacket? TryMatch(string? text)
    {
        var words = Words(text);
        if (words.Length == 0 || words.Length > MaxWords) return null;
        if (words.Any(w => ReportedOrQuestionWords.Contains(w) || NegationWords.Contains(w))) return null;   // reported speech, a question about the words, a negation: not an order
        var stop = words.Any(StopWords.Contains);
        var all = words.Any(AllWords.Contains);
        var work = words.Any(WorkWords.Contains);
        if (stop && all && (work || words.Length <= 3))
            return new EarsPacket(EarsAddressed.Yes, EarsAct.StopAll, null, 0.75, FallbackReason, "rules");
        return null;
    }

    internal static string[] Words(string? text) => Normalize(text).Split(' ', StringSplitOptions.RemoveEmptyEntries);

    /// <summary>prototype norm: lower-case, NFKC, every char that is not a letter / mark / number / whitespace -> space, collapse, trim.</summary>
    public static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        var s = text.ToLowerInvariant().Normalize(NormalizationForm.FormKC);
        var sb = new StringBuilder(s.Length);
        foreach (var rune in s.EnumerateRunes())
        {
            if (rune.Value is 0x200B or 0x200C or 0x200D or 0xFEFF) continue;   // bug fix 3: joiners are dropped, not spaced
            if (Rune.IsWhiteSpace(rune)) { sb.Append(' '); continue; }
            var cat = Rune.GetUnicodeCategory(rune);
            var keep = cat is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
                or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter
                or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark
                or UnicodeCategory.DecimalDigitNumber or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber;
            if (keep) sb.Append(rune.ToString()); else sb.Append(' ');
        }
        return string.Join(' ', sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries));
    }

    private static HashSet<string> Set(params string[] words)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        foreach (var w in words) { set.Add(w); set.Add(Normalize(w)); }
        return set;
    }
}
