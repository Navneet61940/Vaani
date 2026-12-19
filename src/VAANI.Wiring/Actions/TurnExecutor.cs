// TurnExecutor (W4Ab) - executes a TurnResult. PUBLIC API SUMMARY (for VaaniRuntime / W4Aa):
//   new TurnExecutor(ActionPorts ports, PermissionManager permissions, Func<ModelRequest,CancellationToken,Task<string>>? confirmModel,
//                    TimeProvider? time = null, TimeSpan? pendingTtl = null /*default 2 min*/)
//   Task<ExecutionOutcome> ExecuteAsync(TurnResult result, string turnId, CancellationToken ct)
//        outcome.ToTurnView(result, now) gives the IVaaniRuntime TurnView; outcome.SpokenReply is what to speak (null = nothing extra);
//        outcome.ActFailure is the honest typed reason when an act / work / remember could not run; outcome.Confirm is set when the
//        action is HELD for the user's yes/no (nothing was executed).
//   Task<PendingResolution> TryResolvePendingAsync(string userText, CancellationToken ct)
//        call this FIRST on every new user turn. Handled=false -> no pending question (or the answer was unrelated): plan the turn normally.
//        Handled=true -> Outcome is the result of the confirmation (executed / denied / asked again / expired). ExpiredNotice (if any) is a
//        plain sentence to tell the user that an older question was dropped.
//   Task StopAllAsync() / void StopAll()   E-STOP: work cancelled, speech, lip-sync, listening stopped (this side), pending cleared, THEN IServerStop.
//   Task WhenWorkIdleAsync()               completes when no work item is running (shutdown / tests)
//   IReadOnlyList<WorkItemView> WorkItems; bool HasPending
//   event Action<ConfirmRequest>? ConfirmRequested   forward to IVaaniRuntime.ConfirmRequested
//   event Action<WorkItemView>? WorkChanged          forward to IVaaniRuntime.WorkChanged
// Rules: stop_all / stop_speech / cancel_one run FIRST, with no queue, no permission prompt and no kill-switch check (stopping is always allowed).
// Every other act, work and remember is checked by PermissionManager before anything happens; the kill switch wins over everything
// (including a confirmation the user already gave). Level-3 without a standing grant and Level-4 are NOT run: a plain-language confirm
// request is emitted and the action is held; the NEXT user turn answers it through a model call (ConfirmationResolver, closed packet),
// never keywords. Pending rule: one pending action at a time (a new one replaces the old, which is reported as dropped); an unrelated
// turn leaves it pending; it is dropped after 2 unrelated turns or after the TTL; an unclear / low-confidence answer asks again, at
// most 3 asks in total, then it is dropped and nothing is done.
// This class never reads the user's words except to hand them to the confirmation model; decisions come from TurnResult only.
using System.Collections.Concurrent;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.Actions;

public sealed record ExecutionOutcome(string TurnId, string? SpokenReply, bool NeedsConfirmation, ConfirmRequest? Confirm, string? ActFailure,
    IReadOnlyList<WorkItemView> WorkStarted)
{
    public TurnView ToTurnView(TurnResult result, DateTimeOffset at) => new(TurnId, result, SpokenReply, NeedsConfirmation, Confirm, ActFailure, at);
}

public sealed record PendingResolution(bool Handled, ExecutionOutcome? Outcome, string? ExpiredNotice)
{
    public static PendingResolution NotHandled { get; } = new(false, null, null);
}

public sealed class TurnExecutor : IAsyncDisposable
{
    public const int MaxAsks = 3;
    public const int MaxUnrelated = 2;
    public static readonly TimeSpan DefaultPendingTtl = TimeSpan.FromMinutes(2);

    private static readonly IReadOnlyList<WorkItemView> NoWork = Array.Empty<WorkItemView>();

    private readonly ActionPorts _ports;
    private readonly PermissionManager _permissions;
    private readonly ConfirmationResolver _resolver;
    private readonly TimeProvider _time;
    private readonly TimeSpan _ttl;
    private readonly CancellationTokenSource _life = new();
    private readonly object _sync = new();
    private readonly ConcurrentDictionary<string, WorkEntry> _items = new();
    private PendingAction? _pending;
    private int _workSeq;
    private int _confirmSeq;

    private readonly TaskSession? _session;

    public TurnExecutor(ActionPorts ports, PermissionManager permissions, Func<ModelRequest, CancellationToken, Task<string>>? confirmModel,
        TimeProvider? time = null, TimeSpan? pendingTtl = null, TaskSession? session = null)
    {
        _session = session;
        _ports = ports ?? throw new ArgumentNullException(nameof(ports));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _resolver = new ConfirmationResolver(confirmModel);
        _time = time ?? TimeProvider.System;
        _ttl = pendingTtl ?? DefaultPendingTtl;
    }

    public event Action<ConfirmRequest>? ConfirmRequested;
    public event Action<WorkItemView>? WorkChanged;

    public bool HasPending { get { lock (_sync) return _pending is not null; } }

    /// <summary>2026-12-15: the action names that have a handler in this runtime ("what can you do?" is answered from these, never from a promise).</summary>
    public IReadOnlyList<string> HandlerNames => _ports.Handlers.Select(h => h.Name).ToList();

    // 2026-12-15 (owner report: after "nhi" she asked the same question again): the offer the person just refused. The failure ladder's own offer of the
    // SAME action + target is not made again while it is fresh; the person's own new request is never blocked by it
    private (string Action, string Target, DateTimeOffset At)? _lastDenied;

    public IReadOnlyList<WorkItemView> WorkItems
    {
        get
        {
            List<WorkItemView> history;
            lock (_sync) history = _history.ToList();
            return history.Concat(_items.Values.OrderBy(e => e.Seq).Select(View)).ToList();
        }
    }

    // ---- EXD-05: work records survive a restart (WorkRecordStore, set by the runtime factory) ----

    /// <summary>Where every work item is written on creation and on each state change. Null = in memory only (unit tests).</summary>
    public VAANI.Storage.WorkRecordStore? WorkRecords { get; set; }

    /// <summary>The id of this process run in the work-record store.</summary>
    public string RunId { get; } = "run-" + Guid.NewGuid().ToString("N");

    private readonly List<WorkItemView> _history = new();
    private Task _persistTail = Task.CompletedTask;
    private volatile bool _shuttingDown;

