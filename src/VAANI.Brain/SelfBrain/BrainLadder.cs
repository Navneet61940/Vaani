// THE FAILURE LADDER (owner, Jarvis contract 2026-12-14 point 2: "never a dead end"). Wraps the main brain / model planner:
//   rung 1  the planner (big brain, hosting). A usable plan, a catalogue rejection (one question) or a caller cancel is returned UNCHANGED.
//   rung 2  when it is unreachable, not set up, too slow (its budget) or its answer is unusable after its own repair retry, the SAME turn
//           continues on Vaani's own small brain with the SHORT prompt (SelfBrainPrompt, grammar-constrained JSON):
//             reply / ask  -> a reply (ask = one clarifying question);
//             act          -> only a LIGHT catalogue act, and it is ALWAYS confirmed first (the engine sets MustConfirm); a serious act is never
//                             taken from the small brain (one question instead);
//             search       -> rung 3.
//   rung 3  the internet: a web_search act (the handler asks "internet par dhoondh loon?" when the sentence may be private or web search is not
//           on as a standing choice, then answers from the result naming the source; no result -> says so + one concrete question).
//           Also offered (always asked) when the small brain itself could not help, so the turn still ends with ONE concrete question.
//           2026-12-15 (owner report): the offer is made ONLY when the sentence can be a lookup about the world (LookupShape: not about her or the
//           person, not a bare yes / no, not an order); "tum kya kar sakte ho?" never becomes an internet offer.
//   rung 4  no internet offer: ONE concrete question (LadderReplies.FinalQuestion). When no brain can run at all (no brain key is set up /
//           unreachable AND the small brain cannot run) the turn is the degraded line that says plainly why and where to fix it
//           (LadderReplies.NoBrain: Settings > cloud brain) plus what she can still do; the runtime adds its "why no brain" note with the buttons.
// Every step is said short in front of the turn (LeadIn: "Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon.") and logged (ladder.step, no text).
// Never throws (an internal fault falls through to the next rung).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Brain.SelfBrain;

public sealed class BrainLadder : IConversationPlanner
{
    /// <summary>Default budget of one self-brain call (a cold start loads the 2B first: SB measured 4.3 s to the first token on a fresh server).</summary>
    public static readonly TimeSpan DefaultSelfBrainBudget = TimeSpan.FromSeconds(60);

    /// <summary>Confidence given to a self-brain plan (above the engine's clarify threshold: its acts are confirmed by the person anyway).</summary>
    public const double SelfBrainConfidence = 0.75;

    private readonly IConversationPlanner _primary;
    private readonly Func<SelfBrainRequest, CancellationToken, Task<string>>? _self;
    private readonly Func<bool> _web;
    private readonly TimeSpan _budget;
    private readonly TimeProvider _time;

