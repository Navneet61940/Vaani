// The atlas as one service for the app: shipped base + learned overlay merged, the host OS, the planner SHORTLIST (top-K ids with one line and the
// argument names, <= 600 characters: the planner prompt never carries the atlas itself), the plain-words EXPLANATION for any OS, the offline
// REFLEX (a sure, read-only, argument-free match for the current OS when no model can answer), the troubleshooting PLAYBOOK runner (read-only
// diagnose steps only; fixes are proposals) and DISCOVERY of a command that is not in the atlas (read-only probe -> quarantined draft ->
// deterministic promotion of read-only drafts).
using System.Text;

namespace VAANI.OsAtlas;

public sealed record PlaybookStepResult(string ActionId, string Status, string Output, string? Display);

public sealed record PlaybookFixProposal(int Order, string ActionId, AtlasRisk Risk, AtlasConfirm? Confirm, string? When, string? Display, bool RunnableHere);

public sealed record PlaybookReport(string PlaybookId, IReadOnlyList<PlaybookStepResult> Diagnose, IReadOnlyList<string> Hints, IReadOnlyList<PlaybookFixProposal> Fixes);

public sealed class OsAtlasService
{
    public const int ShortlistMaxChars = 600;
    private readonly AtlasCatalog _shipped;
    private readonly LearnedStore? _learned;
    private readonly AtlasExecutor _executor;
    private readonly IHelpProbe? _probe;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private AtlasCatalog _merged;
    private IReadOnlySet<string> _shippedIds;

    public OsAtlasService(AtlasCatalog shipped, OsHost host, AtlasExecutor executor, LearnedStore? learned = null, IHelpProbe? probe = null, TimeProvider? time = null)
    {
        _shipped = shipped ?? throw new ArgumentNullException(nameof(shipped));
        Host = host ?? throw new ArgumentNullException(nameof(host));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _learned = learned;
        _probe = probe;
        _time = time ?? TimeProvider.System;
        _shippedIds = shipped.Actions.Select(a => a.Id).Concat(shipped.Playbooks.Select(p => p.Id)).ToHashSet(StringComparer.Ordinal);
        _merged = shipped;
        if (_learned is not null)
        {
            try { _learned.Load(); } catch (Exception) { /* a broken overlay never breaks lookup: the shipped base stays */ }
            Rebuild();
            _learned.Changed += Rebuild;
        }
    }

    public OsHost Host { get; }
    public AtlasCatalog Catalog { get { lock (_gate) return _merged; } }
    public AtlasCatalog Shipped => _shipped;
    public LearnedStore? Learned => _learned;
    public AtlasExecutor Executor => _executor;
    public IReadOnlySet<string> ShippedIds => _shippedIds;

    private void Rebuild()
    {
        if (_learned is null) return;
        AtlasCatalog next;
        try
        {
            var (entries, issues) = _learned.Compiled(_shippedIds);
            // a learned entry runs only on the OS it was learned on (its other variants are not_available by construction)
            next = _shipped.WithLearned(entries, issues);
        }
        catch (Exception ex) { next = _shipped.WithLearned(Array.Empty<AtlasAction>(), new[] { new AtlasIssue("AT00", "learned", null, "overlay ignored: " + ex.GetType().Name) }); }
        lock (_gate) _merged = next;
    }

    // ------------------------------------------------------------------ planner shortlist

    /// <summary>The planner's candidate list for one sentence: one line per hit "id(arg, arg?) - summary [asks]", at most <see cref="ShortlistMaxChars"/>
    /// characters, only entries usable or explainable on the current OS. Empty = nothing relevant (the prompt then carries no atlas at all).</summary>
    public string Shortlist(string? sentence, int topK = 5)
    {
        var hits = Catalog.Find(sentence, Host.Os, topK, includeUnavailable: false);
        if (hits.Count == 0) return "";
        var top = hits[0].Score;
        var sb = new StringBuilder();
        foreach (var h in hits.Where(h => h.Score >= top * 0.35))
        {
            var line = Line(h, CanElevate);
            if (sb.Length + line.Length + 1 > ShortlistMaxChars) break;
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(line);
        }
        return sb.ToString();
    }

