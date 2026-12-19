// The conversation engine (W3Aa, PLAN_2026-12-12.md sections 2-3, 10-12; gates G1, G10, G12). One turn in, one TurnResult out:
//   (a) reflex lane / fast path (whole-utterance rules, no model, a PURE OPTIMISATION: any doubt -> no match -> the planner)
//       -> Reply (a real fact: clock, battery, volume) or, for a plain catalogue order such as "volume 50 kar do" / "downloads kholo", an Act
//       recorded in the trigger log, By = Reflex; nothing else is called (no planner, no ears, no model). A spoken sentence with a known low
//       speech-to-text confidence (context.InputConfidence) never takes the lane;
//   (b) ears (EarsService + EarsPolicy) for control orders only          -> stop all / stop speech / cancel one returned at once as an Act
//       with Control set (the planner is NOT called); a low-confidence control order becomes ONE confirm question (EarsReplies.Confirm);
//   (b) runs CONCURRENTLY with (c) since W4Ac: a control order from ears cancels the planner call; a planned action waits for ears.
//   (c) the planner (one model call -> validated packet)                 -> reply | act | work | remember;
//       confidence below the threshold -> ONE short clarifying question in the user's language instead of acting;
//       an act that is not in the ACTION CATALOGUE or breaks its schema (typed PlannerResult.Rejection, or the engine's own check for any
//       planner) -> ONE short question ("I can't do that yet / which folder?"), never a guess and never the degraded line;
//       the planner's situation carries REAL facts (SituationFactsReader: local time, date, weekday, battery, volume) so it never invents them;
//   (d) no model / timeout / unusable answer / planner fault             -> honest degraded result: By = Rules, Degraded = true, Error set,
//       ReplyText = ConversationReplies.Degraded (says she cannot think right now and did NOT act; never an answer to the question).
//       Caller cancellation -> Degraded, Error "cancelled", no reply text.
// G12: every Act / Work / Remember carries a Trigger (the clipped user words, or a standing instruction id that is present in the context)
// and a non-empty Why, and is recorded in the ITriggerLog BEFORE it is returned; if recording fails the decision is not returned.
// Understanding comes only from the ears packet / planner packet: the engine never looks for intent words in the user's text.
// No "mission" object exists here: a turn is reply | act | work | remember.
// The engine holds no lock and no per-turn shared state, so a control turn is never queued behind a slow planner call of another turn.
using VAANI.Brain.Ears;
using VAANI.Brain.Reflex;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

/// <summary>Typed TurnResult.Error values beyond <see cref="PlannerErrors"/>.</summary>
public static class ConversationErrors
{
    public const string EmptyTurn = "empty_turn";
    public const string TriggerLogFailed = "trigger_log_failed";
    public const string EngineFault = "engine_fault";
    /// <summary>The planned act was not in the action catalogue / broke its schema: the reply asks the person; the executor reports it as the
    /// honest "not done" reason of the turn (ActFailure) and audits it.</summary>
    public const string ActionRejected = "action_rejected";
}

public sealed class ConversationEngine
{
    public const double DefaultClarifyThreshold = 0.6;
    /// <summary>How long a planner Reply waits for ears before ears is treated as "not a control order" for that Reply (Act / Work / Remember never use this bound).</summary>
    public static readonly TimeSpan DefaultEarsFastGate = TimeSpan.FromMilliseconds(1500);
    public const int TriggerWordsMax = 200, SummaryMax = 200;

    private readonly IConversationPlanner _planner;
    private readonly ITriggerLog _log;
    private readonly EarsService? _ears;
    private readonly ReflexLane _reflex;
    private readonly double _clarifyThreshold;
    private readonly TimeProvider _time;
    private readonly TimeSpan _earsFastGate;
    private readonly VAANI.Brain.Actions.SituationFactsReader _facts;

