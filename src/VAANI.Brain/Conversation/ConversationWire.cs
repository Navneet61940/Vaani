// Closed wire names for the conversation planner JSON (W3Aa). The prompt is generated from these arrays, so prompt and validator cannot drift.
// Parsing is exact and case-sensitive: anything else is not a member of the closed set.
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

public static class ConversationWire
{
    public static IReadOnlyList<string> KindNames { get; } = ["reply", "act", "work", "remember"];
    public static IReadOnlyList<string> LanguageNames { get; } = ["english", "hindi", "hinglish"];
    public static IReadOnlyList<string> PrivacyNames { get; } = ["private", "normal"];
    public static IReadOnlyList<string> SizeNames { get; } = ["small", "medium", "large"];
    public static IReadOnlyList<string> CategoryNames { get; } =
        ["none", "code", "research", "document", "reasoning", "chat", "control", "memory", "screen_explain"];

    public static string Kind(TurnKind k) => KindNames[(int)k];
    public static string Privacy(PrivacyClass p) => PrivacyNames[(int)p];
    public static string Size(TaskSize s) => SizeNames[(int)s];
    public static string Category(WorkCategory c) => CategoryNames[(int)c];

    public static string Language(LanguageCode l) => l switch
    {
        LanguageCode.Hindi => "hindi",
        LanguageCode.Hinglish => "hinglish",
        LanguageCode.English => "english",
        _ => "auto",
    };

    public static bool TryParseKind(string? s, out TurnKind v) => TryIndex(KindNames, s, out v);
    public static bool TryParsePrivacy(string? s, out PrivacyClass v) => TryIndex(PrivacyNames, s, out v);
    public static bool TryParseSize(string? s, out TaskSize v) => TryIndex(SizeNames, s, out v);
    public static bool TryParseCategory(string? s, out WorkCategory v) => TryIndex(CategoryNames, s, out v);

    /// <summary>"english" | "hindi" | "hinglish" only (Auto is never a valid answer language).</summary>
    public static bool TryParseLanguage(string? s, out LanguageCode v)
    {
        v = s switch { "english" => LanguageCode.English, "hindi" => LanguageCode.Hindi, "hinglish" => LanguageCode.Hinglish, _ => LanguageCode.Auto };
        return v != LanguageCode.Auto;
    }

    private static bool TryIndex<T>(IReadOnlyList<string> names, string? s, out T value) where T : struct, Enum
    {
        value = default;
        if (s is null) return false;
        for (var i = 0; i < names.Count; i++)
        {
            if (!string.Equals(names[i], s, StringComparison.Ordinal)) continue;
            value = (T)Enum.ToObject(typeof(T), i);
            return true;
        }
        return false;
    }
}
