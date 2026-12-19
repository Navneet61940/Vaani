using System;
using System.Collections.Generic;
using System.Linq;
using VAANI.Shell.Theme;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// Plain-word strings of the runtime adapters and the E-STOP / kill switch ribbon in English, Hindi and Hinglish (Wave 7: engine / status reasons are
/// localised, EXD-01..03 / EXC-02). Nothing here is engine output; <see cref="Describe"/> (exception type + first line) is diagnostics and stays as it is.
/// </summary>
public static class RuntimeText
{
    private static string T(string en, string hi, string hing) => T(UiText.Language, en, hi, hing);
    public static string T(UiLanguage l, string en, string hi, string hing) => l switch { UiLanguage.Hindi => hi, UiLanguage.Hinglish => hing, _ => en };

    public static string Starting => T("Vaani is starting... the brain, work and voice connect in a moment.", "Vaani शुरू हो रही है... दिमाग़, काम और आवाज़ अभी जुड़ेंगे।", "Vaani shuru ho rahi hai... dimaag, kaam aur awaaz abhi judenge.");
    public static string StartFailed(string what) => T("Vaani could not start: " + what, "Vaani शुरू नहीं हो सकी: " + what, "Vaani shuru nahi ho saki: " + what);

    public static string KillSwitchOn => T("Kill switch: ON - actions blocked", "किल स्विच: चालू - सब कार्य रुके हैं", "Kill switch: ON - sab action ruke hain");
    public static string KillSwitchOff => T("Kill switch: off", "किल स्विच: बंद", "Kill switch: off");
    public static string KillSwitchTipOn => T("The kill switch blocks every action until you release it. Click once to release it.",
        "किल स्विच आपके छोड़ने तक हर कार्य रोके रखता है। छोड़ने के लिए एक बार क्लिक करें।",
        "Kill switch aapke chhodne tak har action roke rakhta hai. Chhodne ke liye ek baar click karein.");
    public static string KillSwitchTipOff => T("Click once to block every action until you release the kill switch.",
        "किल स्विच छोड़ने तक हर कार्य रोकने के लिए एक बार क्लिक करें।",
        "Kill switch chhodne tak har action rokne ke liye ek baar click karein.");
    public static string KillSwitchMissing => T("The kill switch is not connected yet.", "किल स्विच अभी जुड़ा नहीं है।", "Kill switch abhi juda nahi hai.");

    public static string BrainNone => T("brain: none has answered yet", "दिमाग़: अभी किसी ने जवाब नहीं दिया", "dimaag: abhi kisi ne jawab nahi diya");
    public static string BrainRules => T("brain: simple rules (degraded)", "दिमाग़: सरल नियम (कमज़ोर हालत)", "dimaag: simple niyam (kamzor haalat)");
    public static string BrainReflex => T("brain: quick reflex", "दिमाग़: तुरंत प्रतिक्रिया", "dimaag: turant pratikriya");
    public static string BrainBig(string name) => T("brain: big (" + name + ")", "दिमाग़: बड़ा (" + name + ")", "dimaag: bada (" + name + ")");

    public static string Budget(decimal used, decimal? cap) =>
        cap is { } c ? T($"budget: {used:0.00} of {c:0.00} this month", $"बजट: इस महीने {c:0.00} में से {used:0.00}", $"budget: is mahine {c:0.00} mein se {used:0.00}")
                     : T($"budget: {used:0.00} spent (no monthly cap set)", $"बजट: {used:0.00} ख़र्च (कोई मासिक सीमा नहीं)", $"budget: {used:0.00} kharch (koi monthly cap set nahi)");

    public static string ProviderDisplay(string brain) => brain switch
    {
        "selfbrain" => "Vaani (on this PC)",
        "openrouter" => "OpenRouter",
        "openai" => "OpenAI",
        "claude" => "Claude",
        "gemini" => "Gemini",
        _ => brain,
    };

    /// <summary>A voice-engine notice ("piper:&lt;failure&gt;:windows" = the Windows voice spoke instead, "piper:&lt;failure&gt;:silent" = nothing could speak it) in plain words.</summary>
    public static string VoiceEngineLabel(string code)
    {
        var p = (code ?? "").Split(':');
        string Why(string f) => f switch
        {
            "notinstalled" => T("the Piper voice is not installed (run setup/Setup-Vaani.ps1 -WithPiperVoice)", "Piper आवाज़ इंस्टॉल नहीं है (setup/Setup-Vaani.ps1 -WithPiperVoice चलाएँ)", "Piper awaaz install nahi hai (setup/Setup-Vaani.ps1 -WithPiperVoice chalayein)"),
            "startfailed" => T("the Piper voice could not be started", "Piper आवाज़ शुरू नहीं हो सकी", "Piper awaaz shuru nahi ho saki"),
            "exitcode" => T("the Piper voice stopped with an error", "Piper आवाज़ त्रुटि के साथ रुक गई", "Piper awaaz error ke saath ruk gayi"),
            "noaudio" => T("the Piper voice gave no usable audio", "Piper आवाज़ से इस्तेमाल लायक आवाज़ नहीं मिली", "Piper awaaz se istemaal layak awaaz nahi mili"),
            "emptytext" => T("there was nothing for the Piper voice to read", "Piper आवाज़ के लिए पढ़ने को कुछ नहीं था", "Piper awaaz ke liye padhne ko kuchh nahi tha"),
            _ => T("the Piper voice did not work", "Piper आवाज़ नहीं चली", "Piper awaaz nahi chali"),
        };
        if (p.Length >= 3 && p[0] == "piper" && p[2] == "windows")
            return Why(p[1]) + T(": the Windows voice spoke instead", ": Windows की आवाज़ ने बोला", ": Windows ki awaaz ne bola");
        if (p.Length >= 3 && p[0] == "piper" && p[2] == "silent")
            return Why(p[1]) + T(" and the Windows voice could not speak either: the reply is on the screen", " और Windows की आवाज़ भी नहीं बोल सकी: जवाब स्क्रीन पर है", " aur Windows ki awaaz bhi nahi bol saki: jawab screen par hai");
        return T("voice: ", "आवाज़: ", "awaaz: ") + code;
    }

