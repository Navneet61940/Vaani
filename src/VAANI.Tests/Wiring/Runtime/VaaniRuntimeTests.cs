// W4Aa: full-loop scenarios through VaaniRuntime (typed turns in English, Hindi, Hinglish), persistence across a runtime restart,
// failing DB = refuse to act, model down = degraded label, status ribbon, unavailable list, E-STOP ordering. Fakes only.
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Tests.BrainConversation;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Wiring.Runtime;

public class VaaniRuntimeTests
{
    public static TheoryData<LanguageCode, string, string, string> Langs => new()
    {
        { LanguageCode.English, "english", "please open notepad", "Sure, I can help with that." },
        { LanguageCode.Hindi, "hindi", "कृपया नोटपैड खोलिए", "ज़रूर, मैं मदद करती हूँ।" },
        { LanguageCode.Hinglish, "hinglish", "kripya notepad kholiye", "Zaroor, main madad karti hoon." },
    };

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task Reply_turn_returns_the_reply_in_the_users_language_and_logs_nothing(LanguageCode lang, string wire, string text, string reply)
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans[text] = Kit.Reply(wire, reply);
        await fx.OpenAsync(t);
        var view = await fx.Runtime.SubmitTextAsync(text);
        Assert.Equal(TurnKind.Reply, view.Result.Kind);
        Assert.Equal(lang, view.Result.Language);
        Assert.Equal(reply, view.SpokenReply);
        Assert.Null(view.ActFailure);
        Assert.False(view.NeedsConfirmation);
        Assert.Single(fx.Turns);
        Assert.Equal(view.TurnId, fx.Turns[0].TurnId);
        Assert.Equal(text, fx.Transcripts.Single(x => x.Source == "typed").Text);
        Assert.Equal(PresenceState.Idle, fx.Runtime.Presence);
        Assert.Equal(0, fx.TriggerLog.Count());
        Assert.Contains(fx.Avatars, a => a.Presence == PresenceState.Thinking);
    }

    [Theory]
    [MemberData(nameof(Langs))]
    public async Task Act_turn_runs_the_action_and_records_the_trigger_with_the_turn_id(LanguageCode lang, string wire, string text, string reply)
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans[text] = Kit.Act(wire, "window_state", "notepad", why: "the user asked to open notepad", reply: reply);
        await fx.OpenAsync(t);
        var view = await fx.Runtime.SubmitTextAsync(text);
        Assert.Equal(TurnKind.Act, view.Result.Kind);
        Assert.Equal(1, fx.Window.Runs);
        Assert.Null(view.ActFailure);
        var rows = fx.TriggerLog.ReadByTurn(view.TurnId);
        var row = Assert.Single(rows);
        Assert.Equal(TurnKind.Act, row.Entry.Kind);
        Assert.Equal(text, row.Entry.Trigger.Value);
        Assert.Equal(TriggerSource.UserWords, row.Entry.Trigger.Source);
        Assert.Equal("the user asked to open notepad", row.Entry.Why);
        Assert.Contains("window_state", row.Entry.Summary);
    }

    [Fact]
    public async Task Work_and_remember_turns_are_routed_logged_and_survive_a_restart_of_the_runtime()
    {
        using var t = new W4aTemp();
        string turnWork, turnMem;
        await using (var fx = new RtFx())
        {
            fx.Plans["kal ka report banao"] = Kit.Work("hinglish", "kal ka report banao");
            fx.Plans["मेरा नाम राहुल है, याद रखना"] = Kit.Remember("hindi", "मेरा नाम राहुल है");
            await fx.OpenAsync(t);
            var w = await fx.Runtime.SubmitTextAsync("kal ka report banao");
            turnWork = w.TurnId;
            await fx.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(TurnKind.Work, w.Result.Kind);
            Assert.Single(fx.Runtime.WorkItems);
            Assert.Contains(fx.WorkEvents, e => e.State is WorkItemState.Running or WorkItemState.Queued);
            var m = await fx.Runtime.SubmitTextAsync("मेरा नाम राहुल है, याद रखना");
            turnMem = m.TurnId;
            Assert.Equal(("preferences", "मेरा नाम राहुल है"), fx.Memory.Saved.Single());
            Assert.Equal(2, fx.TriggerLog.Count());
        } // dispose = shutdown (cancels the running work)

        SqliteConnection.ClearAllPools();
        await using var fx2 = new RtFx();
        await fx2.OpenAsync(t);                 // a new runtime on the same data dir
        Assert.Equal(2, fx2.TriggerLog.Count());
        Assert.Equal(TurnKind.Work, fx2.TriggerLog.ReadByTurn(turnWork).Single().Entry.Kind);
        Assert.Equal("मेरा नाम राहुल है, याद रखना", fx2.TriggerLog.ReadByTurn(turnMem).Single().Entry.Trigger.Value);
        // and the new runtime keeps appending after the old rows
        fx2.Plans["open it"] = Kit.Act("english", "window_state", "x");
        var v = await fx2.Runtime.SubmitTextAsync("open it");
        Assert.Equal(3, fx2.TriggerLog.Count());
        Assert.NotEqual(turnWork, v.TurnId);
    }

    [Fact]
    public async Task Failing_database_makes_the_runtime_refuse_to_act()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["open notepad"] = Kit.Act("english", "window_state", "notepad");
        await fx.OpenAsync(t);
        using (var c = new SqliteConnection(fx.Db.ConnectionString))
        {
            c.Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DROP TRIGGER trigger_log_no_delete; DROP TABLE trigger_log;";
            cmd.ExecuteNonQuery();
        }
        var view = await fx.Runtime.SubmitTextAsync("open notepad");
        Assert.Equal(ConversationErrors.TriggerLogFailed, view.Result.Error);
        Assert.Equal(0, fx.Window.Runs);                                  // nothing was executed
        Assert.Null(view.Result.Action);
        Assert.Contains("trigger_log_failed", fx.Runtime.CurrentStatus.DegradedFlags);
    }

    [Fact]
    public async Task Model_down_is_labelled_degraded_in_the_ribbon_and_nothing_is_invented()
    {
        using var t = new W4aTemp();
        var tr = new W4aTransport { Throw = new HttpRequestException("connection refused") };
        var g = await W4aGateway.OpenAsync(t, tr);
        await using var fx = new RtFx();
        var d = new ModelDelegates(g.Hub);
        fx.PlannerOverride = d.For(ModelRole.Planner);
        await fx.OpenAsync(t);
        // wire the real gateway activity into a second runtime so the ribbon uses it
        var engine = new ConversationEngine(new ModelConversationPlanner(d.For(ModelRole.Planner)), fx.TriggerLog);
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, g.Activity, null, g.Hub,
            liveUnavailable: () => g.Hub.State!.LocalOrder.Count == 0 ? new[] { new UnavailableCapability("no_model", "no model is reachable") } : Array.Empty<UnavailableCapability>());
        var view = await rt.SubmitTextAsync("what is the weather like");
        Assert.True(view.Result.Degraded);
        Assert.Equal(TurnOutcomeBy.Rules, view.Result.By);
        Assert.Equal(TurnKind.Reply, view.Result.Kind);
        Assert.Equal("none", rt.CurrentStatus.BrainName);
        Assert.False(rt.CurrentStatus.LeftMachine);
        Assert.Contains(rt.CurrentStatus.DegradedFlags, f => f.StartsWith("degraded:"));
        Assert.Contains(rt.CurrentStatus.DegradedFlags, f => f.StartsWith("model_failed:local-test"));
        Assert.DoesNotContain(W4aKit.Sentinel, string.Join("|", rt.CurrentStatus.DegradedFlags));
        Assert.True(rt.TypedOnly);
    }

    [Fact]
    public async Task Through_the_real_gateway_the_ribbon_names_the_local_brain_and_shows_budget_and_cap()
    {
        using var t = new W4aTemp();
        var tr = new W4aTransport { Respond = _ => new HttpTransportResponse(200, W4aTransport.OpenAiBody(Kit.Reply("hinglish", "Haan, bolo."))) };
        var g = await W4aGateway.OpenAsync(t, tr);
        await g.Store.SetMonthlyCapAsync(7.5m);
        await g.Hub.ReloadAsync();
        await using var fx = new RtFx();
        await fx.OpenAsync(t);
        var d = new ModelDelegates(g.Hub);
        var engine = new ConversationEngine(new ModelConversationPlanner(d.For(ModelRole.Planner)), fx.TriggerLog);
        var seen = new List<BrainStatus>();
        await using var rt = new VaaniRuntime(engine, fx.Executor, fx.TriggerLog, g.Activity, null, g.Hub);
        rt.Status += s => { lock (seen) seen.Add(s); };
        var view = await rt.SubmitTextAsync("bhai kya haal hai aaj");
        Assert.Equal("Haan, bolo.", view.SpokenReply);
        Assert.Equal("local-test", rt.CurrentStatus.BrainName);
        Assert.False(rt.CurrentStatus.LeftMachine);
        Assert.Equal(0m, rt.CurrentStatus.BudgetUsed);
        Assert.Equal(7.5m, rt.CurrentStatus.MonthlyCap);
        Assert.NotEmpty(seen);
        Assert.Equal(1, tr.Calls.Count(c => c.Url.Host == "127.0.0.1"));
    }

    [Fact]
    public async Task Unavailable_list_says_in_words_what_is_missing_and_typed_only_is_true()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        await fx.OpenAsync(t, withVoice: false, live: () => new[] { new UnavailableCapability("no_model", "no model is reachable") });
        var ids = fx.Runtime.Unavailable.Select(u => u.Id).ToList();
        Assert.Contains("microphone", ids);
        Assert.Contains("speech_to_text", ids);
        Assert.Contains("text_to_speech", ids);
        Assert.Contains("no_model", ids);
        Assert.All(fx.Runtime.Unavailable, u => Assert.True(u.PlainReason.Length > 10));
        Assert.True(fx.Runtime.TypedOnly);
        Assert.False(fx.Runtime.StartListening());
        Assert.Contains("typed_only", fx.Runtime.CurrentStatus.DegradedFlags);
    }

    [Fact]
    public async Task With_a_voice_channel_listening_starts_and_voice_turns_are_handled_for_the_loop_to_speak()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["abhi mausam kaisa hai"] = Kit.Reply("hinglish", "Mausam saaf hai.");
        await fx.OpenAsync(t, withVoice: true);
        Assert.False(fx.Runtime.TypedOnly);
        Assert.True(fx.Runtime.StartListening());
        Assert.Equal(PresenceState.Listening, fx.Runtime.Presence);
        Assert.Contains(fx.Runtime.Unavailable, u => u.Id == "mouth_shapes");

        // a caption is displayed but never starts a turn on its own
        fx.Voice!.RaiseTranscript(new TranscriptEvent("abhi mausam kaisa hai", true, LanguageCode.Hinglish, "voice", DateTimeOffset.UtcNow));
        Assert.Contains(fx.Transcripts, x => x.Source == "voice");
        Assert.Empty(fx.Turns);

        var res = await fx.Runtime.HandleVoiceTurnAsync("abhi mausam kaisa hai", LanguageCode.Hinglish, default);
        Assert.Equal("Mausam saaf hai.", res.ReplyText);
        Assert.Equal(LanguageCode.Hinglish, res.ReplyLanguage);
        Assert.False(res.StopAll);
        Assert.Single(fx.Turns);

        fx.Voice.StartResult = false;
        Assert.False(fx.Runtime.StartListening());
    }

    [Theory]
    [InlineData("english", "stop everything now")]
    [InlineData("hindi", "सब कुछ रोक दो")]
    [InlineData("hinglish", "sab kuch ruk jao")]
    public async Task Estop_stops_this_side_first_and_the_server_side_last(string wire, string text)
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["start the long report"] = Kit.Work(wire, "long report");
        fx.Ears[text] = Kit.EarsStopAll;
        fx.Plans[text] = Kit.Reply(wire, "never reached");
        await fx.OpenAsync(t, withVoice: true);
        await fx.Runtime.SubmitTextAsync("start the long report");
        await fx.Work.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(fx.Runtime.StartListening());
        lock (fx.Log) fx.Log.Clear();

        var view = await fx.Runtime.SubmitTextAsync(text);          // a spoken / typed stop order goes through the engine's ears
        Assert.Equal("stop_all", view.Result.Action?.Action);
        Assert.False(string.IsNullOrWhiteSpace(view.SpokenReply));
        List<string> log; lock (fx.Log) log = fx.Log.ToList();
        var server = log.IndexOf("server");
        Assert.True(server >= 0);
        Assert.Equal(log.Count - 1, log.LastIndexOf("server"));      // server is the LAST step
        foreach (var step in new[] { "work-cancelled", "speech", "lipsync", "listening" })
            Assert.True(log.IndexOf(step) is >= 0 and var i && i < server, $"{step} must come before server: {string.Join(",", log)}");
        Assert.All(fx.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
    }

    [Fact]
    public async Task StopAll_directly_cancels_an_in_flight_turn_stops_voice_then_the_server_and_ends_idle()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        fx.PlannerOverride = async (_, ct) => { started.TrySetResult(); await Task.Delay(Timeout.Infinite, ct); return ""; };
        await fx.OpenAsync(t, withVoice: true);
        var pending = fx.Runtime.SubmitTextAsync("something slow");
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(PresenceState.Thinking, fx.Runtime.Presence);

        await fx.Runtime.StopAllAsync();
        var view = await pending.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(view.Result.Degraded);
        Assert.Equal(PlannerErrors.Cancelled, view.Result.Error);
        Assert.Equal(PresenceState.Idle, fx.Runtime.Presence);
        List<string> log; lock (fx.Log) log = fx.Log.ToList();
        Assert.Equal("server", log[^1]);
        Assert.True(log.IndexOf("voice-stop-speech") < log.IndexOf("server"));
        Assert.True(log.IndexOf("voice-stop-listening") < log.IndexOf("server"));
        fx.Runtime.StopAll();                                        // the sync wrapper works and is idempotent
    }

    [Fact]
    public async Task Level3_action_is_held_for_confirmation_and_the_request_is_raised()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.Plans["click the button"] = Kit.Act("english", "screen_click", "ok", args: new() { ["x"] = "10", ["y"] = "20" });
        await fx.OpenAsync(t);
        var view = await fx.Runtime.SubmitTextAsync("click the button");
        Assert.True(view.NeedsConfirmation);
        Assert.NotNull(view.Confirm);
        Assert.Equal(0, fx.Click.Runs);
        Assert.Equal(view.Confirm!.Id, fx.Confirms.Single().Id);
        Assert.Equal(1, fx.TriggerLog.Count()); // the decision itself is on record even though it is held
    }

    [Fact]
    public async Task Dispose_is_idempotent_and_further_turns_are_refused()
    {
        using var t = new W4aTemp();
        var fx = new RtFx();
        await fx.OpenAsync(t, withVoice: true);
        await fx.Runtime.DisposeAsync();
        await fx.Runtime.DisposeAsync();
        Assert.True(fx.Voice!.Disposed);
        await Assert.ThrowsAsync<ObjectDisposedException>(() => fx.Runtime.SubmitTextAsync("hello"));
    }
}
