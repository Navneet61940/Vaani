// The short lines Vaani says back after a voice control decision, in the person's language (English, Hinglish in Roman, Hindi in Devanagari;
// female first person: "rahi hoon", "doon", "paayi").
// Ported from the earlier prototype core/voice-understand.mjs lines 160-165 (CONTROL_REPLY / controlReply): stop_all with a count and the zero case,
// cancel_one with the title clipped to 50 chars, stop_speech = "" (she just goes quiet).
// Changes vs the prototype (A4b, 2026-12-12): Hinglish / Hindi singular "1 kaam rok diya" / "1 काम रोक दिया" (the prototype said "rok diye" for 1);
// a blank task title is spoken as "that task" instead of empty quotes; new Unclear and Confirm lines (the prototype kept those elsewhere).
using System.Text;

namespace VAANI.Brain.Ears;

public static class EarsReplies
{
    public const int TitleClip = 50;

    /// <summary>"hindi" -> Hindi, "hinglish" -> Hinglish, anything else English (case and spaces ignored).</summary>
    public static EarsLanguage ParseLanguage(string? lang) => (lang ?? string.Empty).Trim().ToLowerInvariant() switch
    {
        "hindi" => EarsLanguage.Hindi,
        "hinglish" => EarsLanguage.Hinglish,
        _ => EarsLanguage.English,
    };

    public static string StopAll(EarsLanguage lang, int stoppedCount)
    {
        var n = Math.Max(0, stoppedCount);
        return lang switch
        {
            EarsLanguage.Hindi => n == 0 ? "अभी कोई काम नहीं चल रहा। मैं सुन रही हूँ।" : $"हो गया। {n} काम रोक {(n == 1 ? "दिया" : "दिए")}।",
            EarsLanguage.Hinglish => n == 0 ? "Abhi koi kaam nahi chal raha. Main sun rahi hoon." : $"Ho gaya. {n} kaam rok {(n == 1 ? "diya" : "diye")}.",
            _ => n == 0 ? "Nothing was running. I am listening." : $"Done. I stopped {n} {(n == 1 ? "task" : "tasks")}.",
        };
    }

    public static string CancelOne(EarsLanguage lang, string taskTitle)
    {
        var t = Clip(taskTitle, TitleClip);
        return lang switch
        {
            EarsLanguage.Hindi => t.Length == 0 ? "ठीक है, वह काम रोक दिया।" : $"ठीक है, \"{t}\" रोक दिया।",
            EarsLanguage.Hinglish => t.Length == 0 ? "Theek hai, woh kaam rok diya." : $"Theek hai, \"{t}\" rok diya.",
            _ => t.Length == 0 ? "Okay, I stopped that task." : $"Okay, I stopped \"{t}\".",
        };
    }

    /// <summary>Empty in every language: she simply goes quiet (prototype behaviour).</summary>
    public static string StopSpeech(EarsLanguage lang) => string.Empty;

    public static string Unclear(EarsLanguage lang) => lang switch
    {
        EarsLanguage.Hindi => "माफ़ कीजिए, मैं ठीक से समझ नहीं पाई। एक बार फिर से बोलिए।",
        EarsLanguage.Hinglish => "Sorry, main theek se samajh nahi paayi. Ek baar phir se boliye.",
        _ => "Sorry, I did not catch that. Please say it again.",
    };

    /// <summary>A short yes/no question asked before a low-confidence act is carried out.</summary>
    public static string Confirm(EarsLanguage lang, EarsAct act, string? taskTitle)
    {
        var t = Clip(taskTitle, TitleClip);
        return (act, lang) switch
        {
            (EarsAct.StopAll, EarsLanguage.Hindi) => "क्या मैं सारे काम रोक दूँ?",
            (EarsAct.StopAll, EarsLanguage.Hinglish) => "Saare kaam rok doon?",
            (EarsAct.StopAll, _) => "Should I stop all tasks?",
            (EarsAct.CancelOne, EarsLanguage.Hindi) => t.Length == 0 ? "क्या मैं वह काम रोक दूँ?" : $"क्या मैं \"{t}\" रोक दूँ?",
            (EarsAct.CancelOne, EarsLanguage.Hinglish) => t.Length == 0 ? "Woh kaam rok doon?" : $"\"{t}\" rok doon?",
            (EarsAct.CancelOne, _) => t.Length == 0 ? "Should I stop that task?" : $"Should I stop \"{t}\"?",
            (EarsAct.StopSpeech, EarsLanguage.Hindi) => "क्या मैं बोलना बंद कर दूँ?",
            (EarsAct.StopSpeech, EarsLanguage.Hinglish) => "Main bolna band kar doon?",
            (EarsAct.StopSpeech, _) => "Should I stop talking?",
            (EarsAct.ScreenExplain, EarsLanguage.Hindi) => "क्या मैं स्क्रीन पर जो है, वह समझा दूँ?",
            (EarsAct.ScreenExplain, EarsLanguage.Hinglish) => "Screen par jo hai, woh samjha doon?",
            (EarsAct.ScreenExplain, _) => "Should I explain what is on your screen?",
            (EarsAct.OverlayClear, EarsLanguage.Hindi) => "क्या मैं स्क्रीन से अपने नोट्स हटा दूँ?",
            (EarsAct.OverlayClear, EarsLanguage.Hinglish) => "Screen se apne notes hata doon?",
            (EarsAct.OverlayClear, _) => "Should I clear my notes from the screen?",
            (_, EarsLanguage.Hindi) => "क्या आप मुझसे कह रहे हैं? मैं आगे बढ़ूँ?",
            (_, EarsLanguage.Hinglish) => "Aap mujhse keh rahe hain? Main aage badhoon?",
            _ => "Were you talking to me? Should I go ahead?",
        };
    }

    // prototype clip: whitespace collapsed, trimmed, cut to n chars (never in the middle of a surrogate pair)
    internal static string Clip(string? s, int n)
    {
        if (string.IsNullOrWhiteSpace(s)) return string.Empty;
        var collapsed = string.Join(' ', s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (collapsed.Length <= n) return collapsed;
        var cut = n;
        if (char.IsHighSurrogate(collapsed[cut - 1])) cut--;
        return collapsed[..cut];
    }
}
