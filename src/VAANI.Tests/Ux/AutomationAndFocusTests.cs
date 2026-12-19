using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>Screen-reader names and keyboard reach for the whole redesigned window, in every section and language.</summary>
public class AutomationAndFocusTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    private static MainWindow OpenWindow(MainViewModel vm, double w = 1280, double h = 800)
    {
        var win = new MainWindow { DataContext = vm, Width = w, Height = h, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        win.Show(); ViewTestHost.Settle(win);
        return win;
    }

    private static void Fill(MainViewModel vm)
    {
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, "kal ka reminder lagao", null, false, At, isUser: true));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, "Theek hai, laga diya.", null, false, At));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Act, "Reminder set", "why", true, At, undoToken: "u1", undo: _ => { }));
        vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Work, "Reading sources", "why", false, At, workJobId: "j1"));
        vm.WorkTray.Rows.Add(new WorkRowViewModel(new VAANI.Shell.Ports.WorkJobInfo("j1", "Report", "reading", TimeSpan.FromSeconds(5), false, null), _ => { }));
    }

    private static bool HasName(Control c)
    {
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(c))) return true;
        if (c is ContentControl { Content: string s } && !string.IsNullOrWhiteSpace(s)) return true;
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetHelpText(c))) return false; // help text is not a name
        return false;
    }

    private static IEnumerable<Control> Interactive(DependencyObject root) =>
        ViewTestHost.Descendants<Control>(root).Where(c =>
            c is Button or ToggleButton or RadioButton or TextBox or CheckBox or ComboBox or Slider
            && c is not RepeatButton && c is not Thumb
            && c is not FrameworkElement { TemplatedParent: Control }   // inner parts of another control's template
            && !(c is TextBox tb && tb.IsReadOnly && !tb.Focusable));

    [Theory]
    [InlineData("Talk", UiLanguage.English)]
    [InlineData("Talk", UiLanguage.Hindi)]
    [InlineData("Research", UiLanguage.English)]
    [InlineData("Screen", UiLanguage.English)]
    [InlineData("Memory", UiLanguage.English)]
    [InlineData("Settings", UiLanguage.English)]
    [InlineData("Settings", UiLanguage.Hindi)]
    public void Every_interactive_control_in_a_section_has_an_accessible_name(string section, UiLanguage lang)
    {
        StaTestRunner.Run(() =>
        {
            UiText.Language = lang;
            var vm = ViewTestHost.NewMainViewModel();
            Fill(vm);
            var win = OpenWindow(vm);
            vm.Navigate(section); ViewTestHost.Settle(win);
            var visible = Interactive(win).Where(c => c.IsVisible).ToList();
            Assert.NotEmpty(visible);
            var unnamed = visible.Where(c => !HasName(c)).Select(ViewTestHost.Describe).ToList();
            Assert.True(unnamed.Count == 0, $"{section}/{lang}: controls without AutomationProperties.Name or text content: " + string.Join("; ", unnamed));
            win.Close();
        }, 90);
    }

    [Fact]
    public void First_run_layer_controls_are_named()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel(firstRun: true);
            var win = OpenWindow(vm);
            var unnamed = Interactive(win).Where(c => c.IsVisible && !HasName(c)).Select(ViewTestHost.Describe).ToList();
            Assert.True(unnamed.Count == 0, "first run: " + string.Join("; ", unnamed));
            win.Close();
        }, 90);
    }

    [Fact]
    public void Named_controls_do_not_all_share_one_name_so_a_screen_reader_can_tell_them_apart()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            var rail = new[] { "RailTalk", "RailResearch", "RailScreen", "RailMemory", "RailSettings" }
                .Select(n => ViewTestHost.FindInTree<RadioButton>(win, n)).ToList();
            Assert.All(rail, r => Assert.NotNull(r));
            var names = rail.Select(r => AutomationProperties.GetName(r!) is { Length: > 0 } n ? n : r!.Content as string).ToList();
            Assert.Equal(names.Count, names.Distinct().Count());
            win.Close();
        }, 90);
    }

    [Theory]
    [InlineData(1280, 800)]
    [InlineData(900, 700)]
    public void Input_box_send_and_mic_are_visible_focusable_tab_stops(double w, double h)
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm, w, h);
            vm.Navigate("Talk"); ViewTestHost.Settle(win);
            var input = ViewTestHost.FindInTree<TextBox>(win, "InputBox") ?? throw new InvalidOperationException("InputBox not found");
            var send = ViewTestHost.FindInTree<Button>(win, "SendButton") ?? throw new InvalidOperationException("SendButton not found");
            var mic = ViewTestHost.FindInTree<Button>(win, "MicButton") ?? throw new InvalidOperationException("MicButton not found");
            foreach (var c in new Control[] { input, send, mic })
            {
                Assert.True(c.IsVisible, c.Name + " visible"); Assert.True(c.Focusable, c.Name + " focusable"); Assert.True(c.IsTabStop, c.Name + " tab stop");
                Assert.True(c.ActualWidth >= 24 && c.ActualHeight >= 24, c.Name + " hit target >= 24 px");
            }
            // Tab-order reachability: every ancestor lets Tab in (TabNavigation not None) and the control is a live tab stop.
            foreach (var c in new Control[] { input, send, mic })
                for (DependencyObject? p = System.Windows.Media.VisualTreeHelper.GetParent(c); p is not null; p = System.Windows.Media.VisualTreeHelper.GetParent(p))
                    if (p is UIElement pe)
                    {
                        Assert.NotEqual(KeyboardNavigationMode.None, KeyboardNavigation.GetTabNavigation(pe));
                        Assert.True(pe.IsEnabled, c.Name + " sits under a disabled " + p.GetType().Name);
                    }
            win.Close();
        }, 90);
    }

    [Fact]
    public void Input_box_comes_first_in_the_tab_order_inside_its_own_container()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            var input = ViewTestHost.FindInTree<TextBox>(win, "InputBox")!;
            var send = ViewTestHost.FindInTree<Button>(win, "SendButton")!;
            var mic = ViewTestHost.FindInTree<Button>(win, "MicButton")!;
            // The user types, then sends; the mic is an alternative. TabIndex only orders siblings of one container, so compare when they share one.
            if (VisualTreeHelperParent(input) == VisualTreeHelperParent(send))
                Assert.True(KeyboardNavigation.GetTabIndex(input) < KeyboardNavigation.GetTabIndex(send));
            if (VisualTreeHelperParent(input) == VisualTreeHelperParent(mic))
                Assert.True(KeyboardNavigation.GetTabIndex(input) < KeyboardNavigation.GetTabIndex(mic));
            win.Close();
        }, 90);

        static DependencyObject? VisualTreeHelperParent(DependencyObject d) => System.Windows.Media.VisualTreeHelper.GetParent(d);
    }

    [Fact]
    public void Every_tab_stop_control_shows_a_focus_indicator()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            var bad = Interactive(win).Where(c => c.IsVisible && c.IsTabStop && c.FocusVisualStyle is null
                    && c is not TextBox && c is not ComboBox)  // text boxes and combos show focus inside their own template (border/ring)
                .Select(ViewTestHost.Describe).ToList();
            Assert.True(bad.Count == 0, "no focus visual: " + string.Join("; ", bad));
            win.Close();
        }, 90);
    }
}
