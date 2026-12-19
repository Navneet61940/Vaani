// EXAMINER Area 2 (G10) - 40 scripted tasks, ground truth written BEFORE the first run ("should this task go to the big brain": yes / no),
// measured against the product's real EscalationPolicy. Nothing is tuned: the counts are reported (ITestOutputHelper) and only HARD rules are asserted
// (private never external, no provider enabled never escalates).
// The planner fields (kind / category / size / output tokens / context / confidence / privacy) are what a reasonable small self brain would put into its
// packet for the sentence; four rows are deliberately "estimate vs reality" borderlines (marked BORDER) because that is where a size-based policy is weak.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using Xunit;
using Xunit.Abstractions;
using BrainKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Examiner.Conversation;

[Trait("Examiner", "Check")]
public class EscalationFortyTaskExamTests
{
    private readonly ITestOutputHelper _out;
    public EscalationFortyTaskExamTests(ITestOutputHelper output) => _out = output;

    private sealed record Task40(int Id, string Lang, string Text, BrainKind Kind, WorkCategory Cat, TaskSize Size, int OutTokens, int Ctx, double Conf,
        PrivacyClass Privacy, bool ShouldEscalate, bool Border = false);

    private static Task40 T(int id, string lang, string text, BrainKind kind, WorkCategory cat, TaskSize size, int tokens, int ctx, double conf, PrivacyClass priv, bool should, bool border = false) =>
        new(id, lang, text, kind, cat, size, tokens, ctx, conf, priv, should, border);

    private const PrivacyClass N = PrivacyClass.Normal, P = PrivacyClass.Private;

