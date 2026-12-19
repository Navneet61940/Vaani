// Settings > Speech "Speech recognition engine: Whisper / voicemic" row (default Whisper, saved as stt.engine, state line, Check engine, Test speech,
// named for screen readers, binding-clean, PNG of the page) and the voicemic health items (voicemic_python / voicemic_model / voicemic_sidecar).
using System.IO;
using System.Security;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VAANI.Diagnostics;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Diagnostics;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Views;
using VAANI.Wiring.Diagnostics;
using Xunit;

namespace VAANI.Tests.Native.Stt.VoiceMic;

public class VoiceMicSettingsRowTests
{
    private sealed class Port : ISettingsPort
    {
        public string Engine = "whisper";
        public readonly List<(string Key, string Value)> Saved = new();
        public int StatusCalls, Rechecks;
        public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
        public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(ShellSettings.Defaults(ProviderNames)));
        public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) =>
            Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(Array.Empty<ProviderDetail>(), null, 0, "", "", "") { SttEngine = Engine }));
        public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) =>
            Task.FromResult(PortResult<SpeechStatus>.Ok(new SpeechStatus(new[] { new EngineStatus("speech_to_text", true, "") }, Array.Empty<string>(), "")));
        public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) { lock (Saved) Saved.Add((key, value)); if (key == SettingKeys.SttEngine) Engine = value; return Task.FromResult(PortResult.Ok()); }
        public Task<PortResult<SttEngineStatus>> GetSttEngineStatusAsync(bool recheck, CancellationToken ct)
        {
            Interlocked.Increment(ref StatusCalls); if (recheck) Interlocked.Increment(ref Rechecks);
            return Task.FromResult(PortResult<SttEngineStatus>.Ok(Engine == "voicemic"
                ? new SttEngineStatus("voicemic", true, "Running (process 4242, model loaded in 120 ms, RAM 151 MB)")
                : new SttEngineStatus("whisper", true, "Whisper on the whole sentence (no live text).")));
        }
    }

    [Fact]
    public void The_engine_row_defaults_to_whisper_saves_voicemic_shows_the_state_and_is_named()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            using var errors = new BindingErrorCollector();
            var port = new Port();
            var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
            vm.LoadAsync().GetAwaiter().GetResult();
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            Assert.True(ViewTestHost.Named<RadioButton>(view, "SttEngineWhisperRadio").IsChecked);
            Assert.False(ViewTestHost.Named<RadioButton>(view, "SttEngineVoiceMicRadio").IsChecked);
            Assert.Empty(port.Saved);                                         // loading never writes
            foreach (var n in new[] { "SttEngineWhisperRadio", "SttEngineVoiceMicRadio", "CheckSttEngineButton", "TestSpeechButton" })
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(ViewTestHost.Named<FrameworkElement>(view, n))), n);
            Assert.Equal(Visibility.Collapsed, ViewTestHost.Named<TextBlock>(view, "SttEngineNote").Visibility);   // the confidence note only for voicemic

            vm.SttEngineVoiceMic = true;
            for (var i = 0; i < 80 && !vm.SttEngineStatusText.Contains("Running", StringComparison.Ordinal); i++) { Thread.Sleep(25); StaTestRunner.Pump(); }
            ViewTestHost.Settle(w);
            Assert.Contains((SettingKeys.SttEngine, "voicemic"), port.Saved);
            Assert.Contains("Running (process 4242", ViewTestHost.Named<TextBlock>(view, "SttEngineStatusLine").Text);
            Assert.Equal(Visibility.Visible, ViewTestHost.Named<TextBlock>(view, "SttEngineNote").Visibility);
            Assert.Contains("70%", ViewTestHost.Named<TextBlock>(view, "SttEngineNote").Text);
            Assert.True(port.Rechecks >= 1);
            Assert.Empty(errors.Messages);

            var png = Path.Combine(Path.GetTempPath(), "vaani-voicemic", "settings-speech-stt-engine-en.png");
            w.Content = null;
            var host = new Border { Background = (Brush)VAANI.Tests.Shell.Theme.ThemeLoader.Load()["Night0Brush"], Child = view };
            host.Measure(new Size(1000, 4800)); host.Arrange(new Rect(0, 0, 1000, 4800)); host.UpdateLayout(); StaTestRunner.Pump(); host.UpdateLayout();
            var r = SelfTestRenderer.WritePng(host, 1000, 4800, png);
            Assert.True(r.ExitCode == 0, r.Message);
            Assert.True(new FileInfo(png).Length > 20_000, "PNG looks blank");
            w.Close();
        });
    }

    [Fact]
    public void Every_new_text_exists_in_all_three_languages()
    {
        foreach (var key in new[] { "settings.stt.engine.title", "settings.stt.engine.whisper", "settings.stt.engine.voicemic", "settings.stt.engine.note",
                     "settings.stt.engine.status.ok", "settings.stt.engine.status.fail", "settings.stt.engine.status.unknown", "settings.stt.engine.check" })
            foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
                Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, lang)), key + " " + lang);
    }
}