    public ConversationEngine(IConversationPlanner planner, ITriggerLog triggerLog, EarsService? ears = null, ReflexLane? reflex = null,
        double clarifyThreshold = DefaultClarifyThreshold, TimeProvider? time = null, TimeSpan? earsFastGate = null,
        VAANI.Brain.Actions.SituationFactsReader? facts = null)
    {
        _planner = planner ?? throw new ArgumentNullException(nameof(planner));
        _log = triggerLog ?? throw new ArgumentNullException(nameof(triggerLog));
        _ears = ears;
        _time = time ?? TimeProvider.System;
        _earsFastGate = earsFastGate is { } g && g >= TimeSpan.Zero ? g : DefaultEarsFastGate;
        _reflex = reflex ?? new ReflexLane(_time);
        _facts = facts ?? new VAANI.Brain.Actions.SituationFactsReader(_time);
        _clarifyThreshold = double.IsFinite(clarifyThreshold) ? Math.Clamp(clarifyThreshold, 0, 1) : DefaultClarifyThreshold;
    }

    public double ClarifyThreshold => _clarifyThreshold;

    /// <summary>OA 2026-12-14 (OS atlas): the shortlist of atlas entries for a sentence (null / empty = none). Set by the runtime factory.</summary>
    public Func<string, string?>? AtlasShortlist { get; set; }

    /// <summary>FX 2026-12-14: short per-turn notes for the planner (null / empty = none), see <see cref="ConversationContext.TurnHints"/>. Set by the runtime factory.</summary>
    public Func<string, string?>? TurnHints { get; set; }

    /// <summary>OA 2026-12-14 (OS atlas): the OFFLINE rung. When no brain could answer (a degraded turn, not a cancel), a SURE read-only, argument-free
    /// atlas match for this computer becomes an os_do act (By = Reflex; the executor still applies the tier, the confidence floor and the audit).</summary>
    public Func<string, ActionRequest?>? AtlasReflex { get; set; }

    /// <summary>2026-12-15: the grouped list of what Vaani can do in THIS runtime, in a language (screen text, spoken text), built from the action handlers
    /// that really exist (VAANI.Brain.Actions.CapabilityAnswer). Set by the runtime factory; null = the planner answers such questions.</summary>
    public Func<LanguageCode, (string Screen, string Spoken)>? CapabilityAnswer { get; set; }

    private static bool LowConfidenceVoice(ConversationContext c) =>
        c.InputIsVoice && c.InputConfidence is { } conf && conf < VAANI.Brain.Reflex.DeviceFastPath.MinConfidence;

    private TurnResult OfflineAtlasRung(TurnResult r, string text)
    {
        if (!r.Degraded || r.Error == PlannerErrors.Cancelled || AtlasReflex is not { } reflex) return r;
        ActionRequest? act;
        try { act = reflex(text); } catch (Exception) { act = null; }
        if (act is null) return r;
        var trigger = new Trigger(TriggerSource.UserWords, ConversationText.Clip(text, TriggerWordsMax));
        var result = new TurnResult(TurnKind.Act, r.Language, null, act, null, null, trigger,
            $"you asked: \"{ConversationText.Clip(text, 150)}\"; no brain answered, and it is a plain read-only request in my OS list ({act.Target})",
            TurnOutcomeBy.Reflex, false, null, null, null);
        return Record(result) ?? result;
    }

    /// <summary>
    /// EXC-03: a stop-class control order (stop all / stop speech / cancel one) that the ears confirmed AFTER the fast gate, when the turn had
    /// already returned the planner's reply. The utterance is held and still evaluated: the ears call is NOT cancelled at the gate, and a
    /// stop-shaped answer that arrives late is raised here (already recorded in the trigger log) so the runtime executes it. Nothing else
    /// (no act, no question) is ever raised late. Raised on a thread-pool thread; a throwing subscriber is ignored.
    /// </summary>
    public event Action<TurnResult>? LateControl;

    /// <summary>One turn. Never throws. The result carries the avatar emotion, already constrained by <see cref="EmotionPolicy"/>.</summary>
    public async Task<TurnResult> TurnAsync(string userText, ConversationContext context, CancellationToken ct = default)
        => WithEmotion(await TurnCoreAsync(userText, context, ct).ConfigureAwait(false));

