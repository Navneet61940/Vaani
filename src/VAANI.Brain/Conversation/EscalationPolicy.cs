// W3Ab: escalation policy (self brain vs big brain), gate G10. PLAN_2026-12-12.md sections 9, 10, 12.
// Pure, deterministic, no I/O, never throws. Decides ONLY from structured fields (category, size, token estimates, confidence,
// privacy, turn kind, provider switches). It never reads free text: PlannerReason is echoed into the log reason, never parsed.
// New code (no legacy equivalent: the prototype had missions, not a self/big brain split).
using System.Globalization;

namespace VAANI.Brain.Conversation;

/// <summary>Which brain handles the turn. Named EscalationBrain (not "Brain") because a type called Brain would collide with the
/// VAANI.Brain namespace for every caller inside the VAANI.* namespaces.</summary>
public enum EscalationBrain { Self, BigLocal, BigExternal }

/// <summary>Closed reason codes for the decision log (section 12: every decision carries its "why").</summary>
public enum EscalationReasonCode
{
    /// <summary>Turn kind is reply / act / remember: always the self brain.</summary>
    SelfNotWorkTurn,
    /// <summary>Work category the self brain always handles (chat, control, memory, screen explain).</summary>
    SelfCategory,
    /// <summary>Heavy category but small/medium size, short output, small context, confident.</summary>
    SelfSmallTask,
    /// <summary>Long code generation (size Large or output >= LongOutputTokens).</summary>
    LongCode,
    /// <summary>Deep research synthesis (size Large or output >= LongOutputTokens).</summary>
    DeepResearch,
    /// <summary>Long document (size Large or output >= LongOutputTokens).</summary>
    LongDocument,
    /// <summary>Deep reasoning (size Large or output >= LongOutputTokens).</summary>
    DeepReasoning,
    /// <summary>Context >= LargeContextTokens on a heavy work category.</summary>
    LargeContext,
    /// <summary>Self-brain confidence below the floor on a heavy work task.</summary>
    LowConfidence,
    /// <summary>Escalation warranted, privacy Private, local big brain not enabled: stays Self (never external).</summary>
    PrivateNoLocalBigBrain,
    /// <summary>Escalation warranted, no big-brain provider enabled: stays Self. The caller may tell the user honestly.</summary>
    NoProviderEnabled,
    /// <summary>Malformed input (negative tokens, NaN/out-of-range confidence, undefined enum, work turn without a category,
    /// invalid thresholds): safe Self.</summary>
    Invalid
}

/// <summary>Structured inputs only. PlannerReason is a log echo, never interpreted.</summary>
public sealed record EscalationInput(
    bool PlannerNeedsBigBrain,
    string PlannerReason,
    WorkCategory Category,
    TaskSize Size,
    int EstimatedOutputTokens,
    int ContextTokens,
    double PlannerConfidence,
    PrivacyClass Privacy,
    TurnKind Kind);

/// <summary>Which big-brain providers the owner has switched on. Default: none (section 9 rule 1: per-provider switch, default OFF).
/// The local brain stays on this machine; nothing leaves it.</summary>
public sealed class ProviderSwitches
{
    public static ProviderSwitches None { get; } = new(false);

    public ProviderSwitches(bool localBigBrainEnabled, IEnumerable<string>? enabledExternalProviderIds = null)
    {
        LocalBigBrainEnabled = localBigBrainEnabled;
        var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (enabledExternalProviderIds is not null)
            foreach (var id in enabledExternalProviderIds)
                if (!string.IsNullOrWhiteSpace(id)) set.Add(id.Trim());
        EnabledExternalProviderIds = set;
    }

    public bool LocalBigBrainEnabled { get; }
    public IReadOnlySet<string> EnabledExternalProviderIds { get; }
    public bool AnyExternalEnabled => EnabledExternalProviderIds.Count > 0;
}

/// <summary>Configurable thresholds. The defaults are AGENT DEFAULTS chosen for a small (0.8B-4B) self brain, NOT owner values;
/// they must be tuned on the sealed G10 set.</summary>
public sealed record EscalationThresholds(int LongOutputTokens = 1500, int LargeContextTokens = 6000, double LowConfidenceFloor = 0.6)
{
    /// <summary>Agent defaults: output >= 1500 tokens is long, context >= 6000 tokens is large, confidence &lt; 0.6 is low.</summary>
    public static EscalationThresholds Default { get; } = new();

