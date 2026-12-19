// W3Ab: G10-style UNIT fixture for EscalationPolicy. THIS IS NOT the sealed 100-task G10 measurement (PLAN_2026-12-12.md section 10):
// it is 20 small + 20 large hand-labelled tasks given as the structured fields a planner would emit, to prove the policy itself makes
// zero wasteful escalations and zero missed escalations on clear cases. The real G10 runs the self-brain planner on sealed requests
// in three languages and is measured separately; nothing here is a G10 result.
using VAANI.Brain.Conversation;
using Xunit;

namespace VAANI.Tests.BrainConversation;

public class EscalationG10FixtureTests
{
    // (label, input). Labels describe the request; only the structured fields reach the policy.
    private static EscalationInput W(WorkCategory c, TaskSize s, int outTok, int ctx, double conf, bool hint = false,
        PrivacyClass p = PrivacyClass.Normal) => new(hint, hint ? "planner hint" : "", c, s, outTok, ctx, conf, p, TurnKind.Work);

    private static EscalationInput T(TurnKind k, WorkCategory c, bool hint = false) =>
        new(hint, "", c, TaskSize.Small, 80, 300, 0.9, PrivacyClass.Normal, k);

    public static readonly (string Label, EscalationInput Input)[] SmallTasks =
    {
        ("hi Vaani, kaise ho", T(TurnKind.Reply, WorkCategory.None)),
        ("aaj ka mausam kaisa hai", T(TurnKind.Reply, WorkCategory.None)),
        ("open Notepad", T(TurnKind.Act, WorkCategory.Control)),
        ("volume kam karo", T(TurnKind.Act, WorkCategory.Control, hint: true)),
        ("याद रखो मेरी मीटिंग 5 बजे है", T(TurnKind.Remember, WorkCategory.Memory)),
        ("remember I prefer dark mode", T(TurnKind.Remember, WorkCategory.Memory, hint: true)),
        ("screen par ye error kya hai, samjhao", W(WorkCategory.ScreenExplain, TaskSize.Small, 250, 1500, 0.8)),
        ("explain this dialog on my screen in detail", W(WorkCategory.ScreenExplain, TaskSize.Medium, 600, 3000, 0.7, hint: true)),
        ("chat about my weekend plans", W(WorkCategory.Chat, TaskSize.Small, 150, 800, 0.9)),
        ("fix the typo in this function name", W(WorkCategory.Code, TaskSize.Small, 60, 900, 0.9)),
        ("write a regex for Indian PIN codes", W(WorkCategory.Code, TaskSize.Small, 120, 200, 0.85, hint: true)),
        ("इस फ़ंक्शन में null check जोड़ो", W(WorkCategory.Code, TaskSize.Medium, 300, 2500, 0.8)),
        ("search who won yesterday's match", W(WorkCategory.Research, TaskSize.Small, 150, 1200, 0.85)),
        ("teen sources padh kar chhota summary do", W(WorkCategory.Research, TaskSize.Medium, 500, 4000, 0.75)),
        ("draft a 3-line leave email", W(WorkCategory.Document, TaskSize.Small, 120, 300, 0.9)),
        ("is note ko bullet points mein karo", W(WorkCategory.Document, TaskSize.Medium, 400, 1500, 0.8, hint: true)),
        ("15 % of 2400 kitna hai", W(WorkCategory.Reasoning, TaskSize.Small, 40, 100, 0.95)),
        ("कौन सा प्लान सस्ता है, A या B", W(WorkCategory.Reasoning, TaskSize.Medium, 300, 1200, 0.7)),
        ("set a reminder for 6 pm", W(WorkCategory.Memory, TaskSize.Small, 40, 200, 0.9)),
        ("pause the music", W(WorkCategory.Control, TaskSize.Small, 20, 100, 0.95)),
    };

