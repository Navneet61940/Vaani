using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Wiring.LiveMode;

/// <summary>The fixed lines Live Mode says (the model's own 'say' line is used for step results; these cover the loop's own situations).</summary>
public static class LiveText
{
    private static string L(LanguageCode l, string en, string hi, string hing) => VaaniLanguage.OrDefault(l) switch { LanguageCode.Hindi => hi, LanguageCode.Hinglish => hing, _ => en };

    public static string Started(LanguageCode l, int minutes, int steps) => L(l,
        $"Live mode is on for {minutes} minutes. Tell me what to do; say stop any time.",
        $"लाइव मोड {minutes} मिनट के लिए चालू है। बताइए क्या करना है; कभी भी रुकिए बोल दीजिए।",
        $"Live mode {minutes} minute ke liye chalu hai. Batao kya karna hai; kabhi bhi ruko bol dena.");
    public static string StartedOpen(LanguageCode l) => L(l,
        "Live mode is on. I react to your voice until you tell me to stop.",
        "लाइव मोड चालू है। जब तक आप रुकने को नहीं कहेंगे, मैं आपकी आवाज़ पर चलूँगी।",
        "Live mode chalu hai. Jab tak tum ruko nahi bologe, main tumhari awaaz par chalungi.");
    public static string Ended(LanguageCode l, string reason) => L(l, "Live mode is off.", "लाइव मोड बंद हो गया।", "Live mode band ho gaya.") + reason switch
    {
        "expired" => L(l, " The time is over.", " समय पूरा हुआ।", " Time khatam ho gaya."),
        "used_up" => L(l, " The steps are used up.", " स्टेप पूरे हो गए।", " Steps khatam ho gaye."),
        "takeover" => L(l, " You moved the mouse.", " आपने माउस हिलाया।", " Tumne mouse hilaya."),
        _ => "",
    };
    public static string NeedsYes(LanguageCode l) => L(l, "Live mode needs your yes first.", "लाइव मोड के लिए पहले आपकी हाँ चाहिए।", "Live mode ke liye pehle tumhari haan chahiye.");
    public static string PinSet(LanguageCode l) => L(l, "A PIN is set for screen control, so I will not start Live Mode without it.", "स्क्रीन कंट्रोल के लिए PIN लगा है, इसलिए मैं उसके बिना लाइव मोड शुरू नहीं करूँगी।", "Screen control ke liye PIN laga hai, isliye uske bina Live mode shuru nahi karungi.");
    public static string NoModel(LanguageCode l) => L(l, "I cannot reach my main model right now, so I cannot do live steps.", "अभी मेरा मुख्य मॉडल नहीं मिल रहा, इसलिए मैं लाइव स्टेप नहीं कर सकती।", "Abhi mera main model nahi mil raha, isliye live steps nahi kar sakti.");
    public static string Unsure(LanguageCode l) => L(l, "I did not hear that clearly. Please say it again.", "मैंने साफ़ नहीं सुना। कृपया दोबारा बोलिए।", "Maine saaf nahi suna. Dobara bolo.");
    public static string NeedsConfirm(LanguageCode l, string what) => L(l, $"I need your yes for this: {what}. Say yes or no.", $"इसके लिए आपकी हाँ चाहिए: {what}। हाँ या ना बोलिए।", $"Iske liye tumhari haan chahiye: {what}. Haan ya na bolo.");
    public static string ConfirmUnclear(LanguageCode l) => L(l, "For this I need a clear yes. Say it again.", "इसके लिए साफ़ हाँ चाहिए। दोबारा बोलिए।", "Iske liye saaf haan chahiye. Dobara bolo.");
    public static string Cancelled(LanguageCode l) => L(l, "Okay, I did not do it.", "ठीक है, मैंने नहीं किया।", "Theek hai, maine nahi kiya.");
    public static string Resuming(LanguageCode l, string goal) => L(l, $"Now back to what I was doing before: {goal}", $"अब वापस पहले वाला काम: {goal}", $"Ab wapas pehle wala kaam: {goal}");
    public static string NothingPaused(LanguageCode l) => L(l, "There is nothing paused to go back to.", "वापस जाने के लिए कुछ रुका हुआ नहीं है।", "Wapas jaane ke liye kuch ruka hua nahi hai.");
    public static string Stuck(LanguageCode l) => L(l, "I keep doing the same step and nothing changes, so I stopped. Tell me what to do differently.", "मैं वही स्टेप बार-बार कर रही हूँ और कुछ बदल नहीं रहा, इसलिए रुक गई। बताइए अलग क्या करूँ।", "Main wahi step baar-baar kar rahi hoon aur kuch badal nahi raha, isliye ruk gayi. Batao alag kya karun.");
    public static string QuickDone(LanguageCode l) => L(l, "Done.", "हो गया।", "Ho gaya.");
    public static string Stopped(LanguageCode l) => L(l, "Stopped.", "रुक गई।", "Ruk gayi.");
    public static string NoChange(LanguageCode l) => L(l, "I did not see the screen change, so I stopped. Tell me what to try.", "मुझे स्क्रीन में बदलाव नहीं दिखा, इसलिए रुक गई। बताइए क्या करूँ।", "Mujhe screen mein badlav nahi dikha, isliye ruk gayi. Batao kya karun.");
    public static string Takeover(LanguageCode l) => L(l, "You moved the mouse, so I paused. When you leave it alone I go on from there by myself.", "आपने माउस हिलाया, इसलिए रुक गई। जब आप माउस छोड़ देंगे, मैं वहीं से अपने आप आगे बढ़ूँगी।", "Tumne mouse hilaya, isliye ruk gayi. Jab tum mouse chhod doge, main wahin se apne aap aage badhungi.");
    public static string StepFailed(LanguageCode l, string why) => L(l, $"I could not do that: {why}", $"मैं यह नहीं कर पाई: {why}", $"Yeh nahi kar paayi: {why}");
    public static string DocReading(LanguageCode l) => L(l, "I am opening the real file and reading all of it now.", "मैं असली फ़ाइल खोलकर पूरी पढ़ रही हूँ।", "Main asli file khol kar poori padh rahi hoon.");
    public static string DocNext(LanguageCode l, string unit, int from, int to) => L(l,
        $"Shall I go on with {unit}s {from} to {to}? Or ask me anything about what I read.",
        $"क्या मैं {unit} {from} से {to} तक आगे बढ़ूँ? या जो पढ़ा उसके बारे में कुछ भी पूछिए।",
        $"Kya main {unit} {from} se {to} tak aage badhun? Ya jo padha uske baare mein kuch bhi poochho.");
    /// <summary>The short form after the first time, so the same long question is not read out after every part.</summary>
    public static string DocNextShort(LanguageCode l, string unit, int from, int to) => L(l,
        $"Next: {unit}s {from} to {to}. Go on?",
        $"आगे {unit} {from} से {to}। बढ़ूँ?",
        $"Aage {unit} {from} se {to}. Badhun?");
    public static string DocDone(LanguageCode l) => L(l, "That part is finished. Tell me what to read next, or ask me anything about it.", "यह हिस्सा पूरा हो गया। बताइए आगे क्या पढ़ूँ, या इसके बारे में कुछ पूछिए।", "Ye hissa poora ho gaya. Batao aage kya padhun, ya iske baare mein kuch poochho.");
    public static string DocNotConnected(LanguageCode l) => L(l, "Reading a whole document is not connected here.", "यहाँ पूरा दस्तावेज़ पढ़ना जुड़ा नहीं है।", "Yahan poora document padhna juda nahi hai.");
    public static string DocFailed(LanguageCode l, string why) => L(l, $"I could not read the document: {why}", $"मैं दस्तावेज़ नहीं पढ़ पाई: {why}", $"Document nahi padh paayi: {why}");
    public static string TooManySteps(LanguageCode l) => L(l, "That took too many steps, so I stopped. Tell me where to continue.", "इसमें बहुत स्टेप लग गए, इसलिए रुक गई। बताइए कहाँ से आगे बढ़ूँ।", "Isme bahut steps lag gaye, isliye ruk gayi. Batao kahan se aage badhun.");
    public static string ScreenUnreadable(LanguageCode l) => L(l, "I cannot read the screen right now.", "मैं अभी स्क्रीन नहीं पढ़ पा रही।", "Main abhi screen nahi padh paa rahi.");
}
