// Owner acceptance run1 (2026-12-14): the rail items are RadioButtons with Command=NavigateCommand. UI Automation "Select" (SelectionItemPattern, what
// the acceptance harness and screen readers use) only CHECKS a RadioButton and never runs its Command, so Settings could not be opened. Navigation now
// also happens on Checked; a mouse click still navigates once, programmatic navigation still checks the right item. Plus the AutomationIds that the
// run1 UIA tree showed as empty (the main window, the presence surface, the work-tray scroller).
using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Ux;

public class RailNavigationTests
{
    private static MainWindow OpenWindow(MainViewModel vm)
    {
        var win = new MainWindow { DataContext = vm, Width = 1280, Height = 800, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        win.Show(); ViewTestHost.Settle(win);
        return win;
    }

    private static RadioButton Item(Window win, string name) => ViewTestHost.FindInTree<RadioButton>(win, name) ?? throw new InvalidOperationException(name + " not found");

    [Theory]
    [InlineData("RailSettings", "Settings")]
    [InlineData("RailResearch", "Research")]
    [InlineData("RailScreen", "Screen")]
    [InlineData("RailMemory", "Memory")]
    public void UIA_Select_on_a_rail_item_opens_its_section(string item, string section)
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            Assert.Equal("Talk", vm.CurrentSection);
            var peer = UIElementAutomationPeer.CreatePeerForElement(Item(win, item));
            var select = (ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem);
            select.Select();
            ViewTestHost.Settle(win);
            Assert.Equal(section, vm.CurrentSection);
            Assert.True(Item(win, item).IsChecked);
            win.Close();
        }, 90);
    }

    [Fact]
    public void UIA_Select_back_on_Talk_returns_to_the_conversation()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            vm.Navigate("Settings"); ViewTestHost.Settle(win);
            Assert.True(Item(win, "RailSettings").IsChecked);
            var peer = UIElementAutomationPeer.CreatePeerForElement(Item(win, "RailTalk"));
            ((ISelectionItemProvider)peer.GetPattern(PatternInterface.SelectionItem)).Select();
            ViewTestHost.Settle(win);
            Assert.Equal("Talk", vm.CurrentSection);
            Assert.False(Item(win, "RailSettings").IsChecked);
            win.Close();
        }, 90);
    }

    [Fact]
    public void The_command_path_of_a_mouse_click_still_navigates_and_programmatic_navigation_checks_the_item()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            var changes = 0;
            vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.CurrentSection)) changes++; };
            vm.NavigateCommand.Execute("Memory"); ViewTestHost.Settle(win);
            Assert.Equal("Memory", vm.CurrentSection);
            Assert.True(Item(win, "RailMemory").IsChecked);
            Assert.Equal(1, changes);                                  // the Checked handler saw the section was current: no second navigation
            vm.Navigate("Screen"); ViewTestHost.Settle(win);
            Assert.True(Item(win, "RailScreen").IsChecked);
            Assert.Equal(2, changes);
            win.Close();
        }, 90);
    }

    [Fact]
    public void NavigateOnChecked_ignores_an_unchecked_item_an_item_without_a_command_and_the_current_section()
    {
        StaTestRunner.Run(() =>
        {
            Assert.False(RailView.NavigateOnChecked(null));
            Assert.False(RailView.NavigateOnChecked(new RadioButton { IsChecked = false }));
            Assert.False(RailView.NavigateOnChecked(new RadioButton { IsChecked = true }));
            var vm = ViewTestHost.NewMainViewModel();
            var current = new RadioButton { IsChecked = true, Command = vm.NavigateCommand, CommandParameter = vm.CurrentSection, DataContext = vm };
            Assert.False(RailView.NavigateOnChecked(current));
            var other = new RadioButton { IsChecked = true, Command = vm.NavigateCommand, CommandParameter = "Settings", DataContext = vm };
            Assert.True(RailView.NavigateOnChecked(other));
            Assert.Equal("Settings", vm.CurrentSection);
        }, 60);
    }

    [Fact]
    public void The_main_window_the_presence_and_the_rail_have_automation_ids()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = OpenWindow(vm);
            Assert.Equal("VaaniMainWindow", AutomationProperties.GetAutomationId(win));
            foreach (var n in new[] { "RailTalk", "RailResearch", "RailScreen", "RailMemory", "RailSettings" })
                Assert.Equal(n, UIElementAutomationPeer.CreatePeerForElement(Item(win, n)).GetAutomationId());
            var presence = ViewTestHost.Descendants<FrameworkElement>(win).FirstOrDefault(e => e is VAANI.Shell.Presence.RenderedAvatarSurface or VAANI.Shell.Presence.AvatarHost);
            if (presence is not null) Assert.Equal("PresenceSurface", AutomationProperties.GetAutomationId(presence));
            win.Close();
        }, 90);
    }
}
