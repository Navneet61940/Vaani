// Screen language helpers: port of the original screen-explain design LANGS / LANG_RULE (lines 10, 13-17),
// scriptShare / langFits (37-40), pickLang (42-53).
using System.Text.RegularExpressions;

namespace VAANI.Brain.Screen;

public enum ScreenLang { English, Hindi, Hinglish }

public static class ScreenLanguage
{
    public static readonly IReadOnlyList<ScreenLang> All = new[] { ScreenLang.English, ScreenLang.Hindi, ScreenLang.Hinglish };

    public static string ToWire(ScreenLang lang) => lang switch
    {
        ScreenLang.Hindi => "hindi",
        ScreenLang.Hinglish => "hinglish",
        _ => "english",
    };

    /// <summary>"english" / "hindi" / "hinglish" (any case) -> the language; anything else -> null (the JS LANGS.includes check).</summary>
    public static ScreenLang? Parse(string? wire) => wire?.Trim().ToLowerInvariant() switch
    {
        "english" => ScreenLang.English,
        "hindi" => ScreenLang.Hindi,
        "hinglish" => ScreenLang.Hinglish,
        _ => null,
    };

    /// <summary>Parse, falling back to English for an unknown name (JS `LANGS.includes(lang) ? lang : 'english'`).</summary>
    public static ScreenLang ParseOrEnglish(string? wire) => Parse(wire) ?? ScreenLang.English;

    public static string LangRule(ScreenLang lang) => lang switch
    {
        ScreenLang.Hindi => "Write every text in Hindi using Devanagari script (technical words may stay in English).",
        ScreenLang.Hinglish => "Write every text in Hinglish: Hindi as spoken in India, written in ROMAN letters (never Devanagari), technical words in English.",
        _ => "Write every text in clear English.",
    };

    /// <summary>Share of Devanagari letters among Devanagari + Latin letters; null when there is neither.</summary>
    public static double? ScriptShare(string? text)
    {
        int d = 0, l = 0;
        foreach (var c in text ?? "")
        {
            if (c >= 'ऀ' && c <= 'ॿ') d++;
            else if ((c >= 'A' && c <= 'Z') || (c >= 'a' && c <= 'z')) l++;
        }
        return d + l > 0 ? (double)d / (d + l) : null;
    }

    /// <summary>The script of what she writes must be the language asked: Hindi >= 50 % Devanagari, English / Hinglish <= 10 %. No letters = fits.</summary>
    public static bool LangFits(string? text, ScreenLang lang)
    {
        var r = ScriptShare(text);
        if (r is null) return true;
        return lang == ScreenLang.Hindi ? r >= 0.5 : r <= 0.1;
    }

    // JS \b is ASCII-only: use ASCII look-arounds so Devanagari neighbours behave as in the legacy code.
    private const string B = @"(?<![A-Za-z0-9_])", E = @"(?![A-Za-z0-9_])";
    private const RegexOptions Opt = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    private static readonly Regex NamedHinglish = new(B + @"in\s+hinglish" + E + @"|hinglish\s+(?:me|mein|main)" + E, Opt);
    private static readonly Regex NamedHindi = new(B + @"in\s+hindi" + E + @"|hindi\s+(?:me|mein|main)" + E + @"|हिंदी\s*(?:में|मे)|हिन्दी\s*(?:में|मे)", Opt);
    private static readonly Regex NamedEnglish = new(B + @"in\s+english" + E + @"|english\s+(?:me|mein|main)" + E + @"|अंग्रेज़ी\s*में|अंग्रेजी\s*में", Opt);
    private static readonly Regex HinglishWords = new(B + @"(?:isko|ise|isse|yeh|yah|ye|kya|hai|hain|samjhao|samjha|batao|dikhao|banao|karo|kar|mein|me|par|ka|ki|ke|aur|nahi|mat|abhi|thoda|screen\s+par|kaise|kyun)" + E, Opt);

    /// <summary>
    /// The language of the explanation: one the person NAMES ("in Hindi", "Hinglish mein", "हिंदी में") >
    /// a non-English language the page / voice already uses (fallback) > the request's own script / Hinglish words > the fallback.
    /// </summary>
    public static ScreenLang Pick(string? request, ScreenLang fallback = ScreenLang.English)
    {
        var t = request ?? "";
        if (NamedHinglish.IsMatch(t)) return ScreenLang.Hinglish;
        if (NamedHindi.IsMatch(t)) return ScreenLang.Hindi;
        if (NamedEnglish.IsMatch(t)) return ScreenLang.English;
        if (fallback != ScreenLang.English) return fallback;
        var sh = ScriptShare(t);
        if (sh is not null && sh >= 0.4) return ScreenLang.Hindi;
        if (HinglishWords.Matches(t).Count >= 2) return ScreenLang.Hinglish;
        return fallback;
    }
}
