// The Jarvis loop through the REAL TurnExecutor + PermissionManager + NonDestructiveGuard with fake device ports (2026-12-14):
// understand -> (serious) ask ONE natural question naming the action and target -> wait for yes / no (existing confirmation flow and
// timeouts) -> run through the audited handler -> report. Low-risk reversible acts run at once and say what they did. Nothing runs on
// "no", on a timeout, on a low-confidence spoken yes, or under the kill switch; every executed act has its audit rows.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Persistence;
using Xunit;

namespace VAANI.Tests.Actions;

internal sealed class ListAudit : IActionAudit
{
    public readonly List<ActionAuditRecord> Rows = new();
    public Task<bool> RecordAsync(ActionAuditRecord record, CancellationToken ct = default) { lock (Rows) Rows.Add(record); return Task.FromResult(true); }
}

internal sealed class ExecRig
{
    public readonly DeviceRig Dev = new();
    public readonly PermissionManager Perm = new(new NonDestructiveGuard());
    public readonly ListAudit Audit = new();
    public readonly Queue<string> Confirm = new();
    public readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 14, 11, 0, 0, TimeSpan.FromHours(5.5)));
    public int ConfirmCalls;
    public readonly TurnExecutor Exec;

    public ExecRig(params IActionHandler[] extra)
    {
        var handlers = DeviceActionHandlers.Create(Dev.Ports, Clock).Concat(extra).ToList();
        Exec = new TurnExecutor(new ActionPorts(handlers, null, null, null, null), Perm, (_, _) =>
        {
            ConfirmCalls++;
            return Task.FromResult(Confirm.Count > 0 ? Confirm.Dequeue() : "");
        }, Clock) { Audit = Audit };
    }

    public static string Yes(double c = 0.95) => "{\"answer\":\"confirm\",\"confidence\":" + c.ToString(System.Globalization.CultureInfo.InvariantCulture) + "}";
    public static string No => "{\"answer\":\"deny\",\"confidence\":0.95}";

    public static TurnResult Act(string action, string target = "", LanguageCode l = LanguageCode.Hinglish, params (string K, string V)[] args) =>
        new(TurnKind.Act, l, null, new ActionRequest(action, target, args.ToDictionary(a => a.K, a => a.V)), null, null,
            new Trigger(TriggerSource.UserWords, "the person's words"), "the person asked", TurnOutcomeBy.Model, false, null, null, null);
}

