using System;
using System.Windows.Threading;

namespace VAANI.Shell.Composition;

/// <summary>Runs an action on the UI thread. Every runtime event reaches the view-models through this seam, so a test can prove the marshalling.</summary>
public interface IUiDispatcher
{
    void Post(Action action);
}

/// <summary>WPF dispatcher: inline when already on the UI thread, queued otherwise.</summary>
public sealed class WpfUiDispatcher : IUiDispatcher
{
    private readonly Dispatcher _dispatcher;
    public WpfUiDispatcher(Dispatcher dispatcher) => _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
    public void Post(Action action)
    {
        if (_dispatcher.CheckAccess()) action(); else _dispatcher.BeginInvoke(action);
    }
}

/// <summary>Runs inline on the calling thread (selftest / code that is already single-threaded).</summary>
public sealed class InlineUiDispatcher : IUiDispatcher
{
    public void Post(Action action) => action();
}
