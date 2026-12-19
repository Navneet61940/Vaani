// Owner 2026-12-16 (Skydive S1): what the task session says, English / Hindi / Hinglish, female first person.
using System.Globalization;
using VAANI.Core.Models;

namespace VAANI.Wiring.TaskSessions;

public static class TaskSessionText
{
    private static string L(LanguageCode l, string en, string hi, string hg) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hg };
    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public static string Started(LanguageCode l, int minutes, int maxActs) => L(l,
        $"Done. For the next {N(minutes)} minute(s), up to {N(maxActs)} steps, I will arrange, list, undo and scroll your windows without asking each time. Anything else I will still ask first. Say \"stop the session\" any time.",
        $"ठीक है। अगले {N(minutes)} मिनट तक, {N(maxActs)} कदम तक, मैं विंडो सजाना, दिखाना, पलटना और स्क्रॉल करना बिना हर बार पूछे करूँगी। बाकी हर काम के लिए पहले पूछूँगी। कभी भी \"सेशन बंद करो\" कह दीजिए।",
        $"Theek hai. Agle {N(minutes)} minute tak, {N(maxActs)} step tak, main windows arrange, list, undo aur scroll bina har baar poochhe karungi. Baaki har kaam ke liye pehle poochhungi. Kabhi bhi \"session band karo\" bol dijiye.");

    public static string Stopped(LanguageCode l, int acts) => L(l, $"The session is over ({N(acts)} step(s) done). I ask before every act again.",
        $"सेशन ख़त्म ({N(acts)} कदम हुए)। अब फिर हर काम से पहले पूछूँगी।", $"Session khatam ({N(acts)} step hue). Ab phir har kaam se pehle poochhungi.");

    public static string NoneRunning(LanguageCode l) => L(l, "No session is running; I already ask before every act.", "कोई सेशन नहीं चल रहा; मैं पहले से हर काम से पहले पूछती हूँ।",
        "Koi session nahi chal raha; main pehle se har kaam se pehle poochhti hoon.");

    public static string NeedsYes(LanguageCode l) => L(l, "I need your yes for that first.", "इसके लिए पहले आपकी हाँ चाहिए।", "Iske liye pehle aapki haan chahiye.");

    public static string Ended(LanguageCode l, string reason) => reason switch
    {
        "expired" => L(l, "The session time is up. I ask before every act again.", "सेशन का समय पूरा हुआ। अब फिर हर काम से पहले पूछूँगी।", "Session ka time pura hua. Ab phir har kaam se pehle poochhungi."),
        "used_up" => L(l, "The session used all its steps. I ask before every act again.", "सेशन के सारे कदम पूरे हुए। अब फिर हर काम से पहले पूछूँगी।", "Session ke saare step pure hue. Ab phir har kaam se pehle poochhungi."),
        "kill_switch" => L(l, "The session ended because everything was stopped.", "सब रोक दिया गया, इसलिए सेशन ख़त्म।", "Sab rok diya gaya, isliye session khatam."),
        _ => L(l, "The session is over.", "सेशन ख़त्म।", "Session khatam."),
    };
}
