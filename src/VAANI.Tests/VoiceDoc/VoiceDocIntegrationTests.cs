// Owner 2026-12-15 voice document mode through the REAL runtime graph (VaaniRuntimeFactory + engine + executor + voice loop), fakes only at the edges
// (scripted model server, fake microphone frames + transcripts, fake speaker, fake window view). Spoken turns: the planner gets the transcript WITH the
// reading-session offer, "aage padho" goes on without the file name, "ruko" (ears: stop_speech) stops and keeps the place.
using VAANI.Brain.Screen;
using VAANI.Tests.Integration;
using VAANI.Wiring.VoiceDoc;
using Xunit;

namespace VAANI.Tests.VoiceDoc;

public sealed class VoiceDocIntegrationTests
{
    private const string EarsStopSpeech = "{\"addressed\":\"yes\",\"act\":\"stop_speech\",\"target\":null,\"confidence\":0.95,\"reason\":\"stop talking\"}";

    private static string Para(string word, int n) => string.Join(" ", Enumerable.Range(1, n).Select(i => $"{word}{i}")) + ".";

    internal static string Spoken(IntegrationRig rig) { lock (rig.Voice.Spoken) return string.Join(" ", rig.Voice.Spoken.Select(s => s.Text)); }

    [Fact]
    public async Task Spoken_turns_read_a_file_aloud_go_on_without_its_name_stop_and_resume_where_she_stopped()
    {
        using var temp = new IntTemp();
        var file = temp.Sub("notes.txt");
        File.WriteAllText(file, Para("one", 90) + "\n\n" + Para("two", 90) + "\n\n" + Para("three", 70));
        var view = new FakeWindowView();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Options.WindowView = view;
            r.Model.LanguagePacket = "{\"language\":\"hinglish\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
            r.Model.Plans["sunao please"] = Wire.Act("hinglish", "read_aloud", file);
            r.Model.Plans["aage padho"] = Wire.Act("hinglish", "read_aloud", "", new Dictionary<string, string> { ["do"] = "next" });
            r.Model.Ears["ruko"] = EarsStopSpeech;
        });
        Assert.True(rig.Runtime.StartListening());

        await rig.SpeakAsync($"{file} sunao please");
        Assert.True(await IntegrationRig.UntilAsync(() => Spoken(rig).Contains("one90.")), Spoken(rig));
        Assert.True(Spoken(rig).Contains("notes.txt padh kar suna rahi hoon (3 hisse)"), Spoken(rig));
        Assert.DoesNotContain("two1", Spoken(rig));
        // the planner saw the offer for the named file
        Assert.True(rig.Model.Calls.Any(c => c.Role == ScriptedModelTransport.RolePlanner && c.User.Contains("read_aloud target") && c.User.Contains("notes.txt")),
            string.Join("\n----\n", rig.Model.Calls.Where(c => c.Role == ScriptedModelTransport.RolePlanner).Select(c => c.User)));

        await rig.SpeakAsync("aage padho");
        Assert.True(await IntegrationRig.UntilAsync(() => Spoken(rig).Contains("two90.")), Spoken(rig));
        var plannerCall = rig.Model.Calls.Last(c => c.Role == ScriptedModelTransport.RolePlanner);
        Assert.Contains("aage padho", plannerCall.User);
        Assert.True(plannerCall.User.Contains("READING SESSION is open: \\\"notes.txt\\\", part 1 of 3"), plannerCall.User);   // pending state, not the file name

        var before = rig.Voice.Spoken.Count;
        await rig.SpeakAsync("ruko");
        rig.Model.Ears.Remove("ruko");   // the scripted ears match a word anywhere in their prompt (recent lines too): only this utterance is a stop
        await rig.SpeakAsync("aage padho");
        Assert.True(await IntegrationRig.UntilAsync(() => rig.Voice.Spoken.Skip(before).Any(s => s.Text.Contains("three1") || s.Text.Contains("two1"))), Spoken(rig));
        var after = string.Join(" ", rig.Voice.Spoken.Skip(before).Select(s => s.Text));
        // "ruko" came right after piece 2 was handed out: the place is kept and piece 2 starts again
        Assert.Contains("Jahan ruki thi, wahin se:", after);
        Assert.Contains("two1", after);
    }

    [Fact]
    public async Task Neeche_scroll_karo_and_aur_scroll_the_window_in_front_at_once_without_a_card()
    {
        using var temp = new IntTemp();
        var view = new FakeWindowView();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Options.WindowView = view;
            r.Model.LanguagePacket = "{\"language\":\"hinglish\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
            r.Model.Plans["neeche scroll karo"] = Wire.Act("hinglish", "screen_scroll", "down");
            r.Model.Plans["aur thoda"] = Wire.Act("hinglish", "screen_scroll", "down");
        });
        Assert.True(rig.Runtime.StartListening());
        var outcomes = new List<string>();
        rig.Loop!.TurnFinished += o => { lock (outcomes) outcomes.Add(o.Status + ":" + o.Transcript + ":" + o.Error); };
        rig.Loop!.Fault += f => { lock (outcomes) outcomes.Add("fault " + f.Kind + ":" + f.PlainReason); };
        try { await rig.SpeakAsync("Vaani, neeche scroll karo"); }   // the first sentence names her (wake word); the follow-up then needs no name
        catch (TimeoutException) { Assert.Fail("turns: " + string.Join(" | ", rig.TurnTexts) + " || roles: " + string.Join(",", rig.Model.Calls.Select(c => c.Role)) + " || spoken: " + Spoken(rig) + " || scrolls " + view.Scrolls.Count + " || loop: " + string.Join(" ; ", outcomes)); }
        Assert.True(await IntegrationRig.UntilAsync(() => Spoken(rig).Contains("neeche scroll kar diya")), Spoken(rig));
        try { await rig.SpeakAsync("aur thoda"); }
        catch (TimeoutException) { Assert.Fail("turns: " + string.Join(" | ", rig.TurnTexts) + " || planner calls: " + rig.Model.CountRole(ScriptedModelTransport.RolePlanner) + " || spoken: " + Spoken(rig)); }
        Assert.True(await IntegrationRig.UntilAsync(() => view.Scrolls.Count == 2), "scrolls: " + view.Scrolls.Count);
        Assert.All(view.Scrolls, s => Assert.Equal(ScrollMove.Down, s.Move));
        // the short follow-up was offered screen_scroll with the last direction (pending state)
        var plannerCall = rig.Model.Calls.Last(c => c.Role == ScriptedModelTransport.RolePlanner);
        Assert.Contains("last scroll: down", plannerCall.User);
        Assert.DoesNotContain(rig.ViewsSnapshot(), v => v.NeedsConfirmation);
    }
}
