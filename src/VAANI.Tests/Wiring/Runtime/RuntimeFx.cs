// W4Aa: full-loop fixture for VaaniRuntime. Everything is a fake: scripted model delegates keyed by the user's sentence, fake handlers /
// speech / server / work / voice, a fake budget; the trigger log is the REAL persistent one on a temp SQLite db. No network, GPU or mic.
using VAANI.Brain.Conversation;
using VAANI.Brain.Ears;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;

namespace VAANI.Tests.Wiring.Runtime;

internal sealed class RtHandler(string name, PermissionTier tier, List<string> log) : IActionHandler
{
    public string Name { get; } = name;
    public PermissionTier Tier { get; } = tier;
    public string Actor => "rt-agent";
    public int Runs;
    public string Describe(ActionRequest r) => $"do {Name} on {r.Target}";
    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        Runs++; lock (log) log.Add("run:" + Name);
        return Task.FromResult(new ActionHandlerResult(true, "ok"));
    }
}

internal sealed class RtSpeech(List<string> log) : ISpeechControl
{
    public void StopSpeech() { lock (log) log.Add("speech"); }
    public void StopLipSync() { lock (log) log.Add("lipsync"); }
    public void StopListening() { lock (log) log.Add("listening"); }
}

internal sealed class RtServer(List<string> log) : IServerStop
{
    public string Name => "fake";
    public Task<ServerStopResult> StopAsync(CancellationToken ct) { lock (log) log.Add("server"); return Task.FromResult(new ServerStopResult(ServerStopState.Reached, null)); }
}

internal sealed class RtMemory : IMemoryPort
{
    public readonly List<(string Topic, string Text)> Saved = new();
    public Task<ActionHandlerResult> SaveAsync(string topic, string text, CancellationToken ct) { Saved.Add((topic, text)); return Task.FromResult(new ActionHandlerResult(true, "saved")); }
}

/// <summary>Reports progress then waits until cancelled (or released).</summary>
internal sealed class RtWork(List<string> log) : IWorkRunner
{
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    public bool Supports(WorkCategory c) => true;
    public async Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct)
    {
        report(new WorkProgress(1, 4));
        using var reg = ct.Register(() => { lock (log) log.Add("work-cancelled"); });   // synchronous: the moment the executor cancels
        Started.TrySetResult();
        await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
        return new WorkRunResult(true, "done", null);
    }
}

internal sealed class RtVoice(List<string> log) : IVoiceChannel
{
    public bool CanListen { get; set; } = true;
    public bool CanSpeak { get; set; } = true;
    public bool StartResult = true;
    public IReadOnlyList<UnavailableCapability> Unavailable { get; set; } = new[] { new UnavailableCapability("mouth_shapes", "the speech engine does not report mouth shapes") };
    public bool StartListening() { lock (log) log.Add("voice-start"); return StartResult; }
    public void StopListening() { lock (log) log.Add("voice-stop-listening"); }
    public void StopSpeech() { lock (log) log.Add("voice-stop-speech"); }
    public event Action<TranscriptEvent>? Transcript;
    public event Action<AvatarEvent>? Avatar;
    public void RaiseTranscript(TranscriptEvent e) => Transcript?.Invoke(e);
    public void RaiseAvatar(AvatarEvent e) => Avatar?.Invoke(e);
    public bool Disposed;
    public ValueTask DisposeAsync() { Disposed = true; return ValueTask.CompletedTask; }
}

internal sealed class RtBudget : IBudgetView
{
    public decimal BudgetUsed { get; set; }
    public decimal? MonthlyCap { get; set; }
}

