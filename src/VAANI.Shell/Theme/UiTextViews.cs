namespace VAANI.Shell.Theme;

/// <summary>
/// UI strings owned by UX-c (partial of UiText; merged lazily on the first lookup, see UiText.ExtensionTables).
/// Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). All three texts are required; a key must not repeat in
/// another UiText*.cs table (a unit test fails on duplicates). Brand and proper nouns (Vaani, Whisper) may stay Latin in Hindi.
/// New keys only (prefixes research., memory., screen., settings.); the older keys of these views stay in UiText.cs.
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] ViewsEntries =
    {
        // ---- avatar overlay + GUI mode (owner 2026-12-17) ----
        ("overlay.mic", "Talk (voice)", "बोलिए (आवाज़)", "Boliye (awaaz)"),
        ("overlay.mic.stop", "Stop listening", "सुनना बंद करें", "Sunna band karein"),
        ("overlay.settings", "Settings", "सेटिंग्स", "Settings"),
        ("overlay.gui", "Open the full window", "पूरी विंडो खोलें", "Poori window kholein"),
        ("overlay.quit", "Quit Vaani", "वाणी बंद करें", "Vaani band karein"),
        ("overlay.size.small", "Small avatar", "छोटा अवतार", "Chhota avatar"),
        ("overlay.size.medium", "Medium avatar", "मध्यम अवतार", "Madhyam avatar"),
        ("overlay.size.large", "Large avatar", "बड़ा अवतार", "Bada avatar"),
        ("settings.guimode.label", "GUI mode: show the full window (chat, tabs, settings). Off (default): only the avatar floats on the screen, with no title bar; drag her to move, use the buttons above her for voice, settings and the window.", "GUI मोड: पूरी विंडो दिखाएँ (चैट, टैब, सेटिंग्स)। बंद (डिफ़ॉल्ट): स्क्रीन पर सिर्फ़ अवतार तैरता है, बिना टाइटल बार के; उसे खींचकर हिलाएँ, ऊपर के बटनों से आवाज़, सेटिंग्स और विंडो खोलें।", "GUI mode: poori window dikhao (chat, tabs, settings). Off (default): screen par sirf avatar tairta hai, bina title bar ke; use kheench kar hilao, upar ke buttons se awaaz, settings aur window kholo."),
        // ---- research ----
        ("research.done", "Done", "पूरा हुआ", "Poora hua"),
        ("research.failed", "Failed", "असफल", "Asafal"),
        ("research.stopped", "Stopped", "रोका गया", "Roka gaya"),
        ("research.empty.hint", "Try: \"Compare the three best phone plans for me and tell me which one to pick.\"",
            "कहकर देखिए: \"मेरे लिए तीन सबसे अच्छे फ़ोन प्लान की तुलना करो और बताओ कौन-सा चुनूँ।\"",
            "Bolkar dekhiye: \"Mere liye teen sabse achhe phone plan compare karo aur batao kaun sa chunoon.\""),

        // ---- memory ----
        ("memory.empty.hint", "Try: \"Remember that my sister's birthday is on 4 March.\"",
            "कहकर देखिए: \"याद रखना कि मेरी बहन का जन्मदिन 4 मार्च को है।\"",
            "Bolkar dekhiye: \"Yaad rakhna ki meri behen ka birthday 4 March ko hai.\""),

        // ---- screen ----
        ("screen.sub", "Let her point at things on your screen and explain them.",
            "उसे अपनी स्क्रीन की चीज़ों की ओर इशारा करके समझाने दीजिए।",
            "Usse apni screen ki cheezon ki taraf ishara karke samjhane dijiye."),
        ("screen.card.hint.off", "Turn it on when you want her to point at things on your screen.",
            "जब चाहें कि वह आपकी स्क्रीन की चीज़ों की ओर इशारा करे, इसे चालू कीजिए।",
            "Jab chahein ki woh aapki screen ki cheezon ki taraf ishara kare, ise on kijiye."),
        ("screen.last.empty", "No explanation yet. With the lens on, ask her what something on your screen is.",
            "अभी कोई व्याख्या नहीं। लेंस चालू करके उससे पूछिए कि आपकी स्क्रीन पर कोई चीज़ क्या है।",
            "Abhi koi vyakhya nahi. Lens on karke usse poochiye ki aapki screen par koi cheez kya hai."),

        // ---- settings ----
        ("settings.sub", "Choose how she talks with you, which brains she may use and what she is allowed to do.",
            "तय कीजिए कि वह आपसे कैसे बात करे, कौन-से दिमाग़ इस्तेमाल करे और उसे क्या करने की अनुमति है।",
            "Tay kijiye ki woh aapse kaise baat kare, kaun se dimaag use kare aur use kya karne ki permission hai."),
        ("settings.general.title", "General", "सामान्य", "General"),
        ("settings.general.help", "Languages and how the window behaves.", "भाषाएँ और विंडो का व्यवहार।", "Bhashayein aur window ka behaviour."),
        ("settings.budget.help", "Outside providers cost money. Set a monthly limit here.",
            "बाहरी प्रदाताओं पर पैसा लगता है। यहाँ मासिक सीमा तय कीजिए।",
            "Bahari providers par paisa lagta hai. Yahan monthly limit tay kijiye."),
        ("settings.privacy.title", "Privacy and safety", "गोपनीयता और सुरक्षा", "Privacy aur suraksha"),
        ("settings.privacy.help", "Actions that change your computer stay off until you allow them here.",
            "आपके कंप्यूटर में बदलाव करने वाले कार्य तब तक बंद रहते हैं जब तक आप यहाँ अनुमति न दें।",
            "Aapke computer mein badlav karne wale kaam tab tak band rehte hain jab tak aap yahan permission na dein."),
        ("settings.about.help", "What Vaani is, and what you are looking at.", "वाणी क्या है, और आप क्या देख रहे हैं।", "Vaani kya hai, aur aap kya dekh rahe hain."),
    };
}
