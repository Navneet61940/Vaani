namespace VAANI.Shell.Theme;

/// <summary>
/// "Why no brain answered": the note under the degraded line, its button, the ribbon chip words and the brain health fixes. Partial of UiText,
/// merged lazily (see UiText.ExtensionTables). Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). Prefixes: brain., health.brain.
/// The note never carries a secret: only these fixed texts, a provider display name and an HTTP status number.
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] BrainEntries =
    {
        ("brain.note.title", "Why I could not think", "मैं क्यों नहीं सोच पाई", "Main kyun nahi soch paayi"),
        // ---- the reason (first sentence of the note) ----
        ("brain.reason.failed", "The brain did not answer: {0}.", "दिमाग़ ने जवाब नहीं दिया: {0}।", "Dimaag ne jawab nahi diya: {0}."),
        ("brain.reason.failed.named", "The brain ({0}) did not answer: {1}.", "दिमाग़ ({0}) ने जवाब नहीं दिया: {1}।", "Dimaag ({0}) ne jawab nahi diya: {1}."),
        ("brain.reason.unusable", "The brain answered, but I could not use its answer even after asking once more: {0}. The connection is fine.",
            "दिमाग़ ने जवाब दिया, पर एक बार और पूछने पर भी वह जवाब काम का नहीं था: {0}। कनेक्शन ठीक है।",
            "Dimaag ne jawab diya, par ek baar aur poochne par bhi woh jawab kaam ka nahi tha: {0}. Connection theek hai."),
        ("brain.reason.none", "No brain is set up on this PC. Open Brains and add a key for OpenRouter, Gemini, Claude, OpenAI or your own server.",
            "इस पीसी पर कोई दिमाग़ सेट नहीं है। Brains खोलें और OpenRouter, Gemini, Claude, OpenAI या अपने सर्वर की कुंजी जोड़ें।",
            "Is PC par koi dimaag set nahi hai. Brains kholein aur OpenRouter, Gemini, Claude, OpenAI ya apne server ki key jodein."),
        ("brain.reason.unknown", "I could not find out why no brain answered. Open Settings > Diagnostics, press Export diagnostics and send the file.",
            "मैं पता नहीं लगा पाई कि किसी दिमाग़ ने जवाब क्यों नहीं दिया। सेटिंग्स > डायग्नॉस्टिक्स खोलें, डायग्नॉस्टिक्स एक्सपोर्ट दबाएँ और वह फ़ाइल भेजें।",
            "Main pata nahi laga paayi ki kisi dimaag ne jawab kyun nahi diya. Settings > Diagnostics kholein, Export diagnostics dabayein aur woh file bhejein."),

        // ---- the typed failure inside brain.reason.failed ----
        ("brain.fail.unreachable", "the provider could not be reached (check the internet connection)",
            "प्रोवाइडर तक पहुँच नहीं हो सकी (इंटरनेट कनेक्शन जाँचें)",
            "provider tak pahunch nahi ho saki (internet connection check karein)"),
        ("brain.fail.http_5xx", "the provider answered HTTP {0}: its service is not answering; try again in a minute",
            "प्रोवाइडर ने HTTP {0} लौटाया: उसकी सेवा जवाब नहीं दे रही; एक मिनट बाद फिर कोशिश करें",
            "Provider ne HTTP {0} lautaya: uski service jawab nahi de rahi; ek minute baad phir try karein"),
        ("brain.fail.http_5xx.nostatus", "the provider's service is not answering; try again in a minute",
            "प्रोवाइडर की सेवा जवाब नहीं दे रही; एक मिनट बाद फिर कोशिश करें",
            "Provider ki service jawab nahi de rahi; ek minute baad phir try karein"),
        ("brain.fail.key_rejected", "the provider did not accept the key (check it in Settings)", "प्रोवाइडर ने कुंजी नहीं मानी (सेटिंग्स में जाँचें)", "provider ne key nahi maani (Settings mein check karein)"),
        ("brain.fail.http_4xx", "the request was refused (HTTP {0})", "अनुरोध ठुकरा दिया गया (HTTP {0})", "Request mana kar di gayi (HTTP {0})"),
        ("brain.fail.http_4xx.nostatus", "the request was refused", "अनुरोध ठुकरा दिया गया", "Request mana kar di gayi"),
        ("brain.fail.timeout", "it did not answer in time (timeout)", "उसने समय पर जवाब नहीं दिया (टाइमआउट)", "usne time par jawab nahi diya (timeout)"),
        ("brain.fail.bad_response", "its answer could not be used", "उसका जवाब इस्तेमाल नहीं हो सका", "uska jawab use nahi ho saka"),
        ("brain.fail.bad_format", "the answer was not in the format I need ({0})", "जवाब उस फ़ॉर्मेट में नहीं था जो मुझे चाहिए ({0})", "jawab us format mein nahi tha jo mujhe chahiye ({0})"),
        ("brain.fail.missing_key", "no key is saved for it", "उसके लिए कोई कुंजी सहेजी नहीं गई", "uske liye koi key save nahi hai"),
        ("brain.fail.privacy_blocked", "only outside providers are on, and private talk is never sent outside",
            "सिर्फ़ बाहर के प्रोवाइडर चालू हैं, और निजी बातचीत कभी बाहर नहीं भेजी जाती",
            "sirf bahar ke provider on hain, aur private baatcheet kabhi bahar nahi bheji jaati"),
        ("brain.fail.budget_exceeded", "the monthly budget cap is reached", "मासिक बजट सीमा पूरी हो गई है", "monthly budget cap poora ho gaya hai"),
        ("brain.fail.other", "it failed in a way I cannot name", "वह ऐसे विफल हुआ जिसका नाम मैं नहीं बता सकती", "woh aise fail hua jiska naam main nahi bata sakti"),

        // ---- the fix (second sentence) ----
        ("brain.fix.reasoning", "This looks like a \"thinking\" model that spent its answer on hidden thinking. Open Brains and pick a fast, normal model.",
            "लगता है यह \"सोचने वाला\" मॉडल है जिसने जवाब सोचने में ही खर्च कर दिया। Brains खोलकर कोई तेज़, सामान्य मॉडल चुनिए।",
            "Lagta hai yeh \"sochne wala\" model hai jisne jawab sochne mein hi kharch kar diya. Brains kholkar koi tez, normal model chuniye."),
        ("brain.fix.rephrase", "Please say it again in other words, or in smaller steps.", "कृपया इसे दूसरे शब्दों में, या छोटे-छोटे चरणों में फिर से कहिए।",
            "Please ise dusre shabdon mein, ya chhote steps mein phir se boliye."),
        ("brain.fix.settings", "Check this brain in Brains (key, model, and the Test button).", "सेटिंग्स > दिमाग़ में इस दिमाग़ की जाँच करें (कुंजी, मॉडल और टेस्ट बटन)।", "Settings > Brain mein is dimaag ko check karein (key, model aur Test button)."),

        // ---- buttons ----
        ("brain.btn.settings", "Open Brains", "Brains खोलें", "Brains kholein"),
        ("brain.btn.diagnostics", "Open Diagnostics", "डायग्नॉस्टिक्स खोलें", "Diagnostics kholein"),

        // ---- what happened after a button ----
        ("brain.status.opened_settings", "Opened Settings.", "सेटिंग्स खोल दीं।", "Settings khol di."),

        // ---- ribbon chip when the reason is known ----
        ("brain.chip.failed", "brain: not answering ({0})", "दिमाग़: जवाब नहीं दे रहा ({0})", "dimaag: jawab nahi de raha ({0})"),
        ("brain.chip.none", "brain: none set up", "दिमाग़: कोई सेट नहीं", "dimaag: koi set nahi"),
        ("brain.chip.unknown", "brain: none has answered (reason unknown)", "दिमाग़: किसी ने जवाब नहीं दिया (वजह पता नहीं)", "dimaag: kisi ne jawab nahi diya (wajah pata nahi)"),
        ("brain.short.unreachable", "unreachable", "पहुँच नहीं", "pahunch nahi"),
        ("brain.short.http_5xx", "service not answering", "सेवा जवाब नहीं दे रही", "service jawab nahi de rahi"),
        ("brain.short.http_4xx", "request refused", "अनुरोध ठुकराया", "request mana"),
        ("brain.short.key_rejected", "key not accepted", "कुंजी नहीं मानी", "key nahi maani"),
        ("brain.short.timeout", "timeout", "टाइमआउट", "timeout"),
        ("brain.short.bad_response", "unusable answer", "बेकार जवाब", "kaam ka jawab nahi"),
        ("brain.short.missing_key", "no key", "कुंजी नहीं", "key nahi"),
        ("brain.short.privacy_blocked", "private talk blocked", "निजी बातचीत रोकी गई", "private baatcheet roki gayi"),
        ("brain.short.budget_exceeded", "budget cap reached", "बजट सीमा पूरी", "budget cap poora"),
        ("brain.short.other", "failed", "विफल", "fail"),

        // ---- Health check: the brain fix that matches the last reason (BrainReasonHealthProbe) ----
        ("health.brain.title", "A brain answers", "कोई दिमाग़ जवाब देता है", "Koi dimaag jawab deta hai"),
        ("health.brain.fix", "Open Settings > Brain: check the key and the model of the provider that failed and press its Test button.",
            "सेटिंग्स > दिमाग़ खोलें: जिस प्रोवाइडर ने जवाब नहीं दिया उसकी कुंजी और मॉडल जाँचें और टेस्ट दबाएँ।",
            "Settings > Brain kholein: jis provider ne jawab nahi diya uski key aur model check karein aur Test dabayein."),
        ("health.brain.fix.none", "No brain is set up on this PC. Open Brains and add a key for OpenRouter, Gemini, Claude, OpenAI or your own server.",
            "इस पीसी पर कोई दिमाग़ सेट नहीं है। Brains खोलकर OpenRouter, Gemini, Claude, OpenAI या अपने सर्वर की कुंजी जोड़ें।",
            "Is PC par koi dimaag set nahi hai. Brains kholkar OpenRouter, Gemini, Claude, OpenAI ya apne server ki key jodein."),
    };
}
