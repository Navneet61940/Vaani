using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Screen;
using VAANI.Security;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Overlay;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.Tray;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.RuntimeAdapters;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Shell.Startup;

/// <summary>
/// The running-app glue (hotkeys, tray, Screen Lens link, presence suspend, close policy, Quit) driven through ShellController with recording fakes:
/// no real tray icon, no RegisterHotKey, no screen read, no network.
/// </summary>
public class ShellControllerTests
{
    private sealed class FakeTray : ITrayIcon
    {
        public int Starts, Disposes; public TrayStartResult Result = new(true, null); public Exception? DisposeThrows; public List<string> Order = new();
        public bool IsAvailable { get; private set; }
        public TrayStartResult Start() { Starts++; IsAvailable = Result.Ok; return Result; }
        public void Dispose() { Disposes++; Order.Add("tray"); IsAvailable = false; if (DisposeThrows is not null) throw DisposeThrows; }
    }

    private sealed class FakeHotkeys : IHotkeyHost
    {
        public int Registers, Disposes; public List<HotkeyRegistration> Results = new(); public List<bool> Speech = new(); public List<string> Order = new();
        public IReadOnlyList<HotkeyRegistration> RegisterDefaults() { Registers++; return Results; }
        public HotkeyRegistration? SetSpeechHotkeyActive(bool active) { Speech.Add(active); return null; }
        public void Dispose() { Disposes++; Order.Add("hotkeys"); }
    }

    private sealed class Sink : IOverlaySink
    {
        public int Shows, Clears;
        public void Show(IReadOnlyList<OverlayShape> shapes, ScreenRect? r) => Shows++;
        public void Clear() => Clears++;
    }

    private sealed class Source : IScreenContextSource
    {
        public Task<ScreenContext?> ReadAsync(CancellationToken ct) => Task.FromResult<ScreenContext?>(ScreenContextTools.Normalize("""
        { "ok": true, "window": { "title": "Report", "process": "WINWORD", "x": 100, "y": 50, "w": 1000, "h": 700, "screen": { "x": 0, "y": 0, "w": 1920, "h": 1080 } },
          "ocr": [ { "text": "Revenue grew 12 percent in Q3", "x": 160, "y": 200, "w": 420, "h": 24, "words": [ { "t": "Revenue", "x": 160, "y": 200, "w": 80, "h": 24 } ] } ],
          "uia": [] }
        """));
    }

    private sealed class NoSchedule : ILensScheduler { public IDisposable Schedule(TimeSpan d, Action a) => new Nop(); private sealed class Nop : IDisposable { public void Dispose() { } } }
    private const string Good = """{"title":"Report","spoken":"A quarterly summary.","items":[{"type":"note","anchor":"o1","text":"Revenue means sales income."}]}""";

    private sealed class Rig : IDisposable
    {
        public readonly RuntimeHost Host = new();
        public readonly FakeRuntime Rt = new();
        public readonly FakeKillSwitch Kill = new();
        public readonly FakeTray Tray = new();
        public readonly FakeHotkeys Keys = new();
        public readonly Sink LensSink = new();
        public readonly List<bool> Suspend = new();
        public readonly List<string> Order = new();
        public int Shown, Shutdowns, LensCreated;
        public ScreenModel? Model = (s, p, ct) => Task.FromResult(Good);
        public RuntimeShell Shell = null!;
        public ShellController C = null!;
        public MainViewModel Vm => Shell.ViewModel;

        public static Rig Make(bool ready = true, bool start = true)
        {
            var r = new Rig();
            r.Tray.Order = r.Order; r.Keys.Order = r.Order;
            r.Shell = RuntimeShellComposition.Create(r.Host, new InlineUiDispatcher());
            r.Vm.Language.SetOverride(VAANI.Shell.Ports.UserLanguage.English);   // the person's language setting is English here (owner 2026-12-13: Hinglish by default, no Auto)
            if (ready) r.Host.Attach(r.Rt, r.Kill);
            r.C = new ShellController(new ShellControllerParts(r.Vm, r.Host, r.Tray, r.Keys, r.Suspend.Add,
                (rt, onChanged) => { r.LensCreated++; return new ScreenLensWiring(new Source(), r.Model, r.LensSink, a => a(), new NoSchedule(), onChanged: onChanged); },
                () => r.Shown++, () => { r.Order.Add("shutdown"); r.Shutdowns++; }));
            if (start) r.C.Start();
            return r;
        }

