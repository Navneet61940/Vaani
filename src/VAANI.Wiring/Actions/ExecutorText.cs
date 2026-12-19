// Plain sentences the executor says, in the user's language (English, Hindi Devanagari, Hinglish Roman). Static text only;
// nothing here reads or interprets user words.
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

internal static class ExecutorText
{
    private static string Pick(LanguageCode l, string en, string hi, string hing) => l switch
    {
        LanguageCode.Hindi => hi,
        LanguageCode.Hinglish => hing,
        _ => en,
    };

    public static string Done(LanguageCode l) => Pick(l, "Done.", "हो गया।", "Ho gaya.");
    public static string StoppedAll(LanguageCode l) => Pick(l, "Stopped everything.", "सब कुछ रोक दिया।", "Sab kuch rok diya.");
    public static string StoppedSpeech(LanguageCode l) => Pick(l, "Stopped talking.", "बोलना रोक दिया।", "Bolna rok diya.");
    public static string CancelledOne(LanguageCode l, string title) => Pick(l, $"Cancelled: {title}.", $"रद्द किया: {title}।", $"Cancel kar diya: {title}.");
    public static string CancelNotFound(LanguageCode l) => Pick(l,
        "I cannot cancel that - I do not see such a running task.", "मैं इसे रद्द नहीं कर सकती - ऐसा कोई चालू काम नहीं दिखता।", "Main ise cancel nahi kar sakti - aisa koi chalu kaam nahi dikh raha.");
    public static string ServerStopFailed(LanguageCode l) => Pick(l,
        "Everything here is stopped, but I could not reach the server to stop it there.",
        "यहाँ सब रुक गया है, पर सर्वर तक नहीं पहुँच सकी, इसलिए वहाँ नहीं रुका।",
        "Yahan sab ruk gaya hai, par server tak nahi pahunch saki, isliye wahan nahi ruka.");
    public static string Unavailable(LanguageCode l, string action) => Pick(l,
        $"I cannot do {action} - not available.", $"मैं {action} नहीं कर सकती - यह उपलब्ध नहीं है।", $"Main {action} nahi kar sakti - yeh available nahi hai.");
    public static string NotAllowed(LanguageCode l, string reason) => Pick(l,
        $"I am not allowed to do that: {reason}", $"मुझे यह करने की अनुमति नहीं है: {reason}", $"Mujhe yeh karne ki permission nahi hai: {reason}");
    public static string KillSwitch(LanguageCode l) => Pick(l,
        "The kill switch is on, so I can only stop things right now - I will not start anything.",
        "किल स्विच चालू है, इसलिए अभी मैं सिर्फ़ चीज़ें रोक सकती हूँ - कुछ शुरू नहीं करूँगी।",
        "Kill switch on hai, isliye abhi main sirf cheezein rok sakti hoon - kuch shuru nahi karungi.");
    public static string NeedsPin(LanguageCode l) => Pick(l,
        "This action also needs your security PIN, which I cannot ask for by voice, so I did not do it.",
        "इस काम के लिए आपका सुरक्षा पिन भी चाहिए, जो मैं बोलकर नहीं माँग सकती, इसलिए यह नहीं किया।",
        "Is kaam ke liye aapka security PIN bhi chahiye, jo main bolkar nahi maang sakti, isliye yeh nahi kiya.");
    public static string Confirm(LanguageCode l, string summary) => Pick(l,
        $"Do you want me to do this: {summary}? Please say yes or no.",
        $"क्या आप चाहते हैं कि मैं यह करूँ: {summary}? कृपया हाँ या ना बताइए।",
        $"Kya aap chahte hain ki main yeh karun: {summary}? Please haan ya na bataiye.");
    public static string AskAgain(LanguageCode l, string summary) => Pick(l,
        $"I was not sure I understood. Should I do this: {summary}? Yes or no?",
        $"मुझे पक्का समझ नहीं आया। क्या मैं यह करूँ: {summary}? हाँ या ना?",
        $"Mujhe pakka samajh nahi aaya. Kya main yeh karun: {summary}? Haan ya na?");
    // ---- Wave 7: voice confidence (EXC-07 / EXB-20), trigger (EXB-18), audit (EXC-09) ----
    public static string NotSureHeard(LanguageCode l) => Pick(l,
        "I am not sure I heard that right, please say it again.",
        "मुझे पक्का नहीं है कि मैंने ठीक सुना, कृपया फिर से कहिए।",
        "Mujhe pakka nahi hai ki maine theek suna, please phir se boliye.");
    public static string ConfirmTyped(LanguageCode l, string summary) => Pick(l,
        $"Do you want me to do this: {summary}? This is an important action and I did not hear you clearly enough, so please type yes or no.",
        $"क्या आप चाहते हैं कि मैं यह करूँ: {summary}? यह ज़रूरी काम है और मैंने साफ़ नहीं सुना, इसलिए कृपया हाँ या ना लिखकर बताइए।",
        $"Kya aap chahte hain ki main yeh karun: {summary}? Yeh zaroori kaam hai aur maine saaf nahi suna, isliye please haan ya na type karke bataiye.");
    public static string TypeYes(LanguageCode l) => Pick(l,
        "For this one I need your yes typed, not spoken. Please type yes or no.",
        "इसके लिए मुझे आपकी हाँ लिखकर चाहिए, बोलकर नहीं। कृपया हाँ या ना लिखिए।",
        "Iske liye mujhe aapki haan type karke chahiye, bolkar nahi. Please haan ya na type kijiye.");
    public static string NoTrigger(LanguageCode l) => Pick(l,
        "I will not do that: nothing you said asked for it.",
        "मैं यह नहीं करूँगी: आपकी किसी बात में इसके लिए नहीं कहा गया।",
        "Main yeh nahi karungi: aapki kisi baat mein iske liye nahi kaha gaya.");
    public static string AuditFailed(LanguageCode l) => Pick(l,
        "I did not do that because I could not write it to the safety log.",
        "मैंने यह नहीं किया क्योंकि मैं इसे सुरक्षा लॉग में नहीं लिख सकी।",
        "Maine yeh nahi kiya kyunki main ise safety log mein nahi likh saki.");

