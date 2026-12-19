using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Shell.Ports;
using VAANI.Wiring.Models;
using VAANI.Wiring;

namespace VAANI.Shell.Startup;

/// <summary>
/// SCRIPTED FAKE RUNTIME, used ONLY by `--selftest <png> --fake-runtime`. It lets a screenshot (and a person) see the Talk view driven through the
/// REAL runtime adapters. It does not understand anything: each submitted text just gets the next scripted answer, in order. The window shows the
/// "SAMPLE DATA" badge whenever it is used. Nothing here is reachable from a normal start.
/// </summary>
public sealed class FakeSelfTestRuntime : IVaaniRuntime, ISelfTestServices
{
    private readonly SampleSelfTestServices _sample = new();
    /// <summary>SAMPLE diagnostics service for the Settings screenshot (see SampleSelfTestServices).</summary>
    public VAANI.Diagnostics.IDiagnosticsService Diagnostics => _sample.Diagnostics;

    /// <summary>The prompts the selftest types, one per scripted answer (reply, act, work, remember).</summary>
    public static readonly string[] ScriptedPrompts =
    {
        "hello, are you there?",
        "open the Q4 reports folder",
        "इस हफ़्ते की मुख्य खबरों का सार बताओ",
        "kal subah 9 baje meeting hai, yaad dila dena",
    };

    /// <summary>The prompts the `--selftest --fake-runtime` screenshot types: the four kinds above, then one turn no brain answers (the degraded line
    /// and the "why" note under it: no cloud brain is set up).</summary>
    public static readonly string[] SelfTestPrompts = ScriptedPrompts.Append("Hi Vaani, how are you?").ToArray();

    private readonly object _sync = new();
    private readonly List<WorkItemView> _work = new();
    private int _next;
    private PresenceState _presence = PresenceState.Idle;
    private BrainStatus _status = new("self-brain", false, 0m, 10m, Array.Empty<string>());

    public event Action<TranscriptEvent>? Transcript;
    public event Action<TurnView>? TurnCompleted;
    public event Action<WorkItemView>? WorkChanged;
    public event Action<AvatarEvent>? Avatar;
    public event Action<BrainStatus>? Status;
    public event Action<ConfirmRequest>? ConfirmRequested { add { } remove { } }

    public PresenceState Presence => _presence;
    public BrainStatus CurrentStatus => _status;
    public IReadOnlyList<WorkItemView> WorkItems { get { lock (_sync) return _work.ToList(); } }
    public IReadOnlyList<UnavailableCapability> Unavailable { get; } = new[]
    {
        new UnavailableCapability("microphone", "microphone is not available (this is the scripted selftest runtime)"),
    };
    public bool TypedOnly => true;

