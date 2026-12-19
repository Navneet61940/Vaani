// The compiled atlas: shipped base + learned overlay, merged, with the O(1) maps and the inverted index (AtlasIndex). Built once per change
// (shipped: once per process; learned: when the overlay changes). Merge rules (docs/OS_ATLAS.md "Dynamic learning"):
//   - the shipped base is read-only and wins: a learned entry never replaces a shipped id (LearnedStore gives it a new versioned id first);
//   - only ACTIVE learned entries are looked up; quarantined / retired ones are listed for diagnostics only;
//   - a learned entry carries a variant only for the OS it was learned on; the others are not_available ("learned on X only").
namespace VAANI.OsAtlas;

public sealed class AtlasCatalog
{
    private readonly Dictionary<string, AtlasAction> _byId;
    private readonly Dictionary<string, AtlasPlaybook> _playbooks;
    private readonly Dictionary<string, List<AtlasAction>> _byDomain;

    public IReadOnlyList<AtlasAction> Actions { get; }
    public IReadOnlyList<AtlasPlaybook> Playbooks { get; }
    /// <summary>Learned entries that are NOT looked up (quarantined / retired), for diagnostics and promotion.</summary>
    public IReadOnlyList<AtlasAction> Inactive { get; }
    public AtlasIndex Index { get; }
    /// <summary>SHA-256 of the shipped sources (the installer signs the same hash).</summary>
    public string BaseHash { get; }
    /// <summary>Validator / load problems found while building (empty for a good shipped base). Never thrown.</summary>
    public IReadOnlyList<AtlasIssue> Issues { get; }

