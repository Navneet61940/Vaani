// SU 2026-12-14: the redesigned Settings view - every interactive control has a UI Automation id and name (a visual-tree walk that also covers
// the cards' tip / reset buttons and the Skills page), the rail works through UIA "Select", Simple / Advanced and search hide cards, the colours
// switch live, real control edits show the undo toast, and large skill libraries virtualise.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.SettingsHub;

public class SettingsHubViewTests
{
    /// <summary>Interactive controls a person or a screen reader can reach (template parts of a ComboBox / ScrollBar / TextBox are the control itself).</summary>
    private static IEnumerable<Control> Reachable(DependencyObject root) =>
        ViewTestHost.Descendants<Control>(root).Where(c =>
            c is ButtonBase or TextBox or PasswordBox or ComboBox or Selector
            && c is not (RepeatButton or Thumb or ScrollBar)
            && c.IsVisible
            && !(c is FrameworkElement { TemplatedParent: ComboBox or ScrollBar or TextBoxBase or ScrollViewer or PasswordBox }));

    private static void AssertAutomation(FrameworkElement root, string where)
    {
        var missing = new List<string>();
        foreach (var c in Reachable(root))
        {
            var peer = UIElementAutomationPeer.CreatePeerForElement(c);
            var id = peer?.GetAutomationId() ?? "";
            var name = peer?.GetName() ?? "";
            if (string.IsNullOrWhiteSpace(id) || string.IsNullOrWhiteSpace(name)) missing.Add($"{c.GetType().Name} id='{id}' name='{name}'");
        }
        Assert.True(missing.Count == 0, where + ": controls without an AutomationId or a name: " + string.Join("; ", missing.Distinct()));
    }

