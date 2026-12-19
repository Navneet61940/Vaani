namespace VAANI.Shell.Theme;

/// <summary>
/// UI strings owned by UX-b (partial of UiText; merged lazily on the first lookup, see UiText.ExtensionTables).
/// Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). All three texts are required; a key must not repeat in
/// another UiText*.cs table (a unit test fails on duplicates). Brand and proper nouns (Vaani, Whisper) may stay Latin in Hindi.
/// Prefixes: ribbon., rail. (new keys; the section names stay in UiText.cs), work., firstrun.
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] ShellEntries =
    {
        // ---- ribbon ----
        ("ribbon.tagline", "AI assistant", "एआई सहायक", "AI assistant"),
        ("ribbon.lang.tip", "Your language (she listens and replies in it). Click to change it: Hinglish, HI, EN",
            "आपकी भाषा (वह इसी में सुनती और जवाब देती है)। बदलने के लिए क्लिक करें: Hinglish, HI, EN",
            "Aapki bhasha (woh isi mein sunti aur jawab deti hai). Badalne ke liye click karein: Hinglish, HI, EN"),
        ("ribbon.stopall.tip", "Stop everything now (Ctrl+.)", "अभी सब कुछ रोकें (Ctrl+.)", "Abhi sab kuch rokein (Ctrl+.)"),

        // ---- rail ----
        ("rail.menu", "Menu", "मेनू", "Menu"),
        ("rail.collapse.tip", "Collapse or expand the navigation", "नेविगेशन छोटा या बड़ा करें", "Navigation chhota ya bada karein"),
        ("rail.work.tip", "Show or hide the work drawer: what she is doing in the background",
            "काम की दराज़ दिखाएँ या छिपाएँ: वह पृष्ठभूमि में क्या कर रही है",
            "Kaam ki drawer dikhayein ya chhupayein: woh background mein kya kar rahi hai"),
        ("rail.footnote", "AI assistant", "एआई सहायक", "AI assistant"),

        // ---- work drawer ----
        ("work.close", "Close", "बंद करें", "Band karein"),
        ("work.close.tip", "Close the work drawer", "काम की दराज़ बंद करें", "Kaam ki drawer band karein"),
        ("work.empty.hint", "When she starts something in the background, it shows up here with a Stop button.",
            "जब वह पृष्ठभूमि में कुछ शुरू करेगी, वह यहाँ रोकें बटन के साथ दिखेगा।",
            "Jab woh background mein kuch shuru karegi, woh yahan Stop button ke saath dikhega."),
        ("work.state.running", "Running", "चल रहा है", "Chal raha hai"),
        ("work.state.done", "Done", "पूरा हुआ", "Poora hua"),
        ("work.stop.tip", "Stop this job", "यह काम रोकें", "Yeh kaam rokein"),

        // ---- first run ----
        ("firstrun.title", "I am Vaani, an AI assistant",
            "मैं वाणी हूँ, एक एआई सहायक",
            "Main Vaani hoon, ek AI assistant"),
        ("firstrun.what", "I am an AI assistant, not a person. I work on this computer, I tell you what I am doing and why, and I stop the moment you press Stop all.",
            "मैं एआई सहायक हूँ, इंसान नहीं। मैं इसी कंप्यूटर पर काम करती हूँ, बताती हूँ कि मैं क्या कर रही हूँ और क्यों, और जैसे ही आप सब रोकें दबाते हैं, रुक जाती हूँ।",
            "Main AI assistant hoon, insaan nahi. Main isi computer par kaam karti hoon, batati hoon ki main kya kar rahi hoon aur kyon, aur jaise hi aap Sab rokein dabate hain, ruk jati hoon."),
        ("firstrun.langs", "Type or speak in English, Hindi (हिन्दी) or Hinglish. A bigger model is used only if you switch a provider on in Settings.",
            "अंग्रेज़ी, हिन्दी या हिंग्लिश में लिखें या बोलें। बड़ा मॉडल तभी इस्तेमाल होता है जब आप सेटिंग्स में कोई प्रदाता चालू करें।",
            "English, Hindi ya Hinglish mein likhein ya bolein. Bada model tabhi use hota hai jab aap Settings mein koi provider on karein."),
        ("firstrun.try", "Try asking", "ये पूछकर देखें", "Yeh poochh kar dekhein"),
        ("firstrun.ex1", "open the Q4 reports folder", "Q4 रिपोर्ट्स का फ़ोल्डर खोलो", "Q4 reports ka folder kholo"),
        ("firstrun.ex2", "summarise this week's main news", "इस हफ़्ते की मुख्य खबरों का सार बताओ", "is hafte ki mukhya khabron ka saar batao"),
        ("firstrun.ex3", "remind me tomorrow at 9 about the meeting", "कल सुबह 9 बजे मीटिंग की याद दिला देना", "kal subah 9 baje meeting ki yaad dila dena"),
        ("firstrun.ex.tip", "Put this sentence in the message box (nothing is sent until you press Send)",
            "यह वाक्य संदेश-बॉक्स में रखें (भेजें दबाने तक कुछ नहीं भेजा जाता)",
            "Yeh sentence message box mein rakhein (Send dabane tak kuch nahi bheja jata)"),
        ("firstrun.setup", "Optional: give her a face and a voice input", "वैकल्पिक: उसे चेहरा और आवाज़ सुनने की क्षमता दें", "Optional: usse chehra aur awaaz sunne ki kshamta dein"),
        ("firstrun.avatar", "Avatar model: put a .vrm file in %LOCALAPPDATA%\\Vaani\\avatar, or choose one in Settings (avatar.model.path). Without one she shows the built-in clay bust.",
            "अवतार मॉडल: एक .vrm फ़ाइल %LOCALAPPDATA%\\Vaani\\avatar में रखें, या सेटिंग्स (avatar.model.path) में चुनें। न हो तो बनी-बनाई मिट्टी की प्रतिमा दिखती है।",
            "Avatar model: ek .vrm file %LOCALAPPDATA%\\Vaani\\avatar mein rakhein, ya Settings (avatar.model.path) mein chunein. Na ho to built-in clay bust dikhta hai."),
        ("firstrun.speech", "Speech model: Vaani does not download models. Put a Whisper ggml file (for example ggml-small.bin) anywhere on this PC and set its path in Settings > Speech (stt.model.path). Without it you can still type.",
            "आवाज़ मॉडल: वाणी मॉडल डाउनलोड नहीं करती। इस पीसी पर कहीं भी एक Whisper ggml फ़ाइल (जैसे ggml-small.bin) रखें और सेटिंग्स > आवाज़ (stt.model.path) में उसका पाथ डालें। उसके बिना आप लिखकर बात कर सकते हैं।",
            "Speech model: Vaani model download nahi karti. Is PC par kahin bhi ek Whisper ggml file (jaise ggml-small.bin) rakhein aur Settings > Speech (stt.model.path) mein uska path daalein. Uske bina aap likhkar baat kar sakte hain."),
        ("firstrun.honest", "If something is not available yet, I will say so in words instead of pretending.",
            "अगर कुछ अभी उपलब्ध नहीं है, तो मैं दिखावा करने के बजाय शब्दों में बता दूँगी।",
            "Agar kuch abhi available nahi hai, to main dikhawa karne ke bajay shabdon mein bata dungi."),
        ("firstrun.start", "Start", "शुरू करें", "Shuru karein"),
        ("firstrun.start.tip", "Close this welcome and start", "यह स्वागत बंद करके शुरू करें", "Yeh welcome band karke shuru karein"),
    };
}