    private AtlasCatalog(IReadOnlyList<AtlasAction> actions, IReadOnlyList<AtlasPlaybook> playbooks, IReadOnlyList<AtlasAction> inactive, string baseHash,
        IReadOnlyList<AtlasIssue> issues)
    {
        Actions = actions;
        Playbooks = playbooks;
        Inactive = inactive;
        BaseHash = baseHash;
        Issues = issues;
        _byId = actions.ToDictionary(a => a.Id, StringComparer.Ordinal);
        _playbooks = playbooks.ToDictionary(p => p.Id, StringComparer.Ordinal);
        _byDomain = actions.GroupBy(a => a.Domain, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        Index = new AtlasIndex(actions, playbooks);
    }

    public static AtlasCatalog Empty { get; } = new(Array.Empty<AtlasAction>(), Array.Empty<AtlasPlaybook>(), Array.Empty<AtlasAction>(), "", Array.Empty<AtlasIssue>());

    private static readonly Lazy<AtlasCatalog> ShippedLazy = new(() => FromSources(AtlasLoader.EmbeddedSources()));

    /// <summary>The shipped (embedded) atlas, built once per process.</summary>
    public static AtlasCatalog Shipped => ShippedLazy.Value;

    /// <summary>Builds from JSON sources. Entries with validator issues are LEFT OUT (listed in <see cref="Issues"/>), never half-used.</summary>
    public static AtlasCatalog FromSources(IReadOnlyList<AtlasSource> sources, ValidatorOptions? options = null)
    {
        var load = AtlasLoader.Load(sources);
        var issues = AtlasValidator.Validate(load, options);
        var bad = new HashSet<string>(issues.Where(i => i.Id is not null).Select(i => i.Id!), StringComparer.Ordinal);
        var actions = load.Actions.Where(r => r.Dto.Id is not null && !bad.Contains(r.Dto.Id)).Select(r => Compile(r, EntryStatus.Shipped)).ToList();
        var known = actions.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var playbooks = load.Playbooks.Where(p => p.Dto.Id is not null && !bad.Contains(p.Dto.Id)).Select(Compile)
            .Where(p => p.Diagnose.Concat(p.Fixes).Concat(p.Verify).All(s => known.Contains(s.ActionId))).ToList();
        return new AtlasCatalog(actions, playbooks, Array.Empty<AtlasAction>(), AtlasLoader.HashOf(sources), issues);
    }

    /// <summary>This catalogue plus the learned overlay (only ACTIVE learned entries are looked up; a learned id equal to a shipped id is skipped
    /// and reported: LearnedStore already renames such entries, so this is defence in depth).</summary>
    public AtlasCatalog WithLearned(IEnumerable<AtlasAction> learned, IEnumerable<AtlasIssue>? overlayIssues = null)
    {
        var actions = new List<AtlasAction>(Actions.Where(a => !a.IsLearned));
        var ids = actions.Select(a => a.Id).ToHashSet(StringComparer.Ordinal);
        var inactive = new List<AtlasAction>();
        var issues = new List<AtlasIssue>(Issues.Where(i => i.File != "learned"));
        foreach (var l in learned)
        {
            if (ids.Contains(l.Id)) { issues.Add(new AtlasIssue("AT07", "learned", l.Id, "a learned entry cannot replace a shipped id; it was not loaded")); continue; }
            if (l.Status == EntryStatus.Active) { actions.Add(l); ids.Add(l.Id); }
            else inactive.Add(l);
        }
        if (overlayIssues is not null) issues.AddRange(overlayIssues);
        return new AtlasCatalog(actions, Playbooks, inactive, BaseHash, issues);
    }

    public AtlasAction? Get(string? id) => id is not null && _byId.TryGetValue(id, out var a) ? a : null;

    /// <summary>The variant of an action for one OS (O(1)), or null.</summary>
    public AtlasVariant? Get(string os, string id) => Get(id)?.For(os);

    public AtlasPlaybook? GetPlaybook(string? id) => id is not null && _playbooks.TryGetValue(id, out var p) ? p : null;

    public IReadOnlyList<AtlasAction> ByDomain(string domain) => _byDomain.TryGetValue(domain, out var l) ? l : Array.Empty<AtlasAction>();

    public IReadOnlyList<AtlasHit> Find(string? query, string os, int topK = 5, bool includeUnavailable = false) =>
        Index.Find(query, os, topK, includeUnavailable);

    // ---- compile one raw record (already validated) ----

    public static AtlasAction Compile(RawAction r, EntryStatus status)
    {
        var a = r.Dto;
        var args = (a.Args ?? new()).Select(x => new AtlasArg(x.Name!, x.Type!, x.Required, x.Pattern, x.Min, x.Max,
            (IReadOnlyList<string>?)x.Values ?? Array.Empty<string>(), x.Sensitive, x.Hint ?? "", x.AllowLeadingDash)).ToList();
        var variants = new Dictionary<string, AtlasVariant>(StringComparer.Ordinal);
        foreach (var (os, v) in r.Resolved) variants[os] = CompileVariant(os, v);
        var st = a.Learned is { } m
            ? m.Status switch { "active" => EntryStatus.Active, "retired" => EntryStatus.Retired, _ => EntryStatus.Quarantined }
            : status;
        return new AtlasAction(a.Id!, a.Domain!, a.Title ?? a.Id!, a.Summary ?? "", Intents(a.Intents), args,
            a.Confirm is { } c ? new AtlasConfirm(c.En ?? "", c.Hi ?? "", c.Hinglish ?? "") : null, variants,
            (IReadOnlyList<string>?)a.Tags ?? Array.Empty<string>(), st, a.Learned, r.File, a.ExampleArgs);
    }

    public static AtlasVariant CompileVariant(string os, VariantDto v) => new(os, v.Method ?? "not_available", v.Shell ?? "none",
        (IReadOnlyList<string>?)v.Argv ?? Array.Empty<string>(), v.Uri, v.Api, v.Shortcut, (IReadOnlyList<string>?)v.Steps ?? Array.Empty<string>(),
        v.Privilege ?? "user", v.Risk switch { "L2" => AtlasRisk.L2, "L1" => AtlasRisk.L1, _ => AtlasRisk.L3 },   // unknown risk = L3
        v.Reversible ?? false, v.Irreversible ?? false, AtlasStepRef.From(v.Undo), AtlasStepRef.From(v.Verify), v.OutputParse ?? "text",
        (IReadOnlyList<string>?)v.Requires ?? Array.Empty<string>(), v.Since, v.Until, v.Source, v.Verified ?? "REFERENCE_ONLY", v.VerifiedEvidence,
        v.Reason, v.Notes, Math.Clamp(v.TimeoutS ?? 30, 1, 300));

    private static AtlasIntents Intents(IntentsDto? i) => new((IReadOnlyList<string>?)i?.En ?? Array.Empty<string>(),
        (IReadOnlyList<string>?)i?.Hi ?? Array.Empty<string>(), (IReadOnlyList<string>?)i?.Hinglish ?? Array.Empty<string>());

    private static AtlasPlaybook Compile(RawPlaybook r)
    {
        var p = r.Dto;
        static AtlasPlaybookStep Step(PlaybookStepDto s) => new(s.ActionId!, (IReadOnlyDictionary<string, string>?)s.Args ?? new Dictionary<string, string>(),
            s.Why, s.Risk switch { "L2" => AtlasRisk.L2, "L3" => AtlasRisk.L3, null => AtlasRisk.L1, _ => AtlasRisk.L1 },   // diagnose / verify carry no risk (validated L1); fixes are validated to state one
            s.Confirm is { } c ? new AtlasConfirm(c.En ?? "", c.Hi ?? "", c.Hinglish ?? "") : null, s.When);
        return new AtlasPlaybook(p.Id!, p.Title ?? p.Id!, p.Summary ?? "", Intents(p.Intents), (p.Diagnose ?? new()).Select(Step).ToList(),
            (IReadOnlyList<string>?)p.Hints ?? Array.Empty<string>(), (p.Fixes ?? new()).Select(Step).ToList(), (p.Verify ?? new()).Select(Step).ToList(), r.File);
    }
}