    /// <summary>The finished work of earlier runs (shown read-only, ids "h-&lt;rowid&gt;"). Called once at start-up by the factory.</summary>
    public void LoadHistory(IEnumerable<WorkItemView> earlier)
    {
        lock (_sync) { _history.Clear(); _history.AddRange(earlier.Where(v => v.State is WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled)); }
    }

    /// <summary>Maps a stored record of an EARLIER run to a finished view: Done / Cancelled stay; Failed and Interrupted are shown as Failed.</summary>
    public static WorkItemView HistoryView(VAANI.Storage.WorkRecord r) => new("h-" + r.Rowid, r.Title, r.Progress,
        (r.EndedUtc ?? r.StartedUtc) - r.StartedUtc,
        r.State switch { "Done" => WorkItemState.Done, "Cancelled" => WorkItemState.Cancelled, _ => WorkItemState.Failed }, r.Result);

    /// <summary>The runtime is closing: from now on a cancelled running item is recorded as Interrupted (the person closed Vaani), not as cancelled by them.</summary>
    public void BeginShutdown() => _shuttingDown = true;

    /// <summary>True once the app is closing (work cancelled now ends because of the shutdown, not because the person stopped it).</summary>
    public bool ShuttingDown => _shuttingDown;

    private void Persist(WorkEntry e)
    {
        if (WorkRecords is not { } store) return;
        string state, progress; string? result; DateTimeOffset? ended; DateTimeOffset started; string title; string lang;
        lock (e)
        {
            var interrupted = _shuttingDown && e.State == WorkItemState.Cancelled;
            state = interrupted ? VAANI.Storage.WorkRecord.Interrupted : e.State.ToString();
            progress = interrupted ? ExecutorText.Interrupted(e.Lang) : e.Progress;
            result = e.Result; ended = e.Ended; started = e.Started; title = e.Title; lang = e.Lang.ToString();
        }
        lock (_sync)
        {
            var prev = _persistTail;
            _persistTail = Task.Run(async () =>
            {
                try { await prev.ConfigureAwait(false); } catch (Exception) { }
                try { await store.UpsertAsync(RunId, e.Id, title, state, progress, result, lang, started, ended).ConfigureAwait(false); }
                catch (Exception) { WorkRecordProblem = "the work list could not be saved, so it may not survive a restart"; }
            });
            _ = _persistTail.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
    }

    /// <summary>The last work-record write problem in plain words, or null.</summary>
    public string? WorkRecordProblem { get; private set; }

    /// <summary>Completes when every pending work-record write has finished.</summary>
    public async Task FlushWorkRecordsAsync()
    {
        Task t;
        lock (_sync) t = _persistTail;
        try { await t.ConfigureAwait(false); } catch (Exception) { }
    }

    /// <summary>The hash-chained audit writer (EXC-09): every act turn - run, held, refused or failed - and every stop-class action gets a row.
    /// An act whose "authorized" row cannot be written is NOT run (fail closed). Null = no audit (unit tests only; the runtime always sets it).</summary>
    public IActionAudit? Audit { get; set; }

    /// <summary>Reads the configured minimum speech-to-text confidence (setting voice.minConfidence); null / unreadable = 0.60. Clamped 0.30..0.95.</summary>
    public Func<CancellationToken, Task<double?>>? VoiceMinConfidenceSource { get; set; }

    private async Task<double> VoiceMinConfidenceAsync(CancellationToken ct)
    {
        if (VoiceMinConfidenceSource is not { } src) return PermissionManager.DefaultVoiceMinConfidence;
        try { return PermissionManager.ClampVoiceMinConfidence(await src(ct).ConfigureAwait(false)); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return PermissionManager.DefaultVoiceMinConfidence; }
    }

    // ------------------------------------------------------------------ execute

    /// <summary>Executes a typed turn (no speech-to-text confidence involved).</summary>
    public Task<ExecutionOutcome> ExecuteAsync(TurnResult result, string turnId, CancellationToken ct) => ExecuteAsync(result, turnId, TurnInput.Typed, ct);

    /// <summary>Executes a turn. <paramref name="input"/> says whether it was spoken and how sure the speech-to-text engine was:
    /// a spoken act / work / memory write below the configured confidence (default 0.60) or with no confidence FAILS SAFE (nothing is done,
    /// "please say it again" in the user's language); a spoken Level 3 / 4 act below 0.80 is held for a TYPED yes. Chat replies and stop
    /// orders are never blocked by confidence. An act / work / remember without a trigger and a why is refused (EXB-18, defence in depth).</summary>
    public async Task<ExecutionOutcome> ExecuteAsync(TurnResult result, string turnId, TurnInput input, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(result);
        input ??= TurnInput.Typed;
        var lang = result.Language;

        // 1. stopping is first-class: before queues, permissions, confidence and the kill switch (audited, never blocked)
        if (result.Action is { } stop && IsStop(stop.Action))
        {
            var o = await ExecuteStopAsync(stop, turnId, lang).ConfigureAwait(false);
            await AuditAsync(new ActionAuditRecord("vaani", stop.Action, PermissionTier.Level1Read, o.ActFailure is null ? "done" : "failed",
                WhyOf(result), TriggerOf(result, input), o.ActFailure is null ? null : "failure=" + o.ActFailure)).ConfigureAwait(false);
            return o;
        }

        if (result.Kind is TurnKind.Act or TurnKind.Work or TurnKind.Remember)
        {
            var what = result.Kind == TurnKind.Act ? result.Action?.Action ?? "act" : result.Kind.ToString().ToLowerInvariant();
            // 2. G12 defence in depth (EXB-18): no trigger or no why = nothing happens
            if (result.Trigger is null || string.IsNullOrWhiteSpace(result.Trigger.Value) || string.IsNullOrWhiteSpace(result.Why))
            {
                await AuditAsync(new ActionAuditRecord("vaani", what, PermissionTier.Level1Read, "refused_no_trigger",
                    "the decision carried no trigger and no why", TriggerOf(result, input))).ConfigureAwait(false);
                return Fail(turnId, ExecutorText.NoTrigger(lang));
            }
            // 3. voice confidence (EXC-07 / EXB-20): a low or unknown speech-to-text confidence never acts
            if (input.IsVoice)
            {
                var min = await VoiceMinConfidenceAsync(ct).ConfigureAwait(false);
                if (!PermissionManager.IsKnownConfidence(input.AsrConfidence) || input.AsrConfidence!.Value < min)
                {
                    await AuditAsync(new ActionAuditRecord("vaani", what, PermissionTier.Level1Read, "refused_low_asr_confidence",
                        WhyOf(result), TriggerOf(result, input),
                        "minimum=" + min.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + "; asked the person to say it again")).ConfigureAwait(false);
                    return Say(turnId, ExecutorText.NotSureHeard(lang));
                }
            }
        }

        switch (result.Kind)
        {
            case TurnKind.Reply:
                if (result.Error == ConversationErrors.ActionRejected && !string.IsNullOrWhiteSpace(result.ReplyText))
                {
                    // the planned act was not in the action catalogue (or broke its schema): nothing ran; the question to the person is the honest reason
                    await AuditAsync(new ActionAuditRecord("vaani", "act", PermissionTier.Level1Read, "refused_not_in_catalogue", WhyOf(result), TriggerOf(result, input))).ConfigureAwait(false);
                    return Fail(turnId, result.ReplyText!);
                }
                // FW honesty class: a reply (no act ran in this turn) that claims an effect gets the honest line ("maine abhi kuch nahi khola"); effects are
                // only ever stated from an act's verified result
                return Say(turnId, ClaimGuard.Honest(result.ReplyText, lang));
            case TurnKind.Act:
                if (result.Action is null) return Fail(turnId, ExecutorText.ActFailed(lang, "no action was given"));
                if (IsRefusedLadderOffer(result))
                {
                    await AuditAsync(new ActionAuditRecord("vaani", result.Action.Action, PermissionTier.Level1Read, "not_offered_again", WhyOf(result), TriggerOf(result, input),
                        "the person had just said no to this same offer")).ConfigureAwait(false);
                    return Say(turnId, ExecutorText.NotOfferedAgain(lang));
                }
                return await ExecuteActAsync(result.Action, turnId, lang, input, WhyOf(result), TriggerOf(result, input), ct, result.MustConfirm, result.Plan?.AlwaysAsk == true).ConfigureAwait(false);
            case TurnKind.Work:
                if (result.Work is null) return Fail(turnId, ExecutorText.ActFailed(lang, "no work was given"));
                var brief = result.Plan is { } plan
                    ? result.Work with { NeedsBigBrain = plan.NeedsBigBrain, BigBrainReason = plan.BigBrainReason ?? "", Privacy = plan.Privacy, PlannerConfidence = plan.Confidence }
                    : result.Work;
                return await ExecuteWorkAsync(brief, turnId, lang, WhyOf(result), TriggerOf(result, input)).ConfigureAwait(false);
            case TurnKind.Remember:
                if (result.Memory is null) return Fail(turnId, ExecutorText.ActFailed(lang, "nothing to remember was given"));
                return await ExecuteRememberAsync(result.Memory.Topic, result.Memory.Text, turnId, lang, WhyOf(result), TriggerOf(result, input), ct).ConfigureAwait(false);
            default:
                return Fail(turnId, ExecutorText.Unavailable(lang, result.Kind.ToString().ToLowerInvariant()));
        }
    }

    /// <summary>True when this act is the failure ladder's own offer (no brain understood the sentence) of the action + target the person refused within
    /// the pending-question time. A request the planner understood, or any other action / target, is never blocked.</summary>
    private bool IsRefusedLadderOffer(TurnResult r)
    {
        if (r.Action is not { } a || !r.MustConfirm || r.LadderSteps.Count == 0) return false;
        lock (_sync)
        {
            if (_lastDenied is not { } d) return false;
            if (_time.GetUtcNow() - d.At > _ttl) { _lastDenied = null; return false; }
            return string.Equals(d.Action, a.Action, StringComparison.Ordinal) && string.Equals(d.Target, a.Target ?? "", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static string WhyOf(TurnResult r) => string.IsNullOrWhiteSpace(r.Why) ? "(no why given)" : r.Why!;

    private static string TriggerOf(TurnResult r, TurnInput input) => r.Trigger is null
        ? input.Label + ": (no trigger given)"
        : input.Label + " " + (r.Trigger.Source == TriggerSource.StandingInstruction ? "standing instruction " : "user words ") + "\"" + r.Trigger.Value + "\"";

    /// <summary>Writes one audit row; false when it could not be written (or no audit is attached: then true, nothing to write).</summary>
    private async Task<bool> AuditAsync(ActionAuditRecord r)
    {
        if (Audit is not { } a) return true;
        try { return await a.RecordAsync(r).ConfigureAwait(false); }
        catch (Exception) { return false; }
    }

    private static bool IsStop(string name) => name is "stop_all" or "stop_speech" or "cancel_one";

    private async Task<ExecutionOutcome> ExecuteStopAsync(ActionRequest a, string turnId, LanguageCode lang)
    {
        switch (a.Action)
        {
            case "stop_all":
            {
                string? failure;
                if (StopOrder is { } order)
                {
                    var srv = await order(CancellationToken.None).ConfigureAwait(false);
                    failure = srv.State == ServerStopState.Failed ? ExecutorText.ServerStopFailed(lang) : null;
                }
                else failure = (await StopAllCoreAsync(lang).ConfigureAwait(false)).Failure;
                return failure is null ? Say(turnId, ExecutorText.StoppedAll(lang)) : new ExecutionOutcome(turnId, null, false, null, failure, NoWork);
            }
            case "stop_speech":
            {
                var errs = StopSpeechSteps();
                return errs.Count == 0 ? Say(turnId, ExecutorText.StoppedSpeech(lang))
                    : Fail(turnId, ExecutorText.ActFailed(lang, string.Join("; ", errs)));
            }
            default: // cancel_one
            {
                var entry = FindRunning(a.Target);
                if (entry is null) return Fail(turnId, ExecutorText.CancelNotFound(lang));
                CancelEntry(entry);
                return Say(turnId, ExecutorText.CancelledOne(lang, entry.Title));
            }
        }
    }

    /// <summary>Target = work id, else exactly the title (case-insensitive). An empty target cancels the only running item when there is exactly one.</summary>
    private WorkEntry? FindRunning(string? target)
    {
        var active = _items.Values.Where(e => !e.IsTerminal).ToList();
        if (string.IsNullOrWhiteSpace(target)) return active.Count == 1 ? active[0] : null;
        var t = target.Trim();
        return active.FirstOrDefault(e => e.Id == t)
            ?? active.FirstOrDefault(e => string.Equals(e.Title, t, StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ stop

    public void StopAll() => StopAllAsync().GetAwaiter().GetResult();

    /// <summary>This machine first (work, speech, lip-sync, listening, pending question), then the server stop. Returns the typed server outcome.</summary>
    public async Task<ServerStopResult> StopAllAsync() => (await StopAllCoreAsync(LanguageCode.English).ConfigureAwait(false)).Server;

    /// <summary>The permission manager (kill switch) this executor obeys; the runtime builds the ONE E-STOP over it.</summary>
    public PermissionManager Permissions => _permissions;

    /// <summary>The server stop port of this executor (null = none connected).</summary>
    public IServerStop? ServerStop => _ports.Server;

    /// <summary>When set, a spoken/typed "stop everything" order runs this (the runtime's single E-STOP) instead of the executor's own stop.</summary>
    public Func<CancellationToken, Task<ServerStopResult>>? StopOrder { get; set; }

    /// <summary>The machine-side half of the E-STOP only (no server call): work cancelled, speech, lip-sync, listening stopped, pending cleared.
    /// Used as a callback of the one E-STOP so the server is asked LAST by that service. Returns the honest failure sentence or null.</summary>
    public string? StopLocal(LanguageCode lang = LanguageCode.English)
    {
        foreach (var e in _items.Values.Where(e => !e.IsTerminal).ToList()) CancelEntry(e);
        var errs = StopSpeechSteps();
        Safe(() => _ports.Speech?.StopListening(), errs);
        lock (_sync) _pending = null;
        return errs.Count == 0 ? null : ExecutorText.ActFailed(lang, string.Join("; ", errs));
    }

    /// <summary>Cancels one work item by id or title. False when nothing active matches.</summary>
    public bool CancelWork(string idOrTitle)
    {
        var entry = FindRunning(idOrTitle);
        if (entry is null) return false;
        CancelEntry(entry);
        return true;
    }

    private async Task<(string? Failure, ServerStopResult Server)> StopAllCoreAsync(LanguageCode lang, CancellationToken ct = default)
    {
        string? failure = StopLocal(lang); // local side first
        ServerStopResult server;
        if (_ports.Server is { } port)
        {
            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                cts.CancelAfter(TimeSpan.FromSeconds(5));
                server = await port.StopAsync(cts.Token).ConfigureAwait(false) ?? new ServerStopResult(ServerStopState.Failed, "Server stop returned no result.");
            }
            catch (Exception ex) { server = new ServerStopResult(ServerStopState.Failed, $"{port.Name} stop threw {ex.GetType().Name}."); }
            if (server.State == ServerStopState.Failed)
                failure = failure is null ? ExecutorText.ServerStopFailed(lang) : failure + " " + ExecutorText.ServerStopFailed(lang);
        }
        else server = new ServerStopResult(ServerStopState.NotConfigured, "No server stop is configured.");
        return (failure, server);
    }

    private List<string> StopSpeechSteps()
    {
        var errs = new List<string>();
        Safe(() => _ports.Speech?.StopSpeech(), errs);
        Safe(() => _ports.Speech?.StopLipSync(), errs);
        return errs;
    }

    private static void Safe(Action a, List<string> errs)
    {
        try { a(); } catch (Exception ex) { errs.Add(ex.Message); }
    }

    // ------------------------------------------------------------------ acts + permissions

    private static bool IsSensitive(PermissionTier t) => t is PermissionTier.Level3Execute or PermissionTier.Level4Sensitive;

    /// <param name="mustConfirm">The turn says this act is confirmed by the person first whatever its tier (every act of the small self brain,
    /// TurnResult.MustConfirm): it is held like an ask-each-time action, a standing grant does not cover it.</param>
    /// <param name="alwaysAsk">The plan says the sentence was NOT the person's own order (ConversationPlanPacket.AlwaysAsk, open list item 6): held like an action that asks
    /// each time by itself, so a running task session cannot lift it either.</param>
    private async Task<ExecutionOutcome> ExecuteActAsync(ActionRequest a, string turnId, LanguageCode lang, TurnInput input, string why, string trigger, CancellationToken ct,
        bool mustConfirm = false, bool alwaysAsk = false)
    {
        if (_permissions.IsKillSwitchEngaged)
        {
            _session?.Stop("kill_switch");
            await AuditAsync(new ActionAuditRecord("vaani", a.Action, PermissionTier.Level1Read, "refused_kill_switch", why, trigger)).ConfigureAwait(false);
            return Fail(turnId, ExecutorText.KillSwitch(lang));
        }
        var handler = _ports.Handlers.FirstOrDefault(h => string.Equals(h.Name, a.Action, StringComparison.OrdinalIgnoreCase));
        if (handler is null)
        {
            await AuditAsync(new ActionAuditRecord("vaani", a.Action, PermissionTier.Level1Read, "refused_unavailable", why, trigger)).ConfigureAwait(false);
            return Fail(turnId, ExecutorText.Unavailable(lang, a.Action));
        }

        // owner 2026-12-15 (mail): a handler that must look things up before its card (address book, attachment sizes, mail account) says at once when
        // the request cannot be done as asked: nothing is held, nothing runs
        if (handler is IRequestPreparingHandler ph)
        {
            string? cannot;
            try { cannot = await ph.PrepareAsync(a, lang, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) { cannot = ExecutorText.ActFailed(lang, ex.Message); }
            if (cannot is { Length: > 0 })
            {
                await AuditAsync(new ActionAuditRecord(handler.Actor, a.Action, handler.Tier, "refused_cannot", why, trigger, "reason=" + cannot)).ConfigureAwait(false);
                return Fail(turnId, cannot);
            }
        }

        // the risk of THIS request (a folder outside the profile, an uncommon site, an app name that only looks similar) may be higher than the handler's base tier
        ActionRisk? risk = null;
        if (handler is IRequestRiskHandler rh)
        {
            try { risk = rh.RiskOf(a, lang); } catch (Exception) { risk = new ActionRisk(PermissionTier.Level3Execute, true); }   // unknown risk = ask
        }
        var tier = risk is { } rk && rk.Tier > handler.Tier ? rk.Tier : handler.Tier;
        var baseAsks = handler.AsksEachTime || risk?.AsksEachTime == true || alwaysAsk;
        var asksEachTime = baseAsks || mustConfirm;
        // Skydive S1: a running task session (the person's own yes to a closed scope, for a limited time) lifts ONLY the small brain's "ask first" (mustConfirm) for a
        // low-risk window / screen act. Never an action that asks each time by itself, never above Level 2, never outside the scope list (TaskSession.TryCover).
        string? sessionId = null;
        if (asksEachTime && !baseAsks && mustConfirm && _session is not null && _session.TryCover(a.Action, tier, baseAsks, out sessionId)) asksEachTime = false;
        var description = risk?.Description is { Length: > 0 } rd ? rd
            : handler is IAsyncDescribingHandler ah ? await ah.DescribeAsync(a, ct).ConfigureAwait(false) : handler.Describe(a);
        // a spoken Level 3 / 4 request below 0.80 needs a TYPED yes, whatever standing grant exists (EXC-07)
        var needsTypedYes = input.IsVoice && IsSensitive(tier)
            && !(PermissionManager.IsKnownConfidence(input.AsrConfidence) && input.AsrConfidence!.Value >= PermissionManager.VoiceSensitiveConfidence);
        var decision = _permissions.Authorize(handler.Actor, description, tier, explicitUserConfirmed: false,
            isVoiceInput: input.IsVoice, asrConfidence: input.IsVoice ? input.AsrConfidence : null, secondaryPin: null, atlas: risk?.GuardScope);
        VAANI.Diagnostics.VaaniLog.Info("safety.permission", new { actor = handler.Actor, action = a.Action, tier = tier.ToString(), allowed = decision.Allowed, needs_confirmation = decision.RequiresExplicitConfirmation, typed_yes_needed = needsTypedYes, voice = input.IsVoice });
        if (decision.Allowed && !asksEachTime && !needsTypedYes)
            return await RunAuditedAsync(handler, a, description, approved: false, turnId, lang, why, trigger, ct, tier, sessionId).ConfigureAwait(false);
        if (!decision.Allowed && !decision.RequiresExplicitConfirmation)
        {
            await AuditAsync(new ActionAuditRecord(handler.Actor, a.Action, tier, "refused", why, trigger, "what=" + description + "; reason=" + decision.Reason)).ConfigureAwait(false);
            return Fail(turnId, ExecutorText.NotAllowed(lang, decision.Reason));
        }

        // needs the user's yes (Level 3 without a grant, Level 4, an ask-each-time action, or a spoken sensitive act): hold, do NOT execute.
        // A device action (catalogue entry with a localized handler) asks in ONE natural sentence naming the action and target in the person's
        // language ("D:\Work folder khol doon?", "Mujhe crome nahi mila, par Google Chrome install hai. Google Chrome khol doon?");
        // the older handlers keep the "Do you want me to do this: ...?" frame.
        var natural = risk?.ConfirmLine is { Length: > 0 } rl ? rl
            : handler is ILocalizedActionHandler && VAANI.Brain.Actions.ActionCatalog.Find(a.Action) is not null ? VAANI.Brain.Actions.ActionCatalog.ConfirmLine(a, lang) : null;
        var question = needsTypedYes ? ExecutorText.ConfirmTyped(lang, description) : natural ?? ExecutorText.Confirm(lang, description);
        var confirm = new ConfirmRequest("c" + Interlocked.Increment(ref _confirmSeq), question, lang, description);
        string? replaced = null;
        lock (_sync)
        {
            if (_pending is not null) replaced = ExecutorText.Replaced(lang);
            _pending = new PendingAction(handler, a, confirm, turnId, _time.GetUtcNow()) { RequireTypedYes = needsTypedYes, Why = why, Trigger = trigger, Tier = tier, Lang = lang, GuardScope = risk?.GuardScope };
        }
        await AuditAsync(new ActionAuditRecord(handler.Actor, a.Action, tier, needsTypedYes ? "held_for_typed_yes" : "held_for_yes", why, trigger, "what=" + description)).ConfigureAwait(false);
        Raise(confirm);
        return new ExecutionOutcome(turnId, question, true, confirm, replaced, NoWork);
    }

    /// <summary>Writes the "authorized" row FIRST (an act that cannot be audited is not run), runs the handler, then writes the result row.</summary>
    private async Task<ExecutionOutcome> RunAuditedAsync(IActionHandler h, ActionRequest a, string description, bool approved, string turnId, LanguageCode lang,
        string why, string trigger, CancellationToken ct, PermissionTier? tierOverride = null, string? sessionId = null)
    {
        var tier = tierOverride ?? h.Tier;
        var extra = "what=" + description + (approved ? "; the person said yes" : "") + (sessionId is null ? "" : "; session=" + sessionId);
        if (!await AuditAsync(new ActionAuditRecord(h.Actor, a.Action, tier, "authorized", why, trigger, extra)).ConfigureAwait(false))
            return Fail(turnId, ExecutorText.AuditFailed(lang));
        ExecutionOutcome o;
        ActionRequest? followUp;
        HandlerWork? work;
        try { (o, followUp, work) = await RunHandlerAsync(h, a, approved, turnId, lang, ct).ConfigureAwait(false); }
        catch (OperationCanceledException)
        {
            await AuditAsync(new ActionAuditRecord(h.Actor, a.Action, tier, "cancelled", why, trigger, extra)).ConfigureAwait(false);
            throw;
        }
        await AuditAsync(new ActionAuditRecord(h.Actor, a.Action, tier, o.ActFailure is null ? "done" : "failed", why, trigger,
            o.ActFailure is null ? extra : extra + "; failure=" + o.ActFailure)).ConfigureAwait(false);
        if (followUp is not null) return await HoldFollowUpAsync(o, followUp, turnId, lang, why, trigger, ct).ConfigureAwait(false);
        if (work is not null && o.ActFailure is null) return await StartHandlerWorkAsync(o, work, h, a, turnId, lang, why, trigger).ConfigureAwait(false);
        return o;
    }

    /// <summary>RF 2026-12-14 (repo_fix): the action ran (after the person's yes) and hands long work to the work list: the SAME work path as planned
    /// work (work card, progress, per-item stop, E-STOP, work record), audited as "work.start". The kill switch still wins.</summary>
    private async Task<ExecutionOutcome> StartHandlerWorkAsync(ExecutionOutcome done, HandlerWork work, IActionHandler h, ActionRequest a, string turnId, LanguageCode lang, string why, string trigger)
    {
        if (_permissions.IsKillSwitchEngaged)
        {
            await AuditAsync(new ActionAuditRecord("work", "work.start", PermissionTier.Level2Assist, "refused", why, trigger, "reason=kill switch; from=" + a.Action)).ConfigureAwait(false);
            return Fail(turnId, ExecutorText.KillSwitch(lang));
        }
        var brief = new WorkBrief(work.Title, WorkCategory.Code, TaskSize.Large, 0) { Title = work.Title };
        var started = ExecuteWorkCore(brief, turnId, lang, new HandlerWorkRunner(work));
        await AuditAsync(new ActionAuditRecord("work", "work.start", PermissionTier.Level2Assist, "started", why, trigger,
            "from=" + a.Action + "; actor=" + h.Actor)).ConfigureAwait(false);
        var spoken = string.Join("\n", new[] { done.SpokenReply, started.SpokenReply }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return new ExecutionOutcome(turnId, spoken.Length == 0 ? null : spoken, false, null, null, started.WorkStarted);
    }

    /// <summary>WT 2026-12-14 (web_form_task): the handler reached its next hard gate. The follow-up request goes through the SAME act path with
    /// mustConfirm (permission check, guard, audit "held_for_yes", the confirmation card); it is never run here. The person hears what was done
    /// and then the question. A follow-up of another action name is refused (a handler can only continue itself).</summary>
    private async Task<ExecutionOutcome> HoldFollowUpAsync(ExecutionOutcome done, ActionRequest followUp, string turnId, LanguageCode lang, string why, string trigger, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(followUp.Action)) return done;
        var held = await ExecuteActAsync(followUp, turnId, lang, TurnInput.Typed, why, trigger + "; next step of the same task", ct, mustConfirm: true).ConfigureAwait(false);
        var spoken = string.Join("\n", new[] { done.SpokenReply, held.SpokenReply }.Where(t => !string.IsNullOrWhiteSpace(t)));
        return new ExecutionOutcome(turnId, spoken.Length == 0 ? null : spoken, held.NeedsConfirmation, held.Confirm, done.ActFailure ?? (held.NeedsConfirmation ? null : held.ActFailure), done.WorkStarted);
    }

    private async Task<(ExecutionOutcome Outcome, ActionRequest? FollowUp, HandlerWork? Work)> RunHandlerAsync(IActionHandler h, ActionRequest a, bool approved, string turnId, LanguageCode lang, CancellationToken ct)
    {
        try
        {
            var r = h is ILocalizedActionHandler lh ? await lh.RunAsync(a, approved, lang, ct).ConfigureAwait(false) : await h.RunAsync(a, approved, ct).ConfigureAwait(false);
            // a follow-up continues the SAME action only (never a door to another handler), or one the handler declares it chains to (screenshot ->
            // mail); either way it is HELD with mustConfirm by HoldFollowUpAsync, never run here
            var next = r.FollowUp is { } f && (string.Equals(f.Action, a.Action, StringComparison.Ordinal)
                || (h is IChainingHandler ch && ch.ChainsTo.Contains(f.Action, StringComparer.Ordinal))) ? f : null;
            if (r.Succeeded) return (Say(turnId, string.IsNullOrWhiteSpace(r.Spoken) ? ExecutorText.Done(lang) : r.Spoken), next, r.Work);
            return (Fail(turnId, string.IsNullOrWhiteSpace(r.Spoken) ? ExecutorText.ActFailed(lang, r.Detail) : r.Spoken!), next, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return (Fail(turnId, ExecutorText.ActFailed(lang, ex.Message)), null, null); }
    }

    // ------------------------------------------------------------------ pending confirmation

    public Task<PendingResolution> TryResolvePendingAsync(string userText, CancellationToken ct) => TryResolvePendingAsync(userText, TurnInput.Typed, ct);

    /// <summary>Answers the pending question. A SPOKEN yes runs the action only when it was heard well enough: below the configured
    /// minimum confidence (or unknown) "please say it again"; for a Level 3 / 4 action below 0.80, or a question that asked for a typed
    /// answer, "please type yes". A spoken no is always accepted (nothing is done).</summary>
    public async Task<PendingResolution> TryResolvePendingAsync(string userText, TurnInput input, CancellationToken ct)
    {
        input ??= TurnInput.Typed;
        PendingAction? p;
        lock (_sync) p = _pending;
        if (p is null) return PendingResolution.NotHandled;
        var lang = p.Confirm.Language;

        if (_time.GetUtcNow() - p.CreatedAt > _ttl)
        {
            DropIfSame(p);
            return new PendingResolution(false, null, ExecutorText.DroppedUnanswered(lang));   // no model call for an expired question
        }

        var answer = await _resolver.ResolveAsync(p.Confirm.PlainQuestion, userText ?? "", ct).ConfigureAwait(false);
        switch (answer.Kind)
        {
            case ConfirmAnswerKind.Confirm:
            {
                if (input.IsVoice)
                {
                    var known = PermissionManager.IsKnownConfidence(input.AsrConfidence);
                    var min = await VoiceMinConfidenceAsync(ct).ConfigureAwait(false);
                    if (!known || input.AsrConfidence!.Value < min)
                        return new(true, new ExecutionOutcome(p.TurnId, ExecutorText.NotSureHeard(lang), true, p.Confirm, null, NoWork), null);
                    if (p.RequireTypedYes || (IsSensitive(p.Tier) && input.AsrConfidence.Value < PermissionManager.VoiceSensitiveConfidence))
                        return new(true, new ExecutionOutcome(p.TurnId, ExecutorText.TypeYes(lang), true, p.Confirm, null, NoWork), null);
                }
                if (!DropIfSame(p)) return PendingResolution.NotHandled;
                var trigger = p.Trigger + "; confirmed: " + input.Label + " \"" + ConversationTextClip(userText) + "\"";
                if (_permissions.IsKillSwitchEngaged)
                {
                    await AuditAsync(new ActionAuditRecord(p.Handler.Actor, p.Request.Action, p.Tier, "refused_kill_switch", p.Why, trigger)).ConfigureAwait(false);
                    return new(true, Fail(p.TurnId, ExecutorText.KillSwitch(lang)), null);
                }
                var d = _permissions.Authorize(p.Handler.Actor, p.Confirm.ActionSummary, p.Tier, explicitUserConfirmed: true,
                    isVoiceInput: input.IsVoice, asrConfidence: input.IsVoice ? input.AsrConfidence : null, secondaryPin: null, atlas: p.GuardScope);
                if (!d.Allowed)
                {
                    await AuditAsync(new ActionAuditRecord(p.Handler.Actor, p.Request.Action, p.Tier, "refused", p.Why, trigger, "reason=" + d.Reason)).ConfigureAwait(false);
                    return new(true, Fail(p.TurnId, d.RequiresExplicitConfirmation ? ExecutorText.NeedsPin(lang) : ExecutorText.NotAllowed(lang, d.Reason)), null);
                }
                // OA decision A: the audit row says that the guard's veto over the fixed atlas command was lifted by THIS yes
                var summary = d.AtlasGuardRelaxed ? p.Confirm.ActionSummary + "; guard veto lifted by the person's explicit yes to the exact atlas command" : p.Confirm.ActionSummary;
                return new(true, await RunAuditedAsync(p.Handler, p.Request, summary, approved: true, p.TurnId, p.Lang ?? lang, p.Why, trigger, ct, p.Tier).ConfigureAwait(false), null);
            }
            case ConfirmAnswerKind.Deny:
                lock (_sync) _lastDenied = (p.Request.Action, p.Request.Target ?? "", _time.GetUtcNow());
                if (DropIfSame(p))
                    await AuditAsync(new ActionAuditRecord(p.Handler.Actor, p.Request.Action, p.Tier, "denied_by_person", p.Why,
                        p.Trigger + "; answered: " + input.Label)).ConfigureAwait(false);
                return new(true, Say(p.TurnId, ExecutorText.Denied(lang)), null);
            case ConfirmAnswerKind.Unrelated:
                lock (_sync)
                {
                    p.Unrelated++;
                    if (p.Unrelated > MaxUnrelated && ReferenceEquals(_pending, p))
                    {
                        _pending = null;
                        return new PendingResolution(false, null, ExecutorText.DroppedUnanswered(lang));
                    }
                }
                return PendingResolution.NotHandled;
            default: // Unclear: ask again, bounded
            {
                bool giveUp;
                lock (_sync) { giveUp = p.Asks >= MaxAsks; if (!giveUp) p.Asks++; if (giveUp && ReferenceEquals(_pending, p)) _pending = null; }
                if (giveUp) return new(true, Fail(p.TurnId, ExecutorText.Expired(lang)), null);
                var again = ExecutorText.AskAgain(lang, p.Confirm.ActionSummary);
                var req = p.Confirm with { PlainQuestion = again };
                lock (_sync) p.Confirm = req;
                Raise(req);
                return new(true, new ExecutionOutcome(p.TurnId, again, true, req, null, NoWork), null);
            }
        }
    }

    private bool DropIfSame(PendingAction p)
    {
        lock (_sync)
        {
            if (!ReferenceEquals(_pending, p)) return false;
            _pending = null;
            return true;
        }
    }

    // ------------------------------------------------------------------ work

    private async Task<ExecutionOutcome> ExecuteWorkAsync(WorkBrief brief, string turnId, LanguageCode lang, string why, string trigger)
    {
        var refusal = WorkRefusal(brief, lang);
        if (refusal is not null)
        {
            await AuditAsync(new ActionAuditRecord("work", "work.start", PermissionTier.Level2Assist, "refused", why, trigger, "reason=" + refusal)).ConfigureAwait(false);
            return Fail(turnId, refusal);
        }
        var o = ExecuteWorkCore(brief, turnId, lang);
        await AuditAsync(new ActionAuditRecord("work", "work.start", PermissionTier.Level2Assist, o.ActFailure is null ? "started" : "failed", why, trigger,
            "category=" + brief.Category.ToString().ToLowerInvariant())).ConfigureAwait(false);
        return o;
    }

    private string? WorkRefusal(WorkBrief brief, LanguageCode lang)
    {
        if (_permissions.IsKillSwitchEngaged) return ExecutorText.KillSwitch(lang);
        if (_ports.Work is not { } runner) return ExecutorText.Unavailable(lang, "work");
        if (!runner.Supports(brief.Category)) return ExecutorText.Unavailable(lang, brief.Category.ToString().ToLowerInvariant() + " work");
        var d = _permissions.Authorize("work", "start background work: " + brief.Goal, PermissionTier.Level2Assist, explicitUserConfirmed: false);
        return d.Allowed ? null : ExecutorText.NotAllowed(lang, d.Reason);
    }

    /// <summary>The work item's title (FW work class 2026-12-14: titles were the English goal cut mid-word, "...authenticatio."): the planner's short title
    /// in the reply language, else the goal; whole words only, at most 60 characters ("…" when shortened), never split inside an emoji / grapheme (EXD-04).</summary>
    public static string WorkTitle(WorkBrief brief) =>
        VAANI.App.Interact.TextCut.CutAtWord(brief.Title is { Length: > 0 } t ? t : brief.Goal, 60);

    private ExecutionOutcome ExecuteWorkCore(WorkBrief brief, string turnId, LanguageCode lang, IWorkRunner? runnerOverride = null)
    {
        var runner = runnerOverride ?? _ports.Work!;

        var title = WorkTitle(brief);
        var seq = Interlocked.Increment(ref _workSeq);
        var entry = new WorkEntry("w" + seq, seq, title, lang, brief.Category == WorkCategory.Research,
            CancellationTokenSource.CreateLinkedTokenSource(_life.Token), _time.GetUtcNow());
        entry.Progress = ExecutorText.Queued(lang);
        _items[entry.Id] = entry;
        Persist(entry);
        Raise(View(entry));
        entry.Run = Task.Run(() => RunWorkAsync(entry, runner, brief));
        // EXL-01: the run is fire-and-forget for the turn; its exception (if any escaped) is observed, never an unobserved task exception
        _ = entry.Run.ContinueWith(static t => _ = t.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return new ExecutionOutcome(turnId, ExecutorText.WorkStarted(lang, title), false, null, null, new[] { View(entry) });
    }

    private async Task RunWorkAsync(WorkEntry e, IWorkRunner runner, WorkBrief brief)
    {
        if (!Transition(e, WorkItemState.Running, ExecutorText.Progress(e.Lang, e.Research, 0, 0), null, onlyFrom: WorkItemState.Queued)) return;
        try
        {
            var r = await runner.RunAsync(brief, e.Lang,
                p => Transition(e, WorkItemState.Running, ExecutorText.Progress(e.Lang, e.Research, p.Done, p.Total), null, onlyFrom: WorkItemState.Running),
                e.Cts.Token).ConfigureAwait(false);
            if (r.Succeeded) Transition(e, WorkItemState.Done, ExecutorText.WorkDone(e.Lang), r.Text, null);
            else Transition(e, WorkItemState.Failed, ExecutorText.WorkFailed(e.Lang, r.Failure ?? "unknown"), r.Failure, null);
        }
        catch (OperationCanceledException) { Transition(e, WorkItemState.Cancelled, ExecutorText.WorkCancelled(e.Lang), null, null); }
        catch (Exception ex) { Transition(e, WorkItemState.Failed, ExecutorText.WorkFailed(e.Lang, ex.Message), ex.Message, null); }
    }

    /// <summary>Moves the item once; a terminal state is final (a runner that ends after a cancel never overwrites Cancelled).</summary>
    private bool Transition(WorkEntry e, WorkItemState to, string sentence, string? result, WorkItemState? onlyFrom)
    {
        WorkItemView view;
        lock (e)
        {
            if (e.IsTerminal) return false;
            if (onlyFrom is { } f && e.State != f) return false;
            e.State = to;
            e.Progress = sentence;
            if (result is not null) e.Result = result;
            if (e.IsTerminal) e.Ended = _time.GetUtcNow();
            view = View(e);
        }
        Persist(e);
        Raise(view);
        return true;
    }

    private void CancelEntry(WorkEntry e)
    {
        Transition(e, WorkItemState.Cancelled, ExecutorText.WorkCancelled(e.Lang), null, null);
        try { e.Cts.Cancel(); } catch (ObjectDisposedException) { }
    }

    private WorkItemView View(WorkEntry e)
    {
        lock (e) return new WorkItemView(e.Id, e.Title, e.Progress, (e.Ended ?? _time.GetUtcNow()) - e.Started, e.State, e.Result);
    }

    public async Task WhenWorkIdleAsync()
    {
        var runs = _items.Values.Select(e => e.Run).Where(t => t is not null).Select(t => t!).ToArray();
        try { await Task.WhenAll(runs).ConfigureAwait(false); } catch (Exception) { /* each run records its own failure */ }
    }

    // ------------------------------------------------------------------ remember

    private async Task<ExecutionOutcome> ExecuteRememberAsync(string topic, string text, string turnId, LanguageCode lang, string why, string trigger, CancellationToken ct)
    {
        var o = await RememberCoreAsync(topic, text, turnId, lang, ct).ConfigureAwait(false);
        await AuditAsync(new ActionAuditRecord("memory", "memory.save", PermissionTier.Level2Assist, o.ActFailure is null ? "done" : "failed_or_refused", why, trigger)).ConfigureAwait(false);
        return o;
    }

    private async Task<ExecutionOutcome> RememberCoreAsync(string topic, string text, string turnId, LanguageCode lang, CancellationToken ct)
    {
        if (_permissions.IsKillSwitchEngaged) return Fail(turnId, ExecutorText.KillSwitch(lang));
        if (_ports.Memory is not { } memory) return Fail(turnId, ExecutorText.Unavailable(lang, "remember"));
        var d = _permissions.Authorize("memory", "save a memory note", PermissionTier.Level2Assist, explicitUserConfirmed: false);
        if (!d.Allowed) return Fail(turnId, ExecutorText.NotAllowed(lang, d.Reason));
        try
        {
            var r = await memory.SaveAsync(topic, text, ct).ConfigureAwait(false);
            return r.Succeeded ? Say(turnId, ExecutorText.Remembered(lang)) : Fail(turnId, ExecutorText.MemoryFailed(lang, r.Detail));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Fail(turnId, ExecutorText.MemoryFailed(lang, ex.Message)); }
    }

    private static string ConversationTextClip(string? s)
    {
        var t = (s ?? "").Replace('\r', ' ').Replace('\n', ' ').Trim();
        if (t.Length <= 120) return t;
        var cut = char.IsHighSurrogate(t[119]) ? 119 : 120;
        return t[..cut];
    }

    // ------------------------------------------------------------------ helpers

    private static ExecutionOutcome Say(string turnId, string? text) => new(turnId, text, false, null, null, NoWork);
    private static ExecutionOutcome Fail(string turnId, string failure) => new(turnId, failure, false, null, failure, NoWork);

    private void Raise(ConfirmRequest c) { try { ConfirmRequested?.Invoke(c); } catch (Exception) { /* a subscriber fault never breaks execution */ } }
    private void Raise(WorkItemView v) { try { WorkChanged?.Invoke(v); } catch (Exception) { } }

    public async ValueTask DisposeAsync()
    {
        foreach (var e in _items.Values.Where(e => !e.IsTerminal).ToList()) CancelEntry(e);
        try { _life.Cancel(); } catch (ObjectDisposedException) { }
        await WhenWorkIdleAsync().ConfigureAwait(false);
        await FlushWorkRecordsAsync().ConfigureAwait(false);
        _life.Dispose();
    }

    private sealed class PendingAction(IActionHandler handler, ActionRequest request, ConfirmRequest confirm, string turnId, DateTimeOffset createdAt)
    {
        public IActionHandler Handler { get; } = handler;
        public ActionRequest Request { get; } = request;
        public ConfirmRequest Confirm { get; set; } = confirm;
        public string TurnId { get; } = turnId;
        public DateTimeOffset CreatedAt { get; } = createdAt;
        public int Asks { get; set; } = 1;
        public int Unrelated { get; set; }
        /// <summary>Created from a spoken Level 3 / 4 request below 0.80: only a TYPED yes runs it.</summary>
        public bool RequireTypedYes { get; init; }
        public string Why { get; init; } = "(no why given)";
        public string Trigger { get; init; } = "(no trigger given)";
        /// <summary>The tier this request was held at (the handler's, or higher for this request: IRequestRiskHandler).</summary>
        public PermissionTier Tier { get; init; } = handler.Tier;
        /// <summary>The language of the turn that asked (the handler answers in it after the yes).</summary>
        public LanguageCode? Lang { get; init; }
        /// <summary>OA decision A: the fixed OS-atlas command this question showed (null = not an atlas command).</summary>
        public VAANI.Security.AtlasCommandScope? GuardScope { get; init; }
    }

    private sealed class WorkEntry(string id, int seq, string title, LanguageCode lang, bool research, CancellationTokenSource cts, DateTimeOffset started)
    {
        public string Id { get; } = id;
        public int Seq { get; } = seq;
        public string Title { get; } = title;
        public LanguageCode Lang { get; } = lang;
        public bool Research { get; } = research;
        public CancellationTokenSource Cts { get; } = cts;
        public DateTimeOffset Started { get; } = started;
        public DateTimeOffset? Ended { get; set; }
        public WorkItemState State { get; set; } = WorkItemState.Queued;
        public string Progress { get; set; } = "";
        public string? Result { get; set; }
        public Task? Run { get; set; }
        public bool IsTerminal => State is WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled;
    }
}
