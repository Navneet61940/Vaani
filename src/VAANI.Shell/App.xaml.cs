using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using VAANI.Brain.Screen;
using VAANI.Shell.Composition;
using VAANI.Shell.Overlay;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Startup;
using VAANI.Shell.Tray;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;

namespace VAANI.Shell;

public partial class App : Application
{
    private ShellController? _controller;
    private ScreenLensWindow? _lens;
    private MainViewModel? _vm;
    private RuntimeShell? _shell;
    private int _exitCode;
    private readonly DiagnosticsRuntime _diag = new();

    /// <summary>The presence surface (placeholder orb until the D3D11 renderer is attached). Null before startup.</summary>
    public AvatarSurfaceHandle? Avatar { get; private set; }
    private ShellMode? _shellMode;
    private AvatarOverlayWindow? _overlay;
    /// <summary>The persisted GUI-mode choice (Settings card): true = the full window is the normal view; false = only the avatar overlay.</summary>
    public bool GuiMode => _shellMode?.Gui ?? true;
    public void SetGuiMode(bool on)
    {
        _shellMode?.SetGui(on);
        if (on) ShowMainWindow();
        else if (MainWindow is { IsVisible: true } w) w.Hide();   // IsVisibleChanged brings the overlay back
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        ShutdownMode = ShutdownMode.OnExplicitShutdown;   // Quit / the window really closing end the app through ShellController.Quit -> Shutdown()
        var cl = ShellCommandLine.Parse(e.Args);
        if (!cl.Ok) { Fail(cl.Error!, 64); return; }
        if (cl.IsSelfTest)
        {
            UiText.Language = cl.Language;   // selftests never read the owner's stored settings: the same PNG on every machine
            _ = RunSelfTestAsync(cl);
            return;
        }
        // ui.language is read BEFORE any window exists; --lang overrides it
        var stored = ShellStartupSettingsReader.Read();
        UiText.Language = ShellStartupSettingsReader.ResolveLanguage(cl, stored);
        if (cl.IsHeadlessDiagnostics)
        {
            _ = RunDiagnosticsCliAsync(cl);   // no window: the zip / the health list is produced and the process exits
            return;
        }
        // logging, redaction, support mode, crash handlers and app.start come first, so a failure further down is already on record
        try
        {
            DiagnosticsBootstrap.Initialize();
            _diag.InstallCrashHandlers(this);
            _diag.LogStart(e.Args);
        }
        catch (Exception) { /* diagnostics never stop the app from starting */ }
        try { StartNormal(stored); }
        catch (Exception ex) { Fail("startup failed: " + ex.Message, 1); }
    }