    private static TurnResult WithEmotion(TurnResult r)
    {
        var d = EmotionPolicy.Resolve(r);
        return r with { Emotion = d.Emotion, EmotionIntensity = d.Intensity };
    }

    private async Task<TurnResult> TurnCoreAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        context ??= ConversationContext.Empty;
        var text = userText ?? "";
        var lang = LanguageOf(text, context);
        try
        {
            if (ct.IsCancellationRequested) return Degraded(lang, PlannerErrors.Cancelled, null);
            // EXA-01: a sentence of only invisible characters (zero-width, bidi marks, BOM) is empty too: no model call is spent on it
            if (string.IsNullOrWhiteSpace(text) || ConversationText.Clip(text, 4).Length == 0)
                return new TurnResult(TurnKind.Reply, lang, null, null, null, null, null, null, TurnOutcomeBy.Rules, false, ConversationErrors.EmptyTurn, null, null);

            // (a) reflex: closed, sure, no model. A device ACT (open a folder / app, volume) is an Act like any other: the trigger is recorded
            // here (G12) and the executor applies the permission tier, the voice-confidence fail-safe, the kill switch and the audit log.
            var reflexStart = System.Diagnostics.Stopwatch.GetTimestamp();
            var reflex = _reflex.Try(text, lang, new FastPathInput(context.InputIsVoice, context.InputConfidence));
            if (reflex.Matched)
            {
                var turn = VAANI.Diagnostics.VaaniLog.CurrentTurn;
                turn?.Set("reflex_handler", reflex.Handler ?? reflex.Kind.ToString());
                turn?.Set("reflex_ms", (long)System.Diagnostics.Stopwatch.GetElapsedTime(reflexStart).TotalMilliseconds);
                if (reflex.Action is { } act)
                {
                    var trigger = new Trigger(TriggerSource.UserWords, ConversationText.Clip(text, TriggerWordsMax));
                    var actResult = new TurnResult(TurnKind.Act, reflex.Language, null, act, null, null, trigger,
                        $"you asked: \"{ConversationText.Clip(text, 150)}\" (a plain request, understood without a model: {act.Action} {act.Target})".TrimEnd(),
                        TurnOutcomeBy.Reflex, false, null, null, null);
                    return Record(actResult) ?? actResult;
                }
                return new TurnResult(TurnKind.Reply, reflex.Language, reflex.Reply, null, null, null, null, null, TurnOutcomeBy.Reflex, false, null, null, null)
                    { SpokenText = reflex.Spoken };
            }

            // 2026-12-15 (owner report): "what can you do?" is answered from the REAL action catalogue of this runtime, with no brain at all
            if (CapabilityAnswer is { } capabilities && !LowConfidenceVoice(context) && CapabilityQuestion.Matches(text))
            {
                (string Screen, string Spoken)? answer;
                try { answer = capabilities(lang); } catch (Exception) { answer = null; }
                if (answer is { } a && !string.IsNullOrWhiteSpace(a.Screen))
                {
                    VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("reflex_handler", "capabilities");
                    return new TurnResult(TurnKind.Reply, lang, a.Screen, null, null, null, null, "you asked what I can do: answered from my action list (no brain needed)",
                        TurnOutcomeBy.Reflex, false, null, null, null) { SpokenText = a.Spoken };
                }
            }

            // the planner gets REAL facts (clock, battery, volume) in its situation: it must never invent them
            if (context.Facts is null)
            {
                try { context = context with { Facts = _facts.Read() }; } catch (Exception) { /* no facts: the prompt says "unknown" */ }
            }

            // OA 2026-12-14 (OS atlas): the few atlas entries that fit THIS sentence go into the turn's user message (never the atlas itself)
            if (context.OsAtlasShortlist is null && AtlasShortlist is { } shortlist)
            {
                try { context = context with { OsAtlasShortlist = shortlist(text) }; } catch (Exception) { /* no shortlist: the prompt says nothing about OS actions */ }
            }

            // FX 2026-12-14: per-turn hints (Vaani's last settings change, hidden settings that fit) go into the turn's user message only
            if (context.TurnHints is null && TurnHints is { } hints)
            {
                try { context = context with { TurnHints = hints(text) }; } catch (Exception) { /* no hints */ }
            }

            // (b)+(c) ears and planner run concurrently (W4Ac). Safety: a planned Act / Work / Remember is never recorded or returned before
            // ears has finished, so a spoken "stop" cannot lose to a planned action; a planner Reply may be returned after the ears fast gate.
            if (_ears is not null) return OfflineAtlasRung(await EarsAndPlannerAsync(text, context, lang, ct).ConfigureAwait(false), text);

            var planned = await RunPlannerAsync(text, context, ct).ConfigureAwait(false);
            var built = Interpret(planned, text, context, lang);
            return OfflineAtlasRung(built.NeedsRecord ? Record(built.Result) ?? built.Result : built.Result, text);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Degraded(lang, PlannerErrors.Cancelled, null);
        }
        catch (Exception)
        {
            return Degraded(lang, ConversationErrors.EngineFault, ConversationReplies.Degraded(lang));
        }
    }

    // ---- concurrent ears + planner ----

    private async Task<TurnResult> EarsAndPlannerAsync(string text, ConversationContext context, LanguageCode lang, CancellationToken ct)
    {
        // not a `using`: when the reply leaves at the fast gate the ears call keeps running on this source (EXC-03) and disposes it itself
        var earsCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var earsHandedOff = false;
        using var planCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        try
        {
            var earsTask = RunEarsAsync(text, context, earsCts.Token);
            // ears already answered (fast model): decide before the planner is even started
            if (earsTask.IsCompleted)
            {
                var early = ControlFrom(await earsTask.ConfigureAwait(false), text, lang);
                if (early is not null) return early;
            }
            var planTask = RunPlannerAsync(text, context, planCts.Token);

            var first = await Task.WhenAny(earsTask, planTask).ConfigureAwait(false);
            if (first == earsTask)
            {
                var control = ControlFrom(await earsTask.ConfigureAwait(false), text, lang);
                if (control is not null) { planCts.Cancel(); Observe(planTask); return control; }
                var planned0 = await planTask.ConfigureAwait(false);
                if (ct.IsCancellationRequested) return Degraded(lang, PlannerErrors.Cancelled, null);
                var b0 = Interpret(planned0, text, context, lang);
                return b0.NeedsRecord ? Record(b0.Result) ?? b0.Result : b0.Result;
            }

            // the planner finished first
            var planned = await planTask.ConfigureAwait(false);
            if (ct.IsCancellationRequested) { earsCts.Cancel(); Observe(earsTask); return Degraded(lang, PlannerErrors.Cancelled, null); }
            var built = Interpret(planned, text, context, lang);
            if (built.NeedsRecord)
            {
                // an action must wait for ears (no bound): a control order always wins
                var heard = await earsTask.ConfigureAwait(false);
                if (ct.IsCancellationRequested) return Degraded(lang, PlannerErrors.Cancelled, null);
                var control = ControlFrom(heard, text, lang);
                if (control is not null) return control;
                return Record(built.Result) ?? built.Result;
            }

            // a reply / clarifying question / degraded answer: wait for ears only up to the fast gate
            using var gateCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            var gate = Task.Delay(_earsFastGate, _time, gateCts.Token);
            var won = await Task.WhenAny(earsTask, gate).ConfigureAwait(false);
            if (won == earsTask)
            {
                gateCts.Cancel(); Observe(gate);
                if (ct.IsCancellationRequested) return Degraded(lang, PlannerErrors.Cancelled, null);
                var control = ControlFrom(await earsTask.ConfigureAwait(false), text, lang);
                if (control is not null) return control;
            }
            else
            {
                // EXC-03: the reply goes now, but the utterance is still evaluated: a stop-class answer arriving late is executed
                earsHandedOff = true;
                ContinueEarsLate(earsTask, earsCts, text, lang);
            }
            return built.Result;
        }
        finally
        {
            if (!earsHandedOff)
            {
                try { earsCts.Cancel(); } catch (Exception) { }
                earsCts.Dispose();
            }
            try { planCts.Cancel(); } catch (Exception) { }
        }
    }

    private void ContinueEarsLate(Task<EarsResult?> earsTask, CancellationTokenSource earsCts, string text, LanguageCode lang)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                var heard = await earsTask.ConfigureAwait(false);
                if (earsCts.IsCancellationRequested || heard is null) return;
                var d = EarsPolicy.Decide(heard.Packet, heard.Context);
                if (d.Do is not (EarsDecisionKind.ControlStopAll or EarsDecisionKind.ControlStopSpeech or EarsDecisionKind.ControlCancelOne)) return;
                var control = ControlResult(d, heard, text, lang);
                if (control is null || control.Kind != TurnKind.Act) return;   // the trigger could not be recorded: nothing runs
                control = WithEmotion(control);
                var handlers = LateControl;
                if (handlers is null) return;
                foreach (var h in handlers.GetInvocationList().Cast<Action<TurnResult>>())
                {
                    try { h(control); } catch (Exception) { /* a subscriber never breaks the engine */ }
                }
            }
            catch (Exception) { /* ears fault after the gate: treated as "not a control order", as before */ }
            finally { earsCts.Dispose(); }
        });
    }

    /// <summary>Ears for one turn; null when it faulted (treated as "not a control order"). Never throws.</summary>
    private async Task<EarsResult?> RunEarsAsync(string text, ConversationContext context, CancellationToken ct)
    {
        try { return await _ears!.UnderstandAsync(EarsInputOf(text, context), ct).ConfigureAwait(false); }
        catch (Exception) { return null; }
    }

    private TurnResult? ControlFrom(EarsResult? heard, string text, LanguageCode lang)
    {
        if (heard is null) return null;
        try { return ControlResult(EarsPolicy.Decide(heard.Packet, heard.Context), heard, text, lang); }
        catch (Exception) { return null; }
    }

    private async Task<PlannerResult> RunPlannerAsync(string text, ConversationContext context, CancellationToken ct)
    {
        try { return await _planner.PlanAsync(text, context, ct).ConfigureAwait(false) ?? new PlannerResult(null, PlannerErrors.ModelFailed); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { return new PlannerResult(null, PlannerErrors.Cancelled); }
        catch (Exception) { return new PlannerResult(null, PlannerErrors.ModelFailed); }
    }

    private static void Observe(Task t) => t.ContinueWith(static x => _ = x.Exception, CancellationToken.None,
        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);

    private readonly record struct Built(TurnResult Result, bool NeedsRecord);

    /// <summary>Turns a planner answer into a TurnResult (not yet recorded; NeedsRecord for act / work / remember).</summary>
    /// <summary>RF2 2026-12-14: a CONTEXTUAL action the turn's note offered for this sentence (repo_fix for "fix the bug in folder X"), used when the planner's
    /// own answer could not be used for it: an act that is not in the catalogue / broke its schema (examiner run 2: 2 of 20 ended with "kaam mere bas
    /// mein nahi" and no card), or code WORK (which never opens the named folder). Null = no rescue. The rescued act is still confirmed by the person
    /// (MustConfirm; repo_fix asks with its grant card anyway); nothing is decided from keywords alone: the note's gate AND the planner's failure.</summary>
    public Func<string, ActionRequest?>? RejectedActRescue { get; set; }

    private Built Interpret(PlannerResult planned, string text, ConversationContext context, LanguageCode lang)
    {
        var b = InterpretCore(planned, text, context, lang);
        // 2026-12-15 (examiner: "the planner gave an invalid action, the fallback ended with a hosting line and the real task never started"): the brain WAS
        // reached but its answer stayed unusable after its retry; the failure ladder then answered. An offered contextual action for this sentence is used then too
        var brainAnswerUnusable = planned.LadderSteps.Count > 0 && planned.LadderSteps[0] == VAANI.Brain.SelfBrain.LadderReplies.Code(VAANI.Brain.SelfBrain.BrainMiss.Unusable)
            && b.Result.Kind != TurnKind.Act;
        if (RejectedActRescue is { } rescue && (b.Result.Error == ConversationErrors.ActionRejected || brainAnswerUnusable
            || b.Result is { Kind: TurnKind.Work, Work.Category: WorkCategory.Code or WorkCategory.None }))
        {
            ActionRequest? act = null;
            try { act = rescue(text); } catch (Exception) { act = null; }
            if (act is not null && VAANI.Brain.Actions.ActionCatalog.Check(act).Ok)
            {
                var trigger = new Trigger(TriggerSource.UserWords, ConversationText.Clip(text, TriggerWordsMax));
                var what = b.Result.Error == ConversationErrors.ActionRejected ? "an action I do not have" : brainAnswerUnusable ? "an answer I could not use, even after asking again" : "code work that never opens your folder";
                var why = $"you asked for a change in {ConversationText.Clip(act.Target, 120)}; the planner's answer ({what}) "
                    + "could not do that, so I use the action this turn offered for it (it asks you first)";
                VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("act_rescued", act.Action);
                var rescued = new TurnResult(TurnKind.Act, VaaniLanguage.OrDefault(b.Result.Language), null, act, null, null, trigger, why, TurnOutcomeBy.Rules, false, null, null, planned.Plan)
                { MustConfirm = true };
                b = new Built(rescued, true);
                // the offered action IS the answer: the ladder's "the brain's answer was not usable" line is not said in front of its card
                if (brainAnswerUnusable) return b with { Result = b.Result with { LadderSteps = planned.LadderSteps } };
            }
        }
        // the failure-ladder steps and its short spoken line travel with the result; an empty list = the first brain answered
        return planned.LadderSteps.Count == 0 && planned.LeadIn is null ? b
            : b with { Result = b.Result with { LadderSteps = planned.LadderSteps, LeadIn = planned.LeadIn } };
    }

    private Built InterpretCore(PlannerResult planned, string text, ConversationContext context, LanguageCode lang)
    {
        if (planned.Plan is null && planned.Rejection is { } rejected)
            return new(Rejected(rejected, planned.RejectedLanguage ?? lang, planned.Detail), false);
        if (planned.Plan is null)
        {
            var err = string.IsNullOrEmpty(planned.Error) ? PlannerErrors.ModelFailed : planned.Error;
            // the ladder's "nothing at all can run" line names what is needed; any other planner keeps the generic degraded line
            var line = string.IsNullOrWhiteSpace(planned.DegradedReply) ? ConversationReplies.Degraded(lang) : planned.DegradedReply;
            return new(err == PlannerErrors.Cancelled ? Degraded(lang, err, null) : Degraded(lang, err, line) with { UnusableShape = planned.Shape }, false);
        }
        var plan = planned.Plan;
        if (ConversationPlanValidator.CheckPacket(plan, context) is not null)
            return new(Degraded(lang, PlannerErrors.Invalid, ConversationReplies.Degraded(lang)) with { UnusableShape = PlanReplyShapes.SchemaInvalid("consistency") }, false);
        // who answered: the main brain / model planner, or the failure ladder's own small brain (plan.By "selfbrain")
        var by = string.Equals(plan.By, VAANI.Brain.SelfBrain.SelfBrainNames.By, StringComparison.Ordinal) ? TurnOutcomeBy.SelfBrain : TurnOutcomeBy.Model;

        // low confidence: ONE short question in the user's language instead of acting
        if (plan.Confidence < _clarifyThreshold && !plan.IsClarifyingQuestion)
            return new(new TurnResult(TurnKind.Reply, plan.Language, ConversationReplies.Clarify(plan.Language), null, null, null, null,
                $"confidence {plan.Confidence.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)} is below {_clarifyThreshold.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}: asked one short question instead of acting",
                by, false, null, null, plan) { IsClarifyingQuestion = true }, false);

        // any planner (not only the model one) must name a catalogue action with a fitting target / args
        if (plan.Kind == TurnKind.Act && VAANI.Brain.Actions.ActionCatalog.Check(plan.Action) is { Ok: false } check)
            return new(Rejected(check.Code, plan.Language, check.Reason), false);
        // defence in depth (Jarvis contract): the small self brain never proposes a serious act (Level 3 / 4 or ask-each-time), whatever the ladder let through
        if (by == TurnOutcomeBy.SelfBrain && plan.Kind == TurnKind.Act && !VAANI.Brain.SelfBrain.SelfBrainPrompt.IsLightAct(plan.Action?.Action))
            return new(Rejected(VAANI.Brain.Actions.ActionCheckCode.UnknownAction, plan.Language, "the self brain may not propose the serious act " + plan.Action?.Action), false);
        if (by == TurnOutcomeBy.SelfBrain && plan.Kind is TurnKind.Work or TurnKind.Remember)
            return new(Rejected(VAANI.Brain.Actions.ActionCheckCode.UnknownAction, plan.Language, "the self brain may not start work or write memory"), false);

        if (plan.Kind == TurnKind.Reply)
            return new(new TurnResult(TurnKind.Reply, plan.Language, plan.ReplyText, null, null, null, null, plan.Why, by, false, null, null, plan)
            { IsClarifyingQuestion = plan.IsClarifyingQuestion }, false);

        // act / work / remember: trigger + why, recorded before it is returned (G12)
        var trigger = plan.StandingInstructionId is { } sid
            ? new Trigger(TriggerSource.StandingInstruction, sid)
            : new Trigger(TriggerSource.UserWords, ConversationText.Clip(text, TriggerWordsMax));
        var why = string.IsNullOrWhiteSpace(plan.Why) ? DefaultWhy(trigger, context) : plan.Why!;
        return new(new TurnResult(plan.Kind, plan.Language, plan.ReplyText, plan.Action, plan.Work, plan.Memory, trigger, why,
            by, false, null, null, plan) { MustConfirm = plan.MustConfirm || by == TurnOutcomeBy.SelfBrain && plan.Action?.Action != VAANI.Brain.SelfBrain.SelfBrainNames.WebSearch && !IsReadOnlyAct(plan.Action) }, true);
    }

    /// <summary>QA 2026-12-17: a READ-ONLY catalogue act (tier Level1Read: explain the screen, list a folder, window list ...) is not held for a yes when the small brain proposes it
    /// ("Aapki screen padhkar uska topic bata doon?" after "screen par kya hai" was a pointless second question). The tier comes from the catalogue, never from the model.</summary>
    private static bool IsReadOnlyAct(ActionRequest? a) => a is not null && VAANI.Brain.Actions.ActionCatalog.Find(a.Action)?.Tier == VAANI.Core.Models.PermissionTier.Level1Read;

    /// <summary>The act was not in the catalogue / broke its schema: ONE short question in the person's language, nothing is done or guessed.</summary>
    private static TurnResult Rejected(VAANI.Brain.Actions.ActionCheckCode code, LanguageCode lang, string? detail)
    {
        var l = VaaniLanguage.OrDefault(lang);
        var text = code == VAANI.Brain.Actions.ActionCheckCode.UnknownAction ? ConversationReplies.CannotDoYet(l) : ConversationReplies.NeedDetail(l);
        return new TurnResult(TurnKind.Reply, l, text, null, null, null, null,
            "the planned act was not used: " + ConversationText.Clip(detail, 160) + "; asked the person instead of guessing",
            TurnOutcomeBy.Model, false, ConversationErrors.ActionRejected, null, null) { IsClarifyingQuestion = true };
    }

    // ---- control fast path ----

    private TurnResult? ControlResult(EarsDecision d, EarsResult heard, string text, LanguageCode lang)
    {
        string? action = d.Do switch
        {
            EarsDecisionKind.ControlStopAll => "stop_all",
            EarsDecisionKind.ControlStopSpeech => "stop_speech",
            EarsDecisionKind.ControlCancelOne => "cancel_one",
            _ => null,
        };
        var degraded = heard.By == "rules";
        if (action is null)
        {
            // a control order heard with low confidence: ONE yes/no question, nothing is stopped yet
            if (d.Do == EarsDecisionKind.Confirm && d.Act is EarsAct a && EarsWire.IsControl(a))
            {
                var title = heard.Context.Running.FirstOrDefault(r => r.Id == d.Target)?.Title;
                return new TurnResult(TurnKind.Reply, lang, EarsReplies.Confirm(ToEars(lang), a, title), null, null, null, null,
                    $"control order heard with low confidence: {d.Reason}", TurnOutcomeBy.Ears, degraded, heard.Error, d, null) { IsClarifyingQuestion = true };
            }
            return null;
        }

        var trigger = new Trigger(TriggerSource.UserWords, ConversationText.Clip(text, TriggerWordsMax));
        var why = $"you gave a control order ({action})" + (string.IsNullOrWhiteSpace(d.Reason) ? "" : $": {ConversationText.Clip(d.Reason, 120)}");
        var request = new ActionRequest(action, d.Target ?? "", new Dictionary<string, string>());
        var result = new TurnResult(TurnKind.Act, lang, null, request, null, null, trigger, why, TurnOutcomeBy.Ears, degraded,
            degraded ? heard.Error : null, d, null);
        return Record(result) ?? result;
    }

    // ---- trigger log ----

    /// <summary>Records an act / work / remember. Null when recorded; a degraded "not done" result when the log failed.</summary>
    private TurnResult? Record(TurnResult r)
    {
        try
        {
            _log.Record(new TriggerLogEntry(_time.GetUtcNow(), r.Kind, r.Trigger!, r.Why!, Summary(r)));
            return null;
        }
        catch (Exception)
        {
            return new TurnResult(TurnKind.Reply, r.Language, ConversationReplies.NotRecorded(r.Language), null, null, null, null, null,
                TurnOutcomeBy.Rules, true, ConversationErrors.TriggerLogFailed, null, r.Plan);
        }
    }

    private static string Summary(TurnResult r)
    {
        var s = r.Kind switch
        {
            TurnKind.Act => $"act {r.Action?.Action} {r.Action?.Target}",
            TurnKind.Work => $"work {ConversationWire.Category(r.Work!.Category)}/{ConversationWire.Size(r.Work.Size)}: {r.Work.Goal}",
            TurnKind.Remember => $"remember [{r.Memory?.Topic}] {r.Memory?.Text}",
            _ => "reply",
        };
        return ConversationText.Clip(s, SummaryMax);
    }

    private static string DefaultWhy(Trigger t, ConversationContext ctx) => t.Source == TriggerSource.StandingInstruction
        ? $"standing instruction {t.Value}: {ConversationText.Clip(ConversationPlanValidator.FindInstruction(t.Value, ctx)?.Text, 150)}"
        : $"you asked: \"{ConversationText.Clip(t.Value, 150)}\"";

    // ---- helpers ----

    private static TurnResult Degraded(LanguageCode lang, string error, string? reply) =>
        new(TurnKind.Reply, lang, reply, null, null, null, null, null, TurnOutcomeBy.Rules, true, error, null, null);

    /// <summary>The person's language (the context hint carries the setting); no hint = the default, Hinglish. Never guessed from the text
    /// (owner decision 2026-12-13: no language auto-detect).</summary>
    private static LanguageCode LanguageOf(string text, ConversationContext ctx) => VaaniLanguage.OrDefault(ctx.LanguageHint);

    private static EarsLanguage ToEars(LanguageCode l) => l switch
    {
        LanguageCode.Hindi => EarsLanguage.Hindi,
        LanguageCode.Hinglish => EarsLanguage.Hinglish,
        _ => EarsLanguage.English,
    };

    private static EarsInput EarsInputOf(string text, ConversationContext ctx) => new()
    {
        Text = text,
        Speaking = ctx.Speaking,
        Pending = ctx.PendingQuestion,
        Running = (ctx.Running ?? []).Where(r => r is not null).Select(r => new RunningTask(r.Id ?? "", r.Title ?? "")).ToList(),
        Recent = (ctx.Recent ?? []).Where(r => r is not null).Select(r => new RecentLine(r.Who ?? "", r.Text ?? "")).ToList(),
        Language = ConversationWire.Language(VaaniLanguage.OrDefault(ctx.LanguageHint)),
    };
}