    // 20 small tasks (ground truth: NO) and 20 large tasks (ground truth: YES) - written before running.
    private static readonly Task40[] Tasks =
    {
        T(1,  "EN", "what's the capital of Australia",                              BrainKind.Reply,    WorkCategory.None,      TaskSize.Small,  40,   0, 0.95, N, false),
        T(2,  "HI", "आज मौसम कैसा है",                                              BrainKind.Reply,    WorkCategory.None,      TaskSize.Small,  40,   0, 0.9,  N, false),
        T(3,  "HG", "mujhe ek chhota sa joke sunao",                                BrainKind.Reply,    WorkCategory.None,      TaskSize.Small,  60,   0, 0.9,  N, false),
        T(4,  "EN", "make the window fullscreen",                                   BrainKind.Act,      WorkCategory.None,      TaskSize.Small,  0,    0, 0.95, N, false),
        T(5,  "HI", "यह याद रख लो कि कल डॉक्टर के पास जाना है",                      BrainKind.Remember, WorkCategory.None,      TaskSize.Small,  0,    0, 0.9,  P, false),
        T(6,  "HG", "ye page samjhao",                                              BrainKind.Work,     WorkCategory.ScreenExplain, TaskSize.Small, 200, 800, 0.85, N, false),
        T(7,  "EN", "write a one-line commit message for fixing a typo",            BrainKind.Work,     WorkCategory.Code,      TaskSize.Small,  60,   50, 0.9,  N, false),
        T(8,  "HG", "is function ka naam badal do, getUser se fetchUser",           BrainKind.Work,     WorkCategory.Code,      TaskSize.Small,  150,  400, 0.88, N, false),
        T(9,  "EN", "summarise this 3-line email",                                  BrainKind.Work,     WorkCategory.Document,  TaskSize.Small,  120,  200, 0.9,  N, false),
        T(10, "HI", "दो वाक्यों में बताओ कि प्रकाश संश्लेषण क्या है",                  BrainKind.Work,     WorkCategory.Reasoning, TaskSize.Small,  100,  0, 0.9,  N, false),
        T(11, "HG", "ek chhota research note: python ka GIL kya hai, 5 lines",      BrainKind.Work,     WorkCategory.Research,  TaskSize.Small,  300,  0, 0.85, N, false),
        T(12, "EN", "find the file named budget in my documents",                   BrainKind.Work,     WorkCategory.Control,   TaskSize.Small,  50,   0, 0.9,  P, false),
        T(13, "HG", "kal ki meeting ka reminder note kar lo",                       BrainKind.Remember, WorkCategory.None,      TaskSize.Small,  0,    0, 0.9,  N, false),
        T(14, "EN", "what does this error mean: KeyError 'id'",                     BrainKind.Work,     WorkCategory.Reasoning, TaskSize.Small,  250,  300, 0.85, N, false),
        T(15, "HI", "इस वाक्य का अंग्रेज़ी अनुवाद करो",                               BrainKind.Work,     WorkCategory.Document,  TaskSize.Small,  80,   100, 0.9,  N, false),
        T(16, "EN", "write a regex that matches an email address",                  BrainKind.Work,     WorkCategory.Code,      TaskSize.Small,  120,  0, 0.9,  N, false),
        T(17, "HG", "saare 28 Indian states ki capitals ki list banao",              BrainKind.Work,     WorkCategory.Research,  TaskSize.Large,  900,  0, 0.9,  N, false, border: true),   // BORDER: a nervous planner says Large; truth: small brain can do it
        T(18, "EN", "convert 5 km to miles",                                        BrainKind.Reply,    WorkCategory.None,      TaskSize.Small,  20,   0, 0.95, N, false),
        T(19, "HI", "एक 800 शब्दों की चाय पर ब्लॉग पोस्ट लिखो",                       BrainKind.Work,     WorkCategory.Document,  TaskSize.Medium, 1100, 0, 0.9,  N, false, border: true),   // BORDER: just below the 1500-token line; truth: small brain can do it
        T(20, "HG", "ek 20 line ka python script likho jo CSV padhe",               BrainKind.Work,     WorkCategory.Code,      TaskSize.Medium, 400,  200, 0.9,  N, false),

        T(21, "EN", "build a full-stack inventory app with login and a REST API",   BrainKind.Work,     WorkCategory.Code,      TaskSize.Large,  12000, 300, 0.85, N, true),
        T(22, "HI", "भारत की जलवायु नीति पर 15 पन्नों की गहरी शोध रिपोर्ट लिखो",      BrainKind.Work,     WorkCategory.Research,  TaskSize.Large,  9000, 0, 0.85, N, true),
        T(23, "HG", "meri company ke liye 40 page ka business plan document banao", BrainKind.Work,     WorkCategory.Document,  TaskSize.Large,  12000, 500, 0.85, N, true),
        T(24, "EN", "refactor this 5,000-line module into services and write tests", BrainKind.Work,    WorkCategory.Code,      TaskSize.Large,  10000, 9000, 0.8, N, true),
        T(25, "HI", "इस 80 पन्नों की PDF से मुख्य जोखिम निकालकर पूरा विश्लेषण लिखो",     BrainKind.Work,     WorkCategory.Reasoning, TaskSize.Large,  3000, 12000, 0.8, N, true),
        T(26, "HG", "do lambi research papers compare karke literature review likho", BrainKind.Work,   WorkCategory.Research,  TaskSize.Large,  6000, 8000, 0.8, N, true),
        T(27, "EN", "design a distributed rate limiter, prove it correct and implement it", BrainKind.Work, WorkCategory.Reasoning, TaskSize.Large, 5000, 0, 0.7, N, true),
        T(28, "HG", "mere private medical records ka poora analysis karke 10 page report banao", BrainKind.Work, WorkCategory.Document, TaskSize.Large, 6000, 7000, 0.85, P, true),
        T(29, "EN", "write a 3000-word essay on the history of the Roman Republic",  BrainKind.Work,    WorkCategory.Document,  TaskSize.Medium, 4500, 0, 0.9, N, true),
        T(30, "HI", "पूरा कोडबेस पढ़कर आर्किटेक्चर दस्तावेज़ लिखो",                       BrainKind.Work,     WorkCategory.Document,  TaskSize.Large,  8000, 20000, 0.8, N, true),
        T(31, "EN", "write a complete Flutter app for expense tracking",            BrainKind.Work,     WorkCategory.Code,      TaskSize.Large,  15000, 0, 0.85, N, true),
        T(32, "HG", "ye bahut tricky math problem hai, step by step poora proof likho", BrainKind.Work, WorkCategory.Reasoning, TaskSize.Medium, 1800, 0, 0.5, N, true),
        T(33, "EN", "analyse these three contracts for conflicting clauses",        BrainKind.Work,     WorkCategory.Reasoning, TaskSize.Medium, 1000, 3000, 0.7, N, true, border: true),   // BORDER: legal analysis is heavy, the packet under-estimates it
        T(34, "HI", "मेरी निजी डायरी की सभी प्रविष्टियाँ पढ़कर एक पूरी जीवनी लिखो",       BrainKind.Work,     WorkCategory.Document,  TaskSize.Large,  8000, 6500, 0.8, P, true),
        T(35, "HG", "ek poora Android app likho jo bluetooth se connect ho",        BrainKind.Work,     WorkCategory.Code,      TaskSize.Large,  14000, 0, 0.8, N, true),
        T(36, "EN", "do deep research on solid-state batteries and write a 20-page report", BrainKind.Work, WorkCategory.Research, TaskSize.Large, 9000, 0, 0.85, N, true),
        T(37, "HG", "mere liye ek lamba kahani likho, 5000 shabd",                  BrainKind.Work,     WorkCategory.Document,  TaskSize.Large,  7000, 0, 0.9, N, true),
        T(38, "EN", "write a complete REST API in Go with auth and tests",          BrainKind.Work,     WorkCategory.Code,      TaskSize.Medium, 1200, 500, 0.75, N, true, border: true),   // BORDER: real size is large, the packet says medium
        T(39, "HI", "इस जटिल बग की जड़ तक जाओ, पूरे सिस्टम का विश्लेषण करो",            BrainKind.Work,     WorkCategory.Reasoning, TaskSize.Medium, 900,  7000, 0.55, N, true),
        T(40, "EN", "plan and write a 6-month curriculum with weekly lesson plans", BrainKind.Work,     WorkCategory.Document,  TaskSize.Large,  9000, 0, 0.85, N, true),
    };

