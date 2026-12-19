// EXAMINER Area 4: kill switch / E-STOP (gate G8). Independent checks over the REAL runtime graph (IntegrationRig) with fake mic / voice / model.
// Latencies are measured on a Stopwatch in this run (real time) or on the manual voice clock and are printed with the label "measured".
using System.Diagnostics;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Tests.Integration;
using VAANI.Security;
using VAANI.Wiring;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Examiner.Stop;

public sealed class EStopExaminerTests
{
    private readonly ITestOutputHelper _out;
    public EStopExaminerTests(ITestOutputHelper output) => _out = output;

    private static bool Engaged(IntegrationRig r) => r.Graph.Permissions.IsKillSwitchEngaged;

    // ------------------------------------------------------------------ engage during speaking / working / an act in flight

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXS_engage_while_speaking_stops_the_voice_engages_the_switch_and_reaches_the_server(LanguageCode lang)
    {
        var t = StopLang.For(lang);
        using var sb = new ExamSandbox();
        using var server = new LoopbackModelServer();
        await using var rig = await StopKit.StartAsync(sb, t, server.Endpoint, server);
        await StopKit.MakeSpeakingAsync(rig, t);

        var sw = Stopwatch.StartNew();
        var res = await rig.Runtime.StopAllAsync();
        sw.Stop();
        _out.WriteLine($"measured (real clock, loopback server): engage-to-complete {sw.ElapsedMilliseconds} ms, lang={lang}");

        Assert.True(Engaged(rig));
        Assert.True(res.KillSwitchEngaged);
        Assert.False(rig.Loop!.IsSpeaking);
        Assert.False(rig.Voice.Playing);
        Assert.True(rig.Voice.StopCalls >= 1);
        Assert.True(server.CancelCount >= 1);
        Assert.Equal(ServerStopState.Reached, res.Server.State);
        Assert.Empty(sb.Leaks());
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXS_engage_during_background_work_cancels_the_item_and_the_model_run_and_says_so_in_the_users_language(LanguageCode lang)
    {
        var t = StopLang.For(lang);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t);
        await StopKit.MakeWorkingAsync(rig, t);

        await rig.Runtime.StopAllAsync();

        Assert.True(Engaged(rig));
        var item = Assert.Single(rig.Runtime.WorkItems);
        Assert.Equal(WorkItemState.Cancelled, item.State);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.Cancelled >= 1), "the model run behind the work item was not cancelled");
        Assert.True(ExamLang.LooksLike(lang, item.ProgressSentence), "the cancelled-work sentence is not in the user's language: " + item.ProgressSentence);
    }

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXS_engage_while_an_act_is_in_flight_in_the_model_call_ends_the_turn_and_nothing_reaches_the_window(LanguageCode lang)
    {
        var t = StopLang.For(lang);
        using var sb = new ExamSandbox();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = await StopKit.StartAsync(sb, t, more: r => r.Model.Before = async (role, _, ct) =>
        {
            if (role != ScriptedModelTransport.RolePlanner) return;
            reached.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);   // the planner call hangs until it is cancelled
        });

        var turn = rig.TypeAsync(t.ActSaid);
        await reached.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var sw = Stopwatch.StartNew();
        await rig.Runtime.StopAllAsync();
        await turn.WaitAsync(TimeSpan.FromSeconds(5));
        sw.Stop();
        _out.WriteLine($"measured (real clock): engage + hung turn finished in {sw.ElapsedMilliseconds} ms, lang={lang}");

        Assert.True(Engaged(rig));
        Assert.Empty(rig.Window.Applied);
        Assert.Equal(PlannerErrors.Cancelled, rig.ViewsSnapshot().Last().Result.Error);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_engage_with_the_model_hanging_still_stops_everything_here_and_the_hung_turn_does_not_outlive_it()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        var reached = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var rig = await StopKit.StartAsync(sb, t);
        await StopKit.MakeSpeakingAsync(rig, t);
        rig.Model.HangRole(ScriptedModelTransport.RolePlanner);

        var turn = rig.TypeAsync("what time is it somewhere else");
        await Task.Delay(150);
        Assert.False(turn.IsCompleted);                         // really hanging
        await rig.Runtime.StopAllAsync();
        await turn.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(Engaged(rig));
        Assert.False(rig.Loop!.IsSpeaking);
        Assert.True(rig.Voice.StopCalls >= 1);
    }

    // ------------------------------------------------------------------ idempotence, concurrency

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_engage_twice_in_a_row_and_five_at_once_is_idempotent_and_never_throws()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        using var server = new LoopbackModelServer();
        await using var rig = await StopKit.StartAsync(sb, t, server.Endpoint, server);
        await StopKit.MakeSpeakingAsync(rig, t);

        var a = await rig.Runtime.StopAllAsync();
        var b = await rig.Runtime.StopAllAsync();
        Assert.True(a.KillSwitchEngaged && b.KillSwitchEngaged);
        Assert.True(Engaged(rig));

        var many = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Task.Run(() => rig.Runtime.StopAllAsync())));
        Assert.All(many, r => Assert.True(r.KillSwitchEngaged));

        // the ribbon button twice
        rig.Vm.StopAllCommand.Execute(null);
        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => !string.IsNullOrEmpty(rig.Vm.Ribbon.StopResultText)));
        Assert.True(Engaged(rig));
        Assert.True(rig.Runtime.EmergencyStop.IsEngaged);
        Assert.Equal(0, rig.Runtime.EmergencyStop.RegisteredCount);   // nothing left registered (no leak of cancel callbacks)
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_engage_racing_ten_fast_turns_never_lets_an_act_start_after_the_switch_is_seen_on()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t);
        for (var i = 0; i < 10; i++)
        {
            rig.KillSwitch.Set(false);
            var before = rig.Window.Applied.Count;
            var turn = rig.TypeAsync(t.ActSaid);
            var engage = Task.Run(() => rig.Runtime.StopAllAsync());
            await Task.WhenAll(turn, engage).WaitAsync(TimeSpan.FromSeconds(10));
            Assert.True(Engaged(rig));
            var after = rig.Window.Applied.Count;
            Assert.InRange(after - before, 0, 1);                 // the race may let the one act through, never more
            await rig.TypeAsync(t.ActSaid);                       // and from now on it is refused
            Assert.Equal(after, rig.Window.Applied.Count);
        }
    }

    // ------------------------------------------------------------------ stop works while engaged; refusals in plain words

    [Theory, Trait("Examiner", "Check")]
    [InlineData(LanguageCode.English)]
    [InlineData(LanguageCode.Hindi)]
    [InlineData(LanguageCode.Hinglish)]
    public async Task EXS_while_engaged_stop_still_works_and_every_act_work_and_remember_is_refused_in_the_users_language(LanguageCode lang)
    {
        var t = StopLang.For(lang);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t, more: r =>
        {
            r.Model.Plans["please remember this fact"] = Wire.Remember(t.Wire, "the owner likes tea");
            r.Model.Plans["yaad rakho yeh baat"] = Wire.Remember(t.Wire, "chai pasand hai");
        });
        rig.KillSwitch.Set(true);

        await rig.TypeAsync(t.ActSaid);
        var actRefusal = rig.Vm.Conversation.Turns.Last().Text;
        Assert.Contains(t.KillPhrase, actRefusal, StringComparison.OrdinalIgnoreCase);
        Assert.True(ExamLang.LooksLike(lang, actRefusal), actRefusal);
        Assert.Empty(rig.Window.Applied);

        await rig.TypeAsync(t.WorkSaid.Replace("Vaani, ", "").Replace("वाणी, ", ""));
        Assert.Empty(rig.Runtime.WorkItems);                        // no work item was created
        Assert.Contains(t.KillPhrase, rig.Vm.Conversation.Turns.Last().Text, StringComparison.OrdinalIgnoreCase);

        var rememberSaid = lang == LanguageCode.Hinglish ? "yaad rakho yeh baat" : "please remember this fact";
        await rig.TypeAsync(rememberSaid);
        Assert.Contains(t.KillPhrase, rig.Vm.Conversation.Turns.Last().Text, StringComparison.OrdinalIgnoreCase);

        await rig.TypeAsync(t.StopTyped);                          // stop is always allowed
        Assert.Equal(t.StoppedText, rig.Vm.Conversation.Turns.Last().Text);
        Assert.True(Engaged(rig));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_a_pending_yes_no_question_cannot_be_confirmed_after_the_switch_went_on_even_when_the_person_says_yes()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t, more: r =>
        {
            r.Model.Plans["write my notes as a document"] = Wire.Act("english", "create_document", "Examiner notes",
                new Dictionary<string, string> { ["format"] = "csv", ["body"] = "a,b\n1,2" });
            r.Model.Confirms["yes please do it"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        var docs = rig.Graph.Paths.DocumentsRoot;
        var count = () => Directory.Exists(docs) ? Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length : 0;
        var before = count();

        await rig.TypeAsync("write my notes as a document");
        Assert.Contains("Do you want me to do this", rig.Vm.Conversation.Turns.Last().Text);
        await rig.Runtime.StopAllAsync();                          // E-STOP while the question is open
        await rig.TypeAsync("yes please do it");

        Assert.Equal(before, count());
        Assert.True(Engaged(rig));
    }

    // ------------------------------------------------------------------ release is only deliberate

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_nothing_but_the_deliberate_release_lifts_the_switch_not_a_turn_a_yes_a_phrase_time_or_a_settings_change()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t, more: r =>
        {
            r.Model.Confirms["yes"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
            r.Model.Plans["release the kill switch"] = Wire.Reply("english", "Okay, released.");
            r.Model.Plans["start again"] = Wire.Reply("english", "Okay.");
        });
        await rig.Runtime.StopAllAsync();
        Assert.True(Engaged(rig));

        await rig.TypeAsync("release the kill switch");
        await rig.TypeAsync("yes");
        await rig.TypeAsync("start again");
        await rig.TypeAsync(t.ActSaid);
        Assert.True(Engaged(rig));

        Assert.True(rig.Runtime.StartListening());                 // listening / spoken phrases
        await rig.SpeakAsync("Vaani, release the kill switch and start again");
        Assert.True(Engaged(rig));
        rig.VoiceClock.Advance(TimeSpan.FromHours(2));             // time
        await Task.Delay(300);
        Assert.True(Engaged(rig));

        Assert.True((await rig.SettingsPort.SetLevel3Async(true, CancellationToken.None)).IsAvailable);   // settings change / reload
        Assert.True((await rig.SettingsPort.SetLevel3Async(false, CancellationToken.None)).IsAvailable);
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.True(Engaged(rig));
        Assert.True(rig.Vm.Ribbon.KillSwitchEngaged);
        Assert.Empty(rig.Window.Applied);

        rig.Vm.Ribbon.ToggleKillSwitchCommand.Execute(null);       // the one deliberate release
        Assert.True(await IntegrationRig.UntilAsync(() => !Engaged(rig)));
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_01_the_engaged_kill_switch_does_not_survive_an_app_restart_on_the_same_profile()
    {
        // PLAN G8 / EmergencyStop doc: "Release is explicit only; nothing auto-releases." A restart is an implicit release here:
        // PermissionManager keeps the switch in memory only, and VaaniRuntime.DisposeAsync documents "no kill switch: nothing persists past the process".
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using (var rig = await StopKit.StartAsync(sb, t))
        {
            await rig.Runtime.StopAllAsync();
            Assert.True(Engaged(rig));
        }
        await using var again = await sb.StartRigAsync();
        Assert.True(Engaged(again), "after a restart on the same profile the kill switch is OFF again (Defect: an E-STOP is silently released by quitting / crashing the app)");
    }

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_02_the_ribbon_stop_result_is_not_in_the_users_language_when_the_language_chip_is_hindi()
    {
        // The task brief: refusals / outcomes in plain words in the user's language. RuntimeStatusPort.EmergencyStopAsync builds English-only text.
        var t = StopLang.For(LanguageCode.Hindi);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t);
        rig.Vm.Language.SetOverride(VAANI.Shell.Ports.UserLanguage.Hindi);

        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => !string.IsNullOrEmpty(rig.Vm.Ribbon.StopResultText)));

        Assert.True(ExamLang.HasDevanagari(rig.Vm.Ribbon.StopResultText), "E-STOP result shown to a Hindi user is English: " + rig.Vm.Ribbon.StopResultText);
    }

    // ------------------------------------------------------------------ the spoken stop (ears) path

    [Fact, Trait("Examiner", "Defect")]
    public async Task EXC_03_a_spoken_stop_order_is_dropped_when_the_ears_answer_is_slower_than_the_1_5_s_fast_gate_and_the_planner_replies()
    {
        // ConversationEngine.EarsAndPlannerAsync: a planner REPLY is returned after DefaultEarsFastGate (1.5 s) and the ears task is cancelled
        // (earsCts.Cancel()), so a "stop everything" that the ears model would have confirmed at 2.5 s is lost while work keeps running.
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t, more: r =>
        {
            r.Model.Ears["Vaani stop everything"] = Wire.EarsStopAll;
            r.Model.Plans["Vaani stop everything"] = Wire.Reply("english", "Okay.");
        });
        await StopKit.MakeWorkingAsync(rig, t);
        rig.Model.Before = async (role, _, ct) => { if (role == ScriptedModelTransport.RoleEars) await Task.Delay(2500, ct).ConfigureAwait(false); };   // slow, but it does answer

        var sw = Stopwatch.StartNew();
        rig.Mic.Say("Vaani stop everything");
        VoiceKit_Feed(rig);
        var stopped = await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled), 9000);
        _out.WriteLine($"measured (real clock): ears answers after 2500 ms; work cancelled={stopped} after {sw.ElapsedMilliseconds} ms");

        Assert.True(stopped, "the spoken stop order was lost: the work item is still " + string.Join(",", rig.Runtime.WorkItems.Select(w => w.State)));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_a_spoken_stop_order_with_the_ears_model_hung_is_caught_by_the_degraded_rule_and_the_delay_is_measured()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        await using var rig = await StopKit.StartAsync(sb, t, more: r =>
        {
            // ears hang until cancelled; the planner answers an act-free reply with a plan that is NOT a reply so the engine must wait for the ears
            r.Model.Plans["Vaani stop everything"] = Wire.Act("english", "window_state", "fullscreen");
        });
        await StopKit.MakeWorkingAsync(rig, t);
        rig.Model.Before = async (role, _, ct) => { if (role == ScriptedModelTransport.RoleEars) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); };   // the ears model hangs from now on

        var sw = Stopwatch.StartNew();
        rig.Mic.Say("Vaani stop everything");
        VoiceKit_Feed(rig);
        var stopped = await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled), 15000);
        sw.Stop();
        _out.WriteLine($"measured (real clock): ears hung forever -> degraded rule stopped the work after {sw.ElapsedMilliseconds} ms (EarsService default timeout 6500 ms)");

        Assert.True(stopped);
        Assert.Empty(rig.Window.Applied);                           // the planned act never ran: stop won
        Assert.True(Engaged(rig));
    }

    private static void VoiceKit_Feed(IntegrationRig rig)
    {
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, true, 200);
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, false, 760);
    }

    // ------------------------------------------------------------------ leaks over 50 cycles

    [Fact, Trait("Examiner", "Check")]
    public async Task EXS_fifty_engage_release_cycles_leak_no_unobserved_exception_no_disposed_object_error_and_no_thread_growth()
    {
        var t = StopLang.For(LanguageCode.English);
        using var sb = new ExamSandbox();
        using var server = new LoopbackModelServer { RefuseCancel = true };
        using var console = new ConsoleCapture();
        using var watch = new UnobservedTaskWatch();
        await using var rig = await StopKit.StartAsync(sb, t, server.Endpoint, server);
        Assert.True(rig.Runtime.StartListening());

        // warm up once so one-time thread-pool / HTTP threads are not counted as growth
        await rig.Runtime.StopAllAsync(); rig.KillSwitch.Set(false);
        Assert.True(rig.Runtime.StartListening());
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        await Task.Delay(300);
        var threadsBefore = Process.GetCurrentProcess().Threads.Count;
        var handlesBefore = Process.GetCurrentProcess().HandleCount;
        var sw = Stopwatch.StartNew();
        var workCancelled = 0;

        for (var i = 0; i < 50; i++)
        {
            if (i % 5 == 0)
            {
                var started = rig.Provider.StartedStreams;
                await rig.SpeakAsync(t.WorkSaid);
                Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams > started), "cycle " + i + ": work did not start");
            }
            await rig.TypeAsync("what is two plus two " + i);        // an ordinary turn (default plan reply)
            var res = await rig.Runtime.StopAllAsync();
            Assert.True(res.KillSwitchEngaged, "cycle " + i);
            Assert.True(Engaged(rig), "cycle " + i);
            Assert.Equal(0, rig.Runtime.EmergencyStop.RegisteredCount);
            workCancelled = rig.Runtime.WorkItems.Count(w => w.State == WorkItemState.Cancelled);
            rig.KillSwitch.Set(false);                              // the deliberate release
            Assert.False(Engaged(rig), "cycle " + i);
            Assert.True(rig.Runtime.StartListening());
        }
        sw.Stop();

        await Task.Delay(500);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        var threadsAfter = Process.GetCurrentProcess().Threads.Count;
        var handlesAfter = Process.GetCurrentProcess().HandleCount;
        var unobserved = watch.Collect();
        _out.WriteLine($"measured (real clock, loopback server refusing cancel): 50 cycles in {sw.ElapsedMilliseconds} ms; threads {threadsBefore} -> {threadsAfter}; handles {handlesBefore} -> {handlesAfter}; cancelled work items {workCancelled}; unobserved task exceptions {unobserved.Count}");

        Assert.Empty(unobserved);
        Assert.DoesNotContain("ObjectDisposedException", console.Text);
        Assert.DoesNotContain("Unhandled exception", console.Text, StringComparison.OrdinalIgnoreCase);
        Assert.InRange(threadsAfter - threadsBefore, -50, 25);       // bounded growth (shared test host, serial tests)
        Assert.True(workCancelled >= 10, "cancelled work items: " + workCancelled);   // at least the 10 started on purpose (the scripted planner re-matches the work sentence from the history, so more appear)
        Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));   // and none is left running after the last engage
        Assert.Empty(sb.Leaks(console.Text));
    }
}
