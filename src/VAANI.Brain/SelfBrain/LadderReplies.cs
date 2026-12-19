// The short spoken lines of the failure ladder (Jarvis contract point 2: "every step is spoken short"), in English / Hindi (Devanagari) /
// Hinglish (Roman), female first person. Each says honestly what did not work and what she does next; the last rung is always ONE concrete
// question, and the "nothing can run" line names exactly what she needs.
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

/// <summary>Why the first brain (the main brain, the planner model) did not give a usable plan.</summary>
public enum BrainMiss
{
    /// <summary>No brain is set up / signed in (nothing was called).</summary>
    None,
    /// <summary>Called, but it could not be reached or failed.</summary>
    Unreachable,
    /// <summary>No answer within the budget.</summary>
    Slow,
    /// <summary>It answered, but the answer could not be used (after the repair retry).</summary>
    Unusable,
}

public static class LadderReplies
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch
    {
        LanguageCode.English => en,
        LanguageCode.Hindi => hi,
        _ => hg,
    };

    /// <summary>Step code of a main-brain miss ("brain:unreachable" ...).</summary>
    public static string Code(BrainMiss m) => "brain:" + m switch
    {
        BrainMiss.None => "none",
        BrainMiss.Slow => "slow",
        BrainMiss.Unusable => "unusable",
        _ => "unreachable",
    };

    /// <summary>"Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon." (the self brain answers next).</summary>
    public static string BrainToSelf(LanguageCode l, BrainMiss m) => m switch
    {
        BrainMiss.Slow => L(l, "My main brain did not answer in time, so I'm using my own mind.", "मेरे मुख्य दिमाग से समय पर जवाब नहीं आया, अपने दिमाग से देख रही हूँ।",
            "Mere main dimaag se samay par jawab nahi aaya, apne dimaag se dekh rahi hoon."),
        // 2026-12-15 (examiner): the brain WAS reached; its answer stayed unusable after one more try. Never said as a connection problem
        BrainMiss.Unusable => L(l, "My brain's answer was not usable even after I asked again, so I'm using my own small mind.",
            "दोबारा पूछने पर भी मेरे दिमाग का जवाब काम का नहीं निकला, इसलिए अपने छोटे दिमाग से देख रही हूँ।",
            "Dobara poochne par bhi mere dimaag ka jawab kaam ka nahi nikla, isliye apne chhote dimaag se dekh rahi hoon."),
        _ => L(l, "I couldn't reach my main brain, so I'm using my own mind.", "अपने मुख्य दिमाग तक नहीं पहुँच पाई, इसलिए अपने दिमाग से देख रही हूँ।",
            "Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon."),
    };

    /// <summary>The main-brain miss alone, as one short sentence (used when the self brain could not help either).</summary>
    public static string BrainMissed(LanguageCode l, BrainMiss m) => m switch
    {
        BrainMiss.Slow => L(l, "My main brain did not answer in time. A \"thinking\" (reasoning) model is often too slow for this: open Brains and pick a fast, normal model.",
            "मेरे मुख्य दिमाग से समय पर जवाब नहीं आया। \"सोचने वाला\" (reasoning) मॉडल अक्सर बहुत धीमा होता है: Brains खोलकर कोई तेज़, सामान्य मॉडल चुनिए।",
            "Mere main dimaag se samay par jawab nahi aaya. \"Sochne wala\" (reasoning) model aksar bahut dheema hota hai: Brains kholkar koi tez, normal model chuniye."),
        BrainMiss.Unusable => L(l, "I could not make a usable plan for this, even after asking my brain again. If your model is a \"thinking\" (reasoning) one, open Brains and pick a fast, normal model.",
            "दोबारा पूछने पर भी मैं इसका सही प्लान नहीं बना पाई। अगर आपका मॉडल \"सोचने वाला\" (reasoning) है, तो Brains खोलकर कोई तेज़, सामान्य मॉडल चुनिए।",
            "Dobara poochne par bhi main iska sahi plan nahi bana paayi. Agar aapka model \"sochne wala\" (reasoning) hai, to Brains kholkar koi tez, normal model chuniye."),
        _ => L(l, "I couldn't reach my main brain.", "मैं अपने मुख्य दिमाग तक नहीं पहुँच पाई।", "Main apne main dimaag tak nahi pahunch paayi."),
    };

    /// <summary>Triage said "big work" and the main brain could not take it: the honest line (the small model is not asked to fake a long answer).</summary>
    public static string BigNeedsBrain(LanguageCode l, BrainMiss m) => L(l,
        "That is a big task and I need my main brain (the cloud brain) for it. " + BrainMissed(l, m) + " Please check Settings > Brain and ask again.",
        "यह बड़ा काम है और इसके लिए मुझे मेरा मुख्य दिमाग (क्लाउड ब्रेन) चाहिए। " + BrainMissed(l, m) + " Settings > Brain देखिए और दोबारा बोलिए।",
        "Yeh bada kaam hai aur iske liye mujhe mera main dimaag (cloud brain) chahiye. " + BrainMissed(l, m) + " Settings > Brain dekhiye aur phir bolna.");

    /// <summary>The self brain says it needs facts it does not have: the internet rung follows.</summary>
    public static string ToInternet(LanguageCode l) =>
        L(l, "I don't know this for sure, so I'll look on the internet.", "यह मुझे पक्का नहीं पता, इंटरनेट पर देखती हूँ।", "Yeh mujhe pakka nahi pata, internet par dekhti hoon.");

    /// <summary>Why the self brain could not help (said before the internet offer / the final question).</summary>
    public static string SelfDown(LanguageCode l, SelfBrainCallFailure? f) => f switch
    {
        SelfBrainCallFailure.NotInstalled => L(l, "My own mind is not installed on this PC.", "मेरा अपना दिमाग इस PC पर इंस्टॉल नहीं मिला।", "Mera apna dimaag is PC par install nahi mila."),
        SelfBrainCallFailure.NotEnoughMemory => L(l, "There is not enough free memory for my own mind right now.", "अभी मेरे अपने दिमाग के लिए खाली RAM काफ़ी नहीं है।",
            "Abhi mere apne dimaag ke liye khaali RAM kaafi nahi hai."),
        SelfBrainCallFailure.Timeout => L(l, "My own mind took too long.", "मेरे अपने दिमाग ने बहुत देर लगा दी।", "Mere apne dimaag ne bahut der laga di."),
        null => L(l, "My own mind's answer was not usable.", "मेरे अपने दिमाग का जवाब काम का नहीं था।", "Mere apne dimaag ka jawab kaam ka nahi tha."),
        _ => L(l, "My own mind is not answering right now.", "मेरा अपना दिमाग अभी जवाब नहीं दे रहा।", "Mera apna dimaag abhi jawab nahi de raha."),
    };

    /// <summary>The last rung when nothing understood the sentence and no internet is available: ONE concrete question (the fast lane still
    /// answers plain requests like these without any brain).</summary>
    public static string FinalQuestion(LanguageCode l) => L(l,
        "Could you say it again in one short line, like \"open Notepad\" or \"what is the date today\"?",
        "क्या आप इसे एक छोटी लाइन में फिर से कहेंगे, जैसे \"नोटपैड खोलो\" या \"आज की तारीख बताओ\"?",
        "Aap ise ek chhoti line mein phir se bolenge, jaise \"Notepad kholo\" ya \"aaj ki date batao\"?");

    /// <summary>Nothing at all can run (no main brain, no self brain, no internet): the honest line that says what she needs, as one question.</summary>
    public static string NoBrain(LanguageCode l, SelfBrainCallFailure? self) => NoBrainSetUp(l, self);

    /// <summary>2026-12-15 (owner report): no brain could understand the sentence. Says plainly WHY (no brain key is set up, or the brain cannot be
    /// reached; her own mind is not installed or has no memory), WHERE to fix it (Settings &gt; Brain), as ONE question, and what she can still do
    /// without a brain. Never an internet offer for a sentence that is not a lookup.</summary>
    public static string NoBrain(LanguageCode l, BrainMiss miss, SelfBrainCallFailure? self) => miss == BrainMiss.Unreachable
        ? (self == SelfBrainCallFailure.NotEnoughMemory
            ? L(l, "I can't reach my main brain, and there is not enough free memory for my own mind. Will you check the key under Settings > Brain? Until then I can do plain things: time, battery, volume, opening an app.",
                "मेरे मुख्य दिमाग से कनेक्शन नहीं हो रहा, और मेरे अपने दिमाग के लिए RAM कम है। क्या आप Settings > Brain में कुंजी जाँचेंगे? तब तक मैं सीधे काम कर सकती हूँ: समय, बैटरी, वॉल्यूम, ऐप खोलना।",
                "Apne main dimaag tak nahi pahunch paayi, aur mere apne dimaag ke liye RAM kam hai. Settings > Brain mein key check karenge? Tab tak main seedhe kaam kar sakti hoon: time, battery, volume, app kholna.")
            : L(l, "I can't reach my main brain, and my own mind is not installed on this PC. Will you check the key under Settings > Brain? Until then I can do plain things: time, battery, volume, opening an app.",
                "मेरे मुख्य दिमाग से कनेक्शन नहीं हो रहा, और मेरा अपना दिमाग इस PC पर इंस्टॉल नहीं है। क्या आप Settings > Brain में कुंजी जाँचेंगे? तब तक मैं सीधे काम कर सकती हूँ: समय, बैटरी, वॉल्यूम, ऐप खोलना।",
                "Apne main dimaag tak nahi pahunch paayi, aur mera apna dimaag is PC par install nahi hai. Settings > Brain mein key check karenge? Tab tak main seedhe kaam kar sakti hoon: time, battery, volume, app kholna."))
        : NoBrainSetUp(l, self);

    private static string NoBrainSetUp(LanguageCode l, SelfBrainCallFailure? self) => self == SelfBrainCallFailure.NotEnoughMemory
        ? L(l, "No mind is running for me right now: I need a brain key (OpenRouter, Gemini, Claude or OpenAI), or about 3 GB of free memory for my own mind. Will you add a key under Settings > Brain? Until then I can do plain things like the time or volume.",
            "अभी मेरे पास कोई दिमाग नहीं चल रहा: ब्रेन की कुंजी चाहिए, या मेरे अपने दिमाग के लिए करीब 3 GB खाली RAM। क्या आप Settings > Brain में कुंजी जोड़ेंगे? तब तक मैं समय या वॉल्यूम जैसे सीधे काम कर सकती हूँ।",
            "Mere paas abhi koi dimaag nahi chal raha: brain key chahiye, ya mere apne dimaag ke liye kareeb 3 GB khaali RAM. Settings > Brain mein key jodenge? Tab tak main time ya volume jaise seedhe kaam kar sakti hoon.")
        : L(l, "No mind is running for me right now: I need a brain key or my own mind's file. Will you add a key under Settings > Brain? Until then I can do plain things like the time, battery, volume or opening an app.",
            "अभी मेरे पास कोई दिमाग नहीं चल रहा: ब्रेन की कुंजी या मेरे अपने दिमाग की फ़ाइल चाहिए। क्या आप Settings > Brain में कुंजी जोड़ेंगे? तब तक मैं समय, बैटरी, वॉल्यूम या ऐप खोलने जैसे सीधे काम कर सकती हूँ।",
            "Mere paas abhi koi dimaag nahi chal raha: brain key ya self brain ki file chahiye. Settings > Brain mein key jodenge? Tab tak main time, battery, volume ya app kholne jaise seedhe kaam kar sakti hoon.");

    // ---- internet rung (web_search handler) ----

    /// <summary>"Internet par mila (Wikipedia: Delhi): ..." - the answer from the result, source named.</summary>
    public static string WebAnswer(LanguageCode l, string answer, string source) => L(l,
        $"From the internet ({source}): {answer}", $"इंटरनेट पर मिला ({source}): {answer}", $"Internet par mila ({source}): {answer}");

    /// <summary>No result: say so and ask ONE concrete question.</summary>
    public static string WebNothing(LanguageCode l, string query) => L(l,
        $"I found nothing reliable on the internet about \"{query}\". Could you add a detail, like the full name or the place?",
        $"इंटरनेट पर मुझे \"{query}\" के बारे में कुछ पक्का नहीं मिला। क्या आप थोड़ा और बताएँगे, जैसे पूरा नाम या जगह?",
        $"Internet par mujhe \"{query}\" ke baare mein kuch pakka nahi mila. Aap thoda aur batayenge, jaise poora naam ya jagah?");

    /// <summary>The internet could not be reached: say so and ask ONE concrete question.</summary>
    public static string WebFailed(LanguageCode l) => L(l,
        "I couldn't reach the internet, so I found nothing. Shall I try again once your connection is back?",
        "मैं इंटरनेट तक नहीं पहुँच पाई, इसलिए कुछ नहीं ढूँढ पाई। कनेक्शन ठीक होने पर क्या मैं फिर से कोशिश करूँ?",
        "Main internet tak nahi pahunch paayi, isliye kuch nahi dhoondh paayi. Connection theek hone par kya main phir se koshish karun?");

    /// <summary>The internet search is not connected in this build / runtime.</summary>
    public static string WebNotConnected(LanguageCode l) => L(l,
        "Internet search is not connected here, so I could not look it up. Could you tell me a bit more so I can answer from what I know?",
        "यहाँ इंटरनेट खोज जुड़ी नहीं है, इसलिए मैं नहीं ढूँढ पाई। क्या आप थोड़ा और बताएँगे ताकि मैं अपनी जानकारी से जवाब दूँ?",
        "Yahan internet search juda nahi hai, isliye main dhoondh nahi paayi. Aap thoda aur batayenge taaki main apni jaankari se jawab doon?");

    /// <summary>Owner 2026-12-17 (open list item 6): the sentence reported someone else's order (or asked about one) and the plan was work or a note: nothing is
    /// started, she asks whether the person wants it themself.</summary>
    public static string NotYourOrder(LanguageCode l) => L(l,
        "That sounds like someone else's request. Do you want me to do it? Tell me directly and I will.",
        "यह किसी और की कही बात लगती है। क्या आप चाहते हैं कि मैं यह करूँ? मुझसे सीधे कहिए, तो कर दूँगी।",
        "Yeh kisi aur ki kahi baat lagti hai. Kya aap chahte hain ki main yeh karun? Mujhe seedha boliye, toh kar dungi.");
}