    public static readonly (string Label, EscalationInput Input)[] LargeTasks =
    {
        ("build a full billing web app with login", W(WorkCategory.Code, TaskSize.Large, 6000, 2000, 0.8, hint: true)),
        ("poora inventory module likho, tests ke saath", W(WorkCategory.Code, TaskSize.Large, 4000, 1500, 0.7)),
        ("refactor this 3,000-line service", W(WorkCategory.Code, TaskSize.Medium, 1200, 24000, 0.8, hint: true)),
        ("इस पूरे प्रोजेक्ट में बग ढूंढो", W(WorkCategory.Code, TaskSize.Medium, 800, 40000, 0.7)),
        ("write a CLI tool with 8 commands", W(WorkCategory.Code, TaskSize.Medium, 2500, 1000, 0.8)),
        ("generate a migration script I am unsure about", W(WorkCategory.Code, TaskSize.Medium, 900, 2000, 0.4)),
        ("market research report on EV two-wheelers in India", W(WorkCategory.Research, TaskSize.Large, 5000, 3000, 0.8, hint: true)),
        ("20 papers padh kar literature review likho", W(WorkCategory.Research, TaskSize.Large, 6000, 30000, 0.7)),
        ("compare 10 CRMs in depth with a table", W(WorkCategory.Research, TaskSize.Medium, 3000, 5000, 0.8)),
        ("इस विषय पर गहरा रिसर्च, मुझे पक्का नहीं", W(WorkCategory.Research, TaskSize.Medium, 1000, 3000, 0.45)),
        ("write a 20-page project proposal", W(WorkCategory.Document, TaskSize.Large, 12000, 2000, 0.8, hint: true)),
        ("user manual for the whole app", W(WorkCategory.Document, TaskSize.Large, 8000, 10000, 0.8)),
        ("summarise this 80-page contract", W(WorkCategory.Document, TaskSize.Medium, 1200, 60000, 0.8)),
        ("lamba blog post 3000 words", W(WorkCategory.Document, TaskSize.Medium, 4500, 500, 0.85)),
        ("legal notice draft, I am not confident of format", W(WorkCategory.Document, TaskSize.Small, 700, 800, 0.5)),
        ("plan the full architecture for a multi-tenant SaaS", W(WorkCategory.Reasoning, TaskSize.Large, 3000, 2000, 0.8, hint: true)),
        ("इन 5 लंबे ईमेल थ्रेड्स से फैसला निकालो", W(WorkCategory.Reasoning, TaskSize.Medium, 900, 18000, 0.75)),
        ("prove why this algorithm is O(n log n)", W(WorkCategory.Reasoning, TaskSize.Large, 2000, 1500, 0.7)),
        ("tax planning across 3 years of statements", W(WorkCategory.Reasoning, TaskSize.Medium, 1200, 9000, 0.6)),
        ("tricky scheduling puzzle, self brain unsure", W(WorkCategory.Reasoning, TaskSize.Small, 400, 600, 0.3)),
    };

    private static readonly ProviderSwitches Enabled = new(true, new[] { "openai" });

    [Fact]
    public void Fixture_has_20_small_and_20_large()
    {
        Assert.Equal(20, SmallTasks.Length);
        Assert.Equal(20, LargeTasks.Length);
    }

    [Fact]
    public void Unit_fixture_zero_wasteful_and_zero_missed_escalations()
    {
        var wasteful = SmallTasks.Where(t => EscalationPolicy.Decide(t.Input, Enabled).Target != EscalationBrain.Self).Select(t => t.Label).ToList();
        var missed = LargeTasks.Where(t => EscalationPolicy.Decide(t.Input, Enabled).Target == EscalationBrain.Self).Select(t => t.Label).ToList();
        Assert.True(wasteful.Count == 0, "wasteful escalations: " + string.Join(" | ", wasteful));
        Assert.True(missed.Count == 0, "missed escalations: " + string.Join(" | ", missed));
    }

    [Fact]
    public void Unit_fixture_large_tasks_marked_warranted_even_with_switches_off()
    {
        foreach (var (label, input) in LargeTasks)
        {
            var d = EscalationPolicy.Decide(input, ProviderSwitches.None);
            Assert.True(d.Warranted, label);
            Assert.Equal(EscalationBrain.Self, d.Target);
            Assert.Equal(EscalationReasonCode.NoProviderEnabled, d.Code);
        }
        foreach (var (label, input) in SmallTasks)
            Assert.False(EscalationPolicy.Decide(input, ProviderSwitches.None).Warranted, label);
    }

    [Fact]
    public void Unit_fixture_private_large_tasks_never_external()
    {
        foreach (var (label, input) in LargeTasks)
        {
            var d = EscalationPolicy.Decide(input with { Privacy = PrivacyClass.Private }, new ProviderSwitches(false, new[] { "openai" }));
            Assert.Equal(EscalationBrain.Self, d.Target);
            Assert.Equal(EscalationReasonCode.PrivateNoLocalBigBrain, d.Code);
            Assert.False(d.AllowExternal);
        }
    }
}
