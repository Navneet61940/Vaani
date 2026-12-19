using System;
using VAANI.Shell.Ports;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// Common part of the runtime adapters: waits for the host to be ready, subscribes to the runtime once, hands every runtime
/// event to <see cref="Ui"/> so listeners run on the UI thread, and answers "starting..." / the start failure until then.
/// </summary>
public abstract class RuntimePortBase : IDisposable
{
    private readonly object _attachSync = new();
    private IVaaniRuntime? _attached;
    private bool _disposed;

    protected RuntimePortBase(RuntimeHost host, IUiDispatcher ui)
    {
        Host = host ?? throw new ArgumentNullException(nameof(host));
        Ui = ui ?? throw new ArgumentNullException(nameof(ui));
    }

    protected RuntimeHost Host { get; }
    protected IUiDispatcher Ui { get; }

    /// <summary>Call at the end of the derived constructor (so its fields exist before events can arrive).</summary>
    protected void Start()
    {
        Host.Changed += OnHostChanged;
        OnHostChanged();
    }

    private void OnHostChanged()
    {
        IVaaniRuntime? rt = Host.Runtime;
        IVaaniRuntime? old = null;
        lock (_attachSync)
        {
            if (_disposed) return;
            if (rt is not null && !ReferenceEquals(rt, _attached)) { old = _attached; _attached = rt; }
            else rt = null;
        }
        if (old is not null) Unsubscribe(old);
        if (rt is not null) Subscribe(rt);
        Ui.Post(HostStateChanged);
    }

    protected abstract void Subscribe(IVaaniRuntime runtime);
    protected abstract void Unsubscribe(IVaaniRuntime runtime);
    /// <summary>Runs on the UI thread whenever the host state changes (starting -> ready / failed).</summary>
    protected virtual void HostStateChanged() { }

    protected PortResult? NotReady() => Host.State == RuntimeHostState.Ready ? null : new PortResult(false, Host.NotReadyText);
    protected PortResult<T>? NotReady<T>() => Host.State == RuntimeHostState.Ready ? null : new PortResult<T>(false, Host.NotReadyText, default);

    public void Dispose()
    {
        IVaaniRuntime? old;
        lock (_attachSync) { _disposed = true; old = _attached; _attached = null; }
        Host.Changed -= OnHostChanged;
        if (old is not null) Unsubscribe(old);
    }
}