    public static string Denied(LanguageCode l) => Pick(l, "Okay, I will not do it.", "ठीक है, मैं यह नहीं करूँगी।", "Theek hai, main yeh nahi karungi.");
    // 2026-12-15 (owner report): a dropped question always says what she can do NEXT, never only "I did nothing"
    public static string Expired(LanguageCode l) => Pick(l,
        "I dropped the earlier question because I did not get a clear answer, and did nothing. If you still want it, ask me again and I will ask once more; or tell me what to do instead.",
        "मुझे साफ़ जवाब नहीं मिला, इसलिए पिछला सवाल छोड़ दिया और कुछ नहीं किया। अगर वह काम अब भी चाहिए तो फिर से कहिए, मैं एक बार फिर पूछूँगी; या बताइए कि इसकी जगह क्या करूँ।",
        "Mujhe saaf jawab nahi mila, isliye pichla sawaal chhod diya aur kuch nahi kiya. Agar woh kaam ab bhi chahiye to phir se boliye, main ek baar phir poochungi; ya bataiye iski jagah kya karun.");
    /// <summary>2026-12-15: the failure ladder would offer the SAME thing the person just refused: she does not ask again and says what she can do.</summary>
    public static string NotOfferedAgain(LanguageCode l) => Pick(l,
        "You said no to that a moment ago, so I am not asking again. Tell me what you would like instead, or ask what I can do.",
        "आपने अभी इसके लिए मना किया था, इसलिए मैं दोबारा नहीं पूछ रही। बताइए इसकी जगह क्या करूँ, या पूछिए कि मैं क्या-क्या कर सकती हूँ।",
        "Aapne abhi iske liye mana kiya tha, isliye main dobara nahi pooch rahi. Bataiye iski jagah kya karun, ya poochiye ki main kya-kya kar sakti hoon.");
    /// <summary>2026-12-14 (FW class 4): a held question the person moved past (two unrelated turns, or the 2-minute limit). Said as its OWN short line,
    /// never in front of the answer to the unrelated turn, and never "I did not get a clear answer" (they gave no answer at all).</summary>
    public static string DroppedUnanswered(LanguageCode l) => Pick(l,
        "You did not answer my earlier question, so I did not do that step. If you still want it, just ask me again.",
        "पिछले सवाल का जवाब नहीं आया, इसलिए मैंने वह काम नहीं किया। अगर अब भी चाहिए तो बस फिर से कहिए।",
        "Pichhle sawaal ka jawab nahi aaya, isliye maine woh kaam nahi kiya. Agar ab bhi chahiye to bas phir se boliye.");
    public static string Replaced(LanguageCode l) => Pick(l,
        "The earlier question was dropped for the new one; nothing was done for it. Ask again any time if you still want it.",
        "नए सवाल के लिए पिछला सवाल छोड़ दिया गया; उसके लिए कुछ नहीं किया गया। अगर वह अब भी चाहिए तो कभी भी फिर से कहिए।",
        "Naye sawaal ke liye pichla sawaal chhod diya gaya; uske liye kuch nahi kiya gaya. Agar woh ab bhi chahiye to kabhi bhi phir se boliye.");
    public static string ActFailed(LanguageCode l, string detail) => Pick(l,
        $"I could not do that: {detail}", $"मैं यह नहीं कर सकी: {detail}", $"Main yeh nahi kar saki: {detail}");
    public static string Remembered(LanguageCode l) => Pick(l, "Saved to memory.", "याद रख लिया।", "Yaad rakh liya.");
    public static string MemoryFailed(LanguageCode l, string detail) => Pick(l,
        $"I could not save that to memory: {detail}", $"मैं इसे याद नहीं रख सकी: {detail}", $"Main ise yaad nahi rakh saki: {detail}");
    public static string WorkStarted(LanguageCode l, string title) => Pick(l,
        $"Started working on: {title}. I will show the result here when it is ready.",
        $"काम शुरू किया: {title}। पूरा होते ही नतीजा यहीं दिखाऊँगी।",
        $"Kaam shuru kiya: {title}. Poora hote hi result yahin dikhaungi.");
    public static string WorkQueuedFailed(LanguageCode l, string detail) => Pick(l,
        $"I could not start that work: {detail}", $"मैं यह काम शुरू नहीं कर सकी: {detail}", $"Main yeh kaam shuru nahi kar saki: {detail}");

