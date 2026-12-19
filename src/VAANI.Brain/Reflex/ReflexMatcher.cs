// FAST PATH recogniser (2026-12-14; kept from the stopped reflex-lane work and reworked): a PURE OPTIMISATION in front of the model planner.
// It may answer ONLY a plain, complete, unambiguous request for ONE catalogue fact / action; on ANY doubt it says "no match" and the sentence
// goes to the planner, which understands intent. It never refuses, never ignores and never blocks anything: a no-match is not an answer.
// A pattern must cover the WHOLE sentence (after the wake words and politeness words are removed), so
//   "usne kaha time kya hua hai", "he asked me to open the downloads", "how does the volume work", "kal kitne baje meeting hai",
//   "open notepad and write a letter" never match and go on to the planner. Doubt words (how / why / said / kaise / kyun / kaha / bola /
//   matlab / agar / kal ...) anywhere also mean no match. An app is matched only when the name IS an installed app (exact, or every word of
//   exactly one installed app: IAppIndex via the caller's check); there is NO closed list of apps.
// Steps: (1) normalise (lower case, NFC, nukta and chandrabindu folded, Devanagari digits -> ASCII, '%' -> "percent", apostrophes dropped,
// other punctuation -> space); (2) STT-garble aliases, ONLY unambiguous single-word misspellings ("bje" -> "baje", "battry" -> "battery",
// "वोल्यूम" -> "वॉल्यूम"); (3) strip a leading wake chunk (greeting words + the wake NAME, decided by WakeNameMatcher.IsName only, never
// loosened here), a trailing name, and politeness fillers (please / ji / zara / कृपया ...); (4) NEGATION: any negation word
// (mat / nahi / don't / not / never / मत / नहीं, and "na" / "ना" anywhere but the very end) means NO match: "volume mat badhao" is not
// "volume down", "don't open notepad" opens nothing (decision 2026-12-14: a negated order is never turned into a different act);
// (5) the remaining tokens (at most MaxTokens) are matched against the closed pattern bank.
// Pattern syntax (parsed once): words separated by spaces; "a|b" = one of; "[a|b]" = optional; "_" joins a multi-word alternative
// ("kar_do"); slots {N} = a level 0..100 (digits or number words, 1-2 tokens), {F} = a spoken known-folder name, {A} = 1-3 words that the
// caller's check confirms as ONE installed app (no check = never matches).
using System.Globalization;
using System.Text;
using VAANI.Brain.Actions;
using VAANI.Core.Language;

namespace VAANI.Brain.Reflex;

public enum ReflexIntent
{
    None, Time, Date, Day, Battery, VolumeGet, VolumeSet, VolumeUp, VolumeDown, Mute, Unmute, OpenFolder, OpenApp, UndoSort,
}

/// <summary>What the matcher understood. <see cref="Level"/> for VolumeSet, <see cref="Folder"/> / <see cref="App"/> (the words as said) for the open intents.</summary>
public sealed record ReflexMatch(ReflexIntent Intent, int? Level = null, KnownFolderId? Folder = null, string? App = null)
{
    public static ReflexMatch None { get; } = new(ReflexIntent.None);
    public bool Matched => Intent != ReflexIntent.None;
}

public static class ReflexMatcher
{
    public const int MaxChars = 120;
    /// <summary>Longest sentence (after wake / politeness words) the lane will consider: a longer sentence is a different request.</summary>
    public const int MaxTokens = 10;

    // ---------------------------------------------------------------- normalisation