    private void StartNormal(ShellStartupSettings stored)
    {
        var marker = new FirstRunMarker();
        Avatar = AvatarSurfaces.Default.Create();
        var avatarPort = new AvatarHostPortAdapter(Avatar.Surface, Dispatcher);
        var ui = new WpfUiDispatcher(Dispatcher);
        // The window opens at once on honest "starting..." ports; the real runtime is built on a background task and attached when ready.
        var host = new RuntimeHost();
        // Live Mode draws its easy-notes card on the screen as soon as the runtime exists (not only after the Screen Lens was toggled)
        host.RuntimeAttached += rt => { if (rt is VAANI.Wiring.VaaniRuntime kr) kr.LiveNotesSurface = LiveNotesOverlay.Create(Dispatcher); };
        IVisemeSink? visemes = Avatar.Surface is RenderedAvatarSurface rendered ? new RenderedVisemeSink(rendered) : null;
        _shell = RuntimeShellComposition.Create(host, ui, avatarPort, visemes, showFirstRun: marker.IsFirstRun);
        _vm = _shell.ViewModel;
        _vm.Settings.SeedMinimizeToTray(stored.MinimizeToTray);
        _vm.PropertyChanged += (_, a) =>
        {
            if (a.PropertyName == nameof(MainViewModel.ShowFirstRun) && !_vm.ShowFirstRun)
            {
                var err = marker.MarkDone();
                if (err is not null) _vm.ScreenLensLastExplanation = err;
            }
            if (a.PropertyName == nameof(MainViewModel.PresenceState)) avatarPort.Push(_vm.PresenceState);
        };
        if (stored.Warning is not null) _vm.ScreenLensLastExplanation = stored.Warning;

        var window = new MainWindow { DataContext = _vm };
        MainWindow = window;
        var shellMode = ShellMode.Load(args: Environment.GetCommandLineArgs());
        _shellMode = shellMode;

        var surface = Avatar.Surface;
        HotkeyService? hotkeys = null;
        // hotkey and tray handlers call the controller, which is created next (the closures run only after Start)
        ShellController? controller = null;
        hotkeys = new HotkeyService(() => controller!.ToggleLens(), () => controller!.StopAll(), () => controller!.StopSpeech());
        var trayHost = new TrayHost(new TrayMenuModel(() => controller!.Open(), () => controller!.StopAll(),
            () => host.KillSwitch?.IsEngaged ?? false, on => controller!.SetKillSwitch(on), () => controller!.Quit()), () => controller!.Open(), "Vaani");
        controller = new ShellController(new ShellControllerParts(_vm, host, trayHost, hotkeys, c => PresenceSuspendLink.Apply(surface, c),
            (rt, onChanged) => ScreenLensWiring.Create(Dispatcher, rt.Models, onChanged), ShowMainWindow, () => Shutdown()));
        _controller = controller;

        // closing the window: hide to the tray only when ui.minimizeToTray is on and the tray icon exists; otherwise the app ends
        // Skydive-style presence (owner 2026-12-17): unless GUI mode is on, closing the window goes BACK to the avatar overlay; Quit is in the overlay menu and the tray
        AvatarOverlayWindow? overlay = null;
        overlay = new AvatarOverlayWindow(_vm, shellMode, () => ShowMainWindow(), () => { _vm.Navigate("Settings"); ShowMainWindow(); }, () => controller!.Quit());
        _overlay = overlay;
        window.Closing += (_, c) =>
        {
            if (!shellMode.Gui && !controller.QuitRequested) { c.Cancel = true; window.Hide(); return; }
            if (controller.DecideClose() == CloseDecision.HideToTray) { c.Cancel = true; window.Hide(); }
        };
        // the avatar lives in exactly one place: the overlay while the window is hidden, the window while it is shown
        window.IsVisibleChanged += (_, e) =>
        {
            if (e.NewValue is true) { overlay.DetachAvatar(); overlay.Hide(); window.ReattachAvatar(); }
            else if (!controller.QuitRequested) { overlay.Show(); overlay.AttachAvatar(); }
        };
        window.Closed += (_, _) => { try { overlay.Close(); } catch (Exception) { } controller.Quit(); };
        // Esc also works while the window has focus (the global Esc is registered only while she speaks)
        window.PreviewKeyDown += (_, k) => { if (k.Key == Key.Escape) controller.StopSpeech(); };
        if (shellMode.Gui) window.Show();
        else { overlay.Show(); overlay.AttachAvatar(); }
        controller.Start();

        _ = _vm.InitializeAsync();
        _ = host.StartAsync(ct => RuntimeLauncher.BuildDefaultAsync(ct));
        _diag.StartPerfCounters(Dispatcher);
    }

    /// <summary>`--diagnostics [out.zip]` and `--health-check`: headless, no main window. With no path, or when no console is attached (Start Menu shortcut),
    /// the zip goes to the Desktop and a message box shows the result. Exit codes: see <see cref="DiagnosticsCli"/>.</summary>
    private async Task RunDiagnosticsCliAsync(ShellCommandLine cl)
    {
        var code = DiagnosticsCli.ExitError;
        var consoleAttached = AttachConsole(-1) || StdOutIsRedirected();
        var text = "";
        var isError = true;
        try
        {
            DiagnosticsBootstrap.Initialize(writeLogs: false);
            DiagnosticsBootstrap.RegisterOfflineProbes();
            var svc = DiagnosticsBootstrap.Service;
            DiagnosticsCliResult r;
            if (cl.IsHealthCheck) r = await Task.Run(() => DiagnosticsCli.HealthAsync(svc)).ConfigureAwait(true);
            else
            {
                var path = cl.DiagnosticsPath ?? DiagnosticsCli.DefaultZipPath(DiagnosticsCli.DefaultFolder(), DateTime.Now);
                r = await Task.Run(() => DiagnosticsCli.ExportAsync(svc, path, cl.IncludeVoiceTakes, cl.IncludeSupportText)).ConfigureAwait(true);
            }
            code = r.ExitCode; text = r.Text; isError = r.IsError;
        }
        catch (Exception ex) { text = "diagnostics failed: " + ex.GetType().Name + ": " + VAANI.Diagnostics.LogRedaction.Apply(ex.Message); code = DiagnosticsCli.ExitError; }

        if (consoleAttached) (isError ? Console.Error : Console.Out).WriteLine(text);
        // no path given, or nobody is looking at a console: the person double-clicked a shortcut, so say what happened in a box
        if (!consoleAttached || (!cl.IsHealthCheck && cl.DiagnosticsPath is null))
            MessageBox.Show(text, "Vaani diagnostics", MessageBoxButton.OK, isError ? MessageBoxImage.Warning : MessageBoxImage.Information);
        _exitCode = code;
        Shutdown(code);
    }

