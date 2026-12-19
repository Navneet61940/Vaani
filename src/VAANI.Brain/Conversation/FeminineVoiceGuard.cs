// Vaani is a woman: in Hindi and Hinglish she ALWAYS speaks of herself in the feminine first person ("kar dungi", "karungi", "rahi hoon", "samajh gayi",
// "सकती हूँ"), never "kar dunga / karunga / raha hoon / gaya / सकता हूँ" (owner rule 2026-12-13). The prompt asks the model for it; this deterministic
// post-filter repairs what the model still gets wrong, BEFORE the reply is shown or spoken.
//
// What it changes - ONLY first-person masculine verb forms whose subject is Vaani herself:
//   1. a first-person future ("-unga" / "-oonga", "-ूँगा" / "-ऊँगा"): always first person singular, so always Vaani in her own sentence;
//   2. a masculine participle chain that ends in the first-person copula "hoon / hun / हूँ" ("raha hoon", "sakta hoon", "गया हूँ");
//   3. after the subject "main / मैं" (not "maine / मैंने", whose verb agrees with the object) the masculine participles of the same clause and a
//      "tha / था" that follows them ("main samajh gaya", "main soch raha tha", "मैं कर सकता था").
// What it never touches: quoted speech ("...", “...”, «...»), code blocks and `code`, URLs, file names and paths, English, text about other people
// ("woh karega", "aap kar sakte hain", "mera bhai gaya"), the person addressed ("aap thak gaye honge", "tu kya kar raha hai").
// When it is unsure (a reported-speech marker such as "ne kaha" / "bola ki" / "said", or another subject in the same clause as "main") it leaves the
// sentence as it is and counts it as unsure. Idempotent: a feminine form is never matched again. The log gets counts only (no text).
using System.Text;
using System.Text.RegularExpressions;

namespace VAANI.Brain.Conversation;

/// <summary>Result of one pass: the text, how many forms were changed, how many sentences were left alone because the subject was unclear.</summary>
public sealed record FeminineVoiceResult(string Text, int Fixed, int Unsure);

public static class FeminineVoiceGuard
{
    private const RegexOptions Opt = RegexOptions.CultureInvariant | RegexOptions.IgnoreCase;
    private static readonly TimeSpan Limit = TimeSpan.FromMilliseconds(250);

    // ---- protected regions (never changed) ----
    private static readonly Regex Protected = new(
        "```[\\s\\S]*?```"                                   // code block
        + "|`[^`\\r\\n]*`"                                   // inline code
        + "|\"[^\"\\r\\n]*\"|“[^”\\r\\n]*”|«[^»\\r\\n]*»|„[^“”\\r\\n]*[“”]"   // quoted speech
        + "|\\b(?:https?|ftp)://\\S+|\\bwww\\.\\S+"           // URLs
        + "|[A-Za-z]:\\\\\\S*|(?:\\.{0,2}/)?[\\w.-]+/[\\w./-]+" // paths
        + "|\\b[\\w-]+\\.(?:txt|md|pdf|docx?|xlsx?|pptx?|csv|json|html?|css|js|mjs|ts|tsx|jsx|py|cs|png|jpe?g|svg|wav|mp3|zip|exe|log)\\b", // file names
        Opt, Limit);

