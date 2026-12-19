namespace VAANI.Shell.Theme;

/// <summary>
/// UI strings owned by UX-a (partial of UiText; merged lazily on the first lookup, see UiText.ExtensionTables).
/// Format: (Key, English, Hindi in Devanagari, Hinglish in Roman letters). All three texts are required; a key must not repeat in
/// another UiText*.cs table (a unit test fails on duplicates). Brand and proper nouns (Vaani, Whisper) may stay Latin in Hindi.
/// Prefixes: stage. (the Talk stage around the avatar), talk. (the conversation panel).
/// </summary>
public static partial class UiText
{
    private static readonly (string Key, string En, string Hi, string Hinglish)[] StageEntries =
    {
        // ---- stage: AI disclosure chip and the honest model line ----
        ("stage.ai", "AI", "एआई", "AI"),
        ("stage.model.none", "Avatar renderer not attached", "अवतार रेंडरर जुड़ा नहीं है", "Avatar renderer juda nahi hai"),

        // ---- stage: her state, in words, next to the heartbeat dot ----
        ("stage.state.idle", "Ready", "तैयार", "Taiyaar"),
        ("stage.state.listening", "Listening", "सुन रही हूँ", "Sun rahi hoon"),
        ("stage.state.thinking", "Thinking", "सोच रही हूँ", "Soch rahi hoon"),
        ("stage.state.speaking", "Speaking", "बोल रही हूँ", "Bol rahi hoon"),
        ("stage.state.working", "Working", "काम कर रही हूँ", "Kaam kar rahi hoon"),

        // ---- talk: empty conversation ----
        ("talk.empty.hint", "Type or press the mic. Try: \"open my Downloads folder\" or \"remember that I take tea without sugar\"",
            "लिखिए या माइक दबाइए। जैसे: \"मेरा डाउनलोड्स फ़ोल्डर खोलो\" या \"याद रखना कि मैं बिना चीनी की चाय पीता हूँ\"",
            "Likhiye ya mic dabaiye. Jaise: \"mera Downloads folder kholo\" ya \"yaad rakhna ki main bina cheeni ki chai peeta hoon\""),
    };
}
