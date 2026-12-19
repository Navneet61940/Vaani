// SU 2026-12-14: render-to-PNG self tests of the redesigned Settings and the Skills & Plugins page, in the three UI languages and dark / light.
// The PNGs land in %TEMP%\vaani-settings-2026-12-14 (the reviewed set is copied to docs\ui\settings-2026-12-14). Each test also checks that every
// visible text is localised (no "[key]" placeholder), that the PNG is not blank and stays small.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using VAANI.Core.Skills;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell.Settings;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.SettingsHub;

public class SettingsHubRenderTests
{
    private static MemorySettingsPort RichPort()
    {
        var port = new MemorySettingsPort
        {
            Cap = 20m,
            Speech = new SpeechStatus(new[] { new EngineStatus("speech_to_text", true, ""), new EngineStatus("text_to_speech", true, ""), new EngineStatus("microphone", true, "") },
                new[] { "Kalpana", "Hemant" }, ""),
        };
        port.Terms["OpenAI"] = new ProviderTerms("OpenAI", "gpt-x", 2.5m, 10m);
        return port;
    }

    private static string Lang(UiLanguage l) => l switch { UiLanguage.Hindi => "hi", UiLanguage.Hinglish => "hinglish", _ => "en" };

    private static void AssertLocalised(DependencyObject root)
    {
        var raw = ViewTestHost.Descendants<TextBlock>(root).Where(t => t.IsVisible).Select(t => t.Text).Where(t => t.StartsWith("[", StringComparison.Ordinal) && t.EndsWith("]", StringComparison.Ordinal)).ToList();
        Assert.True(raw.Count == 0, "unlocalised text: " + string.Join(", ", raw));
    }

    private static void AssertPng(string path)
    {
        var len = new FileInfo(path).Length;
        Assert.True(len > 20_000, "PNG looks blank: " + len);
        Assert.True(len <= 300 * 1024, "PNG too big: " + len);
    }

