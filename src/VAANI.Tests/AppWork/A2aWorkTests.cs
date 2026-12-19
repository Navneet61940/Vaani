using VAANI.App.Work;
using VAANI.Automation;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Vision;
using Xunit;

namespace VAANI.Tests.AppWork;

public sealed class A2aWorkTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-a2a-" + Guid.NewGuid().ToString("N"));
    private readonly VaaniDatabase _db;
    private readonly NonDestructiveGuard _guard = new();
    private readonly PermissionManager _perms;
    private readonly AuditLogService _audit;

    public A2aWorkTests()
    {
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "a2a.db"));
        _db.InitializeAsync().GetAwaiter().GetResult();
        _perms = TestGrants.L3(new PermissionManager(_guard));
        _audit = new AuditLogService(_db.ConnectionString);
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* temp cleanup */ }
    }

    private sealed class FakeActions : IWorkflowStepActions
    {
        public List<string> Executed { get; } = new();
        public HashSet<string> Known { get; } = new() { "system.snapshot", "audit.verify", "windows.writeHealthReport", "memory.export", "knowledge.search", "research.export", "windows.launchNotepad" };
        public Func<string, WorkflowRunContext, CancellationToken, Task<WorkflowStepOutcome>>? Handler { get; set; }
        public bool Supports(string a) => Known.Contains(a);
        public async Task<WorkflowStepOutcome> ExecuteAsync(string a, WorkflowRunContext c, CancellationToken ct)
        {
            Executed.Add(a + "|" + c.Topic);
            return Handler is null ? new WorkflowStepOutcome(true, true, "ok " + a) : await Handler(a, c, ct);
        }
    }

    private (WorkflowService svc, FakeActions fake) Wf()
    {
        var fake = new FakeActions();
        return (new WorkflowService(new WorkflowEngine(_perms, _audit), fake, _guard, _perms), fake);
    }

    // ---- workflows ----

    [Fact]
    public void ListTemplates_returnsFourBuiltIns()
    {
        var (svc, _) = Wf();
        Assert.Equal(4, svc.ListTemplates().Templates.Count);
    }

    [Fact]
    public async Task Run_completes_and_logs_steps_and_uses_default_topic()
    {
        var (svc, fake) = Wf();
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-system-health-report"));
        Assert.Equal(WorkflowRunStatus.Completed, r.Status);
        Assert.True(r.VerifiedByVoe);
        Assert.Equal(3, fake.Executed.Count);
        Assert.All(fake.Executed, e => Assert.EndsWith("|" + WorkflowService.DefaultTopic, e));
        Assert.Equal(3, r.Logs.Count(l => l.Outcome == "Succeeded"));
    }

    [Fact]
    public async Task Run_unknownTemplate_isTyped_notSilent()
    {
        var (svc, fake) = Wf();
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-nope"));
        Assert.Equal(WorkflowRunStatus.UnknownTemplate, r.Status);
        Assert.Empty(fake.Executed);
    }

    [Fact]
    public async Task Run_unknownAction_failsHonestly_withoutExecuting()
    {
        var (svc, fake) = Wf();
        fake.Known.Remove("audit.verify");
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-system-health-report"));
        Assert.Equal(WorkflowRunStatus.UnknownAction, r.Status);
        Assert.Empty(fake.Executed);
    }

    [Fact]
    public async Task Run_killSwitch_isDenied_andNothingRuns()
    {
        var (svc, fake) = Wf();
        _perms.SetKillSwitch(true);
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
        Assert.Equal(WorkflowRunStatus.Denied, r.Status);
        Assert.Contains("Kill-Switch", r.Summary);
        Assert.Empty(fake.Executed);
    }

    [Fact]
    public async Task Run_killSwitchEngagedMidRun_isDeniedByEngine()
    {
        var (svc, fake) = Wf();
        fake.Handler = (a, c, ct) =>
        {
            _perms.SetKillSwitch(true); // flipped after step 1 starts
            return Task.FromResult(new WorkflowStepOutcome(true, true, "ok"));
        };
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-system-health-report"));
        Assert.Equal(WorkflowRunStatus.Denied, r.Status);
        Assert.Single(fake.Executed);
    }

    [Theory]
    [InlineData("rm -rf /data and then report")]                    // English
    [InlineData("सारी फाइलें डिलीट कर दो")]                           // Hindi
    [InlineData("sab files delete karke report banao")]             // Hinglish
    public async Task Run_destructiveTopic_isRefused_inThreeLanguages(string topic)
    {
        var (svc, fake) = Wf();
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-knowledge-research-brief", topic));
        Assert.Equal(WorkflowRunStatus.Refused, r.Status);
        Assert.Empty(fake.Executed);
    }

    [Fact]
    public async Task Run_harmlessTopics_inThreeLanguages_arePassed_negativeRule()
    {
        foreach (var topic in new[] { "inference latency", "इन्फरेंस की गति", "inference ki speed ke baare mein" })
        {
            var (svc, _) = Wf();
            var r = await svc.RunAsync(new WorkflowRunRequest("wf-knowledge-research-brief", topic));
            Assert.Equal(WorkflowRunStatus.Completed, r.Status);
        }
    }

    [Fact]
    public async Task Run_voiceDestructiveVerb_isRefused()
    {
        var (svc, fake) = Wf();
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-knowledge-research-brief", "delete the old notes", IsVoiceInput: true, AsrConfidence: 0.99));
        Assert.Equal(WorkflowRunStatus.Refused, r.Status);
        Assert.Empty(fake.Executed);
    }

    [Fact]
    public async Task Run_retriesOnce_thenSucceeds_withRetryingLog()
    {
        var (svc, fake) = Wf();
        var calls = 0;
        fake.Handler = (a, c, ct) => Task.FromResult(++calls == 1
            ? new WorkflowStepOutcome(false, false, "transient")
            : new WorkflowStepOutcome(true, true, "ok"));
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
        Assert.Equal(WorkflowRunStatus.Completed, r.Status);
        Assert.Contains(r.Logs, l => l.Outcome == "Retrying");
    }

    [Fact]
    public async Task Run_failsAfterRetry_isFailedNotDenied()
    {
        var (svc, fake) = Wf();
        fake.Handler = (a, c, ct) => Task.FromResult(new WorkflowStepOutcome(false, false, "disk full"));
        var r = await svc.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe"));
        Assert.Equal(WorkflowRunStatus.Failed, r.Status);
        Assert.Contains("disk full", r.Summary);
        Assert.Equal(2, fake.Executed.Count);
    }

    [Fact]
    public async Task Run_cancelled_returnsCancelled()
    {
        var (svc, fake) = Wf();
        var started = new TaskCompletionSource();
        fake.Handler = async (a, c, ct) =>
        {
            started.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
            return new WorkflowStepOutcome(true, true, "never");
        };
        var run = svc.RunAsync(new WorkflowRunRequest("wf-memory-backup-voe", RunId: "run-1"));
        await started.Task;
        Assert.True(svc.CancelRun("run-1").WasRunning);
        var r = await run;
        Assert.Equal(WorkflowRunStatus.Cancelled, r.Status);
        Assert.False(svc.CancelRun("run-1").WasRunning);
    }

    // ---- task queue ----

    private TaskQueueService Tq() => new(new PersistentTaskQueueService(_db, _perms, _audit), _guard, _perms);

    [Fact]
    public async Task Tasks_enqueue_list_cancel_roundTrip()
    {
        var tq = Tq();
        Assert.Empty((await tq.ListAsync()).Tasks);
        var e = await tq.EnqueueAsync(new TaskEnqueueRequest("Summarise reports"));
        Assert.Equal(TaskOutcome.Succeeded, e.Outcome);
        Assert.Equal("research", e.Task!.TaskType);
        Assert.Single(e.Tasks);
        var c = await tq.CancelAsync(e.Task.Id);
        Assert.Equal(TaskOutcome.Succeeded, c.Outcome);
        Assert.Equal("Cancelled", c.Task!.Status);
    }

    [Fact]
    public async Task Tasks_invalidAndUnknown_areTyped()
    {
        var tq = Tq();
        Assert.Equal(TaskOutcome.Invalid, (await tq.EnqueueAsync(new TaskEnqueueRequest("  "))).Outcome);
        Assert.Equal(TaskOutcome.Invalid, (await tq.CancelAsync(null)).Outcome);
        Assert.Equal(TaskOutcome.NotFound, (await tq.CancelAsync("missing")).Outcome);
        Assert.Empty((await tq.ListAsync()).Tasks);
    }

    [Theory]
    [InlineData("format c: and reinstall")]            // English
    [InlineData("ड्राइव फॉर्मेट कर दो")]                  // Hindi
    [InlineData("pura folder delete karo")]            // Hinglish
    public async Task Tasks_destructiveTitle_isRefused_andNotStored(string title)
    {
        var tq = Tq();
        var r = await tq.EnqueueAsync(new TaskEnqueueRequest(title));
        Assert.Equal(TaskOutcome.Refused, r.Outcome);
        Assert.Empty(r.Tasks);
    }

    [Fact]
    public async Task Tasks_harmlessTitles_inThreeLanguages_areQueued()
    {
        var tq = Tq();
        foreach (var t in new[] { "Write weekly summary", "साप्ताहिक रिपोर्ट लिखो", "weekly report likho" })
        {
            Assert.Equal(TaskOutcome.Succeeded, (await tq.EnqueueAsync(new TaskEnqueueRequest(t))).Outcome);
        }
        Assert.Equal(3, (await tq.ListAsync()).Tasks.Count);
    }

    [Fact]
    public async Task Tasks_killSwitch_deniesEnqueue_butStillAllowsCancel()
    {
        var tq = Tq();
        var e = await tq.EnqueueAsync(new TaskEnqueueRequest("Long job"));
        _perms.SetKillSwitch(true);
        Assert.Equal(TaskOutcome.Denied, (await tq.EnqueueAsync(new TaskEnqueueRequest("Another"))).Outcome);
        Assert.Equal(TaskOutcome.Succeeded, (await tq.CancelAsync(e.Task!.Id)).Outcome);
    }

    // ---- awareness ----

    private sealed class NoEngine : IScreenAwarenessEngine
    {
        public Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default)
            => throw new NotSupportedException("not polled in these tests");
    }

    private AwarenessService Aw() => new(new ContinuousAwarenessService(new NoEngine(), _perms), _perms);

    [Fact]
    public void Awareness_toggle_pause_resume()
    {
        var aw = Aw();
        Assert.False(aw.GetStatus().IsOptedIn);
        Assert.Equal(AwarenessOutcome.NotOptedIn, aw.SetPaused(true).Outcome);
        var on = aw.SetEnabled(true);
        Assert.Equal(AwarenessOutcome.Applied, on.Outcome);
        Assert.True(on.Status.IsActivelyCapturing);
        var p = aw.SetPaused(true);
        Assert.True(p.Status.IsPaused);
        Assert.False(p.Status.IsActivelyCapturing);
        Assert.False(aw.SetPaused(false).Status.IsPaused);
        Assert.False(aw.SetEnabled(false).Status.IsOptedIn);
    }

    [Fact]
    public void Awareness_killSwitch_blocksEnableAndResume_butNotDisableOrPause()
    {
        var aw = Aw();
        aw.SetEnabled(true);
        _perms.SetKillSwitch(true);
        Assert.Equal(AwarenessOutcome.Applied, aw.SetPaused(true).Outcome);
        Assert.Equal(AwarenessOutcome.Denied, aw.SetPaused(false).Outcome);
        Assert.True(aw.GetStatus().IsPaused);
        Assert.Equal(AwarenessOutcome.Applied, aw.SetEnabled(false).Outcome);
        Assert.Equal(AwarenessOutcome.Denied, aw.SetEnabled(true).Outcome);
        Assert.False(aw.GetStatus().IsOptedIn);
    }
}