    public bool IsValid =>
        LongOutputTokens > 0 && LargeContextTokens > 0 &&
        !double.IsNaN(LowConfidenceFloor) && LowConfidenceFloor >= 0.0 && LowConfidenceFloor <= 1.0;
}

/// <summary>The decision. AllowExternal is true only when privacy is Normal and an external provider is enabled (the gateway may
/// then use / fall back to it). PlannerHintOverridden: the planner's NeedsBigBrain flag disagreed with the policy's judgement (Warranted).
/// Warranted: the task deserved a big brain (true also when it stayed Self for lack of a provider).</summary>
public sealed record EscalationDecision(EscalationBrain Target, bool AllowExternal, string Reason, EscalationReasonCode Code)
{
    public bool PlannerHintOverridden { get; init; }
    public bool Warranted { get; init; }
}

public static class EscalationPolicy
{
    /// <summary>Core decision from primitive structured fields. Never throws.</summary>
    public static EscalationDecision Decide(EscalationInput? input, ProviderSwitches? switches = null, EscalationThresholds? thresholds = null)
    {
        switches ??= ProviderSwitches.None;
        thresholds ??= EscalationThresholds.Default;

        if (input is null) return Invalid("no input", false);
        if (!thresholds.IsValid) return Invalid("invalid thresholds", input.PlannerNeedsBigBrain);
        var problem = Validate(input);
        if (problem is not null) return Invalid(problem, input.PlannerNeedsBigBrain);

        var hint = input.PlannerNeedsBigBrain;

        // 1. Only work turns can escalate. Reply / act / remember stay with the self brain.
        if (input.Kind != TurnKind.Work)
            return Self(EscalationReasonCode.SelfNotWorkTurn, $"{Name(input.Kind)} turn, self brain handles it", input);

        // 2. Light work categories always stay Self (section 10: chat, control, memory, screen explain are the small brain's job).
        if (!IsHeavyCategory(input.Category))
            return Self(EscalationReasonCode.SelfCategory, $"{Name(input.Category)} work, self brain handles it", input);

        // 3. Heavy category: is it actually large?
        var warrant = Warrant(input, thresholds);
        if (warrant is null)
            return Self(EscalationReasonCode.SelfSmallTask,
                $"{Name(input.Category)} task is {Name(input.Size)}, output {input.EstimatedOutputTokens} tokens, context {input.ContextTokens} tokens, confidence {Fmt(input.PlannerConfidence)}: self brain handles it",
                input);

        var (code, why) = warrant.Value;

        // 4. Pick a provider. Private never goes external.
        if (input.Privacy == PrivacyClass.Private)
        {
            if (switches.LocalBigBrainEnabled)
                return Big(EscalationBrain.BigLocal, false, code, $"{why}; private, local big brain", hint);
            return new EscalationDecision(EscalationBrain.Self, false, $"{why}; private, no local big brain", EscalationReasonCode.PrivateNoLocalBigBrain)
            { Warranted = true, PlannerHintOverridden = !hint };
        }

        if (switches.LocalBigBrainEnabled)
            return Big(EscalationBrain.BigLocal, switches.AnyExternalEnabled, code,
                $"{why}; local big brain" + (switches.AnyExternalEnabled ? ", external allowed as fallback" : ""), hint);
        if (switches.AnyExternalEnabled)
            return Big(EscalationBrain.BigExternal, true, code, $"{why}; external big brain (owner enabled)", hint);

        return new EscalationDecision(EscalationBrain.Self, false, $"{why}; no big-brain provider enabled", EscalationReasonCode.NoProviderEnabled)
        { Warranted = true, PlannerHintOverridden = !hint };
    }

    /// <summary>Overload over the planner packet. Category / size / output estimate come from packet.Work; contextTokens is the
    /// caller's measured context (the packet does not carry it). Never throws.</summary>
    public static EscalationDecision Decide(ConversationPlanPacket? packet, int contextTokens, ProviderSwitches? switches = null, EscalationThresholds? thresholds = null)
    {
        if (packet is null) return Invalid("no plan packet", false);
        if (packet.Kind == TurnKind.Work && packet.Work is null)
            return Invalid("work turn without a work brief", packet.NeedsBigBrain);
        var work = packet.Work;
        var input = new EscalationInput(
            packet.NeedsBigBrain,
            packet.BigBrainReason ?? "",
            work?.Category ?? WorkCategory.None,
            work?.Size ?? TaskSize.Small,
            work?.EstimatedOutputTokens ?? 0,
            contextTokens,
            packet.Confidence,
            packet.Privacy,
            packet.Kind);
        return Decide(input, switches, thresholds);
    }

