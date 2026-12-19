// Words for skill retrieval in English, Hindi (Devanagari) and Hinglish (Roman). Skill cards are written in English, so a request's Hindi and
// Hinglish words are mapped to the English words a card uses ("प्रेजेंटेशन" / "slides" -> presentation, "jaanch" -> review, "banao" -> build).
// The maps only TRANSLATE words; they never pick a skill (the index does that from the cards). Stems and the stop list follow skill pack
// core/skill-library.mjs tokens() so the same request reads the same way in both products.
using System.Globalization;
using System.Text;

namespace VAANI.Skills;

public static class SkillTokens
{
    private static readonly HashSet<string> Stop = new(
        ("a an the and or of to in on for with by from as at is are be been was were it its this that these those you your yours we our us i me my mine he she they them " +
         "their do does did done can could should would will shall may might must not no yes so if then than when where which who whom what why how any all some each every " +
         "more most other such only own same too very just also into over under about after before again further once here there both few up down out off use used uses " +
         "using want wants ask need needs help please thing things something anything everything get gets make sure via e g eg etc like one two new way ways mode whenever always never")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries), StringComparer.Ordinal);

    /// <summary>Words every request has (prototype GENERIC + Hinglish glue): they never decide which skill fits.</summary>
    public static readonly HashSet<string> Generic = new(
        ("create build make write generate want need please new simple good nice use using help give show get add can could would should all some one two three thing things " +
         "stuff way also like just about with from into and find tell say look see know let put take keep set run open close start stop time today now right first last my me our " +
         "many much big small full whole really still even well hai hain hota karo kar karna karke ka ke ki ko aur mere mera meri mujhe apne apna apni ek liye saath sa se kabhi " +
         "batao accha is yeh ye woh wo isko isse koi kuch zara jara thoda please plz pls na bhi tha thi do de dena dijiye chahiye " +
         // Hinglish function words ("mera agent kaam nahi kar raha"): like English stop words they say nothing about which skill fits
         "nahi nahin raha rahi rahe hua hui hue ho hoon hun gaya gayi gaye kaam bahut abhi phir wala wali wale mein par pe tak jo jab toh hamara hamari tum aap")
        .Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Stem), StringComparer.Ordinal);

    /// <summary>Hinglish (Roman) words -> the English word a skill card uses.</summary>
    private static readonly Dictionary<string, string> Hinglish = new(StringComparer.Ordinal)
    {
        ["banao"] = "build", ["banana"] = "build", ["bana"] = "build", ["banaiye"] = "build", ["banado"] = "build", ["likho"] = "write", ["likh"] = "write", ["likhna"] = "write",
        ["likhiye"] = "write", ["likhdo"] = "write", ["sudharo"] = "improve", ["sudhar"] = "improve", ["theek"] = "fix", ["thik"] = "fix", ["dikhao"] = "show",
        ["samjhao"] = "explain", ["samjha"] = "explain", ["jaanch"] = "review", ["jaancho"] = "review", ["janch"] = "review", ["jaanchna"] = "review", ["parkho"] = "review",
        ["dukaan"] = "shop", ["dukan"] = "shop", ["khel"] = "game", ["galti"] = "error", ["galtiyan"] = "error", ["gadbad"] = "bug", ["kharabi"] = "bug", ["dhoondo"] = "search",
        ["dhundo"] = "search", ["khojo"] = "search", ["anuvad"] = "translate", ["tarjuma"] = "translate", ["suraksha"] = "security", ["chitra"] = "image", ["tasveer"] = "image",
        ["prastuti"] = "presentation", ["vivaran"] = "report", ["jaankari"] = "research", ["shodh"] = "research", ["sikhao"] = "teach", ["padhao"] = "teach", ["naksha"] = "diagram",
        ["hisaab"] = "accounting", ["bill"] = "invoice", ["chalao"] = "run", ["jodo"] = "add", ["tez"] = "performance", ["dheema"] = "performance", ["dhima"] = "performance",
    };

    /// <summary>Hindi (Devanagari) words -> English. Loanwords written in Devanagari are the common case ("रिपोर्ट", "वेबसाइट").</summary>
    private static readonly Dictionary<string, string> Hindi = new(StringComparer.Ordinal)
    {
        ["प्रेजेंटेशन"] = "presentation", ["प्रस्तुति"] = "presentation", ["स्लाइड"] = "slide", ["स्लाइड्स"] = "slide", ["डेक"] = "deck", ["पीपीटी"] = "pptx", ["पावरपॉइंट"] = "powerpoint",
        ["रिपोर्ट"] = "report", ["प्रतिवेदन"] = "report", ["पीडीएफ"] = "pdf", ["दस्तावेज़"] = "document", ["दस्तावेज"] = "document", ["डॉक्यूमेंट"] = "document",
        ["कोड"] = "code", ["समीक्षा"] = "review", ["जाँच"] = "review", ["जांच"] = "review", ["जाँचो"] = "review", ["जांचो"] = "review", ["रिव्यू"] = "review", ["चेक"] = "check",
        ["वेबसाइट"] = "website", ["पेज"] = "page", ["पृष्ठ"] = "page", ["एसईओ"] = "seo", ["डिबग"] = "debug", ["बग"] = "bug", ["त्रुटि"] = "error", ["गलती"] = "error",
        ["एजेंट"] = "agent", ["डिज़ाइन"] = "design", ["डिजाइन"] = "design", ["ईमेल"] = "email", ["टेस्ट"] = "test", ["परीक्षण"] = "test", ["सुरक्षा"] = "security",
        ["डेटाबेस"] = "database", ["ऐप"] = "app", ["एप"] = "app", ["बनाओ"] = "build", ["बनाइए"] = "build", ["बनाना"] = "build", ["लिखो"] = "write", ["लिखिए"] = "write",
        ["सुधारो"] = "improve", ["ठीक"] = "fix", ["समझाओ"] = "explain", ["अनुवाद"] = "translate", ["शोध"] = "research", ["रिसर्च"] = "research", ["मार्केटिंग"] = "marketing",
        ["विज्ञापन"] = "marketing", ["चित्र"] = "image", ["तस्वीर"] = "image", ["आरेख"] = "diagram", ["डायग्राम"] = "diagram", ["स्प्रेडशीट"] = "spreadsheet", ["एक्सेल"] = "excel",
        ["वर्ड"] = "docx", ["कानूनी"] = "legal", ["अनुबंध"] = "contract", ["बिक्री"] = "sales", ["वीडियो"] = "video", ["गेम"] = "game", ["खेल"] = "game", ["सिखाओ"] = "teach",
        ["पढ़ाओ"] = "teach", ["गणित"] = "math", ["रिज्यूमे"] = "resume", ["बायोडाटा"] = "resume", ["आइकन"] = "icon", ["एनीमेशन"] = "animation", ["कोडिंग"] = "code",
        ["प्रॉम्प्ट"] = "prompt", ["योजना"] = "plan", ["प्लान"] = "plan", ["आर्किटेक्चर"] = "architecture", ["सर्वर"] = "server", ["क्लाउड"] = "cloud", ["दुकान"] = "shop",
    };

    /// <summary>Synonyms of a request word (weight 0.4 in the index): prototype SYN + document formats.</summary>
    private static readonly Dictionary<string, string[]> Synonyms = new(StringComparer.Ordinal)
    {
        ["website"] = new[] { "web", "site", "page", "html", "frontend" }, ["webpage"] = new[] { "web", "page", "html" }, ["landing"] = new[] { "page", "marketing", "website" },
        ["ui"] = new[] { "interface", "design", "frontend", "component" }, ["ux"] = new[] { "design", "usability" }, ["frontend"] = new[] { "ui", "web", "react", "css" },
        ["ecommerce"] = new[] { "shop", "store", "commerce", "product", "cart" }, ["shop"] = new[] { "store", "ecommerce", "commerce" }, ["store"] = new[] { "shop", "ecommerce" },
        ["bug"] = new[] { "debug", "fix", "error" }, ["crash"] = new[] { "debug", "bug", "error" }, ["broken"] = new[] { "debug", "bug" }, ["failing"] = new[] { "debug", "test" },
        ["debug"] = new[] { "bug", "error", "troubleshoot", "diagnose" }, ["fix"] = new[] { "bug", "debug", "repair" }, ["error"] = new[] { "debug", "bug" }, ["test"] = new[] { "testing", "tdd" },
        ["seo"] = new[] { "search", "ranking", "keyword", "serp", "audit" }, ["ranking"] = new[] { "seo" }, ["android"] = new[] { "mobile", "app" }, ["ios"] = new[] { "mobile", "app", "apple" },
        ["mobile"] = new[] { "app", "android", "ios" }, ["refactor"] = new[] { "clean", "restructure", "review" }, ["review"] = new[] { "audit", "check", "critique" },
        ["audit"] = new[] { "review", "check" }, ["security"] = new[] { "secure", "vulnerability", "audit" }, ["api"] = new[] { "endpoint", "rest", "http" },
        ["sql"] = new[] { "database", "query" }, ["database"] = new[] { "sql", "db" }, ["deploy"] = new[] { "release", "ship", "publish" }, ["release"] = new[] { "deploy", "ship", "publish" },
        ["doc"] = new[] { "documentation", "docs" }, ["docs"] = new[] { "documentation" }, ["plan"] = new[] { "planning", "spec", "design" }, ["marketing"] = new[] { "campaign", "brand", "content" },
        ["email"] = new[] { "campaign", "newsletter" }, ["icon"] = new[] { "icons", "svg" }, ["animation"] = new[] { "motion", "animate" }, ["game"] = new[] { "unity", "gameplay" },
        ["math"] = new[] { "equation", "formula", "proof" }, ["art"] = new[] { "generative", "creative", "visual" }, ["figma"] = new[] { "design", "frame" }, ["video"] = new[] { "recording", "screen" },
        ["pptx"] = new[] { "powerpoint", "presentation", "slide", "deck" }, ["ppt"] = new[] { "powerpoint", "presentation", "slide", "deck" }, ["deck"] = new[] { "presentation", "slide", "pptx", "powerpoint" },
        ["slide"] = new[] { "presentation", "deck", "pptx" }, ["presentation"] = new[] { "slide", "deck", "pptx", "powerpoint" }, ["powerpoint"] = new[] { "pptx", "presentation", "slide" },
        ["pdf"] = new[] { "document", "report" }, ["report"] = new[] { "document", "pdf" }, ["docx"] = new[] { "word", "document" }, ["word"] = new[] { "docx", "document" },
        ["xlsx"] = new[] { "excel", "spreadsheet" }, ["excel"] = new[] { "xlsx", "spreadsheet" }, ["spreadsheet"] = new[] { "xlsx", "excel" }, ["agent"] = new[] { "agentic", "llm" },
        ["code"] = new[] { "coding", "programming" }, ["resume"] = new[] { "cv" }, ["cv"] = new[] { "resume" }, ["translate"] = new[] { "translation", "localization" },
        ["research"] = new[] { "investigate", "study" }, ["diagram"] = new[] { "chart", "visual" }, ["teach"] = new[] { "tutor", "lesson", "learn" },
    };

    /// <summary>Normalises "Debugging" -> "debug", "planning" -> "plan", "ies" -> "y" (prototype stem()).</summary>
    public static string Stem(string w)
    {
        if (w.Length <= 4 || !IsAscii(w)) return w;
        var x = w.EndsWith("ies", StringComparison.Ordinal) ? w[..^3] + "y" : w;
        if ((x.EndsWith("ing", StringComparison.Ordinal) || x.EndsWith("ed", StringComparison.Ordinal)) && x.Length > 5)
        {
            x = x.EndsWith("ing", StringComparison.Ordinal) ? x[..^3] : x[..^2];
            if (x.Length >= 2 && x[^1] == x[^2] && "bcdfghjklmnpqrstvwxz".Contains(x[^1]) && !(x.EndsWith("ll", StringComparison.Ordinal) || x.EndsWith("ss", StringComparison.Ordinal) || x.EndsWith("zz", StringComparison.Ordinal))) x = x[..^1];
        }
        if (x.EndsWith("shes", StringComparison.Ordinal) || x.EndsWith("ches", StringComparison.Ordinal) || x.EndsWith("xes", StringComparison.Ordinal) || x.EndsWith("sses", StringComparison.Ordinal) || x.EndsWith("zes", StringComparison.Ordinal)) return x[..^2];
        if (x.Length > 1 && x[^1] == 's' && x[^2] != 's') return x[..^1];
        return x;
    }

    private static bool IsAscii(string s) { foreach (var c in s) if (c > 127) return false; return true; }

    private static bool IsDevanagari(char c) => c >= 'ऀ' && c <= 'ॿ';

    /// <summary>Raw lower-case words (Latin letters / digits, or Devanagari letters with their signs). Hindi danda and punctuation split words.</summary>
    public static IEnumerable<string> Words(string? text)
    {
        var s = (text ?? "").Normalize(NormalizationForm.FormC).ToLowerInvariant();
        var sb = new StringBuilder();
        foreach (var c in s)
        {
            var dev = IsDevanagari(c) && c != '।' && c != '॥';
            if (dev || c is (>= 'a' and <= 'z') or (>= '0' and <= '9') || char.IsLetter(c) && c < 0x250)
            {
                if (sb.Length > 0 && IsDevanagari(sb[^1]) != dev) { yield return sb.ToString(); sb.Clear(); }
                sb.Append(c);
            }
            else if (sb.Length > 0) { yield return sb.ToString(); sb.Clear(); }
        }
        if (sb.Length > 0) yield return sb.ToString();
    }

    /// <summary>The index terms of a text: Hindi / Hinglish mapped to English, stop words dropped, stemmed. <paramref name="keepGeneric"/> = keep the
    /// words every request has (cards keep them; requests drop them).</summary>
    public static List<string> Terms(string? text, bool keepGeneric = true)
    {
        var list = new List<string>();
        foreach (var raw in Words(text))
        {
            string w;
            if (IsDevanagari(raw[0]))
            {
                if (Hindi.TryGetValue(raw, out var en)) w = en;
                else if (Hindi.TryGetValue(raw.TrimEnd('ो', 'े', 'ा'), out var en2)) w = en2;   // "रिपोर्टो" style endings
                else continue;   // an unknown Hindi word carries no English card word
            }
            else
            {
                if (raw.Length < 2) continue;
                w = Hinglish.TryGetValue(raw, out var en) ? en : raw;
                if (Stop.Contains(w)) continue;
            }
            var t = Stem(w);
            if (!keepGeneric && Generic.Contains(t)) continue;
            list.Add(t);
        }
        return list;
    }

    /// <summary>Synonym terms of a request's terms (not already in it).</summary>
    public static HashSet<string> SynonymTerms(IEnumerable<string> requestText)
    {
        var have = new HashSet<string>(requestText, StringComparer.Ordinal);
        var syn = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in have)
            if (Synonyms.TryGetValue(t, out var list))
                foreach (var s in list) { var st = Stem(s); if (!have.Contains(st) && !Generic.Contains(st)) syn.Add(st); }
        return syn;
    }

    /// <summary>The distinct words of a SKILL.md body (first 16,000 chars, max 400) that the index reads at half weight.</summary>
    public static IReadOnlyList<string> BodyTerms(string body)
    {
        var text = body.Length > 16000 ? body[..16000] : body;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var list = new List<string>();
        foreach (var t in Terms(NotFor(text)))
        {
            if (t.Length < 3 || t.All(char.IsDigit) || !seen.Add(t)) continue;
            list.Add(t);
            if (list.Count >= 400) break;
        }
        return list;
    }

    private static readonly System.Text.RegularExpressions.Regex NotForRx = new(
        @"(?:^|[.;]\s+|\s[-–—(]\s*)(?:not for|do not use|don't use|do not trigger|never use|skip (?:for|when|if|this)|not intended for|not when)\b[^.;)]*",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>A card without its "Not for ..." / "Do not use ..." sentences (they name what the skill is NOT for).</summary>
    public static string NotFor(string text) => NotForRx.Replace(text ?? "", ". ");

    private static readonly System.Text.RegularExpressions.Regex TriggerRx = new(
        @"\b(?:use (?:this (?:skill )?)?(?:when(?:ever)?|for|to|if)|triggers? (?:on|when|phrases?)|trigger(?:ed)? (?:by|with)|when (?:the user|asked|you|a user)|invoke (?:when|for)|activate when|use proactively)\b[:\s]*([\s\S]*)$",
        System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.Compiled);

    private static readonly System.Text.RegularExpressions.Regex QuotedRx = new("[\"“`]([^\"”`]{3,60})[\"”`]", System.Text.RegularExpressions.RegexOptions.Compiled);

    /// <summary>The trigger phrases of a description ("Use when ...", quoted phrases).</summary>
    public static string TriggerText(string description)
    {
        var d = description ?? "";
        var parts = new List<string>();
        var m = TriggerRx.Match(d);
        if (m.Success) parts.Add(m.Groups[1].Value);
        foreach (System.Text.RegularExpressions.Match q in QuotedRx.Matches(d)) parts.Add(q.Groups[1].Value);
        return string.Join(' ', parts);
    }

    /// <summary>The adjacent word pairs of a term list without generic words ("merge conflict", "seo audit").</summary>
    public static IEnumerable<string> Pairs(IReadOnlyList<string> terms)
    {
        for (var i = 0; i + 1 < terms.Count; i++)
            if (!Generic.Contains(terms[i]) && !Generic.Contains(terms[i + 1]) && terms[i] != terms[i + 1]) yield return terms[i] + " " + terms[i + 1];
    }

    internal static string Invariant(double d) => d.ToString("0.##", CultureInfo.InvariantCulture);
}
