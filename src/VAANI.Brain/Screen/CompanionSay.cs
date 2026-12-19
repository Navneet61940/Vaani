// Port of the original screen-explain design SAY / say (lines 158-163): what she says, per language. Hindi grammar:
// "1 चीज़ रखी है" (singular) vs "N चीज़ें रखी हैं" (plural), exactly as the legacy table.
namespace VAANI.Brain.Screen;

public sealed class ScreenSay
{
    private readonly Func<int, int, string> _placed;
    private readonly Func<string, string> _fail;
    public string Cleared { get; }
    public string None { get; }
    public string TextOnly { get; }

    private ScreenSay(Func<int, int, string> placed, Func<string, string> fail, string cleared, string none, string textOnly)
    { _placed = placed; _fail = fail; Cleared = cleared; None = none; TextOnly = textOnly; }

    /// <summary>n items put on the screen, d left out because they could not be matched to it.</summary>
    public string Placed(int n, int dropped) => _placed(n, dropped);
    public string Fail(string why) => _fail(why);

    private static readonly ScreenSay English = new(
        (n, d) => $"I put {n} {(n == 1 ? "item" : "items")} on your screen{(d > 0 ? $"; {d} could not be matched to the screen and were left out" : "")}.",
        why => $"I could not do that: {why}",
        "Overlay hidden.", "There was nothing to hide.", "I read text only, so I cannot describe colours or pictures.");

    private static readonly ScreenSay Hinglish = new(
        (n, d) => $"Maine {n} cheez{(n == 1 ? "" : "en")} aapki screen par rakhi hain{(d > 0 ? $"; {d} screen se match nahi hui, isliye chhod di" : "")}.",
        why => $"Main yeh nahi kar paayi: {why}",
        "Overlay hata diya.", "Hatane ke liye kuch nahi tha.", "Main sirf text padhti hoon, rang ya tasveer nahi bata sakti.");

    private static readonly ScreenSay Hindi = new(
        (n, d) => $"मैंने आपकी स्क्रीन पर {n} {(n == 1 ? "चीज़ रखी है" : "चीज़ें रखी हैं")}{(d > 0 ? $"; {d} स्क्रीन से मेल नहीं खाईं, इसलिए छोड़ दीं" : "")}।",
        why => $"मैं यह नहीं कर पाई: {why}",
        "ओवरले हटा दिया।", "हटाने के लिए कुछ नहीं था।", "मैं सिर्फ़ टेक्स्ट पढ़ती हूँ, रंग या तस्वीर नहीं बता सकती।");

    public static ScreenSay For(ScreenLang lang) => lang switch { ScreenLang.Hindi => Hindi, ScreenLang.Hinglish => Hinglish, _ => English };
}
