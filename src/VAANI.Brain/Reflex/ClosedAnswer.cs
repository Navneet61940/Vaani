// A WHOLE-UTTERANCE yes / no answer (owner report 2026-12-15: with the brain unreachable she asked "Haan ya na?" again after a plain "yes",
// and asked the same question again after "nhi"). This is NOT intent routing: it never decides what a sentence wants. It only reads whether
// the WHOLE reply to a pending yes/no question is one of the closed answer words in English, Hindi (Devanagari) or Hinglish (Roman), with
// the usual typos ("nhi", "haa", "okk", "thik h") and stretched letters ("haaan", "nooo"). One extra word that is not an answer word
// ("haan par Chrome mein", "theek hai ruko") = null: then the model reads the answer, or the turn is planned as a new request.
// Used by the confirmation resolver ONLY when the model could not read the answer, and by the failure ladder to see that a bare "yes"
// with nothing pending is not a question for the internet.
namespace VAANI.Brain.Reflex;

public enum ClosedAnswerKind { Yes, No }

public static class ClosedAnswer
{
    private static readonly string[] YesPhrases =
    {
        "yes", "yeah", "yea", "yep", "yup", "ya", "yah", "ok", "okay", "okey", "k", "kk", "sure", "alright", "all right", "fine", "right", "correct",
        "go ahead", "do it", "go on", "yes do it", "of course",
        "haan", "han", "ha", "haa", "hanji", "haanji", "hn", "hm haan", "theek hai", "thik hai", "theek h", "thik h", "tik hai", "theek", "thik",
        "accha", "acha", "achha", "achcha", "bilkul", "zaroor", "zarur", "jaroor", "jarur", "sahi", "sahi hai", "kar do", "kardo", "karo", "kar dijiye",
        "kijiye", "kar lo", "karlo", "chalo", "chalega", "haan karo",
        "हाँ", "हां", "हा", "जी हाँ", "हाँ जी", "ठीक है", "ठीक", "बिल्कुल", "बिलकुल", "ज़रूर", "जरूर", "कर दो", "करो", "कर दीजिए", "कीजिए",
        "अच्छा", "ओके", "सही है",
    };

    private static readonly string[] NoPhrases =
    {
        "no", "nope", "nah", "no thanks", "no thank you", "dont", "don t", "do not", "not now", "never mind", "nevermind", "cancel", "cancel it",
        "nahi", "nahin", "nhi", "nai", "nahi ji", "na", "naa", "mat", "mat karo", "mat kar", "nahi karo", "na karo", "nhi karo", "rehne do", "rahne do",
        "rhne do", "chhodo", "chhod do", "chodo", "chod do", "cancel karo", "cancel kar do", "abhi nahi", "abhi nhi", "baad mein", "nahi chahiye",
        "nhi chahiye", "zaroorat nahi",
        "नहीं", "नही", "ना", "मत", "मत करो", "नहीं करो", "रहने दो", "छोड़ो", "छोड़ दो", "कैंसल", "रद्द करो", "नहीं चाहिए", "अभी नहीं", "बाद में",
    };

    private static readonly Dictionary<string, ClosedAnswerKind> Phrases = Build();
    private static readonly int Longest = Phrases.Keys.Max(p => p.Split(' ').Length);

    private static Dictionary<string, ClosedAnswerKind> Build()
    {
        var d = new Dictionary<string, ClosedAnswerKind>(StringComparer.Ordinal);
        foreach (var p in YesPhrases) d[Squeeze(p)] = ClosedAnswerKind.Yes;
        foreach (var p in NoPhrases) d[Squeeze(p)] = ClosedAnswerKind.No;
        return d;
    }

    /// <summary>Yes / No when the WHOLE reply is made of answer words of one kind only ("haan ji", "ok kar do", "nahi rehne do"); null for
    /// anything else (a mixed "haan... nahi", an extra word, an empty or long text).</summary>
    public static ClosedAnswerKind? Read(string? text)
    {
        // "ok?" / "haan?" asks something back ("is it ok?"): never read as an answer
        if (text is null || text.Contains('?') || text.Contains('？')) return null;
        var norm = ReflexText.Normalize(text);
        if (norm is null) return null;
        var tokens = norm.Split(' ').Select(Squeeze).Where(t => t.Length > 0).ToArray();
        if (tokens.Length == 0) return null;
        ClosedAnswerKind? kind = null;
        var i = 0;
        while (i < tokens.Length)
        {
            ClosedAnswerKind? hit = null;
            var used = 0;
            // longest phrase first ("theek hai" before "theek", "mat karo" before "mat")
            for (var n = Math.Min(Longest, tokens.Length - i); n >= 1 && hit is null; n--)
            {
                if (Phrases.TryGetValue(string.Join(' ', tokens, i, n), out var k)) { hit = k; used = n; }
            }
            if (hit is null) return null;                 // a word that is not an answer word: not a closed answer
            if (kind is not null && kind != hit) return null;   // "haan nahi": mixed, never guessed
            kind = hit;
            i += used;
        }
        return kind;
    }

    /// <summary>Stretched letters fold to one ("haaan" -> "han", "nooo" -> "no"); the phrase list is folded the same way.</summary>
    private static string Squeeze(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        foreach (var c in s.ToLowerInvariant())
        {
            if (sb.Length > 0 && sb[^1] == c && char.IsLetter(c)) continue;
            sb.Append(c);
        }
        return sb.ToString();
    }
}
