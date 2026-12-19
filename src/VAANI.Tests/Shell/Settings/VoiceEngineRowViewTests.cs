// Settings > Speech: the "Voice engine: Windows voice / Piper voice" row and "Test voice" (binding-clean, named for screen readers; Piper is offered
// only when it is installed and says plainly when it is not) + a full-height PNG of the page so the row can be looked at.
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.Settings;

public class VoiceEngineRowViewTests
{
    private sealed class Port : ISettingsPort
    {
        private readonly bool _piper;
        public string SavedEngine = "";
        public Port(bool piperInstalled) => _piper = piperInstalled;
        public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
        public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(ShellSettings.Defaults(ProviderNames)));
        public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) =>
            Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(Array.Empty<ProviderDetail>(), null, 0, "", "", "")
            {
                PiperAvailable = _piper,
                PiperUnavailableReason = _piper ? "" : "Piper is not installed: run setup\\Setup-Vaani.ps1 -WithPiperVoice",
            }));
        public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) =>
            Task.FromResult(PortResult<SpeechStatus>.Ok(new SpeechStatus(new[] { new EngineStatus("text_to_speech", true, "") }, new[] { "Microsoft David" }, "")));
        public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
        {
            if (key == SettingKeys.VoiceEngine) SavedEngine = value;
            return Task.FromResult(PortResult.Ok());
        }
        public Task<PortResult<VoiceTestOutcome>> TestVoiceAsync(string line, UserLanguage language, CancellationToken ct) =>
            Task.FromResult(PortResult<VoiceTestOutcome>.Ok(new VoiceTestOutcome("Windows", 76, 4341)));
    }

    [Fact]
    public void Without_Piper_installed_the_row_offers_only_Windows_says_why_and_tests_the_voice()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            using var errors = new BindingErrorCollector();
            var port = new Port(piperInstalled: false);
            var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
            vm.LoadAsync().GetAwaiter().GetResult();
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            Assert.True(ViewTestHost.Named<RadioButton>(view, "VoiceEngineWindowsRadio").IsChecked);
            var piper = ViewTestHost.Named<RadioButton>(view, "VoiceEnginePiperRadio");
            Assert.False(piper.IsChecked);
            Assert.False(piper.IsEnabled);                                   // not installed: not offered
            Assert.True(ViewTestHost.Named<TextBlock>(view, "PiperNotInstalledLine").IsVisible);
            Assert.Contains("not installed", ViewTestHost.Named<TextBlock>(view, "PiperNotInstalledLine").Text);
            foreach (var n in new[] { "VoiceEngineWindowsRadio", "VoiceEnginePiperRadio", "TestVoiceButton" })
                Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(ViewTestHost.Named<FrameworkElement>(view, n))), n);

            vm.TestVoiceAsync().GetAwaiter().GetResult(); ViewTestHost.Settle(w);
            Assert.Contains("First sound after 76 ms", ViewTestHost.Named<TextBlock>(view, "VoiceTestLine").Text);
            Assert.Empty(errors.Messages);

            // the whole page as a PNG (the Speech card is far down: a tall detached host with the theme's night background)
            var png = Path.Combine(Path.GetTempPath(), "vaani-voice", "settings-speech-en.png");
            w.Content = null;
            var host = new Border { Background = (Brush)VAANI.Tests.Shell.Theme.ThemeLoader.Load()["Night0Brush"], Child = view };
            host.Measure(new Size(1000, 4600)); host.Arrange(new Rect(0, 0, 1000, 4600)); host.UpdateLayout(); StaTestRunner.Pump(); host.UpdateLayout();
            var r = SelfTestRenderer.WritePng(host, 1000, 4600, png);
            Assert.True(r.ExitCode == 0, r.Message);
            Assert.True(new FileInfo(png).Length > 20_000, "PNG looks blank");
            w.Close();
        });
    }

    [Fact]
    public void With_Piper_installed_it_can_be_chosen_and_the_choice_is_saved()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            using var errors = new BindingErrorCollector();
            var port = new Port(piperInstalled: true);
            var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
            vm.LoadAsync().GetAwaiter().GetResult();
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            var piper = ViewTestHost.Named<RadioButton>(view, "VoiceEnginePiperRadio");
            Assert.True(piper.IsEnabled);
            Assert.False(ViewTestHost.Named<TextBlock>(view, "PiperNotInstalledLine").IsVisible);
            vm.VoiceEnginePiper = true;
            for (var i = 0; i < 40 && port.SavedEngine == ""; i++) { Thread.Sleep(25); StaTestRunner.Pump(); }
            ViewTestHost.Settle(w);
            Assert.Equal("piper", port.SavedEngine);
            Assert.True(ViewTestHost.Named<RadioButton>(view, "VoiceEnginePiperRadio").IsChecked);
            Assert.Empty(errors.Messages);
            w.Close();
        });
    }
}
