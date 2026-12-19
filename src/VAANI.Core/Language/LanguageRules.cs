// DEGRADED MODE ONLY (By = "rules"): the closed, tiny, clearly labelled fallback used when no model delegate is configured, or the model
// throws / times out / answers invalid output. It is NOT routing and NOT the primary path (the primary path is LanguageUnderstandingService
// with a model). It replaces the wake / language-override regexes that lived in VAANI.Voice/VoiceLoopController.cs (before wave 2:
// WakeWordRegex, OverrideHinglishRegex, OverrideHindiRegex, OverrideEnglishRegex) and reuses VaaniLanguageDetector.Detect for the language.
//
// Rules (each has a negative test in VAANI.Tests.Wave2Voice):
//  W1  addressed = yes only when token 0 is a greeting (Roman: hey hi hello ok okay namaste suno arre oye; Devanagari: हे हाय हेलो नमस्ते सुनो अरे ओके)
//      AND token 1 is the wake name (WakeNameMatcher, phonetic). A name anywhere else, or a name without a greeting, is NOT addressed
//      ("vaani is a character in the Mahabharata", "vaani mahabharat ki patra hai", "who is vaani", "usne kaha vaani ko bulao").
//  W2  after the name (and an optional honorific ji / जी) the next token must not be a descriptive / possessive word
//      (is was were s ka ki ke ko ne se hai hain thi tha aur and; है हैं थी था थे का की के को ने से और): "hey vaani ka beta" is about her.
//  W3  no reported-speech / about word anywhere (said says told asked kaha bola boli bataya usne unhone about baare; कहा बोला बोली बताया उसने उन्होंने बारे).
//      Known cost (fail closed, documented): "hey vaani, usne kaha tha..." and "hey vaani is it raining" do not wake in degraded mode.
//  S1  a switch request is "<language> mein|me|में", "switch to <language>", "speak (in) <language>", "talk in <language>",
//      "<language> only", with language = hindi / हिंदी / हिन्दी, english / angrezi / angreji / अंग्रेज़ी / अंग्रेजी / इंग्लिश, hinglish / हिंग्लिश.
//      Exactly one language must be requested; two different languages -> none.
//  S2  no switch when the sentence carries a negation (mat nahi nahin not dont don never मत नहीं), reported speech (W3 list),
//      a translation / meaning request (matlab meaning translate anuvad मतलब अनुवाद), or is a question (? or kya can could why kyun kaise क्या क्यों कैसे).
//  L1  language = VaaniLanguageDetector.Detect (marker based, unchanged).
// The rules packet confidence is RulesConfidence (0.75): enough for LanguagePolicy thresholds, and labelled By = "rules".
using VAANI.Core.Models;

namespace VAANI.Core.Language;

public static class LanguageRules
{
    public const double RulesConfidence = 0.75;

    private static readonly HashSet<string> RomanGreetings = Nfc(new(StringComparer.Ordinal) { "hey", "hi", "hello", "ok", "okay", "namaste", "suno", "arre", "oye" });
    private static readonly HashSet<string> DevanagariGreetings = Nfc(new(StringComparer.Ordinal) { "हे", "हाय", "हेलो", "नमस्ते", "सुनो", "अरे", "ओके" });
    private static readonly HashSet<string> Honorifics = Nfc(new(StringComparer.Ordinal) { "ji", "जी" });

    private static readonly HashSet<string> DescriptiveNext = Nfc(new(StringComparer.Ordinal)
    {
        "is", "was", "were", "s", "ka", "ki", "ke", "ko", "ne", "se", "hai", "hain", "thi", "tha", "aur", "and",
        "है", "हैं", "थी", "था", "थे", "का", "की", "के", "को", "ने", "से", "और",
    });

    private static readonly HashSet<string> ReportedOrAbout = Nfc(new(StringComparer.Ordinal)
    {
        "said", "says", "told", "asked", "kaha", "bola", "boli", "bataya", "usne", "unhone", "about", "baare",
        "कहा", "बोला", "बोली", "बताया", "उसने", "उन्होंने", "बारे",
    });

    private static readonly HashSet<string> Negations = Nfc(new(StringComparer.Ordinal)
    {
        "mat", "nahi", "nahin", "not", "dont", "don", "never", "मत", "नहीं", "नही",
    });

    private static readonly HashSet<string> MeaningWords = Nfc(new(StringComparer.Ordinal)
    {
        "matlab", "meaning", "translate", "anuvad", "मतलब", "अनुवाद",
    });

    private static readonly HashSet<string> QuestionWords = Nfc(new(StringComparer.Ordinal)
    {
        "kya", "can", "could", "why", "kyun", "kyu", "kaise", "क्या", "क्यों", "कैसे",
    });

    private static readonly Dictionary<string, LanguageSwitchRequest> LanguageNames = NfcKeys(new(StringComparer.Ordinal)
    {
        ["hindi"] = LanguageSwitchRequest.Hindi, ["हिंदी"] = LanguageSwitchRequest.Hindi, ["हिन्दी"] = LanguageSwitchRequest.Hindi,
        ["english"] = LanguageSwitchRequest.English, ["angrezi"] = LanguageSwitchRequest.English, ["angreji"] = LanguageSwitchRequest.English,
        ["अंग्रेज़ी"] = LanguageSwitchRequest.English, ["अंग्रेजी"] = LanguageSwitchRequest.English, ["इंग्लिश"] = LanguageSwitchRequest.English,
        ["hinglish"] = LanguageSwitchRequest.Hinglish, ["हिंग्लिश"] = LanguageSwitchRequest.Hinglish,
    });