    public Task<TurnView> SubmitTextAsync(string text, CancellationToken ct = default, LanguageCode? languageOverride = null)
    {
        var i = Math.Min(_next++, 4);
        var now = DateTimeOffset.Now;
        TurnResult r;
        string spoken;
        switch (i)
        {
            case 0:
                spoken = "Yes, I am here. How can I help?";
                r = new TurnResult(TurnKind.Reply, LanguageCode.English, spoken, null, null, null, null, null, TurnOutcomeBy.Model, false, null, null, null);
                break;
            case 1:
                spoken = "Opened the folder Documents\\Reports\\2026-Q4.";
                r = new TurnResult(TurnKind.Act, LanguageCode.English, spoken, new ActionRequest("open_folder", "Documents\\Reports\\2026-Q4", new Dictionary<string, string>()),
                    null, null, new Trigger(TriggerSource.UserWords, text), "You said: \"" + text + "\"", TurnOutcomeBy.Model, false, null, null, null);
                break;
            case 2:
                spoken = "इस हफ़्ते की खबरें पढ़ रही हूँ। काम ट्रे में चल रहा है।";
                r = new TurnResult(TurnKind.Work, LanguageCode.Hindi, spoken, null, new WorkBrief(text, WorkCategory.Research, TaskSize.Medium, 800),
                    null, new Trigger(TriggerSource.UserWords, text), "You asked for a summary of this week's news", TurnOutcomeBy.Model, false, null, null, null);
                StartScriptedWork();
                break;
            case 4:
                // SAMPLE degraded turn: no brain answered because no cloud brain is set up (the real classifier's class)
                spoken = ConversationReplies.Degraded(LanguageCode.English);
                r = new TurnResult(TurnKind.Reply, LanguageCode.English, spoken, null, null, null, null, null, TurnOutcomeBy.Rules, true, PlannerErrors.ModelFailed, null, null);
                _status = new BrainStatus("none", false, 0.48m, 10m, new[] { "degraded:model_failed" });
                Status?.Invoke(_status);
                var degraded = new TurnView("fake-4", r, spoken, false, null, null, now)
                    { BrainUnavailable = new BrainUnavailable(BrainReasonClass.NoProvider, BrainFailureKind.None, null, null) };
                TurnCompleted?.Invoke(degraded);
                return Task.FromResult(degraded);
            default:
                spoken = "Theek hai, maine note kar liya. Kal subah 8:45 par bata dungi.";
                r = new TurnResult(TurnKind.Remember, LanguageCode.Hinglish, spoken, null, null, new VAANI.Brain.Conversation.MemoryItem("Meeting kal subah 9 baje", "meeting"),
                    new Trigger(TriggerSource.UserWords, text), "You asked me to remind you about tomorrow's meeting", TurnOutcomeBy.Model, false, null, null, null);
                break;
        }
        _status = new BrainStatus("self-brain", false, 0.12m * (i + 1), 10m, Array.Empty<string>());
        Status?.Invoke(_status);
        var view = new TurnView("fake-" + i, r, spoken, false, null, null, now);
        TurnCompleted?.Invoke(view);
        return Task.FromResult(view);
    }

    private void StartScriptedWork()
    {
        var w = new WorkItemView("fake-work-1", "इस हफ़्ते की खबरें", "11 में से 4 स्रोत पढ़े", TimeSpan.FromSeconds(83), WorkItemState.Running, null);
        lock (_sync) _work.Add(w);
        _presence = PresenceState.Working;
        Avatar?.Invoke(new AvatarEvent(PresenceState.Working, null, 0f));
        WorkChanged?.Invoke(w);
    }

    public bool StartListening() => false;
    public void StopListening() { }
    public void StopSpeech() { }
    public void StopAll() => StopAllAsync().GetAwaiter().GetResult();
    public ModelDelegates? Models => null;
    public Task<EmergencyStopResult> StopAllAsync()
    {
        var cancelled = 0;
        lock (_sync)
            for (var i = 0; i < _work.Count; i++)
                if (_work[i].State == WorkItemState.Running) { _work[i] = _work[i] with { State = WorkItemState.Cancelled }; WorkChanged?.Invoke(_work[i]); cancelled++; }
        _presence = PresenceState.Idle;
        Avatar?.Invoke(new AvatarEvent(PresenceState.Idle, null, 0f));
        return Task.FromResult(new EmergencyStopResult(cancelled, new ServerStopResult(ServerStopState.NotConfigured, "No server stop is configured."), true));
    }
    public Task<bool> StopWorkAsync(string workId, CancellationToken ct = default)
    {
        lock (_sync)
        {
            var i = _work.FindIndex(w => w.Id == workId && w.State == WorkItemState.Running);
            if (i < 0) return Task.FromResult(false);
            _work[i] = _work[i] with { State = WorkItemState.Cancelled }; WorkChanged?.Invoke(_work[i]);
            return Task.FromResult(true);
        }
    }
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>Plain in-memory switch for the selftest (the real one is the PermissionManager).</summary>
public sealed class SelfTestKillSwitch : IKillSwitchControl
{
    private volatile bool _on;
    public bool IsEngaged => _on;
    public void Set(bool engaged) => _on = engaged;
}
