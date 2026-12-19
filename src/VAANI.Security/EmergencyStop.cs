using System.Collections.Concurrent;
using VAANI.Core.Models;

namespace VAANI.Security;

/// <summary>Outcome of asking the local model server to stop. Implemented elsewhere (W5-C).</summary>
public enum ServerStopState { Reached, NotConfigured, Failed }

public sealed record ServerStopResult(ServerStopState State, string? Reason);

/// <summary>Stops the model server in an emergency. Must not throw for ordinary failures; EmergencyStop tolerates throws anyway.</summary>
public interface IServerStop
{
    string Name { get; }
    Task<ServerStopResult> StopAsync(CancellationToken cancellationToken);
}

/// <summary>Typed result of EngageAsync. Nothing here carries secrets.</summary>
public sealed record EmergencyStopResult(
    int ClientOperationsCancelled,
    ServerStopResult Server,
    bool KillSwitchEngaged)
{
    /// <summary>Callbacks/tokens that threw while being cancelled (count only; never stops the others).</summary>
    public int ClientOperationFailures { get; init; }
}

/// <summary>
/// E-STOP service (SEC-01). Engage = kill switch ON first, then cancel every registered in-flight
/// operation, then ask the model server to stop. Release is explicit only; nothing auto-releases.
/// </summary>
public sealed class EmergencyStop
{
    private readonly PermissionManager _permissions;
    private readonly IServerStop? _server;
    private readonly AuditLogService? _audit;
    private readonly ConcurrentDictionary<long, Action> _operations = new();
    private long _nextId;

    public EmergencyStop(PermissionManager permissions, IServerStop? server, AuditLogService? audit = null)
    {
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _server = server;
        _audit = audit;
    }

    public bool IsEngaged => _permissions.IsKillSwitchEngaged;

    /// <summary>Number of operations currently registered.</summary>
    public int RegisteredCount => _operations.Count;

    /// <summary>Register a cancellable operation. Dispose the result when the operation ends.</summary>
    public IDisposable Register(CancellationTokenSource source)
    {
        ArgumentNullException.ThrowIfNull(source);
        return Add(() => source.Cancel());
    }

    /// <summary>Register a callback that stops an operation (e.g. kills a process). Dispose to unregister.</summary>
    public IDisposable Register(Action onStop)
    {
        ArgumentNullException.ThrowIfNull(onStop);
        return Add(onStop);
    }

    private IDisposable Add(Action action)
    {
        var id = Interlocked.Increment(ref _nextId);
        _operations[id] = action;
        return new Registration(this, id);
    }

    public Task<EmergencyStopResult> EngageAsync(CancellationToken cancellationToken = default) => EngageAsync(null, cancellationToken);

    /// <summary>E-STOP with the trigger that caused it (EXC-08: "who / what / why / result, with the trigger" in the hash-chained audit).
    /// <paramref name="trigger"/> is a short plain label ("the stop button / hotkey / tray", "spoken stop order: ..."); it is redacted before
    /// it is written.</summary>
    public async Task<EmergencyStopResult> EngageAsync(string? trigger, CancellationToken cancellationToken = default)
    {
        // 1. Kill switch first: from this instant nothing new can start.
        _permissions.SetKillSwitch(true, "emergency-stop");

        // 2. Cancel everything in flight; one failure must not stop the rest.
        var cancelled = 0;
        var failed = 0;
        foreach (var kv in _operations.ToArray())
        {
            if (!_operations.TryRemove(kv.Key, out var action)) continue;
            try { action(); cancelled++; }
            catch { failed++; }
        }

        // 3. Ask the model server to stop.
        ServerStopResult server;
        if (_server is null)
        {
            server = new ServerStopResult(ServerStopState.NotConfigured, "No server stop is configured.");
        }
        else
        {
            try
            {
                server = await _server.StopAsync(cancellationToken).ConfigureAwait(false)
                         ?? new ServerStopResult(ServerStopState.Failed, "Server stop returned no result.");
            }
            catch (Exception ex)
            {
                // Type name only: exception messages may echo endpoints or keys.
                server = new ServerStopResult(ServerStopState.Failed, $"{_server.Name} stop threw {ex.GetType().Name}.");
            }
        }

        var result = new EmergencyStopResult(cancelled, server, _permissions.IsKillSwitchEngaged) { ClientOperationFailures = failed };
        var why = string.IsNullOrWhiteSpace(trigger) ? "an E-STOP control" : trigger.Trim();
        var outcome = result.KillSwitchEngaged ? (failed == 0 && server.State != ServerStopState.Failed ? "engaged" : "engaged_with_failures") : "not_engaged";
        await TryAuditAsync("estop.engage", outcome,
            $"who=emergency-stop; what=kill switch on, in-flight work cancelled, model server asked to stop; why=the person ordered a stop; " +
            $"trigger={why}; result=cancelled={cancelled}; cancelFailures={failed}; server={server.State}").ConfigureAwait(false);
        return result;
    }

    /// <summary>Explicit release only. Never called automatically.</summary>
    public void Release() => Release(null);

    /// <summary>Explicit release with the control that asked for it. The release itself is audited by the kill-switch listener of the
    /// runtime (every path that releases the switch, not only this one), so nothing is written here twice.</summary>
    public void Release(string? source)
    {
        _permissions.SetKillSwitch(false, string.IsNullOrWhiteSpace(source) ? "emergency-stop release" : source);
    }

    private async Task TryAuditAsync(string action, string outcome, string detail)
    {
        if (_audit is null) return;
        try
        {
            await _audit.RecordAsync("emergency-stop", action, PermissionTier.Level1Read, outcome, SecretRedactor.Redact(detail))
                .ConfigureAwait(false);
        }
        catch
        {
            // Audit failure must never undo or delay the stop.
        }
    }

    private sealed class Registration(EmergencyStop owner, long id) : IDisposable
    {
        public void Dispose() => owner._operations.TryRemove(id, out _);
    }
}
