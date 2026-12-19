using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;

namespace VAANI.Tests.Shell.ViewModels;

internal sealed class FakeConversation : IConversationPort
{
    public List<SendRequest> Sent { get; } = new();
    public Func<SendRequest, PortResult<IReadOnlyList<ConversationTurn>>>? Handler { get; set; }
    public List<string> Undone { get; } = new();
    public PortResult UndoResult { get; set; } = PortResult.Ok();
    public event Action<ConversationTurn>? TurnArrived;
    public void Push(ConversationTurn t) => TurnArrived?.Invoke(t);
    public Task<PortResult<IReadOnlyList<ConversationTurn>>> SendAsync(SendRequest r, CancellationToken ct)
    {
        Sent.Add(r);
        return Task.FromResult(Handler?.Invoke(r) ?? PortResult<IReadOnlyList<ConversationTurn>>.Ok(
            new List<ConversationTurn> { new(PortTurnKind.Reply, "echo: " + r.Text) }));
    }
    public Task<PortResult> UndoAsync(string t, CancellationToken ct) { Undone.Add(t); return Task.FromResult(UndoResult); }
}

internal sealed class FakeWork : IWorkPort
{
    public List<WorkJobInfo> Jobs { get; } = new();
    public List<string> Stopped { get; } = new();
    public int StopAllCalls;
    public PortResult StopResult { get; set; } = PortResult.Ok();
    public event Action? JobsChanged;
    public void Raise() => JobsChanged?.Invoke();
    public Task<PortResult<IReadOnlyList<WorkJobInfo>>> ListJobsAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<IReadOnlyList<WorkJobInfo>>.Ok(Jobs.ToList()));
    public Task<PortResult> StopAsync(string id, CancellationToken ct) { Stopped.Add(id); return Task.FromResult(StopResult); }
    public Task<PortResult> StopAllAsync(CancellationToken ct) { StopAllCalls++; return Task.FromResult(PortResult.Ok()); }
}

internal sealed class FakeStatus : IStatusPort
{
    public StatusSnapshot Snapshot { get; set; } = new(BrainKind.Self, null, false, "budget: 0 spent", false);
    public int EStops;
    public event Action? StatusChanged;
    public void Raise() => StatusChanged?.Invoke();
    public Task<PortResult<StatusSnapshot>> GetStatusAsync(CancellationToken ct) => Task.FromResult(PortResult<StatusSnapshot>.Ok(Snapshot));
    public Task<PortResult> EngageEStopAsync(CancellationToken ct) { EStops++; return Task.FromResult(PortResult.Ok()); }
}

internal sealed class FakeVoice : IVoicePort
{
    public PortResult Availability { get; set; } = PortResult.Ok();
    public int Starts, Stops, StopSpeaks;
    public event Action<string>? PartialHeard;
    public event Action<string>? FinalHeard;
    public void Partial(string t) => PartialHeard?.Invoke(t);
    public void Final(string t) => FinalHeard?.Invoke(t);
    public Task<PortResult> StartListeningAsync(CancellationToken ct) { Starts++; return Task.FromResult(Availability); }
    public Task<PortResult> StopListeningAsync(CancellationToken ct) { Stops++; return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> StopSpeakingAsync(CancellationToken ct) { StopSpeaks++; return Task.FromResult(PortResult.Ok()); }
}

internal sealed class FakeSettings : ISettingsPort
{
    public IReadOnlyList<string> ProviderNames { get; } = new[] { "Primary", "GPT", "Claude", "Gemini" };
    public ShellSettings? Stored { get; set; }
    public List<ShellSettings> Saved { get; } = new();
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<ShellSettings>.Ok(Stored ?? ShellSettings.Defaults(ProviderNames)));
    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct) { Saved.Add(s); return Task.FromResult(PortResult.Ok()); }
}

internal sealed class FakeAvatarHost : IAvatarHostPort
{
    public List<AvatarState> Pushed { get; } = new();
    public string Notice = "";
    public bool IsRendererAttached { get; set; } = true;
    public void Push(AvatarState s) => Pushed.Add(s);
    public void SetNotice(string n) => Notice = n;
}
