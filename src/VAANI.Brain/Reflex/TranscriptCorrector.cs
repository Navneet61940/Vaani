// Owner 2026-12-18: the speech engine mishears command words in all three languages ("केल पमिलेटर ओबन करो" for "calculator open karo"; the reply was "I did not understand"). This
// repairs only COMMAND WORDS (apps, folders, verbs of the closed command set) by sound: every word is reduced to its consonant skeleton (Devanagari and Roman alike, b/p, k/g, t/d, s/z...
// merged), and an unknown word whose skeleton is close to exactly ONE command word is replaced by that word, written in the SAME script the person's word was in. Adjacent pieces are joined
// first ("केल पमिलेटर" -> one word). Short command words (open, close, stop...) are only repaired next to a command verb (karo / kholo / करो ...). Real words never change: a word that is
// already a command word stays, and the closing guard list protects look-alike English words (calculate, opened ...). Pure function; no model, no I/O.
using System.Text;

namespace VAANI.Brain.Reflex;

public static class TranscriptCorrector
{
    public sealed record Change(string From, string To);

    // (roman, devanagari): the command vocabulary. A word is correct as either spelling.
    private static readonly (string Roman, string Deva)[] BaseVocab =
    {
        ("calculator", "कैलकुलेटर"), ("notepad", "नोटपैड"), ("chrome", "क्रोम"), ("paint", "पेंट"), ("word", "वर्ड"), ("excel", "एक्सेल"), ("powerpoint", "पावरपॉइंट"),
        ("browser", "ब्राउज़र"), ("settings", "सेटिंग्स"), ("explorer", "एक्सप्लोरर"), ("camera", "कैमरा"), ("spotify", "स्पॉटिफ़ाई"), ("whatsapp", "व्हाट्सएप"),
        ("youtube", "यूट्यूब"), ("downloads", "डाउनलोड्स"), ("documents", "डॉक्यूमेंट्स"), ("desktop", "डेस्कटॉप"), ("volume", "वॉल्यूम"), ("battery", "बैटरी"),
        ("screenshot", "स्क्रीनशॉट"), ("wifi", "वाईफाई"), ("bluetooth", "ब्लूटूथ"), ("brightness", "ब्राइटनेस"), ("mute", "म्यूट"), ("pictures", "पिक्चर्स"),
        ("open", "ओपन"), ("close", "क्लोज़"), ("scroll", "स्क्रॉल"), ("click", "क्लिक"), ("type", "टाइप"), ("search", "सर्च"), ("minimize", "मिनिमाइज़"), ("maximize", "मैक्सिमाइज़"),
        ("kholo", "खोलो"), ("karo", "करो"), ("band", "बंद"), ("chalu", "चालू"), ("badhao", "बढ़ाओ"), ("ghatao", "घटाओ"), ("likho", "लिखो"), ("dabao", "दबाओ"),
        ("neeche", "नीचे"), ("upar", "ऊपर"), ("live", "लाइव"), ("mode", "मोड"), ("stop", "स्टॉप"), ("next", "नेक्स्ट"), ("explain", "एक्सप्लेन"), ("chapter", "चैप्टर"),
    };

    // words that are real, look like a command word and must never be "corrected"
    private static readonly HashSet<string> Protect = new(StringComparer.OrdinalIgnoreCase)
    {
        "calculate", "calculated", "calculation", "calculators", "opened", "opening", "opens", "closed", "closing", "closer", "typed", "typing", "types", "clicked", "clicking", "scrolled",
        "scrolling", "searched", "searching", "stopped", "stopping", "modes", "lives", "lived", "living", "words", "painting", "painted", "paints", "camera's", "volumes", "settings", "setting",
        "download", "document", "picture", "pictures", "explained", "explaining", "chapters", "bands", "band", "brand", "word", "world", "worlds", "karte", "karta", "karti", "karna", "kar", "kya",
        "kyun", "kaise", "kab", "kaun", "kitna", "kitni", "hai", "hain", "tha", "thi", "the", "main", "mein", "nahi", "naa", "aur", "bhi", "toh", "to", "ko", "ka", "ki", "ke", "se",
    };

    private static readonly HashSet<string> VerbContext = new(StringComparer.OrdinalIgnoreCase)
    {
        "karo", "kar", "do", "dijiye", "kholo", "khol", "please", "करो", "कर", "दो", "दीजिए", "खोलो", "खोल", "प्लीज", "कीजिए", "kijiye",
    };

