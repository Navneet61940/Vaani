// FX 2026-12-14 (acceptance run 3, self-brain class). The small brain (Qwen3.5-2B) wrote replies that CLAIM things it never did and are weak:
//   "Mic ki settings kholne ke liye maine settings page par jaane ki koshish ki ..."   (an attempt that never happened)
//   "Delhi mein aaj mausam kaisa hai? Main search kar rahi hoon."                      (repeats the question, claims a search, searches nothing)
//   "Main Hindi mein baat kar rahi hoon, karungi."                                     (claims a language switch)
//   "volume_up" for "Apni awaaz Windows wali kar do"                                   (awaaz = her VOICE here, not the loudness)
// This guard reads ONLY the small brain's own output (and the person's sentence for the echo / volume checks) and never routes by keywords: it turns
// "I am searching" into the real internet rung (a search the person is asked about), drops claimed effects / attempts and echoes of the question, and
// adds the honest line. Pure and deterministic.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

public enum SelfBrainReplyVerdict { Clean, Search, Repaired }

public sealed record SelfBrainReplyCheck(SelfBrainReplyVerdict Verdict, string Reply);

public static class SelfBrainReplyGuard
{
    private const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly TimeSpan T = TimeSpan.FromMilliseconds(100);

    // "main search kar rahi hoon", "dhoondh rahi hoon", "internet par dekh rahi hoon", "I'm searching / looking it up", "खोज रही हूँ"
    private static readonly Regex SearchClaim = new(@"\b(search|dhoondh|dhundh|dhoond|khoj|google|look(?:ing)?\s+(?:it\s+)?up|check)\w*\s+(?:kar\s+)?(?:rahi|raha|karungi|kar\s+rahi)\b|\binternet\s+par\s+(?:dekh|dhoondh|search|khoj)\w*\s+(?:rahi|karungi)\b|\bI(?:'m| am)\s+(?:now\s+)?(?:searching|looking\s+(?:it\s+)?up|checking\s+online)|(खोज|ढूँढ|ढूंढ|सर्च\s*कर)\s*रही", O, T);

    // an attempt or an effect she did not do: "koshish ki", "jaane ki koshish", "tried to", "कोशिश की", "maine ... khol/badal/set ..."
    private static readonly Regex AttemptClaim = new(@"\b(koshish\s+ki|koshish\s+kar\s+rahi|try\s+ki|I\s+(?:have\s+)?tried\s+to|I\s+attempted|maine\s+[^.!?\n]{0,40}\b(?:jaane|kholne|badalne|set\s+karne)\b)|कोशिश\s*की", O, T);

    // a language switch she did not make: "main Hindi mein baat kar rahi hoon", "I am speaking Hindi now"
    private static readonly Regex LanguageClaim = new(@"\bmain\s+(hindi|english|hinglish|angrezi)\s+mein\s+(baat|bol|jawab)\w*\s+(kar\s+)?rahi\b|\bI(?:'m| am)\s+(?:now\s+)?(speaking|talking|answering)\s+(?:in\s+)?(hindi|english|hinglish)\b|मैं\s*(हिंदी|हिन्दी|अंग्रेज़ी)\s*में\s*(बात|बोल)", O, T);

    private static readonly Regex SentenceSplit = new(@"(?<=[.!?।])\s+", RegexOptions.CultureInvariant, T);

