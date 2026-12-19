using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Wiring;
using BTurn = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Shell.RuntimeAdapters;

/// <summary>Collects posted actions; Pump() runs them on the calling thread (so a test can prove which thread listeners ran on).</summary>
internal sealed class QueueDispatcher : IUiDispatcher
{
    private readonly Queue<Action> _q = new();
    public int PostCount;
    /// <summary>Managed thread id of the thread that is running Pump() right now (0 = not pumping): the 'UI thread' of a test.</summary>
    public volatile int PumpThread;
    public void Post(Action a) { lock (_q) { _q.Enqueue(a); PostCount++; } }
    public int Pending { get { lock (_q) return _q.Count; } }
    public void Pump()
    {
        PumpThread = Environment.CurrentManagedThreadId;
        try { PumpCore(); } finally { PumpThread = 0; }
    }
    private void PumpCore()
    {
        while (true)
        {
            Action? a; lock (_q) { if (_q.Count == 0) return; a = _q.Dequeue(); }
            a();
        }
    }
}

internal sealed class FakeKillSwitch : IKillSwitchControl
{
    public bool IsEngaged { get; private set; }
    public List<bool> Calls { get; } = new();
    public Action<bool>? OnSet;
    public void Set(bool engaged) { Calls.Add(engaged); OnSet?.Invoke(engaged); IsEngaged = engaged; }
}

internal sealed class FakeVisemeSink : IVisemeSink
{
    public List<string> Log { get; } = new();
    public void PushViseme(string id, float w, double t) => Log.Add($"viseme:{id}:{w}");
    public void PushEnvelope(float l, double t) => Log.Add($"env:{l}");
    public void HaltLipSync() => Log.Add("halt");
}

/// <summary>Scripted IVaaniRuntime: nothing here understands text; tests raise every event themselves.</summary>
internal sealed class FakeRuntime : IVaaniRuntime
{
    public event Action<TranscriptEvent>? Transcript;
    public event Action<TurnView>? TurnCompleted;
    public event Action<WorkItemView>? WorkChanged;
    public event Action<AvatarEvent>? Avatar;
    public event Action<BrainStatus>? Status;
    public event Action<ConfirmRequest>? ConfirmRequested;

    public List<string> Submitted { get; } = new();
    public Func<string, TurnView>? OnSubmit;
    public bool RaiseCompletedInsideSubmit = true;
    public int StopAllCalls, StopSpeechCalls, StopListeningCalls, StartListeningCalls;
    public Exception? StopAllThrows;
    public Action? OnStopAll;
    public bool StartListeningResult = true;
    public PresenceState Presence { get; set; } = PresenceState.Idle;
    public BrainStatus CurrentStatus { get; set; } = new("none", false, 0m, null, Array.Empty<string>());
    public List<WorkItemView> Items { get; } = new();
    public IReadOnlyList<WorkItemView> WorkItems => Items.ToList();
    public List<UnavailableCapability> Gaps { get; } = new();
    public IReadOnlyList<UnavailableCapability> Unavailable => Gaps.ToList();
    public bool TypedOnly { get; set; }
    /// <summary>Voice honesty (VX-b): a test sets a status source to drive faults / phases / levels / the speech-to-text preflight.</summary>
    public VAANI.Wiring.Voice.IVoiceStatusSource? VoiceStatus { get; set; }
    public int Disposed;

    public List<LanguageCode?> Overrides { get; } = new();
    public List<string> StoppedWork { get; } = new();
    public bool StopWorkResult = true;
    public Exception? StopWorkThrows;
    public VAANI.Wiring.Models.ModelDelegates? Models { get; set; }
    /// <summary>What StopAllAsync returns (default: nothing cancelled, no server stop configured, kill switch engaged).</summary>
    public VAANI.Security.EmergencyStopResult StopAllResult { get; set; } =
        new(0, new VAANI.Security.ServerStopResult(VAANI.Security.ServerStopState.NotConfigured, "No server stop is configured."), true);
    public Task<bool> StopWorkAsync(string workId, CancellationToken ct = default)
    {
        StoppedWork.Add(workId);
        if (StopWorkThrows is not null) throw StopWorkThrows;
        return Task.FromResult(StopWorkResult);
    }
    public Task<TurnView> SubmitTextAsync(string text, CancellationToken ct = default, LanguageCode? languageOverride = null)
    {
        Overrides.Add(languageOverride);
        Submitted.Add(text);
        var v = OnSubmit?.Invoke(text) ?? MakeTurn("t" + Submitted.Count, BTurn.Reply, "echo: " + text);
        if (RaiseCompletedInsideSubmit) TurnCompleted?.Invoke(v);
        return Task.FromResult(v);
    }
    public bool StartListening() { StartListeningCalls++; return StartListeningResult; }
    public void StopListening() => StopListeningCalls++;
    public void StopSpeech() => StopSpeechCalls++;
    public async Task<VAANI.Security.EmergencyStopResult> StopAllAsync()
    {
        StopAllCalls++; OnStopAll?.Invoke();
        await Task.Yield();
        if (StopAllThrows is not null) throw StopAllThrows;
        return StopAllResult;
    }
    public void StopAll() => StopAllAsync().GetAwaiter().GetResult();
    public ValueTask DisposeAsync() { Disposed++; return ValueTask.CompletedTask; }

    public void RaiseTranscript(TranscriptEvent e) => Transcript?.Invoke(e);
    public void RaiseTurn(TurnView v) => TurnCompleted?.Invoke(v);
    public void RaiseWork(WorkItemView w) => WorkChanged?.Invoke(w);
    public void RaiseAvatar(AvatarEvent e) => Avatar?.Invoke(e);
    public void RaiseStatus(BrainStatus s) { CurrentStatus = s; Status?.Invoke(s); }
    public void RaiseConfirm(ConfirmRequest c) => ConfirmRequested?.Invoke(c);

    public static TurnView MakeTurn(string id, BTurn kind, string? reply, string? why = null, LanguageCode lang = LanguageCode.English,
        string? error = null, bool degraded = false, string? spoken = null, string? actFailure = null, bool needsConfirm = false, ConfirmRequest? confirm = null)
    {
        var r = new TurnResult(kind, lang, reply, null, null, null, null, why, TurnOutcomeBy.Model, degraded, error, null, null);
        return new TurnView(id, r, spoken ?? reply, needsConfirm, confirm, actFailure, DateTimeOffset.Now);
    }

    public static WorkItemView Work(string id, WorkItemState s, string progress = "", string? result = null, string title = "report") =>
        new(id, title, progress, TimeSpan.FromSeconds(75), s, result);
}

internal sealed class FakeAvatarHostPort : IAvatarHostPort
{
    public List<AvatarState> Pushed { get; } = new();
    public void Push(AvatarState state) => Pushed.Add(state);
    public void SetNotice(string notice) { }
    public bool IsRendererAttached => true;
}
