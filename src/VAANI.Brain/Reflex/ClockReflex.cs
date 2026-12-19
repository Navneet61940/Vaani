// The clock/date answer idea of the prototype reflex lane (core/reflex-lane.mjs header, lines 3-4: "clock / arithmetic 40-900 ms";
// the prototype answers it through its decide/tool path). Here it is a pure function of an injected TimeProvider.
// REFLEX RULES (labelled degraded path, By = "rules"): a CLOSED list of whole-utterance time / date / day questions.
// "what time is the meeting" or "what time is it in Tokyo" are NOT matched and go to the model. No model call, no network.
using System.Globalization;
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public sealed class ClockReflex
{
    private readonly TimeProvider _time;

    public ClockReflex(TimeProvider? time = null) { _time = time ?? TimeProvider.System; }

    private static readonly (ReflexKind Kind, LanguageCode Lang, string Phrase)[] Rules = BuildRules();

    private static (ReflexKind, LanguageCode, string)[] BuildRules()
    {
        var r = new List<(ReflexKind, LanguageCode, string)>();
        void Add(ReflexKind k, LanguageCode l, params string[] ps) { foreach (var p in ps) r.Add((k, l, p)); }
        const LanguageCode En = LanguageCode.English, Hg = LanguageCode.Hinglish, Hi = LanguageCode.Hindi;

        Add(ReflexKind.Time, En, "what time is it", "what time is it now", "what is the time", "what is the time now", "what s the time", "whats the time",
            "current time", "tell me the time", "what time is it right now");
        Add(ReflexKind.Time, Hg, "time kya hai", "time kya hua hai", "abhi time kya hai", "abhi kya time hai", "abhi kya time hua hai", "kya time hua hai",
            "kitne baje hain", "kitne baje hai", "abhi kitne baje hain", "kya samay hua hai", "time batao", "samay batao", "abhi time batao");
        Add(ReflexKind.Time, Hi, "क्या समय हुआ है", "समय क्या हुआ है", "अभी समय क्या है", "समय क्या है", "अभी कितने बजे हैं", "कितने बजे हैं",
            "अभी क्या समय हुआ है", "समय बताओ", "समय बताइए");

        Add(ReflexKind.Date, En, "what is the date", "what is the date today", "what s the date", "what is today s date", "what date is it", "today s date");
        Add(ReflexKind.Date, Hg, "aaj kya date hai", "aaj ki date kya hai", "aaj ki tareekh kya hai", "aaj kaun si date hai", "aaj date kya hai",
            "date kya hai", "aaj kya tareekh hai");
        Add(ReflexKind.Date, Hi, "आज की तारीख क्या है", "आज क्या तारीख है", "आज कौन सी तारीख है", "तारीख क्या है", "आज की तारीख बताइए");

        Add(ReflexKind.Day, En, "what day is it", "what day is it today", "what day is today", "which day is it today");
        Add(ReflexKind.Day, Hg, "aaj kaun sa din hai", "aaj kya din hai", "aaj kaun sa din hua", "aaj konsa din hai");
        Add(ReflexKind.Day, Hi, "आज कौन सा दिन है", "आज कौनसा दिन है", "आज क्या दिन है");
        return r.ToArray();
    }

    private static readonly string[] DaysHi = { "रविवार", "सोमवार", "मंगलवार", "बुधवार", "गुरुवार", "शुक्रवार", "शनिवार" };
    private static readonly string[] DaysHg = { "Ravivaar", "Somvaar", "Mangalvaar", "Budhvaar", "Guruvaar", "Shukravaar", "Shanivaar" };
    private static readonly string[] MonthsHi = { "जनवरी", "फ़रवरी", "मार्च", "अप्रैल", "मई", "जून", "जुलाई", "अगस्त", "सितंबर", "अक्टूबर", "नवंबर", "दिसंबर" };
    private static readonly string[] MonthsHg = { "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December" };

    /// <summary>A concrete <paramref name="languageHint"/> (the person's language setting) is the reply language; Auto = the language of the phrase.</summary>
    public ReflexResult TryAnswer(string? text, LanguageCode languageHint = LanguageCode.Auto)
    {
        var t = ReflexText.Normalize(text);
        if (t is null) return ReflexResult.NoMatch;
        foreach (var (kind, phraseLang, phrase) in Rules)
        {
            if (phrase != t) continue;
            var lang = languageHint is LanguageCode.English or LanguageCode.Hindi or LanguageCode.Hinglish ? languageHint : phraseLang;
            return Answer(kind, lang, _time.GetLocalNow());
        }
        return ReflexResult.NoMatch;
    }

    /// <summary>The answer for a time / date / day question (screen text with digits; the time also carries its spoken form, see SpokenTime).</summary>
    public static ReflexResult Answer(ReflexKind kind, LanguageCode lang, DateTimeOffset now) =>
        new(true, Compose(kind, lang, now), lang, kind)
        {
            Spoken = kind == ReflexKind.Time ? SpokenTime.Say(lang, now.Hour, now.Minute) : null,
            Handler = kind switch { ReflexKind.Time => "clock_time", ReflexKind.Date => "clock_date", _ => "clock_day" },
        };

    private static string Compose(ReflexKind kind, LanguageCode lang, DateTimeOffset now)
    {
        var dow = (int)now.DayOfWeek;
        var h12 = now.Hour % 12 == 0 ? 12 : now.Hour % 12;
        var clock = $"{h12}:{now.Minute:00}";
        var hour = now.Hour;
        switch (lang)
        {
            case LanguageCode.Hindi:
                {
                    var part = hour is >= 5 and < 12 ? "सुबह" : hour is >= 12 and < 17 ? "दोपहर" : hour is >= 17 and < 21 ? "शाम" : "रात";
                    return kind switch
                    {
                        ReflexKind.Time => $"अभी {part} के {clock} बजे हैं।",
                        ReflexKind.Date => $"आज {now.Day} {MonthsHi[now.Month - 1]} {now.Year} है, {DaysHi[dow]}।",
                        _ => $"आज {DaysHi[dow]} है।",
                    };
                }
            case LanguageCode.Hinglish:
                {
                    var part = hour is >= 5 and < 12 ? "subah" : hour is >= 12 and < 17 ? "dopahar" : hour is >= 17 and < 21 ? "shaam" : "raat";
                    return kind switch
                    {
                        ReflexKind.Time => $"Abhi {part} ke {clock} baje hain.",
                        ReflexKind.Date => $"Aaj {now.Day} {MonthsHg[now.Month - 1]} {now.Year} hai, {DaysHg[dow]}.",
                        _ => $"Aaj {DaysHg[dow]} hai.",
                    };
                }
            default:
                {
                    var ci = CultureInfo.InvariantCulture;
                    return kind switch
                    {
                        ReflexKind.Time => $"It is {clock} {(hour < 12 ? "AM" : "PM")}.",
                        ReflexKind.Date => $"Today is {now.ToString("dddd, d MMMM yyyy", ci)}.",
                        _ => $"Today is {now.ToString("dddd", ci)}.",
                    };
                }
        }
    }
}
