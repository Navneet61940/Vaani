using System;
using System.Collections.Generic;
using System.Linq;
using VAANI.Shell.Theme;
using VAANI.Shell.Tray;
using Xunit;

namespace VAANI.Tests.Shell.Tray;

public class TrayMenuModelTests
{
    private sealed class Rig
    {
        public readonly List<string> Calls = new();
        public bool Kill;
        public UiLanguage Lang = UiLanguage.English;
        public TrayMenuModel Menu;
        public Rig() { Menu = new TrayMenuModel(() => Calls.Add("open"), () => Calls.Add("stop"), () => Kill, v => { Kill = v; Calls.Add("kill=" + v); }, () => Calls.Add("quit"), () => Lang); }
    }

    [Fact]
    public void Menu_has_open_stop_kill_separator_quit_in_order()
    {
        var items = new Rig().Menu.Items();
        Assert.Equal(new TrayCommandId?[] { TrayCommandId.Open, TrayCommandId.StopAll, TrayCommandId.KillSwitch, null, TrayCommandId.Quit }, items.Select(i => i.Id));
        Assert.Equal(new[] { "Open Vaani", "Stop all", "Kill switch" }, items.Take(3).Select(i => i.Text));
        Assert.True(items[3].IsSeparator);
    }

    [Fact]
    public void Kill_switch_checked_follows_the_live_state_and_toggles()
    {
        var r = new Rig();
        Assert.False(r.Menu.Items()[2].Checked);
        r.Menu.Invoke(TrayCommandId.KillSwitch);
        Assert.True(r.Kill);
        Assert.True(r.Menu.Items()[2].Checked);
        r.Menu.Invoke(TrayCommandId.KillSwitch);
        Assert.False(r.Kill);
        Assert.Equal(new[] { "kill=True", "kill=False" }, r.Calls);
    }

    [Fact]
    public void Each_command_runs_exactly_its_action()
    {
        var r = new Rig();
        r.Menu.Invoke(TrayCommandId.Open); r.Menu.Invoke(TrayCommandId.StopAll); r.Menu.Invoke(TrayCommandId.Quit);
        Assert.Equal(new[] { "open", "stop", "quit" }, r.Calls);
    }

    [Fact]
    public void Unknown_command_does_nothing()
    {
        var r = new Rig();
        Assert.False(r.Menu.Invoke((TrayCommandId)99));
        Assert.Empty(r.Calls);
    }

    [Fact]
    public void Hindi_labels_are_used_when_the_ui_language_is_hindi()
    {
        var r = new Rig { Lang = UiLanguage.Hindi };
        var items = r.Menu.Items();
        Assert.Equal("सब रोकें", items[1].Text);
        Assert.All(items.Where(i => !i.IsSeparator), i => Assert.Matches("[ऀ-ॿ]", i.Text));
    }

    [Fact]
    public void Null_actions_are_rejected()
    {
        Assert.Throws<ArgumentNullException>(() => new TrayMenuModel(null!, () => { }, () => false, _ => { }, () => { }));
    }
}

public class MinimizeToTrayPolicyTests
{
    [Fact] public void Setting_off_closes_the_app() => Assert.Equal(CloseDecision.CloseApp, MinimizeToTrayPolicy.Decide(() => false, true, false));
    [Fact] public void Setting_on_with_tray_hides_to_tray() => Assert.Equal(CloseDecision.HideToTray, MinimizeToTrayPolicy.Decide(() => true, true, false));
    [Fact] public void No_tray_icon_never_traps_the_user() => Assert.Equal(CloseDecision.CloseApp, MinimizeToTrayPolicy.Decide(() => true, false, false));
    [Fact] public void Quit_from_the_tray_really_closes() => Assert.Equal(CloseDecision.CloseApp, MinimizeToTrayPolicy.Decide(() => true, true, true));
    [Fact] public void Setting_key_is_the_documented_one() => Assert.Equal("ui.minimizeToTray", MinimizeToTrayPolicy.SettingKey);

    [Fact]
    public void Setting_is_read_at_close_time_not_cached()
    {
        var on = false;
        Func<bool> read = () => on;
        Assert.Equal(CloseDecision.CloseApp, MinimizeToTrayPolicy.Decide(read, true, false));
        on = true;
        Assert.Equal(CloseDecision.HideToTray, MinimizeToTrayPolicy.Decide(read, true, false));
    }

    [Fact]
    public void Setting_is_not_read_when_the_decision_is_already_forced()
    {
        var reads = 0;
        MinimizeToTrayPolicy.Decide(() => { reads++; return true; }, false, false);
        MinimizeToTrayPolicy.Decide(() => { reads++; return true; }, true, true);
        Assert.Equal(0, reads);
    }
}