        public void Dispose() { C.Dispose(); Shell.Dispose(); }
    }

    private static async Task Until(Func<bool> cond, string what)
    {
        for (var i = 0; i < 200 && !cond(); i++) await Task.Delay(15);
        Assert.True(cond(), "timed out waiting for: " + what);
    }

    // ---------------------------------------------------------------- startup
    [Fact]
    public void Start_registers_hotkeys_creates_the_tray_and_links_the_presence_suspend()
    {
        using var r = Rig.Make();
        Assert.Equal(1, r.Keys.Registers);
        Assert.Equal(1, r.Tray.Starts);
        Assert.Equal(new[] { false }, r.Suspend);                // the initial state is applied
        r.Vm.IsPresenceCollapsed = true;
        r.Vm.IsPresenceCollapsed = false;
        Assert.Equal(new[] { false, true, false }, r.Suspend);   // collapsing stops the frame loop, expanding resumes it
        Assert.Empty(r.C.StartNotices);
    }

    [Fact]
    public void A_second_Start_is_refused()
    {
        using var r = Rig.Make();
        Assert.Throws<InvalidOperationException>(() => r.C.Start());
    }

    [Fact]
    public void A_hotkey_another_program_owns_and_a_missing_tray_icon_are_reported_in_words_not_hidden()
    {
        var r = Rig.Make(start: false);
        r.Keys.Results.Add(new HotkeyRegistration(HotkeyAction.ToggleScreenLens, "Ctrl+Alt+O", false, 1409, "RegisterHotKey failed (Win32 error 1409: already registered by another program)"));
        r.Keys.Results.Add(new HotkeyRegistration(HotkeyAction.StopAll, "Ctrl+.", true, 0, null));
        r.Tray.Result = new TrayStartResult(false, "tray icon not created: Shell_NotifyIcon refused (Win32 error 5)");
        r.C.Start();
        Assert.Equal(2, r.C.StartNotices.Count);
        Assert.Contains("Ctrl+Alt+O", r.Vm.ScreenLensLastExplanation);
        Assert.Contains("already registered", r.Vm.ScreenLensLastExplanation);
        Assert.Contains("tray icon not created", r.Vm.ScreenLensLastExplanation);
        r.Dispose();
    }

    // ---------------------------------------------------------------- Screen Lens
    [Fact]
    public async Task Lens_toggle_creates_the_lens_with_the_runtime_draws_and_a_second_toggle_clears()
    {
        using var r = Rig.Make();
        r.C.ToggleLens();                                         // the same entry as Ctrl+Alt+O and the panel button
        await Until(() => r.LensSink.Shows == 1, "overlay drawn");
        Assert.Equal(1, r.LensCreated);
        await Until(() => r.Vm.ScreenLensOn, "shell shows the lens on");
        Assert.Contains("quarterly summary", r.Vm.ScreenLensLastExplanation);
        r.C.ToggleLens();
        await Until(() => r.LensSink.Clears >= 1, "overlay cleared");
        await Until(() => !r.Vm.ScreenLensOn, "shell shows the lens off");
        Assert.Equal(1, r.LensCreated);                           // one lens per runtime
    }

