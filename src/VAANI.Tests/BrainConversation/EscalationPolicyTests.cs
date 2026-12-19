// W3Ab: EscalationPolicy unit tests (PLAN_2026-12-12.md sections 9, 10; gate G10). Pure policy: no I/O, no model, no network.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public class EscalationPolicyTests
{
    private static readonly ProviderSwitches Off = ProviderSwitches.None;
    private static readonly ProviderSwitches LocalOnly = new(true);
    private static readonly ProviderSwitches ExternalOnly = new(false, new[] { "openai" });
    private static readonly ProviderSwitches Both = new(true, new[] { "openai", "claude" });

    private static EscalationInput Work(WorkCategory c, TaskSize s, int outTok = 200, int ctx = 500, double conf = 0.9,
        PrivacyClass p = PrivacyClass.Normal, bool hint = false, string reason = "") =>
        new(hint, reason, c, s, outTok, ctx, conf, p, TurnKind.Work);

    private static ProviderSwitches Sw(string name) => name switch
    {
        "off" => Off, "local" => LocalOnly, "external" => ExternalOnly, "both" => Both, _ => throw new ArgumentException(name)
    };

    // ---------- full decision table: category x size x privacy x switches (work turns, short output, small context, confident) ----------

    public static IEnumerable<object[]> DecisionTable()
    {
        var switchNames = new[] { "off", "local", "external", "both" };
        foreach (var c in Enum.GetValues<WorkCategory>())
        {
            if (c == WorkCategory.None) continue; // work turn without a category is Invalid (tested separately)
            foreach (var s in Enum.GetValues<TaskSize>())
            foreach (var p in Enum.GetValues<PrivacyClass>())
            foreach (var sw in switchNames)
            {
                bool heavy = c is WorkCategory.Code or WorkCategory.Research or WorkCategory.Document or WorkCategory.Reasoning;
                bool warranted = heavy && s == TaskSize.Large;
                EscalationBrain target;
                bool allowExt;
                EscalationReasonCode code;
                if (!heavy) { target = EscalationBrain.Self; allowExt = false; code = EscalationReasonCode.SelfCategory; }
                else if (!warranted) { target = EscalationBrain.Self; allowExt = false; code = EscalationReasonCode.SelfSmallTask; }
                else
                {
                    var warrantCode = c switch
                    {
                        WorkCategory.Code => EscalationReasonCode.LongCode,
                        WorkCategory.Research => EscalationReasonCode.DeepResearch,
                        WorkCategory.Document => EscalationReasonCode.LongDocument,
                        _ => EscalationReasonCode.DeepReasoning,
                    };
                    (target, allowExt, code) = (p, sw) switch
                    {
                        (PrivacyClass.Private, "local" or "both") => (EscalationBrain.BigLocal, false, warrantCode),
                        (PrivacyClass.Private, _) => (EscalationBrain.Self, false, EscalationReasonCode.PrivateNoLocalBigBrain),
                        (_, "local") => (EscalationBrain.BigLocal, false, warrantCode),
                        (_, "both") => (EscalationBrain.BigLocal, true, warrantCode),
                        (_, "external") => (EscalationBrain.BigExternal, true, warrantCode),
                        _ => (EscalationBrain.Self, false, EscalationReasonCode.NoProviderEnabled),
                    };
                }
                yield return new object[] { c, s, p, sw, target, allowExt, code };
            }
        }
    }

    [Theory]
    [MemberData(nameof(DecisionTable))]
    public void Decision_table_category_size_privacy_switches(WorkCategory c, TaskSize s, PrivacyClass p, string sw,
        EscalationBrain target, bool allowExt, EscalationReasonCode code)
    {
        foreach (var hint in new[] { false, true })
        {
            var d = EscalationPolicy.Decide(Work(c, s, p: p, hint: hint), Sw(sw));
            Assert.Equal(target, d.Target);
            Assert.Equal(allowExt, d.AllowExternal);
            Assert.Equal(code, d.Code);
            Assert.False(string.IsNullOrWhiteSpace(d.Reason));
        }
    }

    [Fact]
    public void Decision_table_has_every_combination()
    {
        // 8 categories (None excluded) x 3 sizes x 2 privacy x 4 switch settings
        Assert.Equal(8 * 3 * 2 * 4, DecisionTable().Count());
    }

    // ---------- non-work turns never escalate ----------

    [Theory]
    [InlineData(TurnKind.Reply)]
    [InlineData(TurnKind.Act)]
    [InlineData(TurnKind.Remember)]
    public void Reply_act_remember_turns_stay_self_even_when_large_and_hinted(TurnKind k)
    {
        foreach (var c in Enum.GetValues<WorkCategory>())
        {
            var d = EscalationPolicy.Decide(new EscalationInput(true, "big", c, TaskSize.Large, 9000, 50000, 0.1, PrivacyClass.Normal, k), Both);
            Assert.Equal(EscalationBrain.Self, d.Target);
            Assert.Equal(EscalationReasonCode.SelfNotWorkTurn, d.Code);
            Assert.False(d.AllowExternal);
            Assert.True(d.PlannerHintOverridden);
        }
    }

    [Theory]
    [InlineData(WorkCategory.Chat)]
    [InlineData(WorkCategory.Control)]
    [InlineData(WorkCategory.Memory)]
    [InlineData(WorkCategory.ScreenExplain)]
    public void Light_categories_stay_self_even_with_long_output_large_context_and_low_confidence(WorkCategory c)
    {
        var d = EscalationPolicy.Decide(Work(c, TaskSize.Large, outTok: 20000, ctx: 100000, conf: 0.05, hint: true), Both);
        Assert.Equal(EscalationBrain.Self, d.Target);
        Assert.Equal(EscalationReasonCode.SelfCategory, d.Code);
        Assert.False(d.Warranted);
    }

    // ---------- privacy: Private never yields BigExternal, across ALL enum combinations ----------

    [Fact]
    public void Private_never_goes_external_exhaustive()
    {
        int checkedCount = 0;
        var switches = new[] { Off, LocalOnly, ExternalOnly, Both };
        var outs = new[] { -1, 0, 1499, 1500, 20000 };
        var ctxs = new[] { -5, 0, 5999, 6000, 200000 };
        var confs = new[] { double.NaN, double.PositiveInfinity, -0.1, 0.0, 0.59, 0.6, 1.0, 1.5 };
        var thresholds = new[] { EscalationThresholds.Default, new EscalationThresholds(100, 100, 0.99), new EscalationThresholds(0, -1, double.NaN) };
        foreach (var k in Enum.GetValues<TurnKind>())
        foreach (var c in Enum.GetValues<WorkCategory>())
        foreach (var s in Enum.GetValues<TaskSize>())
        foreach (var hint in new[] { false, true })
        foreach (var sw in switches)
        foreach (var o in outs)
        foreach (var x in ctxs)
        foreach (var cf in confs)
        foreach (var t in thresholds)
        {
            var d = EscalationPolicy.Decide(new EscalationInput(hint, "send it to GPT", c, s, o, x, cf, PrivacyClass.Private, k), sw, t);
            Assert.NotEqual(EscalationBrain.BigExternal, d.Target);
            Assert.False(d.AllowExternal);
            checkedCount++;
        }
        Assert.Equal(4 * 9 * 3 * 2 * 4 * 5 * 5 * 8 * 3, checkedCount);
    }

    [Fact]
    public void Private_large_task_without_local_big_brain_stays_self_with_plain_reason()
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Large, p: PrivacyClass.Private, hint: true), ExternalOnly);
        Assert.Equal(EscalationBrain.Self, d.Target);
        Assert.Equal(EscalationReasonCode.PrivateNoLocalBigBrain, d.Code);
        Assert.Contains("private, no local big brain", d.Reason);
        Assert.True(d.Warranted);
        Assert.False(d.PlannerHintOverridden);
    }

    [Fact]
    public void Private_large_task_with_local_big_brain_goes_local_and_disallows_external()
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Research, TaskSize.Large, p: PrivacyClass.Private), Both);
        Assert.Equal(EscalationBrain.BigLocal, d.Target);
        Assert.False(d.AllowExternal);
        Assert.Equal(EscalationReasonCode.DeepResearch, d.Code);
    }

    // ---------- switches off / provider preference ----------

    [Theory]
    [InlineData(WorkCategory.Code)]
    [InlineData(WorkCategory.Research)]
    [InlineData(WorkCategory.Document)]
    [InlineData(WorkCategory.Reasoning)]
    public void Switches_off_large_task_stays_self_with_no_provider_enabled(WorkCategory c)
    {
        var d = EscalationPolicy.Decide(Work(c, TaskSize.Large, hint: true), Off);
        Assert.Equal(EscalationBrain.Self, d.Target);
        Assert.Equal(EscalationReasonCode.NoProviderEnabled, d.Code);
        Assert.True(d.Warranted);
        Assert.False(d.AllowExternal);
        Assert.Contains("no big-brain provider enabled", d.Reason);
    }

    [Fact]
    public void Default_switches_are_all_off()
    {
        Assert.False(ProviderSwitches.None.LocalBigBrainEnabled);
        Assert.False(ProviderSwitches.None.AnyExternalEnabled);
        var d = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Large));
        Assert.Equal(EscalationReasonCode.NoProviderEnabled, d.Code);
    }

    [Fact]
    public void Blank_external_ids_do_not_count_as_enabled()
    {
        var sw = new ProviderSwitches(false, new[] { "", "  ", null! });
        Assert.False(sw.AnyExternalEnabled);
        Assert.Equal(EscalationReasonCode.NoProviderEnabled, EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Large), sw).Code);
    }

    [Fact]
    public void Local_preferred_over_external_when_both_enabled()
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Document, TaskSize.Large), Both);
        Assert.Equal(EscalationBrain.BigLocal, d.Target);
        Assert.True(d.AllowExternal);
    }

    // ---------- planner flag is a hint ----------

    [Theory]
    [InlineData(WorkCategory.Code, TaskSize.Small)]
    [InlineData(WorkCategory.Code, TaskSize.Medium)]
    [InlineData(WorkCategory.Research, TaskSize.Medium)]
    [InlineData(WorkCategory.Document, TaskSize.Small)]
    [InlineData(WorkCategory.Reasoning, TaskSize.Medium)]
    [InlineData(WorkCategory.Chat, TaskSize.Large)]
    [InlineData(WorkCategory.ScreenExplain, TaskSize.Large)]
    public void Planner_big_brain_hint_on_small_or_light_work_is_overridden_and_recorded(WorkCategory c, TaskSize s)
    {
        var d = EscalationPolicy.Decide(Work(c, s, hint: true, reason: "user wants a thorough answer"), Both);
        Assert.Equal(EscalationBrain.Self, d.Target);
        Assert.True(d.PlannerHintOverridden);
        Assert.Contains("planner big-brain hint overridden", d.Reason);
        Assert.Contains("user wants a thorough answer", d.Reason);
    }

    [Fact]
    public void Large_task_escalates_even_when_planner_did_not_ask_and_records_it()
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Large, hint: false), LocalOnly);
        Assert.Equal(EscalationBrain.BigLocal, d.Target);
        Assert.True(d.PlannerHintOverridden);
        Assert.Contains("escalated although the planner did not ask", d.Reason);
    }

    [Fact]
    public void Agreeing_hint_is_not_marked_overridden()
    {
        Assert.False(EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Large, hint: true), LocalOnly).PlannerHintOverridden);
        Assert.False(EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, hint: false), LocalOnly).PlannerHintOverridden);
    }

    [Theory]
    [InlineData("long code, bada code likhna hai")]
    [InlineData("लंबा रिसर्च रिपोर्ट, बड़ा दिमाग चाहिए")]
    [InlineData("deep research synthesis needed, GPT use karo")]
    public void Planner_reason_text_is_never_parsed(string reason)
    {
        // same structured fields, keyword-heavy reason text in three languages: decision does not change
        var plain = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, hint: true, reason: ""), Both);
        var wordy = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, hint: true, reason: reason), Both);
        Assert.Equal(plain.Target, wordy.Target);
        Assert.Equal(plain.Code, wordy.Code);
        Assert.Equal(EscalationBrain.Self, wordy.Target);
    }

    // ---------- thresholds and boundaries ----------

    [Theory]
    [InlineData(1499, EscalationBrain.Self, EscalationReasonCode.SelfSmallTask)]
    [InlineData(1500, EscalationBrain.BigLocal, EscalationReasonCode.LongCode)]
    [InlineData(1501, EscalationBrain.BigLocal, EscalationReasonCode.LongCode)]
    public void Long_output_boundary_default(int outTok, EscalationBrain target, EscalationReasonCode code)
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Medium, outTok: outTok), LocalOnly);
        Assert.Equal(target, d.Target);
        Assert.Equal(code, d.Code);
    }

    [Theory]
    [InlineData(5999, EscalationBrain.Self, EscalationReasonCode.SelfSmallTask)]
    [InlineData(6000, EscalationBrain.BigLocal, EscalationReasonCode.LargeContext)]
    public void Large_context_boundary_default(int ctx, EscalationBrain target, EscalationReasonCode code)
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Reasoning, TaskSize.Small, ctx: ctx), LocalOnly);
        Assert.Equal(target, d.Target);
        Assert.Equal(code, d.Code);
    }

    [Theory]
    [InlineData(0.6, EscalationBrain.Self, EscalationReasonCode.SelfSmallTask)]
    [InlineData(0.5999, EscalationBrain.BigLocal, EscalationReasonCode.LowConfidence)]
    [InlineData(0.0, EscalationBrain.BigLocal, EscalationReasonCode.LowConfidence)]
    public void Low_confidence_boundary_default(double conf, EscalationBrain target, EscalationReasonCode code)
    {
        var d = EscalationPolicy.Decide(Work(WorkCategory.Research, TaskSize.Small, conf: conf), LocalOnly);
        Assert.Equal(target, d.Target);
        Assert.Equal(code, d.Code);
    }

    [Fact]
    public void Custom_thresholds_are_honoured()
    {
        var t = new EscalationThresholds(LongOutputTokens: 400, LargeContextTokens: 2000, LowConfidenceFloor: 0.8);
        Assert.Equal(EscalationReasonCode.LongDocument, EscalationPolicy.Decide(Work(WorkCategory.Document, TaskSize.Small, outTok: 400), LocalOnly, t).Code);
        Assert.Equal(EscalationReasonCode.SelfSmallTask, EscalationPolicy.Decide(Work(WorkCategory.Document, TaskSize.Small, outTok: 399), LocalOnly, t).Code);
        Assert.Equal(EscalationReasonCode.LargeContext, EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, ctx: 2000), LocalOnly, t).Code);
        Assert.Equal(EscalationReasonCode.LowConfidence, EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, conf: 0.79), LocalOnly, t).Code);
        Assert.Equal(EscalationReasonCode.SelfSmallTask, EscalationPolicy.Decide(Work(WorkCategory.Code, TaskSize.Small, conf: 0.8), LocalOnly, t).Code);
    }

    [Fact]
    public void Default_thresholds_are_the_documented_agent_defaults()
    {
        Assert.Equal(1500, EscalationThresholds.Default.LongOutputTokens);
        Assert.Equal(6000, EscalationThresholds.Default.LargeContextTokens);
        Assert.Equal(0.6, EscalationThresholds.Default.LowConfidenceFloor);
    }

    // ---------- low confidence ----------

    [Theory]
    [InlineData(WorkCategory.Code)]
    [InlineData(WorkCategory.Research)]
    [InlineData(WorkCategory.Document)]
    [InlineData(WorkCategory.Reasoning)]
    public void Low_confidence_on_heavy_work_escalates_external_when_only_external_enabled(WorkCategory c)
    {
        var d = EscalationPolicy.Decide(Work(c, TaskSize.Small, conf: 0.3), ExternalOnly);
        Assert.Equal(EscalationBrain.BigExternal, d.Target);
        Assert.True(d.AllowExternal);
        Assert.Equal(EscalationReasonCode.LowConfidence, d.Code);
        Assert.Contains("low self-brain confidence", d.Reason);
    }

    // ---------- invalid inputs: safe Self, Invalid code, never throws ----------

    public static IEnumerable<object[]> InvalidInputs() => new[]
    {
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, -1, 0, 0.9, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, -1, 0.9, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, double.NaN, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, double.NegativeInfinity, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, 1.01, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, -0.01, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", (WorkCategory)99, TaskSize.Large, 100, 0, 0.9, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, (TaskSize)99, 100, 0, 0.9, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, 0.9, (PrivacyClass)99, TurnKind.Work) },
        new object[] { new EscalationInput(true, "", WorkCategory.Code, TaskSize.Large, 100, 0, 0.9, PrivacyClass.Normal, (TurnKind)99) },
        new object[] { new EscalationInput(true, "", WorkCategory.None, TaskSize.Large, 100, 0, 0.9, PrivacyClass.Normal, TurnKind.Work) },
        new object[] { new EscalationInput(true, null!, WorkCategory.Code, TaskSize.Large, int.MinValue, int.MinValue, double.NaN, PrivacyClass.Normal, TurnKind.Work) },
    };

    [Theory]
    [MemberData(nameof(InvalidInputs))]
    public void Invalid_inputs_give_safe_self_with_invalid_code(EscalationInput input)
    {
        var d = EscalationPolicy.Decide(input, Both);
        Assert.Equal(EscalationBrain.Self, d.Target);
        Assert.False(d.AllowExternal);
        Assert.Equal(EscalationReasonCode.Invalid, d.Code);
        Assert.StartsWith("invalid input", d.Reason);
    }

    [Fact]
    public void Null_input_and_invalid_thresholds_are_invalid_not_exceptions()
    {
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide((EscalationInput?)null, Both).Code);
        var good = Work(WorkCategory.Code, TaskSize.Large);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(good, Both, new EscalationThresholds(0, 6000, 0.6)).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(good, Both, new EscalationThresholds(1500, -1, 0.6)).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(good, Both, new EscalationThresholds(1500, 6000, double.NaN)).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(good, Both, new EscalationThresholds(1500, 6000, 1.5)).Code);
        // null switches / thresholds fall back to defaults (switches off)
        Assert.Equal(EscalationReasonCode.NoProviderEnabled, EscalationPolicy.Decide(good, null, null).Code);
    }

    [Fact]
    public void Deterministic_same_input_same_decision()
    {
        var i = Work(WorkCategory.Research, TaskSize.Large, p: PrivacyClass.Normal, hint: true, reason: "x");
        var a = EscalationPolicy.Decide(i, Both);
        var b = EscalationPolicy.Decide(i, Both);
        Assert.Equal(a, b);
    }

    // ---------- packet overload (three languages: language never changes the decision) ----------

    private static ConversationPlanPacket Packet(TurnKind kind, LanguageCode lang, WorkBrief? work, double conf = 0.9,
        bool needsBig = false, PrivacyClass privacy = PrivacyClass.Normal) =>
        new(kind, lang, null, null, work, null, conf, needsBig, needsBig ? "planner thinks big" : "", privacy, false, "llm");

    [Theory]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public void Packet_overload_same_decision_in_all_three_languages(LanguageCode lang)
    {
        var large = EscalationPolicy.Decide(Packet(TurnKind.Work, lang, new WorkBrief("build an app", WorkCategory.Code, TaskSize.Large, 4000)), 800, LocalOnly);
        Assert.Equal(EscalationBrain.BigLocal, large.Target);
        Assert.Equal(EscalationReasonCode.LongCode, large.Code);

        var small = EscalationPolicy.Decide(Packet(TurnKind.Work, lang, new WorkBrief("fix a typo", WorkCategory.Code, TaskSize.Small, 60), needsBig: true), 800, LocalOnly);
        Assert.Equal(EscalationBrain.Self, small.Target);
        Assert.True(small.PlannerHintOverridden);

        var priv = EscalationPolicy.Decide(Packet(TurnKind.Work, lang, new WorkBrief("summarise my files", WorkCategory.Document, TaskSize.Large, 3000), privacy: PrivacyClass.Private), 800, ExternalOnly);
        Assert.Equal(EscalationReasonCode.PrivateNoLocalBigBrain, priv.Code);

        var reply = EscalationPolicy.Decide(Packet(TurnKind.Reply, lang, null, needsBig: true), 100, Both);
        Assert.Equal(EscalationReasonCode.SelfNotWorkTurn, reply.Code);
    }

    [Fact]
    public void Packet_overload_invalid_cases()
    {
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide((ConversationPlanPacket?)null, 0, Both).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(Packet(TurnKind.Work, LanguageCode.English, null), 0, Both).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(Packet(TurnKind.Work, LanguageCode.English,
            new WorkBrief("g", WorkCategory.Code, TaskSize.Large, 100)), -1, Both).Code);
        Assert.Equal(EscalationReasonCode.Invalid, EscalationPolicy.Decide(Packet(TurnKind.Work, LanguageCode.English,
            new WorkBrief("g", WorkCategory.Code, TaskSize.Large, 100), conf: double.NaN), 0, Both).Code);
    }
}