    private static bool StdOutIsRedirected()
    {
        try { var t = GetFileType(GetStdHandle(-11)); return t == 1 || t == 3; } catch (Exception) { return false; }   // FILE_TYPE_DISK / FILE_TYPE_PIPE: `> out.txt` or a pipe
    }

    private void ShowMainWindow()
    {
        if (MainWindow is not { } w) return;
        if (!w.IsVisible) w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = WindowState.Normal;
        w.Activate();
    }

    /// <summary>Draws a Brain overlay on the Screen Lens window (created lazily; click-through, never focused).</summary>
    public void ShowOverlay(IReadOnlyList<OverlayShape> shapes, ScreenRect? monitorPhysical = null)
    {
        _lens ??= new ScreenLensWindow();
        _lens.ShowOverlay(shapes, monitorPhysical);
    }

    private async Task RunSelfTestAsync(ShellCommandLine cl)
    {
        try
        {
            // Offscreen, no hotkeys, no network, no GPU. SAMPLE turns/jobs/status (Startup/SelfTestSampleData) fill the
            // window so one PNG shows every card kind; the window carries a visible SAMPLE DATA badge.
            Avatar = AvatarSurfaces.Default.Create();
            var avatarHost = new AvatarHostPortAdapter(Avatar.Surface, Dispatcher);
            MainViewModel vm;
            if (cl.FakeRuntime)
            {
                // The Talk view driven through the REAL runtime adapters over a scripted fake runtime (still labelled SAMPLE DATA).
                var host = new RuntimeHost();
                host.Attach(new FakeSelfTestRuntime(), new SelfTestKillSwitch());
                _shell = RuntimeShellComposition.Create(host, new WpfUiDispatcher(Dispatcher), avatarHost);
                vm = _shell.ViewModel;
                vm.SampleBadge = UiText.Get("sample.badge");
            }
            else
            {
                vm = SelfTestSampleData.Create(avatarHost, a => Dispatcher.Invoke(a), DateTimeOffset.Now, UiText.Get("sample.badge"));
            }
            vm.Navigate(cl.Section);
            vm.IsPresenceCollapsed = cl.Collapsed;
            // Client area is exactly Width x Height DIPs: no OS chrome, no resize border.
            var window = new MainWindow
            {
                DataContext = vm, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize,
                Width = cl.Width, Height = cl.Height, MinWidth = 0, MinHeight = 0,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false,
            };
            window.Show();
            await vm.InitializeAsync();
            if (cl.FakeRuntime)
            {
                foreach (var prompt in FakeSelfTestRuntime.SelfTestPrompts)
                {
                    vm.Conversation.InputText = prompt;
                    await vm.Conversation.SendAsync();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                await Task.Delay(100);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            window.UpdateLayout();
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            await Task.Delay(300);
            await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            var root = window.Content as FrameworkElement ?? window;   // client area only, no OS chrome
            root.UpdateLayout();
            var res = SelfTestRenderer.WritePng(root, cl.Width, cl.Height, cl.SelfTestPath!);
            window.Close();
            if (res.ExitCode == 0 && cl.AvatarSequenceDir is not null)
            {
                // AVATAR wave: the PNG sequence + contact sheet through the same rendered presence the product uses.
                var seq = AvatarSequenceSelfTest.Run(cl, Out);
                Out(seq.Message);
                if (seq.ExitCode != 0) res = new SelfTestResult(seq.ExitCode, seq.Message);
            }
            if (res.ExitCode == 0) Out(res.Message); else Fail(res.Message, res.ExitCode);
            _exitCode = res.ExitCode;
        }
        catch (Exception ex) { Fail("selftest failed: " + ex.GetType().Name + ": " + ex.Message, 5); return; }
        Shutdown(_exitCode);
    }

    private void Fail(string message, int code)
    {
        AttachConsole(-1);
        Console.Error.WriteLine("vaani: " + message);
        _exitCode = code;
        Shutdown(code);
    }

    private static void Out(string message) { AttachConsole(-1); Console.Out.WriteLine("vaani: " + message); }

    protected override void OnExit(ExitEventArgs e)
    {
        _diag.LogStop();
        _diag.Dispose();
        _controller?.Dispose();
        _shell?.Dispose();
        try { _shell?.Host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5)); } catch (Exception) { /* closing */ }
        _lens?.Close();
        e.ApplicationExitCode = _exitCode != 0 ? _exitCode : e.ApplicationExitCode;
        DiagnosticsBootstrap.Shutdown();
        base.OnExit(e);
    }

    [DllImport("kernel32.dll")] private static extern bool AttachConsole(int pid);
    [DllImport("kernel32.dll")] private static extern IntPtr GetStdHandle(int handle);
    [DllImport("kernel32.dll")] private static extern uint GetFileType(IntPtr handle);
}
