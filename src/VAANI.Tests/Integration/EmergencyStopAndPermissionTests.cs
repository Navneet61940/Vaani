// W6c scenarios 3, 4 and 5: "stop everything" (while speaking and while working), the kill switch, and Level 3. All through the shell
// view-models and adapters over the real runtime graph; the model server, the microphone, the speaker and the model server are the only fakes.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.Integration;

public class EmergencyStopAndPermissionTests
{
    private static async Task ClickStopAllAsync(IntegrationRig rig)
    {
        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => !string.IsNullOrEmpty(rig.Vm.Ribbon.StopResultText)), "the ribbon never showed a stop result");
    }

    /// <summary>Gets the rig into "Vaani is speaking a long reply AND a work item is running".</summary>
    private static async Task MakeBusyAsync(IntegrationRig rig)
    {
        rig.Model.LanguagePacket = "{\"language\":\"english\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
        rig.Model.Plans["Vaani tell me a story"] = Wire.Reply("english", "Once upon a time there was a quiet town. It had a long river.");
        rig.Model.Plans["Vaani write the long report"] = Wire.Work("english", "the long report on rivers", "reasoning");
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync("Vaani write the long report");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.StartedStreams >= 1), "work did not start");
        await rig.SpeakAsync("Vaani tell me a story");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Loop!.IsSpeaking), "the reply was not being spoken");
    }

    [Fact]
    public async Task S3_estop_button_while_speaking_and_working_engages_the_kill_switch_cancels_the_client_and_reaches_the_server()
    {
        using var temp = new IntTemp();
        using var server = new LoopbackModelServer();
        await IntegrationRig.SeedSettingsAsync(temp, ("server.stop.endpoint", server.Endpoint));
        await using var rig = await IntegrationRig.StartAsync(temp, server: server);
        rig.UseLanguage(LanguageCode.English);   // the person's language setting (owner 2026-12-13: Hinglish by default, no auto-detect)
        await MakeBusyAsync(rig);

        await ClickStopAllAsync(rig);

        // kill switch: engaged, and the ribbon says so
        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Vm.Ribbon.KillSwitchEngaged));
        // client side cancelled: speech, listening, the work item, the model run behind it
        Assert.False(rig.Loop!.IsSpeaking);
        Assert.False(rig.Voice.Playing);
        Assert.True(rig.Voice.StopCalls >= 1);
        Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.Cancelled >= 1));
        // server side reached for real: the loopback server saw the cancel with the bearer key
        Assert.True(server.CancelCount >= 1, "the model server never received the cancel");
        Assert.Contains(server.Seen, r => r.Path.EndsWith("/cancel", StringComparison.Ordinal));
        // ribbon words: what stopped here, server told, kill switch on
        var text = rig.Vm.Ribbon.StopResultText;
        Assert.Contains("Stopped on this computer", text);
        Assert.Contains("speech was stopped", text);
        Assert.Contains("1 running task was cancelled", text);
        Assert.Contains("The model server was told to stop", text);
        Assert.Contains("Kill switch is ON", text);
        Assert.False(rig.Vm.Ribbon.StopResultIsProblem);
    }

    [Fact]
    public async Task S3_estop_without_a_server_stop_says_so_honestly_but_still_stops_everything_here()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp);
        rig.UseLanguage(LanguageCode.English);   // the person's language setting (owner 2026-12-13: Hinglish by default, no auto-detect)
        await MakeBusyAsync(rig);

        await ClickStopAllAsync(rig);

        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);
        Assert.False(rig.Loop!.IsSpeaking);
        Assert.All(rig.Runtime.WorkItems, w => Assert.Equal(WorkItemState.Cancelled, w.State));
        var text = rig.Vm.Ribbon.StopResultText;
        Assert.Contains("The model server was NOT reached", text);
        Assert.Contains("Kill switch is ON", text);
        Assert.True(rig.Vm.Ribbon.StopResultIsProblem);   // the missing server side is shown as a warning, not as success
        Assert.Empty(rig.Model.OtherRequests);
    }

    [Fact]
    public async Task S3_a_server_that_refuses_the_cancel_is_reported_as_not_stopped_there()
    {
        using var temp = new IntTemp();
        using var server = new LoopbackModelServer { RefuseCancel = true };
        await IntegrationRig.SeedSettingsAsync(temp, ("server.stop.endpoint", server.Endpoint));
        await using var rig = await IntegrationRig.StartAsync(temp, server: server);

        await ClickStopAllAsync(rig);

        Assert.True(server.CancelCount >= 1);
        Assert.DoesNotContain("The model server was told to stop", rig.Vm.Ribbon.StopResultText);
        Assert.True(rig.Vm.Ribbon.StopResultIsProblem);
        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);   // the local half still happened
    }

    [Fact]
    public async Task S3_the_spoken_sentence_stop_everything_stops_speech_and_work_through_the_ears_not_through_words_in_code()
    {
        using var temp = new IntTemp();
        using var server = new LoopbackModelServer();
        await IntegrationRig.SeedSettingsAsync(temp, ("server.stop.endpoint", server.Endpoint));
        await using var rig = await IntegrationRig.StartAsync(temp, server: server);
        await MakeBusyAsync(rig);
        rig.Model.Ears["Vaani stop everything"] = Wire.EarsStopAll;

        await rig.SpeakAsync("Vaani stop everything");

        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)));
        Assert.True(await IntegrationRig.UntilAsync(() => !rig.Loop!.IsSpeaking));
        Assert.True(server.CancelCount >= 1);
        Assert.True(rig.Model.CountRole(ScriptedModelTransport.RoleEars) >= 1);
    }

    // ------------------------------------------------------------------ scenario 4: kill switch

    [Fact]
    public async Task S4_with_the_kill_switch_engaged_an_ordinary_act_is_refused_in_plain_words_stop_still_works_and_release_is_only_the_deliberate_call()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans["make it fullscreen"] = Wire.Act("english", "window_state", "fullscreen");
            r.Model.Plans["stop everything now"] = Wire.Reply("english", "ok");
            r.Model.Ears["stop everything now"] = Wire.EarsStopAll;
            // The scripted ears pick the key that appears LAST in the prompt, and the prompt carries the recent turns.
            // Script the ordinary sentence explicitly so the earlier stop order in the history is not matched for it.
            r.Model.Ears["make it fullscreen"] = Wire.EarsTask;
        });
        rig.UseLanguage(LanguageCode.English);   // the person's language setting (owner 2026-12-13: Hinglish by default, no auto-detect)

        // engage with the deliberate ribbon control
        Assert.True(rig.Vm.Ribbon.ToggleKillSwitchCommand.CanExecute(null));
        await rig.Vm.Ribbon.RefreshAsync();
        rig.Vm.Ribbon.ToggleKillSwitchCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Graph.Permissions.IsKillSwitchEngaged));

        // an ordinary act is refused, in plain words, and nothing reached the window
        await rig.TypeAsync("make it fullscreen");
        Assert.Empty(rig.Window.Applied);
        var refusal = rig.Vm.Conversation.Turns.Last().Text;
        Assert.Contains("kill switch is on", refusal, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("I can only stop things", refusal);
        Assert.Equal(refusal.IndexOf("kill switch is on", StringComparison.OrdinalIgnoreCase), refusal.LastIndexOf("kill switch is on", StringComparison.OrdinalIgnoreCase));   // said once, not twice

        // stop still works while engaged
        await rig.TypeAsync("stop everything now");
        Assert.Equal("Stopped everything.", rig.Vm.Conversation.Turns.Last().Text);

        // it stays engaged: another turn, the stop above and time do not release it
        await rig.TypeAsync("make it fullscreen");
        Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);
        Assert.Empty(rig.Window.Applied);

        // only the deliberate release lets actions run again
        await rig.Vm.Ribbon.RefreshAsync();
        Assert.True(rig.Vm.Ribbon.KillSwitchEngaged);
        rig.Vm.Ribbon.ToggleKillSwitchCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => !rig.Graph.Permissions.IsKillSwitchEngaged));
        await rig.TypeAsync("make it fullscreen");
        Assert.Equal(new[] { "fullscreen" }, rig.Window.Applied);
    }

    // ------------------------------------------------------------------ scenario 5: Level 3

    private const string DocPlanKey = "write my notes as a document";

    private static string DocPlan => Wire.Act("english", "create_document", "Integration notes",
        new Dictionary<string, string> { ["format"] = "csv", ["body"] = "a,b\n1,2" });

    [Fact]
    public async Task S5_with_level3_off_an_execute_act_asks_for_a_plain_confirmation_and_does_nothing_until_the_person_says_yes()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Model.Plans[DocPlanKey] = DocPlan;
            r.Model.Confirms["yes please do it"] = "{\"answer\":\"confirm\",\"confidence\":0.95}";
        });
        var docs = rig.Graph.Paths.DocumentsRoot;
        var before = Directory.Exists(docs) ? Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length : 0;

        await rig.TypeAsync(DocPlanKey);

        var ask = rig.Vm.Conversation.Turns.Last().Text;
        Assert.Contains("Do you want me to do this", ask);
        Assert.Contains("Please say yes or no", ask);
        Assert.Equal(before, Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length);   // nothing happened yet

        await rig.TypeAsync("yes please do it");
        Assert.True(Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length > before, "the confirmed act did not create the document");
        Assert.Equal("Done.", rig.Vm.Conversation.Turns.Last().Text);
    }

    [Fact]
    public async Task S5_with_level3_on_the_execute_act_runs_at_once_through_the_guarded_service()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r => r.Model.Plans[DocPlanKey] = DocPlan);
        var docs = rig.Graph.Paths.DocumentsRoot;
        var before = Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length;

        var set = await rig.SettingsPort.SetLevel3Async(true, CancellationToken.None);
        Assert.True(set.IsAvailable, set.UnavailableReason);

        await rig.TypeAsync(DocPlanKey);

        Assert.Equal("Done.", rig.Vm.Conversation.Turns.Last().Text);
        Assert.DoesNotContain(rig.TurnTexts, t => t.Contains("Do you want me to do this"));
        Assert.True(Directory.GetFiles(docs, "*", SearchOption.AllDirectories).Length > before);
        // and switching it off again takes the standing grant away
        Assert.True((await rig.SettingsPort.SetLevel3Async(false, CancellationToken.None)).IsAvailable);
        await rig.TypeAsync(DocPlanKey);
        Assert.Contains("Do you want me to do this", rig.Vm.Conversation.Turns.Last().Text);
    }
}
