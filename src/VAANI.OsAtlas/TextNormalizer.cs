// Text folding for the atlas inverted index: English, Hindi (Devanagari) and Hinglish (Roman Hindi). The SAME function runs on the intents at
// index time and on the person's sentence at query time, so spelling variants meet on one key:
//   - Unicode NFKC, lower case, invisible characters (zero-width, bidi marks) removed, punctuation -> space;
//   - Devanagari: nukta dropped (ज़ -> ज), chandrabindu -> anusvara, the full stop "।" is punctuation;
//   - Roman Hindi: long vowels folded (aa -> a, ee/ii -> i, oo -> u), w -> v, ph -> f, q -> k, z -> j, doubled consonants single
//     ("internet", "intarnet" stay distinct; "dikhaao" = "dikhao", "khulo" = "kholo" do NOT meet: no guessing beyond spelling);
//   - a small stop-word list per language (particles that carry no topic: "kya", "hai", "the", "मेरा");
//   - a few cross-script synonyms for technical words people say in any language ("वाईफाई" = "wifi", "इंटरनेट" = "internet").
using System.Globalization;
using System.Text;

namespace VAANI.OsAtlas;

public static class TextNormalizer
{
    private static readonly string[] StopWords =
    [
        // English
        "a", "an", "the", "my", "me", "i", "is", "are", "am", "to", "of", "for", "in", "at", "please", "pls", "plz", "can", "could", "you", "your",
        "do", "does", "did", "it", "this", "that", "with", "and", "or", "be", "will", "would", "kindly", "just", "now", "some", "any", "what", "which",
        "tell", "let", "know", "want", "need", "should", "there", "here", "from", "by", "up",
        // Hinglish (after folding)
        "kya", "hai", "hain", "ha", "ka", "ki", "ke", "ko", "mera", "meri", "mere", "muje", "mujhe", "kar", "karo", "kardo", "karna", "karni", "do", "de", "dena",
        "jara", "bhi", "ye", "yeh", "vo", "voh", "ho", "se", "me", "mein", "men", "par", "pe", "to", "toh", "na", "ap", "aap", "apna", "apni", "apne", "hun", "hu",
        "raha", "rahi", "rahe", "tha", "thi", "kuch", "sab", "bas", "abhi", "please", "bata", "batao", "bataiye", "batana", "kaun", "kon", "sa", "si",
        // Hindi
        "क्या", "है", "हैं", "का", "की", "के", "को", "मेरा", "मेरी", "मेरे", "मुझे", "कर", "करो", "करें", "करना", "दो", "दें", "देना", "जरा", "भी", "यह", "ये",
        "वह", "वो", "हो", "से", "में", "पर", "तो", "ना", "आप", "अपना", "अपनी", "अपने", "हूँ", "हूं", "रहा", "रही", "था", "थी", "कुछ", "सब", "बस", "अभी",
        "बताओ", "बताइए", "बता", "बताना", "कृपया", "कौन", "सा", "सी",
    ];

    private static readonly HashSet<string> Stop = new(StopWords.Select(w => FoldToken(w)), StringComparer.Ordinal);

    private static readonly (string From, string To)[] SynonymPairs =
    {
        ("वाईफाई", "wifi"), ("वाइफाइ", "wifi"), ("वायफाय", "wifi"), ("vaifai", "wifi"), ("wlan", "wifi"),
        ("इंटरनेट", "internet"), ("नेट", "net"), ("आईपी", "ip"), ("ipaddress", "ip"), ("डीएनएस", "dns"), ("पिंग", "ping"),
        ("बैटरी", "battery"), ("बेटरी", "battery"), ("betri", "battery"), ("baitri", "battery"),
        ("वॉल्यूम", "volume"), ("वोल्यूम", "volume"), ("आवाज", "avaj"), ("awaz", "avaj"), ("awaaz", "avaj"), ("avaaz", "avaj"),
        ("कंप्यूटर", "computer"), ("कम्प्यूटर", "computer"), ("लैपटॉप", "laptop"), ("पीसी", "pc"),
        ("डिस्क", "disk"), ("ड्राइव", "drive"), ("मेमोरी", "memory"), ("रैम", "ram"), ("सीपीयू", "cpu"), ("प्रोसेसर", "processor"),
        ("सर्विस", "service"), ("सर्विसेज", "service"), ("services", "service"), ("प्रोसेस", "process"), ("processes", "process"),
        ("अपडेट", "update"), ("updates", "update"), ("ड्राइवर", "driver"), ("drivers", "driver"), ("लॉग", "log"), ("logs", "log"),
        ("एरर", "error"), ("errors", "error"), ("ऐप", "app"), ("एप", "app"), ("apps", "app"), ("application", "app"), ("applications", "app"),
        ("स्क्रीन", "screen"), ("ब्लूटूथ", "bluetooth"), ("स्पीकर", "speaker"), ("speakers", "speaker"), ("साउंड", "sound"),
        ("फाइल", "file"), ("फाइलें", "file"), ("files", "file"), ("फोल्डर", "folder"), ("folders", "folder"), ("पोर्ट", "port"), ("ports", "port"),
        ("networks", "network"), ("नेटवर्क", "network"), ("adapters", "adapter"), ("अडैप्टर", "adapter"), ("एडॉप्टर", "adapter"),
        ("रीस्टार्ट", "restart"), ("शटडाउन", "shutdown"), ("लॉक", "lock"), ("स्लीप", "sleep"),
    };

