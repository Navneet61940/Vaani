using System;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell;

/// <summary>
/// Composition root for the shell view-models. Any port not supplied is replaced by an honest
/// "not available yet" port that names what is missing - never a fake success.
/// </summary>
public static class ShellComposition
{
    public static MainViewModel Create(
        IConversationPort? conversation = null, IWorkPort? work = null, IStatusPort? status = null,
        IVoicePort? voice = null, ISettingsPort? settings = null, IAvatarHostPort? avatar = null,
        bool showFirstRun = false, Action<Action>? post = null, Func<DateTimeOffset>? now = null, IMemoryNotesPort? memoryNotes = null,
        Func<VAANI.Diagnostics.IDiagnosticsService?>? diagnostics = null) =>
        new(conversation ?? new UnavailableConversationPort(),
            work ?? new UnavailableWorkPort(),
            status ?? new UnavailableStatusPort(),
            voice ?? new UnavailableVoicePort(),
            settings ?? new UnavailableSettingsPort(),
            avatar, showFirstRun, post, now, memoryNotes, null, diagnostics);
}

/// <summary>The shell wired to the real runtime through the adapters. Dispose it to unsubscribe from the runtime.</summary>
public sealed class RuntimeShell : IDisposable
{
    private readonly IDisposable[] _adapters;
    private readonly RuntimeHost _hostForUnsubscribe;
    private readonly Action _hostChanged;
    private int _disposed;
    internal RuntimeShell(MainViewModel viewModel, RuntimeHost host, IVoicePort voice, IDisposable[] adapters, Action hostChanged)
    { ViewModel = viewModel; Host = host; Voice = voice; _adapters = adapters; _hostForUnsubscribe = host; _hostChanged = hostChanged; }
    public MainViewModel ViewModel { get; }
    public RuntimeHost Host { get; }
    public IVoicePort Voice { get; }
    internal bool IsDisposed => System.Threading.Volatile.Read(ref _disposed) != 0;
    public void Dispose()
    {
        if (System.Threading.Interlocked.Exchange(ref _disposed, 1) != 0) return;
        // the host outlives the shell: without this a late host event would reload the settings of a finished window and re-apply its stored
        // display language to the process (a cross-test leak and, in the app, a write into a window that is gone)
        _hostForUnsubscribe.Changed -= _hostChanged;
        foreach (var a in _adapters) a.Dispose();
        ViewModel.Dispose();
    }
}

public static class RuntimeShellComposition
{
    /// <summary>
    /// Builds the view-models over the real adapters of <paramref name="host"/> (conversation, work, status, voice, avatar). The adapters answer
    /// "starting..." until the host has a runtime and then show the real state. <paramref name="settings"/> null = the host's own settings port
    /// (<see cref="RuntimeSettingsPort"/>: the real stores once the runtime is attached, "starting..." before). Every runtime event reaches the view-models through <paramref name="ui"/>.
    /// </summary>
    public static RuntimeShell Create(RuntimeHost host, IUiDispatcher ui, IAvatarHostPort? avatar = null, IVisemeSink? visemes = null,
        ISettingsPort? settings = null, bool showFirstRun = false, Func<DateTimeOffset>? now = null)
    {
        var languages = new WorkLanguageBook();      // the work list and the completion notices speak the language the work was asked for in
        var conversation = new RuntimeConversationPort(host, ui, languages);
        var work = new RuntimeWorkPort(host, ui, languages);
        var status = new RuntimeStatusPort(host, ui);
        var voice = new RuntimeVoicePort(host, ui);
        var notes = new RuntimeMemoryNotesPort(host, ui);
        // the diagnostics service is the process-wide one DX-a builds at start
        var vm = ShellComposition.Create(conversation, work, status, voice, settings ?? new RuntimeSettingsPort(host), avatar, showFirstRun, ui.Post, now, notes,
            () => (host.Runtime as VAANI.Shell.Startup.ISelfTestServices)?.Diagnostics ?? DiagnosticsServiceSource());
        if (host.Runtime is VAANI.Shell.Startup.ISelfTestServices) VAANI.Shell.Startup.SampleSelfTestServices.Prime(vm);   // selftest only: SAMPLE data in the new cards
        // SU 2026-12-14: Settings > Skills & Plugins reads the runtime's skill library (SK's VAANI.Skills) when the runtime has one; re-read on every settings load
        vm.Settings.Skills.Attach(() => (host.Runtime as VAANI.Wiring.VaaniRuntime)?.Skills as VAANI.Core.Skills.ISkillLibraryPort);
        var bridge = new RuntimeAvatarBridge(host, ui, vm.SetSpeaking, vm.SetRuntimeListening, visemes);
        // owner 2026-12-15 LIVE PREVIEW: the runtime's preview_show / preview_hide reach the preview window through its hub (attached on the UI thread)
        var preview = new PreviewAttachment(System.Windows.Threading.Dispatcher.CurrentDispatcher);
        // the state of the start is part of the window: the ribbon and the tray refresh when the runtime attaches or fails
        RuntimeShell? shell = null;
        Action hostChanged = () => ui.Post(() =>
        {
            if (shell?.IsDisposed == true) return;        // a late event after Dispose never touches the finished window
            AttachSettingsNavigator(host, vm);
            preview.Attach(host);
            ObserveFaults(vm.Ribbon.RefreshAsync());
            ObserveFaults(vm.WorkTray.RefreshAsync());
            ObserveFaults(vm.RefreshVoiceAvailabilityAsync());
            ObserveFaults(vm.Settings.LoadAsync());      // also re-binds the diagnostics section to what the runtime brought
        });
        host.Changed += hostChanged;
        AttachSettingsNavigator(host, vm);
        preview.Attach(host);
        // Skydive S3: Esc twice stops Vaani's work (E-STOP) - OPT-IN (VAANI_ESC_STOP=1) until it has been proven by hand on a real desktop; armed only while work is queued or running
        var adapters = new List<IDisposable> { conversation, work, status, voice, notes, bridge, preview };
        if (Environment.GetEnvironmentVariable("VAANI_ESC_STOP") == "1")
        {
            try
            {
                adapters.Add(new VAANI.Native.Screen.EscStopHook(
                    () => host.Runtime is { } rt && rt.WorkItems.Any(w => w.State is VAANI.Wiring.WorkItemState.Queued or VAANI.Wiring.WorkItemState.Running),
                    () => _ = status.EmergencyStopAsync(CancellationToken.None)));
            }
            catch (Exception ex) { VAANI.Diagnostics.VaaniLog.Warn("shell.esc_stop", new { error = ex.Message }); }
        }
        shell = new RuntimeShell(vm, host, voice, adapters.ToArray(), hostChanged);
        return shell;
    }

