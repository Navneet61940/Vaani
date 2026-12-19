// Ported from the earlier prototype core/reflex-lane.mjs lines 26-52 (SOCIAL patterns, SAY replies, socialReply).
// REFLEX RULES (labelled degraded path, By = "rules"): a CLOSED list of whole-utterance social phrases
// (greeting, thanks, how are you, who are you, bye, good morning/afternoon/evening/night). No model call.
// ONLY the whole utterance counts: "how are you going to build it" and "thanks, now open chrome" are NOT social.
// Differences from SkillPack: (1) Hindi in Devanagari is matched by its own closed phrase list instead of transliterating;
// (2) who-are-you says Vaani, an AI companion, and never claims to be human.
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public sealed class SocialReflex
{
    private readonly TimeProvider _time;

    public SocialReflex(TimeProvider? time = null) { _time = time ?? TimeProvider.System; }

    // (kind, language-if-the-phrase-itself-decides (null = generic, follows the hint), phrase). Phrases are already normalised.
    private static readonly (ReflexKind Kind, LanguageCode? Lang, string Phrase)[] Rules = BuildRules();

    private static (ReflexKind, LanguageCode?, string)[] BuildRules()
    {
        var r = new List<(ReflexKind, LanguageCode?, string)>();
        void Add(ReflexKind k, LanguageCode? l, params string[] ps) { foreach (var p in ps) r.Add((k, l, p)); }
        const LanguageCode En = LanguageCode.English, Hg = LanguageCode.Hinglish, Hi = LanguageCode.Hindi;

        Add(ReflexKind.HowAreYou, En, "how are you", "how are u", "how r you", "how r u", "how are you doing", "how are you today", "how do you do",
            "how is it going", "how s it going", "hows it going", "what s up", "whats up", "how are you mam", "how are you madam");
        Add(ReflexKind.HowAreYou, Hg, "kaise ho", "kaisi ho", "kaise hain", "kaisi hain", "aap kaise ho", "aap kaise hain", "aap kaisi hain", "aap kaisi ho",
            "tum kaise ho", "tum kaisi ho", "kaise hain aap", "kya haal hai", "kya haal hain", "kya haal chaal", "kya haal chal", "kya haal chaal hai",
            "kya haal chal hai", "kya chal raha hai", "kaisa chal raha hai", "sab theek", "sab badhiya");
        Add(ReflexKind.HowAreYou, Hi, "कैसे हो", "कैसी हो", "आप कैसे हैं", "आप कैसी हैं", "आप कैसे हो", "आप कैसी हो", "तुम कैसे हो", "तुम कैसी हो",
            "कैसे हैं आप", "क्या हाल है", "क्या हाल हैं", "क्या हाल चाल", "क्या हाल चाल है", "सब ठीक", "सब बढ़िया");

        Add(ReflexKind.Thanks, En, "thanks", "thank you", "thank you so much", "thanks a lot", "many thanks", "thank u", "thx", "great thanks");
        Add(ReflexKind.Thanks, Hg, "shukriya", "dhanyavad", "dhanyawad", "dhanyavaad", "bahut shukriya", "bahut dhanyavad", "bahut badhiya");
        Add(ReflexKind.Thanks, Hi, "धन्यवाद", "शुक्रिया", "बहुत धन्यवाद", "बहुत शुक्रिया", "थैंक यू", "थैंक्स");

        Add(ReflexKind.GoodMorning, En, "good morning", "gm");
        Add(ReflexKind.GoodMorning, Hg, "suprabhat", "shubh prabhat");
        Add(ReflexKind.GoodMorning, Hi, "सुप्रभात", "शुभ प्रभात", "गुड मॉर्निंग");
        Add(ReflexKind.GoodAfternoon, En, "good afternoon");
        Add(ReflexKind.GoodAfternoon, Hi, "गुड आफ्टरनून");
        Add(ReflexKind.GoodEvening, En, "good evening");
        Add(ReflexKind.GoodEvening, Hg, "shubh sandhya");
        Add(ReflexKind.GoodEvening, Hi, "शुभ संध्या", "गुड इवनिंग");
        Add(ReflexKind.GoodNight, En, "good night", "gn");
        Add(ReflexKind.GoodNight, Hg, "shubh ratri", "shubh raatri");
        Add(ReflexKind.GoodNight, Hi, "शुभ रात्रि", "गुड नाइट");

        Add(ReflexKind.Hello, null, "hi", "hello", "hey", "hey there", "hello there", "hi there", "hii", "helo");
        Add(ReflexKind.Hello, Hg, "namaste", "namaskar", "namaskaar");
        Add(ReflexKind.Hello, Hi, "नमस्ते", "नमस्कार", "हेलो", "हैलो", "हाय", "हे");

        Add(ReflexKind.WhoAreYou, En, "who are you", "what is your name", "what s your name", "whats your name", "tell me your name", "your name");
        Add(ReflexKind.WhoAreYou, Hg, "tum kaun ho", "aap kaun hain", "aap kaun ho", "tumhara naam kya hai", "aapka naam kya hai", "aap ka naam kya hai",
            "tumhara naam", "naam kya hai tumhara");
        Add(ReflexKind.WhoAreYou, Hi, "तुम कौन हो", "आप कौन हैं", "आप कौन हो", "तुम्हारा नाम क्या है", "आपका नाम क्या है", "आप का नाम क्या है", "तुम्हारा नाम", "आपका नाम");

        Add(ReflexKind.Goodbye, En, "bye", "goodbye", "good bye", "bye bye", "see you", "see you later");
        Add(ReflexKind.Goodbye, Hg, "alvida", "phir milte hain", "phir milenge", "chalo bye");
        Add(ReflexKind.Goodbye, Hi, "अलविदा", "फिर मिलते हैं", "फिर मिलेंगे", "बाय");
        return r.ToArray();
    }

    // leading softeners that may precede ONLY "how are you" (SkillPack: hi|hello|hey|namaste|good morning|aur batao|so|well|ok ... + optional "there")
    private static readonly string[] HowPrefixes =
    {
        "hi", "hii", "hello", "helo", "hey", "hai", "namaste", "namaskar", "good morning", "good afternoon", "good evening",
        "aur batao", "aur", "so", "well", "ok", "okay", "accha", "नमस्ते", "हेलो", "हैलो", "हाय", "और बताओ", "अच्छा",
    };
    // leading words allowed before a thanks ("ok thanks", "theek hai shukriya")
    private static readonly string[] ThanksPrefixes = { "ok", "okay", "theek hai", "accha", "ठीक है", "अच्छा" };
    private static readonly string[] ThanksSuffixes = { "a lot", "so much", "very much" };
    private static readonly HashSet<string> HowTail = new(StringComparer.Ordinal) { "doing", "today", "aaj", "abhi", "now", "आज", "अभी" };

    private static readonly Dictionary<LanguageCode, Dictionary<ReflexKind, string>> Say = new()
    {
        [LanguageCode.English] = new()
        {
            [ReflexKind.HowAreYou] = "I am doing well, thank you. What can I do for you?",
            [ReflexKind.Thanks] = "You are welcome.",
            [ReflexKind.GoodMorning] = "Good morning. What would you like to do first?",
            [ReflexKind.GoodAfternoon] = "Good afternoon. How can I help?",
            [ReflexKind.GoodEvening] = "Good evening. How can I help?",
            [ReflexKind.GoodNight] = "Good night. Rest well.",
            [ReflexKind.WhoAreYou] = "I am Vaani, an AI companion. I am not a human, but I can answer, build, and do things for you on this computer.",
            [ReflexKind.Goodbye] = "Goodbye. I am here when you need me.",
        },
        [LanguageCode.Hinglish] = new()
        {
            [ReflexKind.HowAreYou] = "Main bilkul theek hoon, shukriya. Bataiye, kya karna hai?",
            [ReflexKind.Thanks] = "Aapka swagat hai.",
            [ReflexKind.GoodMorning] = "Good morning. Bataiye, pehle kya karna hai?",
            [ReflexKind.GoodAfternoon] = "Good afternoon. Bataiye, kya madad karoon?",
            [ReflexKind.GoodEvening] = "Good evening. Bataiye, kya madad karoon?",
            [ReflexKind.GoodNight] = "Good night. Aaram kijiye.",
            [ReflexKind.Hello] = "Namaste. Bataiye, kya madad karoon?",
            [ReflexKind.WhoAreYou] = "Main Vaani hoon, ek AI saathi. Main insaan nahin hoon, lekin is computer par jawab de sakti hoon, cheezein bana sakti hoon aur kaam kar sakti hoon.",
            [ReflexKind.Goodbye] = "Alvida. Jab zaroorat ho, main yahin hoon.",
        },
        [LanguageCode.Hindi] = new()
        {
            [ReflexKind.HowAreYou] = "मैं बिल्कुल ठीक हूँ, धन्यवाद। बताइए, क्या करना है?",
            [ReflexKind.Thanks] = "आपका स्वागत है।",
            [ReflexKind.GoodMorning] = "सुप्रभात। बताइए, पहले क्या करना है?",
            [ReflexKind.GoodAfternoon] = "नमस्कार। बताइए, क्या मदद करूँ?",
            [ReflexKind.GoodEvening] = "शुभ संध्या। बताइए, क्या मदद करूँ?",
            [ReflexKind.GoodNight] = "शुभ रात्रि। आराम कीजिए।",
            [ReflexKind.Hello] = "नमस्ते। बताइए, क्या मदद करूँ?",
            [ReflexKind.WhoAreYou] = "मैं वाणी हूँ, मौरवी टेक्नोलॉजी की बनाई हुई एक एआई साथी। मैं इंसान नहीं हूँ, लेकिन इस कंप्यूटर पर जवाब दे सकती हूँ, चीज़ें बना सकती हूँ और काम कर सकती हूँ।",
            [ReflexKind.Goodbye] = "अलविदा। जब ज़रूरत हो, मैं यहीं हूँ।",
        },
    };

    /// <summary>Answer a whole-utterance social turn without a model, or NoMatch. A concrete <paramref name="languageHint"/> (the person's language
    /// setting) is the reply language; Auto (direct component use without a setting) answers in the language of the words that were said.</summary>
    public ReflexResult TryReply(string? text, LanguageCode languageHint = LanguageCode.Auto)
    {
        var t = ReflexText.Normalize(text);
        if (t is null) return ReflexResult.NoMatch;

        var hit = Find(t);
        if (hit is null) return ReflexResult.NoMatch;
        var (kind, phraseLang) = hit.Value;

        // the language of the words that were said; a generic English-looking phrase follows the session hint
        LanguageCode lang;
        if (languageHint is LanguageCode.English or LanguageCode.Hindi or LanguageCode.Hinglish) lang = languageHint;   // the person's setting drives the reply (owner 2026-12-13)
        else if (ReflexText.HasDevanagari(text!)) lang = LanguageCode.Hindi;
        else if (phraseLang == LanguageCode.Hinglish) lang = LanguageCode.Hinglish;
        else if (phraseLang == null) lang = languageHint is LanguageCode.Hindi or LanguageCode.Hinglish ? languageHint : LanguageCode.English;
        else lang = LanguageCode.English;

        string reply;
        if (kind == ReflexKind.Hello && lang == LanguageCode.English)
        {
            var h = _time.GetLocalNow().Hour;
            reply = $"Hello. Good {(h < 12 ? "morning" : h < 17 ? "afternoon" : "evening")}. How can I help?";
        }
        else reply = Say[lang][kind];
        return new ReflexResult(true, reply, lang, kind);
    }

    private static (ReflexKind, LanguageCode?)? Find(string t)
    {
        var exact = Lookup(t);
        if (exact is not null) return exact;

        // how are you: greeting words before, tiny time words after - nothing else
        var h = t;
        while (true)
        {
            var stripped = false;
            foreach (var p in HowPrefixes)
            {
                if (h.StartsWith(p + " ", StringComparison.Ordinal))
                {
                    h = h[(p.Length + 1)..];
                    if (h.StartsWith("there ", StringComparison.Ordinal)) h = h[6..];
                    stripped = true; break;
                }
            }
            if (!stripped) break;
        }
        var tokens = h.Split(' ').ToList();
        while (true)
        {
            var hw = Lookup(string.Join(' ', tokens));
            if (hw is { Item1: ReflexKind.HowAreYou }) return hw;
            if (tokens.Count > 1 && HowTail.Contains(tokens[^1])) tokens.RemoveAt(tokens.Count - 1); else break;
        }

        // thanks: "ok thanks a lot"
        var th = t;
        foreach (var p in ThanksPrefixes) if (th.StartsWith(p + " ", StringComparison.Ordinal)) { th = th[(p.Length + 1)..]; break; }
        foreach (var s in ThanksSuffixes) if (th.EndsWith(" " + s, StringComparison.Ordinal)) { th = th[..^(s.Length + 1)]; break; }
        var tk = Lookup(th);
        if (tk is { Item1: ReflexKind.Thanks }) return tk;

        // FW class 8 (owner acceptance run2: "Hi Vaani, good morning!" went to the model, 8.3 s): plain greeting words in front of ONE other whole
        // greeting ("hi good morning", "hello namaste", "नमस्ते सुप्रभात"). Still the whole sentence: anything else in it = no match.
        var g = t;
        var greeted = false;
        while (true)
        {
            var stripped = false;
            foreach (var p in GreetingPrefixes)
            {
                if (g.StartsWith(p + " ", StringComparison.Ordinal)) { g = g[(p.Length + 1)..]; stripped = greeted = true; break; }
            }
            if (!stripped) break;
        }
        if (greeted && Lookup(g) is { } gk && gk.Item1 is ReflexKind.Hello or ReflexKind.GoodMorning or ReflexKind.GoodAfternoon or ReflexKind.GoodEvening
                or ReflexKind.GoodNight or ReflexKind.WhoAreYou)
            return gk;
        return null;
    }

    private static readonly string[] GreetingPrefixes =
    {
        "hi there", "hello there", "hey there", "hi", "hii", "hello", "helo", "hey", "namaste", "namaskar", "namaskaar",
        "नमस्ते", "नमस्कार", "हेलो", "हैलो", "हाय",
    };

    private static (ReflexKind, LanguageCode?)? Lookup(string phrase)
    {
        foreach (var (k, l, p) in Rules) if (p == phrase) return (k, l);
        return null;
    }
}
