// Brain-Ears policy (A4a). 
// Pure (no I/O): what a validated packet means for THIS turn. Every rule has a positive and a negative test (VAANI.Tests.BrainEars.A4a*).
// Hardening beyond the JS source (deliberate, documented):
//   - a NaN / infinite confidence on a hand-built packet counts as 0 (JS would let NaN slip past "c < need" and carry out a control order).
//   - cancel_one without a target (only possible on a hand-built packet; the validator already turns it into unclear) is judged as unclear,
//     so ControlCancelOne is never returned without a target.
//   - a null context is the empty situation; the method never throws.
namespace VAANI.Brain.Ears;

public static class EarsPolicy
{
    public const double ControlThreshold = 0.7, ExplicitThreshold = 0.55, NotForMeDropThreshold = 0.6, UnclearThreshold = 0.5;

    public const string NoPacketReason = "no understanding available: the turn is judged as before";

    /// <summary>Port of decideVoiceAction. Never throws.</summary>
    public static EarsDecision Decide(EarsPacket? packet, EarsContext ctx)
    {
        try
        {
            return DecideCore(packet, ctx ?? EarsContext.Empty);
        }
        catch (Exception)
        {
            // unreachable by construction (pure arithmetic and string formatting); a defect here must not turn a sentence into an action.
            return new EarsDecision(EarsDecisionKind.Pass, NoPacketReason);
        }
    }

    private static EarsDecision DecideCore(EarsPacket? p, EarsContext ctx)
    {
        if (p is null) return new EarsDecision(EarsDecisionKind.Pass, NoPacketReason);
        var isExplicit = ctx.Explicit || ctx.Via == EarsVia.Button;
        var c = double.IsFinite(p.Confidence) ? p.Confidence : 0;
        var reason = p.Reason ?? "";
        var actName = SafeName(p.Act);

        if (EarsWire.IsControl(p.Act))
        {
            // a spoken order to stop is a command only when the sentence is meant for her
            if (p.Addressed == EarsAddressed.No)
                return new EarsDecision(EarsDecisionKind.Drop, $"{actName} heard but the sentence is not for Vaani ({reason})");
            if (p.Act == EarsAct.CancelOne && string.IsNullOrEmpty(p.Target))
                return c >= UnclearThreshold
                    ? new EarsDecision(EarsDecisionKind.Unclear, "cancel_one without a running task to cancel")
                    : new EarsDecision(EarsDecisionKind.Pass, "unclear but low confidence");
            var need = isExplicit || ctx.Speaking ? ExplicitThreshold : ControlThreshold;
            if (c < need)
                return new EarsDecision(EarsDecisionKind.Confirm, $"{actName} with confidence {EarsText.Fixed2(c)} (< {need.ToString(System.Globalization.CultureInfo.InvariantCulture)})", p.Target, p.Act);
            return p.Act switch
            {
                EarsAct.StopAll => new EarsDecision(EarsDecisionKind.ControlStopAll, reason),
                EarsAct.CancelOne => new EarsDecision(EarsDecisionKind.ControlCancelOne, reason, p.Target),
                _ => new EarsDecision(EarsDecisionKind.ControlStopSpeech, reason),
            };
        }

        if (p.Act == EarsAct.NotForMe || p.Addressed == EarsAddressed.No)
        {
            // she is never silent to someone who called her by name or pressed the mic: that is "unclear", not "ignore"
            if (isExplicit) return new EarsDecision(EarsDecisionKind.Unclear, $"explicitly addressed but not understood ({reason})");
            return c >= NotForMeDropThreshold
                ? new EarsDecision(EarsDecisionKind.Drop, $"not for Vaani: {reason}")
                : new EarsDecision(EarsDecisionKind.Pass, "probably not for Vaani but not sure: judged as before");
        }

        if (EarsWire.IsScreen(p.Act))
        {
            var need = isExplicit || ctx.Speaking ? ExplicitThreshold : ControlThreshold;
            if (c >= need)
                return new EarsDecision(p.Act == EarsAct.ScreenExplain ? EarsDecisionKind.ScreenExplain : EarsDecisionKind.OverlayClear, reason);
            return new EarsDecision(EarsDecisionKind.Pass, $"{actName} with low confidence ({EarsText.Fixed2(c)}): judged as before");
        }

        if (p.Act == EarsAct.Unclear)
            return c >= UnclearThreshold ? new EarsDecision(EarsDecisionKind.Unclear, reason) : new EarsDecision(EarsDecisionKind.Pass, "unclear but low confidence");

        if (p.Addressed == EarsAddressed.Unsure && !isExplicit && ctx.Via == EarsVia.FollowUp && c < UnclearThreshold)
            return new EarsDecision(EarsDecisionKind.Drop, "follow-up window: not sure it was meant for Vaani");

        return new EarsDecision(EarsDecisionKind.Pass, actName);
    }

    private static string SafeName(EarsAct a) => Enum.IsDefined(a) ? EarsWire.Act(a) : "unknown_act";
}