    /// <summary>Checks one self-brain reply. Search = it says it is searching (the ladder runs the real internet rung instead); Repaired = claims or an
    /// echo of the person's sentence were removed and the honest line added; Clean = unchanged.</summary>
    public static SelfBrainReplyCheck Check(string? reply, string? sentence, LanguageCode lang)
    {
        var text = (reply ?? "").Trim();
        if (text.Length == 0) return new(SelfBrainReplyVerdict.Clean, text);
        try
        {
            if (SearchClaim.IsMatch(text)) return new(SelfBrainReplyVerdict.Search, text);
            var parts = SentenceSplit.Split(text).Where(s => s.Trim().Length > 0).ToList();
            var kept = new List<string>();
            var claimed = EffectClaimKind.None;
            var echoed = false;
            foreach (var s in parts)
            {
                if (LanguageClaim.IsMatch(s)) { claimed = EffectClaimKind.Language; continue; }
                if (AttemptClaim.IsMatch(s) || ClaimGuard.Find(s) != EffectClaimKind.None)
                {
                    if (claimed == EffectClaimKind.None) claimed = ClaimGuard.Find(s) == EffectClaimKind.Language ? EffectClaimKind.Language : EffectClaimKind.Effect;
                    continue;
                }
                if (IsEcho(s, sentence)) { echoed = true; continue; }
                kept.Add(s.Trim());
            }
            if (claimed == EffectClaimKind.None && !echoed) return new(SelfBrainReplyVerdict.Clean, text);
            var body = string.Join(" ", kept).Trim();
            if (body.Length == 0) body = LadderReplies.FinalQuestion(lang);
            if (claimed != EffectClaimKind.None) body = body + " " + ClaimGuard.HonestLine(claimed, lang);
            VAANI.Diagnostics.VaaniLog.Info("selfbrain.claim_guard", new { claimed = claimed.ToString(), echo = echoed });
            return new(SelfBrainReplyVerdict.Repaired, body.Trim());
        }
        catch (RegexMatchTimeoutException) { return new(SelfBrainReplyVerdict.Clean, text); }
    }

    /// <summary>True when a reply sentence is (almost) the person's own sentence repeated back.</summary>
    public static bool IsEcho(string replySentence, string? personSentence)
    {
        static string N(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), @"[^\p{L}\p{N}]+", " ").Trim();
        var a = N(replySentence); var b = N(personSentence);
        if (a.Length < 8 || b.Length < 8) return false;
        if (a == b) return true;
        var wa = a.Split(' '); var wb = b.Split(' ').ToHashSet();
        return wa.Length >= 3 && wa.Count(w => wb.Contains(w)) >= wa.Length * 0.85 && Math.Abs(wa.Length - wb.Count) <= 2;
    }

    private static readonly Regex VolumeCue = new(@"\b(volume|loud|louder|quiet|quieter|tez|tej|dheem|dheere|dheema|dhimi|halki|badha|badhao|kam|zyada|jyada|mute|unmute|sound|level|percent|\d+)\b|%|आवाज़\s*(बढ़ा|कम|तेज़|धीम)|वॉल्यूम|बढ़ा|धीमी|तेज़", O, T);

    /// <summary>FX 2026-12-14: a volume act from the small brain needs a loudness cue in the sentence ("awaaz badhao", "volume 20", "mute"); "apni awaaz
    /// Windows wali kar do" (her VOICE) has none, so the act is not taken (she asks instead). Non-volume acts are always fine here.</summary>
    public static bool VolumeActFits(string? action, string? sentence)
    {
        if (action is not ("volume_up" or "volume_down" or "volume_set" or "volume_mute" or "volume_unmute")) return true;
        try
        {
            var s = sentence ?? "";
            // only a sentence about a VOICE CHANGE ("awaaz Windows wali / Piper wali / badal do", "change your voice") without a loudness cue is refused
            return !(VoiceChange.IsMatch(s) && !VolumeCue.IsMatch(s));
        }
        catch (RegexMatchTimeoutException) { return false; }
    }

    private static readonly Regex VoiceChange = new(@"\b(awaaz|aawaz|awaz|aavaaz|voice)\b[^.!?\n]{0,30}\b(wali|wala|windows|piper|badal\w*|change|switch|dusri|doosri|female|male)\b|\b(change|switch)\s+(?:your\s+|the\s+)?voice\b|आवाज़?\s*[^।?!]{0,20}(वाली|बदल)",
        O, T);

    /// <summary>The one question when "awaaz" could mean the loudness or her voice.</summary>
    public static string VoiceOrVolume(LanguageCode l) => l switch
    {
        LanguageCode.English => "Do you want my voice changed (Piper or Windows voice), or the loudness?",
        LanguageCode.Hindi => "आप मेरी आवाज़ बदलना चाहते हैं (Piper या Windows वाली), या आवाज़ धीमी-तेज़ करना?",
        _ => "Aap meri awaaz badalna chahte hain (Piper ya Windows wali), ya awaaz dheemi-tez karni hai?",
    };
}
