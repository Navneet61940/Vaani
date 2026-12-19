// Skydive S1: the task session. It lifts ONLY the small brain's "ask first" for low-risk window / screen acts, for a limited time and count; it never covers anything
// else, and ends on time, on use-up, on "stop" and on the kill switch. Real TurnExecutor + PermissionManager + the real window handlers on the fake desk.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Security;
using VAANI.Tests.Actions;
using VAANI.Wiring.Actions;
using VAANI.Wiring.TaskSessions;
using VAANI.Wiring.WindowDesk;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public class TaskSessionTests
{
    private sealed class Rig
    {
        public readonly FakeWindowDesk Desk = new();
        public readonly FixedClock Clock = new(new DateTimeOffset(2026, 12, 16, 10, 0, 0, TimeSpan.FromHours(5.5)));
        public readonly PermissionManager Perm = new(new NonDestructiveGuard());
        public readonly ListAudit Audit = new();
        public readonly TaskSession Session;
        public readonly TurnExecutor Exec;
        public readonly FakeWin A, B;
        public readonly Queue<string> Confirm = new();

        public Rig()
        {
            A = Desk.Add("Untitled - Notepad", "notepad", new DeskRect(50, 50, 700, 500), pid: 10);
            B = Desk.Add("Calculator", "calculator", new DeskRect(900, 80, 400, 600), pid: 11);
            var svc = new WindowDeskService(Desk, new WorkTrail(null, Desk, Clock), new HashSet<int>());
            Session = new TaskSession(Clock);
            IActionHandler[] hs = { new WindowListHandler(svc), new WindowArrangeHandler(svc), new WorkBackHandler(svc), new WorkForwardHandler(svc), new SessionStartHandler(Session), new SessionStopHandler(Session) };
            Exec = new TurnExecutor(new ActionPorts(hs, null, null, null, null), Perm,
                (_, _) => Task.FromResult(Confirm.Count > 0 ? Confirm.Dequeue() : ""), Clock, session: Session) { Audit = Audit };
        }

        // an act of the small self brain: MustConfirm = true
        public static TurnResult SelfAct(string action, string target = "", params (string K, string V)[] args) =>
            new(TurnKind.Act, LanguageCode.Hinglish, null, new ActionRequest(action, target, args.ToDictionary(a => a.K, a => a.V)), null, null,
                new Trigger(TriggerSource.UserWords, "words"), "asked", TurnOutcomeBy.SelfBrain, false, null, null, null) { MustConfirm = true };

        public Task<ExecutionOutcome> Run(TurnResult r) => Exec.ExecuteAsync(r, "t" + Guid.NewGuid().ToString("N")[..6], CancellationToken.None);
        public Task<PendingResolution> Say(string yes) { Confirm.Enqueue(yes); return Exec.TryResolvePendingAsync("haan", CancellationToken.None); }
    }

    // open list item 6 (2026-12-17): a sentence the model read as NOT the person's own order ("usne kaha ...") carries AlwaysAsk on its plan
    private static TurnResult Reported(TurnOutcomeBy by, string action, string target = "", params (string K, string V)[] args)
    {
        var req = new ActionRequest(action, target, args.ToDictionary(a => a.K, a => a.V));
        var plan = new ConversationPlanPacket(TurnKind.Act, LanguageCode.Hinglish, null, req, null, null, 0.9, false, "", PrivacyClass.Private, false, "test") { MustConfirm = true, AlwaysAsk = true };
        return new TurnResult(TurnKind.Act, LanguageCode.Hinglish, null, req, null, null, new Trigger(TriggerSource.UserWords, "words"), "reported", by, false, null, null, plan) { MustConfirm = true };
    }

    [Fact]
    public async Task A_reported_order_is_held_even_inside_a_running_session_and_runs_only_after_the_persons_yes()
    {
        var r = new Rig();
        r.Session.Start(10, 5);
        var o = await r.Run(Reported(TurnOutcomeBy.SelfBrain, "window_arrange", "left_right", ("windows", "notepad,calculator")));
        Assert.True(o.NeedsConfirmation);                 // the session lifts the small brain's ask, never this one
        Assert.Equal(0, r.Desk.PlaceCalls);
        Assert.Equal(0, r.Session.Current()!.ActsUsed);
        await r.Say(ExecRig.Yes());
        Assert.True(r.Desk.PlaceCalls > 0);               // the person's own yes is what runs it
    }

    [Fact]
    public async Task A_reported_order_planned_by_the_hosting_model_is_held_too()
    {
        var r = new Rig();
        var o = await r.Run(Reported(TurnOutcomeBy.Model, "window_arrange", "grid"));
        Assert.True(o.NeedsConfirmation);
        Assert.Equal(0, r.Desk.PlaceCalls);
    }

    [Fact]
    public async Task Negative_the_same_act_as_the_persons_own_order_still_runs_inside_the_session()
    {
        // without AlwaysAsk nothing changes: the session still covers the small brain's in-scope act (the hold above comes from AlwaysAsk alone)
        var r = new Rig();
        r.Session.Start(10, 5);
        var o = await r.Run(Rig.SelfAct("window_arrange", "left_right", ("windows", "notepad,calculator")));
        Assert.False(o.NeedsConfirmation);
        Assert.True(r.Desk.PlaceCalls > 0);
    }

    [Fact]
    public async Task Without_a_session_the_small_brains_window_act_is_asked_first_and_nothing_moves()
    {
        var r = new Rig();
        var o = await r.Run(Rig.SelfAct("window_arrange", "left_right", ("windows", "notepad,calculator")));
        Assert.True(o.NeedsConfirmation);
        Assert.Equal(0, r.Desk.PlaceCalls);
    }

    [Fact]
    public async Task A_session_lets_window_acts_run_at_once_and_each_act_is_audited_with_the_session_id()
    {
        var r = new Rig();
        var info = r.Session.Start(10, 5);
        var o = await r.Run(Rig.SelfAct("window_arrange", "left_right", ("windows", "notepad,calculator")));
        Assert.False(o.NeedsConfirmation);
        Assert.True(r.Desk.PlaceCalls > 0);
        Assert.Contains(r.Audit.Rows, x => x.Action == "window_arrange" && x.Outcome == "authorized" && (x.Extra ?? "").Contains("session=" + info.Id));
        Assert.Equal(1, r.Session.Current()!.ActsUsed);
    }

    [Fact]
    public async Task A_session_never_covers_an_action_outside_its_scope_or_one_that_asks_each_time()
    {
        var r = new Rig();
        r.Session.Start();
        // session_start itself asks each time, session or not (a session cannot start a session)
        var o = await r.Run(Rig.SelfAct("session_start", "", ("minutes", "30")));
        Assert.True(o.NeedsConfirmation);
        Assert.Equal(0, r.Session.Current()!.ActsUsed);
        // an action that is not in the scope list is not covered even when the handler exists
        Assert.False(r.Session.TryCover("open_app", PermissionTier.Level2Assist, false, out _));
        Assert.False(r.Session.TryCover("mail_send", PermissionTier.Level2Assist, false, out _));
        // a scope action whose THIS-request tier is above Level 2, or that asks each time, is not covered either
        Assert.False(r.Session.TryCover("window_arrange", PermissionTier.Level3Execute, false, out _));
        Assert.False(r.Session.TryCover("window_arrange", PermissionTier.Level2Assist, true, out _));
        Assert.Equal(0, r.Session.Current()!.ActsUsed);
    }

    [Fact]
    public async Task The_session_ends_on_time_and_after_its_last_step_and_then_asks_again()
    {
        var r = new Rig();
        r.Session.Start(1, 2);
        Assert.False((await r.Run(Rig.SelfAct("window_list"))).NeedsConfirmation);
        Assert.False((await r.Run(Rig.SelfAct("window_list"))).NeedsConfirmation);           // second = last step, still runs
        Assert.Null(r.Session.Current());                                                    // used up
        Assert.True((await r.Run(Rig.SelfAct("window_list"))).NeedsConfirmation);            // asks again
        r.Session.Start(1, 50);
        r.Clock.Advance(TimeSpan.FromSeconds(61));
        Assert.True((await r.Run(Rig.SelfAct("window_list"))).NeedsConfirmation);            // time is up
        Assert.Null(r.Session.Current());
    }

    [Fact]
    public async Task Starting_a_session_needs_the_persons_yes_and_stopping_it_does_not()
    {
        var r = new Rig();
        var o = await r.Run(Rig.SelfAct("session_start", "", ("minutes", "5")));
        Assert.True(o.NeedsConfirmation);
        Assert.Null(r.Session.Current());                                                    // nothing granted before the yes
        var after = await r.Say(ExecRig.Yes());
        Assert.NotNull(r.Session.Current());
        Assert.Equal(TimeSpan.FromMinutes(5), r.Session.Current()!.EndsAt - r.Session.Current()!.StartedAt);
        var stop = await r.Run(Rig.SelfAct("session_stop"));                                 // Level 1: even as a self-brain act it only ends autonomy
        Assert.NotNull(stop);
    }

    [Fact]
    public async Task The_kill_switch_ends_the_session_and_nothing_runs()
    {
        var r = new Rig();
        r.Session.Start();
        r.Perm.SetKillSwitch(true);
        var o = await r.Run(Rig.SelfAct("window_arrange", "grid"));
        Assert.Equal(0, r.Desk.PlaceCalls);
        Assert.Null(r.Session.Current());
    }

    [Fact]
    public void The_scope_list_holds_only_window_and_screen_reading_acts()
    {
        var banned = new[] { "open_app", "open_website", "open_folder", "mail_send", "screen_click", "screen_type", "session_start", "volume_set", "os_do" };
        Assert.Empty(TaskSession.Scope.Intersect(banned));
        foreach (var n in TaskSession.Scope) Assert.True(VAANI.Brain.Actions.ActionCatalog.Find(n)!.Tier <= PermissionTier.Level2Assist, n);
    }
}