    private sealed record Lex((string Roman, string Deva)[] Vocab, (string Skel, int Letters, int Index)[] Skeletons);
    private static Lex Build((string Roman, string Deva)[] v) => new(v, v.Select((x, i) => (Skel(x.Roman), x.Roman.Length, i)).ToArray());
    private static volatile Lex _lex = Build(BaseVocab);
    private static (string Roman, string Deva)[] Vocab => _lex.Vocab;
    private static (string Skel, int Letters, int Index)[] Skeletons => _lex.Skeletons;

    /// <summary>Owner 2026-12-18 ("do not fix her on certain words"): the command words are not only this list. The names of the apps actually installed on this PC join the
    /// vocabulary (first word of each name, 5+ letters), so a misheard "Photoshop" / "Spotify" / "VLC player" is repaired too. Called again whenever the app list is read.</summary>
    public static void SetInstalledApps(IEnumerable<string> displayNames)
    {
        var have = new HashSet<string>(BaseVocab.Select(v => v.Roman), StringComparer.OrdinalIgnoreCase);
        var extra = new List<(string Roman, string Deva)>();
        foreach (var name in displayNames ?? Array.Empty<string>())
        {
            var first = new string((name ?? "").Trim().Split(' ', '-', '_', '.')[0].Where(char.IsLetter).ToArray()).ToLowerInvariant();
            if (first.Length < 5 || first.Any(c => c > 'z') || !have.Add(first)) continue;
            extra.Add((first, first));   // Roman only: a Devanagari mishearing of it is written back in Roman
        }
        _lex = Build(BaseVocab.Concat(extra).ToArray());
    }

    public static string Fix(string? text, out IReadOnlyList<Change> changes)
    {
        var list = new List<Change>(); changes = list;
        if (string.IsNullOrWhiteSpace(text)) return text ?? "";
        // split into word tokens; each token carries the gap (spaces / punctuation) that follows it, the text before the first word is kept as the lead
        var ms = System.Text.RegularExpressions.Regex.Matches(text!, @"[\p{L}\p{M}\p{N}]+");
        if (ms.Count == 0) return text!;
        var lead = text![..ms[0].Index]; var tail = "";
        var toks = new List<(string W, string Gap)>();
        for (var m = 0; m < ms.Count; m++)
        {
            var end = ms[m].Index + ms[m].Length; var nextStart = m + 1 < ms.Count ? ms[m + 1].Index : text.Length;
            toks.Add((ms[m].Value, text[end..nextStart]));
        }
        var outWords = new List<(string W, string Gap)>(); var i = 0;
        while (i < toks.Count)
        {
            var done = false;
            foreach (var take in new[] { 3, 2, 1 })
            {
                if (i + take > toks.Count) continue;
                if (take > 1 && toks.Skip(i).Take(take - 1).Any(t => t.Gap.Any(c => char.IsPunctuation(c) && c != '-'))) continue;   // never join across a comma / full stop
                var parts = toks.Skip(i).Take(take).Select(t => t.W).ToArray(); var joined = string.Concat(parts);
                if (take == 1 && IsKnown(joined)) { break; }
                if (take > 1 && parts.Any(IsKnown)) continue;                                       // a real command word inside: leave the pieces
                if (take > 1 && parts.Any(p => p.Length < 3)) continue;                              // joining is only for real fragments of ONE long word
                var hit = Match(joined, take, Neighbour(toks, i - 1), Neighbour(toks, i + take));
                if (hit is null) continue;
                var to = HasDeva(joined) ? Vocab[hit.Value].Deva : Vocab[hit.Value].Roman;
                list.Add(new Change(string.Join(" ", parts), to));
                outWords.Add((to, toks[i + take - 1].Gap)); i += take; done = true; break;
            }
            if (!done) { outWords.Add(toks[i]); i++; }
        }
        if (list.Count == 0) return text;
        var res = new StringBuilder(lead);
        foreach (var (w, g) in outWords) res.Append(w).Append(g);
        return res.ToString();
    }

    private static string? Neighbour(List<(string W, string Gap)> t, int k) => k >= 0 && k < t.Count ? t[k].W : null;

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c is '\u093C' or '\u094D' || (c >= '\u0900' && c <= '\u097F' && !char.IsPunctuation(c) && c != '\u0964');

    private static bool HasDeva(string s) => s.Any(c => c >= '\u0900' && c <= '\u097F');

    private static string Norm(string s) => s.Normalize(NormalizationForm.FormC).Replace("\u093C", "").ToLowerInvariant();

    private static bool IsKnown(string w)
    {
        var n = Norm(w);
        foreach (var (r, d) in Vocab) if (n == r || n == Norm(d)) return true;
        return Protect.Contains(n);
    }