    [Fact]
    public void Every_interactive_control_of_every_settings_card_has_an_automation_id_and_a_name()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            var vm = Hub.Vm(new DictSettingsPort());
            vm.Page.ShowAll();
            foreach (var e in vm.Page.Entries) e.TipOpen = true;
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            // the page is taller than the window: lay the whole list out so every card is realised
            view.Height = 9000; ViewTestHost.Settle(w);
            Assert.True(Reachable(view).Count() > 60);
            AssertAutomation(view, "Settings (all cards)");
            w.Close();
        });
    }

    [Fact]
    public void Every_interactive_control_of_the_skills_page_and_the_skillpack_picker_has_an_automation_id_and_a_name()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            var lib = FakeSkillLibrary.Big(6, 4); lib.SkillPackFolder = @"D:\N\skills"; lib.SkillPackPacks = new() { FakeSkillLibrary.Pack("canva"), FakeSkillLibrary.Pack("docx") };
            var vm = Hub.Vm(new DictSettingsPort(), lib, post: Hub.DispatcherPost());
            Hub.PumpUntil(() => vm.Skills.PackCount == 6 && vm.Skills.HasSkillPack);
            vm.Page.Navigate("skills");
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 2400);
            vm.Skills.Visible[0].IsExpanded = true; vm.Skills.Visible[1].ConfirmingRemove = true;
            Hub.PumpUntil(() => vm.Skills.Visible[0].SkillsLoaded);
            ViewTestHost.Settle(w);
            AssertAutomation(view, "Skills page");
            var open = vm.Skills.OpenSkillPackPickerAsync();
            Hub.PumpUntil(() => open.IsCompleted && vm.Skills.SkillPack.HasList);
            ViewTestHost.Settle(w);
            AssertAutomation(ViewTestHost.Named<Border>(view, "SkillPackPicker"), "SkillPack picker");
            w.Close();
        });
    }

    [Fact]
    public void The_category_rail_navigates_through_UI_Automation_Select()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            var item = ViewTestHost.Descendants<RadioButton>(ViewTestHost.Named<ItemsControl>(view, "CategoryList")).First(r => AutomationProperties.GetAutomationId(r) == "SettingsCategory_listen");
            var peer = (RadioButtonAutomationPeer)UIElementAutomationPeer.CreatePeerForElement(item);
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            ViewTestHost.Settle(w);
            Assert.Equal("listen", vm.Page.Category);
            Assert.True(vm.Page.E["mic"].IsVisible);
            Assert.False(vm.Page.E["reply_language"].IsVisible);
            vm.Page.Navigate("brain");                              // and the rail follows the model
            ViewTestHost.Settle(w);
            Assert.False(item.IsChecked);
            Assert.Equal(SettingsCatalog.Categories.Count, ViewTestHost.Descendants<RadioButton>(ViewTestHost.Named<ItemsControl>(view, "CategoryList")).Count());
            w.Close();
        });
    }

    [Fact]
    public void Every_catalogue_card_is_on_the_page_and_simple_view_collapses_the_advanced_ones()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            var cards = ViewTestHost.Descendants<SettingCard>(view).ToList();
            Assert.Equal(SettingsCatalog.Settings.Select(s => s.Id).OrderBy(x => x), cards.Select(c => c.Entry!.Id).OrderBy(x => x));
            Assert.All(cards, c => Assert.Equal("SettingCard_" + c.Entry!.Id, AutomationProperties.GetAutomationId(c)));
            Assert.All(cards, c => Assert.Equal(c.Entry!.Def.Simple ? Visibility.Visible : Visibility.Collapsed, c.Visibility));
            ViewTestHost.Named<RadioButton>(view, "AdvancedViewRadio").IsChecked = true;
            ViewTestHost.Settle(w);
            Assert.False(vm.Page.IsSimple);
            Assert.All(cards, c => Assert.Equal(Visibility.Visible, c.Visibility));
            w.Close();
        });
    }

    [Fact]
    public void Typing_in_the_search_box_filters_the_cards_and_escape_clears_it()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            var box = ViewTestHost.Named<TextBox>(view, "SearchBox");
            box.Text = "माइक";
            ViewTestHost.Settle(w);
            var visible = ViewTestHost.Descendants<SettingCard>(view).Where(c => c.Visibility == Visibility.Visible).Select(c => c.Entry!.Id).ToList();
            Assert.Contains("mic", visible);
            Assert.DoesNotContain("theme", visible);
            Assert.True(ViewTestHost.Named<Button>(view, "ClearSearchButton").IsVisible);
            ViewTestHost.Named<Button>(view, "ClearSearchButton").Command.Execute(null);
            ViewTestHost.Settle(w);
            Assert.Equal("", box.Text);
            w.Close();
        });
    }

    [Fact]
    public void Choosing_in_a_drop_down_shows_the_undo_toast_and_undo_puts_the_drop_down_back()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            var port = new DictSettingsPort();
            var vm = Hub.Vm(port);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            var box = ViewTestHost.Named<ComboBox>(view, "LanguageBox");
            box.SelectedItem = VAANI.Shell.Ports.UserLanguage.English;
            ViewTestHost.Settle(w);
            Assert.True(vm.Page.ToastVisible);
            Assert.True(ViewTestHost.Named<Button>(view, "ToastUndoButton").IsVisible);
            ViewTestHost.Named<Button>(view, "ToastUndoButton").Command.Execute(null);
            ViewTestHost.Settle(w);
            Assert.Equal(VAANI.Shell.Ports.UserLanguage.Hinglish, box.SelectedItem);
            Assert.Equal("hinglish", port.Store[VAANI.Shell.Ports.SettingKeys.ReplyLanguage]);
            w.Close();
        });
    }

    [Fact]
    public void A_choice_the_program_makes_on_a_radio_group_shows_no_toast()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            vm.VoiceEngineWindows = true;                    // e.g. Vaani changed it: the group unchecks the other radio by itself
            ViewTestHost.Settle(w);
            Assert.True(ViewTestHost.Named<RadioButton>(view, "VoiceEngineWindowsRadio").IsChecked);
            Assert.False(vm.Page.ToastVisible);
            ViewTestHost.Named<RadioButton>(view, "VoiceEnginePiperRadio").IsChecked = true;   // a person's choice
            ViewTestHost.Settle(w);
            Assert.True(vm.Page.ToastVisible);
            w.Close();
        });
    }

    [Fact]
    public void The_colours_switch_live_between_dark_and_light()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            Assert.False(view.ShowsLightPalette);
            var page = ViewTestHost.Named<Border>(view, "PageRoot");
            var dark = ((System.Windows.Media.SolidColorBrush)page.Background).Color;
            ViewTestHost.Named<RadioButton>(view, "ThemeLightRadio").IsChecked = true;
            ViewTestHost.Settle(w);
            Assert.True(vm.IsLightTheme);
            Assert.True(view.ShowsLightPalette);
            Assert.NotEqual(dark, ((System.Windows.Media.SolidColorBrush)page.Background).Color);
            Assert.Equal((System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString(SettingsPalette.Light["St.Page"]), ((System.Windows.Media.SolidColorBrush)page.Background).Color);
            w.Close();
        });
    }

    [Fact]
    public void A_narrow_settings_area_shows_the_icon_only_rail_and_a_wide_one_the_labels()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort());
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 700, 800);
            Assert.True(view.IsCompact);
            Assert.Equal(Visibility.Collapsed, ViewTestHost.Named<TextBlock>(view, "RailTitle").Visibility);
            w.Width = 1300; ViewTestHost.Settle(w);
            Assert.False(view.IsCompact);
            Assert.Equal(Visibility.Visible, ViewTestHost.Named<TextBlock>(view, "RailTitle").Visibility);
            w.Close();
        });
    }

    [Fact]
    public void The_changed_by_Vaani_note_appears_on_the_card()
    {
        StaTestRunner.Run(() =>
        {
            var port = new DictSettingsPort();
            var vm = Hub.Vm(port);
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            port.Store[VAANI.Shell.Ports.SettingKeys.WakeWordRequired] = "on";
            var t = vm.RefreshFromStoreAsync();
            Hub.PumpUntil(() => t.IsCompleted);
            ViewTestHost.Settle(w);
            Assert.True(vm.Page.E["wake_word"].ChangedByVaani);
            var card = ViewTestHost.Descendants<SettingCard>(view).Single(c => c.Entry!.Id == "wake_word");
            Assert.Contains(ViewTestHost.Descendants<TextBlock>(card), tb => tb.IsVisible && tb.Text == UiText.Get("hub.changedByVaani"));
            Assert.True(ViewTestHost.Named<CheckBox>(view, "WakeWordSwitch").IsChecked);
            w.Close();
        });
    }

    [Fact]
    public void A_library_of_80_packs_and_1500_skills_realises_only_what_is_on_screen()
    {
        StaTestRunner.Run(() =>
        {
            var lib = FakeSkillLibrary.Big(80, 19);
            lib.SkillMap["adobe"] = Enumerable.Range(0, 1500).Select(i => new VAANI.Core.Skills.SkillInfo("adobe/" + i, "adobe", "Skill " + i, "d", true, false)).ToList();
            var vm = Hub.Vm(new DictSettingsPort(), lib, post: Hub.DispatcherPost());
            Hub.PumpUntil(() => vm.Skills.PackCount == 80);
            vm.Page.Navigate("skills");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            var packList = ViewTestHost.Named<ItemsControl>(view, "PackList");
            Assert.Equal(80, packList.Items.Count);
            var realisedPacks = Enumerable.Range(0, 80).Count(i => packList.ItemContainerGenerator.ContainerFromIndex(i) is not null);
            Assert.True(realisedPacks < 20, "realised pack cards: " + realisedPacks);
            var adobe = vm.Skills.Visible.First(p => p.Id == "adobe");
            adobe.IsExpanded = true;
            Hub.PumpUntil(() => adobe.SkillsLoaded);
            ViewTestHost.Settle(w);
            sw.Stop();
            Assert.Equal(1500, adobe.SkillItems.Count);
            var skillList = ViewTestHost.Descendants<ItemsControl>(packList).First(i => i.Name == "SkillList" && i.Items.Count == 1500);
            var realisedSkills = Enumerable.Range(0, 1500).Count(i => skillList.ItemContainerGenerator.ContainerFromIndex(i) is not null);
            Assert.True(realisedSkills < 60, "realised skill rows: " + realisedSkills);
            Assert.True(sw.ElapsedMilliseconds < 8000, "opening took " + sw.ElapsedMilliseconds + " ms");
            w.Close();
        });
    }

    [Fact]
    public void The_skills_page_hides_the_settings_search_and_the_simple_switch()
    {
        StaTestRunner.Run(() =>
        {
            var vm = Hub.Vm(new DictSettingsPort(), new FakeSkillLibrary(), post: Hub.DispatcherPost());
            vm.Page.Navigate("skills");
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 900);
            Assert.False(ViewTestHost.Named<Grid>(view, "SearchRow").IsVisible);
            Assert.False(ViewTestHost.Named<StackPanel>(view, "ViewModeSwitch").IsVisible);
            Assert.False(ViewTestHost.Named<ScrollViewer>(view, "PageScroll").IsVisible);
            Assert.True(ViewTestHost.Named<SkillsPage>(view, "SkillsPane").IsVisible);
            w.Close();
        });
    }

    [Fact]
    public void The_logo_is_the_Vaani_brand_logo()
    {
        StaTestRunner.Run(() =>
        {
            var view = new SettingsView(); var w = ViewTestHost.Show(view, Hub.Vm(new DictSettingsPort()), 1280, 900);
            Assert.NotNull(ViewTestHost.Named<Image>(view, "LogoImage").Source);
            Assert.Equal("Vaani logo", AutomationProperties.GetName(ViewTestHost.Named<Image>(view, "LogoImage")));
            w.Close();
        });
    }
}