    /// <summary>Normalises ONE word the way the input is normalised (used for pattern literals and vocabularies).</summary>
    public static string NormToken(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.Normalize(NormalizationForm.FormC).ToLowerInvariant())
        {
            if (ch is '़' or '​' or '‌' or '‍' or '﻿') continue;   // nukta, zero-width
            if (ch == 'ँ') { sb.Append('ं'); continue; }                            // chandrabindu -> anusvara ("पाँच" = "पांच")
            if (ch is '\'' or '’' or '‘' or '`') continue;                          // what's -> whats, don't -> dont
            if (ch >= '०' && ch <= '९') { sb.Append((char)('0' + (ch - '०'))); continue; }   // Devanagari digits
            sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>Tokens of the sentence after normalisation and aliases (before wake / filler stripping). Null for empty or over-long input.</summary>
    public static List<string>? Tokenize(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw) || raw.Length > MaxChars) return null;
        var n = NormToken(raw);
        var sb = new StringBuilder(n.Length + 8);
        foreach (var ch in n)
        {
            if (ch == '%') { sb.Append(" percent "); continue; }
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            if (char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark) sb.Append(ch);
            else sb.Append(' ');
        }
        var list = new List<string>();
        foreach (var t in sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            // a number glued to a word ("50percent") is split; anything else stays one token
            if (Aliases.TryGetValue(t, out var a)) list.AddRange(a);
            else list.Add(t);
        }
        // two-word app names spoken apart ("note pad")
        for (var i = 0; i + 1 < list.Count; i++)
            if (list[i] == "note" && list[i + 1] == "pad") { list[i] = "notepad"; list.RemoveAt(i + 1); }
        return list;
    }

    // STT-garble and spelling aliases: ONE misspelling -> its canonical word(s). Only forms that cannot be another common word.
    private static readonly Dictionary<string, string[]> Aliases = BuildAliases();

    private static Dictionary<string, string[]> BuildAliases()
    {
        var d = new Dictionary<string, string[]>(StringComparer.Ordinal);
        void A(string canonical, params string[] variants) { foreach (var v in variants) d[NormToken(v)] = canonical.Split(' '); }
        // English contractions (apostrophes are already dropped)
        A("what is", "whats", "wats", "wat's");
        A("what", "wat");
        A("it is", "its");
        A("is it", "isit");
        // Hinglish time / battery / volume words as speech-to-text writes them
        A("baje", "bje", "baaje", "bajey", "bajay");
        A("kitne", "kitney", "kitnay", "kitane");
        A("time", "tym", "taim", "tyme");
        A("samay", "samai", "samey");
        A("battery", "battry", "batery", "battary", "bettery", "baitery", "battrey", "batri", "betri", "bettry");
        A("volume", "volum", "valume", "volyum", "vollume", "voloom", "volium", "valyum", "wolume");
        A("awaaz", "awaz", "avaaz", "avaz", "aawaz", "aawaaz", "awaj");
        A("badhao", "badao", "badhaao", "barhao", "bdhao", "badhaon", "badhaao");
        A("badha do", "badhado", "badhaado", "barhado");
        A("ghata do", "ghatado");
        A("kar do", "kardo", "kr do", "krdo", "kar doh");
        A("karo", "kro", "karoo");
        A("khol do", "kholdo", "khol doh");
        A("kholo", "kholoo", "kholdijiye", "khol dijiye");
        A("bata do", "batado");
        A("batao", "btao", "bataao", "bataoo");
        A("bachi", "bachee", "bachii");
        A("kitni", "kitnee");
        A("mute", "myut", "mut");
        A("unmute", "anmute", "unmyut");
        A("notepad", "notpad", "notepade", "notepadd");
        A("calculator", "calculater", "calci", "calc", "calculaor", "calcluator");
        A("downloads", "download", "downlods", "donwloads", "downlod", "dawnload", "dawnloads");
        A("documents", "document", "documants", "docs");
        A("pictures", "picture", "pics");
        A("videos", "video");
        A("settings", "setting", "seting", "setings");
        A("percent", "per cent", "pratishat", "parsent", "persent", "percentage");
        // Devanagari spellings (nukta already folded)
        A("वॉल्यूम", "वोल्यूम", "वाल्यूम", "वॉल्युम", "वोल्युम", "वॉल्यम", "वोलूम");
        A("बैटरी", "बेटरी", "बैट्री", "बेट्री", "बैटरि", "बैटेरी");
        A("प्रतिशत", "परसेंट", "पर्सेंट", "परसेन्ट", "फीसदी");
        A("डाउनलोड्स", "डाउनलोड", "डॉउनलोड");
        A("डॉक्यूमेंट्स", "डॉक्यूमेंट", "डाक्यूमेंट्स", "डॉक्युमेंट्स", "डाक्यूमेंट");
        A("नोटपैड", "नोटपेड", "नोट पैड");
        A("कैलकुलेटर", "कैलक्यूलेटर", "केलकुलेटर");
        A("सेटिंग्स", "सेटिंग", "सेटिंगस");
        return d;
    }

    // ---------------------------------------------------------------- wake / filler / negation

    private static readonly HashSet<string> Greetings = Set("hi", "hii", "hey", "hello", "helo", "ok", "okay", "oye", "arre", "are", "suno", "sunno", "sun",
        "acha", "accha", "achha", "हाय", "हे", "हेलो", "हैलो", "ओके", "अरे", "सुनो", "अच्छा");
    private static readonly HashSet<string> Fillers = Set("please", "plz", "pls", "plis", "ji", "zara", "jara", "jra", "kripya", "kirpya", "yaar",
        "कृपया", "प्लीज", "जी", "जरा", "यार");
    private static readonly HashSet<string> Negations = Set("mat", "mt", "nahi", "nahin", "nhi", "nai", "dont", "not", "never", "cant", "cannot", "doesnt",
        "मत", "नहीं", "नही", "कभी");
    private static readonly HashSet<string> SoftNa = Set("na", "naa", "ना", "न");
    // doubt: a question ABOUT something, reported speech, a condition or another time -> the planner decides, never the fast path
    private static readonly HashSet<string> Doubt = Set("why", "when", "if", "said", "says", "told", "asked", "ask", "should", "would", "might",
        "meaning", "mean", "means", "tomorrow", "yesterday", "kaise", "kaisa", "kaisi", "kyun", "kyon", "kyu", "kab", "agar", "jab", "kaha", "kehta", "kehti",
        "kehte", "bola", "boli", "bole", "matlab", "kal", "parso", "chahiye", "sakte", "sakti", "sakta", "skte", "kisne", "uska", "uski", "usne",
        "unhone", "woh", "wo", "वह", "वो", "कैसे", "क्यों", "कब", "अगर", "जब", "कहा", "बोला", "बोली", "मतलब", "कल", "उसने", "उन्होंने", "चाहिए", "सकते", "सकती");

    private static HashSet<string> Set(params string[] words) => new(words.Select(NormToken), StringComparer.Ordinal);

    /// <summary>The tokens the patterns see: wake chunk, trailing name and fillers removed. Null when nothing is left, the sentence is
    /// negated, or it is too long to be one everyday request.</summary>
    public static List<string>? Core(string? raw)
    {
        var t = Tokenize(raw);
        if (t is null || t.Count == 0) return null;

        // leading wake chunk: greeting words, "wake up", the name (WakeNameMatcher decides), in any order, only at the start
        var i = 0;
        while (i < t.Count)
        {
            if (Greetings.Contains(t[i]) || WakeNameMatcher.IsName(t[i])) { i++; continue; }
            if (t[i] == "wake" && i + 1 < t.Count && t[i + 1] == "up") { i += 2; continue; }
            if (t[i] == NormToken("उठो") || t[i] == "utho") { i++; continue; }
            break;
        }
        var rest = t.Skip(i).ToList();
        // a trailing name ("... Vaani")
        while (rest.Count > 0 && WakeNameMatcher.IsName(rest[^1])) rest.RemoveAt(rest.Count - 1);
        rest.RemoveAll(Fillers.Contains);
        if (rest.Count == 0) return null;

        // negation and doubt: never an act and never a fact answer from this lane (the planner understands the sentence)
        if (rest.Any(Negations.Contains) || rest.Any(Doubt.Contains)) return null;
        if (rest.Count > 1 && SoftNa.Contains(rest[^1])) rest.RemoveAt(rest.Count - 1);   // "volume badhao na" = a soft please
        if (rest.Any(SoftNa.Contains)) return null;                                         // "volume na badhao" = don't
        if (rest.Count > MaxTokens) return null;
        return rest;
    }

    // ---------------------------------------------------------------- pattern bank

    private enum SlotKind { None, Number, Folder, App }

    private sealed record Element(bool Optional, string[][] Alternatives, SlotKind Slot);

    private sealed record Pattern(ReflexIntent Intent, Element[] Elements, string Source);

    private static readonly Pattern[] Bank = BuildBank();

    /// <summary>Number of patterns (for the report / tests).</summary>
    public static int PatternCount => Bank.Length;

    /// <summary>Every literal word the patterns use (tests: must never overlap <see cref="DoubtWords"/> / the negation words).</summary>
    public static IReadOnlyCollection<string> PatternWords =>
        Bank.SelectMany(p => p.Elements).SelectMany(e => e.Alternatives).SelectMany(a => a).ToHashSet(StringComparer.Ordinal);

    /// <summary>The doubt words: any of them anywhere in the sentence sends it to the planner.</summary>
    public static IReadOnlyCollection<string> DoubtWords => Doubt;

    /// <summary>The negation words: any of them anywhere in the sentence sends it to the planner.</summary>
    public static IReadOnlyCollection<string> NegationWords => Negations;

    private static Pattern[] BuildBank()
    {
        var list = new List<Pattern>();
        void P(ReflexIntent intent, params string[] patterns) { foreach (var p in patterns) list.Add(new Pattern(intent, Parse(p), p)); }

        // verbs shared by many patterns
        const string HgDo = "kar_do|karo|kar|kar_dijiye|kijiye|kar_dena|kariye";
        const string HiDo = "कर_दो|करो|कर_दीजिए|कीजिए|कर_दें|करें";
        const string HgOpen = "kholo|khol_do|kholiye|khol_dijiye|kholna|kholiyega|open_karo|open_kar_do|open_kijiye|open_kar_dijiye";
        const string HiOpen = "खोलो|खोल_दो|खोलिए|खोलिये|खोल_दीजिए|खोलें|ओपन_करो|ओपन_कर_दो|ओपन_कीजिए";
        const string HgTell = "batao|bata_do|bataiye|bata_dijiye|bataoge|bataogi|batana|bolo";
        const string HiTell = "बताओ|बता_दो|बताइए|बताइये|बता_दीजिए|बोलो|बताना";

        // ---- time
        P(ReflexIntent.Time,
            "what time is it [now|right_now]", "what is the time [now|right_now]", "what is the current time", "what is time now",
            "[can_you|could_you] tell me the time [now|please]", "[can_you|could_you] tell me the current time", "do you know the time",
            "do you know what time it is", "current time", "time now", "time [now] please",
            "[abhi|abhi_ka] time kya hua|hua_hai|hai|ho_gaya|ho_gaya_hai|ho_raha_hai|hue_hain [abhi]",
            "[abhi] kya time hua|hua_hai|hai|ho_gaya|ho_gaya_hai|ho_raha_hai [abhi]",
            "[abhi] kitne baje|baj [gaye|gye|rahe|hue] [hain|hai|he] [abhi]",
            "[abhi|abhi_ka] samay kya hua|hua_hai|hai|ho_gaya|ho_gaya_hai [abhi]",
            "[abhi] kya samay hua|hua_hai|hai|ho_gaya|ho_gaya_hai [abhi]",
            "[mujhe] [abhi|abhi_ka] time|samay " + HgTell,
            "[अभी|अभी_का] समय|टाइम|वक्त क्या हुआ|हुआ_है|है|हो_गया|हो_गया_है|हुए_हैं [अभी]",
            "[अभी] क्या समय|टाइम|वक्त हुआ|हुआ_है|है|हो_गया|हो_गया_है [अभी]",
            "[अभी] कितने बजे|बज [गए|गये|रहे|हुए] [हैं|है] [अभी]",
            "[मुझे] [अभी|अभी_का] समय|टाइम " + HiTell);

        // ---- date
        P(ReflexIntent.Date,
            "what is the date [today|now]", "what is todays date", "todays date", "what date is it [today]", "which date is it [today]",
            "[can_you|could_you] tell me [the|todays] date", "what is the date of today",
            "aaj kya|kaun_si|konsi|kaunsi|kon_si|kitni date|tareekh|tarikh hai",
            "aaj ki date|tareekh|tarikh kya_hai|" + HgTell, "aaj date|tareekh kya hai", "date|tareekh kya hai [aaj]",
            "[aaj_ki] date|tareekh " + HgTell,
            "आज [की] तारीख|डेट क्या_है|" + HiTell, "आज क्या|कौन_सी|कौनसी|कितनी तारीख|डेट है", "तारीख|डेट क्या है [आज]");

        // ---- day
        P(ReflexIntent.Day,
            "what day is it [today]", "what day is today", "which day is it [today]", "what day of the week is it [today]", "what is the day today",
            "aaj kaun_sa|konsa|kaunsa|kya|kon_sa din|vaar|day hai", "aaj din kya hai",
            "आज कौन_सा|कौनसा|क्या दिन|वार है", "आज दिन क्या है");

        // ---- battery (a fact read from Windows)
        P(ReflexIntent.Battery,
            "how much battery [is|do_i_have|do_we_have|is_there] [left|remaining]", "how much charge [is|do_i_have] [left|remaining]",
            "what is the battery [level|status|percentage|percent]", "what is my battery [level|status|percentage|percent]",
            "battery level|status|percentage|percent", "check [the|my] battery", "how is the battery", "how is my battery",
            "is the battery|laptop|computer|it charging", "is my laptop|battery charging",
            "[abhi] battery kitni [bachi|bachi_hai|hai|baki_hai|baaki_hai|reh_gayi|reh_gayi_hai|rah_gayi|rah_gayi_hai|bachi_hui_hai] [abhi]",
            "[abhi] kitni battery [bachi|bachi_hai|hai|baki_hai|baaki_hai|reh_gayi|reh_gayi_hai] [abhi]",
            "battery kitne percent [hai|bachi|bachi_hai]", "battery check|status|level [karo|kar_do|batao|dekho]", "battery " + HgTell + "|dekho",
            "battery charge ho rahi hai [kya]", "kya battery charge ho rahi hai", "charging ho rahi hai [kya]", "kya charging ho rahi hai",
            "laptop charge ho raha|rahi hai [kya]", "kitna charge [hai|bacha|bacha_hai|baki_hai]", "charge kitna [hai|bacha|bacha_hai]",
            "[अभी] बैटरी कितनी [बची|बची_है|है|बाकी_है|रह_गई|रह_गई_है|बची_हुई_है] [अभी]",
            "[अभी] कितनी बैटरी [बची|बची_है|है|बाकी_है|रह_गई_है]", "बैटरी कितने प्रतिशत [है|बची_है|बची]",
            "बैटरी चेक_करो|चेक_कीजिए|देखो|" + HiTell, "[क्या] बैटरी चार्ज हो रही है [क्या]", "कितना चार्ज [है|बचा|बचा_है|बाकी_है]");

        // ---- volume read
        P(ReflexIntent.VolumeGet,
            "what|whats is the volume [level|now|at|right_now]", "what|whats is the current volume [level|now|right_now]", "what is my volume", "what_s the [current] volume", "volume level", "what volume is it at",
            "[abhi] volume|awaaz kitna|kitni [hai] [abhi]", "volume kya hai", "volume kitne percent [hai|par_hai|pe_hai]",
            "[अभी] वॉल्यूम|आवाज कितना|कितनी [है] [अभी]", "वॉल्यूम क्या है", "वॉल्यूम कितने प्रतिशत [है|पर_है]");

        // ---- volume set
        P(ReflexIntent.VolumeSet,
            "set|put|change|turn|make [the] volume to|at {N} [percent]", "set|make [the] volume {N} [percent]", "volume to|at {N} [percent]",
            "volume {N} [percent]", "[that|so|now|please|just|the] volume to|at {N} [percent]",
            "volume|awaaz [ko] {N} [percent] [par|pe] " + HgDo + "|rakho|rakh_do|set_karo|set_kar_do",
            "वॉल्यूम|आवाज [को] {N} [प्रतिशत] [पर] " + HiDo + "|रखो|रख_दो|सेट_करो|सेट_कर_दो");

        // ---- "undo the sort": the phrase organize_folder itself tells the person (owner QA 2026-12-18); no folder = the newest sort that can still be undone
        P(ReflexIntent.UndoSort,
            "undo|revert [the|my] [last|previous] sort|sorting|organize|organise|organizing|organising|organization [please]", "[the|my] [last|previous] sort|organize|organise undo|revert",
            "[pichhla|pichla|last] sort|organize|organise|chhantna undo|wapas_karo|wapas_kar_do|undo_karo|undo_kar_do");

        // ---- volume up / down
        P(ReflexIntent.VolumeUp,
            "volume up [a_bit|a_little]", "turn [the] volume up [a_bit|a_little]", "turn up the volume [a_bit|a_little]", "turn it up [a_bit|a_little]",
            "increase|raise [the] volume [a_bit|a_little]", "louder", "make it louder", "[thoda|aur|thodi] volume|awaaz [thoda|aur|thodi] badhao|badha_do|badhaiye|badha_dijiye|tez_karo|tez_kar_do|upar_karo|up_karo|up_kar_do|zyada_karo|zyada_kar_do|jyada_karo|oonchi_karo|unchi_karo",
            "[थोड़ा|और|थोड़ी] वॉल्यूम|आवाज [थोड़ा|और|थोड़ी] बढ़ाओ|बढ़ा_दो|बढ़ाइए|बढ़ा_दीजिए|तेज_करो|तेज_कर_दो|ऊंची_करो|ऊपर_करो|ज्यादा_करो");
        P(ReflexIntent.VolumeDown,
            "volume down [a_bit|a_little]", "turn [the] volume down [a_bit|a_little]", "turn down the volume [a_bit|a_little]", "turn it down [a_bit|a_little]",
            "decrease|lower|reduce [the] volume [a_bit|a_little]", "quieter", "softer", "make it quieter|softer",
            "[thoda|aur|thodi] volume|awaaz [thoda|aur|thodi] kam_karo|kam_kar_do|kam_kijiye|kam_kar_dijiye|ghatao|ghata_do|dheere_karo|dheema_karo|dheemi_karo|dheeme_karo|neeche_karo|down_karo|down_kar_do|halki_karo|halka_karo",
            "[थोड़ा|और|थोड़ी] वॉल्यूम|आवाज [थोड़ा|और|थोड़ी] कम_करो|कम_कर_दो|कम_कीजिए|कम_कर_दीजिए|घटाओ|घटा_दो|धीमी_करो|धीमा_करो|धीरे_करो|नीचे_करो");

        // ---- mute / unmute ("awaaz band karo" is NOT here: while Vaani talks it means "stop talking", which belongs to the ears / stop lane)
        P(ReflexIntent.Mute,
            "mute", "mute [the] volume|sound|audio|speaker|speakers|computer|laptop|pc|system|it",
            "mute " + HgDo, "volume|awaaz|sound|speaker|computer|laptop|system [ko] mute " + HgDo, "volume band " + HgDo,
            "म्यूट " + HiDo, "वॉल्यूम|आवाज|साउंड|स्पीकर [को] म्यूट " + HiDo, "वॉल्यूम बंद " + HiDo);
        P(ReflexIntent.Unmute,
            "unmute", "unmute [the] volume|sound|audio|speaker|speakers|computer|laptop|pc|system|it", "turn [the] sound|volume back on",
            "unmute " + HgDo, "volume|awaaz|sound|speaker [ko] unmute " + HgDo,
            "volume|awaaz|sound wapas|vapas|vaapas chalu_karo|chalu_kar_do|on_karo|on_kar_do|lao|le_aao", "volume chalu " + HgDo,
            "अनम्यूट " + HiDo, "वॉल्यूम|आवाज [को] अनम्यूट " + HiDo, "वॉल्यूम|आवाज वापस चालू_करो|चालू_कर_दो|लाओ", "वॉल्यूम चालू " + HiDo);

        // ---- open a known folder ("show the desktop" alone is Win+D, so "show" needs the word folder)
        P(ReflexIntent.OpenFolder,
            "open|open_up [the|my] {F} [folder]", "go|take_me to [the|my] {F} [folder]", "show [me] [the|my] {F} folder",
            "[mera|meri|mere] {F} [folder] [ko] " + HgOpen, "[mera|meri|mere] {F} folder [ko] dikhao|dikha_do|dikhaiye",
            "[मेरा|मेरी|मेरे] {F} [फोल्डर] [को] " + HiOpen, "[मेरा|मेरी|मेरे] {F} फोल्डर [को] दिखाओ|दिखा_दो|दिखाइए");

        // ---- open an installed app: OPEN verbs only ("chalao" / "start" / "run" can mean "play" or "run a command": the planner decides)
        P(ReflexIntent.OpenApp,
            "open|open_up|launch [the] {A} [app|application]",
            "{A} [app|application] [ko] " + HgOpen + "|launch_karo|launch_kar_do",
            "{A} [ऐप|एप|एप्लिकेशन] [को] " + HiOpen);

        return list.ToArray();
    }

    private static Element[] Parse(string pattern)
    {
        var elements = new List<Element>();
        foreach (var raw in pattern.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            var optional = raw.StartsWith('[') && raw.EndsWith(']');
            var body = optional ? raw[1..^1] : raw;
            var slot = body switch { "{N}" => SlotKind.Number, "{F}" => SlotKind.Folder, "{A}" => SlotKind.App, _ => SlotKind.None };
            var alts = slot != SlotKind.None ? Array.Empty<string[]>()
                : body.Split('|').Select(a => a.Split('_').Select(NormToken).ToArray()).ToArray();
            elements.Add(new Element(optional, alts, slot));
        }
        return elements.ToArray();
    }

    // ---------------------------------------------------------------- vocabularies of the slots

    private static readonly (string[] Words, KnownFolderId Id)[] FolderWords =
    {
        (new[] { "downloads", "डाउनलोड्स" }, KnownFolderId.Downloads),
        (new[] { "documents", "my_documents", "दस्तावेज", "दस्तावेजों", "डॉक्यूमेंट्स" }, KnownFolderId.Documents),
        (new[] { "desktop", "डेस्कटॉप", "डेस्कटाप" }, KnownFolderId.Desktop),
        (new[] { "pictures", "पिक्चर्स", "पिक्चर", "तस्वीरें", "तस्वीरों" }, KnownFolderId.Pictures),
        (new[] { "music", "म्यूजिक", "म्यूज़िक", "संगीत" }, KnownFolderId.Music),
        (new[] { "videos", "वीडियो", "वीडियोज", "वीडियोस" }, KnownFolderId.Videos),
    };

    private static readonly Dictionary<string, KnownFolderId> FolderIndex = Index(FolderWords);

    private static Dictionary<string, T> Index<T>((string[] Words, T Id)[] table)
    {
        var d = new Dictionary<string, T>(StringComparer.Ordinal);
        foreach (var (words, id) in table)
            foreach (var w in words) d[string.Join(' ', w.Split('_').Select(NormToken))] = id;
        return d;
    }

    // ---------------------------------------------------------------- matching

    /// <summary>Matches a whole sentence. NoMatch for anything that is not one of the patterns, end to end. <paramref name="isSureApp"/> says
    /// whether some words name exactly one installed app (null = app opening is never matched here).</summary>
    public static ReflexMatch Match(string? sentence, Func<string, bool>? isSureApp = null)
    {
        var core = Core(sentence);
        if (core is null) return ReflexMatch.None;
        foreach (var p in Bank)
        {
            var caps = new Captures { IsSureApp = isSureApp };
            if (MatchAt(p.Elements, 0, core, 0, caps))
                return new ReflexMatch(p.Intent, caps.Level, caps.Folder, caps.App);
        }
        return ReflexMatch.None;
    }

    private sealed class Captures
    {
        public int? Level;
        public KnownFolderId? Folder;
        public string? App;
        public Func<string, bool>? IsSureApp;
    }

    private static bool MatchAt(Element[] els, int ei, List<string> toks, int ti, Captures caps)
    {
        if (ei == els.Length) return ti == toks.Count;
        var e = els[ei];
        if (e.Slot != SlotKind.None)
        {
            for (var len = 1; len <= 3 && ti + len <= toks.Count; len++)
            {
                var piece = toks.GetRange(ti, len);
                var saved = (caps.Level, caps.Folder, caps.App);
                if (TrySlot(e.Slot, piece, caps) && MatchAt(els, ei + 1, toks, ti + len, caps)) return true;
                (caps.Level, caps.Folder, caps.App) = saved;
            }
            return e.Optional && MatchAt(els, ei + 1, toks, ti, caps);
        }
        foreach (var alt in e.Alternatives)
        {
            if (ti + alt.Length > toks.Count) continue;
            var ok = true;
            for (var k = 0; k < alt.Length; k++) if (toks[ti + k] != alt[k]) { ok = false; break; }
            if (ok && MatchAt(els, ei + 1, toks, ti + alt.Length, caps)) return true;
        }
        return e.Optional && MatchAt(els, ei + 1, toks, ti, caps);
    }

    private static bool TrySlot(SlotKind kind, List<string> piece, Captures caps)
    {
        switch (kind)
        {
            case SlotKind.Number:
                if (piece.Count > 2 || !NumberWords.TryParseLevel(piece, out var n)) return false;
                caps.Level = n; return true;
            case SlotKind.Folder:
                if (!FolderIndex.TryGetValue(string.Join(' ', piece), out var f)) return false;
                caps.Folder = f; return true;
            case SlotKind.App:
                var name = string.Join(' ', piece);
                // a known-folder word, a number or a filler is never an app name here
                if (FolderIndex.ContainsKey(name) || piece.Any(w => w.All(char.IsDigit))) return false;
                bool sure;
                try { sure = caps.IsSureApp is { } check && check(name); } catch (Exception) { sure = false; }
                if (!sure) return false;
                caps.App = name; return true;
            default:
                return false;
        }
    }
}