    /// <summary>Index into Vocab of the ONE command word that sounds like <paramref name="word"/>, or null.</summary>
    private static int? Match(string word, int pieces, string? before, string? after)
    {
        var n = Norm(word); if (n.Length < 3) return null;
        var sk = Skel(n); if (sk.Length < 2) return null;
        var deva = HasDeva(n);
        int? best = null; var bestD = int.MaxValue; var tie = false;
        foreach (var (vs, letters, idx) in Skeletons)
        {
            if (vs.Length == 0 || sk[0] != vs[0]) continue;
            // Roman text may be a little off; Devanagari is stricter because real Hindi words are close to command words (समुद्र / chapter): exact for short, 1 for long, 2 only for joined fragments
            var limit = deva ? (vs.Length <= 5 ? 0 : pieces > 1 ? 2 : 1) : (vs.Length <= 3 ? 0 : vs.Length <= 5 ? 1 : 2);
            if (Math.Abs(sk.Length - vs.Length) > limit) continue;
            var d = Lev(sk, vs); if (d > limit) continue;
            if (!deva && Lev(n, Vocab[idx].Roman) > Math.Max(2, Vocab[idx].Roman.Length / 2 - 1)) continue;                                   // Roman text: the letters must be close too (Whisper rarely mangles Roman words)
            if (vs.Length <= 3 && !(Ctx(before) || Ctx(after))) continue;                          // short words only next to a command verb
            if (d < bestD) { best = idx; bestD = d; tie = false; } else if (d == bestD) tie = true;
        }
        return tie ? null : best;
    }

    private static bool Ctx(string? w) => w is not null && VerbContext.Contains(Norm(w));

    private static int Lev(string a, string b)
    {
        var p = new int[b.Length + 1]; for (var j = 0; j <= b.Length; j++) p[j] = j;
        for (var x = 1; x <= a.Length; x++)
        {
            var prev = p[0]; p[0] = x;
            for (var y = 1; y <= b.Length; y++) { var t = p[y]; p[y] = Math.Min(Math.Min(p[y] + 1, p[y - 1] + 1), prev + (a[x - 1] == b[y - 1] ? 0 : 1)); prev = t; }
        }
        return p[b.Length];
    }

    /// <summary>Consonant sound classes: vowels dropped; p/b/f/v/w, k/g/c/q/x, t/d, s/z/j/c(h), n/m merged. Works for Roman and Devanagari.</summary>
    public static string Skel(string word)
    {
        var s = Norm(word); var sb = new StringBuilder();
        for (var i = 0; i < s.Length; i++)
        {
            var c = s[i];
            if (c >= '\u0900' && c <= '\u097F') { var k = Deva(c); if (k != '\0') sb.Append(k); continue; }
            var next = i + 1 < s.Length ? s[i + 1] : '\0';
            switch (c)
            {
                case 'p' or 'b' or 'f' or 'v' or 'w': sb.Append('P'); break;
                case 'c' when next == 'h': sb.Append('S'); i++; break;
                case 'c' when next is 'e' or 'i' or 'y': sb.Append('S'); break;
                case 'c' or 'k' or 'g' or 'q': sb.Append('K'); break;
                case 'x': sb.Append("KS"); break;
                case 't' or 'd': sb.Append('T'); break;
                case 's' or 'z' or 'j': sb.Append('S'); break;
                case 'n' or 'm': sb.Append('N'); break;
                case 'l': sb.Append('L'); break;
                case 'r': sb.Append('R'); break;
                default: break;   // vowels, h, y, digits, marks
            }
        }
        return Collapse(sb.ToString());
    }

    private static string Collapse(string s) { var sb = new StringBuilder(); foreach (var c in s) if (sb.Length == 0 || sb[^1] != c) sb.Append(c); return sb.ToString(); }

    private static char Deva(char c) => c switch
    {
        'क' or 'ख' or 'ग' or 'घ' or 'ङ' or '\u0958' or '\u0959' or '\u095A' => 'K',
        'च' or 'छ' or 'ज' or 'झ' or 'ञ' or '\u095B' => 'S',
        'ट' or 'ठ' or 'ड' or 'ढ' or 'त' or 'थ' or 'द' or 'ध' or '\u095C' or '\u095D' => 'T',
        'ण' or 'न' or 'म' => 'N',
        'प' or 'फ' or 'ब' or 'भ' or 'व' or '\u095E' => 'P',
        'र' => 'R', 'ल' or 'ळ' => 'L',
        'श' or 'ष' or 'स' => 'S',
        _ => '\0',   // vowels, signs, halant, ha, ya, digits
    };
}