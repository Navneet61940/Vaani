using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using VAANI.Shell;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using Xunit;

namespace VAANI.Tests.Shell.ViewModels;

public class ShellViewModelTests
{
    private static (MainViewModel vm, FakeConversation conv, FakeWork work, FakeStatus st, FakeVoice voice, FakeSettings set, FakeAvatarHost av) Make(bool attached = true)
    {
        var conv = new FakeConversation(); var work = new FakeWork(); var st = new FakeStatus();
        var voice = new FakeVoice(); var set = new FakeSettings(); var av = new FakeAvatarHost { IsRendererAttached = attached };
        var vm = ShellComposition.Create(conv, work, st, voice, set, av);
        return (vm, conv, work, st, voice, set, av);
    }

    // ---- turns, typed + voice ----
    [Fact]
    public async Task Typed_send_adds_user_turn_and_engine_turns_and_clears_input()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        vm.Conversation.InputText = "  hello  ";
        await vm.Conversation.SendAsync();
        Assert.Equal("", vm.Conversation.InputText);
        Assert.Equal(2, vm.Conversation.Turns.Count);
        Assert.True(vm.Conversation.Turns[0].IsUser);
        Assert.Equal("hello", conv.Sent[0].Text);
        Assert.Equal(InputSource.Typed, conv.Sent[0].Source);
        Assert.Equal("echo: hello", vm.Conversation.Turns[1].Text);
    }

    [Fact]
    public async Task Blank_input_sends_nothing_and_command_cannot_execute()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        vm.Conversation.InputText = "   ";
        Assert.False(vm.Conversation.SendCommand.CanExecute(null));
        await vm.Conversation.SendAsync();
        Assert.Empty(conv.Sent); Assert.Empty(vm.Conversation.Turns);
    }

    [Fact]
    public async Task Voice_entry_point_sends_as_voice_and_mic_shows_heard()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        vm.Mic.StartListening();
        await vm.Conversation.OnVoiceHeard("kya haal hai");
        Assert.Equal(InputSource.Voice, conv.Sent[0].Source);
        Assert.Equal(MicState.Heard, vm.Mic.State);
        Assert.Equal("kya haal hai", vm.Mic.HeardText);
    }

    [Fact]
    public async Task Voice_final_event_reaches_conversation_and_clears_caption()
    {
        var (vm, conv, _, _, voice, _, _) = Make();
        voice.Partial("kya ha");
        Assert.Equal("kya ha", vm.LiveCaption);
        voice.Final("kya haal hai");
        await Task.Delay(50);
        Assert.Equal("", vm.LiveCaption);
        Assert.Single(conv.Sent);
    }

    [Fact]
    public async Task Engine_turn_kinds_map_and_why_and_undo_work()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        conv.Handler = _ => PortResult<IReadOnlyList<ConversationTurn>>.Ok(new List<ConversationTurn>
        {
            new(PortTurnKind.Act, "opened it", "you asked", true, "tok1"),
            new(PortTurnKind.Work, "started", null, false, null, "job1"),
            new(PortTurnKind.Remember, "noted"),
        });
        vm.Conversation.InputText = "do"; await vm.Conversation.SendAsync();
        var t = vm.Conversation.Turns;
        Assert.Equal(new[] { TurnKind.Reply, TurnKind.Act, TurnKind.Work, TurnKind.Remember }, t.Select(x => x.Kind).ToArray());
        Assert.True(t[1].HasWhy); Assert.False(t[2].HasWhy);
        Assert.True(t[1].CanUndo);
        t[1].UndoCommand.Execute(null); await Task.Delay(50);
        Assert.Equal(new[] { "tok1" }, conv.Undone);
        Assert.False(t[1].CanUndo);
    }

    [Fact]
    public async Task Undo_unavailable_keeps_undo_and_says_why()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        conv.UndoResult = PortResult.Unavailable("undo log");
        conv.Handler = _ => PortResult<IReadOnlyList<ConversationTurn>>.Ok(new List<ConversationTurn> { new(PortTurnKind.Act, "x", "w", true, "t") });
        vm.Conversation.InputText = "a"; await vm.Conversation.SendAsync();
        vm.Conversation.Turns[1].UndoCommand.Execute(null); await Task.Delay(50);
        Assert.True(vm.Conversation.Turns[1].CanUndo);
        Assert.Contains("not available yet: undo log", vm.Conversation.StatusLine);
    }

    [Fact]
    public async Task Pushed_turns_from_engine_are_appended()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        conv.Push(new ConversationTurn(PortTurnKind.Reply, "done reading"));
        Assert.Single(vm.Conversation.Turns);
        await Task.CompletedTask;
    }

    // ---- unavailable ports speak in words ----
    [Fact]
    public async Task Unavailable_conversation_shows_reason_in_turn_and_status()
    {
        var vm = ShellComposition.Create();
        vm.Conversation.InputText = "hi"; await vm.Conversation.SendAsync();
        Assert.StartsWith("not available yet:", vm.Conversation.StatusLine);
        Assert.Contains("conversation engine", vm.Conversation.Turns.Last().Text);
        Assert.False(vm.Conversation.IsBusy);
    }

    [Fact]
    public async Task Throwing_port_becomes_words_not_a_crash()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        conv.Handler = _ => throw new InvalidOperationException("boom");
        vm.Conversation.InputText = "hi"; await vm.Conversation.SendAsync();
        Assert.Contains("boom", vm.Conversation.StatusLine);
        Assert.False(vm.Conversation.IsBusy);
    }

    [Fact]
    public async Task Unavailable_ribbon_and_voice_and_work_all_say_what_is_missing()
    {
        var vm = ShellComposition.Create();
        await vm.InitializeAsync();
        Assert.Contains("not available yet", vm.Ribbon.BrainText);
        Assert.Contains("not available yet", vm.Ribbon.PrivacyText);
        Assert.Contains("not available yet", vm.WorkTray.EmptyText);
        Assert.Contains("Mic off - not available yet", vm.Mic.Label);
        vm.Conversation.MicCommand.Execute(null); await Task.Delay(50);
        Assert.Equal(MicState.Off, vm.Mic.State);
        Assert.Contains("voice pack", vm.Conversation.StatusLine);
        Assert.Contains("not available yet", vm.Settings.UnavailableNotice);
    }

    // ---- work tray ----
    [Fact]
    public async Task Work_rows_listed_and_updated_in_place_and_removed()
    {
        var (vm, _, work, _, _, _, _) = Make();
        work.Jobs.Add(new WorkJobInfo("j1", "Read papers", "source 4 of 11", TimeSpan.FromSeconds(75), false, null));
        await vm.WorkTray.RefreshAsync();
        var row = vm.WorkTray.Rows.Single();
        Assert.Equal("1:15", row.ElapsedText);
        Assert.Equal(AvatarState.Working, vm.PresenceState);
        work.Jobs[0] = new WorkJobInfo("j1", "Read papers", "source 5 of 11", TimeSpan.FromSeconds(80), false, null);
        await vm.WorkTray.RefreshAsync();
        Assert.Same(row, vm.WorkTray.Rows.Single());
        Assert.Equal("source 5 of 11", row.ProgressSentence);
        work.Jobs.Clear(); await vm.WorkTray.RefreshAsync();
        Assert.Empty(vm.WorkTray.Rows);
        Assert.Equal(AvatarState.Idle, vm.PresenceState);
    }

    [Fact]
    public async Task Row_stop_calls_port_exactly_once_and_disables_button()
    {
        var (vm, _, work, _, _, _, _) = Make();
        work.Jobs.Add(new WorkJobInfo("j1", "t", "p", TimeSpan.Zero, false, null));
        await vm.WorkTray.RefreshAsync();
        var row = vm.WorkTray.Rows[0];
        row.StopCommand.Execute(null); row.StopCommand.Execute(null); await Task.Delay(50);
        Assert.Equal(new[] { "j1" }, work.Stopped);
        Assert.True(row.IsStopRequested); Assert.False(row.StopCommand.CanExecute(null));
    }

    [Fact]
    public async Task Row_stop_unavailable_reenables_and_reports()
    {
        var (vm, _, work, _, _, _, _) = Make();
        work.StopResult = PortResult.Unavailable("task queue");
        work.Jobs.Add(new WorkJobInfo("j1", "t", "p", TimeSpan.Zero, false, null));
        await vm.WorkTray.RefreshAsync();
        var row = vm.WorkTray.Rows[0];
        row.StopCommand.Execute(null); await Task.Delay(50);
        Assert.False(row.IsStopRequested);
        Assert.Contains("task queue", vm.WorkTray.Notice);
    }

    [Fact]
    public async Task Finished_row_shows_result_and_has_no_stop()
    {
        var (vm, _, work, _, _, _, _) = Make();
        work.Jobs.Add(new WorkJobInfo("j1", "t", "done", TimeSpan.FromMinutes(61), true, "3 sources"));
        await vm.WorkTray.RefreshAsync();
        var row = vm.WorkTray.Rows[0];
        Assert.True(row.IsFinished); Assert.Equal("3 sources", row.ResultSummary);
        Assert.Equal("1:01:00", row.ElapsedText);
        Assert.False(row.StopCommand.CanExecute(null));
    }

    [Fact]
    public async Task Stop_all_engages_estop_work_stop_and_speech_stop()
    {
        var (vm, _, work, st, voice, _, _) = Make();
        vm.StopAllCommand.Execute(null); await Task.Delay(100);
        Assert.Equal(1, st.EStops); Assert.Equal(1, work.StopAllCalls); Assert.Equal(1, voice.StopSpeaks);
        Assert.Same(vm.StopAllCommand, vm.Ribbon.StopAllCommand);
    }

    // ---- ribbon ----
    [Fact]
    public async Task Ribbon_reports_self_brain_stays_local_then_big_provider_left_machine()
    {
        var (vm, _, _, st, _, _, _) = Make();
        await vm.Ribbon.RefreshAsync();
        Assert.Equal("brain: self", vm.Ribbon.BrainText); Assert.False(vm.Ribbon.PrivacyLeftMachine);
        Assert.Contains("stays on your machine", vm.Ribbon.PrivacyText);
        st.Snapshot = new StatusSnapshot(BrainKind.Big, "Primary", true, "budget: 2 of 10", false);
        await vm.Ribbon.RefreshAsync();
        Assert.Equal("brain: big", vm.Ribbon.BrainText); Assert.Equal("provider: Primary", vm.Ribbon.ProviderText);
        Assert.True(vm.Ribbon.PrivacyLeftMachine); Assert.Equal("budget: 2 of 10", vm.Ribbon.BudgetText);
    }

    // ---- mic state machine ----
    public static IEnumerable<object[]> LegalMic => new[]
    {
        new object[] { MicState.Off, MicState.Listening }, new object[] { MicState.Listening, MicState.Heard },
        new object[] { MicState.Listening, MicState.Off }, new object[] { MicState.Heard, MicState.Off },
        new object[] { MicState.Heard, MicState.Listening },
    };
    public static IEnumerable<object[]> IllegalMic => new[]
    {
        new object[] { MicState.Off, MicState.Off }, new object[] { MicState.Off, MicState.Heard },
        new object[] { MicState.Listening, MicState.Listening }, new object[] { MicState.Heard, MicState.Heard },
    };

    private static MicViewModel MicIn(MicState s)
    {
        var m = new MicViewModel();
        if (s == MicState.Listening) m.StartListening();
        if (s == MicState.Heard) { m.StartListening(); m.Hear("x"); }
        return m;
    }

    [Theory, MemberData(nameof(LegalMic))]
    public void Mic_legal_transitions(MicState from, MicState to)
    {
        var m = MicIn(from);
        Assert.True(m.TryTransition(to, "words"));
        Assert.Equal(to, m.State);
        Assert.Equal(to == MicState.Heard ? "words" : "", m.HeardText);
    }

    [Theory, MemberData(nameof(IllegalMic))]
    public void Mic_illegal_transitions_leave_state_unchanged(MicState from, MicState to)
    {
        var m = MicIn(from); var before = m.Label;
        Assert.False(m.TryTransition(to, "w"));
        Assert.Equal(from, m.State); Assert.Equal(before, m.Label);
    }

    [Fact]
    public void Mic_label_and_notifications()
    {
        var m = new MicViewModel(); var seen = new List<string?>();
        m.PropertyChanged += (_, e) => seen.Add(e.PropertyName);
        Assert.Equal("Mic off", m.Label);
        m.StartListening(); Assert.Equal("Listening...", m.Label);
        m.Hear("नमस्ते"); Assert.Equal("Heard: नमस्ते", m.Label);
        Assert.Contains("State", seen); Assert.Contains("Label", seen);
    }

    [Fact]
    public async Task Mic_command_starts_then_stops_listening_via_port()
    {
        var (vm, _, _, _, voice, _, _) = Make();
        vm.Conversation.MicCommand.Execute(null); await Task.Delay(50);
        Assert.Equal(MicState.Listening, vm.Mic.State); Assert.Equal(AvatarState.Listening, vm.PresenceState);
        vm.Conversation.MicCommand.Execute(null); await Task.Delay(50);
        Assert.Equal(MicState.Off, vm.Mic.State);
        Assert.Equal(1, voice.Starts); Assert.Equal(1, voice.Stops);
    }

    // ---- language chip ----
    [Fact]
    public async Task Language_chip_cycles_and_override_travels_with_request()
    {
        // owner decision 2026-12-13: Hinglish is the default and the chip cycles Hinglish -> HI -> EN -> Hinglish (no Auto state)
        var (vm, conv, _, _, _, _, _) = Make();
        Assert.Equal("Hinglish", vm.Language.Label);
        vm.Language.CycleCommand.Execute(null); Assert.Equal("HI", vm.Language.Label);
        vm.Language.CycleCommand.Execute(null); Assert.Equal("EN", vm.Language.Label);
        vm.Conversation.InputText = "kaise ho"; await vm.Conversation.SendAsync();
        Assert.Equal(UserLanguage.English, conv.Sent[0].LanguageOverride);
        vm.Language.CycleCommand.Execute(null); Assert.Equal("Hinglish", vm.Language.Label);
        vm.Conversation.InputText = "again"; await vm.Conversation.SendAsync();
        Assert.Equal(UserLanguage.Hinglish, conv.Sent[1].LanguageOverride);
    }

    [Fact]
    public void Language_chip_never_shows_the_detected_language_and_syncs_with_settings()
    {
        // the detected language is information only now (it used to replace the label while the chip was on Auto)
        var (vm, _, _, _, _, _, _) = Make();
        vm.Language.SetDetected(UserLanguage.Hindi);
        Assert.Equal("Hinglish", vm.Language.Label); Assert.Equal(UserLanguage.Hinglish, vm.Language.Override);
        vm.Language.SetOverride(UserLanguage.English);
        Assert.Equal(UserLanguage.English, vm.Settings.SelectedLanguage);
        vm.Settings.SelectedLanguage = UserLanguage.Hinglish;
        Assert.Equal(UserLanguage.Hinglish, vm.Language.Override);
    }

    // ---- settings ----
    [Fact]
    public async Task Providers_default_off_and_level3_default_off_and_nothing_saved_on_load()
    {
        var (vm, _, _, _, _, set, _) = Make();
        Assert.Equal(4, vm.Settings.Providers.Count);
        Assert.All(vm.Settings.Providers, p => Assert.False(p.IsOn));
        Assert.False(vm.Settings.Level3Enabled);
        await vm.InitializeAsync();
        Assert.All(vm.Settings.Providers, p => Assert.False(p.IsOn));
        Assert.Empty(set.Saved);
    }

    [Fact]
    public async Task Toggling_provider_and_level3_saves_snapshot()
    {
        var (vm, _, _, _, _, set, _) = Make();
        vm.Settings.Providers.First(p => p.Name == "Claude").IsOn = true; await Task.Delay(50);
        vm.Settings.Level3Enabled = true; await Task.Delay(50);
        var last = set.Saved.Last();
        Assert.True(last.ProvidersOn["Claude"]); Assert.False(last.ProvidersOn["GPT"]); Assert.True(last.Level3Enabled);
    }

    [Fact]
    public async Task Loading_stored_settings_applies_without_saving()
    {
        var (vm, _, _, _, _, set, _) = Make();
        set.Stored = new ShellSettings(new Dictionary<string, bool> { ["GPT"] = true }, UserLanguage.Hindi, true);
        await vm.InitializeAsync();
        Assert.True(vm.Settings.Providers.First(p => p.Name == "GPT").IsOn);
        Assert.Equal(UserLanguage.Hindi, vm.Language.Override); Assert.True(vm.Settings.Level3Enabled);
        Assert.Empty(set.Saved);
    }

    [Fact]
    public void About_is_honest_and_avatar_is_labelled_interim()
    {
        var (vm, _, _, _, _, _, _) = Make();
        Assert.Equal("interim avatar", vm.Settings.InterimAvatarLabel);
        Assert.Contains("AI assistant, not a person", vm.Settings.AboutText);
    }

    // ---- main: navigation, first run, lens, avatar ----
    [Fact]
    public void Navigation_accepts_known_sections_only_and_first_run_dismisses()
    {
        var (vm, _, _, _, _, _, _) = Make();
        Assert.Equal("Talk", vm.CurrentSection);
        vm.NavigateCommand.Execute("Research"); Assert.Equal("Research", vm.CurrentSection);
        vm.NavigateCommand.Execute("research"); vm.NavigateCommand.Execute("Nope"); vm.NavigateCommand.Execute(null);
        Assert.Equal("Research", vm.CurrentSection);
        var first = ShellComposition.Create(showFirstRun: true);
        Assert.True(first.ShowFirstRun); first.DismissFirstRunCommand.Execute(null); Assert.False(first.ShowFirstRun);
    }

    [Fact]
    public void Screen_lens_toggle_raises_event_and_keeps_explanation()
    {
        var (vm, _, _, _, _, _, _) = Make(); var seen = new List<bool>();
        vm.ScreenLensToggled += seen.Add;
        vm.ToggleScreenLensCommand.Execute(null); vm.ScreenLensLastExplanation = "this is the save button";
        vm.ToggleScreenLensCommand.Execute(null);
        Assert.Equal(new[] { true, false }, seen);
        Assert.Equal("this is the save button", vm.ScreenLensLastExplanation);
    }

    [Fact]
    public async Task Presence_priority_and_push_to_avatar_host()
    {
        var (vm, conv, _, _, _, _, av) = Make();
        conv.Handler = _ => PortResult<IReadOnlyList<ConversationTurn>>.Ok(new List<ConversationTurn>());
        vm.Conversation.InputText = "a"; await vm.Conversation.SendAsync();
        Assert.Contains(AvatarState.Thinking, av.Pushed);
        vm.SetSpeaking(true); Assert.Equal(AvatarState.Speaking, vm.PresenceState);
        vm.SetSpeaking(false); Assert.Equal(AvatarState.Idle, vm.PresenceState);
        Assert.Equal(AvatarState.Idle, av.Pushed.Last());
    }

    [Fact]
    public void Missing_renderer_is_stated_in_words()
    {
        var (vm, _, _, _, _, _, av) = Make(attached: false);
        Assert.Contains("not available yet", vm.AvatarNotice); Assert.Equal(vm.AvatarNotice, av.Notice);
    }

    [Fact]
    public async Task Post_delegate_is_used_for_external_event_mutations()
    {
        var posted = 0; var voice = new FakeVoice();
        var vm = ShellComposition.Create(new FakeConversation(), new FakeWork(), new FakeStatus(), voice, new FakeSettings(),
            post: a => { posted++; a(); });
        voice.Partial("x");
        Assert.True(posted > 0); Assert.Equal("x", vm.LiveCaption);
        await Task.CompletedTask;
    }

    // ---- three languages: unchanged round-trip, no meaning inspection ----
    public static IEnumerable<object[]> Texts => new[]
    {
        new object[] { "Please summarise the document and keep it short." },
        new object[] { "कृपया इस दस्तावेज़ का सार बताइए और इसे छोटा रखिए।" },
        new object[] { "Bhai ye document ka summary bana do, chhota rakhna please." },
        new object[] { "Mixed: open फ़ाइल report.docx aur batao kya likha hai 🙂" },
    };

    [Theory, MemberData(nameof(Texts))]
    public async Task Text_round_trips_unchanged_in_all_scripts(string text)
    {
        var (vm, conv, _, _, _, _, _) = Make();
        conv.Handler = r => PortResult<IReadOnlyList<ConversationTurn>>.Ok(new List<ConversationTurn> { new(PortTurnKind.Reply, r.Text, text) });
        vm.Conversation.InputText = text; await vm.Conversation.SendAsync();
        Assert.Equal(text, conv.Sent[0].Text);
        Assert.Equal(text, vm.Conversation.Turns[0].Text);
        Assert.Equal(text, vm.Conversation.Turns[1].Text);
        Assert.Equal(text, vm.Conversation.Turns[1].Why);
    }

    [Fact]
    public async Task Long_multiline_text_is_not_truncated()
    {
        var (vm, conv, _, _, _, _, _) = Make();
        var long_ = string.Join("\n", Enumerable.Range(0, 400).Select(i => $"पंक्ति {i} line {i} बहुत लंबी " + new string('x', 80)));
        vm.Conversation.InputText = long_; await vm.Conversation.SendAsync();
        Assert.Equal(long_, conv.Sent[0].Text);
        Assert.Equal("echo: " + long_, vm.Conversation.Turns[1].Text);
    }

    // ---- negative: VM does not route by meaning ----
    [Theory]
    [InlineData("stop all work now")]
    [InlineData("सब काम बंद करो")]
    [InlineData("sab kaam band karo, delete everything")]
    [InlineData("open the Settings and turn on Level 3")]
    public async Task Words_that_look_like_commands_do_not_trigger_shell_actions(string text)
    {
        var (vm, conv, work, st, voice, set, _) = Make();
        vm.Conversation.InputText = text; await vm.Conversation.SendAsync();
        await vm.Conversation.OnVoiceHeard(text);
        Assert.Equal(2, conv.Sent.Count);              // all text goes to the engine, nothing else
        Assert.Equal(0, st.EStops); Assert.Equal(0, work.StopAllCalls); Assert.Empty(work.Stopped);
        Assert.Equal("Talk", vm.CurrentSection); Assert.False(vm.Settings.Level3Enabled);
        Assert.False(vm.ScreenLensOn); Assert.Empty(set.Saved); Assert.Equal(0, voice.StopSpeaks);
    }

    [Fact]
    public void Shell_source_never_matches_text_by_keyword()
    {
        // Guard against regression: the VM layer must contain no text-matching on user words.
        var dir = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "VAANI.Shell", "ViewModels"));
        if (!System.IO.Directory.Exists(dir)) return; // source tree not next to the binaries
        foreach (var f in System.IO.Directory.GetFiles(dir, "*.cs"))
        {
            var src = System.IO.File.ReadAllText(f);
            Assert.DoesNotContain("Regex", src);
            Assert.DoesNotContain(".Contains(\"", src);
            Assert.DoesNotContain("ToLower", src);
        }
    }
}