    [Fact]
    public async Task Lens_before_the_runtime_is_ready_says_starting_and_does_not_pretend_to_be_on()
    {
        using var r = Rig.Make(ready: false);
        r.C.ToggleLens();
        Assert.False(r.Vm.ScreenLensOn);
        Assert.Equal(RuntimeText.Starting, r.Vm.ScreenLensLastExplanation);
        Assert.Equal(0, r.LensCreated);
        Assert.Equal(0, r.LensSink.Shows);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Lens_without_a_model_says_so_and_the_switch_goes_back_off()
    {
        using var r = Rig.Make();
        r.Model = null;
        r.C.ToggleLens();
        await Until(() => r.Vm.ScreenLensLastExplanation.Contains("no language model", StringComparison.OrdinalIgnoreCase), "honest no-model message");
        await Until(() => !r.Vm.ScreenLensOn, "switch back off");
        Assert.Equal(0, r.LensSink.Shows);
    }

    // ---------------------------------------------------------------- stop all / stop speech / kill switch
    [Fact]
    public async Task Stop_all_goes_through_the_runtime_StopAllAsync_and_shows_the_typed_server_outcome()
    {
        using var r = Rig.Make();
        r.Rt.StopAllResult = new EmergencyStopResult(2, new ServerStopResult(ServerStopState.Failed, "Stop threw HttpRequestException."), true);
        r.C.StopAll();
        await Until(() => r.Vm.Ribbon.StopResultText.Length > 0, "ribbon result");
        Assert.Equal(1, r.Rt.StopAllCalls);
        Assert.Contains("The model server stop FAILED", r.Vm.Ribbon.StopResultText);
        Assert.Contains("HttpRequestException", r.Vm.Ribbon.StopResultText);
        Assert.Contains("2 operations were cancelled", r.Vm.Ribbon.StopResultText);
        Assert.True(r.Vm.Ribbon.StopResultIsProblem);
    }

    [Fact]
    public async Task Stop_all_with_a_reached_server_says_it_was_told_to_stop()
    {
        using var r = Rig.Make();
        r.Rt.StopAllResult = new EmergencyStopResult(0, new ServerStopResult(ServerStopState.Reached, null), true);
        r.C.StopAll();
        await Until(() => r.Vm.Ribbon.StopResultText.Length > 0, "ribbon result");
        Assert.Contains("The model server was told to stop.", r.Vm.Ribbon.StopResultText);
        Assert.False(r.Vm.Ribbon.StopResultIsProblem);
    }

    [Fact]
    public async Task Esc_stops_the_speech_through_the_runtime()
    {
        using var r = Rig.Make();
        r.Vm.SetSpeaking(true);
        r.C.StopSpeech();
        await Until(() => r.Rt.StopSpeechCalls == 1, "runtime StopSpeech");
        await Until(() => r.Vm.PresenceState != AvatarState.Speaking, "speaking state cleared");
    }

    [Fact]
    public void The_global_Esc_hotkey_is_active_only_while_she_is_speaking()
    {
        using var r = Rig.Make();
        r.Vm.SetSpeaking(true);
        r.Vm.SetSpeaking(false);
        Assert.Equal(new[] { true, false }, r.Keys.Speech);
    }

    [Fact]
    public async Task Tray_Stop_all_and_the_Kill_switch_item_use_the_same_estop_path_and_release_is_deliberate()
    {
        using var r = Rig.Make();
        r.C.Menu.Invoke(TrayCommandId.StopAll);
        await Until(() => r.Rt.StopAllCalls == 1, "stop all from the tray");
        await Until(() => r.Kill.IsEngaged, "the E-STOP engaged the kill switch first");
        Assert.True(r.C.Menu.Items().Single(i => i.Id == TrayCommandId.KillSwitch).Checked);

        // engaged -> choosing the item releases it (a deliberate release, no second stop)
        r.C.Menu.Invoke(TrayCommandId.KillSwitch);
        Assert.False(r.Kill.IsEngaged);
        Assert.Equal(1, r.Rt.StopAllCalls);
        Assert.False(r.C.Menu.Items().Single(i => i.Id == TrayCommandId.KillSwitch).Checked);

        // released -> choosing it engages through the E-STOP (StopAllAsync runs again), not a bare flag flip
        r.C.Menu.Invoke(TrayCommandId.KillSwitch);
        await Until(() => r.Rt.StopAllCalls == 2, "estop via the kill switch item");
        await Until(() => r.Kill.IsEngaged, "kill switch engaged again");
    }

    [Fact]
    public void Releasing_without_a_connected_kill_switch_says_so()
    {
        using var r = Rig.Make(ready: false);
        r.C.SetKillSwitch(false);
        Assert.Equal(RuntimeText.KillSwitchMissing, r.Vm.ScreenLensLastExplanation);
    }

    [Fact]
    public void Tray_Open_shows_the_window_until_quit_was_asked()
    {
        using var r = Rig.Make();
        r.C.Menu.Invoke(TrayCommandId.Open);
        Assert.Equal(1, r.Shown);
        r.C.Quit();
        r.C.Open();
        Assert.Equal(1, r.Shown);
    }

    // ---------------------------------------------------------------- close policy + Quit
    [Fact]
    public void Closing_the_window_hides_to_the_tray_only_when_the_setting_is_on_and_the_tray_exists()
    {
        using var r = Rig.Make();
        Assert.Equal(CloseDecision.CloseApp, r.C.DecideClose());              // default off
        r.Vm.Settings.SeedMinimizeToTray(true);
        Assert.Equal(CloseDecision.HideToTray, r.C.DecideClose());
        r.Tray.Result = new TrayStartResult(false, "no shell");               // tray icon gone: never trap the user
        r.Tray.Start();
        Assert.Equal(CloseDecision.CloseApp, r.C.DecideClose());
    }

    [Fact]
    public void Once_Quit_was_chosen_closing_never_hides()
    {
        using var r = Rig.Make();
        r.Vm.Settings.SeedMinimizeToTray(true);
        Assert.Equal(CloseDecision.HideToTray, r.C.DecideClose());
        r.C.Quit();
        Assert.Equal(CloseDecision.CloseApp, r.C.DecideClose());
    }

    [Fact]
    public void Quit_disposes_the_tray_and_the_hotkeys_then_shuts_down_once()
    {
        using var r = Rig.Make();
        r.C.Quit();
        r.C.Quit();
        Assert.Equal(1, r.Tray.Disposes); Assert.Equal(1, r.Keys.Disposes);
        Assert.Equal(1, r.Shutdowns);
        Assert.Equal("shutdown", r.Order.Last());                              // the process ends only after everything was released
        Assert.True(r.C.QuitRequested);
    }

    [Fact]
    public async Task Quit_disposes_a_live_lens_and_still_shuts_down_when_a_part_throws()
    {
        using var r = Rig.Make();
        r.C.ToggleLens();
        await Until(() => r.LensSink.Shows == 1, "lens on");
        r.Tray.DisposeThrows = new InvalidOperationException("shell gone");
        r.C.Quit();
        Assert.Equal(1, r.Shutdowns);                                          // a failing part never keeps the process alive
        Assert.Equal(1, r.Keys.Disposes);
        Assert.True(r.LensSink.Clears >= 1);                                   // lens.Dispose clears the overlay
    }

    [Fact]
    public void Dispose_alone_does_not_shut_down_and_is_safe_to_repeat()
    {
        using var r = Rig.Make();
        r.C.Dispose(); r.C.Dispose();
        Assert.Equal(0, r.Shutdowns);
        Assert.Equal(1, r.Tray.Disposes);
    }

    // ---------------------------------------------------------------- tray labels
    [Theory]
    [InlineData(UiLanguage.English, "Open Vaani", "Stop all", "Quit")]
    [InlineData(UiLanguage.Hindi, "वाणी खोलें", "सब रोकें", "बाहर निकलें")]
    [InlineData(UiLanguage.Hinglish, "Vaani kholein", "Sab rokein", "Band karein")]
    public void Tray_labels_exist_in_all_three_languages(UiLanguage lang, string open, string stop, string quit)
    {
        var m = new TrayMenuModel(() => { }, () => { }, () => false, _ => { }, () => { }, () => lang);
        var items = m.Items();
        Assert.Equal(open, items[0].Text); Assert.Equal(stop, items[1].Text); Assert.Equal(quit, items[4].Text);
    }
}
