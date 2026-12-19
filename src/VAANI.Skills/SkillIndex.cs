// The skill retrieval index: ONE inverted index over every enabled skill's card (name, trigger phrases, description, keywords / headings / pack)
// and, at half weight, the words of its SKILL.md text. A request is read in English, Hindi or Hinglish (SkillTokens) and scored the way the prototype
// prototype core/skill-selector.mjs scores it (name 2.2 > triggers 1.4 > description 1.0 > body 0.6 > other 0.35, synonyms 0.4x, two-word phrases,
// a long card's incidental words count less). A hit is CONFIDENT only on real evidence (the request says the skill's name, a phrase of its card,
// or three distinctive words that explain a third of the request). No model call: a lookup over a few hundred skills takes well under 1 ms.
using VAANI.Core.Skills;

namespace VAANI.Skills;

public sealed record IndexDoc(string SkillId, string PackId, string Name, string Kind, string Description, string Other, IReadOnlyList<string> BodyTerms, double Reliability);

public sealed class SkillIndex
{
    private const double WName = 2.2, WTrig = 1.4, WDesc = 1.0, WBody = 0.6, WOther = 0.35, CardShare = 0.34;

    private sealed class Doc
    {
        public required IndexDoc Src;
        public required HashSet<string> Name, Trig, Desc, Other, Body, All, Bigrams;
        public required List<string> NameToks;
        public double NameIdf, LenW = 1;
        public required string Line;
    }

    private readonly List<Doc> _docs = new();
    private readonly Dictionary<string, List<int>> _post = new(StringComparer.Ordinal);
    private readonly Dictionary<string, List<int>> _bodyPost = new(StringComparer.Ordinal);
    private readonly double _u;

    public int Count => _docs.Count;

    public SkillIndex(IEnumerable<IndexDoc> docs)
    {
        foreach (var d in docs)
        {
            var clean = SkillTokens.NotFor(d.Description);
            var bare = d.Name.StartsWith("cmd-", StringComparison.Ordinal) ? d.Name[4..] : d.Name.StartsWith("agent-", StringComparison.Ordinal) ? d.Name[6..] : d.Name;
            var nameSeq = SkillTokens.Terms(bare.Replace('-', ' ').Replace('_', ' '));
            var descSeq = SkillTokens.Terms(clean);
            var name = new HashSet<string>(nameSeq, StringComparer.Ordinal);
            var trig = new HashSet<string>(SkillTokens.Terms(SkillTokens.TriggerText(clean)), StringComparer.Ordinal);
            var desc = new HashSet<string>(descSeq, StringComparer.Ordinal);
            var other = new HashSet<string>(SkillTokens.Terms(d.Other), StringComparer.Ordinal);
            var all = new HashSet<string>(name, StringComparer.Ordinal);
            all.UnionWith(desc); all.UnionWith(trig); all.UnionWith(other);
            var body = new HashSet<string>(d.BodyTerms.Where(t => !all.Contains(t)), StringComparer.Ordinal);
            var bigrams = new HashSet<string>(SkillTokens.Pairs(nameSeq).Concat(SkillTokens.Pairs(descSeq)), StringComparer.Ordinal);
            _docs.Add(new Doc { Src = d, Name = name, NameToks = name.ToList(), Trig = trig, Desc = desc, Other = other, Body = body, All = all, Bigrams = bigrams, Line = LineOf(d.Description) });
        }
        for (var i = 0; i < _docs.Count; i++)
        {
            foreach (var t in _docs[i].All) Add(_post, t, i);
            foreach (var t in _docs[i].Body) Add(_bodyPost, t, i);
        }
        var n = _docs.Count;
        // every threshold was tuned in the prototype on a 784-skill library (one rare word = 6.26); u rescales them for this library's size
        _u = n == 0 ? 1 : Math.Log(1 + (n - 0.5) / 1.5) / 6.26;
        var avg = _docs.Count == 0 ? 1 : _docs.Average(d => (double)d.Desc.Count);
        foreach (var d in _docs)
        {
            d.NameIdf = d.NameToks.Sum(Idf);
            d.LenW = Math.Max(0.55, Math.Min(1, Math.Sqrt(avg / Math.Max(1, d.Desc.Count))));
        }
    }

