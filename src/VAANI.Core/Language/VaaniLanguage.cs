// Owner decision 2026-12-13: language auto-detect is removed. Vaani has exactly three languages: Hinglish (the DEFAULT), Hindi and English.
// The person's setting (key conversation.language) decides the reply language and the speech-to-text language; nothing is guessed from the
// text or the audio any more. LanguageCode.Auto stays only as an internal "not stated" value (for example a planner answer that names no
// language, or a reflex that did not match); every behavioural use resolves it to the setting through OrDefault.
using VAANI.Core.Models;

namespace VAANI.Core.Language;

public static class VaaniLanguage
{
    /// <summary>Stored setting key of the person's language ("hinglish" | "hi" | "en").</summary>
    public const string SettingKey = "conversation.language";

    /// <summary>The default language (fresh install, and any stored value that is not one of the three).</summary>
    public const LanguageCode Default = LanguageCode.Hinglish;

    /// <summary>The three choices, in the order Settings shows them.</summary>
    public static IReadOnlyList<LanguageCode> Choices { get; } = new[] { LanguageCode.Hinglish, LanguageCode.Hindi, LanguageCode.English };

    /// <summary>A concrete language stays; Auto / an out-of-range value becomes the default (Hinglish).</summary>
    public static LanguageCode OrDefault(LanguageCode l) => l is LanguageCode.English or LanguageCode.Hindi or LanguageCode.Hinglish ? l : Default;

    /// <summary>A stored value: en / english -> English, hi / hindi -> Hindi, hinglish -> Hinglish; auto, empty, missing or unknown -> Hinglish.</summary>
    public static LanguageCode Parse(string? stored)
    {
        var s = (stored ?? "").Trim().ToLowerInvariant();
        return s switch
        {
            "en" or "english" => LanguageCode.English,
            "hi" or "hindi" => LanguageCode.Hindi,
            "hinglish" => LanguageCode.Hinglish,
            _ => Default,
        };
    }

    /// <summary>True only for the canonical stored forms ("hinglish", "hi", "en"); anything else is rewritten on load.</summary>
    public static bool IsCanonical(string? stored) => stored is "hinglish" or "hi" or "en";

    /// <summary>The canonical stored form (also the speech-to-text language tag): hinglish / hi / en. Auto writes the default.</summary>
    public static string ToStored(LanguageCode l) => OrDefault(l) switch
    {
        LanguageCode.English => "en",
        LanguageCode.Hindi => "hi",
        _ => "hinglish",
    };

    /// <summary>The speech-to-text tag for the setting: "hinglish", "hi" or "en" (never "auto" or empty).</summary>
    public static string SttTag(LanguageCode l) => ToStored(l);
}
