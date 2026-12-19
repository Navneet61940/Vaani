// How Vaani SAYS the time (the screen keeps the digits "2:05"; the voice gets words, because a speech engine reads "2:05" badly).
// One consistent form per language (12-hour clock, part of the day first):
//   Hinglish: "Abhi dopahar ke do baj kar paanch minute hue hain."  quarter/half/three-quarter use the natural words sava / saadhe / dedh /
//             dhaai / paune ("sava do baje", "dhaai baje", "paune teen baje"); on the hour "do baje hain" (one o'clock: "ek baja hai").
//   Hindi:    the same in Devanagari: "अभी दोपहर के दो बजकर पाँच मिनट हुए हैं।", "सवा दो", "ढाई", "पौने तीन", "एक बजा है".
//   English:  "It's five past two in the afternoon." / "quarter past" / "half past" / "quarter to three" / "twenty to three" /
//             "seven minutes past two" (a minute count that is not a multiple of five says "minutes") / "two o'clock" / "twelve noon" / "midnight".
// Parts of the day (same in all three): 05-11 morning (subah), 12-16 afternoon (dopahar), 17-20 evening (shaam), 21-04 night (raat).
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public static class SpokenTime
{
    public static string Say(LanguageCode lang, int hour24, int minute) => lang switch
    {
        LanguageCode.Hindi => Hindi(hour24, minute),
        LanguageCode.English => English(hour24, minute),
        _ => Hinglish(hour24, minute),
    };

    private static int H12(int h) => h % 12 == 0 ? 12 : h % 12;
    private static int Next12(int h) => H12(h + 1);

    public static string PartHinglish(int h) => h is >= 5 and < 12 ? "subah" : h is >= 12 and < 17 ? "dopahar" : h is >= 17 and < 21 ? "shaam" : "raat";
    public static string PartHindi(int h) => h is >= 5 and < 12 ? "सुबह" : h is >= 12 and < 17 ? "दोपहर" : h is >= 17 and < 21 ? "शाम" : "रात";
    private static string PartEnglish(int h) => h is >= 5 and < 12 ? "in the morning" : h is >= 12 and < 17 ? "in the afternoon" : h is >= 17 and < 21 ? "in the evening" : "at night";

    /// <summary>The clock phrase without the sentence frame, e.g. "do baj kar paanch minute", "sava do baje", "dhaai baje".</summary>
    public static string HinglishClock(int h24, int m)
    {
        var h = H12(h24);
        var w = NumberWords.Roman;
        return m switch
        {
            0 => h == 1 ? "ek baja" : $"{w[h]} baje",
            15 => $"sava {w[h]} baje",
            30 => h == 1 ? "dedh baje" : h == 2 ? "dhaai baje" : $"saadhe {w[h]} baje",
            45 => $"paune {w[Next12(h24)]} baje",
            _ => $"{w[h]} baj kar {w[m]} minute",
        };
    }

    public static string HindiClock(int h24, int m)
    {
        var h = H12(h24);
        var w = NumberWords.Devanagari;
        return m switch
        {
            0 => h == 1 ? "एक बजा" : $"{w[h]} बजे",
            15 => $"सवा {w[h]} बजे",
            30 => h == 1 ? "डेढ़ बजे" : h == 2 ? "ढाई बजे" : $"साढ़े {w[h]} बजे",
            45 => $"पौने {w[Next12(h24)]} बजे",
            _ => $"{w[h]} बजकर {w[m]} मिनट",
        };
    }

    public static string EnglishClock(int h24, int m)
    {
        var h = H12(h24);
        string Num(int n) => NumberWords.English(n);
        string Min(int n) => n % 5 == 0 ? Num(n) : Num(n) + (n == 1 ? " minute" : " minutes");
        return m switch
        {
            0 => $"{Num(h)} o'clock",
            15 => $"quarter past {Num(h)}",
            30 => $"half past {Num(h)}",
            45 => $"quarter to {Num(Next12(h24))}",
            < 30 => $"{Min(m)} past {Num(h)}",
            _ => $"{Min(60 - m)} to {Num(Next12(h24))}",
        };
    }

    public static string Hinglish(int h24, int m)
    {
        var clock = HinglishClock(h24, m);
        var tail = m is 0 or 15 or 30 or 45 ? (clock == "ek baja" ? "hai" : "hain") : "hue hain";
        var ke = clock == "ek baja" ? "ka" : "ke";
        return $"Abhi {PartHinglish(h24)} {ke} {clock} {tail}.";
    }

    public static string Hindi(int h24, int m)
    {
        var clock = HindiClock(h24, m);
        var tail = m is 0 or 15 or 30 or 45 ? (clock == "एक बजा" ? "है" : "हैं") : "हुए हैं";
        var ke = clock == "एक बजा" ? "का" : "के";
        return $"अभी {PartHindi(h24)} {ke} {clock} {tail}।";
    }

    public static string English(int h24, int m)
    {
        if (m == 0 && h24 == 12) return "It's twelve noon.";
        if (m == 0 && h24 == 0) return "It's midnight.";
        return $"It's {EnglishClock(h24, m)} {PartEnglish(h24)}.";
    }
}
