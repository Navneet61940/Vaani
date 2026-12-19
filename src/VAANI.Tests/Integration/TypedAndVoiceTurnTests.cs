// W6c scenarios 1 and 2: a typed sentence (EN / HI / Hinglish) and a hands-free Hinglish utterance, driven through the shell view-models over the
// real runtime graph. Fakes only at the edge (model server script, microphone frames, speaker, clock).
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;
using Xunit;
using VmTurnKind = VAANI.Shell.ViewModels.TurnKind;
using BrainTurnKind = VAANI.Brain.Conversation.TurnKind;

namespace VAANI.Tests.Integration;

public class TypedAndVoiceTurnTests
{
    public static IEnumerable<object[]> ActCases() => new[]
    {
        new object[] { LanguageCode.English, "english", "please make the window fullscreen", "Done." },
        new object[] { LanguageCode.Hindi, "hindi", "कृपया विंडो को फुलस्क्रीन करो", "हो गया।" },
        new object[] { LanguageCode.Hinglish, "hinglish", "please window ko fullscreen karo", "Ho gaya." },
    };

    [Theory]
    [MemberData(nameof(ActCases))]
    public async Task S1_typed_sentence_gives_an_act_card_a_trigger_log_row_and_is_spoken_when_the_setting_is_on(LanguageCode lang, string wire, string said, string doneText)
    {
        using var temp = new IntTemp();
        await IntegrationRig.SeedSettingsAsync(temp, ("speak.typedReplies", "true"));
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans[said] = Wire.Act(wire, "window_state", "fullscreen");
        });

        await rig.TypeAsync(said);

        // reply card: the user line, then the act card with the executor's plain sentence in the user's language
        var turns = rig.Vm.Conversation.Turns.ToList();
        Assert.Equal(said, turns[0].Text);
        Assert.True(turns[0].IsUser);
        var card = Assert.Single(turns.Skip(1));
        Assert.Equal(VmTurnKind.Act, card.Kind);
        Assert.Equal(doneText, card.Text);
        Assert.False(string.IsNullOrWhiteSpace(card.Why));
        // the act really went through the guarded window service to the (recording) window controller
        Assert.Equal(new[] { "fullscreen" }, rig.Window.Applied);

        // trigger log row: persistent, with the user's own words as the trigger and the reason
        var view = Assert.Single(rig.ViewsSnapshot());
        var rows = rig.Parts.TriggerLog.ReadByTurn(view.TurnId);
        var row = Assert.Single(rows);
        Assert.Equal(BrainTurnKind.Act, row.Entry.Kind);
        Assert.Equal(TriggerSource.UserWords, row.Entry.Trigger.Source);
        Assert.Contains(said, row.Entry.Trigger.Value);
        Assert.False(string.IsNullOrWhiteSpace(row.Entry.Why));

        // spoken, in the same language
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Voice.Spoken.Any(s => s.Text == doneText)),
            "typed reply was not spoken although speak.typedReplies is on; spoken: " + string.Join(" | ", rig.Voice.Spoken.Select(s => s.Text)));
        Assert.Equal(lang, rig.Voice.Spoken.First(s => s.Text == doneText).Language);
    }

    [Fact]
    public async Task S1_typed_reply_is_NOT_spoken_by_default()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.Plans["mausam"] = Wire.Reply("hinglish", "Aaj mausam saaf hai. Main aapki aur kaise madad kar sakti hoon?");
        });
        await rig.TypeAsync("aaj mausam kaisa hai");
        Assert.Contains("Aaj mausam saaf hai. Main aapki aur kaise madad kar sakti hoon?", rig.TurnTexts);
        await Task.Delay(150);
        Assert.Empty(rig.Voice.Spoken);
        // a plain reply is not a decision: no trigger row (only act / work / remember are logged)
        Assert.Equal(0, rig.Parts.TriggerLog.Count());
    }

    [Fact]
    public async Task S2_hinglish_hands_free_utterance_becomes_a_transcript_a_work_row_with_natural_progress_and_the_row_can_be_stopped_alone()
    {
        using var temp = new IntTemp();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Model.LanguagePacket = "{\"language\":\"hinglish\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
        });
        const string said = "Vaani, mere liye Pune ke baare mein ek lamba report banao";
        rig.Model.Plans[said] = Wire.Work("hinglish", "Pune ke baare mein ek lamba report", "reasoning");
        var transcripts = new List<TranscriptEvent>();
        rig.Runtime.Transcript += e => { lock (transcripts) transcripts.Add(e); };

        Assert.True(rig.Runtime.StartListening(), "hands-free listening did not start: " + string.Join("; ", rig.Runtime.Unavailable.Select(u => u.PlainReason)));
        await rig.SpeakAsync(said);

        // transcript: the voice loop's final caption reached the runtime and the conversation view
        Assert.Contains(transcripts, t => t.Source == "voice" && t.IsFinal && t.Text == said);
        Assert.Contains(said, rig.TurnTexts);

        // a work item exists and the agent run is really in flight
        await Task.WhenAny(rig.Provider.Started.Task, Task.Delay(5000));
        Assert.True(rig.Provider.Started.Task.IsCompleted, "the work run never reached the model provider");
        await rig.Vm.WorkTray.RefreshAsync();
        var row = Assert.Single(rig.Vm.WorkTray.Rows);
        Assert.False(row.IsFinished);
        Assert.Equal("Main is par kaam kar rahi hoon.", row.ProgressSentence);   // natural Hinglish progress sentence, not a status code
        Assert.StartsWith("Pune ke baare mein", row.Title);

        // per-item Stop
        Assert.True(row.StopCommand.CanExecute(null));
        row.StopCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Runtime.WorkItems.All(w => w.State == WorkItemState.Cancelled)),
            "the work item was not cancelled by its own Stop: " + string.Join(", ", rig.Runtime.WorkItems.Select(w => w.State)));
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Provider.Cancelled >= 1), "the model run behind the work item was not cancelled");
        await rig.Vm.WorkTray.RefreshAsync();
        Assert.True(rig.Vm.WorkTray.Rows.Single().IsFinished);
        // the stop was per item: the person is NOT locked out afterwards
        Assert.False(rig.Graph.Permissions.IsKillSwitchEngaged);
    }
}