    [Theory]
    [InlineData(UiLanguage.Hinglish, false)]
    [InlineData(UiLanguage.Hinglish, true)]
    [InlineData(UiLanguage.Hindi, false)]
    [InlineData(UiLanguage.Hindi, true)]
    [InlineData(UiLanguage.English, false)]
    [InlineData(UiLanguage.English, true)]
    public void Home_simple_view_renders_in_each_language_dark_and_light(UiLanguage lang, bool light)
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            using var errors = new BindingErrorCollector();
            var vm = Hub.Vm(RichPort());
            vm.IsLightTheme = light;
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            ViewTestHost.Settle(w);
            Assert.Equal(light, view.ShowsLightPalette);
            Assert.True(vm.Page.IsSimple);
            Assert.Equal(UiText.Get("settings.title", lang), ViewTestHost.Named<TextBlock>(view, "PageTitle").Text);
            Assert.True(ViewTestHost.Named<ItemsControl>(view, "StatusChips").IsVisible);
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w, view, 1280, 900, $"settings-home-{Lang(lang)}-{(light ? "light" : "dark")}", light));
            w.Close();
        });
    }

    [Theory]
    [InlineData("brain", UiLanguage.English, false, "settings-brain-advanced-en-dark")]
    [InlineData("listen", UiLanguage.Hinglish, true, "settings-listen-advanced-hinglish-light")]
    [InlineData("look", UiLanguage.Hindi, false, "settings-look-advanced-hi-dark")]
    [InlineData("support", UiLanguage.Hinglish, false, "settings-support-advanced-hinglish-dark")]
    public void A_category_page_in_advanced_view_renders(string category, UiLanguage lang, bool light, string name)
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            using var errors = new BindingErrorCollector();
            var vm = Hub.Vm(RichPort());
            vm.IsLightTheme = light;
            vm.Page.IsSimple = false;
            vm.Page.Navigate(category);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            ViewTestHost.Settle(w);
            Assert.Equal(UiText.Get("hub.cat." + category, lang), ViewTestHost.Named<TextBlock>(view, "PageTitle").Text);
            Assert.True(vm.Page.Entries.Where(e => e.Def.Category == category).All(e => e.IsVisible));
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w, view, 1280, 900, name, light));
            w.Close();
        });
    }

    [Fact]
    public void Search_results_in_hinglish_render_with_the_matching_cards()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            using var errors = new BindingErrorCollector();
            var vm = Hub.Vm(RichPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            ViewTestHost.Named<TextBox>(view, "SearchBox").Text = "awaz";
            ViewTestHost.Settle(w);
            Assert.True(vm.Page.IsSearching);
            Assert.True(vm.Page.E["voice_engine"].IsVisible);
            Assert.Contains(UiText.Get("hub.search.title", UiLanguage.Hinglish), ViewTestHost.Named<TextBlock>(view, "PageTitle").Text);
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w, view, 1280, 900, "settings-search-awaaz-hinglish-dark"));
            w.Close();
        });
    }

    [Fact]
    public void A_change_shows_the_undo_toast_and_the_narrow_window_shows_the_icon_rail()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            using var errors = new BindingErrorCollector();
            var vm = Hub.Vm(RichPort());
            vm.Page.Navigate("listen");
            // a 900 px Vaani window leaves about 680 px for Settings next to the main rail
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 690, 820);
            ViewTestHost.Settle(w);
            Assert.True(view.IsCompact);
            ViewTestHost.Named<CheckBox>(view, "WakeWordSwitch").IsChecked = true;   // like a click: the binding pushes the value (SourceUpdated)
            ViewTestHost.Settle(w);
            Assert.True(vm.Page.ToastVisible);
            Assert.True(ViewTestHost.Named<Border>(view, "Toast").IsVisible);
            Assert.Contains("pehle jaisa", vm.Page.ToastText);
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w, view, 690, 820, "settings-listen-toast-compact-hinglish-dark"));
            w.Close();
        });
    }

    [Theory]
    [InlineData(UiLanguage.English, false, "skills-library-en-dark")]
    [InlineData(UiLanguage.Hinglish, true, "skills-library-hinglish-light")]
    [InlineData(UiLanguage.Hindi, false, "skills-library-hi-dark")]
    public void Skills_page_with_a_big_library_renders(UiLanguage lang, bool light, string name)
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(lang);
            using var errors = new BindingErrorCollector();
            var lib = FakeSkillLibrary.Big();
            lib.SkillPackFolder = @"D:\SkillPacks\skills";
            var vm = Hub.Vm(RichPort(), lib, post: Hub.DispatcherPost());
            vm.IsLightTheme = light;
            Hub.PumpUntil(() => vm.Skills.PackCount == 80);
            vm.Page.Navigate("skills");
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            vm.Skills.Visible[0].IsExpanded = true;
            Hub.PumpUntil(() => vm.Skills.Visible[0].SkillsLoaded);
            ViewTestHost.Settle(w);
            Assert.True(ViewTestHost.Named<SkillsPage>(view, "SkillsPane").IsVisible);
            Assert.True(ViewTestHost.Named<Button>(view, "CopyFromSkillPackButton").IsVisible);
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w, view, 1280, 900, name, light));
            w.Close();
        });
    }

    [Fact]
    public void Skills_page_empty_state_import_results_and_skillpack_picker_render()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            using var errors = new BindingErrorCollector();
            var lib = new FakeSkillLibrary { SkillPackFolder = @"D:\SkillPacks\skills" };
            lib.SkillPackPacks = Enumerable.Range(0, 30).Select(i => FakeSkillLibrary.Pack("skillpack-pack-" + i, 5 + i, source: "skill pack", scripts: i % 3, size: 50_000 + i * 70_000L)).ToList();
            var vm = Hub.Vm(RichPort(), lib, post: Hub.DispatcherPost());
            Hub.PumpUntil(() => vm.Skills.HasSkillPack);
            vm.Page.Navigate("skills");
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 860);
            ViewTestHost.Settle(w);
            Assert.True(ViewTestHost.Named<Border>(view, "SkillsEmptyState").IsVisible);
            AssertLocalised(view);
            AssertPng(Hub.Png(w, view, 1280, 860, "skills-empty-hinglish-dark"));

            var w2 = ViewTestHost.Show(view, vm, 1280, 860);
            var dir = Path.Combine(Path.GetTempPath(), "vaani-hub-zips-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            foreach (var n in new[] { "writing-helper.zip", "excel-magic.zip", "bad-pack.zip", "notes.txt" }) File.WriteAllText(Path.Combine(dir, n), "x");
            var t = vm.Skills.ImportPathsAsync(new[] { Path.Combine(dir, "writing-helper.zip"), Path.Combine(dir, "excel-magic.zip"), Path.Combine(dir, "bad-pack.zip"), Path.Combine(dir, "notes.txt") });
            Hub.PumpUntil(() => t.IsCompleted && vm.Skills.PackCount == 2);
            ViewTestHost.Settle(w2);
            Assert.Equal(4, vm.Skills.Results.Count);
            AssertLocalised(view);
            AssertPng(Hub.Png(w2, view, 1280, 860, "skills-import-results-hinglish-dark"));

            vm.IsLightTheme = true;
            var w3 = ViewTestHost.Show(view, vm, 1280, 860);
            var open = vm.Skills.OpenSkillPackPickerAsync();
            Hub.PumpUntil(() => open.IsCompleted && vm.Skills.SkillPack.HasList);
            ViewTestHost.Settle(w3);
            Assert.True(ViewTestHost.Named<Border>(view, "SkillPackPicker").IsVisible);
            AssertLocalised(view);
            Assert.Empty(errors.Messages);
            AssertPng(Hub.Png(w3, view, 1280, 860, "skills-skillpack-picker-hinglish-light", true));
            w.Close(); w2.Close(); w3.Close();
            try { Directory.Delete(dir, true); } catch (IOException) { }
        });
    }
}