    private static string Line(AtlasHit h, bool canElevate = false)
    {
        if (h.Playbook is { } p) return $"{p.Id} - {Clip(p.Summary, 70)} [troubleshoot]";
        var a = h.Action!;
        var args = string.Join(", ", a.Args.Select(x => x.Name + (x.Required ? "" : "?")));
        var v = h.Variant;
        var tag = v is null ? "" : v.Risk == AtlasRisk.L3 ? " [asks]" : v.NeedsElevation ? (canElevate ? " [admin: asks]" : " [admin: explain]") : !v.IsCommand ? " [explain]" : "";
        return $"{a.Id}({args}) - {Clip(a.Summary, 70)}{tag}";
    }

    // ------------------------------------------------------------------ offline reflex

    public const double ReflexMinScore = 2.0, ReflexMargin = 1.5;

    /// <summary>The offline rung: a SURE match (score and margin over the next hit) of a read-only (L1), argument-free command for THIS OS that this
    /// host can run without elevation. Anything else = null (then the ladder asks the person one question).</summary>
    public AtlasHit? Reflex(string? sentence)
    {
        if (!Host.CanExecute) return null;
        var hits = Catalog.Find(sentence, Host.Os, 2, includeUnavailable: false);
        if (hits.Count == 0 || hits[0].Action is null) return null;
        var h = hits[0];
        if (h.Score < ReflexMinScore || (hits.Count > 1 && h.Score < hits[1].Score * ReflexMargin)) return null;
        if (!Catalog.Index.WholeIntentIn(h.Id, sentence)) return null;
        if (h.Variant?.OutputParse == "none") return null;   // opens a window / prints nothing: never from the offline rung
        var v = h.Variant;
        if (v is null || !v.IsCommand || v.Risk != AtlasRisk.L1 || v.NeedsElevation || h.Action!.Args.Any(a => a.Required)) return null;
        if (_learned?.IsDegraded(h.Id, Host.Os) == true) return null;
        return h;
    }

    // ------------------------------------------------------------------ explain

    /// <summary>How to do an action on an OS, in plain words (command line, URI, shortcut or the GUI steps, the admin need, the risk, undo and the
    /// verify step). Language-neutral facts; Vaani frames them in the person's language. Null = unknown id.</summary>
    public string? Explain(string id, string? os = null, IReadOnlyDictionary<string, string>? args = null)
    {
        os ??= Host.Os;
        var a = Catalog.Get(id);
        if (a is null)
        {
            var p = Catalog.GetPlaybook(id);
            return p is null ? null : ExplainPlaybook(p, os);
        }
        var v = a.For(os);
        var sb = new StringBuilder();
        sb.Append(a.Title).Append(" (").Append(os).Append("): ");
        if (v is null || !v.Available) { sb.Append("not possible on ").Append(os).Append(". ").Append(v?.Reason ?? ""); return sb.ToString().Trim(); }
        var specs = a.Args.ToDictionary(x => x.Name, StringComparer.Ordinal);
        var values = args ?? new Dictionary<string, string>();
        switch (v.Method)
        {
            case "cli": sb.Append("command (").Append(v.Shell).Append("): ").Append(CommandBuilder.Display(v.Argv, values, specs)); break;
            case "uri": sb.Append("open: ").Append(v.Uri); break;
            case "shortcut": sb.Append("Shortcuts action: ").Append(v.Shortcut); break;
            case "api": sb.Append("done by Vaani herself (").Append(v.Api).Append(')'); break;
        }
        if (v.Steps.Count > 0) sb.Append(v.Method == "gui_steps" ? "steps: " : "; or by hand: ").Append(string.Join(" > ", v.Steps));
        sb.Append(". Risk ").Append(v.Risk).Append(v.Risk switch { AtlasRisk.L1 => " (read only)", AtlasRisk.L2 => " (reversible change)", _ => " (serious)" });
        if (v.NeedsElevation) sb.Append(". Needs ").Append(v.Privilege == "root" ? "root (sudo)" : "an administrator terminal").Append(": you have to allow it yourself");
        if (v.Undo is { } u) sb.Append(". Undo: ").Append(u.ActionId ?? (u.Argv.Count > 0 ? string.Join(' ', u.Argv) : string.Join(" > ", u.Steps))).Append(u.Note is null ? "" : " (" + u.Note + ")");
        else if (v.Irreversible) sb.Append(". It cannot be undone");
        if (v.Verify is { } ver) sb.Append(". Check: ").Append(ver.ActionId ?? (ver.Argv.Count > 0 ? string.Join(' ', ver.Argv) : ver.Note ?? string.Join(" > ", ver.Steps)));
        if (v.Requires.Count > 0) sb.Append(". Needs: ").Append(string.Join(", ", v.Requires));
        if (!string.IsNullOrWhiteSpace(v.Notes)) sb.Append(". Note: ").Append(v.Notes);
        return sb.ToString();
    }

