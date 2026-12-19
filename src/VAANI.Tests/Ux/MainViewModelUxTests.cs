using System;
using System.Linq;
using VAANI.Shell;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>Rail collapse, work drawer and LatestReply semantics of MainViewModel, as documented on the properties themselves.</summary>
public class MainViewModelUxTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 13, 9, 0, 0, TimeSpan.Zero);

    private static (MainViewModel vm, FakeWork work) Make()
    {
        var work = new FakeWork();
        var vm = ShellComposition.Create(new FakeConversation(), work, new FakeStatus(), new FakeVoice(), new FakeSettings(), new FakeAvatarHost { IsRendererAttached = true });
        return (vm, work);
    }

    private static WorkJobInfo Job(string id, bool done = false) => new(id, "title " + id, done ? "done" : "reading", TimeSpan.FromSeconds(5), done, done ? "saved" : null);

    // ---- rail ----
    [Fact]
    public void Rail_starts_expanded_and_the_command_toggles_it_both_ways()
    {
        var (vm, _) = Make();
        Assert.False(vm.IsRailCollapsed);
        vm.ToggleRailCommand.Execute(null); Assert.True(vm.IsRailCollapsed);
        vm.ToggleRailCommand.Execute(null); Assert.False(vm.IsRailCollapsed);
    }

    [Fact]
    public void Rail_collapse_raises_property_changed_and_keeps_the_current_section()
    {
        var (vm, _) = Make();
        vm.Navigate("Memory");
        var raised = new System.Collections.Generic.List<string?>();
        vm.PropertyChanged += (_, e) => raised.Add(e.PropertyName);
        vm.ToggleRailCommand.Execute(null);
        Assert.Contains(nameof(MainViewModel.IsRailCollapsed), raised);
        Assert.Equal("Memory", vm.CurrentSection);
        vm.IsRailCollapsed = true; // the layout may collapse it at narrow widths by setting the property
        Assert.True(vm.IsRailCollapsed);
    }

    // ---- work drawer ----
    [Fact]
    public void Drawer_is_closed_with_no_work_and_the_badge_is_zero()
    {
        var (vm, _) = Make();
        Assert.False(vm.IsWorkDrawerOpen); Assert.False(vm.IsWorkDrawerPinned); Assert.Equal(0, vm.RunningWorkCount);
    }

    [Fact]
    public void A_running_job_opens_the_drawer_and_counts_on_the_badge()
    {
        var (vm, _) = Make();
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1"), _ => { }));
        Assert.True(vm.IsWorkDrawerOpen);
        Assert.False(vm.IsWorkDrawerPinned);
        Assert.Equal(1, vm.RunningWorkCount);
    }

    [Fact]
    public void Finished_rows_alone_never_open_the_drawer()
    {
        var (vm, _) = Make();
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1", done: true), _ => { }));
        Assert.False(vm.IsWorkDrawerOpen);
        Assert.Equal(0, vm.RunningWorkCount);
    }

    [Fact]
    public void Toggle_while_closed_pins_it_open_even_with_no_work_and_toggle_again_closes_it()
    {
        var (vm, _) = Make();
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.True(vm.IsWorkDrawerPinned); Assert.True(vm.IsWorkDrawerOpen);
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.False(vm.IsWorkDrawerPinned); Assert.False(vm.IsWorkDrawerOpen);
    }

    [Fact]
    public void Dismissing_an_auto_opened_drawer_keeps_it_closed_while_the_same_work_runs()
    {
        var (vm, _) = Make();
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1"), _ => { }));
        Assert.True(vm.IsWorkDrawerOpen);
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.False(vm.IsWorkDrawerOpen);
        Assert.Equal(1, vm.RunningWorkCount); // the badge still tells the truth
    }

    [Fact]
    public void New_work_after_a_dismissal_reopens_the_drawer()
    {
        var (vm, _) = Make();
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1"), _ => { }));
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.False(vm.IsWorkDrawerOpen);
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j2"), _ => { })); // more jobs than before
        Assert.True(vm.IsWorkDrawerOpen);
    }

    [Fact]
    public void Dismissal_is_cleared_when_nothing_runs_any_more()
    {
        var (vm, _) = Make();
        var row = new WorkRowViewModel(Job("j1"), _ => { });
        vm.WorkTray.Rows.Add(row);
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.False(vm.IsWorkDrawerOpen);
        vm.WorkTray.Rows.Remove(row);                      // work gone
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j3"), _ => { })); // a fresh job
        Assert.True(vm.IsWorkDrawerOpen);
    }

    [Fact]
    public void A_pinned_drawer_stays_open_without_running_work_and_a_finished_job_is_shown_there()
    {
        var (vm, _) = Make();
        vm.ToggleWorkDrawerCommand.Execute(null);
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1", done: true), _ => { }));
        Assert.True(vm.IsWorkDrawerOpen);
        Assert.Equal(0, vm.RunningWorkCount);
    }

    [Fact]
    public void Unpinning_with_work_still_running_closes_it_and_does_not_reopen_on_its_own()
    {
        var (vm, _) = Make();
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1"), _ => { }));
        vm.ToggleWorkDrawerCommand.Execute(null);   // dismiss auto-open
        vm.ToggleWorkDrawerCommand.Execute(null);   // pin
        Assert.True(vm.IsWorkDrawerPinned); Assert.True(vm.IsWorkDrawerOpen);
        vm.ToggleWorkDrawerCommand.Execute(null);   // unpin while still running
        Assert.False(vm.IsWorkDrawerPinned); Assert.False(vm.IsWorkDrawerOpen);
    }

    [Fact]
    public void IsWorkDrawerOpen_change_is_announced_to_the_UI()
    {
        var (vm, _) = Make();
        var raised = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.IsWorkDrawerOpen)) raised++; };
        vm.WorkTray.Rows.Add(new WorkRowViewModel(Job("j1"), _ => { }));
        Assert.True(raised >= 1);
        var before = raised;
        vm.ToggleWorkDrawerCommand.Execute(null);
        Assert.True(raised > before);
    }

    [Fact]
    public async System.Threading.Tasks.Task A_job_that_finishes_through_the_port_closes_the_auto_opened_drawer()
    {
        var (vm, work) = Make();
        work.Jobs.Add(Job("j1"));
        await vm.WorkTray.RefreshAsync();
        Assert.True(vm.IsWorkDrawerOpen);
        work.Jobs[0] = Job("j1", done: true);
        await vm.WorkTray.RefreshAsync();
        Assert.Equal(0, vm.RunningWorkCount);
        Assert.False(vm.IsWorkDrawerOpen);
    }

    // ---- LatestReply ----
    private static TurnViewModel Turn(TurnKind kind, string text, bool user = false) => new(kind, text, null, false, At, isUser: user);

    [Fact]
    public void LatestReply_is_empty_with_no_turns()
    {
        var (vm, _) = Make();
        Assert.Equal("", vm.LatestReply);
    }

    [Fact]
    public void LatestReply_is_the_newest_Vaani_reply_and_ignores_the_users_own_turns()
    {
        var (vm, _) = Make();
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "kal ka reminder lagao", user: true));
        Assert.Equal("", vm.LatestReply);
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "Theek hai, laga diya."));
        Assert.Equal("Theek hai, laga diya.", vm.LatestReply);
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "aur kuch?", user: true));
        Assert.Equal("Theek hai, laga diya.", vm.LatestReply);
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "Done."));
        Assert.Equal("Done.", vm.LatestReply);
    }

    [Fact]
    public void LatestReply_ignores_Act_Work_and_Remember_turns()
    {
        var (vm, _) = Make();
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "first answer"));
        vm.Conversation.Turns.Add(Turn(TurnKind.Act, "Reminder set"));
        vm.Conversation.Turns.Add(Turn(TurnKind.Work, "Reading sources"));
        vm.Conversation.Turns.Add(Turn(TurnKind.Remember, "Birthday is 4 March"));
        Assert.Equal("first answer", vm.LatestReply);
    }

    [Fact]
    public void LatestReply_follows_removal_and_clear_and_raises_property_changed()
    {
        var (vm, _) = Make();
        var raised = 0;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(MainViewModel.LatestReply)) raised++; };
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "one"));
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "two"));
        Assert.Equal("two", vm.LatestReply);
        vm.Conversation.Turns.RemoveAt(1);
        Assert.Equal("one", vm.LatestReply);
        vm.Conversation.Turns.Clear();
        Assert.Equal("", vm.LatestReply);
        Assert.True(raised >= 3);
    }

    [Fact]
    public void LatestReply_keeps_Hindi_text_untouched()
    {
        var (vm, _) = Make();
        vm.Conversation.Turns.Add(Turn(TurnKind.Reply, "ठीक है, कल सुबह 10 बजे याद दिला दूँगी।"));
        Assert.Equal("ठीक है, कल सुबह 10 बजे याद दिला दूँगी।", vm.LatestReply);
    }
}
