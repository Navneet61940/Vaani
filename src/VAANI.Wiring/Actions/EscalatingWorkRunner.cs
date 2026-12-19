// Wave 7 (EXA-02, PLAN sections 9 / 10, gate G10): the escalation policy is honoured at run time. A work brief carries the planner's
// structured fields (needs_big_brain, privacy, confidence, size, output estimate); EscalationPolicy (pure, no text parsing) decides Self /
// BigLocal / BigExternal from them and from the provider switches the owner set in the gateway. When the big brain is warranted and a
// provider is switched on, the heavy part (the full draft of the deliverable) is asked through the GATEWAY (the router enforces privacy,
// the monthly cap, fallback and the spend log); the local agent team then checks and finishes the work with that draft. Private work never
// leaves the machine: the policy never picks an outside provider for it and the gateway request carries the Private label as well.
// Research work keeps its own source-reading engine (the big brain cannot read the sources for it); its decision is still recorded.
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Wiring.Models;

namespace VAANI.Wiring.Actions;

/// <summary>One escalation decision as it was applied (for the log / status / tests).</summary>
public sealed record AppliedEscalation(EscalationDecision Decision, IReadOnlyList<string> Route, string? ProviderUsed, string? Failure);

public sealed class EscalatingWorkRunner : IWorkRunner
{
    public const int MaxDraftChars = 12000;
    private readonly IWorkRunner _inner;
    private readonly Func<GatewayState?> _state;
    private readonly EscalationThresholds _thresholds;
    private int _seq;

    public EscalatingWorkRunner(IWorkRunner inner, Func<GatewayState?> gatewayState, EscalationThresholds? thresholds = null)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _state = gatewayState ?? throw new ArgumentNullException(nameof(gatewayState));
        _thresholds = thresholds ?? EscalationThresholds.Default;
    }

    /// <summary>Raised after each decision was applied (never carries prompt text or a key).</summary>
    public event Action<AppliedEscalation>? Applied;

    public AppliedEscalation? Last { get; private set; }

    public bool Supports(WorkCategory category) => _inner.Supports(category);

    /// <summary>The switches the gateway has right now: external = registered + enabled outside providers. The local model is the self brain
    /// AND the agent team's model, so it is not counted as a separate "local big brain".</summary>
    public static ProviderSwitches SwitchesOf(GatewayState? s) =>
        s is null ? ProviderSwitches.None
            : new ProviderSwitches(false, s.Registry.List().Where(p => p.IsExternal && p.Enabled).Select(p => p.Id));

    public static EscalationDecision Decide(WorkBrief brief, ProviderSwitches switches, EscalationThresholds? thresholds = null)
    {
        var conf = double.IsFinite(brief.PlannerConfidence) ? Math.Clamp(brief.PlannerConfidence, 0, 1) : 0;
        var input = new EscalationInput(brief.NeedsBigBrain, brief.BigBrainReason ?? "", brief.Category, brief.Size, Math.Max(0, brief.EstimatedOutputTokens),
            TokenEstimator.Estimate(brief.Goal), conf, brief.Privacy, TurnKind.Work);
        return EscalationPolicy.Decide(input, switches, thresholds);
    }

    public async Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        var state = _state();
        var decision = Decide(brief, SwitchesOf(state), _thresholds);
        if (decision.Target == EscalationBrain.Self || state is null || brief.Category == WorkCategory.Research)
        {
            Publish(new AppliedEscalation(decision, Array.Empty<string>(), null,
                decision.Target == EscalationBrain.Self ? null : brief.Category == WorkCategory.Research ? "research keeps its source-reading engine" : "the model gateway is not started"));
            return await _inner.RunAsync(brief, language, report, ct).ConfigureAwait(false);
        }

        var route = Route(decision, state, brief.Privacy);
        report(new WorkProgress(0, 0));
        string? draft = null, used = null, failure = null;
        var brainStart = System.Diagnostics.Stopwatch.GetTimestamp();   // diagnostics: big-brain time goes to the turn summary
        var resp = await state.Router.CompleteAsync(new GatewayRequest
        {
            RequestId = $"work-big-{Interlocked.Increment(ref _seq)}-{Guid.NewGuid():N}",
            System = BigBrainSystem(language),
            Messages = new[] { new GatewayMessage(GatewayRole.User, brief.Goal) },
            MaxTokens = Math.Clamp(brief.EstimatedOutputTokens, 256, 8192),
            Privacy = PrivacyMap.ToGateway(brief.Privacy),
            Category = brief.Category switch
            {
                WorkCategory.Code => GatewayTaskCategory.Coding,
                WorkCategory.Document => GatewayTaskCategory.Document,
                WorkCategory.Reasoning => GatewayTaskCategory.Reasoning,
                _ => GatewayTaskCategory.Other
            },
            Stream = false
        }, route, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Mark(VAANI.Diagnostics.TurnStages.Brain, (long)System.Diagnostics.Stopwatch.GetElapsedTime(brainStart).TotalMilliseconds);
        if (resp.Success && !string.IsNullOrWhiteSpace(resp.Text)) { draft = resp.Text; used = resp.ProviderId; }
        else
        {
            if (resp.Error?.Code == GatewayErrorCode.Cancelled) ct.ThrowIfCancellationRequested();
            failure = resp.Error is { } e ? $"{e.Code}: {e.Message}" : "the big brain gave no answer";
        }
        Publish(new AppliedEscalation(decision, route, used, failure));

        // the local agent team checks and finishes the work (with the big brain's draft when there is one)
        var forAgents = draft is null ? brief
            : brief with { Goal = brief.Goal + "\n\nDraft from the big brain (" + used + "), to check, correct and finish:\n" + Clip(draft, MaxDraftChars) };
        var r = await _inner.RunAsync(forAgents, language, report, ct).ConfigureAwait(false);
        if (r.Succeeded && failure is not null)
            return r with { Text = (r.Text ?? "") + "\n\n(The big brain could not be reached - " + failure + " - so the local team did all of it.)" };
        return r;
    }

    private static IReadOnlyList<string> Route(EscalationDecision d, GatewayState s, PrivacyClass privacy)
    {
        var external = privacy == PrivacyClass.Normal && d.AllowExternal
            ? s.Registry.List().Where(p => p.IsExternal && p.Enabled).Select(p => p.Id).ToList()
            : new List<string>();
        return d.Target == EscalationBrain.BigExternal
            ? external.Concat(s.LocalOrder).Distinct(StringComparer.OrdinalIgnoreCase).ToList()
            : s.LocalOrder.Concat(external).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static string BigBrainSystem(LanguageCode l) =>
        "You are the big brain of a personal assistant. Do the task below completely and carefully. Do not invent facts, sources or measurements; " +
        "say plainly what you do not know. Write in " + (l switch { LanguageCode.Hindi => "Hindi (Devanagari)", LanguageCode.Hinglish => "Hinglish (Roman Hindi)", _ => "English" }) + ".";

    private static string Clip(string s, int max)
    {
        if (s.Length <= max) return s;
        var cut = char.IsHighSurrogate(s[max - 1]) ? max - 1 : max;
        return s[..cut];
    }

    private void Publish(AppliedEscalation a)
    {
        Last = a;
        try { Applied?.Invoke(a); } catch (Exception) { }
    }
}