    /// <summary>Code, research, document and reasoning are the only categories that can be large.</summary>
    public static bool IsHeavyCategory(WorkCategory c) =>
        c is WorkCategory.Code or WorkCategory.Research or WorkCategory.Document or WorkCategory.Reasoning;

    private static (EscalationReasonCode Code, string Why)? Warrant(EscalationInput i, EscalationThresholds t)
    {
        bool longOut = i.EstimatedOutputTokens >= t.LongOutputTokens;
        if (i.Size == TaskSize.Large || longOut)
        {
            var basis = i.Size == TaskSize.Large ? "size large" : $"output {i.EstimatedOutputTokens} >= {t.LongOutputTokens} tokens";
            return i.Category switch
            {
                WorkCategory.Code => (EscalationReasonCode.LongCode, $"long code generation ({basis})"),
                WorkCategory.Research => (EscalationReasonCode.DeepResearch, $"deep research synthesis ({basis})"),
                WorkCategory.Document => (EscalationReasonCode.LongDocument, $"long document ({basis})"),
                _ => (EscalationReasonCode.DeepReasoning, $"deep reasoning ({basis})"),
            };
        }
        if (i.ContextTokens >= t.LargeContextTokens)
            return (EscalationReasonCode.LargeContext, $"large-context {Name(i.Category)} ({i.ContextTokens} >= {t.LargeContextTokens} tokens)");
        if (i.PlannerConfidence < t.LowConfidenceFloor)
            return (EscalationReasonCode.LowConfidence, $"low self-brain confidence {Fmt(i.PlannerConfidence)} < {Fmt(t.LowConfidenceFloor)} on {Name(i.Category)} work");
        return null;
    }

    private static string? Validate(EscalationInput i)
    {
        if (!Enum.IsDefined(i.Kind)) return "undefined turn kind";
        if (!Enum.IsDefined(i.Category)) return "undefined work category";
        if (!Enum.IsDefined(i.Size)) return "undefined task size";
        if (!Enum.IsDefined(i.Privacy)) return "undefined privacy class";
        if (i.EstimatedOutputTokens < 0) return "negative output token estimate";
        if (i.ContextTokens < 0) return "negative context tokens";
        if (double.IsNaN(i.PlannerConfidence) || double.IsInfinity(i.PlannerConfidence)) return "confidence is not a number";
        if (i.PlannerConfidence < 0.0 || i.PlannerConfidence > 1.0) return "confidence outside 0..1";
        if (i.Kind == TurnKind.Work && i.Category == WorkCategory.None) return "work turn without a category";
        return null;
    }

    private static EscalationDecision Self(EscalationReasonCode code, string why, EscalationInput i)
    {
        var reason = i.PlannerNeedsBigBrain
            ? $"{why}; planner big-brain hint overridden" + (string.IsNullOrWhiteSpace(i.PlannerReason) ? "" : $" (planner said: {Clip(i.PlannerReason)})")
            : why;
        return new EscalationDecision(EscalationBrain.Self, false, reason, code) { PlannerHintOverridden = i.PlannerNeedsBigBrain };
    }

    private static EscalationDecision Big(EscalationBrain target, bool allowExternal, EscalationReasonCode code, string why, bool hint) =>
        new(target, allowExternal, hint ? why : $"{why}; escalated although the planner did not ask", code)
        { PlannerHintOverridden = !hint, Warranted = true };

    private static EscalationDecision Invalid(string problem, bool hint) =>
        new(EscalationBrain.Self, false, $"invalid input ({problem}), self brain, safe default", EscalationReasonCode.Invalid)
        { PlannerHintOverridden = hint };

    private static string Name<T>(T e) where T : struct, Enum => e.ToString().ToLowerInvariant();
    private static string Fmt(double d) => d.ToString("0.###", CultureInfo.InvariantCulture);
    private static string Clip(string s) => s.Length <= 120 ? s : s[..120] + "...";
}