    // ---- Roman (Hinglish) ----
    /// <summary>Masculine participles / adjectives a speaker uses of herself, with the feminine form. Keys lower case.</summary>
    private static readonly Dictionary<string, string> RomanParticiples = BuildRoman();
    private static Dictionary<string, string> BuildRoman()
    {
        var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["raha"] = "rahi", ["rha"] = "rhi", ["gaya"] = "gayi", ["gya"] = "gyi", ["hua"] = "hui", ["aaya"] = "aayi", ["aya"] = "ayi",
            ["laga"] = "lagi", ["mila"] = "mili", ["thaka"] = "thaki", ["ruka"] = "ruki", ["baitha"] = "baithi", ["pahuncha"] = "pahunchi",
            ["pahucha"] = "pahuchi", ["samjha"] = "samjhi", ["socha"] = "sochi", ["chala"] = "chali", ["khada"] = "khadi", ["taiyaar"] = "taiyaar",
            ["akela"] = "akeli", ["achha"] = "achhi", ["accha"] = "acchi", ["acha"] = "achi", ["bura"] = "buri", ["pagal"] = "pagal",
            ["khush"] = "khush", ["sharminda"] = "sharminda", ["thakela"] = "thakeli",
        };
        // habitual / ability / wish participles: every "-ta" form of these stems (never a stem whose "-ta" is another word: "pa" -> "pata", "jan" -> "janta")
        foreach (var stem in new[] { "kar", "sak", "chah", "bol", "soch", "jaan", "samajh", "samjh", "de", "le", "dekh", "sun", "likh", "padh", "parh",
                     "chal", "aa", "ja", "ho", "mil", "bhej", "puchh", "pooch", "bata", "sikha", "sikh", "reh", "rah", "kah", "keh", "maan", "paa", "lag",
                     "rakh", "bana", "dhundh", "dhoondh", "khol", "band", "chala", "suna", "dikha", "samjha", "padha", "bula", "bhool", "bhul", "jod", "badal" })
            d[stem + "ta"] = stem + "ti";
        return d;
    }

    // a word followed (through further participles / "nahi") by the first-person copula
    private static readonly Regex RomanFuture = new(@"(?<![\p{L}\p{M}'])([a-z]{1,12}?)(unga|oonga|ūnga)(?![\p{L}\p{M}])", Opt, Limit);
    private static readonly Regex RomanWord = new(@"[A-Za-z]+", RegexOptions.CultureInvariant, Limit);
    private static readonly HashSet<string> RomanCopula = new(StringComparer.OrdinalIgnoreCase) { "hoon", "hun", "hu", "hoo", "hoo'n" };
    private static readonly HashSet<string> RomanFeminineAux = new(StringComparer.OrdinalIgnoreCase)
        { "paayi", "payi", "paai", "pai", "saki", "sakti", "rahi", "rhi", "gayi", "gyi", "chuki", "thi", "hui", "lagi", "di", "li", "baithi", "padi", "uthi" };
    private static readonly HashSet<string> RomanPast = new(StringComparer.OrdinalIgnoreCase) { "tha" };
    private static readonly HashSet<string> RomanLinkers = new(StringComparer.OrdinalIgnoreCase) { "nahi", "nahin", "na", "bhi", "to", "toh", "hi", "abhi", "sach", "mein", "sirf" };
    private static readonly HashSet<string> RomanSubject = new(StringComparer.OrdinalIgnoreCase) { "main", "mai", "mein", "mujh" };
    private static readonly HashSet<string> RomanClauseEnd = new(StringComparer.OrdinalIgnoreCase)
        { "ki", "kyunki", "kyonki", "lekin", "magar", "par", "aur", "jab", "agar", "jo", "jaise", "taaki", "phir", "fir", "but", "and", "because" };
    private static readonly HashSet<string> RomanOtherSubject = new(StringComparer.OrdinalIgnoreCase)
        { "woh", "wo", "vo", "voh", "yeh", "ye", "aap", "tum", "tu", "unhone", "usne", "inhone", "isne", "bhai", "bhaiya", "papa", "mummy", "dost", "he", "she", "they", "aapne", "tumne" };
    // words after "main" that show it is the English adjective ("the main problem")
    private static readonly HashSet<string> EnglishAfterMain = new(StringComparer.OrdinalIgnoreCase)
        { "problem", "reason", "point", "idea", "page", "menu", "file", "screen", "window", "road", "gate", "door", "thing", "part", "issue", "goal", "task", "feature", "branch", "function", "method", "course", "character", "story" };
    private static readonly Regex ReportedSpeech = new(
        @"(?<![\p{L}\p{M}])(?:ne\s+(?:kaha|bola|bataya|likha|poocha|pucha)|bola\s+ki|boli\s+ki|kaha\s+ki|kehta\s+hai|kahta\s+hai|kehti\s+hai|keh\s+raha|bol\s+raha|said|says|told|ने\s+(?:कहा|बोला|बताया|लिखा|पूछा)|बोला\s+कि|कहा\s+कि|कहता\s+है|कहती\s+है)(?![\p{L}\p{M}])",
        Opt, Limit);
    // English future words that end in "unga" and are not Hindi
    private static readonly HashSet<string> NotHindiFuture = new(StringComparer.OrdinalIgnoreCase) { "bunga", "chunga", "tunga", "kunga", "junga", "punga" };

    // ---- Devanagari ----
    private static readonly Dictionary<string, string> DevParticiples = BuildDev();
    private static Dictionary<string, string> BuildDev()
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["रहा"] = "रही", ["गया"] = "गई", ["हुआ"] = "हुई", ["आया"] = "आई", ["लगा"] = "लगी", ["मिला"] = "मिली", ["थका"] = "थकी", ["रुका"] = "रुकी",
            ["बैठा"] = "बैठी", ["पहुँचा"] = "पहुँची", ["पहुंचा"] = "पहुंची", ["समझा"] = "समझी", ["सोचा"] = "सोची", ["चला"] = "चली", ["खड़ा"] = "खड़ी",
            ["अकेला"] = "अकेली", ["अच्छा"] = "अच्छी", ["बुरा"] = "बुरी", ["शर्मिंदा"] = "शर्मिंदा", ["तैयार"] = "तैयार",
        };
        foreach (var stem in new[] { "कर", "सक", "चाह", "बोल", "सोच", "जान", "समझ", "दे", "ले", "देख", "सुन", "लिख", "पढ़", "चल", "आ", "जा", "हो", "मिल", "भेज",
                     "पूछ", "बता", "सिखा", "सीख", "रह", "कह", "मान", "पा", "लग", "रख", "बना", "ढूँढ", "ढूंढ", "खोल", "दिखा", "सुना", "समझा", "बुला", "भूल", "बदल" })
            d[stem + "ता"] = stem + "ती";
        return d;
    }

    private static readonly Regex DevFuture = new(@"(?<=[\p{L}\p{M}])(ूँ|ूं|ऊँ|ऊं)गा(?![\p{L}\p{M}])", RegexOptions.CultureInvariant, Limit);
    private static readonly Regex DevWord = new(@"[\p{L}\p{M}]+", RegexOptions.CultureInvariant, Limit);
    private static readonly HashSet<string> DevCopula = new(StringComparer.Ordinal) { "हूँ", "हूं", "हु", "हुँ" };
    private static readonly HashSet<string> DevFeminineAux = new(StringComparer.Ordinal) { "पाई", "पायी", "सकी", "सकती", "रही", "गई", "गयी", "चुकी", "थी", "हुई", "लगी", "दी", "ली", "बैठी", "पड़ी", "उठी" };
    private static readonly HashSet<string> DevLinkers = new(StringComparer.Ordinal) { "नहीं", "न", "भी", "तो", "ही", "अभी", "सिर्फ़", "सिर्फ" };
    private static readonly HashSet<string> DevClauseEnd = new(StringComparer.Ordinal) { "कि", "क्योंकि", "लेकिन", "मगर", "पर", "और", "जब", "अगर", "जो", "जैसे", "ताकि", "फिर" };
    private static readonly HashSet<string> DevOtherSubject = new(StringComparer.Ordinal)
        { "वह", "वो", "यह", "ये", "आप", "तुम", "तू", "उन्होंने", "उसने", "इन्होंने", "इसने", "भाई", "भैया", "पापा", "मम्मी", "दोस्त", "आपने", "तुमने" };

    /// <summary>Repairs the reply and logs voice.gender_fixed / voice.gender_unsure (counts only, never text). Never throws: on any fault the text is returned unchanged.</summary>
    public static string ApplyAndLog(string? text)
    {
        if (string.IsNullOrEmpty(text)) return text ?? string.Empty;
        FeminineVoiceResult r;
        try { r = Apply(text); }
        catch (Exception) { return text; }
        if (r.Fixed > 0) VAANI.Diagnostics.VaaniLog.Info("voice.gender_fixed", new { count = r.Fixed });
        if (r.Unsure > 0) VAANI.Diagnostics.VaaniLog.Info("voice.gender_unsure", new { count = r.Unsure });
        return r.Text;
    }

    /// <summary>The pure pass (no logging).</summary>
    public static FeminineVoiceResult Apply(string? text)
    {
        if (string.IsNullOrEmpty(text)) return new(text ?? string.Empty, 0, 0);
        var sb = new StringBuilder(text.Length);
        int fixedCount = 0, unsure = 0, at = 0;
        foreach (Match m in Protected.Matches(text))
        {
            if (m.Index > at) Segment(text[at..m.Index], sb, ref fixedCount, ref unsure);
            sb.Append(m.Value);
            at = m.Index + m.Length;
        }
        if (at < text.Length) Segment(text[at..], sb, ref fixedCount, ref unsure);
        return new(sb.ToString(), fixedCount, unsure);
    }

    /// <summary>How many first-person masculine forms the text has outside protected regions (0 = clean). Used by the fixed-line scan test.</summary>
    public static int CountMasculineFirstPerson(string? text)
    {
        var r = Apply(text);
        return r.Fixed;
    }

    // one unprotected piece: split into sentences (the end mark stays with its sentence)
    private static void Segment(string piece, StringBuilder sb, ref int fixedCount, ref int unsure)
    {
        int start = 0;
        for (int i = 0; i < piece.Length; i++)
        {
            var c = piece[i];
            if (c is '.' or '!' or '?' or '।' or '\n' or ';')
            {
                sb.Append(Sentence(piece[start..(i + 1)], ref fixedCount, ref unsure));
                start = i + 1;
            }
        }
        if (start < piece.Length) sb.Append(Sentence(piece[start..], ref fixedCount, ref unsure));
    }

    private static string Sentence(string s, ref int fixedCount, ref int unsure)
    {
        if (s.Length == 0) return s;
        var hasDev = s.Any(ch => ch >= 'ऀ' && ch <= 'ॿ');
        var hasLat = s.Any(ch => ch is >= 'a' and <= 'z' or >= 'A' and <= 'Z');
        if (!hasDev && !hasLat) return s;

        // certain = the form itself is first person (-unga, chain + hoon); clause = masculine forms after the subject "main" (blocked when another
        // subject shares the clause). Reported speech blocks both: the sentence is then left exactly as it is.
        var certain = new List<(int Index, int Length, string With)>();
        var clause = new List<(int Index, int Length, string With)>();
        var blocked = (hasLat && RomanEdits(s, certain, clause)) | (hasDev && DevEdits(s, certain, clause));
        if (certain.Count == 0 && clause.Count == 0) { if (blocked) unsure++; return s; }
        if (ReportedSpeech.IsMatch(s)) { unsure++; return s; }
        if (blocked) unsure++;
        var edits = certain.Concat(clause).ToList();

        var sb = new StringBuilder(s);
        foreach (var e in edits.GroupBy(e => e.Index).Select(g => g.First()).OrderByDescending(e => e.Index))
        {
            sb.Remove(e.Index, e.Length).Insert(e.Index, e.With);
            fixedCount++;
        }
        return sb.ToString();
    }

    private sealed record Tok(int Index, string Text);

    // returns true when a clause was left alone (main + another subject in the same clause with masculine forms)
    private static bool RomanEdits(string s, List<(int, int, string)> edits, List<(int, int, string)> clauseEdits)
    {
        var words = RomanWord.Matches(s).Select(m => new Tok(m.Index, m.Value)).ToList();
        if (words.Count == 0) return false;
        var flag = false;

        // 1. first-person future (-unga / -oonga): only in a sentence that reads as Hindi / Hinglish
        if (LooksHinglish(words))
        {
            foreach (var w in words)
            {
                var m = RomanFuture.Match(w.Text);
                if (!m.Success || m.Index != 0 || m.Length != w.Text.Length || w.Text.Length < 4 || NotHindiFuture.Contains(w.Text)) continue;
                var suffix = m.Groups[2].Value;
                var fem = suffix.ToLowerInvariant() switch { "oonga" => "oongi", "ūnga" => "ūngi", _ => "ungi" };
                edits.Add((w.Index + m.Groups[2].Index, suffix.Length, MatchCase(suffix, fem)));
            }
        }

        // 2. participle chain + copula "hoon": the chain right before the copula
        for (int i = 0; i < words.Count; i++)
        {
            if (!RomanCopula.Contains(words[i].Text)) continue;
            for (int j = i - 1; j >= 0; j--)
            {
                var w = words[j].Text;
                if (RomanLinkers.Contains(w)) continue;
                if (RomanParticiples.TryGetValue(w, out var f)) { if (!string.Equals(f, w, StringComparison.OrdinalIgnoreCase)) edits.Add((words[j].Index, w.Length, MatchCase(w, f))); continue; }
                break;
            }
        }

        // 3. subject "main" + the masculine forms of its clause (+ "tha" right after them)
        for (int i = 0; i < words.Count; i++)
        {
            if (!RomanSubject.Contains(words[i].Text) || words[i].Text.Equals("mujh", StringComparison.OrdinalIgnoreCase)) continue;
            if (words[i].Text.Equals("mein", StringComparison.OrdinalIgnoreCase) && i > 0) continue;   // "ghar mein" = in; only a sentence-initial "mein" may be "I"
            if (i + 1 < words.Count && EnglishAfterMain.Contains(words[i + 1].Text)) continue;
            var clause = new List<Tok>();
            var otherSubject = false;
            for (int j = i + 1; j < words.Count; j++)
            {
                if (RomanClauseEnd.Contains(words[j].Text) || Punct(s, words[j - 1], words[j])) break;
                if (RomanOtherSubject.Contains(words[j].Text)) otherSubject = true;
                clause.Add(words[j]);
            }
            var found = new List<(int, int, string)>();
            for (int k = 0; k < clause.Count; k++)
            {
                var w = clause[k].Text;
                if (RomanParticiples.TryGetValue(w, out var f) && !string.Equals(f, w, StringComparison.OrdinalIgnoreCase))
                {
                    if (k + 1 < clause.Count && RomanFeminineAux.Contains(clause[k + 1].Text)) continue;   // a stem before a feminine helper ("pata laga paayi"): already feminine
                    found.Add((clause[k].Index, w.Length, MatchCase(w, f)));
                    if (k + 1 < clause.Count && RomanPast.Contains(clause[k + 1].Text)) found.Add((clause[k + 1].Index, clause[k + 1].Text.Length, MatchCase(clause[k + 1].Text, "thi")));
                }
            }
            if (found.Count == 0) continue;
            if (otherSubject) { flag = true; continue; }
            clauseEdits.AddRange(found);
        }
        return flag;
    }

    private static bool DevEdits(string s, List<(int, int, string)> edits, List<(int, int, string)> clauseEdits)
    {
        var flag = false;
        // 1. first-person future -ूँगा / -ऊँगा
        foreach (Match m in DevFuture.Matches(s))
            edits.Add((m.Index + m.Length - 1, 1, "ी"));   // गा -> गी : replace the final ा with ी

        var words = DevWord.Matches(s).Select(m => new Tok(m.Index, m.Value)).Where(t => t.Text.Any(ch => ch >= 'ऀ' && ch <= 'ॿ')).ToList();
        // 2. chain + हूँ
        for (int i = 0; i < words.Count; i++)
        {
            if (!DevCopula.Contains(words[i].Text)) continue;
            for (int j = i - 1; j >= 0; j--)
            {
                var w = words[j].Text;
                if (DevLinkers.Contains(w)) continue;
                if (DevParticiples.TryGetValue(w, out var f)) { if (f != w) edits.Add((words[j].Index, w.Length, f)); continue; }
                break;
            }
        }
        // 3. मैं + clause
        for (int i = 0; i < words.Count; i++)
        {
            if (words[i].Text != "मैं" && words[i].Text != "मै") continue;
            var clause = new List<Tok>();
            var other = false;
            for (int j = i + 1; j < words.Count; j++)
            {
                if (DevClauseEnd.Contains(words[j].Text) || Punct(s, words[j - 1], words[j])) break;
                if (DevOtherSubject.Contains(words[j].Text)) other = true;
                clause.Add(words[j]);
            }
            var found = new List<(int, int, string)>();
            for (int k = 0; k < clause.Count; k++)
            {
                if (DevParticiples.TryGetValue(clause[k].Text, out var f) && f != clause[k].Text)
                {
                    if (k + 1 < clause.Count && DevFeminineAux.Contains(clause[k + 1].Text)) continue;   // "पता लगा पाई": a stem before a feminine helper
                    found.Add((clause[k].Index, clause[k].Text.Length, f));
                    if (k + 1 < clause.Count && clause[k + 1].Text == "था") found.Add((clause[k + 1].Index, clause[k + 1].Text.Length, "थी"));
                }
            }
            if (found.Count == 0) continue;
            if (other) { flag = true; continue; }
            clauseEdits.AddRange(found);
        }
        return flag;
    }

    // a comma / colon / dash between two words ends the clause
    private static bool Punct(string s, Tok a, Tok b)
    {
        for (int k = a.Index + a.Text.Length; k < b.Index && k < s.Length; k++)
            if (s[k] is ',' or ':' or '—' or '–' or '-' or '(' or ')' or '/') return true;
        return false;
    }

    private static readonly HashSet<string> HinglishMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        "main", "mai", "aap", "aapko", "aapka", "aapki", "aapke", "kal", "abhi", "aaj", "phir", "fir", "bhi", "kar", "de", "ko", "ka", "ki", "ke", "se",
        "hai", "hain", "hoon", "nahi", "nahin", "haan", "ji", "theek", "thik", "zaroor", "bilkul", "pakka", "turant", "jaldi", "aapse", "baad", "pehle", "yeh", "woh",
        "kya", "kaise", "kuch", "sab", "mera", "meri", "mujhe", "mein", "toh", "to", "bas", "acha", "achha", "accha", "dekh", "bata", "kaam",
    };

    // the -unga rule needs a sentence that reads as Hindi / Hinglish: another Hindi word, or two -unga words
    private static bool LooksHinglish(List<Tok> words)
    {
        var futures = words.Count(w => RomanFuture.IsMatch(w.Text));
        if (futures == 0) return false;
        return futures >= 2 || words.Any(w => HinglishMarkers.Contains(w.Text)) || words.Count == 1;
    }

    private static string MatchCase(string original, string replacement)
    {
        if (original.Length == 0 || replacement.Length == 0) return replacement;
        if (original.All(ch => !char.IsLetter(ch) || char.IsUpper(ch)) && original.Any(char.IsLetter)) return replacement.ToUpperInvariant();
        if (char.IsUpper(original[0])) return char.ToUpperInvariant(replacement[0]) + replacement[1..];
        return replacement;
    }
}
