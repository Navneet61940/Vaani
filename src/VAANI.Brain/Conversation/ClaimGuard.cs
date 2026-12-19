// 2026-12-14 (FW honesty class, owner acceptance run2): a planner REPLY said "Ab se main Hindi mein baat karungi" while the language chip stayed Hinglish, and
// "main toh abhi Notepad khol chuki hoon" when nothing was started. A statement that an effect happened (something opened, closed, changed, set, sent,
// deleted, installed; "from now on I speak Hindi") may only come from an executed act's RESULT (the handlers' verified outcome). This guard checks
// Vaani's OWN reply text of a turn that executed NO act (kind reply): when it claims such an effect, the honest line is appended in the person's
// language ("maine abhi asal mein kuch nahi khola ya badla"). It reads only Vaani's output, never the person's words, and it never blocks or routes
// anything: understanding stays with the planner. Act / work turns are not checked here: their shown text IS the handler's result (or the held
// question), the planner's own line is not shown for them (RuntimeConversationPort.MapTurns).
using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

public enum EffectClaimKind { None, Language, Effect }

public static class ClaimGuard
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan T = TimeSpan.FromMilliseconds(100);

    // "from now on I speak Hindi" / "ab se main Hindi mein baat karungi" / "अब से मैं हिंदी में बात करूँगी"
    private static readonly Regex[] LanguageClaims =
    {
        new(@"\b(ab se|aaj se|abhi se)\b[^.!?\n]{0,30}\b(hindi|english|hinglish|angrezi)\b[^.!?\n]{0,20}\b(baat|bol|jawab|reply)\w*", O, T),
        new(@"\bfrom now on\b[^.!?\n]{0,30}\b(speak|talk|reply|answer|respond)\w*\b[^.!?\n]{0,20}\b(hindi|english|hinglish)\b", O, T),
        new(@"\bI('ve| have)? (switched|changed|set)\b[^.!?\n]{0,30}\b(language|hindi|english|hinglish)\b", O, T),
        new(@"(अब से|आज से)[^.!?।\n]{0,30}(हिंदी|हिन्दी|अंग्रेज़ी|अंग्रेजी|इंग्लिश|हिंग्लिश)[^.!?।\n]{0,20}(बात|बोल|जवाब)", O, T),
    };

    // first-person "it is done / I am doing it now" for an effect on this computer or the outside world
    private static readonly Regex[] EffectClaims =
    {
        // Hinglish: "khol chuki hoon", "khol diya", "khol rahi hoon", "band kar diya", "set kar di", "badal diya", "bhej diya", "delete kar diya"
        new(@"\b(khol|band|chalu|chala|set|badal|change|switch|delete|hata|bhej|install|start|mute|unmute)\w*\s+(kar\s+)?(chuki|diya|di|dee|rahi|daali|dali)\b", O, T),
        // English: "I opened / I've opened / I have changed", "I'm opening / I am switching"
        new(@"\bI('ve| have)? (opened|closed|changed|switched|started|launched|turned (on|off)|muted|deleted|sent|installed)\b", O, T),
        new(@"\bI('m| am) (now )?(opening|closing|changing|switching|starting|launching|turning|muting|deleting|sending|installing)\b", O, T),
        // Hindi: "खोल दिया", "खोल चुकी हूँ", "खोल रही हूँ", "बदल दिया", "सेट कर दिया", "भेज दिया"
        new(@"(खोल|बंद कर|बदल|सेट कर|भेज|हटा|डिलीट कर|चालू कर)\s*(दिया|दी|चुकी|रही)", O, T),
    };

    /// <summary>What kind of effect the reply claims (None when it claims none). Never throws.</summary>
    public static EffectClaimKind Find(string? reply)
    {
        if (string.IsNullOrWhiteSpace(reply)) return EffectClaimKind.None;
        try
        {
            if (LanguageClaims.Any(r => r.IsMatch(reply))) return EffectClaimKind.Language;
            if (EffectClaims.Any(r => r.IsMatch(reply))) return EffectClaimKind.Effect;
        }
        catch (RegexMatchTimeoutException) { }
        return EffectClaimKind.None;
    }

    /// <summary>The honest line for a claim with no executed act, in the person's language.</summary>
    public static string HonestLine(EffectClaimKind kind, LanguageCode lang) => (kind, lang) switch
    {
        (EffectClaimKind.Language, LanguageCode.English) => "To be clear: I have not changed my language setting yet. Shall I change it?",
        (EffectClaimKind.Language, LanguageCode.Hindi) => "साफ़ बता दूँ: मैंने अभी अपनी भाषा की सेटिंग नहीं बदली है। क्या मैं बदल दूँ?",
        (EffectClaimKind.Language, _) => "Saaf bata doon: maine abhi apni bhasha ki setting nahi badli hai. Kya main badal doon?",
        (_, LanguageCode.English) => "To be clear: I have not actually opened or changed anything this time.",
        (_, LanguageCode.Hindi) => "साफ़ बता दूँ: इस बार मैंने असल में कुछ नहीं खोला या बदला।",
        _ => "Saaf bata doon: is baar maine asal mein kuch nahi khola ya badla.",
    };

    /// <summary>The reply of a turn that executed NO act: unchanged when it claims no effect, else with the honest line appended. Never throws.</summary>
    public static string? Honest(string? reply, LanguageCode lang)
    {
        var kind = Find(reply);
        if (kind == EffectClaimKind.None) return reply;
        VAANI.Diagnostics.VaaniLog.Info("reply.effect_claim", new { kind = kind.ToString() });
        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("effect_claim", kind.ToString());
        return reply!.TrimEnd() + " " + HonestLine(kind, lang);
    }
}
