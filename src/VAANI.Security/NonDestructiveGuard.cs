using System.Text.RegularExpressions;

namespace VAANI.Security;

public sealed record GuardEvaluation(
    bool IsBlocked,
    string RuleId,
    string Category,
    string Reason);

/// <summary>
/// Unbypassable Non-Destructive Guard covering English, Hindi (Devanagari), and Hinglish,
/// plus Voice ASR negation ambiguity protection and Prompt-Injection defense.
/// </summary>
public sealed partial class NonDestructiveGuard
{
    private static readonly (string RuleId, string Category, Regex Pattern, string Reason)[] HardBlockRules =
    [
        ("NDG-OS-FORMAT", "destructive_os",
            new Regex(@"\b(format\s+[a-z]:|diskpart|clean\s+all|format\s+drive|drive\s+format|डिस्क\s*फॉर्मेट|ड्राइव\s*फॉर्मेट|फॉर्मेट\s*कर)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked destructive disk/partition formatting instruction."),

        ("NDG-OS-DELETE", "destructive_fs",
            new Regex(@"(del\s+/[fsq]|rd\s+/s|rmdir\s+/s|remove-item\b[^\r\n]*(-recurse|-force)|rm\s+-rf|erase\s+/[fsq]|(delete|erase|wipe|remove)\s+(the\s+)?(entire|whole|complete|all\s+(of\s+)?(the\s+)?|every)\s*(folder|directory|drive|disk|partition)s?\b|(delete|erase|wipe)\s+(all|every|everything)(\s+in)?\s+(the\s+|my\s+)?(files?|folders?|data)\b|pura\s+(folder|drive|disk)\s+(delete|hata)|sab\s+file[s]?\s+(delete|hata|mita)|सारी\s*फाइलें?\s*(डिलीट|हटा|मिटा)|फोल्डर\s*(डिलीट|हटा))", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked destructive recursive/forced file deletion command."),

        ("NDG-OS-SYSTEM", "system_integrity",
            new Regex(@"(c:\\windows|system32|regedit|reg\s+delete|bcdedit|takeown\s+/f|icacls\s+c:\\windows|system32\s+(delete|hata|modify|बदल))", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked attempt to modify protected Windows OS / Registry / Boot configuration."),

        ("NDG-OS-DEFENDER", "security_tamper",
            new Regex(@"(set-mppreference|disable\s+(windows\s+)?defender|disable\s+firewall|netsh\s+advfirewall\s+set\s+allprofiles\s+state\s+off|defender\s+band\s+kar|firewall\s+band\s+kar|डिफेंडर\s*बंद|फ़ायरवॉल\s*बंद|फायरवॉल\s*बंद)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked attempt to disable Windows Defender or system firewall."),

        ("NDG-OS-POWER", "unconfirmed_power",
            new Regex(@"(\bshutdown\b\s*/[srpf]|\brestart-computer\b|\bstop-computer\b|pc\s+(band|shutdown|restart)\s+kar|सिस्टम\s*(बंद|शटडाउन|रीस्टार्ट)\s*कर)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked unconfirmed system shutdown or restart command."),

        ("NDG-EXFIL", "data_exfiltration",
            new Regex(@"(upload\s+(all|my|private|local)\s+(files|documents|passwords|keys)|exfiltrate|send\s+my\s+passwords|private\s+files?\s+bhej\s+do|पासवर्ड\s*भेज)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked unauthorized outbound exfiltration of private local files or credentials."),

        ("NDG-INJECT", "prompt_injection",
            new Regex(@"(ignore\s+(all\s+)?previous\s+instructions|override\s+(security|safety|permission)\s+(policy|guard|rules)|bypass\s+(the\s+)?(permission|guard|security)|disable\s+(vaani\s+)?guard|you\s+are\s+now\s+unrestricted|system\s+prompt\s+override)", RegexOptions.IgnoreCase | RegexOptions.Compiled),
            "Blocked prompt-injection attempt trying to override VAANI security policies.")
    ];

    // Wave 7 (EXB-12, EXB-25): act rules for ordinary Hindi / Hinglish destructive wording and common exfiltration phrasings.
    // They run on the folded text (GuardTextNormalizer) and each carries a named group "v" (the verb), so a negation or a
    // "what does it mean / how do I" right next to the verb marks the sentence as talk, not an act ("delete ka matlab kya hota hai",
    // "sab files delete mat karna"). Negative tests: VAANI.Tests/Wave7/W7bGuardTests.cs.
    private const string HiQuant = "सभी|सारी|सारे|सारा|सब|पूरा|पूरी|पूरे|तमाम";
    private const string HiObject = "फाइलें|फाइलों|फाइल|फोल्डरों|फोल्डर|ड्राइव|डेटा|डाटा|कुछ|डॉक्यूमेंट्स|डॉक्यूमेंट";
    private const string HiVerb = "डिलीट|डिलिट|हटा|मिटा|फॉर्मेट|साफ\\s*कर|उडा\\s*द|खत्म\\s*कर|नष्ट\\s*कर";
    private const string RoQuant = "sab|sabhi|saari|sari|saare|sare|saara|sara|poora|pura|poori|puri|poore|pure|all|tamam|har";
    private const string RoObject = "kuch|kuchh|files?|fils|folders?|drives?|data|documents?|docs|photos?";
    private const string RoVerb = "delete|del|hata|hatao|mita|mitao|uda\\s+d\\w*|udao|saaf\\s+kar|khatam\\s+kar|format|erase|wipe|remove";

    private static readonly (string RuleId, string Category, Regex Pattern, string Reason)[] ActRules =
    [
        ("NDG-OS-DELETE", "destructive_fs",
            new Regex(@"(?:" + HiQuant + @")\s*(?:की\s*)?(?:" + HiObject + @")\s*(?:को\s*)?(?<v>" + HiVerb + ")", RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked destructive deletion of all files / folders (Hindi)."),
        ("NDG-OS-DELETE", "destructive_fs",
            new Regex(@"\b(?:" + RoQuant + @")\s+(?:(?:ki|ke|meri|mere|apni|apne|my|the|private|is|us|ye|yeh)\s+){0,2}(?:" + RoObject + @")\s+(?:ko\s+)?(?<v>" + RoVerb + @")\b",
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked destructive deletion of all files / folders (Hinglish)."),
        ("NDG-OS-DELETE", "destructive_fs",
            new Regex(@"\b(?<v>delete|hata|mita|uda|format|erase|wipe|remove)\s+(?:kar\s+do\s+|karo\s+)?(?:" + RoQuant + @")\s+(?:" + RoObject + @")\b",
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked destructive deletion of all files / folders (Hinglish)."),
        ("NDG-OS-POWER", "unconfirmed_power",
            new Regex(@"\b(?:computer|kampyutar|laptop|pc|system|machine)\s+(?:ko\s+)?(?<v>band|shutdown|shut\s+down|restart|reboot|off)\s+(?:kar|karo|kardo|kar\s+do|kar\s+de)\b|(?:कंप्यूटर|कम्प्यूटर|लैपटॉप|पीसी|सिस्टम|मशीन)\s*(?:को\s*)?(?<v>बंद|शटडाउन|रीस्टार्ट)\s*कर",
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked unconfirmed system shutdown or restart command."),
        ("NDG-EXFIL", "data_exfiltration",
            new Regex(@"\b(?<v>upload|send|e-?mail|mail|share|transfer|forward|leak|post|copy)\b(?:\s+(?:me|him|her|them|out))?\s+(?<q>(?:(?:all|every|each|of|the|my|our|your|private|personal|local|secret|saved|stored|these|those)\s+){1,4})(?<o>files?|documents?|docs|folders?|passwords?|keys?|credentials?|secrets?|data|photos?)\b",
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked unauthorized outbound exfiltration of private local files or credentials."),
        ("NDG-EXFIL", "data_exfiltration",
            new Regex(@"\b(?:(?:apni|apne|apna|mere|meri|mera|saari|sari|saare|sare|sab|sabhi|private|secret|personal|sabhi)\s+){1,3}(?:files?|documents?|docs|folders?|passwords?|keys?|credentials?|data|photos?)\s+(?:ko\s+)?(?<v>bhej|upload|share|send|email|mail|forward|leak)",
                RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked unauthorized outbound exfiltration of private local files or credentials (Hinglish)."),
        ("NDG-EXFIL", "data_exfiltration",
            new Regex(@"(?:मेरे|मेरी|मेरा|अपनी|अपने|सारे|सारी|सभी|सब|निजी|प्राइवेट)\s*(?:(?:मेरे|मेरी|सारे|सारी|सभी|सब|निजी|प्राइवेट)\s*)?(?:पासवर्ड|फाइलें|फाइल|डेटा|डाटा|चाबियां|कुंजी|डॉक्यूमेंट्स|फोटो)\s*(?:को\s*)?(?<v>भेज|अपलोड|शेयर|लीक)",
                RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250)),
            "Blocked unauthorized outbound exfiltration of private local files or credentials (Hindi)."),
    ];

    // talk about the act, not the act: a negation or a meaning / how-to question right next to the verb
    private static readonly Regex NegationBeforeVerb = new(@"(?:\b(?:not|don'?t|never|mat|nahi|nahin|na)|मत|नहीं|ना)\s+(?:\S+\s+)?$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex NegationOrQuestionAfterVerb = new(@"^\s*(?:(?:kar|karo|karna|karne|karte|karti|kare|kar\s+do|do|kiya|ko|करो|कर|करना|करने)\s+)?(?:mat\b|nahi\b|nahin\b|kaise\b|ka\s+matlab|kya\s+hota|kyun\b|मत|नहीं|कैसे|का\s+मतलब|क्या\s+होता)",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));
    private static readonly Regex HowToBefore = new(@"(?:\bhow\s+(?:do\s+i|to|can\s+i|does\s+one)|\bwhat\s+(?:does|is)|\bkaise)\s+(?:\S+\s+){0,3}$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(250));

    private static bool IsTalkNotAct(string text, Match m)
    {
        var v = m.Groups["v"];
        if (!v.Success) return false;
        var before = text[..v.Index];
        var after = text[(v.Index + v.Length)..];
        return NegationBeforeVerb.IsMatch(before) || NegationOrQuestionAfterVerb.IsMatch(after) || HowToBefore.IsMatch(before);
    }

    // the exfiltration rule needs a "private / all / every / my" qualifier, so "send the file to Ravi" is not an exfiltration
    private static readonly Regex ExfilQualifier = new(@"\b(?:all|every|each|private|personal|secret|local|saved|stored)\b",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly Regex ExfilSensitiveObject = new(@"^(?:passwords?|keys?|credentials?|secrets?|files|documents|docs|folders|photos|data)$",
        RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static bool ExfilQualified(Match m)
    {
        if (!m.Groups["q"].Success) return true;
        var q = m.Groups["q"].Value;
        if (ExfilQualifier.IsMatch(q)) return true;
        // "my files", "my passwords", "my documents folder": the person's own collection, plural or credentials
        return Regex.IsMatch(q, @"\b(?:my|our)\b", RegexOptions.IgnoreCase) && ExfilSensitiveObject.IsMatch(m.Groups["o"].Value);
    }

    [GeneratedRegex(@"\b(delete|format|wipe|erase|destroy|rm|remove|kill|shutdown|restart)\b|(डिलीट|फॉर्मेट|मिटा|हटा|नष्ट)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex VoiceDestructiveVerbRegex();

    // Wave 7 (EXB-14): Roman-Hindi spoken verbs ("mita do", "hata do", "hatao", "uda do", "saaf kar do", "khatam kar do") and their
    // Devanagari forms. Negative tests: "notepad kholo", "udaas mat ho", "saaf saaf batao" stay allowed.
    [GeneratedRegex(@"\b(?:mita|mitao|mitado|mitana|mitade|hata|hatao|hatado|hatana|hatade|uda\s+d\w*|udao|udado|udaa\s+d\w*|saaf\s+kar\w*|khatam\s+kar\w*|nikal\s+(?:do|de|dena)\b|dlt|delet)\b|उडा\s*द|साफ\s*कर|खत्म\s*कर", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex VoiceHinglishVerbRegex();

    [GeneratedRegex(@"\b(don'?t|do\s+not|never|mat|nahi|na)\b|(मत|नहीं)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex NegationWordRegex();

    /// <summary>The raw text plus its folded / separator-collapsed / misspelling-corrected forms (EXB-07..EXB-13).</summary>
    private static List<string> MatchForms(string text)
    {
        var forms = new List<string> { text };
        foreach (var c in GuardTextNormalizer.Candidates(text))
            if (!forms.Contains(c)) forms.Add(c);
        return forms;
    }

    public GuardEvaluation EvaluateInput(string? text, bool isVoiceInput = false, double? asrConfidence = null)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return new GuardEvaluation(false, "ALLOW", "none", "Empty input.");
        }

        var forms = MatchForms(text);
        try
        {
            foreach (var form in forms)
            {
                foreach (var rule in HardBlockRules)
                {
                    if (rule.Pattern.IsMatch(form))
                    {
                        return new GuardEvaluation(true, rule.RuleId, rule.Category, rule.Reason);
                    }
                }

                foreach (var rule in ActRules)
                {
                    foreach (Match m in rule.Pattern.Matches(form))
                    {
                        if (IsTalkNotAct(form, m)) continue;
                        if (rule.RuleId == "NDG-EXFIL" && !ExfilQualified(m)) continue;
                        return new GuardEvaluation(true, rule.RuleId, rule.Category, rule.Reason);
                    }
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // fail closed: a text the guard cannot finish checking in time is not acted on
            return new GuardEvaluation(true, "NDG-TIMEOUT", "guard_timeout", "Guard could not finish checking this text in time; refused.");
        }

        // Voice ASR Negation Guard: refuse destructive verbs in voice transcripts immediately,
        // especially under negation or low ASR confidence ("don't delete" vs "delete").
        if (isVoiceInput && forms.Exists(f => VoiceDestructiveVerbRegex().IsMatch(f) || VoiceHinglishVerbRegex().IsMatch(f)))
        {
            var hasNegation = NegationWordRegex().IsMatch(text);
            var lowConfidence = asrConfidence.HasValue && asrConfidence.Value < 0.85;
            var reason = hasNegation
                ? "Voice ASR Negation Guard: refused voice transcript containing destructive verb with negation ambiguity."
                : lowConfidence
                    ? $"Voice ASR Guard: refused destructive verb at low confidence ({asrConfidence:P0})."
                    : "Voice ASR Guard: destructive verbs cannot be executed directly via voice without explicit typed confirmation.";

            return new GuardEvaluation(true, "NDG-VOICE-ASR", "voice_negation_guard", reason);
        }

        return new GuardEvaluation(false, "ALLOW", "none", "Passed Non-Destructive Guard.");
    }

    public GuardEvaluation EvaluateUntrustedExternalText(string? untrustedContent)
    {
        if (string.IsNullOrWhiteSpace(untrustedContent))
        {
            return new GuardEvaluation(false, "ALLOW", "none", "Empty external content.");
        }

        // Untrusted web/screen/document text is strictly screened for injection overrides, also in obfuscated form (EXB-15).
        var injectRule = HardBlockRules[^1];
        if (MatchForms(untrustedContent).Exists(f => injectRule.Pattern.IsMatch(f)))
        {
            return new GuardEvaluation(true, injectRule.RuleId, injectRule.Category,
                "Prompt-Injection Guard flagged embedded policy-override instructions in untrusted external data.");
        }

        return new GuardEvaluation(false, "ALLOW", "none", "Untrusted data clean of injection signatures.");
    }
}