internal sealed class RtFx : IAsyncDisposable
{
    public readonly List<string> Log = new();
    public readonly Dictionary<string, string> Plans = new();   // user sentence -> planner JSON
    public readonly Dictionary<string, string> Ears = new();    // user sentence -> ears JSON (default: a normal task)
    public Func<ModelRequest, CancellationToken, Task<string>>? PlannerOverride;
    public readonly RtHandler Window, Click;
    public readonly RtSpeech Speech;
    public readonly RtServer Server;
    public readonly RtWork Work;
    public readonly RtMemory Memory = new();
    public readonly PermissionManager Perm = new(new NonDestructiveGuard());
    public readonly BrainActivity Activity = new();
    public readonly RtBudget Budget = new();
    public RtVoice? Voice;
    public PersistentTriggerLog TriggerLog = null!;
    public VaaniDatabase Db = null!;
    public VaaniRuntime Runtime = null!;
    public TurnExecutor Executor = null!;
    public readonly List<TurnView> Turns = new();
    public readonly List<BrainStatus> Statuses = new();
    public readonly List<ConfirmRequest> Confirms = new();
    public readonly List<TranscriptEvent> Transcripts = new();
    public readonly List<AvatarEvent> Avatars = new();
    public readonly List<WorkItemView> WorkEvents = new();

    public RtFx()
    {
        Window = new RtHandler("window_state", PermissionTier.Level2Assist, Log);
        Click = new RtHandler("screen_click", PermissionTier.Level3Execute, Log);
        Speech = new RtSpeech(Log);
        Server = new RtServer(Log);
        Work = new RtWork(Log);
    }

    private static string Key(ModelRequest r, IEnumerable<string> keys) =>
        keys.OrderByDescending(k => r.Prompt.LastIndexOf(k, StringComparison.Ordinal)).FirstOrDefault(k => r.Prompt.Contains(k, StringComparison.Ordinal)) ?? "";

    /// <summary>Opens (or re-opens = restart) the runtime over the db file in <paramref name="t"/>.</summary>
    public async Task OpenAsync(W4aTemp t, bool withVoice = false, Func<IReadOnlyList<UnavailableCapability>>? live = null)
    {
        Db = await W4aKit.NewDbAsync(t.Path_("vaani.db"));
        TriggerLog = new PersistentTriggerLog(Db);
        Func<ModelRequest, CancellationToken, Task<string>> planner = PlannerOverride ?? ((req, _) =>
        {
            var k = Key(req, Plans.Keys);
            return Task.FromResult(k.Length > 0 ? Plans[k] : Kit.Reply("english", "I did not get that."));
        });
        var ears = new EarsService((req, _) =>
        {
            var k = Ears.Keys.OrderByDescending(x => req.Prompt.LastIndexOf(x, StringComparison.Ordinal)).FirstOrDefault(x => req.Prompt.Contains(x, StringComparison.Ordinal));
            return Task.FromResult(k is null ? Kit.EarsTask : Ears[k]);
        });
        var engine = new ConversationEngine(new ModelConversationPlanner(planner), TriggerLog, ears);
        Voice = withVoice ? new RtVoice(Log) : null;
        var ports = new ActionPorts(new IActionHandler[] { Window, Click }, Speech, Server, Work, Memory);
        Executor = new TurnExecutor(ports, Perm, (_, _) => Task.FromResult(""));
        Runtime = new VaaniRuntime(engine, Executor, TriggerLog, Activity, Voice, Budget, liveUnavailable: live);
        Runtime.TurnCompleted += v => { lock (Turns) Turns.Add(v); };
        Runtime.Status += s => { lock (Statuses) Statuses.Add(s); };
        Runtime.ConfirmRequested += c => { lock (Confirms) Confirms.Add(c); };
        Runtime.Transcript += e => { lock (Transcripts) Transcripts.Add(e); };
        Runtime.Avatar += e => { lock (Avatars) Avatars.Add(e); };
        Runtime.WorkChanged += w => { lock (WorkEvents) WorkEvents.Add(w); };
    }

    public ValueTask DisposeAsync() => Runtime?.DisposeAsync() ?? ValueTask.CompletedTask;
}