    // keys and values in their folded form (the lookup runs on folded tokens)
    private static readonly Dictionary<string, string> Synonyms = BuildSynonyms();

    private static Dictionary<string, string> BuildSynonyms()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (from, to) in SynonymPairs) d[FoldToken(from.ToLowerInvariant())] = FoldToken(to);
        return d;
    }

    /// <summary>Folds one text to its comparison form (tokens joined by single spaces, stop words kept). Never throws; null = "".</summary>
    public static string Fold(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        string s;
        try { s = text.Normalize(NormalizationForm.FormKC); } catch (ArgumentException) { s = text; }
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s.ToLowerInvariant())
        {
            if (IsInvisible(ch)) continue;
            if (ch == (char)0x093C) continue;                                // nukta
            if (ch == (char)0x0901) { sb.Append((char)0x0902); continue; }   // chandrabindu -> anusvara
            if (ch == '-' || ch == '_' ) { sb.Append(' '); continue; }
            var cat = CharUnicodeInfo.GetUnicodeCategory(ch);
            var keep = char.IsLetterOrDigit(ch) || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            sb.Append(keep ? ch : ' ');
        }
        var tokens = sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(FoldToken);
        return string.Join(' ', tokens.Where(t => t.Length > 0));
    }

    /// <summary>The topic tokens of a text: folded, synonyms applied, stop words removed, distinct, in order.</summary>
    public static IReadOnlyList<string> Tokens(string? text)
    {
        var folded = Fold(text);
        if (folded.Length == 0) return Array.Empty<string>();
        var list = new List<string>();
        var parts = folded.Split(' ');
        for (var i = 0; i < parts.Length; i++)
        {
            var t = parts[i];
            // "wi fi" / "वाई फाई" said as two words
            if ((t == "wi" || t == "वाई") && i + 1 < parts.Length && (parts[i + 1] == "fi" || parts[i + 1] == "फाई")) { t = FoldToken("wifi"); i++; }
            if (Synonyms.TryGetValue(t, out var syn)) t = syn;
            if (Stop.Contains(t) || t.Length == 0) continue;
            if (!list.Contains(t)) list.Add(t);
        }
        return list;
    }

    /// <summary>Roman-Hindi spelling fold for a Latin token; Devanagari / digits pass unchanged.</summary>
    public static string FoldToken(string t)
    {
        // short words keep their spelling ("off" must not become "of")
        if (t.Length <= 3 || !t.All(c => c is >= 'a' and <= 'z')) return t;
        var sb = new StringBuilder(t.Length);
        for (var i = 0; i < t.Length; i++)
        {
            var c = t[i];
            var n = i + 1 < t.Length ? t[i + 1] : '\0';
            if (c == 'p' && n == 'h') { sb.Append('f'); i++; continue; }
            if (c == 'c' && n == 'k') { sb.Append('k'); i++; continue; }
            if ((c == 'a' && n == 'a') || (c == 'e' && n == 'e') || (c == 'i' && n == 'i') || (c == 'o' && n == 'o'))
            {
                sb.Append(c == 'e' ? 'i' : c == 'o' ? 'u' : c);
                i++;
                continue;
            }
            var m = c switch { 'w' => 'v', 'q' => 'k', 'z' => 'j', _ => c };
            if (sb.Length > 0 && sb[^1] == m && !"aeiou".Contains(m)) continue;   // doubled consonant
            sb.Append(m);
        }
        return sb.ToString();
    }

    /// <summary>Zero-width, bidi controls, BOM, soft hyphen: removed before matching (and REFUSED in command values, see CommandBuilder).</summary>
    public static bool IsInvisible(char c) => c is (char)0x200B or (char)0x200C or (char)0x200D or (char)0x200E or (char)0x200F or (char)0x2060 or (char)0xFEFF or (char)0x00AD
        || (c >= (char)0x202A && c <= (char)0x202E) || (c >= (char)0x2066 && c <= (char)0x2069);

    public static bool HasDevanagari(string? s) => s is not null && s.Any(c => c >= (char)0x0900 && c <= (char)0x097F);
    public static bool IsLatinText(string? s) => s is not null && s.Any(char.IsLetter) && !s.Any(c => char.IsLetter(c) && c > (char)0x024F);
}