    public static string Progress(LanguageCode l, bool research, int done, int total)
    {
        if (research)
        {
            return total > 0
                ? Pick(l, $"I am reading the sources, {done} of {total} done.", $"मैं स्रोत पढ़ रही हूँ, {total} में से {done} हो गए।", $"Main sources padh rahi hoon, {total} mein se {done} ho gaye.")
                : Pick(l, "I am reading the sources.", "मैं स्रोत पढ़ रही हूँ।", "Main sources padh rahi hoon.");
        }
        return total > 0
            ? Pick(l, $"I am working on it, step {done} of {total}.", $"मैं इस पर काम कर रही हूँ, {total} में से {done} चरण पूरे।", $"Main is par kaam kar rahi hoon, {total} mein se {done} step ho gaye.")
            : Pick(l, "I am working on it.", "मैं इस पर काम कर रही हूँ।", "Main is par kaam kar rahi hoon.");
    }

    public static string Queued(LanguageCode l) => Pick(l, "Waiting to start.", "शुरू होने का इंतज़ार है।", "Shuru hone ka intezaar hai.");
    public static string WorkDone(LanguageCode l) => Pick(l, "Finished.", "पूरा हो गया।", "Poora ho gaya.");
    public static string WorkFailed(LanguageCode l, string detail) => Pick(l, $"It failed: {detail}", $"यह नहीं हो सका: {detail}", $"Yeh nahi ho saka: {detail}");
    /// <summary>EXD-05: stored with a work record whose run ended (Vaani closed) before the work did. Nothing is resumed.</summary>
    public static string Interrupted(LanguageCode l) => Pick(l,
        "Interrupted: Vaani was closed before this finished, and it was not resumed.",
        "बीच में रुका: यह पूरा होने से पहले वाणी बंद हो गई, और इसे फिर से शुरू नहीं किया गया।",
        "Beech mein ruka: yeh poora hone se pehle Vaani band ho gayi, aur ise dobara shuru nahi kiya gaya.");

    public static string Interrupted(string languageName) =>
        Interrupted(Enum.TryParse<LanguageCode>(languageName, ignoreCase: true, out var l) ? l : LanguageCode.English);

    public static string WorkCancelled(LanguageCode l) => Pick(l, "Cancelled.", "रद्द कर दिया।", "Cancel kar diya.");
}