    private static void Add(Dictionary<string, List<int>> post, string t, int i)
    {
        if (!post.TryGetValue(t, out var l)) post[t] = l = new List<int>();
        l.Add(i);
    }

    private double Idf(string t)
    {
        var df = _post.TryGetValue(t, out var l) ? l.Count : 0;
        var n = _docs.Count;
        return Math.Log(1 + (n - df + 0.5) / (df + 0.5));
    }

    private double FieldW(Doc d, string t) => d.Name.Contains(t) ? WName : d.Trig.Contains(t) ? WTrig : d.Desc.Contains(t) ? WDesc : d.Body.Contains(t) ? WBody : WOther;

    /// <summary>"Run a comprehensive SEO audit on a website or codebase. Use when ..." -> its first sentence, at most 110 chars, cut at a word.</summary>
    public static string LineOf(string description)
    {
        var d = (description ?? "").Replace('\n', ' ').Trim();
        var cut = -1;
        for (var i = 20; i < d.Length - 1; i++) if (d[i] == '.' && d[i + 1] == ' ') { cut = i; break; }
        var s = cut > 0 ? d[..cut] : d.TrimEnd('.');
        if (s.Length <= 110) return s;
        var sp = s.LastIndexOf(' ', 107);
        return (sp > 40 ? s[..sp] : s[..107]) + "...";
    }

    private sealed record Ranked(Doc D, double Score, int Hits, int NameHits, double NameCov, double Ev, double EvIdf, int Phrases, double Share, double Card, List<string> Words);

