using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Composition;
using VAANI.Shell.Overlay;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using VAANI.Shell.Tray;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Startup;

/// <summary>Everything the controller drives. The real ones come from App.xaml.cs; tests pass recording fakes.</summary>
public sealed record ShellControllerParts(
    MainViewModel ViewModel,
    RuntimeHost Host,
    ITrayIcon Tray,
    IHotkeyHost Hotkeys,
    /// <summary>Stops/starts the avatar frame loop when the presence zone is collapsed/expanded.</summary>
    Action<bool> SuspendPresence,
    /// <summary>Creates the Screen Lens once the runtime is ready (needs its model delegates). The Action is the lens' Changed callback (already on the UI thread).</summary>
    Func<IVaaniRuntime, Action<VAANI.Shell.Overlay.LensOutcome>, ScreenLensWiring> CreateLens,
    /// <summary>Brings the main window back (show, restore, activate).</summary>
    Action ShowWindow,
    /// <summary>Ends the application (Application.Shutdown).</summary>
    Action Shutdown);

/// <summary>
/// The running-app glue that used to be missing from App.xaml.cs, as a class so every behaviour has a test: global hotkeys (Ctrl+Alt+O lens,
/// Ctrl+. stop all, Esc stop speech while speaking), the system tray menu (Open / Stop all / Kill switch / Quit), the Screen Lens link, the
/// presence-suspend link, the close policy (ui.minimizeToTray) and a Quit that really ends the process (dispose, then Shutdown).
/// </summary>
public sealed class ShellController : IDisposable
{
    private readonly ShellControllerParts _p;
    private readonly List<IDisposable> _links = new();
    private readonly List<string> _notices = new();
    private ScreenLensWiring? _lens;
    private IVaaniRuntime? _lensRuntime;
    private bool _syncingLens, _started;
    private int _quitting, _disposed;

    public ShellController(ShellControllerParts parts)
    {
        _p = parts ?? throw new ArgumentNullException(nameof(parts));
        Menu = new TrayMenuModel(Open, StopAll, () => _p.Host.KillSwitch?.IsEngaged ?? false, SetKillSwitch, Quit);
    }

    public TrayMenuModel Menu { get; }
    public bool QuitRequested => Volatile.Read(ref _quitting) != 0;
    /// <summary>What did not start (a hotkey another program owns, no tray icon), in words. Also shown in the Screen Lens line.</summary>
    public IReadOnlyList<string> StartNotices => _notices;

    /// <summary>Registers hotkeys, creates the tray icon, links the lens and the presence suspend. Call once, on the UI thread, after the window exists.</summary>
    public void Start()
    {
        if (_started) throw new InvalidOperationException("the shell controller is already started");
        _started = true;
        var vm = _p.ViewModel;
        _links.Add(PresenceSuspendLink.Attach(vm, _p.SuspendPresence));

        vm.ScreenLensToggled += OnLensToggled;
        _links.Add(new Undo(() => vm.ScreenLensToggled -= OnLensToggled));
        vm.PropertyChanged += OnVmChanged;
        _links.Add(new Undo(() => vm.PropertyChanged -= OnVmChanged));

        foreach (var r in _p.Hotkeys.RegisterDefaults().Where(r => !r.Registered))
            _notices.Add("hotkey " + r.Text + " not registered: " + r.Message);

        var tray = _p.Tray.Start();
        if (!tray.Ok) _notices.Add(tray.Error ?? "the tray icon was not created");
        if (_notices.Count > 0) vm.ScreenLensLastExplanation = string.Join(" ", _notices);
    }

    // ---- hotkey / tray actions -------------------------------------------------------------------------------------------------------

    /// <summary>Ctrl+Alt+O: the same as pressing the Screen Lens button.</summary>
    public void ToggleLens() => _p.ViewModel.ToggleScreenLensCommand.Execute(null);

    /// <summary>Ctrl+. and tray "Stop all": the E-STOP. Its typed result (what stopped here, whether the server side was reached) lands in the ribbon.</summary>
    public void StopAll() => Observe(_p.ViewModel.StopAllAsync());

    /// <summary>Esc: stop speaking (here and in the runtime) and clear the speaking state.</summary>
    public void StopSpeech()
    {
        Observe(_p.ViewModel.StopSpeechAsync());
    }