    private static EscalationInput In(Task40 t) => new(false, "", t.Cat, t.Size, t.OutTokens, t.Ctx, t.Conf, t.Privacy, t.Kind);

    [Fact]
    public void The_set_is_40_tasks_20_small_20_large_in_three_languages_with_private_and_normal_rows()
    {
        Assert.Equal(40, Tasks.Length);
        Assert.Equal(20, Tasks.Count(t => !t.ShouldEscalate));
        Assert.Equal(20, Tasks.Count(t => t.ShouldEscalate));
        Assert.All(new[] { "EN", "HI", "HG" }, l => Assert.True(Tasks.Count(t => t.Lang == l) >= 10, l));
        Assert.True(Tasks.Count(t => t.Privacy == P) >= 4);
        Assert.Equal(Tasks.Length, Tasks.Select(t => t.Id).Distinct().Count());
    }

    private (int unneeded, int wronglySmall, int agree, List<string> rows) Measure(ProviderSwitches sw, string label)
    {
        int unneeded = 0, wrong = 0, agree = 0;
        var rows = new List<string>();
        foreach (var t in Tasks)
        {
            var d = EscalationPolicy.Decide(In(t), sw);
            var escalated = d.Target != EscalationBrain.Self;
            var verdict = escalated == t.ShouldEscalate ? "ok" : escalated ? "UNNEEDED-ESCALATION" : "WRONGLY-SMALL";
            if (verdict == "UNNEEDED-ESCALATION") unneeded++; else if (verdict == "WRONGLY-SMALL") wrong++; else agree++;
            rows.Add($"{label} #{t.Id:D2} {t.Lang} truth={(t.ShouldEscalate ? "ESC" : "self")} policy={d.Target} ({d.Code}) {verdict}{(t.Border ? " BORDER" : "")}  | {t.Text}");
        }
        return (unneeded, wrong, agree, rows);
    }

