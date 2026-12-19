// When NO brain understood a sentence, may the failure ladder offer an internet search for it? (owner report 2026-12-15: "tum kya kar sakte
// ho?" got "Internet par "tum kya kar sakte ho?" dhoondh loon?", and so would "yes", "nhi" or "mera wifi password kya hai".)
// Without a brain nothing here UNDERSTANDS the sentence, so this is a NEGATIVE gate only: it never starts anything and never picks an action;
// it only withholds the internet offer from sentences whose SHAPE says the internet cannot answer them:
//   - a sentence about Vaani or the person themself (a first- or second-person word: "tum", "aap", "your", "mera", "my", "मैं" ...): the
//     answer is on this PC or in her, never on a web page, and the words may be private;
//   - a bare yes / no / ok (ClosedAnswer) or a social phrase: there is no question in it;
//   - an order ("open ...", "... kholo", "... band karo"): it asks her to DO something, not to look something up.
// Everything else (a question about the world: "capital of india", "modi ki umar kitni hai", "aaj delhi ka mausam") keeps the offer.
using VAANI.Brain.Reflex;

namespace VAANI.Brain.SelfBrain;

public static class LookupShape
{
    private static readonly HashSet<string> Persons = new(StringComparer.Ordinal)
    {
        // second person / her name
        "you", "your", "yours", "yourself", "u", "ur", "tum", "tu", "tumhe", "tumhein", "tumko", "tumse", "tumhara", "tumhari", "tumhare", "aap", "ap",
        "aapka", "aapki", "aapke", "apka", "apki", "apke", "aapko", "apko", "aapse", "apse", "tera", "teri", "tere", "tujhe", "tujhse", "vaani",
        "तुम", "तू", "तुम्हें", "तुमको", "तुमसे", "तुम्हारा", "तुम्हारी", "तुम्हारे", "आप", "आपका", "आपकी", "आपके", "आपको", "आपसे", "तेरा", "तेरी", "तेरे", "तुझे", "वाणी",
        // first person
        "i", "me", "my", "mine", "myself", "we", "us", "our", "ours", "main", "mai", "mera", "meri", "mere", "mujhe", "mujhko", "mujhse", "hum", "hamara",
        "hamari", "hamare", "humara", "humari", "humare", "hume", "humein", "hamein", "humko", "humne", "maine",
        "मैं", "मेरा", "मेरी", "मेरे", "मुझे", "मुझको", "मुझसे", "हम", "हमारा", "हमारी", "हमारे", "हमें", "हमको", "हमने", "मैंने",
    };

    // an order begins with an English verb, or ends with a Hindi / Hinglish imperative (closed list; "batao" / "bata do" = "tell me" stays a question)
    private static readonly HashSet<string> OrderStarts = new(StringComparer.Ordinal)
    {
        "open", "close", "start", "stop", "play", "pause", "send", "make", "create", "delete", "remove", "install", "uninstall", "set", "turn", "switch",
        "run", "write", "call", "click", "type", "change", "fix", "build", "save", "copy", "move", "download", "upload", "mute", "unmute", "restart",
        "shutdown", "lock", "print", "rename",
    };

    private static readonly HashSet<string> OrderEnds = new(StringComparer.Ordinal)
    {
        "kholo", "karo", "kardo", "chalao", "bhejo", "banao", "likho", "hatao", "mitao", "lagao", "badlo", "dikhao", "sunao", "bajao", "rokho", "roko",
        "khol", "band", "chala", "bana", "bhej", "hata", "mita", "laga", "badal", "dikha", "suna", "baja", "rok", "kar", "do", "dijiye", "kijiye",
        "खोलो", "करो", "चलाओ", "भेजो", "बनाओ", "लिखो", "हटाओ", "मिटाओ", "लगाओ", "बदलो", "दिखाओ", "सुनाओ", "बजाओ", "रोको", "दो", "दीजिए", "कीजिए",
    };

    private static readonly HashSet<string> NotOrderBeforeDo = new(StringComparer.Ordinal) { "bata", "btao", "batao", "बता" };

    /// <summary>True when an internet search may be OFFERED for a sentence no brain understood (see the file header). Never throws.</summary>
    public static bool MayBeWebLookup(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return false;
        if (ClosedAnswer.Read(text) is not null) return false;
        if (new SocialReflex().TryReply(text).Matched) return false;
        var tokens = Tokens(text);
        if (tokens.Count == 0) return false;
        if (tokens.Any(Persons.Contains)) return false;
        if (OrderStarts.Contains(tokens[0])) return false;
        var last = tokens[^1];
        // "... bata do" / "... batao" asks to be TOLD something: a question, not an order
        if (OrderEnds.Contains(last) && !(tokens.Count >= 2 && NotOrderBeforeDo.Contains(tokens[^2]))) return false;
        return true;
    }

    private static List<string> Tokens(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length);
        foreach (var ch in text.ToLowerInvariant())
        {
            if (ch is '​' or '‌' or '‍' or '﻿') continue;
            sb.Append(char.IsPunctuation(ch) || char.IsSymbol(ch) || ch == '।' || ch == '॥' ? ' ' : ch);
        }
        return sb.ToString().Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();
    }
}