    /// <summary>FX 2026-12-14 (E2): the runtime's open_settings_page can show Vaani's own Settings pages. The navigation runs on the UI thread and the
    /// handler gets true only after the page is really shown (a closed window / no dispatcher = false, nothing is claimed).</summary>
    internal static void AttachSettingsNavigator(RuntimeHost host, MainViewModel vm)
    {
        if (host.Runtime is not VAANI.Wiring.VaaniRuntime { VaaniSettings: { } bridge }) return;
        bridge.Target = category =>
        {
            var d = System.Windows.Application.Current?.Dispatcher;
            if (d is null || d.CheckAccess()) return vm.OpenSettingsCategory(category);
            try { return d.Invoke(() => vm.OpenSettingsCategory(category), System.Windows.Threading.DispatcherPriority.Normal, System.Threading.CancellationToken.None, TimeSpan.FromSeconds(3)); }
            catch (Exception) { return false; }
        };
    }

    /// <summary>Owner 2026-12-15 LIVE PREVIEW: one preview controller per runtime hub (a new runtime = a new hub = a new controller).</summary>
    internal sealed class PreviewAttachment(System.Windows.Threading.Dispatcher dispatcher) : IDisposable
    {
        private LivePreviewController? _controller;
        public LivePreviewController? Controller => _controller;

        public void Attach(RuntimeHost host)
        {
            if (host.Runtime is not VAANI.Wiring.VaaniRuntime { Preview: { } hub }) return;
            if (_controller is { } c && ReferenceEquals(c.Hub, hub)) return;
            _controller?.Dispose();
            _controller = new LivePreviewController(hub, dispatcher);
        }

        public void Dispose() => _controller?.Dispose();
    }

    /// <summary>A refresh started without anyone awaiting it: a fault is observed here (EXL-01) instead of becoming an unobserved task exception.
    /// The view-models already turn port failures into words; this only guards the last-resort exception.</summary>
    /// <summary>The process-wide diagnostics service (DX-a's DiagnosticsBootstrap; the app has initialised it at start).</summary>
    internal static VAANI.Diagnostics.IDiagnosticsService? DiagnosticsServiceSource() => VAANI.Shell.Startup.DiagnosticsBootstrap.Service;

    internal static void ObserveFaults(System.Threading.Tasks.Task t) =>
        t.ContinueWith(x => { _ = x.Exception; }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskContinuationOptions.OnlyOnFaulted, System.Threading.Tasks.TaskScheduler.Default);
}
