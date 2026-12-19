using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Shell.RuntimeAdapters;

public class EstopKillSwitchTests
{
    private static (RuntimeShell shell, FakeRuntime rt, FakeKillSwitch kill, List<string> order) Make(bool withKill = true, bool serverConnected = false)
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); var kill = new FakeKillSwitch(); var order = new List<string>();
        kill.OnSet = e => order.Add("kill:" + e);
        rt.OnStopAll = () => order.Add("stopall");
        // the server side is the typed result of the one EmergencyStop (StopAllAsync), not a guess from the capability list
        rt.StopAllResult = serverConnected
            ? new VAANI.Security.EmergencyStopResult(0, new VAANI.Security.ServerStopResult(VAANI.Security.ServerStopState.Reached, null), true)
            : new VAANI.Security.EmergencyStopResult(0, new VAANI.Security.ServerStopResult(VAANI.Security.ServerStopState.NotConfigured,
                "No server-side stop is connected; E-STOP cancels this side only (the model server finishes its current answer)."), true);
        host.Attach(rt, withKill ? kill : null);
        var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        shell.ViewModel.Language.SetOverride(UserLanguage.English);   // the person's language setting is English here (owner 2026-12-13: Hinglish by default, no Auto)
        return (shell, rt, kill, order);
    }

    private static async Task Click(MainViewModel vm)
    {
        vm.StopAllCommand.Execute(null);
        for (var i = 0; i < 100 && string.IsNullOrEmpty(vm.Ribbon.StopResultText); i++) await Task.Delay(20);
    }

    // ---------------------------------------------------------------- E-STOP click path
    [Fact]
    public async Task Stop_all_click_calls_the_runtime_stop_once_after_engaging_the_kill_switch_and_does_not_repeat_work_or_speech_stops()
    {
        var (shell, rt, kill, order) = Make();
        using var _ = shell;
        await Click(shell.ViewModel);
        Assert.Equal(1, rt.StopAllCalls);
        Assert.Equal(new[] { "kill:True", "stopall" }, order);       // kill switch first, then the runtime stop
        Assert.Equal(0, rt.StopSpeechCalls);                          // the status port already covers speech and work
        Assert.True(kill.IsEngaged);
    }

    [Fact]
    public async Task Result_text_names_what_stopped_here_and_says_the_server_was_not_reached_when_no_server_stop_is_connected()
    {
        var (shell, rt, _, _) = Make();
        using var _s = shell;
        rt.Items.Add(FakeRuntime.Work("w1", WorkItemState.Running)); rt.Items.Add(FakeRuntime.Work("w2", WorkItemState.Queued));
        rt.Items.Add(FakeRuntime.Work("w3", WorkItemState.Done));
        rt.Presence = PresenceState.Speaking;
        await Click(shell.ViewModel);
        var text = shell.ViewModel.Ribbon.StopResultText;
        Assert.Contains("Stopped on this computer", text);
        Assert.Contains("2 running tasks were cancelled", text);
        Assert.Contains("speech was stopped", text);
        Assert.Contains("microphone was not listening", text);
        Assert.Contains("model server was NOT reached", text);
        Assert.Contains("finishes its current answer", text);
        Assert.Contains("Kill switch is ON", text);
        Assert.True(shell.ViewModel.Ribbon.StopResultIsProblem);      // server not reached is shown as a warning
    }

    [Fact]
    public async Task Result_text_says_the_server_was_told_to_stop_when_a_server_stop_is_connected()
    {
        var (shell, _, _, _) = Make(serverConnected: true);
        using var _s = shell;
        await Click(shell.ViewModel);
        var text = shell.ViewModel.Ribbon.StopResultText;
        Assert.Contains("The model server was told to stop.", text);
        Assert.DoesNotContain("NOT reached", text);
        Assert.False(shell.ViewModel.Ribbon.StopResultIsProblem);
    }

    [Fact]
    public async Task Listening_and_thinking_are_named_when_they_were_cancelled()
    {
        var (shell, rt, _, _) = Make(serverConnected: true);
        using var _s = shell;
        rt.Presence = PresenceState.Listening;
        await Click(shell.ViewModel);
        Assert.Contains("listening was stopped", shell.ViewModel.Ribbon.StopResultText);
    }

    [Fact]
    public async Task A_stop_order_that_throws_is_reported_as_failed_and_nothing_is_claimed_stopped()
    {
        var (shell, rt, _, _) = Make();
        using var _s = shell;
        rt.StopAllThrows = new InvalidOperationException("boom");
        await Click(shell.ViewModel);
        var text = shell.ViewModel.Ribbon.StopResultText;
        Assert.Contains("failed on this computer", text); Assert.Contains("InvalidOperationException", text);
        Assert.Contains("nothing is confirmed stopped", text); Assert.Contains("not reached", text);
        Assert.DoesNotContain("Stopped on this computer", text);
        Assert.True(shell.ViewModel.Ribbon.StopResultIsProblem);
    }

    [Fact]
    public async Task Failed_steps_the_runtime_flags_after_the_stop_are_listed_in_words()
    {
        var (shell, rt, _, _) = Make(serverConnected: true);
        using var _s = shell;
        rt.OnStopAll = () => rt.CurrentStatus = new BrainStatus("none", false, 0m, null, new[] { "stop_voice_failed", "stop_all_failed:IOException" });
        await Click(shell.ViewModel);
        var text = shell.ViewModel.Ribbon.StopResultText;
        Assert.Contains("Some steps failed", text); Assert.Contains("could not silence the voice", text); Assert.Contains("did not finish all its steps", text);
        // the server side is the TYPED result of the one EmergencyStop (here: Reached), never inferred from the flags
        Assert.Contains("The model server was told to stop.", text);
        
    }

    [Fact]
    public async Task Before_the_runtime_exists_the_stop_order_says_it_was_not_delivered()
    {
        var host = new RuntimeHost(); var kill = new FakeKillSwitch();
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        shell.ViewModel.Language.SetOverride(UserLanguage.English);   // the person's language setting is English here (owner 2026-12-13: Hinglish by default, no Auto)
        await Click(shell.ViewModel);
        var text = shell.ViewModel.Ribbon.StopResultText;
        Assert.Contains("not delivered", text); Assert.Contains("starting", text);
        Assert.True(shell.ViewModel.Ribbon.StopResultIsProblem);
        Assert.False(kill.IsEngaged);
    }

    [Fact]
    public async Task The_status_port_stop_order_returns_the_same_outcome_for_the_hotkey_and_voice_path()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt, new FakeKillSwitch());
        using var port = new RuntimeStatusPort(host, new InlineUiDispatcher());
        var o = await port.EmergencyStopAsync(CancellationToken.None);
        Assert.True(o.Done); Assert.True(o.KillSwitchEngaged); Assert.Equal(1, rt.StopAllCalls);
        Assert.True((await port.EngageEStopAsync(CancellationToken.None)).IsAvailable); Assert.Equal(2, rt.StopAllCalls);
    }

    [Fact]
    public async Task Without_a_kill_switch_connected_the_result_says_new_actions_are_not_blocked()
    {
        var (shell, rt, _, _) = Make(withKill: false, serverConnected: true);
        using var _s = shell;
        await Click(shell.ViewModel);
        Assert.Contains("kill switch is not connected", shell.ViewModel.Ribbon.StopResultText);
        Assert.Equal(1, rt.StopAllCalls);
    }

    // ---------------------------------------------------------------- kill switch toggle
    [Fact]
    public async Task Kill_switch_toggle_engages_on_one_click_is_clearly_on_and_needs_one_deliberate_click_to_release()
    {
        var (shell, _, kill, _) = Make();
        using var _s = shell;
        var ribbon = shell.ViewModel.Ribbon;
        await ribbon.RefreshAsync(); await Task.Delay(30);
        Assert.True(ribbon.KillSwitchAvailable); Assert.False(ribbon.KillSwitchEngaged);
        Assert.Equal("Kill switch: off", ribbon.KillSwitchLabel);
        Assert.True(ribbon.ToggleKillSwitchCommand.CanExecute(null));

        ribbon.ToggleKillSwitchCommand.Execute(null);
        for (var i = 0; i < 100 && !ribbon.KillSwitchEngaged; i++) await Task.Delay(20);
        Assert.True(ribbon.KillSwitchEngaged); Assert.True(kill.IsEngaged);
        Assert.Contains("ON", ribbon.KillSwitchLabel); Assert.Contains("blocked", ribbon.KillSwitchLabel);
        Assert.Contains("blocks every action until you release it", ribbon.KillSwitchToolTip);
        Assert.Contains("Click once to release", ribbon.KillSwitchToolTip);

        await Task.Delay(100);
        Assert.True(ribbon.KillSwitchEngaged);           // nothing auto-releases
        ribbon.ToggleKillSwitchCommand.Execute(null);
        for (var i = 0; i < 100 && ribbon.KillSwitchEngaged; i++) await Task.Delay(20);
        Assert.False(ribbon.KillSwitchEngaged); Assert.False(kill.IsEngaged);
        Assert.Equal(new[] { true, false }, kill.Calls);
        Assert.Contains("Click once to block every action", ribbon.KillSwitchToolTip);
    }

    [Fact]
    public async Task An_estop_turns_the_kill_switch_state_on_in_the_ribbon_and_release_needs_the_click()
    {
        var (shell, _, kill, _) = Make();
        using var _s = shell;
        await Click(shell.ViewModel);
        await Task.Delay(100);
        Assert.True(shell.ViewModel.Ribbon.KillSwitchEngaged);
        Assert.True(kill.IsEngaged);
        shell.ViewModel.Ribbon.ToggleKillSwitchCommand.Execute(null);
        for (var i = 0; i < 100 && kill.IsEngaged; i++) await Task.Delay(20);
        Assert.False(kill.IsEngaged);
    }

    [Fact]
    public async Task Without_a_connected_kill_switch_the_toggle_is_disabled_and_the_tooltip_says_why()
    {
        var (shell, _, _, _) = Make(withKill: false);
        using var _s = shell;
        var ribbon = shell.ViewModel.Ribbon;
        await ribbon.RefreshAsync(); await Task.Delay(30);
        Assert.False(ribbon.KillSwitchAvailable); Assert.False(ribbon.ToggleKillSwitchCommand.CanExecute(null));
        Assert.Contains("not connected", ribbon.KillSwitchToolTip);
    }

    [Fact]
    public async Task A_throwing_kill_switch_is_reported_in_words_and_the_state_does_not_flip()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); var kill = new FakeKillSwitch { OnSet = _ => throw new InvalidOperationException("locked") };
        host.Attach(rt, kill);
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var ribbon = shell.ViewModel.Ribbon;
        await ribbon.RefreshAsync(); await Task.Delay(30);
        ribbon.ToggleKillSwitchCommand.Execute(null);
        for (var i = 0; i < 100 && string.IsNullOrEmpty(ribbon.StopResultText); i++) await Task.Delay(20);
        Assert.False(ribbon.KillSwitchEngaged); Assert.Contains("could not be changed", ribbon.StopResultText); Assert.Contains("InvalidOperationException", ribbon.StopResultText);
    }

    [Fact]
    public void The_permission_manager_kill_switch_really_blocks_level2_actions_until_released()
    {
        var perms = new PermissionManager(new NonDestructiveGuard());
        var ks = new PermissionKillSwitch(perms);
        Assert.False(ks.IsEngaged);
        ks.Set(true);
        Assert.True(perms.IsKillSwitchEngaged);
        var blocked = perms.Authorize("tester", "open a window", PermissionTier.Level2Assist, explicitUserConfirmed: true);
        Assert.False(blocked.Allowed); Assert.Contains("Kill-Switch is engaged", blocked.Reason);
        ks.Set(false);
        Assert.False(perms.IsKillSwitchEngaged);
        Assert.True(perms.Authorize("tester", "open a window", PermissionTier.Level2Assist, explicitUserConfirmed: true).Allowed);
    }

    [Fact]
    public async Task The_real_status_port_toggle_reaches_the_real_permission_manager()
    {
        var perms = new PermissionManager(new NonDestructiveGuard());
        var host = new RuntimeHost(); host.Attach(new FakeRuntime(), new PermissionKillSwitch(perms));
        using var port = new RuntimeStatusPort(host, new InlineUiDispatcher());
        Assert.True((await port.SetKillSwitchAsync(true, CancellationToken.None)).IsAvailable);
        Assert.True(perms.IsKillSwitchEngaged); Assert.True(port.KillSwitchEngaged);
        var snap = (await port.GetStatusAsync(CancellationToken.None)).Value!;
        Assert.True(snap.KillSwitchEngaged); Assert.True(snap.EStopEngaged);
        await port.EmergencyStopAsync(CancellationToken.None);
        Assert.True(perms.IsKillSwitchEngaged);                      // an E-STOP never releases it
        Assert.True((await port.SetKillSwitchAsync(false, CancellationToken.None)).IsAvailable);
        Assert.False(perms.IsKillSwitchEngaged);
    }
}