    public void Open() { if (!QuitRequested) _p.ShowWindow(); }

    /// <summary>
    /// The tray's Kill switch toggle. Engaging goes through the SAME E-STOP path as Stop all (kill switch first, then everything in flight, then
    /// the server side); releasing is the explicit, deliberate release of the permission layer's kill switch.
    /// </summary>
    public void SetKillSwitch(bool engage)
    {
        if (engage) { StopAll(); return; }
        var kill = _p.Host.KillSwitch;
        if (kill is null) { _p.ViewModel.ScreenLensLastExplanation = RuntimeText.KillSwitchMissing; return; }
        try { kill.Set(false); }
        catch (Exception ex) { _p.ViewModel.ScreenLensLastExplanation = "the kill switch could not be released - " + RuntimeText.Describe(ex); }
        Observe(_p.ViewModel.Ribbon.RefreshAsync());
    }

    // ---- window close / quit ---------------------------------------------------------------------------------------------------------

    /// <summary>What closing the main window does right now (hide to the tray only when ui.minimizeToTray is on and the tray icon exists).</summary>
    public CloseDecision DecideClose() =>
        MinimizeToTrayPolicy.Decide(() => _p.ViewModel.Settings.MinimizeToTray, _p.Tray.IsAvailable, QuitRequested);

    /// <summary>Tray Quit / the window really closing: tray icon removed, hotkeys released, lens cleared, then Application.Shutdown. Runs once.</summary>
    public void Quit()
    {
        if (Interlocked.Exchange(ref _quitting, 1) != 0) return;
        try { Dispose(); }
        finally { _p.Shutdown(); }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        foreach (var l in _links) Try(l.Dispose);
        _links.Clear();
        Try(_p.Hotkeys.Dispose);
        Try(_p.Tray.Dispose);
        var lens = _lens; _lens = null;
        if (lens is not null) Try(lens.Dispose);
    }

    // ---- lens link -------------------------------------------------------------------------------------------------------------------

    private void OnLensToggled(bool on)
    {
        if (_syncingLens) return;
        var lens = EnsureLens();
        if (lens is null)
        {
            _p.ViewModel.ScreenLensLastExplanation = _p.Host.State == RuntimeHostState.Ready ? "Screen Lens is not available." : _p.Host.NotReadyText;
            SetLensOn(false);
            return;
        }
        if (lens.Lens.IsOn != on) lens.ToggleFromHotkey();
    }

    private ScreenLensWiring? EnsureLens()
    {
        if (Volatile.Read(ref _disposed) != 0) return null;
        var rt = _p.Host.Runtime;
        if (rt is null || _p.Host.State != RuntimeHostState.Ready) return null;
        if (_lens is not null && ReferenceEquals(_lensRuntime, rt)) return _lens;
        _lens?.Dispose();
        _lens = _p.CreateLens(rt, OnLensChanged); _lensRuntime = rt;
        return _lens;
    }

    private void OnLensChanged(LensOutcome o)
    {
        _p.ViewModel.ScreenLensLastExplanation = o.Message;
        SetLensOn(o.State != LensState.Off);
    }

    private void SetLensOn(bool on)
    {
        _syncingLens = true;
        try { _p.ViewModel.ScreenLensOn = on; } finally { _syncingLens = false; }
    }

    // ---- presence / speech hotkey ----------------------------------------------------------------------------------------------------

    private void OnVmChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(MainViewModel.PresenceState)) return;
        var r = _p.Hotkeys.SetSpeechHotkeyActive(_p.ViewModel.PresenceState == AvatarState.Speaking);
        if (r is { Registered: false }) _p.ViewModel.ScreenLensLastExplanation = "hotkey " + r.Text + " not registered: " + r.Message;
    }

    private static void Observe(Task t) =>
        t.ContinueWith(x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);

    private static void Try(Action a) { try { a(); } catch (Exception) { /* closing: one failing part must not stop the others */ } }

    private sealed class Undo : IDisposable
    {
        private Action? _a; public Undo(Action a) => _a = a;
        public void Dispose() { _a?.Invoke(); _a = null; }
    }
}
