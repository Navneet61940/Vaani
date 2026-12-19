// W6c scenarios 9 and 10: a restart on the same data folder keeps the trigger log and the settings; twenty turn / stop cycles leave no leaked
// threads, no ObjectDisposedException and no unobserved task exception.
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Shell.Ports;
using VAANI.Wiring;
using Xunit;
using BrainTurnKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Integration;

public class PersistenceAndStabilityTests
{
    [Fact]
    public async Task S9_after_a_restart_the_trigger_log_and_the_settings_are_still_there()
    {
        using var temp = new IntTemp();
        string turnId, expectedWhy;
        await using (var a = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Model.Plans["make it fullscreen"] = Wire.Act("english", "window_state", "fullscreen", why: "the person asked for fullscreen");
        }))
        {
            await a.TypeAsync("make it fullscreen");
            var view = Assert.Single(a.ViewsSnapshot());
            turnId = view.TurnId; expectedWhy = "the person asked for fullscreen";
            Assert.Single(a.Parts.TriggerLog.ReadByTurn(turnId));

            // settings: a provider switch, a monthly cap, the UI language, Level 3 and the typed-reply speech
            var names = a.SettingsPort.ProviderNames;
            var gemini = names.Single(n => n.Contains("Gemini", StringComparison.OrdinalIgnoreCase));
            var on = names.ToDictionary(n => n, n => n == gemini);
            Assert.True((await a.SettingsPort.SaveProviderTermsAsync(new ProviderTerms(gemini, "gemini-test", 0.5m, 1.5m), default)).IsAvailable);
            Assert.True((await a.SettingsPort.SaveAsync(new ShellSettings(on, UserLanguage.Hinglish, false), default)).IsAvailable);
            Assert.True((await a.SettingsPort.SaveMonthlyCapAsync(12.5m, default)).IsAvailable);
            Assert.True((await a.SettingsPort.SaveSettingAsync(SettingKeys.UiLanguage, "hi", default)).IsAvailable);
            Assert.True((await a.SettingsPort.SetLevel3Async(true, default)).IsAvailable);
            Assert.True((await a.Graph.Settings.UpdateAsync("speak.typedReplies", "true")).Ok);
        }

        // initializeShell:false - applying a stored ui.language sets the process-wide UiText.Language, and every SettingsViewModel ever created
        // is still subscribed to that static event (production leak, see report); that would reach view-models of other tests.
        await using var b = await IntegrationRig.StartAsync(temp, initializeShell: false);
        var rows = b.Parts.TriggerLog.ReadByTurn(turnId);
        var row = Assert.Single(rows);
        Assert.Equal(BrainTurnKind.Act, row.Entry.Kind);
        Assert.Equal(expectedWhy, row.Entry.Why);
        Assert.Contains("make it fullscreen", row.Entry.Trigger.Value);
        Assert.Equal(1, b.Parts.TriggerLog.Count());

        var loaded = await b.SettingsPort.LoadAsync(default);
        Assert.True(loaded.IsAvailable, loaded.UnavailableReason);
        Assert.Contains(loaded.Value!.ProvidersOn, kv => kv.Value && kv.Key.Contains("Gemini", StringComparison.OrdinalIgnoreCase));
        Assert.True(loaded.Value.Level3Enabled);
        var details = await b.SettingsPort.LoadDetailsAsync(default);
        Assert.Equal(12.5m, details.Value!.MonthlyCap);
        Assert.Equal("hi", details.Value.UiLanguageCode);
        var g = details.Value.Providers.Single(p => p.Name.Contains("Gemini", StringComparison.OrdinalIgnoreCase));
        Assert.Equal("gemini-test", g.Model);
        Assert.Equal(0.5m, g.PriceInPerMillion);
        // Level 3 is applied to the new permission manager at start (not just stored)
        Assert.False(b.Graph.InitialLevel3.IsOff);
    }

    [Fact]
    public async Task S9_a_restart_does_not_release_or_engage_anything_by_itself_and_the_kill_switch_starts_released()
    {
        using var temp = new IntTemp();
        await using (var a = await IntegrationRig.StartAsync(temp))
        {
            await a.Runtime.StopAllAsync();
            Assert.True(a.Graph.Permissions.IsKillSwitchEngaged);
        }
        await using var b = await IntegrationRig.StartAsync(temp);
        // EXC-01 (Wave 7): the old assertion (a fresh process starts released) encoded the defect. Release is the deliberate action only,
        // so an engaged kill switch survives a restart on the same profile.
        Assert.True(b.Graph.Permissions.IsKillSwitchEngaged);
    }

    // ------------------------------------------------------------------ scenario 10

    [Fact]
    public async Task S10_twenty_turn_and_stop_cycles_leak_no_threads_throw_no_ObjectDisposedException_and_leave_no_unobserved_task_exception()
    {
        var unobserved = new List<Exception>();
        void Handler(object? s, UnobservedTaskExceptionEventArgs e) { lock (unobserved) unobserved.Add(e.Exception); e.SetObserved(); }
        TaskScheduler.UnobservedTaskException += Handler;
        try
        {
            using var temp = new IntTemp();
            using var server = new LoopbackModelServer { Jobs = 0 };
            await IntegrationRig.SeedSettingsAsync(temp, ("server.stop.endpoint", server.Endpoint));
            await using var rig = await IntegrationRig.StartAsync(temp, r =>
            {
                r.Voice.SentenceDuration = TimeSpan.Zero;
                for (var i = 0; i < 20; i++)
                {
                    r.Model.Plans[$"cycle job {i:D2} please"] = Wire.Work("english", $"cycle job {i:D2} report", "reasoning");
                }
                r.Model.Plans["cycle reply"] = Wire.Reply("english", "A short answer.");
            }, server: server);

            // warm up once so lazily created pool threads are not counted as a leak
            await rig.TypeAsync("cycle reply");
            GC.Collect(); GC.WaitForPendingFinalizers();
            var baselineThreads = Process.GetCurrentProcess().Threads.Count;
            var failures = new List<string>();

            for (var i = 0; i < 20; i++)
            {
                try
                {
                    await rig.TypeAsync($"cycle job {i:D2} please");
                    Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= i + 1), $"cycle {i}: the work did not start");
                    await rig.TypeAsync("cycle reply");                                   // a typed turn in the middle of the work
                    var stop = await rig.Runtime.StopAllAsync();
                    Assert.True(stop.KillSwitchEngaged, $"cycle {i}: the kill switch was not engaged");
                    Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
                    rig.Graph.Permissions.SetKillSwitch(false);                          // the deliberate release between cycles
                    foreach (var v in rig.ViewsSnapshot().Where(v => v.ActFailure is not null && v.ActFailure.Contains("disposed", StringComparison.OrdinalIgnoreCase)))
                        failures.Add($"cycle {i}: {v.ActFailure}");
                }
                catch (ObjectDisposedException ex) { failures.Add($"cycle {i}: ObjectDisposedException {ex.ObjectName}"); }
            }
            Assert.Empty(failures);
            await rig.Vm.WorkTray.RefreshAsync();
            Assert.All(rig.Vm.WorkTray.Rows, row => Assert.True(row.IsFinished));

            // everything cancelled: nothing keeps running
            Assert.Equal(rig.Provider.StartedStreams, rig.Provider.Cancelled);
            await Task.Delay(300);
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
            var after = Process.GetCurrentProcess().Threads.Count;
            Assert.True(after - baselineThreads <= 10, $"threads grew from {baselineThreads} to {after} over 20 cycles");
        }
        finally
        {
            GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect(); GC.WaitForPendingFinalizers();
            await Task.Delay(100);
            TaskScheduler.UnobservedTaskException -= Handler;
        }
        lock (unobserved) Assert.True(unobserved.Count == 0, "unobserved task exceptions: " + string.Join(" | ", unobserved.Select(e => e.GetType().Name + ": " + e.Message)));
    }
}