    private static readonly HashSet<string> Postpositions = Nfc(new(StringComparer.Ordinal) { "mein", "me", "main", "में" });

    /// <summary>The degraded-mode packet for a sentence (By = "rules"). Never throws.</summary>
    public static LanguagePacket Read(string? text) => Read(text, WakeNameMatcher.Find(text));

    /// <summary>The degraded-mode packet when the name hit is already known.</summary>
    public static LanguagePacket Read(string? text, WakeNameHit hit)
    {
        try
        {
            var tokens = (hit ?? WakeNameHit.None).Tokens;
            if (tokens.Count == 0) tokens = WakeNameMatcher.Tokenize(text);
            var language = LanguageWire.FromCode(VaaniLanguageDetector.Detect(text));
            // W1-W3 give "yes"; otherwise "unsure", never "no": the rules cannot tell "said to someone else" apart from "said to Vaani
            // without her name in an active conversation", and "unsure" never wakes (LanguagePolicy) but does not block a switch request.
            var addressed = IsVocative(tokens) ? VaaniAddressed.Yes : VaaniAddressed.Unsure;
            var sw = SwitchRequest(text, tokens);
            return new LanguagePacket(language, sw, addressed, RulesConfidence, LanguageWire.By_Rules);
        }
        catch (Exception)
        {
            return new LanguagePacket(SpokenLanguage.English, LanguageSwitchRequest.None, VaaniAddressed.Unsure, RulesConfidence, LanguageWire.By_Rules);
        }
    }

    /// <summary>W1-W3: greeting + name (+ ji), not followed by a descriptive word, no reported speech anywhere.</summary>
    public static bool IsVocative(IReadOnlyList<WakeToken> tokens)
    {
        if (tokens is null || tokens.Count < 2) return false;
        if (!IsGreeting(tokens[0])) return false;
        var name = tokens[1];
        if (name.Key == WakeNameMatcher.NameKey + "ji") { /* glued honorific */ }
        else if (name.Key != WakeNameMatcher.NameKey) return false;
        var next = 2;
        if (name.Key == WakeNameMatcher.NameKey && next < tokens.Count && Honorifics.Contains(tokens[next].Surface)) next++;
        if (next < tokens.Count && DescriptiveNext.Contains(tokens[next].Surface)) return false;
        return !tokens.Any(t => ReportedOrAbout.Contains(t.Surface));
    }

    /// <summary>S1-S2: one clearly requested language, none when negated / reported / a meaning request / a question.</summary>
    public static LanguageSwitchRequest SwitchRequest(string? text, IReadOnlyList<WakeToken> tokens)
    {
        if (tokens is null || tokens.Count == 0) return LanguageSwitchRequest.None;
        if (text is not null && (text.Contains('?') || text.Contains('？'))) return LanguageSwitchRequest.None;
        if (tokens.Any(t => Negations.Contains(t.Surface) || ReportedOrAbout.Contains(t.Surface) || MeaningWords.Contains(t.Surface) || QuestionWords.Contains(t.Surface)))
            return LanguageSwitchRequest.None;

        var found = LanguageSwitchRequest.None;
        for (var i = 0; i < tokens.Count; i++)
        {
            if (!LanguageNames.TryGetValue(tokens[i].Surface, out var lang)) continue;
            var prev = i > 0 ? tokens[i - 1].Surface : "";
            var prev2 = i > 1 ? tokens[i - 2].Surface : "";
            var nextTok = i + 1 < tokens.Count ? tokens[i + 1].Surface : "";
            var requested =
                Postpositions.Contains(nextTok)
                || (prev == "to" && prev2 == "switch")
                || prev == "speak" || (prev == "in" && (prev2 == "speak" || prev2 == "talk"))
                || nextTok == "only";
            if (!requested) continue;
            if (found != LanguageSwitchRequest.None && found != lang) return LanguageSwitchRequest.None;   // two languages: ambiguous
            found = lang;
        }
        return found;
    }

    // the tokenizer gives NFC text (a nukta letter such as ज़ is two code points in NFC), so every word list is NFC too
    private static HashSet<string> Nfc(HashSet<string> s) => new(s.Select(x => x.Normalize(System.Text.NormalizationForm.FormC)), StringComparer.Ordinal);

    private static Dictionary<string, LanguageSwitchRequest> NfcKeys(Dictionary<string, LanguageSwitchRequest> d) =>
        d.ToDictionary(kv => kv.Key.Normalize(System.Text.NormalizationForm.FormC), kv => kv.Value, StringComparer.Ordinal);

    private static bool IsGreeting(WakeToken t) =>
        t.Script == WakeNameScript.Devanagari ? DevanagariGreetings.Contains(t.Surface) : RomanGreetings.Contains(t.Surface);
}