    /// <summary>A runtime degraded flag in plain words. Unknown flags are shown as they are (never hidden).</summary>
    public static string DegradedLabel(string flag)
    {
        if (flag == "typed_only") return T("typing only (no microphone or speaking voice)", "सिर्फ़ टाइपिंग (माइक्रोफ़ोन या बोलने वाली आवाज़ नहीं)", "sirf typing (microphone ya bolne wali awaaz nahi)");
        if (flag == "trigger_log_failed") return T("the reason for the last action could not be recorded, so actions are paused", "पिछले कार्य की वजह दर्ज नहीं हो सकी, इसलिए कार्य रुके हैं", "pichhle action ki wajah record nahi ho saki, isliye actions ruke hain");
        if (flag == "brain_waiting") return T("Waiting for the cloud brain...", "क्लाउड दिमाग़ का इंतज़ार...", "Cloud dimaag ka intezaar...");
        if (flag == "no_cloud_brain") return T("No cloud brain set up: add a key in Brains", "कोई क्लाउड दिमाग़ सेट नहीं: Brains में कुंजी जोड़ें", "Cloud dimaag set nahi: Brains mein key daalein");
        if (flag.StartsWith("voice_engine:", StringComparison.Ordinal)) return VoiceEngineLabel(flag["voice_engine:".Length..]);
        if (flag == "act_failed") return T("the last action could not run", "पिछला कार्य चल नहीं सका", "pichhla action chal nahi saka");
        if (flag == "stop_voice_failed") return T("the last stop could not silence the voice", "पिछला रोकना आवाज़ को चुप नहीं करा सका", "pichhla rokna awaaz ko chup nahi kara saka");
        if (flag.StartsWith("stop_all_failed", StringComparison.Ordinal)) return T("the last stop order did not finish all its steps", "पिछला रोकने का आदेश अपने सारे चरण पूरे नहीं कर सका", "pichhla rokne ka order apne saare step poore nahi kar saka");
        if (flag.StartsWith("degraded:", StringComparison.Ordinal)) return T("degraded: ", "कमज़ोर हालत: ", "kamzor haalat: ") + flag["degraded:".Length..].Replace('_', ' ');
        if (flag.StartsWith("model_failed:", StringComparison.Ordinal)) return T("the model failed: ", "मॉडल विफल रहा: ", "model fail ho gaya: ") + flag["model_failed:".Length..].Replace('_', ' ');
        return flag.Replace('_', ' ');
    }

    public static string PlannerError(string? code) => code switch
    {
        "no_model" => T("I could not answer: no model is reachable right now.", "मैं जवाब नहीं दे सकी: अभी कोई मॉडल पहुँच में नहीं है।", "Main jawab nahi de saki: abhi koi model pahunch mein nahi hai."),
        "timeout" => T("The model took too long to answer.", "मॉडल को जवाब देने में बहुत समय लगा।", "Model ko jawab dene mein bahut time laga."),
        "invalid" => T("The model's answer could not be used.", "मॉडल का जवाब इस्तेमाल नहीं हो सका।", "Model ka jawab use nahi ho saka."),
        "cancelled" => T("Stopped before an answer.", "जवाब से पहले रोक दिया गया।", "Jawab se pehle rok diya gaya."),
        "model_failed" => T("The model call failed.", "मॉडल का कॉल विफल रहा।", "Model ka call fail ho gaya."),
        "trigger_log_failed" => T("I did not act: the reason for the action could not be recorded.", "मैंने कार्य नहीं किया: कार्य की वजह दर्ज नहीं हो सकी।", "Maine action nahi kiya: action ki wajah record nahi ho saki."),
        "engine_fault" => T("Something went wrong inside the conversation engine.", "बातचीत के इंजन में कुछ गड़बड़ हो गई।", "Baat-cheet ke engine mein kuch gadbad ho gayi."),
        "empty_turn" => "",
        null or "" => "",
        _ => T("Something went wrong (" + code + ").", "कुछ गड़बड़ हो गई (" + code + ")।", "Kuch gadbad ho gayi (" + code + ")."),
    };

    public static string Describe(Exception ex)
    {
        var msg = ex.Message ?? "";
        var nl = msg.IndexOfAny(new[] { '\r', '\n' });
        if (nl >= 0) msg = msg[..nl];
        if (msg.Length > 240) msg = msg[..240] + "...";
        return ex.GetType().Name + (msg.Length > 0 ? ": " + msg : "");
    }
}
