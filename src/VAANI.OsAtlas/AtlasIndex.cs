// The atlas inverted index: normalised token -> postings (entry, weight). Find() ranks with an IDF sum over the distinct query tokens, a bonus for
// a whole intent phrase inside the sentence, and a small id/title bonus; no model call (measured well under 5 ms for the seed atlas, see tests).
// Playbooks are indexed with the actions, so "net nahi chal raha" finds pb.no_internet. A 5-letter prefix key catches inflections
// ("restarting" ~ "restart", "dikhaiye" ~ "dikhao" do NOT meet: only true prefixes of 6+ letter words).
namespace VAANI.OsAtlas;

public sealed record AtlasHit(string Id, double Score, AtlasAction? Action, AtlasPlaybook? Playbook, AtlasVariant? Variant)
{
    public bool IsPlaybook => Playbook is not null;
    public string Summary => Action?.Summary ?? Playbook?.Summary ?? "";
    /// <summary>True when the action has a usable (not not_available) variant for the OS asked about, or it is a playbook.</summary>
    public bool Available => IsPlaybook || Variant is { Available: true };
}

public sealed class AtlasIndex
{
    private const int PrefixLen = 5;
    private readonly List<Doc> _docs = new();
    private readonly Dictionary<string, List<(int Doc, double W)>> _postings = new(StringComparer.Ordinal);
    private readonly Dictionary<string, double> _idf = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int> _aliasExact = new(StringComparer.Ordinal);

    private sealed record Doc(string Id, AtlasAction? Action, AtlasPlaybook? Playbook, IReadOnlyList<string> Phrases);

    public int TokenCount => _postings.Count;
    public int DocCount => _docs.Count;

    public AtlasIndex(IEnumerable<AtlasAction> actions, IEnumerable<AtlasPlaybook> playbooks)
    {
        foreach (var a in actions) AddDoc(a.Id, a, null, a.Intents, a.Title, a.Summary);
        foreach (var p in playbooks) AddDoc(p.Id, null, p, p.Intents, p.Title, p.Summary);
        var n = Math.Max(1, _docs.Count);
        foreach (var (tok, list) in _postings) _idf[tok] = Math.Log(1.0 + n / (double)list.Select(x => x.Doc).Distinct().Count());
    }

    private void AddDoc(string id, AtlasAction? a, AtlasPlaybook? p, AtlasIntents intents, string title, string summary)
    {
        var docIdx = _docs.Count;
        var phrases = new List<string>();
        var weights = new Dictionary<string, double>(StringComparer.Ordinal);
        void Put(string tok, double w)
        {
            if (!weights.TryGetValue(tok, out var cur) || cur < w) weights[tok] = w;
            if (tok.Length >= PrefixLen + 1 && !char.IsDigit(tok[0]))
            {
                var key = "~" + tok[..PrefixLen];
                if (!weights.TryGetValue(key, out var c2) || c2 < w * 0.6) weights[key] = w * 0.6;
            }
        }
        foreach (var phrase in intents.All)
        {
            var toks = TextNormalizer.Tokens(phrase);
            if (toks.Count == 0) continue;
            var joined = string.Join(' ', toks);
            phrases.Add(joined);
            _aliasExact.TryAdd(joined, docIdx);
            foreach (var t in toks) Put(t, 1.0);
        }
        foreach (var t in TextNormalizer.Tokens(title)) Put(t, 0.7);
        foreach (var t in TextNormalizer.Tokens(summary)) Put(t, 0.4);
        foreach (var t in TextNormalizer.Tokens(id.Replace('.', ' '))) Put(t, 0.5);
        _docs.Add(new Doc(id, a, p, phrases));
        foreach (var (tok, w) in weights)
        {
            if (!_postings.TryGetValue(tok, out var list)) _postings[tok] = list = new();
            list.Add((docIdx, w));
        }
    }

    /// <summary>O(1): the entry whose normalised intent phrase is exactly this text (an alias hit), or null.</summary>
    public string? ExactAlias(string? text)
    {
        var key = string.Join(' ', TextNormalizer.Tokens(text));
        return key.Length > 0 && _aliasExact.TryGetValue(key, out var d) ? _docs[d].Id : null;
    }

    /// <summary>True when one WHOLE intent phrase of the entry (at least two topic words) is inside the sentence: the offline reflex acts only then
    /// (one shared word such as "kholo" / "dikhao" is never enough).</summary>
    public bool WholeIntentIn(string id, string? query)
    {
        var q = TextNormalizer.Tokens(query).ToHashSet(StringComparer.Ordinal);
        var doc = _docs.FirstOrDefault(d => d.Id == id);
        return doc is not null && doc.Phrases.Any(p => { var t = p.Split(' '); return t.Length >= 2 && t.All(q.Contains); });
    }

    /// <summary>Distinct normalised tokens of the index (for tests and the coverage report).</summary>
    public IEnumerable<string> Tokens => _postings.Keys.Where(k => k[0] != '~');

    /// <summary>Ranked retrieval for one OS. Unavailable actions (not_available on that OS) are left out unless asked for.</summary>
    public IReadOnlyList<AtlasHit> Find(string? query, string os, int topK = 5, bool includeUnavailable = false)
    {
        var qt = TextNormalizer.Tokens(query);
        if (qt.Count == 0 || topK <= 0) return Array.Empty<AtlasHit>();
        var scores = new Dictionary<int, double>();
        foreach (var t in qt)
        {
            var best = new Dictionary<int, double>();
            if (_postings.TryGetValue(t, out var exact))
                foreach (var (d, w) in exact) best[d] = Math.Max(best.GetValueOrDefault(d), w * _idf[t]);
            if (t.Length >= PrefixLen + 1 && !char.IsDigit(t[0]) && _postings.TryGetValue("~" + t[..PrefixLen], out var pre))
            {
                var idf = _idf["~" + t[..PrefixLen]];
                foreach (var (d, w) in pre) best[d] = Math.Max(best.GetValueOrDefault(d), w * idf * 0.8);
            }
            foreach (var (d, s) in best) scores[d] = scores.GetValueOrDefault(d) + s;
        }
        if (scores.Count == 0) return Array.Empty<AtlasHit>();
        var qJoined = " " + string.Join(' ', qt) + " ";
        var results = new List<AtlasHit>();
        foreach (var (d, s0) in scores)
        {
            var doc = _docs[d];
            var s = s0;
            // a whole intent phrase inside the sentence is strong evidence; longer phrases count more
            var phraseBonus = doc.Phrases.Where(ph => qJoined.Contains(" " + ph + " ", StringComparison.Ordinal)).Select(ph => 1.0 + 0.5 * ph.Count(c => c == ' ')).DefaultIfEmpty(0).Max();
            s += phraseBonus;
            // coverage: share of the query tokens this doc explains (a long sentence with one matching word ranks low)
            var covered = qt.Count(t => _postings.TryGetValue(t, out var l) && l.Any(x => x.Doc == d));
            s *= 0.6 + 0.4 * covered / qt.Count;
            var variant = doc.Action?.For(os);
            var hit = new AtlasHit(doc.Id, Math.Round(s, 4), doc.Action, doc.Playbook, variant);
            if (!includeUnavailable && !hit.Available) continue;
            results.Add(hit);
        }
        return results.OrderByDescending(h => h.Score).ThenBy(h => h.Id, StringComparer.Ordinal).Take(topK).ToList();
    }
}
