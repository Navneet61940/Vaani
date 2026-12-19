// Validation / policy assertions of the ears contract
//   tests/unit/voice-understand.test.mjs        (lines 10-61: control orders, reported speech, phone call, thresholds, cancel_one, garble, answer_pending, validation)
//   tests/unit/voice-stop-all-integration.test.mjs (lines 13-61: the ears' packets for "stop all", a normal request, a phone call)
//   tests/unit/screen-voice-integration.test.mjs   (lines 47-55: screen_explain / overlay_clear policy, garbage act rejected)
// plus contract tests for the C# port (wire names, closed enums, clipping, thresholds at their boundaries).
using System.Text.Json;
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public sealed class A4aEarsPortTests
{
    private static readonly RunningTask[] Run2 = [new("msn_a1", "top 5 news"), new("msn_b2", "HR website")];

    private static string J(string addressed, string act, double confidence, string? target = null, string reason = "x") =>
        JsonSerializer.Serialize(new Dictionary<string, object?> { ["addressed"] = addressed, ["act"] = act, ["target"] = target, ["confidence"] = confidence, ["reason"] = reason });

    private static EarsContext Ctx(string text = "x", EarsVia via = EarsVia.Unknown, bool isExplicit = false, bool speaking = false,
        IReadOnlyList<RunningTask>? running = null, string? pending = null) =>
        EarsContext.Build(new EarsInput { Text = text, Via = via, Explicit = isExplicit, Speaking = speaking, Running = running ?? [], Pending = pending });

    private static (EarsPacket? Packet, EarsDecision Decision) Read(string raw, EarsContext ctx)
    {
        var p = EarsPacketValidator.Validate(raw, ctx);
        return (p, EarsPolicy.Decide(p, ctx));
    }

    private static EarsPacket P(EarsAddressed a, EarsAct act, double c, string? target = null, string reason = "x") => new(a, act, target, c, reason, "model");

    // ---------------- voice-understand.test.mjs ----------------

    [Theory]
    [InlineData("stop all the tasks")]
    [InlineData("sab kaam band kar do yaar")]
    [InlineData("रुको, सब रोक दो")]
    public void StopAll_InThreeLanguages_IsControlOrder(string sentence)
    {
        var (p, d) = Read(J("yes", "stop_all", 0.94), Ctx(sentence, EarsVia.Wake, running: Run2));
        Assert.NotNull(p);
        Assert.Equal("model", p!.By);
        Assert.Equal(EarsDecisionKind.ControlStopAll, d.Do);
    }

    [Theory]
    [InlineData("I told him to stop all tasks at the office")]
    [InlineData("maine usko bola tha sab kaam band karo")]
    [InlineData("मैंने उसे कहा था कि सब काम रोक दो")]
    public void ReportedSpeech_IsNeverACommand(string sentence)
    {
        var ctx = Ctx(sentence, EarsVia.FollowUp, running: Run2);
        Assert.Equal(EarsDecisionKind.Drop, Read(J("no", "not_for_me", 0.9, reason: "reported"), ctx).Decision.Do);
        // even if a model wrongly says stop_all, addressed:no blocks the order
        Assert.Equal(EarsDecisionKind.Drop, Read(J("no", "stop_all", 0.9), ctx).Decision.Do);
        Assert.Equal(EarsDecisionKind.Drop, Read(J("no", "stop_speech", 0.99), ctx).Decision.Do);
        Assert.Equal(EarsDecisionKind.Drop, Read(J("no", "cancel_one", 0.99, "msn_a1"), ctx).Decision.Do);
    }

    [Fact]
    public void ReportedSpeech_AddressedNo_NeverControl_EvenExplicitOrSpeaking()
    {
        foreach (var act in new[] { EarsAct.StopAll, EarsAct.StopSpeech, EarsAct.CancelOne })
        foreach (var ctx in new[] { Ctx(isExplicit: true, running: Run2), Ctx(via: EarsVia.Button, running: Run2), Ctx(speaking: true, running: Run2) })
        {
            var d = EarsPolicy.Decide(P(EarsAddressed.No, act, 1.0, act == EarsAct.CancelOne ? "msn_a1" : null), ctx);
            Assert.Equal(EarsDecisionKind.Drop, d.Do);
        }
    }

    [Fact]
    public void PhoneCall_CreatesNothing_UnlessCalledByNameOrButton()
    {
        var j = J("no", "not_for_me", 0.88, reason: "phone call");
        Assert.Equal(EarsDecisionKind.Drop, Read(j, Ctx("yes I will send the invoice tomorrow", EarsVia.FollowUp)).Decision.Do);
        Assert.Equal(EarsDecisionKind.Unclear, Read(j, Ctx("Vaani yes I will send the invoice", EarsVia.Wake, isExplicit: true)).Decision.Do);
        Assert.Equal(EarsDecisionKind.Unclear, Read(j, Ctx("hello", EarsVia.Button)).Decision.Do);
        Assert.Equal(EarsDecisionKind.Pass, Read(J("no", "not_for_me", 0.4, reason: "phone call"), Ctx("hmm okay", EarsVia.FollowUp)).Decision.Do);
    }

    [Fact]
    public void ExplicitNotForMe_IsUnclear_WithReason()
    {
        var d = EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.NotForMe, 0.95, reason: "phone"), Ctx(isExplicit: true));
        Assert.Equal(EarsDecisionKind.Unclear, d.Do);
        Assert.Equal("explicitly addressed but not understood (phone)", d.Reason);
        // addressed:no on a normal act is treated like not_for_me
        Assert.Equal(EarsDecisionKind.Unclear, EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.Task, 0.95), Ctx(via: EarsVia.Button)).Do);
        Assert.Equal(EarsDecisionKind.Drop, EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.Task, 0.95), Ctx(via: EarsVia.FollowUp)).Do);
    }

    [Fact]
    public void LowConfidenceStop_AsksFirst_WhileSpeakingLowerBar()
    {
        var j = J("yes", "stop_all", 0.6);
        var a = Read(j, Ctx("stop everything", EarsVia.FollowUp)).Decision;
        Assert.Equal(EarsDecisionKind.Confirm, a.Do);
        Assert.Equal(EarsAct.StopAll, a.Act);
        Assert.Equal("stop_all with confidence 0.60 (< 0.7)", a.Reason);
        Assert.Equal(EarsDecisionKind.ControlStopAll, Read(j, Ctx("stop everything", EarsVia.FollowUp, speaking: true)).Decision.Do);
    }

    [Fact]
    public void CancelOne_TargetMustBeRunning()
    {
        var ok = Read(J("yes", "cancel_one", 0.9, "msn_a1"), Ctx("that news task cancel kar do", EarsVia.Wake, running: Run2));
        Assert.Equal(new EarsDecision(EarsDecisionKind.ControlCancelOne, "x", "msn_a1"), ok.Decision);

        var ghost = Read(J("yes", "cancel_one", 0.9, "msn_zzz"), Ctx("cancel the invoice task", EarsVia.Wake, running: Run2));
        Assert.Equal(EarsAct.Unclear, ghost.Packet!.Act);
        Assert.True(ghost.Packet.InvalidTarget);
        Assert.Null(ghost.Packet.Target);
        Assert.Equal(0.5, ghost.Packet.Confidence);
        Assert.Equal(EarsPacketValidator.NoTargetReason, ghost.Packet.Reason);
        Assert.Equal(EarsDecisionKind.Unclear, ghost.Decision.Do);
    }

    [Fact]
    public void CancelOne_MissingOrNonStringTarget_IsUnclearInvalid()
    {
        var ctx = Ctx(running: Run2);
        foreach (var raw in new[]
                 {
                     """{"addressed":"yes","act":"cancel_one","confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":null,"confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":1,"confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":["msn_a1"],"confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":"MSN_A1","confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":"msn_a1 ","confidence":0.9}""",
                     """{"addressed":"yes","act":"cancel_one","target":"","confidence":0.9}""",
                 })
        {
            var p = EarsPacketValidator.Validate(raw, ctx);
            Assert.NotNull(p);
            Assert.Equal(EarsAct.Unclear, p!.Act);
            Assert.True(p.InvalidTarget, raw);
            Assert.Null(p.Target);
        }
        // low confidence keeps its value (min(c, 0.5))
        Assert.Equal(0.3, EarsPacketValidator.Validate(J("yes", "cancel_one", 0.3, "nope"), ctx)!.Confidence);
        // nothing running: any target is invalid
        Assert.True(EarsPacketValidator.Validate(J("yes", "cancel_one", 0.9, "msn_a1"), Ctx())!.InvalidTarget);
    }

    [Fact]
    public void TargetOnNonCancelAct_IsDropped()
    {
        var ctx = Ctx(running: Run2);
        foreach (var act in EarsWire.AllActs.Where(a => a != EarsAct.CancelOne))
        {
            var p = EarsPacketValidator.Validate(J("yes", EarsWire.Act(act), 0.9, "msn_a1"), Ctx(running: Run2, pending: "Which folder?"));
            Assert.NotNull(p);
            Assert.Null(p!.Target);
            Assert.False(p.InvalidTarget);
        }
        Assert.Null(EarsPacketValidator.Validate(J("yes", "stop_all", 0.9, "msn_a1"), ctx)!.Target);
    }

    [Fact]
    public void GarbledSpeech_OneCalmLine_NormalWorkPasses()
    {
        var g = Read(J("unsure", "unclear", 0.8, reason: "meaningless"), Ctx("chintu chintu to peter upon there", EarsVia.FollowUp));
        Assert.Equal(EarsDecisionKind.Unclear, g.Decision.Do);
        foreach (var act in new[] { "task", "question", "chat" })
        {
            var d = Read(J("yes", act, 0.95), Ctx("x", EarsVia.Wake)).Decision;
            Assert.Equal(EarsDecisionKind.Pass, d.Do);
            Assert.Equal(act, d.Reason);
        }
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.Unclear, 0.49), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.Unclear, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.Unclear, 0.5), Ctx()).Do);
    }

    [Fact]
    public void AnswerPending_WithoutPending_IsTask()
    {
        var u = EarsPacketValidator.Validate(J("yes", "answer_pending", 0.9), Ctx("yes do it", EarsVia.Wake))!;
        Assert.Equal(EarsAct.Task, u.Act);
        Assert.Equal(0.6, u.Confidence);
        Assert.Equal(EarsPacketValidator.NoPendingReason, u.Reason);
        Assert.Equal(0.4, EarsPacketValidator.Validate(J("yes", "answer_pending", 0.4), Ctx())!.Confidence);
        var w = EarsPacketValidator.Validate(J("yes", "answer_pending", 0.9), Ctx("yes do it", EarsVia.Wake, pending: "Which folder?"))!;
        Assert.Equal(EarsAct.AnswerPending, w.Act);
        Assert.Equal(0.9, w.Confidence);
        // a whitespace-only pending question is no pending question
        Assert.Equal(EarsAct.Task, EarsPacketValidator.Validate(J("yes", "answer_pending", 0.9), Ctx(pending: "   "))!.Act);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(w, Ctx(pending: "Which folder?")).Do);
    }

    [Fact]
    public void Validation_ClosedEnums_ThinkTagsAndFences_JunkRejected()
    {
        var ctx = Ctx(running: Run2);
        Assert.NotNull(EarsPacketValidator.Validate("<think>hmm</think>```json\n{\"addressed\":\"yes\",\"act\":\"task\",\"confidence\":0.9,\"reason\":\"r\"}\n```", ctx));
        Assert.Null(EarsPacketValidator.Validate("""{"addressed":"maybe","act":"task"}""", ctx));
        Assert.Null(EarsPacketValidator.Validate("""{"addressed":"yes","act":"destroy_all"}""", ctx));
        Assert.Null(EarsPacketValidator.Validate("sure, I will stop", ctx));
        Assert.Equal(1.0, EarsPacketValidator.Validate("""{"addressed":"yes","act":"task","confidence":7}""", ctx)!.Confidence);
        // screen-voice-integration: a garbage act is rejected even with no context
        Assert.Null(EarsPacketValidator.Validate("""{"addressed":"yes","act":"explode","confidence":0.9}""", null!));
    }

    [Theory]
    [InlineData("<think>the user wants {stop} maybe</think>{\"addressed\":\"yes\",\"act\":\"chat\",\"confidence\":0.8}", EarsAct.Chat)]
    [InlineData("<think>a</think><think>b {x}</think> {\"addressed\":\"yes\",\"act\":\"question\",\"confidence\":0.8}", EarsAct.Question)]
    [InlineData("```JSON\n{\"addressed\":\"yes\",\"act\":\"chat\"}\n```", EarsAct.Chat)]
    [InlineData("```\n{\"addressed\":\"no\",\"act\":\"not_for_me\"}\n```", EarsAct.NotForMe)]
    [InlineData("Here you go: {\"addressed\":\"yes\",\"act\":\"task\"} done.", EarsAct.Task)]
    [InlineData("I reasoned {about it} quietly</think>{\"addressed\":\"yes\",\"act\":\"stop_speech\",\"confidence\":0.9}", EarsAct.StopSpeech)]
    [InlineData("<think>still thinking about it... {\"addressed\":\"yes\",\"act\":\"chat\"}", EarsAct.Chat)]
    [InlineData("[{\"addressed\":\"yes\",\"act\":\"stop_all\"}, 1]", EarsAct.StopAll)]   // cut from the first { to the last }, as parseJson
    public void Validation_TolerantWrappers(string raw, EarsAct expected)
    {
        var p = EarsPacketValidator.Validate(raw, Ctx());
        Assert.NotNull(p);
        Assert.Equal(expected, p!.Act);
    }

    [Theory]
    [InlineData("<think>{\"addressed\":\"yes\",\"act\":\"stop_all\",\"confidence\":0.9}</think>")]   // the packet only inside the thought
    [InlineData("{\"addressed\":\"yes\",\"act\":\"stop_all\",\"confidence\":0.9}<think>let me reconsider")]   // unclosed thought, nothing after
    [InlineData("<think>I think stop_all")]
    [InlineData("")]
    [InlineData(null)]
    [InlineData("{}")]
    [InlineData("}{")]
    [InlineData("{\"addressed\":\"yes\",\"act\":\"stop_all\"")]
    [InlineData("{\"addressed\":\"yes\",\"act\":\"stop_all\",}")]
    [InlineData("{'addressed':'yes','act':'stop_all'}")]
    [InlineData("{\"addressed\":true,\"act\":\"stop_all\"}")]
    [InlineData("{\"addressed\":\"yes\",\"act\":null}")]
    [InlineData("{\"addressed\":\"yes\",\"act\":[\"stop_all\"]}")]
    [InlineData("{\"addressed\":\"yes\"}")]
    [InlineData("{\"act\":\"stop_all\"}")]
    public void Validation_Rejects(string? raw)
    {
        Assert.Null(EarsPacketValidator.Validate(raw, Ctx(running: Run2)));
    }

    [Fact]
    public void Validation_DuplicateKeys_LastWins_AsJsonParse()
    {
        var p = EarsPacketValidator.Validate("""{"addressed":"yes","act":"stop_all","act":"chat","confidence":0.9}""", Ctx());
        Assert.Equal(EarsAct.Chat, p!.Act);
    }

    [Fact]
    public void EveryAct_Parses_AndRoundTrips()
    {
        Assert.Equal(11, EarsWire.AllActs.Count);
        var names = new[] { "stop_all", "stop_speech", "cancel_one", "answer_pending", "screen_explain", "overlay_clear", "task", "question", "chat", "not_for_me", "unclear" };
        Assert.Equal(names, EarsWire.AllActs.Select(EarsWire.Act).ToArray());
        foreach (var n in names)
        {
            Assert.True(EarsWire.TryParseAct(n, out var a));
            Assert.Equal(n, EarsWire.Act(a));
            var target = a == EarsAct.CancelOne ? "msn_a1" : null;
            var p = EarsPacketValidator.Validate(J("yes", n, 0.9, target), Ctx(running: Run2, pending: "Which folder?"));
            Assert.Equal(a, p!.Act);
        }
        foreach (var n in new[] { "yes", "no", "unsure" })
        {
            Assert.True(EarsWire.TryParseAddressed(n, out var x));
            Assert.Equal(n, EarsWire.Addressed(x));
        }
    }

    [Theory]
    [InlineData("STOP_ALL")] [InlineData("Stop_All")] [InlineData("stopall")] [InlineData(" stop_all")] [InlineData("stop_all ")]
    [InlineData("stop-all")] [InlineData("stop all")] [InlineData("StopAll")] [InlineData("destroy_all")] [InlineData("")] [InlineData(null)]
    [InlineData("TASK")] [InlineData("not-for-me")] [InlineData("notforme")] [InlineData("सब रोको")] [InlineData("stop_all\n")] [InlineData("stop_аll")]
    [InlineData("0")] [InlineData("Unclear")]
    public void NonMemberActStrings_AreRejected(string? s)
    {
        Assert.False(EarsWire.TryParseAct(s, out _));
        var raw = JsonSerializer.Serialize(new Dictionary<string, object?> { ["addressed"] = "yes", ["act"] = s, ["confidence"] = 0.9 });
        Assert.Null(EarsPacketValidator.Validate(raw, Ctx()));
    }

    [Theory]
    [InlineData("YES")] [InlineData("Yes")] [InlineData(" yes")] [InlineData("maybe")] [InlineData("haan")] [InlineData("हाँ")] [InlineData("")] [InlineData(null)] [InlineData("true")]
    public void NonMemberAddressedStrings_AreRejected(string? s)
    {
        Assert.False(EarsWire.TryParseAddressed(s, out _));
        var raw = JsonSerializer.Serialize(new Dictionary<string, object?> { ["addressed"] = s, ["act"] = "task", ["confidence"] = 0.9 });
        Assert.Null(EarsPacketValidator.Validate(raw, Ctx()));
    }

    [Fact]
    public void WireNames_ViaDecisionAndPredicates()
    {
        Assert.Equal("follow-up", EarsWire.Via(EarsVia.FollowUp));
        Assert.Equal("unknown", EarsWire.Via(EarsVia.Unknown));
        Assert.Equal(EarsVia.FollowUp, EarsWire.ParseVia("follow-up"));
        Assert.Equal(EarsVia.Wake, EarsWire.ParseVia("wake"));
        Assert.Equal(EarsVia.Button, EarsWire.ParseVia("button"));
        foreach (var s in new[] { "Follow-Up", "followup", "follow_up", "WAKE", "", null, "mic" }) Assert.Equal(EarsVia.Unknown, EarsWire.ParseVia(s));
        Assert.Equal(new[] { "control_stop_all", "control_stop_speech", "control_cancel_one", "screen_explain", "overlay_clear", "drop", "unclear", "confirm", "pass" },
            Enum.GetValues<EarsDecisionKind>().Select(EarsWire.Decision).ToArray());
        Assert.Equal(new[] { EarsAct.StopAll, EarsAct.StopSpeech, EarsAct.CancelOne }, EarsWire.AllActs.Where(EarsWire.IsControl).ToArray());
        Assert.Equal(new[] { EarsAct.ScreenExplain, EarsAct.OverlayClear }, EarsWire.AllActs.Where(EarsWire.IsScreen).ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => EarsWire.Act((EarsAct)99));
    }

    [Theory]
    [InlineData("0.9", 0.9)]
    [InlineData("\" 0.85 \"", 0.85)]
    [InlineData("\"1e-1\"", 0.1)]
    [InlineData("-3", 0.0)]
    [InlineData("1.0000001", 1.0)]
    [InlineData("\"abc\"", 0.5)]
    [InlineData("\"\"", 0.5)]
    [InlineData("\"NaN\"", 0.5)]
    [InlineData("\"Infinity\"", 0.5)]
    [InlineData("\"-Infinity\"", 0.5)]
    [InlineData("1e400", 0.5)]
    [InlineData("null", 0.5)]
    [InlineData("true", 0.5)]
    [InlineData("[0.9]", 0.5)]
    [InlineData("{\"v\":0.9}", 0.5)]
    [InlineData("0", 0.0)]
    public void Confidence_ClampNaNString(string literal, double expected)
    {
        var p = EarsPacketValidator.Validate("{\"addressed\":\"yes\",\"act\":\"task\",\"confidence\":" + literal + "}", Ctx());
        Assert.NotNull(p);
        Assert.Equal(expected, p!.Confidence, 10);
    }

    [Fact]
    public void Confidence_Missing_IsHalf()
    {
        Assert.Equal(0.5, EarsPacketValidator.Validate("""{"addressed":"yes","act":"task"}""", Ctx())!.Confidence);
    }

    [Fact]
    public void Reason_ClippedCollapsed_NonStringEmpty()
    {
        var p = EarsPacketValidator.Validate(J("yes", "task", 0.9, reason: "  asks \n\t to   build " + new string('x', 300)), Ctx())!;
        Assert.Equal(100, p.Reason.Length);
        Assert.StartsWith("asks to build xxx", p.Reason);
        Assert.Equal("", EarsPacketValidator.Validate("""{"addressed":"yes","act":"task","reason":42}""", Ctx())!.Reason);
        Assert.Equal("", EarsPacketValidator.Validate("""{"addressed":"yes","act":"task"}""", Ctx())!.Reason);
        Assert.Equal("model", EarsPacketValidator.Validate("""{"addressed":"yes","act":"task"}""", Ctx())!.By);
        Assert.Equal("सब काम रोकने को कहा", EarsPacketValidator.Validate(J("yes", "stop_all", 0.9, reason: "सब काम  रोकने को कहा"), Ctx())!.Reason);
    }

    // ---------------- thresholds at their boundaries ----------------

    [Theory]
    [InlineData(0.69, false, false, EarsVia.FollowUp, EarsDecisionKind.Confirm)]
    [InlineData(0.7, false, false, EarsVia.FollowUp, EarsDecisionKind.ControlStopAll)]
    [InlineData(0.7, false, false, EarsVia.Wake, EarsDecisionKind.ControlStopAll)]
    [InlineData(0.54, true, false, EarsVia.Wake, EarsDecisionKind.Confirm)]
    [InlineData(0.55, true, false, EarsVia.Wake, EarsDecisionKind.ControlStopAll)]
    [InlineData(0.54, false, false, EarsVia.Button, EarsDecisionKind.Confirm)]
    [InlineData(0.55, false, false, EarsVia.Button, EarsDecisionKind.ControlStopAll)]
    [InlineData(0.54, false, true, EarsVia.FollowUp, EarsDecisionKind.Confirm)]
    [InlineData(0.55, false, true, EarsVia.FollowUp, EarsDecisionKind.ControlStopAll)]
    [InlineData(0.6, false, false, EarsVia.Wake, EarsDecisionKind.Confirm)]   // wake word alone is not "explicit"
    public void ControlThresholds_AtBoundaries(double c, bool isExplicit, bool speaking, EarsVia via, EarsDecisionKind expected)
    {
        Assert.Equal(expected, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopAll, c), Ctx(via: via, isExplicit: isExplicit, speaking: speaking)).Do);
        var speech = EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopSpeech, c), Ctx(via: via, isExplicit: isExplicit, speaking: speaking)).Do;
        Assert.Equal(expected == EarsDecisionKind.Confirm ? EarsDecisionKind.Confirm : EarsDecisionKind.ControlStopSpeech, speech);
        var one = EarsPolicy.Decide(P(EarsAddressed.Unsure, EarsAct.CancelOne, c, "msn_a1"), Ctx(via: via, isExplicit: isExplicit, speaking: speaking, running: Run2));
        Assert.Equal(expected == EarsDecisionKind.Confirm ? EarsDecisionKind.Confirm : EarsDecisionKind.ControlCancelOne, one.Do);
        Assert.Equal("msn_a1", one.Target);
    }

    [Fact]
    public void Confirm_CarriesActAndTarget()
    {
        var d = EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.CancelOne, 0.5, "msn_b2"), Ctx(running: Run2));
        Assert.Equal(new EarsDecision(EarsDecisionKind.Confirm, "cancel_one with confidence 0.50 (< 0.7)", "msn_b2", EarsAct.CancelOne), d);
        var e = EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopSpeech, 0.5), Ctx(speaking: true));
        Assert.Equal("stop_speech with confidence 0.50 (< 0.55)", e.Reason);
    }

    [Theory]
    [InlineData(0.59, false, EarsDecisionKind.Pass)]
    [InlineData(0.6, false, EarsDecisionKind.Drop)]
    [InlineData(0.1, true, EarsDecisionKind.Unclear)]
    [InlineData(0.99, true, EarsDecisionKind.Unclear)]
    public void NotForMe_Boundaries(double c, bool isExplicit, EarsDecisionKind expected)
    {
        Assert.Equal(expected, EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.NotForMe, c), Ctx(via: EarsVia.FollowUp, isExplicit: isExplicit)).Do);
        // not_for_me with a confused "yes" still goes the not-for-me way
        Assert.Equal(expected, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.NotForMe, c), Ctx(via: EarsVia.FollowUp, isExplicit: isExplicit)).Do);
    }

    [Theory]
    [InlineData(0.49, EarsVia.FollowUp, false, EarsDecisionKind.Drop)]
    [InlineData(0.5, EarsVia.FollowUp, false, EarsDecisionKind.Pass)]
    [InlineData(0.2, EarsVia.Wake, false, EarsDecisionKind.Pass)]
    [InlineData(0.2, EarsVia.Unknown, false, EarsDecisionKind.Pass)]
    [InlineData(0.2, EarsVia.FollowUp, true, EarsDecisionKind.Pass)]
    [InlineData(0.2, EarsVia.Button, false, EarsDecisionKind.Pass)]
    public void FollowUpUnsure_Drop(double c, EarsVia via, bool isExplicit, EarsDecisionKind expected)
    {
        var d = EarsPolicy.Decide(P(EarsAddressed.Unsure, EarsAct.Task, c), Ctx(via: via, isExplicit: isExplicit));
        Assert.Equal(expected, d.Do);
        if (expected == EarsDecisionKind.Drop) Assert.Equal("follow-up window: not sure it was meant for Vaani", d.Reason);
        // a sure "yes" in the follow-up window is never dropped
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.Task, c), Ctx(via: via, isExplicit: isExplicit)).Do);
    }

    [Fact]
    public void NullPacket_Passes_NullContextSafe()
    {
        var d = EarsPolicy.Decide(null, Ctx());
        Assert.Equal(EarsDecisionKind.Pass, d.Do);
        Assert.Equal("no understanding available: the turn is judged as before", d.Reason);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(null, null!).Do);
        Assert.Equal(EarsDecisionKind.ControlStopAll, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopAll, 0.9), null!).Do);
    }

    [Fact]
    public void HandBuiltPackets_Hardening()
    {
        // NaN confidence counts as 0: never a control order
        Assert.Equal(EarsDecisionKind.Confirm, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopAll, double.NaN), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.Confirm, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.StopAll, double.PositiveInfinity), Ctx()).Do);
        // cancel_one with no target is never a ControlCancelOne
        Assert.Equal(EarsDecisionKind.Unclear, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.CancelOne, 0.95), Ctx(running: Run2)).Do);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.CancelOne, 0.3, ""), Ctx(running: Run2)).Do);
        // undefined enum values are passed through, never acted on
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(new EarsPacket((EarsAddressed)7, (EarsAct)42, null, 1, null!, "model"), Ctx()).Do);
    }

    // ---------------- screen-voice-integration.test.mjs ----------------

    [Fact]
    public void Screen_Policy()
    {
        Assert.Contains(EarsAct.ScreenExplain, EarsWire.AllActs);
        Assert.Contains(EarsAct.OverlayClear, EarsWire.AllActs);
        Assert.Equal(EarsDecisionKind.Drop, EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.ScreenExplain, 0.9), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.ScreenExplain, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.ScreenExplain, 0.9), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.ScreenExplain, 0.6), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.ScreenExplain, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.ScreenExplain, 0.6), Ctx(isExplicit: true)).Do);
        Assert.Equal(EarsDecisionKind.OverlayClear, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.OverlayClear, 0.9), Ctx()).Do);
        Assert.Null(EarsPacketValidator.Validate("""{"addressed":"yes","act":"explode","confidence":0.9}""", Ctx()));
        // boundaries
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.OverlayClear, 0.69), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.OverlayClear, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.OverlayClear, 0.7), Ctx()).Do);
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.ScreenExplain, 0.54), Ctx(speaking: true)).Do);
        Assert.Equal(EarsDecisionKind.ScreenExplain, EarsPolicy.Decide(P(EarsAddressed.Yes, EarsAct.ScreenExplain, 0.55), Ctx(via: EarsVia.Button)).Do);
        // explicit + addressed:no on a screen act: she answers "unclear", never silently reads the screen
        Assert.Equal(EarsDecisionKind.Unclear, EarsPolicy.Decide(P(EarsAddressed.No, EarsAct.ScreenExplain, 0.9), Ctx(isExplicit: true)).Do);
    }

    [Theory]
    [InlineData("explain this page to me")]
    [InlineData("is document mein notes bana do aur ek diagram dikhao")]
    [InlineData("इस पेज को हिंदी में समझाओ")]
    public void Screen_ThreeLanguages(string sentence)
    {
        Assert.Equal(EarsDecisionKind.ScreenExplain, Read(J("yes", "screen_explain", 0.92), Ctx(sentence, EarsVia.Wake)).Decision.Do);
    }

    // ---------------- voice-stop-all-integration.test.mjs (the ears' part) ----------------

    [Fact]
    public void StopAllIntegration_EarsPackets()
    {
        var running = new[] { new RunningTask("msn_t1", "top 5 news"), new RunningTask("msn_t2", "HR website") };
        Assert.Equal(EarsDecisionKind.ControlStopAll,
            Read(J("yes", "stop_all", 0.95, reason: "orders all work to end"), Ctx("You have to stop all the tasks.", EarsVia.FollowUp, running: running)).Decision.Do);
        Assert.Equal(EarsDecisionKind.ControlStopAll, Read(J("yes", "stop_all", 0.95), Ctx("stop all tasks", EarsVia.Wake, isExplicit: true, running: running)).Decision.Do);
        Assert.Equal(EarsDecisionKind.ControlStopAll, Read(J("yes", "stop_all", 0.92), Ctx("cancel everything you are doing", EarsVia.FollowUp, running: running)).Decision.Do);
        Assert.Equal(EarsDecisionKind.Pass, Read(J("yes", "task", 0.95), Ctx("build me a hotel website", EarsVia.FollowUp)).Decision.Do);
        Assert.Equal(EarsDecisionKind.Drop, Read(J("no", "not_for_me", 0.9, reason: "phone call"), Ctx("yes I will send the invoice tomorrow", EarsVia.FollowUp)).Decision.Do);
    }

    // ---------------- EarsContext.Build ----------------

    [Fact]
    public void Build_ClipsAndLimits()
    {
        var running = Enumerable.Range(0, 10).Select(i => new RunningTask("id" + i + new string('z', 60), "  title \n " + i + new string('t', 200))).ToList();
        running.Insert(1, new RunningTask("", "empty id"));
        var recent = Enumerable.Range(0, 9).Select(i => new RecentLine(i % 2 == 0 ? "you" : "assistant", "line " + i + new string('r', 300))).ToList();
        var ctx = EarsContext.Build(new EarsInput
        {
            Text = "  सब   काम \n\t रोक दो  " + new string('a', 600),
            Via = EarsVia.FollowUp, Explicit = true, Speaking = true,
            Running = running,
            Pending = "  Which \n folder?  " + new string('p', 400),
            Recent = recent, Language = "hindi", AsrConfidence = 0.876,
        });
        Assert.Equal(400, ctx.Sentence.Length);
        Assert.StartsWith("सब काम रोक दो aaa", ctx.Sentence);
        Assert.Equal(5, ctx.Running.Count);   // first 6 taken, the empty id dropped
        Assert.All(ctx.Running, r => Assert.Equal(40, r.Id.Length));
        Assert.All(ctx.Running, r => Assert.Equal(80, r.Title.Length));
        Assert.StartsWith("title 0", ctx.Running[0].Title);
        Assert.Equal(200, ctx.Pending!.Length);
        Assert.StartsWith("Which folder? ppp", ctx.Pending);
        Assert.Equal(4, ctx.Recent.Count);
        Assert.Equal(new[] { "line 5", "line 6", "line 7", "line 8" }, ctx.Recent.Select(r => r.Text[..6]).ToArray());
        Assert.All(ctx.Recent, r => Assert.Equal(120, r.Text.Length));
        Assert.Equal(new[] { "assistant", "person", "assistant", "person" }, ctx.Recent.Select(r => r.Who).ToArray());
        Assert.Equal(0.88, ctx.AsrConfidence);
        Assert.Equal("hindi", ctx.Language);
        Assert.Equal(EarsVia.FollowUp, ctx.Via);
        Assert.True(ctx.Explicit && ctx.Speaking);
    }

    [Fact]
    public void Build_NullAndEdgeInputs()
    {
        var empty = EarsContext.Build(null);
        Assert.Equal("", empty.Sentence);
        Assert.Equal(EarsVia.Unknown, empty.Via);
        Assert.Empty(empty.Running);
        Assert.Empty(empty.Recent);
        Assert.Null(empty.Pending);
        Assert.Null(empty.AsrConfidence);

        foreach (var a in new double?[] { null, 0, -0.5, double.NaN, double.PositiveInfinity, double.NegativeInfinity })
            Assert.Null(EarsContext.Build(new EarsInput { AsrConfidence = a }).AsrConfidence);
        Assert.Equal(0.13, EarsContext.Build(new EarsInput { AsrConfidence = 0.125 }).AsrConfidence);   // half rounds up, as Math.round
        Assert.Equal(1.5, EarsContext.Build(new EarsInput { AsrConfidence = 1.5 }).AsrConfidence);   // not clamped, as in the source

        foreach (var pend in new[] { null, "", "   ", "\n\t" }) Assert.Null(EarsContext.Build(new EarsInput { Pending = pend }).Pending);

        var odd = EarsContext.Build(new EarsInput
        {
            Text = null!, Running = null!, Recent = null!, Via = (EarsVia)99,
        });
        Assert.Equal("", odd.Sentence);
        Assert.Empty(odd.Running);
        Assert.Empty(odd.Recent);
        Assert.Equal(EarsVia.Unknown, odd.Via);

        var withNulls = EarsContext.Build(new EarsInput
        {
            Running = [null!, new RunningTask(null!, null!), new RunningTask("msn_1", "ok")],
            Recent = [null!, new RecentLine(null!, null!), new RecentLine("person", "hi"), new RecentLine("user", "x")],
        });
        Assert.Equal(new[] { "msn_1" }, withNulls.Running.Select(r => r.Id).ToArray());
        Assert.Equal(new[] { "assistant", "person", "person" }, withNulls.Recent.Select(r => r.Who).ToArray());
        Assert.Equal("", withNulls.Recent[0].Text);
        // ids are not whitespace-collapsed (as the source) but kept as-is
        Assert.Equal(" a b", EarsContext.Build(new EarsInput { Running = [new RunningTask(" a b", "t")] }).Running[0].Id);
    }

    [Theory]
    [InlineData("ab cd", 3, "ab ")]
    [InlineData("  a\t\n b  ", 10, "a b")]
    [InlineData("abc", 0, "")]
    [InlineData("﻿hi there", 20, "hi there")]
    [InlineData("सब   काम", 4, "सब क")]
    public void Clip_MatchesJs(string s, int n, string expected) => Assert.Equal(expected, EarsText.Clip(s, n));
}