    private string ExplainPlaybook(AtlasPlaybook p, string os)
    {
        var sb = new StringBuilder(p.Title).Append(": first I check (read only): ");
        sb.Append(string.Join("; ", p.Diagnose.Select(s => Catalog.Get(s.ActionId)?.Title ?? s.ActionId)));
        sb.Append(". Then possible fixes, one by one with your yes: ").Append(string.Join("; ", p.Fixes.Select(f => (Catalog.Get(f.ActionId)?.Title ?? f.ActionId) + " (" + f.Risk + ")")));
        return sb.ToString();
    }

    // ------------------------------------------------------------------ run (after the permission layer)

    /// <summary>Runs an action on THIS host. On "command missing" the variant is marked degraded and the sibling variant (windows11 &lt;-&gt; windows10)
    /// is tried once when it is a different command; the result says which OS variant ran.</summary>
    public async Task<AtlasExecResult> RunAsync(string id, IReadOnlyDictionary<string, string>? args, CancellationToken ct)
    {
        var cat = Catalog;
        var r = await _executor.RunAsync(cat, Host, id, args, ct).ConfigureAwait(false);
        if (r.Ran) { _learned?.ClearDegraded(id, Host.Os); return r; }
        if (!r.CommandMissing) return r;
        _learned?.MarkDegraded(id, Host.Os, $"{r.Plan?.Display}: {Clip(r.Output, 160)}");
        if (OsHost.SiblingOf(Host.Os) is { } sib && cat.Get(id) is { } a && a.For(sib) is { IsCommand: true } sv && a.For(Host.Os) is { } cur
            && !sv.Argv.SequenceEqual(cur.Argv) && !sv.NeedsElevation && sv.Risk <= cur.Risk)
        {
            var siblingHost = Host with { Os = sib };
            var r2 = await _executor.RunAsync(cat, siblingHost, id, args, ct).ConfigureAwait(false);
            return r2 with { UsedOs = sib, Detail = r2.Detail + $" (the {Host.Os} way was missing; the {sib} way was used)" };
        }
        return r;
    }

    /// <summary>OA decision B: an admin command can be started through the Windows consent prompt (UAC) in this process.</summary>
    public bool CanElevate => _executor.CanElevate && Host.CanExecute && AtlasVocabulary.IsWindows(Host.Os);

    /// <summary>Vaani already runs as administrator (Windows may show no permission window; she still asks first).</summary>
    public bool AlreadyElevated => _executor.AlreadyElevated;

    /// <summary>Runs an ADMIN action on this host through the Windows consent prompt (the caller asked the person first). No sibling retry.</summary>
    public Task<AtlasExecResult> RunElevatedAsync(string id, IReadOnlyDictionary<string, string>? args, CancellationToken ct) =>
        _executor.RunElevatedAsync(Catalog, Host, id, args, ct);

    // ------------------------------------------------------------------ playbooks

