// Fixed lines the engine says itself (W3Aa), in the person's language: English, Hinglish (Roman), Hindi (Devanagari); female first person.
// Degraded: when no model is reachable or its answer is unusable, Vaani says honestly that she cannot think right now and that she did NOT act.
// She never pretends to answer the question. The TurnResult carrying this line is labelled By = Rules, Degraded = true, Error set.
// Clarify: ONE short question, used when the plan's confidence is below the engine threshold and the plan did not ask its own question.
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

public static class ConversationReplies
{
    public static string Degraded(LanguageCode lang) => lang switch
    {
        LanguageCode.Hindi => "माफ़ कीजिए, अभी मैं सोच नहीं पा रही: मेरा भाषा मॉडल जवाब नहीं दे रहा। मैंने आपकी बात पर कोई काम नहीं किया।",
        LanguageCode.Hinglish => "Sorry, abhi main soch nahi paa rahi: mera language model jawab nahi de raha. Maine aapki baat par koi kaam nahi kiya.",
        _ => "Sorry, I can't think right now: my language model is not answering. I did not act on what you said.",
    };

    /// <summary>The decision could not be written to the trigger log, so it was not carried out (G12: no decision without its trigger).</summary>
    public static string NotRecorded(LanguageCode lang) => lang switch
    {
        LanguageCode.Hindi => "माफ़ कीजिए, मैं यह फ़ैसला लॉग में दर्ज नहीं कर पाई, इसलिए मैंने यह काम नहीं किया।",
        LanguageCode.Hinglish => "Sorry, main yeh faisla log mein darj nahi kar paayi, isliye maine yeh kaam nahi kiya.",
        _ => "Sorry, I could not record this decision in the log, so I did not do it.",
    };

    /// <summary>The planner wanted an action Vaani does not have (not in the action catalogue): she says so and asks ONE question, never guesses.</summary>
    public static string CannotDoYet(LanguageCode lang) => lang switch
    {
        LanguageCode.Hindi => "यह काम अभी मेरे बस में नहीं है, या मैं ठीक से समझ नहीं पाई। आप थोड़ा और बताएँगे?",
        LanguageCode.Hinglish => "Yeh kaam abhi mere bas mein nahi hai, ya main theek se samajh nahi paayi. Aap thoda aur batayenge?",
        _ => "I can't do that yet, or I didn't quite understand it. Could you tell me a little more?",
    };

    /// <summary>The planner picked a real action but a detail (which folder, what level, which address) was missing or not valid: ONE question.</summary>
    public static string NeedDetail(LanguageCode lang) => lang switch
    {
        LanguageCode.Hindi => "मैं समझ गई कि क्या करना है, पर एक बात साफ़ नहीं थी। ज़रा पूरा बताएँगे, जैसे कौन सा फ़ोल्डर, कितना वॉल्यूम या कौन सी साइट?",
        LanguageCode.Hinglish => "Main samajh gayi ki kya karna hai, par ek detail saaf nahi thi. Zara poora batayenge, jaise kaunsa folder, kitna volume ya kaunsi site?",
        _ => "I understood what to do, but one detail was not clear. Could you say it in full, like which folder, what volume or which site?",
    };

    public static string Clarify(LanguageCode lang) => lang switch
    {
        LanguageCode.Hindi => "मैं पक्का नहीं हूँ कि आप क्या चाहते हैं। थोड़ा और बताएँगे?",
        LanguageCode.Hinglish => "Main pakka nahi hoon ki aap kya chahte hain. Thoda aur batayenge?",
        _ => "I'm not sure what you'd like me to do. Could you say a little more?",
    };
}