public class ExecutorCatalogueTests
{
    [Theory]
    [InlineData("volume_set", "", "level", "50")]
    [InlineData("volume_up", "", null, null)]
    [InlineData("volume_mute", "", null, null)]
    [InlineData("open_folder", "downloads", null, null)]
    [InlineData("open_app", "notepad", null, null)]
    [InlineData("open_website", "youtube.com", null, null)]
    [InlineData("get_battery", "", null, null)]
    [InlineData("get_time", "", null, null)]
    public async Task Low_risk_acts_run_at_once_say_what_they_did_and_are_audited(string action, string target, string? key, string? value)
    {
        var rig = new ExecRig();
        var args = key is null ? Array.Empty<(string, string)>() : new[] { (key, value!) };
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act(action, target, LanguageCode.Hinglish, args), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.Null(o.ActFailure);
        Assert.False(string.IsNullOrWhiteSpace(o.SpokenReply));
        Assert.NotEqual("Ho gaya.", o.SpokenReply);                       // the handler's own sentence, not the generic line
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(o.SpokenReply));
        Assert.Equal(new[] { "authorized", "done" }, rig.Audit.Rows.Where(r => r.Action == action).Select(r => r.Outcome));
        Assert.Equal(0, rig.ConfirmCalls);
    }

    [Theory]
    [InlineData(LanguageCode.Hinglish, @"D:\Work folder khol doon?")]
    [InlineData(LanguageCode.Hindi, @"क्या मैं D:\Work फ़ोल्डर खोल दूँ?")]
    [InlineData(LanguageCode.English, @"Shall I open the folder D:\Work?")]
    public async Task A_folder_outside_the_profile_is_held_with_one_natural_question_and_opens_after_yes(LanguageCode l, string question)
    {
        var rig = new ExecRig();
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("open_folder", @"D:\Work", l), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.Equal(question, held.SpokenReply);
        Assert.Empty(rig.Dev.Shell.Calls);
        Assert.Contains(rig.Audit.Rows, r => r.Outcome == "held_for_yes" && r.Tier == PermissionTier.Level3Execute);

        rig.Confirm.Enqueue(ExecRig.Yes());
        var done = await rig.Exec.TryResolvePendingAsync("haan khol do", CancellationToken.None);
        Assert.True(done.Handled);
        Assert.Null(done.Outcome!.ActFailure);
        Assert.Equal(new[] { @"folder:D:\Work" }, rig.Dev.Shell.Calls);
        Assert.Equal(new[] { "held_for_yes", "authorized", "done" }, rig.Audit.Rows.Select(r => r.Outcome));
        Assert.Contains("the person said yes", rig.Audit.Rows[1].Extra);
    }

    [Fact]
    public async Task On_no_nothing_is_opened_and_the_no_is_audited()
    {
        var rig = new ExecRig();
        await rig.Exec.ExecuteAsync(ExecRig.Act("open_website", "https://some-new-shop.example"), "t1", CancellationToken.None);
        rig.Confirm.Enqueue(ExecRig.No);
        var r = await rig.Exec.TryResolvePendingAsync("nahi rehne do", CancellationToken.None);
        Assert.True(r.Handled);
        Assert.Empty(rig.Dev.Shell.Calls);
        Assert.Contains(rig.Audit.Rows, x => x.Outcome == "denied_by_person");
        Assert.False(rig.Exec.HasPending);
    }

    [Fact]
    public async Task After_the_confirmation_timeout_nothing_is_opened()
    {
        var rig = new ExecRig();
        await rig.Exec.ExecuteAsync(ExecRig.Act("open_app", "crome"), "t1", CancellationToken.None);
        Assert.True(rig.Exec.HasPending);
        rig.Clock.Advance(TurnExecutor.DefaultPendingTtl + TimeSpan.FromSeconds(1));
        rig.Confirm.Enqueue(ExecRig.Yes());
        var r = await rig.Exec.TryResolvePendingAsync("haan", CancellationToken.None);
        Assert.False(r.Handled);
        Assert.NotNull(r.ExpiredNotice);
        Assert.Empty(rig.Dev.Shell.Calls);
    }

    [Fact]
    public async Task A_spoken_yes_heard_with_low_confidence_does_not_run_it()
    {
        var rig = new ExecRig();
        await rig.Exec.ExecuteAsync(ExecRig.Act("open_folder", @"D:\Work"), "t1", CancellationToken.None);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var r = await rig.Exec.TryResolvePendingAsync("haan", TurnInput.Voice(0.35), CancellationToken.None);
        Assert.True(r.Handled);
        Assert.True(r.Outcome!.NeedsConfirmation);
        Assert.Empty(rig.Dev.Shell.Calls);
    }

    [Fact]
    public async Task A_spoken_serious_request_below_080_needs_a_typed_yes()
    {
        var rig = new ExecRig();
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("open_folder", @"D:\Work"), "t1", TurnInput.Voice(0.7), CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var spoken = await rig.Exec.TryResolvePendingAsync("haan", TurnInput.Voice(0.95), CancellationToken.None);
        Assert.True(spoken.Outcome!.NeedsConfirmation);              // asks to TYPE it
        Assert.Empty(rig.Dev.Shell.Calls);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var typed = await rig.Exec.TryResolvePendingAsync("yes", TurnInput.Typed, CancellationToken.None);
        Assert.Null(typed.Outcome!.ActFailure);
        Assert.Single(rig.Dev.Shell.Calls);
    }

    [Fact]
    public async Task A_spoken_low_risk_act_heard_with_low_confidence_fails_safe()
    {
        var rig = new ExecRig();
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("volume_set", "", LanguageCode.Hinglish, ("level", "90")), "t1", TurnInput.Voice(0.4), CancellationToken.None);
        Assert.Equal(40, rig.Dev.Volume.Level);
        Assert.Contains(rig.Audit.Rows, r => r.Outcome == "refused_low_asr_confidence");
        Assert.False(o.NeedsConfirmation);
    }

    [Fact]
    public async Task A_similar_app_name_asks_did_you_mean_and_opens_the_named_app_after_yes()
    {
        var rig = new ExecRig();
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("open_app", "crome"), "t1", CancellationToken.None);
        Assert.Equal("Mujhe crome nahi mila, par Google Chrome install hai. Google Chrome khol doon?", held.SpokenReply);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var r = await rig.Exec.TryResolvePendingAsync("haan wahi", CancellationToken.None);
        Assert.Contains("Google Chrome", r.Outcome!.SpokenReply);         // the line varies (never the same twice in a row)
        Assert.Contains("rahi hoon", r.Outcome.SpokenReply);
        Assert.Equal(new[] { "app:Google Chrome" }, rig.Dev.Shell.Calls);
    }

    [Fact]
    public async Task The_kill_switch_wins_over_every_device_act()
    {
        var rig = new ExecRig();
        rig.Perm.SetKillSwitch(true);
        foreach (var a in new[] { "volume_set", "open_app", "open_folder", "get_battery" })
            await rig.Exec.ExecuteAsync(ExecRig.Act(a, a == "open_app" ? "notepad" : a == "open_folder" ? "downloads" : "", LanguageCode.English, a == "volume_set" ? new[] { ("level", "10") } : Array.Empty<(string, string)>()), "t", CancellationToken.None);
        Assert.Empty(rig.Dev.Shell.Calls);
        Assert.Equal(40, rig.Dev.Volume.Level);
        Assert.All(rig.Audit.Rows, r => Assert.Equal("refused_kill_switch", r.Outcome));
    }

    [Fact]
    public async Task The_guard_still_inspects_the_description_a_windows_system_folder_is_refused_even_after_yes()
    {
        var rig = new ExecRig();
        rig.Dev.Folders.Dirs.Add(@"C:\Windows\System32");
        var o = await rig.Exec.ExecuteAsync(ExecRig.Act("open_folder", @"C:\Windows\System32", LanguageCode.English), "t1", CancellationToken.None);
        Assert.False(o.NeedsConfirmation);
        Assert.NotNull(o.ActFailure);
        Assert.Empty(rig.Dev.Shell.Calls);
        Assert.Contains(rig.Audit.Rows, r => r.Outcome == "refused");
    }

    [Fact]
    public async Task A_serious_existing_action_still_asks_and_does_not_run_on_no()
    {
        var log = new List<string>();
        var doc = new VAANI.Tests.Wiring.Actions.FakeHandler("create_document", PermissionTier.Level3Execute, log);
        var rig = new ExecRig(doc);
        var held = await rig.Exec.ExecuteAsync(ExecRig.Act("create_document", "Report", LanguageCode.English, ("format", "docx")), "t1", CancellationToken.None);
        Assert.True(held.NeedsConfirmation);
        Assert.StartsWith("Do you want me to do this", held.SpokenReply);   // the older handlers keep their confirmation frame
        rig.Confirm.Enqueue(ExecRig.No);
        await rig.Exec.TryResolvePendingAsync("no", CancellationToken.None);
        Assert.Equal(0, doc.Runs);
    }

    [Fact]
    public async Task A_rejected_act_is_reported_as_not_done_with_the_question_and_audited_and_nothing_runs()
    {
        var rig = new ExecRig();
        var rejected = new TurnResult(TurnKind.Reply, LanguageCode.Hinglish, ConversationReplies.CannotDoYet(LanguageCode.Hinglish), null, null, null, null,
            "the planned act was not used", TurnOutcomeBy.Model, false, ConversationErrors.ActionRejected, null, null) { IsClarifyingQuestion = true };
        var o = await rig.Exec.ExecuteAsync(rejected, "t1", CancellationToken.None);
        Assert.Equal(ConversationReplies.CannotDoYet(LanguageCode.Hinglish), o.ActFailure);
        Assert.Equal(o.ActFailure, o.SpokenReply);
        Assert.False(o.NeedsConfirmation);
        Assert.Equal("refused_not_in_catalogue", Assert.Single(rig.Audit.Rows).Outcome);
        Assert.Empty(rig.Dev.Shell.Calls);
    }

    [Fact]
    public async Task The_handler_answers_in_the_language_of_the_turn_after_the_yes()
    {
        var rig = new ExecRig();
        await rig.Exec.ExecuteAsync(ExecRig.Act("open_folder", @"D:\Work", LanguageCode.Hindi), "t1", CancellationToken.None);
        rig.Confirm.Enqueue(ExecRig.Yes());
        var r = await rig.Exec.TryResolvePendingAsync("हाँ", CancellationToken.None);
        Assert.Contains("खोल रही हूँ", r.Outcome!.SpokenReply);
    }
}