public class VoiceMicHealthTests
{
    private static readonly ProbeContext Ctx = new(TimeSpan.FromSeconds(10), ForExport: true);

    [Fact]
    public async Task With_whisper_chosen_nothing_of_voicemic_is_required()
    {
        var probe = new VoiceMicHealthProbe(k => k == "stt.voicemic.python" ? @"C:\nowhere\python.exe" : k == "stt.voicemic.model" ? @"C:\nowhere\shruti.cact" : null,
            importCheck: _ => throw new InvalidOperationException("must not run"), setupResult: () => null, install: () => new VoiceMicInstallState(false, false, false));
        var r = await probe.RunAsync(Ctx, default);
        Assert.Null(r.Error);
        Assert.Equal("voicemic.json", r.EntryName);
        foreach (var id in new[] { "voicemic_python", "voicemic_model", "voicemic_sidecar" })
        {
            var h = r.Health.Single(x => x.Id == id);
            Assert.Equal(HealthStatus.Green, h.Status);
            Assert.Contains("not used", h.Detail);
        }
    }

    [Fact]
    public async Task With_voicemic_chosen_missing_python_and_model_are_red_with_fixes()
    {
        var probe = new VoiceMicHealthProbe(k => k switch { "stt.engine" => "voicemic", "stt.voicemic.python" => @"C:\nowhere\python.exe", "stt.voicemic.model" => @"C:\nowhere\shruti.cact", _ => null },
            setupResult: () => null, install: () => new VoiceMicInstallState(false, false, false));
        var r = await probe.RunAsync(Ctx, default);
        var py = r.Health.Single(x => x.Id == "voicemic_python");
        Assert.Equal(HealthStatus.Red, py.Status); Assert.Equal("health.voicemic_python.fix", py.FixKey);
        var model = r.Health.Single(x => x.Id == "voicemic_model");
        Assert.Equal(HealthStatus.Red, model.Status); Assert.Equal("health.voicemic_model.fix", model.FixKey);
        Assert.Equal("Amber", r.Health.Single(x => x.Id == "voicemic_sidecar").Status.ToString());   // no runtime in this process
    }

    [Fact]
    public async Task Present_files_and_a_working_import_are_green_and_the_json_has_no_text()
    {
        using var t = new TempDir();
        var py = t.File("python.exe"); File.WriteAllBytes(py, new byte[10]);
        var model = t.File("shruti.cact"); File.WriteAllBytes(model, new byte[2 * 1024 * 1024]);
        var script = t.File("server.py"); File.WriteAllText(script, "#");
        var probe = new VoiceMicHealthProbe(k => k switch { "stt.engine" => "voicemic", "stt.voicemic.python" => py, "stt.voicemic.model" => model, "stt.voicemic.script" => script, _ => null },
            importCheck: _ => (true, "voicemic 0.1.0, websockets 17.4"), setupResult: () => null, install: () => new VoiceMicInstallState(false, false, false));
        var r = await probe.RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, r.Health.Single(x => x.Id == "voicemic_python").Status);
        Assert.Contains("voicemic 0.1.0", r.Health.Single(x => x.Id == "voicemic_python").Detail);
        Assert.Equal(HealthStatus.Green, r.Health.Single(x => x.Id == "voicemic_model").Status);
        var json = r.Data.ToJsonString();
        Assert.Contains("\"fixed_confidence\":0.7", json);
    }

    [Fact]
    public async Task A_failing_import_is_red_when_voicemic_is_chosen()
    {
        using var t = new TempDir();
        var py = t.File("python.exe"); File.WriteAllBytes(py, new byte[10]);
        var probe = new VoiceMicHealthProbe(k => k switch { "stt.engine" => "voicemic", "stt.voicemic.python" => py, _ => null },
            importCheck: _ => (false, "ModuleNotFoundError: No module named 'voicemic'"), setupResult: () => null, install: () => new VoiceMicInstallState(false, false, false));
        var r = await probe.RunAsync(Ctx, default);
        var h = r.Health.Single(x => x.Id == "voicemic_python");
        Assert.Equal(HealthStatus.Red, h.Status);
        Assert.Contains("No module named", h.Detail);
    }
}
