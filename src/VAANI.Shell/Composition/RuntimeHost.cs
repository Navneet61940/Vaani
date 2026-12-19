using System;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

public enum RuntimeHostState { Starting, Ready, Failed }

/// <summary>What a runtime start produces: the runtime and (optionally) the permission layer's kill switch.</summary>
public sealed record RuntimeStart(IVaaniRuntime Runtime, IKillSwitchControl? KillSwitch, ISettingsPort? Settings = null);

/// <summary>
/// Holds the runtime while it is built in the background. The ports exist from the first frame and answer "starting..." (plain words)
/// until <see cref="Attach"/>; a failed start is kept as words (<see cref="FailureText"/>) and shown, never swallowed.
/// <see cref="Changed"/> may be raised on any thread.
/// </summary>
public sealed class RuntimeHost : IAsyncDisposable
{
    private readonly object _sync = new();
    private RuntimeHostState _state = RuntimeHostState.Starting;
    private IVaaniRuntime? _runtime;
    private IKillSwitchControl? _kill;
    private ISettingsPort? _settings;
    private string? _failure;

    public event Action? Changed;
    /// <summary>Raised once a runtime is attached (before <see cref="Changed"/>); the shell hangs the Live Mode notes overlay on it.</summary>
    public event Action<IVaaniRuntime>? RuntimeAttached;

    public RuntimeHostState State { get { lock (_sync) return _state; } }
    public IVaaniRuntime? Runtime { get { lock (_sync) return _runtime; } }
    public IKillSwitchControl? KillSwitch { get { lock (_sync) return _kill; } }
    /// <summary>The settings port over the real stores (null until the runtime is attached, or when the runtime has no stores).</summary>
    public ISettingsPort? Settings { get { lock (_sync) return _settings; } }
    public string? FailureText { get { lock (_sync) return _failure; } }

    /// <summary>The words a port gives while it cannot work: "starting..." or what failed. Empty when ready.</summary>
    public string NotReadyText
    {
        get
        {
            lock (_sync)
                return _state switch
                {
                    RuntimeHostState.Ready => "",
                    RuntimeHostState.Failed => RuntimeText.StartFailed(_failure ?? "unknown reason"),
                    _ => RuntimeText.Starting,
                };
        }
    }

    public void Attach(IVaaniRuntime runtime, IKillSwitchControl? killSwitch = null, ISettingsPort? settings = null)
    {
        ArgumentNullException.ThrowIfNull(runtime);
        lock (_sync) { _runtime = runtime; _kill = killSwitch; _settings = settings; _state = RuntimeHostState.Ready; _failure = null; }
        try { RuntimeAttached?.Invoke(runtime); } catch (Exception) { /* a missing overlay never stops the runtime */ }
        Changed?.Invoke();
    }

    public void Fail(string what)
    {
        lock (_sync) { _state = RuntimeHostState.Failed; _failure = string.IsNullOrWhiteSpace(what) ? "unknown reason" : what; }
        Changed?.Invoke();
    }

    /// <summary>Builds the runtime on a background task. Any failure becomes <see cref="FailureText"/> (which part failed + the exception type and first line).</summary>
    public Task StartAsync(Func<CancellationToken, Task<RuntimeStart>> factory, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(factory);
        return Task.Run(async () =>
        {
            try
            {
                var started = await factory(ct).ConfigureAwait(false);
                Attach(started.Runtime, started.KillSwitch, started.Settings);
            }
            catch (OperationCanceledException) { Fail("the start was cancelled"); }
            catch (Exception ex) { Fail("while building the runtime - " + RuntimeText.Describe(ex)); }
        }, CancellationToken.None);
    }

    public async ValueTask DisposeAsync()
    {
        IVaaniRuntime? rt;
        lock (_sync) { rt = _runtime; _runtime = null; }
        if (rt is not null) { try { await rt.DisposeAsync().ConfigureAwait(false); } catch (Exception) { /* shutting down */ } }
    }
}
