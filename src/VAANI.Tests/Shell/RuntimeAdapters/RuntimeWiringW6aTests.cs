using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Shell.RuntimeAdapters;

/// <summary>W6a: per-item Stop, the language chip into the runtime turn, the real settings port behind the host, ui.minimizeToTray.</summary>
public class RuntimeWiringW6aTests
{
    private static (RuntimeHost host, FakeRuntime rt) Ready() { var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt, new FakeKillSwitch()); return (host, rt); }

    // ---------------------------------------------------------------- per-item Stop
    [Fact]
    public async Task A_row_Stop_cancels_only_that_item_through_StopWorkAsync()
    {
        var (host, rt) = Ready();
        rt.Items.Add(FakeRuntime.Work("w1", WorkItemState.Running)); rt.Items.Add(FakeRuntime.Work("w2", WorkItemState.Running));
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        await shell.ViewModel.WorkTray.RefreshAsync();
        var row = shell.ViewModel.WorkTray.Rows.Single(x => x.JobId == "w2");
        row.StopCommand.Execute(null);
        for (var i = 0; i < 100 && rt.StoppedWork.Count == 0; i++) await Task.Delay(15);
        Assert.Equal(new[] { "w2" }, rt.StoppedWork);
        Assert.Equal(0, rt.StopAllCalls);
    }

    [Fact]
    public async Task Stopping_an_item_that_is_not_running_says_so()
    {
        var (host, rt) = Ready();
        rt.StopWorkResult = false;
        var r = await new RuntimeWorkPort(host, new InlineUiDispatcher()).StopAsync("gone", CancellationToken.None);
        Assert.False(r.IsAvailable);
        Assert.Equal(RuntimeWorkPort.NoActiveItem, r.UnavailableReason);
    }

    [Fact]
    public async Task A_failing_item_stop_is_reported_not_hidden()
    {
        var (host, rt) = Ready();
        rt.StopWorkThrows = new InvalidOperationException("boom");
        var r = await new RuntimeWorkPort(host, new InlineUiDispatcher()).StopAsync("w1", CancellationToken.None);
        Assert.False(r.IsAvailable); Assert.Contains("InvalidOperationException", r.UnavailableReason);
    }

    [Fact]
    public async Task Stopping_an_item_before_the_runtime_is_ready_says_starting()
    {
        var host = new RuntimeHost();
        var r = await new RuntimeWorkPort(host, new InlineUiDispatcher()).StopAsync("w1", CancellationToken.None);
        Assert.Equal(RuntimeText.Starting, r.UnavailableReason);
    }

    // ---------------------------------------------------------------- language chip -> runtime turn
    [Theory]
    [InlineData(UserLanguage.English, LanguageCode.English)]
    [InlineData(UserLanguage.Hindi, LanguageCode.Hindi)]
    [InlineData(UserLanguage.Hinglish, LanguageCode.Hinglish)]
    public async Task The_language_override_reaches_the_runtime_turn(UserLanguage chip, LanguageCode? expected)
    {
        var (host, rt) = Ready();
        var conv = new RuntimeConversationPort(host, new InlineUiDispatcher());
        await conv.SendAsync(new SendRequest("hello", InputSource.Typed, chip), CancellationToken.None);
        Assert.Equal(new LanguageCode?[] { expected }, rt.Overrides);
    }

    [Fact]
    public async Task Choosing_Hindi_on_the_chip_makes_the_next_typed_turn_carry_Hindi()
    {
        var (host, rt) = Ready();
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var vm = shell.ViewModel;
        vm.Language.SetOverride(UserLanguage.Hindi);
        vm.Conversation.InputText = "kya haal hai";
        await vm.Conversation.SendAsync();
        Assert.Equal(new LanguageCode?[] { LanguageCode.Hindi }, rt.Overrides);
    }

    // ---------------------------------------------------------------- RuntimeSettingsPort
    private sealed class StubSettings : ISettingsPort
    {
        public IReadOnlyList<string> ProviderNames { get; } = new[] { "OpenAI" };
        public List<string> Saved { get; } = new();
        public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(ShellSettings.Defaults(ProviderNames)));
        public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct) => Task.FromResult(PortResult.Ok());
        public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) { Saved.Add(key + "=" + value); return Task.FromResult(PortResult.Ok()); }
    }

    [Fact]
    public async Task The_settings_port_answers_starting_then_forwards_to_the_real_port_once_the_runtime_is_attached()
    {
        var host = new RuntimeHost();
        var port = new RuntimeSettingsPort(host);
        Assert.Contains("OpenAI", port.ProviderNames); Assert.Contains("Claude", port.ProviderNames); Assert.Contains("Gemini", port.ProviderNames);
        Assert.DoesNotContain("Vaani (on this PC)", port.ProviderNames);
        var before = await port.SaveSettingAsync("ui.language", "hi", default);
        Assert.Contains(RuntimeText.Starting, before.UnavailableReason);
        Assert.Contains(RuntimeText.Starting, (await port.LoadAsync(default)).UnavailableReason);

        var stub = new StubSettings();
        host.Attach(new FakeRuntime(), null, stub);
        Assert.True((await port.SaveSettingAsync("ui.language", "hi", default)).IsAvailable);
        Assert.Equal(new[] { "ui.language=hi" }, stub.Saved);
        Assert.True((await port.LoadAsync(default)).IsAvailable);
    }

    [Fact]
    public async Task A_ready_runtime_without_stores_says_so_and_a_failed_start_shows_its_reason()
    {
        var host = new RuntimeHost(); host.Attach(new FakeRuntime());
        Assert.Contains(RuntimeSettingsPort.NoStores, (await new RuntimeSettingsPort(host).LoadAsync(default)).UnavailableReason);
        var failed = new RuntimeHost(); failed.Fail("no database");
        Assert.Contains("no database", (await new RuntimeSettingsPort(failed).LoadAsync(default)).UnavailableReason);
    }

    [Fact]
    public async Task The_composed_shell_reloads_the_settings_view_when_the_runtime_attaches()
    {
        var host = new RuntimeHost();
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        await shell.ViewModel.Settings.LoadAsync();
        Assert.Contains(RuntimeText.Starting, shell.ViewModel.Settings.UnavailableNotice);
        host.Attach(new FakeRuntime(), null, new StubSettings());
        for (var i = 0; i < 100 && shell.ViewModel.Settings.UnavailableNotice.Length > 0; i++) await Task.Delay(15);
        Assert.Equal("", shell.ViewModel.Settings.UnavailableNotice);
        Assert.Single(shell.ViewModel.Settings.Providers, p => p.Name == "OpenAI");
    }

    // ---------------------------------------------------------------- ui.minimizeToTray through the real adapter and the view-model
    private static async Task<SettingsPortAdapter> OpenAdapter(W4aTemp t)
    {
        var g = await W4aGateway.OpenAsync(t);
        var l3 = new Level3PermissionSettings(g.Settings, new PermissionManager(new NonDestructiveGuard()));
        return new SettingsPortAdapter(g.Store, g.Hub, g.Secrets, g.Settings, l3);
    }

    [Fact]
    public async Task Minimize_to_tray_defaults_off_is_saved_by_the_real_adapter_and_survives_a_restart()
    {
        using var t = new W4aTemp();
        var a = await OpenAdapter(t);
        Assert.False((await a.LoadDetailsAsync(default)).Value!.MinimizeToTray);
        Assert.True((await a.SaveSettingAsync(SettingKeys.MinimizeToTray, "on", default)).IsAvailable);
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var a2 = await OpenAdapter(t);
        Assert.True((await a2.LoadDetailsAsync(default)).Value!.MinimizeToTray);
        Assert.False((await a2.SaveSettingAsync("not.allowed", "x", default)).IsAvailable);   // the allow-list still holds
    }

    [Fact]
    public async Task The_settings_view_model_loads_and_saves_minimize_to_tray()
    {
        using var t = new W4aTemp();
        var a = await OpenAdapter(t);
        await a.SaveSettingAsync(SettingKeys.MinimizeToTray, "on", default);
        var vm = new SettingsViewModel(a, applyUiLanguage: _ => { });
        await vm.LoadAsync();
        Assert.True(vm.MinimizeToTray);                          // loaded, and loading did not write back
        vm.MinimizeToTray = false;
        for (var i = 0; i < 100 && (await a.LoadDetailsAsync(default)).Value!.MinimizeToTray; i++) await Task.Delay(15);
        Assert.False((await a.LoadDetailsAsync(default)).Value!.MinimizeToTray);
        Assert.Equal("", vm.MinimizeToTrayStatus);
    }

    [Fact]
    public void Seeding_minimize_to_tray_does_not_write_it_back()
    {
        var port = new StubSettings();
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        vm.SeedMinimizeToTray(true);
        Assert.True(vm.MinimizeToTray);
        Assert.Empty(port.Saved);
    }

    [Fact]
    public void Minimize_to_tray_has_its_own_text_in_all_three_languages()
    {
        var en = VAANI.Shell.Theme.UiText.Get("settings.tray.label", VAANI.Shell.Theme.UiLanguage.English);
        var hi = VAANI.Shell.Theme.UiText.Get("settings.tray.label", VAANI.Shell.Theme.UiLanguage.Hindi);
        var hl = VAANI.Shell.Theme.UiText.Get("settings.tray.label", VAANI.Shell.Theme.UiLanguage.Hinglish);
        Assert.DoesNotContain("[settings.tray.label]", en);
        Assert.All(new[] { hi, hl }, t => Assert.NotEqual(en, t));
        Assert.NotEqual(hi, hl);
    }

    // ---------------------------------------------------------------- follow-up fixes
    [Fact]
    public void An_identical_spoken_reply_and_act_failure_is_shown_once()
    {
        var v = FakeRuntime.MakeTurn("t1", VAANI.Brain.Conversation.TurnKind.Act, "I could not do that: blocked.", spoken: "I could not do that: blocked.", actFailure: "I could not do that: blocked.");
        Assert.Equal("I could not do that: blocked.", Assert.Single(RuntimeConversationPort.MapTurns(v)).Text);
        var v2 = FakeRuntime.MakeTurn("t2", VAANI.Brain.Conversation.TurnKind.Act, "Opening it.", spoken: "Opening it.", actFailure: "the folder does not exist");
        Assert.Equal("Opening it. the folder does not exist", Assert.Single(RuntimeConversationPort.MapTurns(v2)).Text);
    }

    [Fact]
    public void Disposing_the_settings_view_model_unsubscribes_it_from_the_static_language_event()
    {
        static int Count(object target)
        {
            var f = typeof(VAANI.Shell.Theme.UiText).GetField("LanguageChanged", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            return (f.GetValue(null) as Delegate)?.GetInvocationList().Count(d => ReferenceEquals(d.Target, target)) ?? 0;
        }
        var vm = new SettingsViewModel(new StubSettings(), a => a(), _ => { });
        Assert.Equal(1, Count(vm));
        vm.Dispose(); vm.Dispose();
        Assert.Equal(0, Count(vm));
    }
}
