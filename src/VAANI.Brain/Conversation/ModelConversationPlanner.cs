// The model-backed conversation planner (W3Aa): ONE model call (persona system prompt + situation + sentence) -> a validated plan packet.
// Same call pattern as VAANI.Brain.Ears.EarsService.AskModelAsync: the model gets a token that is cancelled at the timeout AND the call is
// raced with Task.WhenAny, so a model that ignores the token still times out; caller cancellation is a typed error, not an exception;
// the abandoned call's later exception is observed. Never throws.
// 2026-12-13 (tester PC: the cloud brain, a non-streaming 27B / Qwen4-35B-A3B, was cut off at 12 s on every turn): the budget may come from
// a source that is read at EACH call (the wiring gives a long, configurable budget while the route reaches a remote / cloud brain, the old 12 s
// for a local one). A call on a long budget that is still running after SlowNoticeAfter raises SlowNotice once (the UI says it is waiting).
// The reply text of a valid plan passes FeminineVoiceGuard (Vaani always speaks in the female first person) before anyone shows or speaks it.

namespace VAANI.Brain.Conversation;

public sealed class ModelConversationPlanner : IConversationPlanner
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(12);

    /// <summary>How long a call on a budget longer than <see cref="DefaultTimeout"/> runs before <see cref="SlowNotice"/> is raised.</summary>
    public static readonly TimeSpan SlowNoticeAfter = TimeSpan.FromSeconds(2);

    private readonly Func<ModelRequest, CancellationToken, Task<string>>? _model;
    private readonly TimeSpan _timeout;
    private readonly Func<TimeSpan>? _timeoutSource;
    private readonly TimeProvider _time;

    public ModelConversationPlanner(Func<ModelRequest, CancellationToken, Task<string>>? model, TimeSpan? timeout = null)
    {
        _model = model;
        var t = timeout ?? DefaultTimeout;
        _timeout = t > TimeSpan.Zero ? t : DefaultTimeout;
        _time = TimeProvider.System;
    }

    /// <summary>The budget is read from <paramref name="timeoutSource"/> at every call (a value that is not positive, or a source that throws, means <see cref="DefaultTimeout"/>).
    /// <paramref name="time"/> drives the budget and the slow notice (tests: a manual clock).</summary>
    public ModelConversationPlanner(Func<ModelRequest, CancellationToken, Task<string>>? model, Func<TimeSpan> timeoutSource, TimeProvider? time = null)
    {
        _model = model;
        _timeoutSource = timeoutSource ?? throw new ArgumentNullException(nameof(timeoutSource));
        _timeout = DefaultTimeout;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The budget the next call gets.</summary>
    public TimeSpan Timeout => CurrentTimeout();

    /// <summary>Raised once per call when the budget is longer than <see cref="DefaultTimeout"/> (a remote brain) and the model has not answered after
    /// <see cref="SlowNoticeAfter"/>. Runs on a timer thread; an exception in it is ignored.</summary>
    public Action? SlowNotice { get; init; }

    private TimeSpan CurrentTimeout()
    {
        if (_timeoutSource is null) return _timeout;
        try { var t = _timeoutSource(); return t > TimeSpan.Zero ? t : DefaultTimeout; }
        catch (Exception) { return DefaultTimeout; }
    }

    /// <summary>The most model calls one plan may take: the first call and ONE retry after an unusable reply.</summary>
    public const int MaxAttempts = 2;

    /// <summary>A retry is only started while at least this much of the budget is left (a retry that cannot finish only wastes the brain's time).</summary>
    public static readonly TimeSpan RetryMinRemaining = TimeSpan.FromSeconds(1);

    /// <summary>Characters of the raw reply kept in the SUPPORT-mode text log for an unusable reply (redacted by the log writer). Never in normal mode.</summary>
    public const int SupportRawChars = 400;

    /// <summary>Whether ONE retry follows an unusable reply (a near-valid reply: a repair reminder that names the missing / broken fields, see
    /// <see cref="PlanRepair"/>; otherwise the generic reminder). Null (default) = only on a remote budget (longer than <see cref="DefaultTimeout"/>):
    /// the local 12 s brain keeps its one-call-per-turn behaviour.</summary>
    public bool? RetryOnUnusable { get; init; }

    /// <summary>Whether support mode is on (default: the process-wide <see cref="VAANI.Diagnostics.SupportMode"/>). Tests set it without touching global state.</summary>
    public Func<bool> SupportModeOn { get; init; } = static () => VAANI.Diagnostics.SupportMode.IsOn;

    public async Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        try
        {
            if (ct.IsCancellationRequested) return new PlannerResult(null, PlannerErrors.Cancelled);
            if (_model is null) return new PlannerResult(null, PlannerErrors.NoModel) { Detail = "no model route configured" };
            context ??= ConversationContext.Empty;
            var request = ConversationPrompt.BuildRequest(userText, context);

            var budget = CurrentTimeout();
            var startedAt = _time.GetTimestamp();
            using var budgetCts = new CancellationTokenSource(budget, _time);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct, budgetCts.Token);

            ITimer? slow = null;
            if (SlowNotice is { } notice && budget > DefaultTimeout)
                slow = _time.CreateTimer(_ => { try { notice(); } catch (Exception) { /* a listener never breaks the turn */ } }, null, SlowNoticeAfter, System.Threading.Timeout.InfiniteTimeSpan);
            using (slow)
            {
                PlannerResult? firstUnusable = null;
                var next = request;
                for (var attempt = 1; attempt <= MaxAttempts; attempt++)
                {
                    var info = ModelReplyCapture.Begin();
                    var (raw, failure) = await CallOnceAsync(next, cts, ct, budget).ConfigureAwait(false);
                    if (failure is not null)
                    {
                        // an empty reply arrives as the delegate's typed "empty text" failure: it is an unusable REPLY (shape empty), not a dead brain
                        if (failure.Error == PlannerErrors.ModelFailed && info.EmptyReply) raw = "";
                        else
                        {
                            // the retry did not get an answer (timeout / failure): the first reply's reason is the real one; a caller cancel stays a cancel
                            if (firstUnusable is not null && failure.Error != PlannerErrors.Cancelled)
                                return firstUnusable with { Detail = firstUnusable.Detail + " (retry: " + failure.Error + ")" };
                            return failure with { Attempts = attempt };
                        }
                    }

                    var a = Assess(raw, context);
                    if (a.Rejection is { } rejected)
                    {
                        // a well-formed answer whose act is not in the action catalogue / breaks its schema. 2026-12-15 (examiner: an invalid action ended the turn
                        // and the real task never started): ONE more attempt that names the validation error; still invalid -> the engine asks the person honestly
                        var left = budget - _time.GetElapsedTime(startedAt);
                        if (attempt < MaxAttempts && (RetryOnUnusable ?? budget > DefaultTimeout) && !cts.IsCancellationRequested && left >= RetryMinRemaining)
                        {
                            VAANI.Diagnostics.VaaniLog.Info("brain.action_retry", new { code = new VAANI.Brain.Actions.ActionCheck(rejected, "").Wire, attempt });
                            next = request with { Prompt = ConversationPrompt.ActionRepairReminder(a.Reason) + "\n" + request.Prompt };
                            // if the retry gets no usable answer, THIS rejection is the honest outcome (the engine asks the person), never a "brain down" line
                            firstUnusable = new PlannerResult(null, PlannerErrors.Invalid) { Detail = a.Reason, Shape = a.Shape, Attempts = attempt, Rejection = rejected, RejectedLanguage = a.RejectedLanguage };
                            continue;
                        }
                        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("planner_attempts", attempt);
                        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("action_rejected", new VAANI.Brain.Actions.ActionCheck(rejected, "").Wire);
                        // owner 2026-12-15 (mail live run): the typed reason names the action and the argument (catalogue names only, never the values)
                        if (rejected != VAANI.Brain.Actions.ActionCheckCode.BadArg)
                            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("action_rejected_reason", ConversationText.Clip(a.Reason, 160));
                        return new PlannerResult(null, PlannerErrors.Invalid) { Detail = a.Reason, Shape = a.Shape, Attempts = attempt, Rejection = rejected, RejectedLanguage = a.RejectedLanguage };
                    }
                    if (a.Plan is not null)
                    {
                        if (a.Rescued) LogUnusable(a, raw, attempt, info, rescued: a.Rescued, retried: false);
                        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("planner_attempts", attempt);
                        if (a.Rescued) VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("brain_rescued", a.Shape);
                        var plan = a.Plan.ReplyText is { Length: > 0 } reply ? a.Plan with { ReplyText = FeminineVoiceGuard.ApplyAndLog(reply) } : a.Plan;
                        // FW language class: a reply in the wrong SCRIPT for the person's setting (Devanagari while the setting is Hinglish) is asked for ONCE
                        // more with a short instruction naming the script; the second answer is used only when it is valid and in the right script
                        var setting = context.LanguageHint;
                        if (setting is VAANI.Core.Models.LanguageCode.English or VAANI.Core.Models.LanguageCode.Hindi or VAANI.Core.Models.LanguageCode.Hinglish
                            && plan.ReplyText is { Length: > 0 } said && ReplyScript.Violates(said, setting)
                            && attempt < MaxAttempts && !cts.IsCancellationRequested && budget - _time.GetElapsedTime(startedAt) >= RetryMinRemaining)
                        {
                            var again = request with { Prompt = ReplyScript.RewriteReminder(setting) + "\n" + request.Prompt };
                            var (raw2, failure2) = await CallOnceAsync(again, cts, ct, budget).ConfigureAwait(false);
                            var a2 = failure2 is null ? Assess(raw2, context) : null;
                            var fixedPlan = a2?.Plan is { } p2 && p2.ReplyText is { Length: > 0 } r2 && !ReplyScript.Violates(r2, setting) ? p2 with { ReplyText = FeminineVoiceGuard.ApplyAndLog(r2) } : null;
                            VAANI.Diagnostics.VaaniLog.Info("brain.reply_script", new { setting = setting.ToString(), repaired = fixedPlan is not null });
                            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("planner_attempts", attempt + 1);
                            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("reply_script", fixedPlan is not null ? "repaired" : "kept");
                            if (fixedPlan is not null) return new PlannerResult(fixedPlan, null) { Attempts = attempt + 1 };
                            return new PlannerResult(plan, null) { Shape = a.Rescued ? a.Shape : null, Rescued = a.Rescued, Attempts = attempt + 1 };
                        }
                        return new PlannerResult(plan, null) { Shape = a.Rescued ? a.Shape : null, Rescued = a.Rescued, Attempts = attempt };
                    }

                    var remaining = budget - _time.GetElapsedTime(startedAt);
                    var retry = attempt < MaxAttempts && (RetryOnUnusable ?? budget > DefaultTimeout) && !cts.IsCancellationRequested && remaining >= RetryMinRemaining;
                    // a NEAR-VALID reply (an object that missed / broke named fields, or was cut off) gets a repair reminder naming exactly those fields
                    var problems = retry ? PlanRepair.Diagnose(raw, a) : PlanRepairProblems.None;
                    if (retry) next = ConversationPrompt.BuildRepairRequest(request, problems);
                    LogUnusable(a, raw, attempt, info, rescued: false, retried: retry, repair: problems.IsEmpty ? null : problems.Describe());
                    VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("brain_unusable", a.Shape);
                    VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("planner_attempts", attempt);
                    var error = raw.Length == 0 && info.EmptyReply ? PlannerErrors.ModelFailed : PlannerErrors.Invalid;
                    var unusable = new PlannerResult(null, error) { Detail = a.Reason, Shape = a.Shape, Attempts = attempt };
                    if (!retry) return firstUnusable is null ? unusable : firstUnusable.Rejection is not null ? firstUnusable with { Attempts = attempt } : unusable with { Attempts = attempt };
                    firstUnusable = unusable;
                }
                return firstUnusable ?? new PlannerResult(null, PlannerErrors.Invalid);
            }
        }
        catch (Exception e)
        {
            // documented never to throw: an internal fault is a model failure of this turn, the conversation goes on
            return new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = Message(e) };
        }
    }

    /// <summary>One model call raced against the budget. Returns the reply text, or the typed failure.</summary>
    private async Task<(string Raw, PlannerResult? Failure)> CallOnceAsync(ModelRequest request, CancellationTokenSource cts, CancellationToken caller, TimeSpan budget)
    {
        Task<string>? call;
        try { call = _model!(request, cts.Token); }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { return ("", Stopped(caller, budget)); }
        catch (Exception e) { return ("", new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = Message(e) }); }
        if (call is null) return ("", new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = "the model returned no answer task" });

        var stopped = Task.Delay(System.Threading.Timeout.Infinite, cts.Token);
        var winner = await Task.WhenAny(call, stopped).ConfigureAwait(false);
        if (winner != call)
        {
            Observe(call);
            return ("", Stopped(caller, budget));
        }
        Observe(stopped);
        if (call.IsCanceled || (call.IsFaulted && call.Exception?.InnerException is OperationCanceledException))
        {
            if (cts.IsCancellationRequested) return ("", Stopped(caller, budget));
            return ("", new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = "the model call was cancelled by the model route" });
        }
        if (call.IsFaulted) return ("", new PlannerResult(null, PlannerErrors.ModelFailed) { Detail = Message(call.Exception!) });
        return (call.Result ?? "", null);
    }

    /// <summary>How a raw reply was judged: the plan (strict, or after normalisation) or the shape class of why it is unusable.</summary>
    public sealed record ReplyAssessment(ConversationPlanPacket? Plan, string? Shape, string? Wrapper, bool Rescued, IReadOnlyList<string> Repairs, string? Reason)
    {
        /// <summary>The act was rejected by the action catalogue (the answer itself was well-formed).</summary>
        public VAANI.Brain.Actions.ActionCheckCode? Rejection { get; init; }
        public VAANI.Core.Models.LanguageCode? RejectedLanguage { get; init; }
    }

    /// <summary>Strict validation first; only when that fails, <see cref="PlanReplyNormalizer"/> and the SAME strict validation again. Pure, never throws.</summary>
    public static ReplyAssessment Assess(string? raw, ConversationContext? context)
    {
        var strict = ConversationPlanValidator.Validate(raw, context);
        if (strict.Packet is not null) return new(strict.Packet, null, null, false, Array.Empty<string>(), null);
        if (strict.Rejection is { } r0) return new(null, PlanReplyShapes.SchemaInvalid("action"), null, false, Array.Empty<string>(), strict.Reason) { Rejection = r0, RejectedLanguage = strict.RejectedLanguage };
        var norm = PlanReplyNormalizer.Normalize(raw);
        var structural = strict.Reason is "no answer" or "answer too large" or "the answer is not one JSON object" or "root is not an object";
        if (norm.Json is null)
        {
            var shape = norm.FailShape ?? PlanReplyShapes.SchemaInvalid(PlanReplyShapes.FieldOf(strict.Reason));
            return new(null, shape, norm.Wrapper, false, norm.Repairs, strict.Reason);
        }
        var again = ConversationPlanValidator.ValidateObject(norm.Json, context);
        if (again.Rejection is { } r1) return new(null, PlanReplyShapes.SchemaInvalid("action"), norm.Wrapper, false, norm.Repairs, again.Reason) { Rejection = r1, RejectedLanguage = again.RejectedLanguage };
        if (again.Packet is not null)
        {
            var shape = norm.Wrapper ?? (!structural ? PlanReplyShapes.SchemaInvalid(PlanReplyShapes.FieldOf(strict.Reason))
                : norm.Repairs.Count > 0 ? PlanReplyShapes.SchemaInvalid("syntax") : PlanReplyShapes.NoJson);
            return new(again.Packet, shape, norm.Wrapper, true, norm.Repairs, strict.Reason);
        }
        return new(null, PlanReplyShapes.SchemaInvalid(PlanReplyShapes.FieldOf(again.Reason)), norm.Wrapper, false, norm.Repairs, again.Reason);
    }

    /// <summary>brain.unusable: shape class, length, finish_reason, model id, rescued / retried - NEVER the reply text. Support mode only: the first
    /// <see cref="SupportRawChars"/> characters through the support text log (the writer redacts them).</summary>
    private void LogUnusable(ReplyAssessment a, string raw, int attempt, ModelReplyInfo info, bool rescued, bool retried, string? repair = null)
    {
        try
        {
            VAANI.Diagnostics.VaaniLog.Info("brain.unusable", new
            {
                shape = a.Shape, wrapper = a.Wrapper, rescued, retried, attempt, length = raw.Length, repairs = a.Repairs.Count == 0 ? null : string.Join(",", a.Repairs),
                finish_reason = info.FinishReason, model = info.Model, provider = info.ProviderId, repair_ask = repair,
            });
            bool support;
            try { support = SupportModeOn(); } catch (Exception) { support = false; }
            if (support && raw.Length > 0)
            {
                var n = Math.Min(SupportRawChars, raw.Length);
                if (n < raw.Length && n > 0 && char.IsHighSurrogate(raw[n - 1])) n--;
                VAANI.Diagnostics.VaaniLog.SupportText("brain.unusable.raw", new { shape = a.Shape, attempt, length = raw.Length },
                    new Dictionary<string, string> { ["raw_head"] = raw[..n] });
            }
        }
        catch (Exception) { /* logging never breaks the turn */ }
    }

    private static PlannerResult Stopped(CancellationToken caller, TimeSpan budget) =>
        caller.IsCancellationRequested ? new PlannerResult(null, PlannerErrors.Cancelled)
            : new PlannerResult(null, PlannerErrors.Timeout) { Detail = $"no answer within {budget.TotalSeconds:0.#} s" };

    private static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    // the message only, never the stack
    private static string Message(Exception e)
    {
        var x = e is AggregateException { InnerExceptions.Count: 1 } a ? a.InnerExceptions[0] : e;
        return string.IsNullOrWhiteSpace(x.Message) ? x.GetType().Name : x.Message;
    }
}
