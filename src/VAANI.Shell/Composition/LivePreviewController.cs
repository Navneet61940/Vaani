// Owner 2026-12-15 LIVE PREVIEW: owns the preview window for one runtime. The runtime's preview_show / preview_hide reach it through the hub's window
// bridge; it runs every command on the UI thread and answers true only after the window really is shown / closed. The window is created only on such a
// command (never by itself) and is shown WITHOUT activation, beside the person's work (right side of the work area); "large" fills the work area by
// size and position (not WindowState.Maximized, which can activate a window).
using System;
using System.Windows;
using System.Windows.Threading;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Wiring.Preview;

namespace VAANI.Shell.Composition;

public sealed class LivePreviewController : IDisposable
{
    private readonly LivePreviewHub _hub;
    private readonly Dispatcher _dispatcher;
    private readonly Func<LivePreviewViewModel, LivePreviewWindow> _create;
    private LivePreviewWindow? _window;
    private volatile bool _shown;
    private int _disposed;
    private readonly IDisposable _subscription;

    /// <param name="create">Makes the window (tests: offscreen, without the WebView2). Default: the real window with the hub's data folder.</param>
    public LivePreviewController(LivePreviewHub hub, Dispatcher dispatcher, Func<LivePreviewViewModel, LivePreviewWindow>? create = null)
    {
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _create = create ?? (vm => new LivePreviewWindow(vm, hub.DataFolder is { } d ? System.IO.Path.Combine(d, "webview2") : null));
        ViewModel = new LivePreviewViewModel(a => { if (_dispatcher.CheckAccess()) a(); else _dispatcher.BeginInvoke(a); });
        _subscription = ViewModel.Attach(hub);
        hub.Window.Target = Execute;
        hub.Window.IsShown = () => _shown;
    }

    public LivePreviewHub Hub => _hub;
    public LivePreviewViewModel ViewModel { get; }
    public LivePreviewWindow? Window => _window;

    /// <summary>Runs a command on the UI thread; true when it took effect.</summary>
    public bool Execute(PreviewWindowCommand command)
    {
        if (System.Threading.Volatile.Read(ref _disposed) != 0) return false;
        if (_dispatcher.CheckAccess()) return Run(command);
        try { return _dispatcher.Invoke(() => Run(command), DispatcherPriority.Normal, System.Threading.CancellationToken.None, TimeSpan.FromSeconds(5)); }
        catch (Exception) { return false; }
    }

    private bool Run(PreviewWindowCommand command)
    {
        switch (command)
        {
            case PreviewWindowCommand.Hide:
                if (_window is null) return true;
                _window.Close();
                return _window is null;
            case PreviewWindowCommand.Show:
            case PreviewWindowCommand.ShowLarge:
                var area = SystemParameters.WorkArea;
                if (_window is null)
                {
                    var w = _create(ViewModel);
                    w.ShowActivated = false;
                    w.WindowStartupLocation = WindowStartupLocation.Manual;
                    if (!IsOffscreen(w))
                    {
                        w.Width = Math.Min(w.Width, Math.Max(w.MinWidth, area.Width * 0.6));
                        w.Height = Math.Min(w.Height, Math.Max(w.MinHeight, area.Height * 0.8));
                        w.Left = area.Right - w.Width - 12;
                        w.Top = area.Top + Math.Max(12, (area.Height - w.Height) / 2);
                    }
                    w.Closed += (_, _) => { if (ReferenceEquals(_window, w)) { _window = null; _shown = false; } };
                    _window = w;
                }
                if (command == PreviewWindowCommand.ShowLarge && !IsOffscreen(_window))
                {
                    _window.Left = area.Left; _window.Top = area.Top; _window.Width = area.Width; _window.Height = area.Height;
                }
                if (!_window.IsVisible) _window.Show();   // ShowActivated = false: the focus stays where the person is
                _shown = _window.IsVisible;
                return _shown;
            default:
                return false;
        }
    }

    private static bool IsOffscreen(Window w) => w.Left <= -10000 || w.Top <= -10000;

    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;
        _hub.Window.Target = null; _hub.Window.IsShown = null;
        _subscription.Dispose();
        try
        {
            if (_dispatcher.CheckAccess()) _window?.Close();
            else _dispatcher.BeginInvoke(new Action(() => _window?.Close()));
        }
        catch (Exception) { }
    }
}
