// The ladder inside the REAL ConversationEngine and TurnExecutor: a self-brain turn is labelled By = SelfBrain (not degraded) and carries the
// spoken step line; a self-brain act is recorded (G12) and ALWAYS held for the person's yes (even a Level-1/2 act, even under a standing
// Level-3 grant); a serious act or work from the small brain is never taken; with nothing able to run the degraded line names what is needed.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.SelfBrain;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring.Actions;
using Xunit;

namespace VAANI.Tests.SelfBrainLadder;

public class EngineLadderTests
{
    private static ConversationEngine Engine(IConversationPlanner primary, ScriptedSelfBrain? self, ListTriggerLog log, bool web = false) =>
        new(new BrainLadder(primary, self is null ? null : self.CallAsync, () => web), log);

    [Theory]
    [InlineData(LanguageCode.Hinglish)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.English)]
    public async Task Hosting_down_the_self_brain_answers_the_same_turn_labelled_and_never_degraded(LanguageCode l)
    {
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("reply", l == LanguageCode.Hindi ? "à¤®à¥ˆà¤‚ à¤ à¥€à¤• à¤¹à¥‚à¤à¥¤" : "Main theek hoon.") };
        var r = await Engine(new RecordingPlanner(null, PlannerErrors.ModelFailed), self, new ListTriggerLog()).TurnAsync("kal ki meeting kab rakhi thi humne", Kit.Ctx(l));
        Assert.Equal(TurnOutcomeBy.SelfBrain, r.By);
        Assert.False(r.Degraded);
        Assert.Null(r.Error);
        Assert.Equal(LadderReplies.BrainToSelf(l, BrainMiss.Unreachable), r.LeadIn);
        Assert.Equal(new[] { "brain:unreachable", "selfbrain:reply" }, r.LadderSteps);
        Assert.Equal(l, r.Language);
    }

    [Fact]
    public async Task A_self_brain_act_is_recorded_and_marked_must_confirm()
    {
        var log = new ListTriggerLog();
        var self = new ScriptedSelfBrain { Answer = _ => ScriptedSelfBrain.Json("act", "", "open_app", "notepad") };
        var r = await Engine(new RecordingPlanner(null, PlannerErrors.Timeout), self, log).TurnAsync("notepad khol do please abhi", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Act, r.Kind);
        Assert.True(r.MustConfirm);
        Assert.Equal(TurnOutcomeBy.SelfBrain, r.By);
        Assert.Single(log.Entries);
    }

    [Theory]
    [InlineData("create_document")]
    [InlineData("screen_click")]
    [InlineData("switch_provider")]
    public async Task The_engine_itself_never_takes_a_serious_act_from_a_self_brain_plan(string action)
    {
        var log = new ListTriggerLog();
        var packet = RecordingPlanner.ActPacket(action, "x", action == "screen_click" ? new() { ["x"] = "1", ["y"] = "2" } : action == "create_document" ? new() { ["format"] = "docx" } : null)
            with { By = SelfBrainNames.By };
        var r = await new ConversationEngine(new RecordingPlanner(packet), log).TurnAsync("woh kar do", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.True(r.IsClarifyingQuestion);
        Assert.Equal(ConversationErrors.ActionRejected, r.Error);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task The_engine_never_starts_work_or_writes_memory_from_a_self_brain_plan()
    {
        var log = new ListTriggerLog();
        var work = new ConversationPlanPacket(TurnKind.Work, LanguageCode.Hinglish, null, null, new WorkBrief("write a report", WorkCategory.Document, TaskSize.Large, 4000), null,
            0.9, false, "", PrivacyClass.Private, false, SelfBrainNames.By) { Why = "x" };
        var r = await new ConversationEngine(new RecordingPlanner(work), log).TurnAsync("report likho", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(TurnKind.Reply, r.Kind);
        Assert.Empty(log.Entries);
    }

    [Fact]
    public async Task Nothing_able_to_run_gives_the_line_that_names_what_is_needed()
    {
        var self = new ScriptedSelfBrain { Fail = new SelfBrainCallException(SelfBrainCallFailure.NotInstalled, "no file") };
        var r = await Engine(new RecordingPlanner(null, PlannerErrors.NoModel), self, new ListTriggerLog()).TurnAsync("kal ki meeting kab rakhi thi humne", Kit.Ctx(LanguageCode.Hinglish));
        Assert.True(r.Degraded);
        Assert.Equal(PlannerErrors.NoModel, r.Error);
        Assert.Equal(LadderReplies.NoBrain(LanguageCode.Hinglish, SelfBrainCallFailure.NotInstalled), r.ReplyText);
        Assert.DoesNotContain("soch nahi paa rahi", r.ReplyText);
    }

    [Fact]
    public async Task Without_the_ladder_the_old_degraded_behaviour_is_unchanged()
    {
        var r = await new ConversationEngine(new RecordingPlanner(null, PlannerErrors.ModelFailed), new ListTriggerLog()).TurnAsync("kal ki meeting kab rakhi thi humne", Kit.Ctx(LanguageCode.Hinglish));
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.Hinglish), r.ReplyText);
        Assert.Equal(TurnOutcomeBy.Rules, r.By);
        Assert.Empty(r.LadderSteps);
        Assert.Null(r.LeadIn);
    }

    // ---- the executor: a self-brain act always asks first ----

    private static TurnResult SelfAct(string action, string target = "", params (string K, string V)[] args) =>
        ExecRig.Act(action, target, LanguageCode.Hinglish, args) with { By = TurnOutcomeBy.SelfBrain, MustConfirm = true };

    [Theory]
    [InlineData("get_time", "")]
    [InlineData("get_battery", "")]
    [InlineData("volume_mute", "")]
    [InlineData("open_folder", "downloads")]
    [InlineData("open_app", "notepad")]
    [InlineData("open_website", "youtube.com")]
    public async Task A_light_self_brain_act_is_held_for_the_persons_yes_and_runs_only_after_it(string action, string target)
    {
        var rig = new ExecRig();
        var o = await rig.Exec.ExecuteAsync(SelfAct(action, target), "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        Assert.Equal(ActionCatalog.ConfirmLine(new ActionRequest(action, target, new Dictionary<string, string>()), LanguageCode.Hinglish), o.SpokenReply);
        Assert.Equal(new[] { "held_for_yes" }, rig.Audit.Rows.Select(r => r.Outcome));
        Assert.Empty(rig.Dev.Shell.Calls);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var yes = await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        Assert.True(yes.Handled);
        Assert.Null(yes.Outcome!.ActFailure);
        Assert.Equal(new[] { "held_for_yes", "authorized", "done" }, rig.Audit.Rows.Select(r => r.Outcome));
    }

    [Fact]
    public async Task A_standing_level3_grant_does_not_skip_the_self_brain_confirmation()
    {
        var rig = new ExecRig();
        rig.Perm.ConfigureLevel3Permission("*");
        var o = await rig.Exec.ExecuteAsync(SelfAct("volume_set", "", ("level", "20")), "t1", CancellationToken.None);
        Assert.True(o.NeedsConfirmation);
        Assert.Equal(40, rig.Dev.Volume.Level);
    }

    [Fact]
    public async Task A_no_to_a_self_brain_act_does_nothing()
    {
        var rig = new ExecRig();
        await rig.Exec.ExecuteAsync(SelfAct("open_app", "notepad"), "t1", CancellationToken.None);
        rig.Confirm.Enqueue(ExecRig.No);
        var no = await rig.Exec.TryResolvePendingAsync("nahi", CancellationToken.None);
        Assert.True(no.Handled);
        Assert.Empty(rig.Dev.Shell.Calls);
        Assert.Contains(rig.Audit.Rows, r => r.Outcome == "denied_by_person");
    }

    [Fact]
    public async Task The_same_light_act_from_the_hosting_brain_still_runs_at_once()
    {
        var rig = new ExecRig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("open_app", "notepad"), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Single(rig.Dev.Shell.Calls);
    }
}
