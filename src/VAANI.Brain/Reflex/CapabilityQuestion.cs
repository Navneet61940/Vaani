// "What can you do?" (owner report 2026-12-15: "tum kya kar sakte ho?" with the brain unreachable was answered with an internet offer for the
// sentence itself, and "it is your features?" was dropped). A question about Vaani's OWN abilities is answered from her real action
// catalogue without any brain (CapabilityAnswer), so it must be recognised without one. Like every reflex rule this is WHOLE-UTTERANCE and
// closed: every word must be (a) a word for "you / Vaani", (b) an ability word (features, capabilities, "kar sakti ho", "can ... do") or
// (c) a question / filler word, and the sentence needs one ability part addressed to her. Any other word ("what can you do WITH EXCEL",
// "tum kya kar RAHI ho") is no match and goes to the planner as before.
namespace VAANI.Brain.Reflex;

public static class CapabilityQuestion
{
    private static readonly HashSet<string> You = new(StringComparer.Ordinal)
    {
        "you", "your", "yours", "u", "ur", "tum", "tu", "tumhare", "tumhari", "tumhara", "tumhe", "tumhein", "tumko", "aap", "ap", "aapke", "aapki",
        "aapka", "apke", "apki", "apka", "aapko", "apko", "tere", "teri", "tera", "tujhe",
        "तुम", "तू", "तुम्हारे", "तुम्हारी", "तुम्हारा", "तुम्हें", "तुमको", "आप", "आपके", "आपकी", "आपका", "आपको", "तेरे", "तेरी", "तेरा", "तुझे",
    };

    // nouns that name her abilities ("your features", "aapki capabilities")
    private static readonly HashSet<string> AbilityNouns = new(StringComparer.Ordinal)
    {
        "feature", "features", "capability", "capabilities", "ability", "abilities", "skills", "functions", "functionality", "powers",
        "khoobiyan", "khubiyan", "fichar", "fichars", "kaam", "kam",
        "फीचर", "फीचर्स", "फ़ीचर", "फ़ीचर्स", "क्षमता", "क्षमताएँ", "क्षमताएं", "खूबियाँ", "खूबियां", "काम",
    };

    // "can ... do" (English) and "kar sakti / sakte / sakta" (Hinglish / Hindi): the verb part of "what can you do"
    private static readonly HashSet<string> DoVerbs = new(StringComparer.Ordinal) { "do", "kar", "kr", "कर" };
    private static readonly HashSet<string> CanVerbs = new(StringComparer.Ordinal)
    {
        "can", "could", "able", "sakte", "sakti", "sakta", "skte", "skti", "sakogi", "sakoge", "paati", "pati", "सकते", "सकती", "सकता", "सकोगी", "पाती",
    };

    // question words, copulas and small fillers that never change what the question asks
    private static readonly HashSet<string> Fillers = new(StringComparer.Ordinal)
    {
        "what", "which", "all", "else", "are", "is", "it", "its", "the", "these", "those", "tell", "me", "about", "list", "show", "of", "to", "do", "does",
        "there", "any", "some", "kind", "things", "thing", "here",
        "kya", "kya-kya", "kaun", "kaunse", "kaunsi", "konse", "konsi", "se", "si", "hai", "hain", "ho", "h", "batao", "bataiye", "bata", "btao", "mujhe",
        "sab", "sabhi", "aur", "kuch", "ke", "ki", "ka", "baare", "mein", "me", "hi", "to", "toh", "ye", "yeh", "sakte", "sakti",
        "क्या", "कौन", "कौनसे", "कौनसी", "से", "है", "हैं", "हो", "बताओ", "बताइए", "बताइये", "मुझे", "सब", "सभी", "और", "कुछ", "के", "की", "का",
        "बारे", "में", "ये", "यह", "तो",
    };

    /// <summary>True when the WHOLE sentence asks what Vaani herself can do / what her features are.</summary>
    public static bool Matches(string? text)
    {
        var norm = ReflexText.Normalize(text);
        if (norm is null) return false;
        var tokens = norm.Split(' ');
        var addressed = false; var noun = false; var verbDo = false; var verbCan = false; var secondPersonCopula = false;
        foreach (var t in tokens)
        {
            var known = false;
            if (You.Contains(t)) { addressed = true; known = true; }
            if (AbilityNouns.Contains(t)) { noun = true; known = true; }
            if (DoVerbs.Contains(t)) { verbDo = true; known = true; }
            if (CanVerbs.Contains(t)) { verbCan = true; known = true; }
            if (t is "ho" or "हो" or "sakogi" or "सकोगी") secondPersonCopula = true;
            if (Fillers.Contains(t)) known = true;
            if (!known) return false;
        }
        // "your features", "aapki capabilities kya hain" / "what can you do", "tum kya kar sakti ho" / "kya kar sakti ho" (the 2nd-person "ho" addresses her).
        // The verb form needs its question word: "tum kar sakti ho?" alone (= "can you do it?") is a follow-up, not this question
        var asks = tokens.Any(t => t is "what" or "kya" or "क्या");
        var ability = noun || (verbDo && asks && (verbCan || addressed));
        return ability && (addressed || (verbDo && verbCan && secondPersonCopula));
    }
}
