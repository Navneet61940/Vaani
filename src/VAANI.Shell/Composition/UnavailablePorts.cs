using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;

namespace VAANI.Shell;

/// <summary>Honest ports used while the real engine is not wired. Each names what is missing.</summary>
public sealed class UnavailableConversationPort : IConversationPort
{
    public const string Missing = "the conversation engine (VAANI.Brain.Conversation) is not built or wired yet";
    public event Action<ConversationTurn>? TurnArrived { add { } remove { } }
    public Task<PortResult<IReadOnlyList<ConversationTurn>>> SendAsync(SendRequest r, CancellationToken ct) =>
        Task.FromResult(PortResult<IReadOnlyList<ConversationTurn>>.Unavailable(Missing));
    public Task<PortResult> UndoAsync(string token, CancellationToken ct) => Task.FromResult(PortResult.Unavailable(Missing));
}

public sealed class UnavailableWorkPort : IWorkPort
{
    public const string Missing = "the work tray is not connected to the task queue yet";
    public event Action? JobsChanged { add { } remove { } }
    public Task<PortResult<IReadOnlyList<WorkJobInfo>>> ListJobsAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<IReadOnlyList<WorkJobInfo>>.Unavailable(Missing));
    public Task<PortResult> StopAsync(string jobId, CancellationToken ct) => Task.FromResult(PortResult.Unavailable(Missing));
    public Task<PortResult> StopAllAsync(CancellationToken ct) => Task.FromResult(PortResult.Unavailable(Missing));
}

public sealed class UnavailableStatusPort : IStatusPort
{
    public const string Missing = "the status source (brain, provider, budget) is not connected yet";
    public event Action? StatusChanged { add { } remove { } }
    public Task<PortResult<StatusSnapshot>> GetStatusAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<StatusSnapshot>.Unavailable(Missing));
    public Task<PortResult> EngageEStopAsync(CancellationToken ct) => Task.FromResult(PortResult.Unavailable("the kill switch is not connected yet"));
}

public sealed class UnavailableVoicePort : IVoicePort
{
    public const string Missing = "speech input is not installed - type instead, or install the voice pack";
    public PortResult Availability => PortResult.Unavailable(Missing);
    public event Action<string>? PartialHeard { add { } remove { } }
    public event Action<string>? FinalHeard { add { } remove { } }
    public Task<PortResult> StartListeningAsync(CancellationToken ct) => Task.FromResult(Availability);
    public Task<PortResult> StopListeningAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult> StopSpeakingAsync(CancellationToken ct) => Task.FromResult(PortResult.Ok());
}

public sealed class UnavailableSettingsPort : ISettingsPort
{
    public const string Missing = "settings storage is not connected yet";
    public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Unavailable(Missing));
    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct) => Task.FromResult(PortResult.Unavailable(Missing));
}