    /// <param name="primary">The main brain / model planner (rung 1).</param>
    /// <param name="selfBrain">One call of the small brain; throws <see cref="SelfBrainCallException"/> with a typed reason. Null = no self brain in this runtime.</param>
    /// <param name="webAvailable">True when the internet rung (web_search handler) is connected.</param>
    public BrainLadder(IConversationPlanner primary, Func<SelfBrainRequest, CancellationToken, Task<string>>? selfBrain, Func<bool>? webAvailable = null,
        TimeSpan? selfBrainBudget = null, TimeProvider? time = null)
    {
        _primary = primary ?? throw new ArgumentNullException(nameof(primary));
        _self = selfBrain;
        _web = webAvailable ?? (() => false);
        _budget = selfBrainBudget is { } b && b > TimeSpan.Zero ? b : DefaultSelfBrainBudget;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raised at each rung change with its step code ("brain:unreachable", "selfbrain:thinking", ...) so the status line can say it while
    /// the small brain works. Runs on the turn's thread; an exception in it is ignored.</summary>
    public Action<string>? OnStep { get; init; }

    public async Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        context ??= ConversationContext.Empty;
        PlannerResult first;
        try { first = await _primary.PlanAsync(userText, context, ct).ConfigureAwait(false) ?? new PlannerResult(null, PlannerErrors.ModelFailed); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new PlannerResult(null, PlannerErrors.Cancelled); }
        catch (Exception) { first = new PlannerResult(null, PlannerErrors.ModelFailed); }

        // rung 1 answered (a plan, or a well-formed act the catalogue refused: that is ONE question already), or the person cancelled
        if (first.Plan is not null || first.Rejection is not null || first.Error == PlannerErrors.Cancelled || ct.IsCancellationRequested) return first;

        var lang = VaaniLanguage.OrDefault(context.LanguageHint);
        var miss = Miss(first);
        var steps = new List<string> { LadderReplies.Code(miss) };
        Step(steps[0]);
        try
        {
            return await LowerRungsAsync(userText, context, lang, miss, first, steps, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new PlannerResult(null, PlannerErrors.Cancelled) { LadderSteps = steps }; }
        catch (Exception)
        {
            // an internal fault of the ladder: the honest last rung, never a crash and never the generic line
            steps.Add("question");
            return Plan(Reply(lang, LadderReplies.FinalQuestion(lang), clarifying: true, "the failure ladder faulted; asked one concrete question"), steps, null);
        }
    }

    private async Task<PlannerResult> LowerRungsAsync(string text, ConversationContext context, LanguageCode lang, BrainMiss miss, PlannerResult first,
        List<string> steps, CancellationToken ct)
    {
        var hostingLine = LadderReplies.BrainToSelf(lang, miss);
        SelfBrainCallFailure? selfFailure = null;
        var selfRan = false;

        // ---- rung 2: the small brain ----
        if (_self is not null)
        {
            Step("selfbrain:thinking");
            var (raw, failure) = await CallSelfAsync(text, context, ct).ConfigureAwait(false);
            selfFailure = failure;
            if (raw is not null)
            {
                selfRan = true;
                var answer = SelfBrainAnswer.Parse(raw, out var why);
                // FW language class: a reply / question in the wrong script for the setting is asked for ONCE more (the same short prompt with a
                // reminder in front); the second answer is used only when it is usable and in the right script
                if (answer is { Kind: SelfBrainKind.Reply or SelfBrainKind.Ask } && ReplyScript.Violates(answer.Reply, lang))
                {
                    var (raw2, _) = await CallSelfAsync(text, context, ct, ReplyScript.RewriteReminder(lang)).ConfigureAwait(false);
                    var second = raw2 is null ? null : SelfBrainAnswer.Parse(raw2, out _);
                    var ok = second is { Kind: SelfBrainKind.Reply or SelfBrainKind.Ask } && !ReplyScript.Violates(second.Reply, lang);
                    VAANI.Diagnostics.VaaniLog.Info("selfbrain.reply_script", new { setting = lang.ToString(), repaired = ok });
                    if (ok) answer = second;
                }
                if (answer is null)
                {
                    steps.Add("selfbrain:unusable");
                    VAANI.Diagnostics.VaaniLog.Info("selfbrain.unusable", new { reason = why, length = raw.Length });
                }
                else
                {
                    var built = FromAnswer(answer, text, lang, hostingLine, steps);
                    if (built is not null) return built;
                }
            }
            else steps.Add("selfbrain:" + FailureCode(failure));
        }
        else
        {
            selfFailure = SelfBrainCallFailure.NotInstalled;
            steps.Add("selfbrain:missing");
        }

        // ---- rung 3: the internet (always asked here: nothing understood the sentence). 2026-12-15 (owner report): ONLY for a sentence whose shape can
        // be a lookup about the world; "tum kya kar sakte ho?", "yes", "mera wifi password" never get an internet offer (LookupShape) ----
        var downLine = (miss == BrainMiss.None ? "" : LadderReplies.BrainMissed(lang, miss) + " ") + LadderReplies.SelfDown(lang, selfRan ? null : selfFailure);
        if (WebAvailable() && LookupShape.MayBeWebLookup(text))
        {
            steps.Add("web:offered");
            var query = VAANI.Brain.Conversation.ConversationText.Clip(text, 200);
            return Plan(Act(lang, new ActionRequest(SelfBrainNames.WebSearch, query, new Dictionary<string, string>()), mustConfirm: true,
                "neither the main brain nor the self brain could understand the sentence: offered an internet search (asked first)"), steps, downLine);
        }

        // ---- rung 4: one concrete question, or the honest "nothing can run" line ----
        if (!selfRan && selfFailure is SelfBrainCallFailure.NotInstalled or SelfBrainCallFailure.NotEnoughMemory && miss is BrainMiss.None or BrainMiss.Unreachable)
        {
            steps.Add("nothing");
            return new PlannerResult(null, first.Error ?? PlannerErrors.NoModel)
            {
                Detail = first.Detail, Shape = first.Shape, LadderSteps = steps, DegradedReply = LadderReplies.NoBrain(lang, miss, selfFailure),
            };
        }
        steps.Add("question");
        return Plan(Reply(lang, LadderReplies.FinalQuestion(lang), clarifying: true, "no brain understood the sentence and no internet is connected: asked one concrete question"),
            steps, downLine);
    }

    /// <summary>A plan from a usable self-brain answer, or null when the answer cannot be used as it is (the ladder goes on).</summary>
    private PlannerResult? FromAnswer(SelfBrainAnswer a, string text, LanguageCode lang, string hostingLine, List<string> steps)
    {
        // FX 2026-12-14 (self-brain claim guard): "I am searching" becomes the real internet rung; claimed effects / attempts and an echo of the question are
        // removed and the honest line is added (the reply never states something that did not happen)
        if (a.Kind is SelfBrainKind.Reply or SelfBrainKind.Ask)
        {
            var check = SelfBrainReplyGuard.Check(a.Reply, text, lang);
            if (check.Verdict == SelfBrainReplyVerdict.Search)
            {
                steps.Add("selfbrain:claimed_search");
                a = a with { Kind = SelfBrainKind.Search, Target = "" };
            }
            else if (check.Verdict == SelfBrainReplyVerdict.Repaired)
            {
                steps.Add("selfbrain:claim_repaired");
                a = a with { Reply = check.Reply };
            }
        }
        switch (a.Kind)
        {
            case SelfBrainKind.Reply:
                steps.Add("selfbrain:reply");
                return Plan(Reply(lang, FeminineVoiceGuard.ApplyAndLog(a.Reply), clarifying: false, "the self brain answered (the main brain could not)"), steps, hostingLine);
            case SelfBrainKind.Ask:
                steps.Add("selfbrain:ask");
                return Plan(Reply(lang, FeminineVoiceGuard.ApplyAndLog(a.Reply), clarifying: true, "the self brain asked one question (the main brain could not answer)"), steps, hostingLine);
            case SelfBrainKind.Search:
            {
                steps.Add("selfbrain:search");
                var query = a.Target.Length > 0 ? a.Target : VAANI.Brain.Conversation.ConversationText.Clip(text, 200);
                if (!WebAvailable())
                {
                    steps.Add("question");
                    var says = a.Reply.Length > 0 && a.Reply.Contains('?') ? FeminineVoiceGuard.ApplyAndLog(a.Reply) : LadderReplies.FinalQuestion(lang);
                    return Plan(Reply(lang, says, clarifying: true, "the self brain needs facts it does not have and no internet is connected: asked one question"), steps, hostingLine);
                }
                steps.Add("web:search");
                return Plan(Act(lang, new ActionRequest(SelfBrainNames.WebSearch, query, new Dictionary<string, string>()), mustConfirm: false,
                    "the self brain needs facts it does not have: internet search (asked first when the sentence may be private)"), steps, hostingLine + " " + LadderReplies.ToInternet(lang));
            }
            case SelfBrainKind.Act:
            {
                var request = new ActionRequest(a.Action!, a.Target, a.Args);
                if (!SelfBrainPrompt.IsLightAct(a.Action))
                {
                    // the small brain never proposes a serious act: ONE question instead (and nothing is recorded)
                    steps.Add("selfbrain:serious_refused");
                    return Plan(Reply(lang, ConversationReplies.CannotDoYet(lang), clarifying: true, "the self brain proposed an act it may not take; asked instead"), steps, hostingLine);
                }
                // FX 2026-12-14: "apni awaaz Windows wali kar do" is her VOICE (settings_set voice), not the loudness: a volume act needs a loudness cue
                if (!SelfBrainReplyGuard.VolumeActFits(request.Action, text))
                {
                    steps.Add("selfbrain:volume_without_cue");
                    return Plan(Reply(lang, SelfBrainReplyGuard.VoiceOrVolume(lang), clarifying: true, "the self brain proposed a volume act but the sentence names no loudness; asked which was meant"), steps, hostingLine);
                }
                var check = ActionCatalog.Check(request);
                if (!check.Ok)
                {
                    steps.Add("selfbrain:act_rejected");
                    var line = check.Code == ActionCheckCode.UnknownAction ? ConversationReplies.CannotDoYet(lang) : ConversationReplies.NeedDetail(lang);
                    return Plan(Reply(lang, line, clarifying: true, "the self brain's act did not fit the catalogue (" + check.Wire + "); asked instead"), steps, hostingLine);
                }
                steps.Add("selfbrain:act");
                return Plan(Act(lang, request, mustConfirm: request.Action != SelfBrainNames.WebSearch,
                    "the self brain understood an order (the main brain could not); it is confirmed with the person first"), steps, hostingLine);
            }
            default:
                return null;
        }
    }

    private async Task<(string? Raw, SelfBrainCallFailure? Failure)> CallSelfAsync(string text, ConversationContext context, CancellationToken ct, string? reminder = null)
    {
        using var budget = new CancellationTokenSource(_budget, _time);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, budget.Token);
        var started = _time.GetTimestamp();
        try
        {
            var req = SelfBrainPrompt.BuildRequest(text, context);
            if (!string.IsNullOrEmpty(reminder)) req = req with { Prompt = reminder + "\n" + req.Prompt };
            var call = _self!(req, linked.Token);
            var stopped = Task.Delay(Timeout.Infinite, linked.Token);
            var won = await Task.WhenAny(call, stopped).ConfigureAwait(false);
            if (won != call)
            {
                _ = call.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                ct.ThrowIfCancellationRequested();
                return (null, SelfBrainCallFailure.Timeout);
            }
            var raw = await call.ConfigureAwait(false);
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("selfbrain_ms", (long)_time.GetElapsedTime(started).TotalMilliseconds);
            return string.IsNullOrWhiteSpace(raw) ? (null, SelfBrainCallFailure.Failed) : (raw, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (OperationCanceledException) { return (null, SelfBrainCallFailure.Timeout); }
        catch (SelfBrainCallException e) { return (null, e.Failure); }
        catch (Exception) { return (null, SelfBrainCallFailure.Failed); }
    }

    private bool WebAvailable()
    {
        try { return _web(); } catch (Exception) { return false; }
    }

    private void Step(string code)
    {
        VAANI.Diagnostics.VaaniLog.Info("ladder.step", new { step = code });
        try { OnStep?.Invoke(code); } catch (Exception) { /* a listener never breaks the turn */ }
    }

    private static string FailureCode(SelfBrainCallFailure? f) => f switch
    {
        SelfBrainCallFailure.NotInstalled => "not_installed",
        SelfBrainCallFailure.NotEnoughMemory => "no_memory",
        SelfBrainCallFailure.NotRunning => "not_running",
        SelfBrainCallFailure.Timeout => "timeout",
        _ => "failed",
    };

    /// <summary>Which hosting miss a failed plan is (no brain set up / unreachable / too slow / unusable answer).</summary>
    public static BrainMiss Miss(PlannerResult r) => r.Error switch
    {
        PlannerErrors.NoModel => BrainMiss.None,
        PlannerErrors.Timeout => BrainMiss.Slow,
        PlannerErrors.Invalid => BrainMiss.Unusable,
        _ when r.Shape is not null => BrainMiss.Unusable,
        _ => BrainMiss.Unreachable,
    };

    private PlannerResult Plan(ConversationPlanPacket p, List<string> steps, string? leadIn)
    {
        var final = string.Join(">", steps);
        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("ladder", final);
        VAANI.Diagnostics.VaaniLog.Info("ladder.end", new { steps = final, kind = p.Kind.ToString(), action = p.Action?.Action });
        return new PlannerResult(p, null) { LadderSteps = steps.ToArray(), LeadIn = string.IsNullOrWhiteSpace(leadIn) ? null : leadIn.Trim(), Attempts = 1 };
    }

    private static ConversationPlanPacket Reply(LanguageCode lang, string text, bool clarifying, string why) =>
        new(TurnKind.Reply, lang, text, null, null, null, SelfBrainConfidence, false, "", PrivacyClass.Private, clarifying, SelfBrainNames.By) { Why = why };

    private static ConversationPlanPacket Act(LanguageCode lang, ActionRequest a, bool mustConfirm, string why) =>
        new(TurnKind.Act, lang, null, a, null, null, SelfBrainConfidence, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = why, MustConfirm = mustConfirm };
}