    /// <summary>Runs ONLY the read-only diagnose steps for this host (L1, no elevation, a command here); everything else is listed as "explain".
    /// The fixes come back as ordered proposals; none is run here.</summary>
    public async Task<PlaybookReport> DiagnoseAsync(string playbookId, CancellationToken ct)
    {
        var cat = Catalog;
        var p = cat.GetPlaybook(playbookId) ?? throw new ArgumentException("unknown playbook " + playbookId, nameof(playbookId));
        var results = new List<PlaybookStepResult>();
        foreach (var s in p.Diagnose)
        {
            var a = cat.Get(s.ActionId);
            var v = a?.For(Host.Os);
            if (a is null || v is null || !v.Available) { results.Add(new(s.ActionId, "not_on_this_os", v?.Reason ?? "", null)); continue; }
            if (!Host.CanExecute || !v.IsCommand || v.NeedsElevation || v.Risk != AtlasRisk.L1)
            {
                results.Add(new(s.ActionId, v.NeedsElevation ? "needs_admin" : "explain", Explain(a.Id, Host.Os, s.Args) ?? "", null));
                continue;
            }
            var r = await RunAsync(a.Id, s.Args, ct).ConfigureAwait(false);
            results.Add(new(s.ActionId, r.Ran ? "ran" : "failed:" + r.Code, r.Output, r.Plan?.Display));
        }
        var fixes = p.Fixes.Select((f, i) =>
        {
            var a = cat.Get(f.ActionId);
            var v = a?.For(Host.Os);
            var display = v is { IsCommand: true } ? CommandBuilder.Display(v.Argv, f.Args, a!.Args.ToDictionary(x => x.Name, StringComparer.Ordinal)) : v?.Uri ?? null;
            return new PlaybookFixProposal(i + 1, f.ActionId, f.Risk, f.Confirm, f.When, display, Host.CanExecute && v is { IsCommand: true } && !v.NeedsElevation);
        }).ToList();
        return new PlaybookReport(p.Id, results, p.Hints, fixes);
    }

    // ------------------------------------------------------------------ discovery

    /// <summary>A command the atlas lacks: read-only probe on THIS device -> deterministic quarantined draft -> a read-only (L1) draft is promoted after
    /// a successful dry run (the probe itself is the help check). Anything else stays quarantined for the person. Null = nothing learned.</summary>
    public async Task<LearnResult?> DiscoverAsync(string commandName, CancellationToken ct)
    {
        if (_learned is null || _probe is null || !Host.CanExecute) return null;
        if (!_learned.Policy.IsOn) return new LearnResult(false, null, "learning_off", $"learning is switched off ({LearningPolicy.SettingKey})");
        var (exists, help) = await _probe.ProbeAsync(Host.Os, commandName, ct).ConfigureAwait(false);
        if (!exists) return new LearnResult(false, null, "not_found", $"'{Clip(commandName, 40)}' does not exist on this device");
        var draft = DraftBuilder.FromHelp(Host.Os, commandName, help, $"read-only probe on {Host.Os} build {Host.Build}: the command resolves and has help", _time.GetUtcNow());
        if (draft is null) return new LearnResult(false, null, "not_a_command_name", "only plain command names are learned");
        var added = _learned.AddDraft(draft, _shippedIds);
        if (!added.Ok || added.Id is null) return added;
        var risk = draft.Variants![Host.Os].Risk;
        if (risk != "L1") return added;
        return LearnedPromotion.TryPromote(_learned, added.Id, new PromotionEvidence(DryRunOk: true, Detail: "help probe succeeded (read only)"), _shippedIds);
    }

    /// <summary>New tools on this device since the last snapshot (or an OS build change): names only, for drafts (rate-capped by the store).</summary>
    public (IReadOnlyList<string> Added, bool BuildChanged) InventoryDiff(IReadOnlyCollection<string> currentNames)
    {
        if (_learned is null) return (Array.Empty<string>(), false);
        var prev = _learned.ReadInventory();
        var now = new LearnedStore.InventorySnapshot(Host.Os, Host.Build, currentNames.OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList(), _time.GetUtcNow().ToString("o"));
        _learned.WriteInventory(now);
        if (prev is null) return (Array.Empty<string>(), false);
        var old = prev.Names.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return (currentNames.Where(n => !old.Contains(n)).ToList(), prev.Build != Host.Build || prev.Os != Host.Os);
    }

    private static string Clip(string? s, int max) => s is null ? "" : s.Length <= max ? s : s[..max];
}