    public IReadOnlyList<SkillHit> Find(string request, int topK)
    {
        if (_docs.Count == 0 || string.IsNullOrWhiteSpace(request) || topK <= 0) return Array.Empty<SkillHit>();
        var text = request.Length > 2000 ? request[..2000] : request;
        var seq = SkillTokens.Terms(text);
        var goal = new HashSet<string>(seq.Where(t => !SkillTokens.Generic.Contains(t)), StringComparer.Ordinal);
        if (goal.Count == 0) return Array.Empty<SkillHit>();
        var syn = SkillTokens.SynonymTerms(goal);
        var pairs = SkillTokens.Pairs(seq).Distinct().ToList();
        var cand = new HashSet<int>();
        foreach (var t in goal)
        {
            if (_post.TryGetValue(t, out var l)) cand.UnionWith(l);
            if (_bodyPost.TryGetValue(t, out var b)) cand.UnionWith(b);
        }
        foreach (var t in syn) if (_post.TryGetValue(t, out var l)) cand.UnionWith(l);
        var goalIdf = goal.Sum(Idf);
        var u = _u;
        var ranked = new List<Ranked>();
        foreach (var i in cand)
        {
            var d = _docs[i];
            double score = 0, nameIdf = 0, ev = 0, evIdf = 0;
            int nameHits = 0, hits = 0;
            var words = new List<string>();
            foreach (var t in goal)
            {
                if (!d.All.Contains(t))
                {
                    if (d.Body.Contains(t)) { var f0 = Idf(t); score += WBody * f0; hits++; ev += 0.5; evIdf += 0.5 * f0; words.Add(t); }
                    continue;
                }
                var inName = d.Name.Contains(t);
                var w = FieldW(d, t);
                var f = Idf(t) * (inName ? 1 : d.LenW);
                score += w * f; hits++; words.Add(t);
                if (inName) { nameHits++; nameIdf += Idf(t); }
                if (w >= WDesc) { ev++; evIdf += f; }
            }
            if (nameHits == 1 && d.NameToks.Count == 1 && nameIdf >= 4 * u) score += 4 * u;     // a rare one-word name said in the request ("estimate")
            if (nameHits >= 2 && nameIdf >= 0.99 * d.NameIdf) score += 4 * u;                    // the request says the skill's whole name
            foreach (var t in syn)
            {
                if (!d.All.Contains(t)) continue;
                var f = Idf(t);
                var w = FieldW(d, t);
                score += 0.4 * w * f;
                if (d.Name.Contains(t)) nameIdf += 0.5 * f;
                // a curated equivalent of the request's word on the card ("presentation" -> slides / deck / pptx) is half a piece of evidence
                if (w >= WDesc) { ev += 0.5; evIdf += 0.4 * f; }
            }
            var phrases = 0;
            foreach (var p in pairs) if (d.Bigrams.Contains(p)) { phrases++; score += 2.5 * u; }
            var card = score;
            // light learning: a skill that helped before ranks a little higher, one that failed a little lower (0.8 .. 1.1)
            score *= d.Src.Reliability;
            if (score <= 0) continue;
            ranked.Add(new Ranked(d, score, hits, nameHits, d.NameIdf > 0 ? Math.Min(1, nameIdf / d.NameIdf) : 0, ev, evIdf, phrases,
                goalIdf > 0 ? evIdf / goalIdf : 0, card, words));
        }
        ranked.Sort((a, b) => b.Score.CompareTo(a.Score));
        var accepted = new HashSet<Ranked>();
        foreach (var r in ranked) if (Accept(r, goal.Count, u) is not null) accepted.Add(r);
        // a clear winner by a margin over every other skill family, with two pieces of evidence
        var best = ranked.Count == 0 ? null : ranked.MaxBy(r => r.Card);
        if (best is not null && !accepted.Contains(best) && best.Card >= 12 * u && best.Ev >= 2 && best.EvIdf >= 7 * u && best.Share >= CardShare)
        {
            var fam = Family(best.D.Src.Name);
            var next = ranked.Where(r => Family(r.D.Src.Name) != fam).MaxBy(r => r.Card);
            if (next is null || best.Card >= 1.15 * next.Card) accepted.Add(best);
        }
        var top = ranked.Count == 0 ? 0 : ranked.Where(accepted.Contains).Select(r => r.Score).DefaultIfEmpty(0).Max();
        // confident hits first (a confident one is never listed below, or cut off by, an unconfident one), then by score
        return ranked
            .Select(r => (R: r, Ok: accepted.Contains(r) && r.Score >= 0.6 * top))
            .OrderByDescending(x => x.Ok).ThenByDescending(x => x.R.Score)
            .Take(topK)
            .Select(x => new SkillHit(x.R.D.Src.SkillId, x.R.D.Src.PackId, x.R.D.Src.Name, x.R.D.Line, Math.Round(x.R.Score, 2), x.Ok,
                (x.R.NameHits > 0 ? "name" : x.R.Phrases > 0 ? "phrase" : "card") + ": " + string.Join(", ", x.R.Words.Take(5))))
            .ToList();
    }

    private static string? Accept(Ranked r, int qSize, double u)
    {
        double minScore = 6.5 * u, evStrong = 11.5 * u;
        if (r.NameHits >= 2 && r.NameCov >= 0.99) return "name";
        if (r.Score < minScore) return null;
        if (r.NameHits >= 1 && r.NameCov >= 0.99 && r.EvIdf >= 5 * u) return "name";
        if (r.NameHits >= 2 && r.NameCov >= 0.5) return "name";
        if (r.NameHits >= 1 && r.NameCov >= 0.5 && r.Hits >= Math.Min(2, qSize) && (r.EvIdf >= 6 * u || r.Phrases > 0) && (r.NameCov >= 0.99 || r.Phrases > 0 || r.Share >= CardShare * 0.6)) return "name";
        if (r.Phrases >= 1 && r.Ev >= 2 && r.EvIdf >= 8 * u) return "phrase";
        if (r.Ev >= 3 && r.EvIdf >= evStrong && r.Share >= CardShare) return "card";
        return null;
    }

    private static string Family(string name)
    {
        var bare = name.StartsWith("cmd-", StringComparison.Ordinal) ? name[4..] : name.StartsWith("agent-", StringComparison.Ordinal) ? name[6..] : name;
        return string.Join(' ', SkillTokens.Terms(bare.Replace('-', ' ')).Take(2));
    }
}
