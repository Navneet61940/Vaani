using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.Views;

public class ViewLoadTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 9, 30, 0, TimeSpan.Zero);

    private static void FillConversation(MainViewModel vm)
    {
        var turns = vm.Conversation.Turns;
        turns.Add(new TurnViewModel(TurnKind.Reply, "kya haal hai, kal ki meeting ka reminder lagao", null, false, At, isUser: true));
        turns.Add(new TurnViewModel(TurnKind.Reply, "Theek hai. Maine kal subah 10 baje ka reminder laga diya.", null, false, At));
        turns.Add(new TurnViewModel(TurnKind.Act, "Reminder set for tomorrow 10:00", "You said: remind me about tomorrow's meeting", true, At,
            undoToken: "u1", undo: _ => { }));
        turns.Add(new TurnViewModel(TurnKind.Work, "Reading sources for your report", "Standing instruction: weekly research", false, At, workJobId: "j1"));
        turns.Add(new TurnViewModel(TurnKind.Remember, "Your sister's birthday is on 4 March", null, false, At));
    }

    private static void FillWork(MainViewModel vm)
    {
        vm.WorkTray.Rows.Add(new WorkRowViewModel(new WorkJobInfo("j1", "Report on solar tariffs", "reading source 4 of 11", TimeSpan.FromSeconds(75), false, null), _ => { }));
        vm.WorkTray.Rows.Add(new WorkRowViewModel(new WorkJobInfo("j2", "रिपोर्ट तैयार करना", "done", TimeSpan.FromMinutes(3), true, "Report saved with 11 sources"), _ => { }));
    }

    private static void AssertAllNamed(DependencyObject root, string where)
    {
        var missing = ViewTestHost.InteractiveControls(root)
            .Where(c => string.IsNullOrWhiteSpace(AutomationProperties.GetName(c)))
            .Select(ViewTestHost.Describe).ToList();
        Assert.True(missing.Count == 0, where + ": controls without AutomationProperties.Name: " + string.Join("; ", missing));
    }

    private static void AssertNoBindingErrors(BindingErrorCollector c) =>
        Assert.True(c.Messages.Count == 0, "binding errors: " + string.Join(" | ", c.Messages));

    [Fact]
    public void MainWindow_loads_with_named_zones_and_no_binding_errors()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            FillConversation(vm); FillWork(vm);
            var w = new MainWindow { DataContext = vm, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            w.Show(); ViewTestHost.Settle(w);

            foreach (var n in new[] { "PresenceHost", "RailTalk", "RailResearch", "RailScreen", "RailMemory", "RailSettings", "LiveCaption", "LanguageChip", "PulseDot", "FirstRunLayer", "Ribbon", "WorkTray", "ConversationPane", "SettingsPane", "ScreenPane" })
                Assert.NotNull(ViewTestHost.FindAny(w, n));
            Assert.IsType<AvatarHost>(ViewTestHost.FindAny(w, "PresenceHost") is ContentControl cc ? cc.Content : null);
            Assert.Equal(Visibility.Collapsed, ((UIElement)ViewTestHost.FindAny(w, "FirstRunLayer")).Visibility);
            AssertAllNamed(w, "MainWindow/Talk");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void MainWindow_navigation_shows_the_matching_section_and_rail_state()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            var w = new MainWindow { DataContext = vm, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            w.Show(); ViewTestHost.Settle(w);
            UIElement Pane(string n) => (UIElement)ViewTestHost.FindAny(w, n);

            Assert.Equal(Visibility.Visible, Pane("ConversationPane").Visibility);
            Assert.Equal(Visibility.Collapsed, Pane("SettingsPane").Visibility);
            Assert.True(((RadioButton)ViewTestHost.FindAny(w, "RailTalk")).IsChecked);

            var settings = (RadioButton)ViewTestHost.FindAny(w, "RailSettings");
            settings.Command.Execute(settings.CommandParameter); ViewTestHost.Settle(w);
            Assert.Equal("Settings", vm.CurrentSection);
            Assert.Equal(Visibility.Visible, Pane("SettingsPane").Visibility);
            Assert.Equal(Visibility.Collapsed, Pane("ConversationPane").Visibility);
            Assert.True(settings.IsChecked);
            AssertAllNamed(w, "MainWindow/Settings");

            vm.Navigate("Screen"); ViewTestHost.Settle(w);
            Assert.Equal(Visibility.Visible, Pane("ScreenPane").Visibility);
            AssertAllNamed(w, "MainWindow/Screen");

            vm.Navigate("Research"); ViewTestHost.Settle(w);
            Assert.Equal(Visibility.Visible, Pane("ResearchPane").Visibility);
            vm.Navigate("Memory"); ViewTestHost.Settle(w);
            Assert.Equal(Visibility.Visible, Pane("MemoryPane").Visibility);
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void MainWindow_first_run_layer_follows_ShowFirstRun_and_dismisses()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel(firstRun: true);
            var w = new MainWindow { DataContext = vm, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            w.Show(); ViewTestHost.Settle(w);
            var layer = (UIElement)ViewTestHost.FindAny(w, "FirstRunLayer");
            Assert.Equal(Visibility.Visible, layer.Visibility);
            var first = (FirstRunView)ViewTestHost.FindAny(w, "FirstRun");
            var start = ViewTestHost.Named<Button>(first, "StartButton");
            start.Command.Execute(null); ViewTestHost.Settle(w);
            Assert.False(vm.ShowFirstRun);
            Assert.Equal(Visibility.Collapsed, layer.Visibility);
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void FirstRunView_says_openly_that_she_is_an_AI_and_keeps_a_named_dismiss_button()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var view = new FirstRunView();
            var w = ViewTestHost.Show(view, ViewTestHost.NewMainViewModel(true));
            var text = string.Join(" ", ViewTestHost.Descendants<TextBlock>(view).Select(t => t.Text));
            Assert.Contains("AI assistant, not a person", text);
            AssertAllNamed(view, "FirstRunView");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void ConversationView_renders_four_visually_distinct_turn_kinds()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            FillConversation(vm);
            var view = new ConversationView();
            var w = ViewTestHost.Show(view, vm.Conversation);
            var list = ViewTestHost.Named<ItemsControl>(view, "TurnList");

            // index: 0 user reply, 1 reply, 2 act, 3 work, 4 remember
            Visibility V(int i, string n) => ViewTestHost.InItem<UIElement>(list, i, n).Visibility;
            Assert.Equal(Visibility.Visible, V(1, "ReplyCard"));
            Assert.Equal(Visibility.Collapsed, V(1, "ActCard"));
            Assert.Equal(Visibility.Collapsed, V(1, "WorkCard"));
            Assert.Equal(Visibility.Collapsed, V(1, "RememberCard"));

            Assert.Equal(Visibility.Visible, V(2, "ActCard"));
            Assert.Equal(Visibility.Collapsed, V(2, "ReplyCard"));
            Assert.Equal(Visibility.Visible, V(3, "WorkCard"));
            Assert.Equal(Visibility.Collapsed, V(3, "ActCard"));
            Assert.Equal(Visibility.Visible, V(4, "RememberCard"));
            Assert.Equal(Visibility.Collapsed, V(4, "WorkCard"));

            // the user's own line is right-aligned, hers left-aligned
            Assert.Equal(HorizontalAlignment.Right, ViewTestHost.InItem<FrameworkElement>(list, 0, "ReplyCard").HorizontalAlignment);
            Assert.Equal(HorizontalAlignment.Left, ViewTestHost.InItem<FrameworkElement>(list, 1, "ReplyCard").HorizontalAlignment);

            // Act: Undo button and why chip are real controls, why detail opens on toggle
            Assert.Equal(Visibility.Visible, V(2, "UndoButton"));
            var why = ViewTestHost.InItem<ToggleButton>(list, 2, "ActWhy");
            Assert.Equal(Visibility.Visible, why.Visibility);
            Assert.Equal(Visibility.Visible, V(3, "WorkWhy"));
            // Reply and Remember carry no why chip
            Assert.False(vm.Conversation.Turns[1].HasWhy);

            AssertAllNamed(view, "ConversationView");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void ConversationView_input_bar_binds_text_send_and_mic_state()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            var view = new ConversationView();
            var w = ViewTestHost.Show(view, vm.Conversation);
            var input = ViewTestHost.Named<TextBox>(view, "InputBox");
            var send = ViewTestHost.Named<Button>(view, "SendButton");
            var micLabel = ViewTestHost.Named<TextBlock>(view, "MicLabel");

            Assert.False(send.Command.CanExecute(null));
            input.Text = "namaste Vaani";
            Assert.Equal("namaste Vaani", vm.Conversation.InputText);
            Assert.True(send.Command.CanExecute(null));
            Assert.Equal("Mic off", micLabel.Text);
            vm.Mic.StartListening(); ViewTestHost.Settle(w);
            Assert.Equal("Listening...", micLabel.Text);
            vm.Mic.Hear("kal ka mausam"); ViewTestHost.Settle(w);
            Assert.Equal("Heard", micLabel.Text);   // the button shows only the state; the heard words are in the tooltip
            Assert.Contains("kal ka mausam", (string)ViewTestHost.Named<Button>(view, "MicButton").ToolTip);
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void ConversationView_renders_Devanagari_and_Hinglish_text_with_the_Nirmala_chain()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            const string hindi = "नमस्ते, आप कैसे हैं? कल सुबह दस बजे मीटिंग है।";
            const string hinglish = "Kal subah meeting hai, mujhe 9 baje yaad dila dena please";
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, hindi, null, false, At));
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, hinglish, null, false, At));
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Act, hindi, "आपने कहा था", false, At));
            var view = new ConversationView();
            var w = ViewTestHost.Show(view, vm.Conversation);
            var list = ViewTestHost.Named<ItemsControl>(view, "TurnList");
            var boxes = ViewTestHost.Descendants<TextBox>(list).Where(t => t.IsVisible && (t.Text == hindi || t.Text == hinglish)).ToList();
            Assert.Equal(3, boxes.Count);
            foreach (var b in boxes)
            {
                Assert.Contains("Nirmala UI", b.FontFamily.Source);
                Assert.True(b.ActualHeight > 0 && b.ActualWidth > 0);
            }
            // Devanagari needs room for matras: the Hindi box is not clipped to one thin line
            var hi = boxes.First(b => b.Text == hindi);
            Assert.True(hi.ActualHeight >= 15 * 1.2);
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void WorkTrayView_shows_empty_text_then_running_and_finished_rows()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            var view = new WorkTrayView();
            var w = ViewTestHost.Show(view, vm.WorkTray);
            var empty = ViewTestHost.Named<TextBlock>(view, "EmptyText");
            Assert.Equal(Visibility.Visible, empty.Visibility);

            FillWork(vm); ViewTestHost.Settle(w);
            Assert.Equal(Visibility.Collapsed, empty.Visibility);
            var list = ViewTestHost.Named<ItemsControl>(view, "RowsList");
            Assert.Equal(Visibility.Visible, ViewTestHost.InItem<UIElement>(list, 0, "Running").Visibility);
            Assert.Equal(Visibility.Collapsed, ViewTestHost.InItem<UIElement>(list, 0, "Finished").Visibility);
            Assert.Equal(Visibility.Collapsed, ViewTestHost.InItem<UIElement>(list, 1, "Running").Visibility);
            Assert.Equal(Visibility.Visible, ViewTestHost.InItem<UIElement>(list, 1, "Finished").Visibility);

            var stop = ViewTestHost.Descendants<Button>(list).First(b => (b.Content as string) == "Stop");
            Assert.Equal("Stop Report on solar tariffs", AutomationProperties.GetName(stop));
            AssertAllNamed(view, "WorkTrayView");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void RibbonView_always_shows_a_bound_Stop_all_button_and_honest_status_text()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            var view = new RibbonView();
            // ADAPTED (redesign, UX-b): RibbonView binds "Ribbon.*" so its DataContext is the MainViewModel, no longer vm.Ribbon.
            var w = ViewTestHost.Show(view, vm);
            var stop = ViewTestHost.Named<Button>(view, "StopAllButton");
            Assert.Equal("Stop all", AutomationProperties.GetName(stop));
            Assert.Same(vm.Ribbon.StopAllCommand, stop.Command);
            Assert.Equal(Visibility.Visible, stop.Visibility);
            Assert.True(stop.IsVisible);
            // E-STOP sits at the right edge of the ribbon
            var pos = stop.TranslatePoint(new Point(stop.ActualWidth, 0), view);
            Assert.True(view.ActualWidth - pos.X < 40, "Stop all must sit at the right edge");
            Assert.Equal(vm.Ribbon.BrainText, ViewTestHost.Named<TextBlock>(view, "BrainText").Text);
            Assert.Equal(vm.Ribbon.PrivacyText, ViewTestHost.Named<TextBlock>(view, "PrivacyText").Text);
            AssertAllNamed(view, "RibbonView");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void SettingsView_providers_default_off_language_and_level3_bind_and_About_is_honest()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            vm.Settings.Page.ShowAll();   // SU 2026-12-14 redesign: the provider switches live in an Advanced card (Simple view hides it)
            var view = new SettingsView();
            var w = ViewTestHost.Show(view, vm.Settings);
            var list = ViewTestHost.Named<ItemsControl>(view, "ProviderList");
            var toggles = ViewTestHost.Descendants<ToggleButton>(list).Where(t => t is not CheckBox).ToList();
            Assert.Equal(vm.Settings.Providers.Count, toggles.Count);
            Assert.All(toggles, t => Assert.False(t.IsChecked));
            Assert.All(vm.Settings.Providers, p => Assert.False(p.IsOn));
            Assert.All(toggles, t => Assert.StartsWith("Use ", AutomationProperties.GetName(t)));

            var level3 = ViewTestHost.Named<CheckBox>(view, "Level3Box");
            Assert.False(level3.IsChecked);
            level3.IsChecked = true;
            Assert.True(vm.Settings.Level3Enabled);

            var lang = ViewTestHost.Named<ComboBox>(view, "LanguageBox");
            Assert.Equal(3, lang.Items.Count);   // owner 2026-12-13: Hinglish, Hindi, English - no Auto entry
            Assert.Equal(new object[] { UserLanguage.Hinglish, UserLanguage.Hindi, UserLanguage.English }, lang.Items.Cast<object>().ToArray());
            lang.SelectedItem = UserLanguage.Hindi;
            Assert.Equal(UserLanguage.Hindi, vm.Settings.SelectedLanguage);

            Assert.Equal("interim avatar", ViewTestHost.Named<TextBlock>(view, "InterimLabel").Text);
            Assert.Contains("AI", ViewTestHost.Named<TextBox>(view, "AboutBox").Text);
            AssertAllNamed(view, "SettingsView");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void ScreenLensPanel_shows_state_toggles_through_the_command_and_shows_last_explanation()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = ViewTestHost.NewMainViewModel();
            vm.ScreenLensLastExplanation = "The red box is the Save button.";
            var view = new ScreenLensPanel();
            var w = ViewTestHost.Show(view, vm);
            var state = ViewTestHost.Named<TextBlock>(view, "LensState");
            var sw = ViewTestHost.Named<ToggleButton>(view, "LensSwitch");
            Assert.Equal("Screen Lens is off", state.Text);
            sw.Command.Execute(null); ViewTestHost.Settle(w);
            Assert.True(vm.ScreenLensOn);
            Assert.Equal("Screen Lens is on", state.Text);
            Assert.Equal("The red box is the Save button.", ViewTestHost.Named<TextBox>(view, "LastExplanation").Text);
            AssertAllNamed(view, "ScreenLensPanel");
            AssertNoBindingErrors(errors);
            w.Close();
        });
    }

    [Fact]
    public void CtrlK_moves_to_Talk_and_focuses_the_input_box()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            vm.Navigate("Settings");
            var w = new MainWindow { DataContext = vm, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            w.Show(); ViewTestHost.Settle(w);
            Assert.True(MainWindow.FocusInputCommand.CanExecute(null, w));
            MainWindow.FocusInputCommand.Execute(null, w); ViewTestHost.Settle(w);
            Assert.Equal("Talk", vm.CurrentSection);
            var pane = (ConversationView)ViewTestHost.FindAny(w, "ConversationPane");
            var input = ViewTestHost.Named<TextBox>(pane, "InputBox");
            Assert.Same(input, System.Windows.Input.FocusManager.GetFocusedElement(w));
            w.Close();
        });
    }

    [Fact]
    public void Ctrl_period_and_Ctrl_K_key_bindings_are_declared_on_the_window()
    {
        StaTestRunner.Run(() =>
        {
            var w = new MainWindow { DataContext = ViewTestHost.NewMainViewModel() };
            var bindings = w.InputBindings.OfType<System.Windows.Input.KeyBinding>().ToList();
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.K && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
            Assert.Contains(bindings, b => b.Key == System.Windows.Input.Key.OemPeriod && b.Modifiers == System.Windows.Input.ModifierKeys.Control);
        });
    }

    private static string ThisDir([System.Runtime.CompilerServices.CallerFilePath] string path = "") => System.IO.Path.GetDirectoryName(path)!;

    [Fact]
    public void LogoLoader_never_throws_whether_or_not_the_resource_is_compiled_in()
    {
        StaTestRunner.Run(() =>
        {
            var logo = LogoLoader.TryLoad();
            if (logo is not null) Assert.True(logo.Width > 0);
            Assert.NotNull(logo);                                   // the mark is drawn in code (IcoGenerator.RenderMark): no logo file has to ship
        });
    }

    [Fact]
    public void Motion_respects_reduced_motion_and_animates_otherwise()
    {
        StaTestRunner.Run(() =>
        {
            try
            {
                Motion.ReducedOverride = true;
                var still = new System.Windows.Shapes.Ellipse();
                Motion.SetPulseMode(still, PulseMode.Idle);
                Assert.Equal(1.0, still.Opacity);
                Assert.False(still.HasAnimatedProperties);

                Motion.ReducedOverride = false;
                var live = new System.Windows.Shapes.Ellipse();
                Motion.SetPulseMode(live, PulseMode.Idle);
                Assert.True(live.HasAnimatedProperties);
                Motion.SetPulseMode(live, PulseMode.Stopped);          // interrupts and goes flat
                Assert.False(live.HasAnimatedProperties);
                Assert.Equal(0.35, live.Opacity);
                Motion.SetPulseMode(live, PulseMode.Working);
                Assert.True(live.HasAnimatedProperties);
            }
            finally { Motion.ReducedOverride = null; }
        });
    }

    [Fact]
    public void Tab_order_puts_input_before_send_before_mic()
    {
        StaTestRunner.Run(() =>
        {
            var view = new ConversationView();
            var w = ViewTestHost.Show(view, ViewTestHost.NewMainViewModel().Conversation);
            var input = ViewTestHost.Named<TextBox>(view, "InputBox");
            var send = ViewTestHost.Named<Button>(view, "SendButton");
            var mic = ViewTestHost.Named<Button>(view, "MicButton");
            Assert.True(input.TabIndex < send.TabIndex && send.TabIndex < mic.TabIndex);
            w.Close();
        });
    }
}
