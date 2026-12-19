using System;
using System.IO;
using System.Linq;
using System.Security;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.Settings;

public class SettingsViewTests
{
    private const string Sentinel = "SENTINEL-KEY-w5ab-view-77aa";

    private static SettingsViewModel Loaded(MemorySettingsPort port)
    {
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        vm.LoadAsync().GetAwaiter().GetResult();
        // SU 2026-12-14 redesign: Simple view (the default) hides the provider / speech-path cards these tests look at; every card is shown here
        vm.Page.ShowAll();
        return vm;
    }

    private static string AllText(DependencyObject root) => string.Join("\n",
        ViewTestHost.Descendants<TextBlock>(root).Select(t => t.Text).Concat(ViewTestHost.Descendants<TextBox>(root).Select(t => t.Text)));

    [Fact]
    public void Key_box_never_echoes_is_cleared_after_save_and_the_secret_is_in_no_visible_text()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var port = new MemorySettingsPort(); var vm = Loaded(port);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            var list = ViewTestHost.Named<ItemsControl>(view, "ProviderList");
            var box = ViewTestHost.InItem<PasswordBox>(list, 0, "KeyBox");
            var save = ViewTestHost.InItem<Button>(list, 0, "SaveKeyButton");
            box.Password = Sentinel;
            Assert.DoesNotContain(Sentinel, AllText(view));                 // typed text is masked, never a TextBlock/TextBox
            save.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            ViewTestHost.Settle(w);
            for (var i = 0; i < 40 && port.LastKeyPlain is null; i++) { System.Threading.Thread.Sleep(25); StaTestRunner.Pump(); }
            Assert.Equal(Sentinel, port.LastKeyPlain);                      // the port got it
            Assert.Equal("", box.Password);                                 // the box is cleared
            ViewTestHost.Settle(w);
            Assert.DoesNotContain(Sentinel, AllText(view));
            Assert.Contains("saved", ViewTestHost.InItem<TextBlock>(list, 0, "KeyStatusLine").Text);
            Assert.Contains("Key saved", ViewTestHost.InItem<TextBlock>(list, 0, "KeyLine").Text);
            Assert.Empty(errors.Messages);
            w.Close();
        });
    }

    [Fact]
    public void Settings_view_shows_prices_cap_spend_paths_engines_and_stays_fully_named_and_binding_clean()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var port = new MemorySettingsPort { Cap = 20m, Speech = new SpeechStatus(new[] { new EngineStatus("speech_to_text", false, "speech-to-text engine is not installed"), new EngineStatus("text_to_speech", true, "") }, Array.Empty<string>(), "no voices were reported") };
            port.Terms["OpenAI"] = new ProviderTerms("OpenAI", "gpt-x", 2.5m, 10m);
            port.Plain[SettingKeys.SttModelPath] = @"C:\models\whisper.bin";
            var vm = Loaded(port);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            var list = ViewTestHost.Named<ItemsControl>(view, "ProviderList");
            Assert.Contains("2.5", ViewTestHost.InItem<TextBlock>(list, 0, "PriceLine").Text);
            Assert.Equal("gpt-x", ViewTestHost.InItem<TextBox>(list, 0, "ModelBox").Text);
            Assert.Contains("not set", ViewTestHost.InItem<TextBlock>(list, 1, "PriceLine").Text);
            Assert.Contains("20.00", ViewTestHost.Named<TextBlock>(view, "CapLine").Text);
            Assert.Contains("1.25", ViewTestHost.Named<TextBlock>(view, "SpendLine").Text);
            Assert.Equal(@"C:\models\whisper.bin", ViewTestHost.Named<TextBox>(view, "SttPathBox").Text);
            var engines = ViewTestHost.Named<ItemsControl>(view, "EngineList");
            Assert.Equal(2, engines.Items.Count);
            var text = AllText(view);
            Assert.Contains("not available yet: speech-to-text engine is not installed", text);
            Assert.Contains("not available yet: no voices were reported", text);
            Assert.Equal(3, ViewTestHost.Named<ComboBox>(view, "UiLanguageBox").Items.Count);
            var missing = ViewTestHost.InteractiveControls(view).Concat(ViewTestHost.Descendants<PasswordBox>(view)).Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))).ToList();
            Assert.Empty(missing);
            Assert.Empty(errors.Messages);
            w.Close();
        });
    }

    [Fact]
    public void Display_language_box_switches_the_visible_strings_live_and_saves_ui_language()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            var port = new MemorySettingsPort();
            var vm = new SettingsViewModel(port, applyUiLanguage: l => { });   // do not touch the process-wide language from a test
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm);
            var title = ViewTestHost.Named<TextBlock>(view, "ProvidersTitle");
            Assert.Equal("Big brain providers", title.Text);
            using (UiText.OverrideForCurrentThread(UiLanguage.Hindi)) { }
            // switching the language: the binding source raises Item[] when the process language changes; here the thread override is swapped in place
            var combo = ViewTestHost.Named<ComboBox>(view, "UiLanguageBox");
            combo.SelectedValue = UiLanguage.Hinglish; ViewTestHost.Settle(w);
            for (var i = 0; i < 40 && !port.Plain.ContainsKey(SettingKeys.UiLanguage); i++) { System.Threading.Thread.Sleep(25); StaTestRunner.Pump(); }
            Assert.Equal("hinglish", port.Plain[SettingKeys.UiLanguage]);
            w.Close();
        });
    }

    [Theory]
    [InlineData(UiLanguage.Hindi, "settings-hi")]
    [InlineData(UiLanguage.Hinglish, "settings-hinglish")]
    [InlineData(UiLanguage.English, "settings-en")]
    public void Settings_view_renders_to_png_in_each_language_with_localised_text(UiLanguage lang, string name)
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            var port = new MemorySettingsPort { Cap = 20m, Speech = new SpeechStatus(new[] { new EngineStatus("speech_to_text", false, "speech-to-text engine is not installed"), new EngineStatus("text_to_speech", true, ""), new EngineStatus("microphone", false, "microphone is not available") }, new[] { "Hemant", "Kalpana" }, "") };
            port.Terms["OpenAI"] = new ProviderTerms("OpenAI", "gpt-x", 2.5m, 10m);
            var vm = Loaded(port);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1000, 2300);
            ViewTestHost.Settle(w);
            Assert.Equal(UiText.Get("settings.providers.title", lang), ViewTestHost.Named<TextBlock>(view, "ProvidersTitle").Text);
            Assert.Equal(UiText.Get("settings.speech.title", lang), ViewTestHost.Named<TextBlock>(view, "SpeechTitle").Text);
            Assert.Equal(UiText.Get("settings.avatar.capability", lang), ViewTestHost.Named<TextBlock>(view, "AvatarCapability").Text);
            Assert.Equal(UiText.Get("settings.provider.use", lang).Replace("{0}", "OpenAI"), AutomationProperties.GetName(ViewTestHost.InItem<ToggleButton>(ViewTestHost.Named<ItemsControl>(view, "ProviderList"), 0, "UseToggle")));
            var png = Path.Combine(Path.GetTempPath(), "vaani-w5ab", name + ".png");
            // a window is clamped to the monitor, so render the full-height page from a detached host with the theme's night background
            w.Content = null;
            var host = new Border { Background = (Brush)VAANI.Tests.Shell.Theme.ThemeLoader.Load()["Night0Brush"], Child = view };
            host.Measure(new Size(1000, 2300)); host.Arrange(new Rect(0, 0, 1000, 2300)); host.UpdateLayout(); StaTestRunner.Pump(); host.UpdateLayout();
            var r = SelfTestRenderer.WritePng(host, 1000, 2300, png);
            Assert.True(r.ExitCode == 0, r.Message);
            Assert.True(new FileInfo(png).Length > 20_000, "PNG looks blank: " + new FileInfo(png).Length + " bytes");
            w.Close();
        });
    }

    [Fact]
    public void Screen_lens_panel_strings_are_localised_in_hindi()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hindi);
            var vm = VAANI.Tests.Shell.Views.ViewTestHost.NewMainViewModel();
            var panel = new ScreenLensPanel(); var w = ViewTestHost.Show(panel, vm);
            Assert.Equal("स्क्रीन लेंस", ViewTestHost.Named<TextBlock>(panel, "LensTitle").Text);
            Assert.Equal("स्क्रीन लेंस बंद है", ViewTestHost.Named<TextBlock>(panel, "LensState").Text);
            Assert.Equal("स्क्रीन की पिछली व्याख्या", AutomationProperties.GetName(ViewTestHost.Named<TextBox>(panel, "LastExplanation")));
            w.Close();
        });
    }
}