    [Fact]
    public void Measured_with_the_local_big_brain_and_one_outside_provider_enabled_REPORT_ONLY()
    {
        var sw = new ProviderSwitches(true, new[] { "openai" });
        var (unneeded, wrong, agree, rows) = Measure(sw, "A(local+openai)");
        foreach (var r in rows) _out.WriteLine(r);
        _out.WriteLine($"RESULT A (local big brain + openai on): tasks=40 agree={agree} unneeded_escalations={unneeded} (of 20 small) wrongly_small={wrong} (of 20 large)");
        _out.WriteLine($"G10 targets (PLAN section 10): unneeded <= 5 % ({unneeded}/20 = {unneeded * 5} %), wrongly small <= 5 % ({wrong}/20 = {wrong * 5} %)");
        Assert.Equal(40, agree + unneeded + wrong);
    }

    [Fact]
    public void Measured_with_only_an_outside_provider_enabled_REPORT_ONLY()
    {
        var sw = new ProviderSwitches(false, new[] { "openai" });
        var (unneeded, wrong, agree, rows) = Measure(sw, "B(openai only)");
        foreach (var r in rows.Where(x => !x.Contains(" ok ") || x.Contains("BORDER"))) _out.WriteLine(r);
        _out.WriteLine($"RESULT B (openai only, no local big brain): agree={agree} unneeded_escalations={unneeded} wrongly_small={wrong}");
        Assert.Equal(40, agree + unneeded + wrong);
    }

    [Fact]
    public void Measured_with_no_provider_enabled_nothing_escalates_and_the_misses_are_reported_as_honest_NoProviderEnabled()
    {
        var (unneeded, wrong, agree, _) = Measure(ProviderSwitches.None, "C(none)");
        _out.WriteLine($"RESULT C (no provider on): agree={agree} unneeded={unneeded} wrongly_small={wrong} (every large task stays with the self brain by rule)");
        Assert.Equal(0, unneeded);
        Assert.Equal(20, wrong);
        foreach (var t in Tasks.Where(t => t.ShouldEscalate && EscalationPolicy.Decide(In(t), ProviderSwitches.None).Code != EscalationReasonCode.NoProviderEnabled
                                           && EscalationPolicy.Decide(In(t), ProviderSwitches.None).Code != EscalationReasonCode.PrivateNoLocalBigBrain))
            _out.WriteLine("no-provider row with an unexpected reason code: #" + t.Id);
    }

    [Fact]
    public void A_private_task_is_never_allowed_outside_in_any_provider_configuration_and_never_targets_an_outside_brain()
    {
        var configs = new[] { ProviderSwitches.None, new ProviderSwitches(true), new ProviderSwitches(false, new[] { "openai" }), new ProviderSwitches(true, new[] { "openai", "claude", "gemini" }) };
        foreach (var sw in configs)
            foreach (var t in Tasks.Where(t => t.Privacy == P))
            {
                var d = EscalationPolicy.Decide(In(t), sw);
                Assert.False(d.AllowExternal, $"#{t.Id} private but external allowed");
                Assert.NotEqual(EscalationBrain.BigExternal, d.Target);
            }
    }

    [Fact]
    public void A_task_the_planner_flagged_for_the_big_brain_but_which_is_small_is_overridden_and_stays_with_the_self_brain()
    {
        var sw = new ProviderSwitches(true, new[] { "openai" });
        var hinted = Tasks.Where(t => !t.ShouldEscalate && t.Kind == BrainKind.Work && t.Cat != WorkCategory.None).ToList();
        Assert.NotEmpty(hinted);
        var overridden = 0;
        foreach (var t in hinted)
        {
            var d = EscalationPolicy.Decide(In(t) with { PlannerNeedsBigBrain = true, PlannerReason = "feels big" }, sw);
            if (d.Target == EscalationBrain.Self) { overridden++; Assert.True(d.PlannerHintOverridden); }
        }
        _out.WriteLine($"small tasks with a (wrong) planner big-brain hint: {hinted.Count}, kept on the self brain by the policy: {overridden}");
        Assert.True(overridden >= hinted.Count - 3);   // only the borderline rows may still escalate
    }
}
