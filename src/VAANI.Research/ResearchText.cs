using VAANI.Core.Models;

namespace VAANI.Research;

/// <summary>Sentences of the research report, in English, Hindi (Devanagari) and Hinglish (Roman Hindi). The English headings keep the key word so the report stays searchable.</summary>
public static class ResearchText
{
    private static string P(LanguageCode l, string en, string hi, string hing) => l switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hing, _ => en };

    public static string ContradictionsHeading(LanguageCode l) => P(l, "## Contradictions", "## विरोधाभास (Contradictions)", "## Contradictions (Virodhabhas)");
    public static string OpenQuestionsHeading(LanguageCode l) => P(l, "## Open Questions", "## खुले सवाल (Open Questions)", "## Open Questions (Khule sawaal)");

    public static string NoContradictions(LanguageCode l) => P(l,
        "*None found. This check only compares numbers stated about the same thing; it does not prove that the sources agree.*",
        "*कोई नहीं मिला। यह जाँच सिर्फ़ एक ही बात पर दी गई संख्याओं की तुलना करती है; इससे यह साबित नहीं होता कि स्रोत एकमत हैं।*",
        "*Koi nahi mila. Yeh jaanch sirf ek hi baat par di gayi numbers ki tulna karti hai; isse yeh saabit nahi hota ki sources ekmat hain.*");
    public static string NoOpenQuestions(LanguageCode l) => P(l, "*None recorded.*", "*कोई दर्ज नहीं।*", "*Koi darj nahi.*");

    public static string NoSources(LanguageCode l, string topic) => P(l,
        $"No sources were found for '{topic}', so nothing here is a verified fact.",
        $"'{topic}' के लिए कोई स्रोत नहीं मिला, इसलिए यहाँ कुछ भी पुष्ट तथ्य नहीं है।",
        $"'{topic}' ke liye koi source nahi mila, isliye yahan kuch bhi pushta tathya nahi hai.");
    public static string SingleSource(LanguageCode l) => P(l,
        "Only one source was found; a second, independent source is needed before this is cross-verified.",
        "सिर्फ़ एक स्रोत मिला; इसकी पुष्टि के लिए दूसरा, स्वतंत्र स्रोत चाहिए।",
        "Sirf ek source mila; iski pushti ke liye doosra, swatantra source chahiye.");
    public static string SettleContradiction(LanguageCode l) => P(l,
        "Which of the two disagreeing figures is right? Check a third, independent source.",
        "दोनों अलग संख्याओं में से कौन सी सही है? तीसरा, स्वतंत्र स्रोत देखिए।",
        "Dono alag numbers mein se kaun si sahi hai? Teesra, swatantra source dekhiye.");

    public static string WebNotEnabled(LanguageCode l) => P(l,
        "Web research is not enabled (setting research.web.enabled is off), so this report uses only the local sources. Nothing was searched on the internet.",
        "वेब खोज चालू नहीं है (सेटिंग research.web.enabled बंद है), इसलिए यह रिपोर्ट सिर्फ़ स्थानीय स्रोतों पर है। इंटरनेट पर कुछ नहीं खोजा गया।",
        "Web research on nahi hai (setting research.web.enabled off hai), isliye yeh report sirf local sources par hai. Internet par kuch nahi khoja gaya.");
    public static string WebFailed(LanguageCode l, string why) => P(l,
        $"The web search could not be completed ({why}); this report uses only the local sources.",
        $"वेब खोज पूरी नहीं हो सकी ({why}); यह रिपोर्ट सिर्फ़ स्थानीय स्रोतों पर है।",
        $"Web search poori nahi ho saki ({why}); yeh report sirf local sources par hai.");
    public static string WebNoResults(LanguageCode l) => P(l,
        "The web search found nothing for this topic.",
        "वेब खोज में इस विषय पर कुछ नहीं मिला।",
        "Web search mein is vishay par kuch nahi mila.");
}
