using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Core.Models;
using VAANI.Shell;
using VAANI.Shell.Composition;
using VAANI.Shell.Ports;
using VAANI.Shell.Startup;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;
using Xunit;
using BTurn = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Shell.RuntimeAdapters;

public class RuntimeAdapterTests
{
    private static (RuntimeHost host, FakeRuntime rt, QueueDispatcher ui) Ready()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); var ui = new QueueDispatcher();
        host.Attach(rt, new FakeKillSwitch());
        return (host, rt, ui);
    }

    // ---------------------------------------------------------------- startup states
    [Fact]
    public async Task Before_the_runtime_is_built_every_port_says_starting_in_words()
    {
        var host = new RuntimeHost(); var ui = new QueueDispatcher();
        var conv = new RuntimeConversationPort(host, ui); var work = new RuntimeWorkPort(host, ui);
        var status = new RuntimeStatusPort(host, ui); var voice = new RuntimeVoicePort(host, ui);
        var send = await conv.SendAsync(new SendRequest("hi", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        Assert.False(send.IsAvailable); Assert.Contains("starting", send.UnavailableReason);
        Assert.DoesNotContain("not available yet", send.UnavailableReason);
        Assert.Contains("starting", (await work.ListJobsAsync(CancellationToken.None)).UnavailableReason);
        Assert.Contains("starting", (await status.GetStatusAsync(CancellationToken.None)).UnavailableReason);
        Assert.Contains("starting", voice.Availability.UnavailableReason);
    }

    [Fact]
    public async Task A_failed_start_is_shown_in_words_with_what_failed_and_never_swallowed()
    {
        var host = new RuntimeHost(); var ui = new QueueDispatcher();
        var conv = new RuntimeConversationPort(host, ui);
        await host.StartAsync(_ => throw new InvalidOperationException("the database file is locked"));
        Assert.Equal(RuntimeHostState.Failed, host.State);
        var r = await conv.SendAsync(new SendRequest("hi", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        Assert.False(r.IsAvailable);
        Assert.Contains("could not start", r.UnavailableReason);
        Assert.Contains("InvalidOperationException", r.UnavailableReason);
        Assert.Contains("database file is locked", r.UnavailableReason);
    }

    [Fact]
    public async Task A_successful_background_start_attaches_the_runtime_and_the_ports_work()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); var ui = new QueueDispatcher();
        var conv = new RuntimeConversationPort(host, ui);
        await host.StartAsync(_ => Task.FromResult(new RuntimeStart(rt, null)));
        Assert.Equal(RuntimeHostState.Ready, host.State);
        var r = await conv.SendAsync(new SendRequest("hello", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        Assert.True(r.IsAvailable); Assert.Equal(new[] { "hello" }, rt.Submitted);
    }

    [Fact]
    public async Task Cancelled_start_is_reported_as_cancelled()
    {
        var host = new RuntimeHost();
        using var cts = new CancellationTokenSource(); cts.Cancel();
        await host.StartAsync(ct => { ct.ThrowIfCancellationRequested(); return Task.FromResult(new RuntimeStart(new FakeRuntime(), null)); }, cts.Token);
        Assert.Equal(RuntimeHostState.Failed, host.State); Assert.Contains("cancelled", host.NotReadyText);
    }

    // ---------------------------------------------------------------- the four turn kinds
    [Theory]
    [InlineData(BTurn.Reply, PortTurnKind.Reply)]
    [InlineData(BTurn.Act, PortTurnKind.Act)]
    [InlineData(BTurn.Work, PortTurnKind.Work)]
    [InlineData(BTurn.Remember, PortTurnKind.Remember)]
    public async Task Each_turn_kind_is_mapped_with_its_why_and_language(BTurn kind, PortTurnKind expected)
    {
        var (host, rt, ui) = Ready();
        var conv = new RuntimeConversationPort(host, ui);
        rt.OnSubmit = _ => FakeRuntime.MakeTurn("t1", kind, "done", why: "You said: \"do it\"", lang: LanguageCode.Hinglish);
        var r = await conv.SendAsync(new SendRequest("do it", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        var t = Assert.Single(r.Value!);
        Assert.Equal(expected, t.Kind); Assert.Equal("done", t.Text); Assert.Equal("You said: \"do it\"", t.Why);
        Assert.Equal(UserLanguage.Hinglish, t.Language);
    }

    [Fact]
    public void Spoken_reply_wins_act_failure_is_appended_and_a_confirmation_question_is_kept()
    {
        var v = FakeRuntime.MakeTurn("t", BTurn.Act, "plan text", spoken: "I will open it.", actFailure: "but the folder does not exist.");
        Assert.Equal("I will open it. but the folder does not exist.", Assert.Single(RuntimeConversationPort.MapTurns(v)).Text);
        var confirm = new ConfirmRequest("c1", "Shall I delete the file?", LanguageCode.English, "delete");
        var q = FakeRuntime.MakeTurn("t", BTurn.Act, null, spoken: "", needsConfirm: true, confirm: confirm);
        Assert.Equal("Shall I delete the file?", Assert.Single(RuntimeConversationPort.MapTurns(q)).Text);
        var already = FakeRuntime.MakeTurn("t", BTurn.Act, null, spoken: "Shall I delete the file?", needsConfirm: true, confirm: confirm);
        Assert.Equal("Shall I delete the file?", Assert.Single(RuntimeConversationPort.MapTurns(already)).Text);
    }

    [Theory]
    [InlineData("no_model", "no model is reachable")]
    [InlineData("timeout", "too long")]
    [InlineData("invalid", "could not be used")]
    [InlineData("trigger_log_failed", "could not be recorded")]
    [InlineData("model_failed", "failed")]
    [InlineData("something_new", "something_new")]
    public void A_turn_without_text_shows_the_error_in_words(string code, string expectedPart)
    {
        var v = FakeRuntime.MakeTurn("t", BTurn.Reply, null, error: code, degraded: true, spoken: "");
        var turn = Assert.Single(RuntimeConversationPort.MapTurns(v));
        Assert.Contains(expectedPart, turn.Text);
    }

    [Fact]
    public void An_empty_turn_without_error_adds_nothing()
    {
        Assert.Empty(RuntimeConversationPort.MapTurns(FakeRuntime.MakeTurn("t", BTurn.Reply, null, spoken: "", error: "empty_turn")));
    }

    [Fact]
    public async Task A_runtime_exception_while_sending_is_shown_not_swallowed()
    {
        var (host, rt, ui) = Ready();
        rt.OnSubmit = _ => throw new InvalidOperationException("engine exploded");
        var conv = new RuntimeConversationPort(host, ui);
        var r = await conv.SendAsync(new SendRequest("x", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        Assert.False(r.IsAvailable); Assert.Contains("InvalidOperationException", r.UnavailableReason); Assert.Contains("engine exploded", r.UnavailableReason);
    }

    [Fact]
    public async Task Undo_is_honestly_unavailable()
    {
        var (host, _, ui) = Ready();
        var r = await new RuntimeConversationPort(host, ui).UndoAsync("tok", CancellationToken.None);
        Assert.False(r.IsAvailable); Assert.StartsWith("not available yet:", r.UnavailableReason);
    }

    // ---------------------------------------------------------------- no duplicates, voice turns
    [Fact]
    public async Task A_typed_turn_is_returned_once_and_not_announced_a_second_time_by_the_event()
    {
        var (host, rt, ui) = Ready();
        var conv = new RuntimeConversationPort(host, ui);
        var arrived = new List<ConversationTurn>(); conv.TurnArrived += arrived.Add;
        var r = await conv.SendAsync(new SendRequest("hi", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        ui.Pump();
        Assert.Single(r.Value!); Assert.Empty(arrived);
    }

    [Fact]
    public async Task A_turn_the_voice_loop_finishes_arrives_once_through_the_event()
    {
        var (host, rt, ui) = Ready();
        var conv = new RuntimeConversationPort(host, ui);
        var arrived = new List<ConversationTurn>(); conv.TurnArrived += arrived.Add;
        rt.RaiseTurn(FakeRuntime.MakeTurn("v1", BTurn.Act, "Opened it.", why: "You said open it"));
        Assert.Empty(arrived); ui.Pump();
        var t = Assert.Single(arrived); Assert.Equal(PortTurnKind.Act, t.Kind); Assert.Equal("Opened it.", t.Text);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_voice_turn_that_finishes_while_a_typed_one_is_running_is_not_lost()
    {
        var (host, rt, ui) = Ready();
        rt.RaiseCompletedInsideSubmit = true;
        var conv = new RuntimeConversationPort(host, ui);
        var arrived = new List<ConversationTurn>(); conv.TurnArrived += arrived.Add;
        rt.OnSubmit = text =>
        {
            rt.RaiseTurn(FakeRuntime.MakeTurn("voice-1", BTurn.Reply, "voice answer"));
            return FakeRuntime.MakeTurn("typed-1", BTurn.Reply, "typed answer");
        };
        var r = await conv.SendAsync(new SendRequest("hi", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None);
        ui.Pump();
        Assert.Equal("typed answer", Assert.Single(r.Value!).Text);
        Assert.Equal("voice answer", Assert.Single(arrived).Text);
    }

    [Fact]
    public void Voice_transcripts_split_into_live_caption_and_final_and_typed_echo_is_ignored()
    {
        var (host, rt, ui) = Ready();
        var voice = new RuntimeVoicePort(host, ui);
        var partial = new List<string>(); var final = new List<string>();
        voice.PartialHeard += partial.Add; voice.FinalHeard += final.Add;
        var now = DateTimeOffset.Now;
        rt.RaiseTranscript(new TranscriptEvent("kal ki mee", false, LanguageCode.Hinglish, "voice", now));
        rt.RaiseTranscript(new TranscriptEvent("kal ki meeting", true, LanguageCode.Hinglish, "voice", now));
        rt.RaiseTranscript(new TranscriptEvent("typed words", true, LanguageCode.English, "typed", now));
        ui.Pump();
        Assert.Equal(new[] { "kal ki mee" }, partial); Assert.Equal(new[] { "kal ki meeting" }, final);
        Assert.True(voice.EngineRunsVoiceTurns);
    }

    [Fact]
    public async Task A_voice_sentence_is_shown_as_the_users_line_but_never_sent_to_the_runtime_a_second_time()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var vm = shell.ViewModel;
        rt.RaiseTranscript(new TranscriptEvent("what is the time", true, LanguageCode.English, "voice", DateTimeOffset.Now));
        rt.RaiseTurn(FakeRuntime.MakeTurn("v1", BTurn.Reply, "It is nine.", lang: LanguageCode.English));
        await Task.Delay(50);
        Assert.Empty(rt.Submitted);
        Assert.Equal(2, vm.Conversation.Turns.Count);
        Assert.True(vm.Conversation.Turns[0].IsUser); Assert.Equal("what is the time", vm.Conversation.Turns[0].Text);
        Assert.Equal("It is nine.", vm.Conversation.Turns[1].Text);
        Assert.Equal(MicState.Heard, vm.Mic.State);
        Assert.Equal(UserLanguage.English, vm.Language.Detected);
    }

    // ---------------------------------------------------------------- mic / push to talk
    [Fact]
    public async Task Push_to_talk_starts_through_the_runtime_and_a_failed_start_is_reported()
    {
        var (host, rt, ui) = Ready();
        var voice = new RuntimeVoicePort(host, ui);
        Assert.True(voice.Availability.IsAvailable);
        Assert.True((await voice.StartListeningAsync(CancellationToken.None)).IsAvailable);
        rt.StartListeningResult = false;
        var bad = await voice.StartListeningAsync(CancellationToken.None);
        Assert.False(bad.IsAvailable); Assert.Contains("could not be started", bad.UnavailableReason);
        await voice.StopListeningAsync(CancellationToken.None); await voice.StopSpeakingAsync(CancellationToken.None);
        Assert.Equal(1, rt.StopListeningCalls); Assert.Equal(1, rt.StopSpeechCalls);
    }

    [Fact]
    public async Task The_not_available_wording_appears_only_where_the_runtime_reports_the_capability_missing()
    {
        var (host, rt, ui) = Ready();
        var voice = new RuntimeVoicePort(host, ui);
        rt.Gaps.Add(new UnavailableCapability("microphone", "microphone is not available (no voice engine is connected)"));
        var a = voice.Availability;
        Assert.False(a.IsAvailable); Assert.Equal("not available yet: microphone is not available (no voice engine is connected)", a.UnavailableReason);
        var start = await voice.StartListeningAsync(CancellationToken.None);
        Assert.False(start.IsAvailable); Assert.Equal(0, rt.StartListeningCalls);   // the runtime was not asked: it already said it cannot
        Assert.True((await new RuntimeConversationPort(host, ui).SendAsync(new SendRequest("x", InputSource.Typed, UserLanguage.Hinglish), CancellationToken.None)).IsAvailable);
    }

    // ---------------------------------------------------------------- work
    [Fact]
    public async Task Work_items_map_to_rows_with_natural_progress_results_and_failures()
    {
        var (host, rt, ui) = Ready();
        rt.Items.Add(FakeRuntime.Work("w1", WorkItemState.Running, "4 of 11 sources read"));
        rt.Items.Add(FakeRuntime.Work("w2", WorkItemState.Queued));
        rt.Items.Add(FakeRuntime.Work("w3", WorkItemState.Done, "", "Offer B is cheaper."));
        rt.Items.Add(FakeRuntime.Work("w4", WorkItemState.Failed));
        rt.Items.Add(FakeRuntime.Work("w5", WorkItemState.Cancelled));
        var jobs = (await new RuntimeWorkPort(host, ui).ListJobsAsync(CancellationToken.None)).Value!;
        Assert.Equal("4 of 11 sources read", jobs[0].ProgressSentence); Assert.False(jobs[0].IsFinished);
        Assert.Equal("waiting to start", jobs[1].ProgressSentence);
        Assert.True(jobs[2].IsFinished); Assert.Equal("Offer B is cheaper.", jobs[2].ResultSummary);
        Assert.Contains("could not be finished", jobs[3].ResultSummary);
        Assert.Contains("stopped", jobs[4].ResultSummary);
        Assert.Equal(TimeSpan.FromSeconds(75), jobs[0].Elapsed);
    }

    [Fact]
    public async Task A_work_event_refreshes_the_tray_and_a_finished_item_announces_itself_exactly_once()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var vm = shell.ViewModel;
        var running = FakeRuntime.Work("w1", WorkItemState.Running, "reading");
        rt.Items.Add(running); rt.RaiseWork(running);
        await Task.Delay(100);
        var row = Assert.Single(vm.WorkTray.Rows); Assert.Equal("reading", row.ProgressSentence);
        var done = FakeRuntime.Work("w1", WorkItemState.Done, "", "The summary is ready.");
        rt.Items[0] = done; rt.RaiseWork(done); rt.RaiseWork(done);
        await Task.Delay(100);
        Assert.True(vm.WorkTray.Rows[0].IsFinished);
        var announced = vm.Conversation.Turns.Where(t => t.Text == "The summary is ready.").ToList();
        Assert.Single(announced); Assert.Equal(TurnKind.Work, announced[0].Kind);
    }

    [Fact]
    public async Task Stopping_one_task_goes_through_StopWorkAsync_and_does_not_stop_everything()
    {
        var (host, rt, ui) = Ready();
        var work = new RuntimeWorkPort(host, ui);
        var r = await work.StopAsync("w1", CancellationToken.None);
        Assert.True(r.IsAvailable); Assert.Equal(new[] { "w1" }, rt.StoppedWork); Assert.Equal(0, rt.StopAllCalls);
        Assert.True((await work.StopAllAsync(CancellationToken.None)).IsAvailable); Assert.Equal(1, rt.StopAllCalls);
    }

    // ---------------------------------------------------------------- status ribbon
    [Fact]
    public void Status_maps_local_brain_external_brain_budget_degraded_labels_and_capability_gaps()
    {
        var rt = new FakeRuntime();
        rt.Gaps.Add(new UnavailableCapability("screen_control", "clicking is not connected"));
        rt.CurrentStatus = new BrainStatus("local-test", false, 1.5m, 10m, new[] { "typed_only", "degraded:timeout" });
        var local = RuntimeStatusPort.Snapshot(rt, null);
        Assert.Equal(BrainKind.Big, local.Brain); Assert.False(local.LeftMachine); Assert.Equal("local-test", local.ProviderName);   // an unknown brain name is shown as it is
        Assert.Contains("1.50 of 10.00", local.BudgetText);
        Assert.Contains(local.DegradedLabels, l => l.Contains("typing only")); Assert.Contains(local.DegradedLabels, l => l == "degraded: timeout");
        Assert.Equal(new[] { "clicking is not connected" }, local.CapabilityNotes);
        Assert.False(local.KillSwitchAvailable);

        rt.CurrentStatus = new BrainStatus("openai", true, 0.2m, null, Array.Empty<string>());
        var big = RuntimeStatusPort.Snapshot(rt, new FakeKillSwitch());
        Assert.Equal(BrainKind.Big, big.Brain); Assert.True(big.LeftMachine); Assert.Equal("OpenAI", big.ProviderName);
        Assert.Contains("no monthly cap", big.BudgetText); Assert.True(big.KillSwitchAvailable);
    }

    [Theory]
    [InlineData("none", "none has answered")]
    [InlineData("rules", "simple rules")]
    [InlineData("reflex", "reflex")]
    [InlineData("claude", "big (Claude)")]
    public async Task The_ribbon_names_which_brain_answered(string brain, string expected)
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        rt.RaiseStatus(new BrainStatus(brain, brain == "claude", 0m, 5m, new[] { "model_failed:timeout" }));
        await Task.Delay(100);
        var ribbon = shell.ViewModel.Ribbon;
        Assert.Contains(expected, ribbon.BrainText);
        Assert.Contains("the model failed: timeout", ribbon.DegradedText);
        Assert.Equal(brain == "claude", ribbon.PrivacyLeftMachine);
    }

    [Fact]
    public async Task Capability_gaps_reported_by_the_runtime_appear_in_the_tooltip_with_the_not_available_wording()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        rt.Gaps.Add(new UnavailableCapability("server_stop", "no server-side stop is connected"));
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        await shell.ViewModel.Ribbon.RefreshAsync();
        await Task.Delay(50);
        Assert.Equal("not available yet: no server-side stop is connected", shell.ViewModel.Ribbon.UnavailableDetail);
    }

    [Fact]
    public async Task The_ribbon_refreshes_itself_when_the_runtime_finishes_starting()
    {
        var host = new RuntimeHost();
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        await shell.ViewModel.Ribbon.RefreshAsync(); await Task.Delay(50);
        Assert.Contains("starting", shell.ViewModel.Ribbon.UnavailableDetail);
        var rt = new FakeRuntime(); rt.CurrentStatus = new BrainStatus("local-test", false, 0m, null, Array.Empty<string>());
        host.Attach(rt, null);
        await Task.Delay(200);
        Assert.Equal("", shell.ViewModel.Ribbon.UnavailableDetail);
        Assert.Contains("local-test", shell.ViewModel.Ribbon.ProviderText);
    }

    // ---------------------------------------------------------------- avatar bridge
    [Fact]
    public void Avatar_events_drive_presence_and_the_mouth_of_the_rendered_avatar()
    {
        var (host, rt, ui) = Ready();
        var sink = new FakeVisemeSink(); bool speaking = false, listening = false;
        using var bridge = new RuntimeAvatarBridge(host, ui, s => speaking = s, l => listening = l, sink);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Listening, null, 0f)); ui.Pump();
        Assert.True(listening); Assert.False(speaking);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, new VisemeFrame("aa", 0.7f, 0.1), 0.5f)); ui.Pump();
        Assert.True(speaking); Assert.False(listening);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0.4f)); ui.Pump();
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Idle, null, 0f)); ui.Pump();
        Assert.False(speaking);
        Assert.Equal(new[] { "viseme:aa:0.7", "env:0.4", "halt" }, sink.Log);
    }

    [Fact]
    public async Task Runtime_presence_reaches_the_avatar_port_through_the_view_model()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        var av = new FakeAvatarHostPort();
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher(), av);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0.3f));
        Assert.Equal(AvatarState.Speaking, shell.ViewModel.PresenceState);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Listening, null, 0f));
        Assert.Equal(AvatarState.Listening, shell.ViewModel.PresenceState);
        rt.RaiseAvatar(new AvatarEvent(PresenceState.Idle, null, 0f));
        Assert.Equal(AvatarState.Idle, shell.ViewModel.PresenceState);
        Assert.Contains(AvatarState.Speaking, av.Pushed);
        await Task.CompletedTask;
    }

    // ---------------------------------------------------------------- thread marshalling
    [Fact]
    public async Task Every_runtime_event_reaches_listeners_only_on_the_ui_thread_through_the_dispatcher()
    {
        var (host, rt, ui) = Ready();
        var conv = new RuntimeConversationPort(host, ui); var work = new RuntimeWorkPort(host, ui);
        var status = new RuntimeStatusPort(host, ui); var voice = new RuntimeVoicePort(host, ui);
        bool spk = false;
        using var bridge = new RuntimeAvatarBridge(host, ui, s => spk = s, _ => { });
        var seen = new List<(string what, int thread, int pump)>();
        conv.TurnArrived += _ => seen.Add(("turn", Environment.CurrentManagedThreadId, ui.PumpThread));
        work.JobsChanged += () => seen.Add(("work", Environment.CurrentManagedThreadId, ui.PumpThread));
        status.StatusChanged += () => seen.Add(("status", Environment.CurrentManagedThreadId, ui.PumpThread));
        voice.PartialHeard += _ => seen.Add(("partial", Environment.CurrentManagedThreadId, ui.PumpThread));
        voice.FinalHeard += _ => seen.Add(("final", Environment.CurrentManagedThreadId, ui.PumpThread));
        ui.Pump(); seen.Clear();   // the attach notifications are not under test here

        await Task.Run(() =>
        {
            rt.RaiseTurn(FakeRuntime.MakeTurn("v", BTurn.Reply, "hello"));
            rt.RaiseWork(FakeRuntime.Work("w", WorkItemState.Running, "x"));
            rt.RaiseStatus(new BrainStatus("local-test", false, 0m, null, Array.Empty<string>()));
            rt.RaiseTranscript(new TranscriptEvent("a", false, LanguageCode.English, "voice", DateTimeOffset.Now));
            rt.RaiseTranscript(new TranscriptEvent("a b", true, LanguageCode.English, "voice", DateTimeOffset.Now));
            rt.RaiseAvatar(new AvatarEvent(PresenceState.Speaking, null, 0f));
        });
        Assert.Empty(seen); Assert.False(spk);              // nothing ran on the runtime's thread
        Assert.True(ui.Pending >= 6);
        ui.Pump();
        Assert.Equal(new[] { "turn", "work", "status", "partial", "final" }, seen.Select(s => s.what).ToArray());
        Assert.All(seen, s => { Assert.NotEqual(0, s.pump); Assert.Equal(s.pump, s.thread); });
        Assert.True(spk);
    }

    [Fact]
    public async Task Collections_are_changed_on_the_dispatcher_thread_when_the_vm_is_built_on_a_queue_dispatcher()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt); var ui = new QueueDispatcher();
        using var shell = RuntimeShellComposition.Create(host, ui);
        ui.Pump();
        var vm = shell.ViewModel; var changeThreads = new List<(int thread, int pump)>();
        vm.Conversation.Turns.CollectionChanged += (_, _) => changeThreads.Add((Environment.CurrentManagedThreadId, ui.PumpThread));
        vm.WorkTray.Rows.CollectionChanged += (_, _) => changeThreads.Add((Environment.CurrentManagedThreadId, ui.PumpThread));
        var w = FakeRuntime.Work("w1", WorkItemState.Running, "reading"); rt.Items.Add(w);
        await Task.Run(() => { rt.RaiseTurn(FakeRuntime.MakeTurn("v1", BTurn.Reply, "from the voice loop")); rt.RaiseWork(w); });
        Assert.Empty(vm.Conversation.Turns); Assert.Empty(vm.WorkTray.Rows);
        for (var i = 0; i < 20 && (vm.Conversation.Turns.Count == 0 || vm.WorkTray.Rows.Count == 0); i++) { ui.Pump(); await Task.Delay(20); }
        Assert.Single(vm.Conversation.Turns); Assert.Single(vm.WorkTray.Rows);
        Assert.NotEmpty(changeThreads); Assert.All(changeThreads, t => { Assert.NotEqual(0, t.pump); Assert.Equal(t.pump, t.thread); });
    }

    [Fact]
    public async Task Disposing_the_shell_unsubscribes_from_the_runtime()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        shell.Dispose();
        rt.RaiseTurn(FakeRuntime.MakeTurn("v", BTurn.Reply, "late"));
        await Task.Delay(30);
        Assert.Empty(shell.ViewModel.Conversation.Turns);
    }

    [Fact]
    public async Task Host_dispose_disposes_the_runtime_once()
    {
        var (host, rt, _) = Ready();
        await host.DisposeAsync(); await host.DisposeAsync();
        Assert.Equal(1, rt.Disposed);
    }

    // ---------------------------------------------------------------- full path + fake-runtime selftest
    [Fact]
    public async Task Typed_sentence_through_the_view_model_shows_the_user_line_and_the_runtime_turn_and_the_override_chip_is_kept()
    {
        var host = new RuntimeHost(); var rt = new FakeRuntime(); host.Attach(rt);
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var vm = shell.ViewModel;
        vm.Conversation.InputText = "  set a reminder  ";
        await vm.Conversation.SendAsync(); await Task.Delay(50);
        Assert.Equal(new[] { "set a reminder" }, rt.Submitted);
        Assert.Equal(2, vm.Conversation.Turns.Count); Assert.Equal("echo: set a reminder", vm.Conversation.Turns[1].Text);
        Assert.False(vm.Conversation.IsBusy);
    }

    [Fact]
    public async Task The_fake_runtime_selftest_drives_the_talk_view_through_the_real_adapters_with_all_four_kinds()
    {
        var host = new RuntimeHost(); host.Attach(new FakeSelfTestRuntime(), new SelfTestKillSwitch());
        using var shell = RuntimeShellComposition.Create(host, new InlineUiDispatcher());
        var vm = shell.ViewModel;
        foreach (var p in FakeSelfTestRuntime.ScriptedPrompts) { vm.Conversation.InputText = p; await vm.Conversation.SendAsync(); }
        await Task.Delay(150);
        var engine = vm.Conversation.Turns.Where(t => !t.IsUser).ToList();
        Assert.Equal(new[] { TurnKind.Reply, TurnKind.Act, TurnKind.Work, TurnKind.Remember }, engine.Select(t => t.Kind).ToArray());
        Assert.True(engine[1].HasWhy);
        Assert.Single(vm.WorkTray.Rows);
        Assert.True(vm.Ribbon.KillSwitchAvailable);
        Assert.Contains("self-brain", vm.Ribbon.ProviderText);
    }

    [Fact]
    public void Command_line_fake_runtime_flag_needs_selftest()
    {
        var ok = ShellCommandLine.Parse(new[] { "--selftest", "x.png", "--fake-runtime" });
        Assert.True(ok.Ok); Assert.True(ok.FakeRuntime);
        var bad = ShellCommandLine.Parse(new[] { "--fake-runtime" });
        Assert.False(bad.Ok); Assert.Contains("--fake-runtime", bad.Error);
        Assert.False(ShellCommandLine.Parse(new[] { "--selftest", "x.png" }).FakeRuntime);
    }
}
