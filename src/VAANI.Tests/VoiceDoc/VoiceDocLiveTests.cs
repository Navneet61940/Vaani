// Owner 2026-12-15 voice document mode, LIVE parts (real engines, no model server):
//   1. the REAL UI Automation window view on a real window this test creates (a WPF text box with a long text, placed OFF the visible screen and shown
//      without activation, so nothing pops up in front of the owner and the foreground is never taken): scroll through its own scroll pattern, the
//      reported position, the visible text;
//   2. the REAL voice path for a short follow-up: Windows' Hindi voice (Kalpana) speaks "आगे पढ़ो" / "नीचे स्क्रॉल करो" into a WAV, Vaani's offline
//      Whisper transcribes it, the transcript goes through the real voice loop into the real runtime (planner = scripted model server keyed on the
//      OFFER only, so the run proves the transcript reached the planner together with the pending-state offer) and the next piece is SPOKEN.
// Skipped honestly (message, early return) when the Hindi voice or the Whisper model is not on this PC.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using VAANI.Brain.Screen;
using VAANI.Native.Screen;
using VAANI.Native.Stt;
using VAANI.Tests.Integration;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.VoiceDoc;

public sealed class VoiceDocLiveTests
{
    private readonly ITestOutputHelper _out;
    public VoiceDocLiveTests(ITestOutputHelper o) => _out = o;

    private static string Lines(int n) => string.Join("\n", Enumerable.Range(1, n).Select(i => $"Line number {i} of the long study notes."));

    /// <summary>Runs <paramref name="body"/> with the HWND of a real off-screen window holding a long read-only text box (own STA thread).</summary>
    private static async Task WithWindowAsync(Func<nint, Task> body)
    {
        var ready = new TaskCompletionSource<(nint Hwnd, System.Windows.Threading.Dispatcher D)>(TaskCreationOptions.RunContinuationsAsynchronously);
        var t = new Thread(() =>
        {
            var w = new Window
            {
                Title = "Vaani voicedoc live test", Width = 700, Height = 400, Left = -6000, Top = -6000, ShowActivated = false, ShowInTaskbar = false,
                WindowStyle = WindowStyle.ToolWindow,
                Content = new TextBox { Text = Lines(300), IsReadOnly = true, AcceptsReturn = true, TextWrapping = TextWrapping.NoWrap, VerticalScrollBarVisibility = ScrollBarVisibility.Visible, FontSize = 16 },
            };
            w.Show();
            ready.SetResult((new WindowInteropHelper(w).Handle, w.Dispatcher));
            System.Windows.Threading.Dispatcher.Run();
        });
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        var (hwnd, d) = await ready.Task;
        try { await body(hwnd); }
        finally { d.InvokeShutdown(); t.Join(5000); }
    }

    [Fact, Trait("Category", "Live")]
    public async Task The_real_window_view_scrolls_a_real_window_through_its_scroll_pattern_and_reads_what_it_shows()
    {
        await WithWindowAsync(async hwnd =>
        {
            var view = new WindowsWindowView(null, new ScreenReadOptions { SkipProcesses = new HashSet<string>() }, TimeSpan.FromSeconds(15)) { TargetWindow = hwnd };
            var top = await view.VisibleTextAsync(default);
            _out.WriteLine($"MEASURED visible at top: ok={top.Ok} method={top.Method} chars={top.Text.Length} first='{top.Text.Split('\n')[0]}' err={top.Error}");
            Assert.True(top.Ok, top.Error);
            Assert.Contains("Line number 1 of", top.Text);
            Assert.DoesNotContain("Line number 300 of", top.Text);

            var down = await view.ScrollAsync(ScrollMove.PageDown, 2, default);
            _out.WriteLine($"MEASURED page down x2: ok={down.Ok} {down.Before} -> {down.After} moved={down.Moved} failure={down.Failure} err={down.Error}");
            Assert.True(down.Ok, down.Error);
            Assert.True(down.Moved);
            Assert.True(down.After > down.Before);
            Assert.False(down.Foreground);   // the test window never took the keyboard

            var bottom = await view.ScrollAsync(ScrollMove.Bottom, 1, default);
            Assert.True(bottom.Ok, bottom.Error);
            Assert.Equal(100, bottom.After!.Value, 1);
            var end = await view.VisibleTextAsync(default);
            Assert.Contains("Line number 300 of", end.Text);
            Assert.DoesNotContain("Line number 1 of the", end.Text);
            var again = await view.ScrollAsync(ScrollMove.Down, 1, default);
            Assert.True(again.Ok && !again.Moved);   // already at the bottom: said, not faked

            var up = await view.ScrollAsync(ScrollMove.Top, 1, default);
            Assert.Equal(0, up.After!.Value, 1);
            _out.WriteLine($"MEASURED bottom {bottom.After} visible-end chars={end.Text.Length}, top {up.After}");
        });
    }

    private static async Task<byte[]?> SynthHindi(string text)
    {
        var voice = global::Windows.Media.SpeechSynthesis.SpeechSynthesizer.AllVoices.FirstOrDefault(v => v.Language.StartsWith("hi", StringComparison.OrdinalIgnoreCase));
        if (voice is null) return null;
        using var synth = new global::Windows.Media.SpeechSynthesis.SpeechSynthesizer { Voice = voice };
        using var stream = await synth.SynthesizeTextToStreamAsync(text);
        using var ms = new MemoryStream();
        await System.IO.WindowsRuntimeStreamExtensions.AsStreamForRead(stream).CopyToAsync(ms);
        return ms.ToArray();
    }

    [Fact, Trait("Category", "Live")]
    public async Task A_spoken_aage_padho_from_a_real_wav_goes_through_whisper_and_the_voice_loop_and_the_next_piece_is_spoken()
    {
        var model = VAANI.Tests.Native.Stt.SttLiveTests.FindModel();
        if (model is null) { _out.WriteLine("SKIPPED: no ggml-*.bin whisper model in the known folders."); return; }
        var wavNext = await SynthHindi("आगे पढ़ो");
        var wavScroll = await SynthHindi("नीचे स्क्रॉल करो");
        if (wavNext is null || wavScroll is null) { _out.WriteLine("SKIPPED: no Hindi Windows voice installed."); return; }
        VAANI.App.Interact.VoiceTranscription heardNext, heardScroll;
        using (var whisper = new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? model : null))
        {
            heardNext = await whisper.TranscribeWavAsync(wavNext, "hi");
            heardScroll = await whisper.TranscribeWavAsync(wavScroll, "hi");
        }
        _out.WriteLine($"MEASURED whisper: 'आगे पढ़ो' -> '{heardNext.Transcript}' conf={heardNext.Confidence:F2}; 'नीचे स्क्रॉल करो' -> '{heardScroll.Transcript}' conf={heardScroll.Confidence:F2}");
        Assert.True(heardNext.Succeeded, heardNext.Error);
        Assert.True(heardScroll.Succeeded, heardScroll.Error);

        using var temp = new IntTemp();
        var file = temp.Sub("notes.txt");
        File.WriteAllText(file, string.Join(" ", Enumerable.Range(1, 90).Select(i => $"one{i}")) + ".\n\n" + string.Join(" ", Enumerable.Range(1, 90).Select(i => $"two{i}")) + ".");
        var view = new FakeWindowView();
        await using var rig = await IntegrationRig.StartAsync(temp, r =>
        {
            r.Voice.SentenceDuration = TimeSpan.Zero;
            r.Options.WindowView = view;
            r.Model.LanguagePacket = "{\"language\":\"hindi\",\"switchRequest\":\"none\",\"addressed\":\"yes\",\"confidence\":0.95}";
            r.Model.Plans["sunao please"] = Wire.Act("hindi", "read_aloud", file);
            // keyed on the OFFERS only: the planner answers "next" only when the reading-session offer reached it with the transcript
            r.Model.Plans["READING SESSION is open"] = Wire.Act("hindi", "read_aloud", "", new Dictionary<string, string> { ["do"] = "next" });
        });
        Assert.True(rig.Runtime.StartListening());
        await rig.SpeakAsync($"{file} sunao please");
        Assert.True(await IntegrationRig.UntilAsync(() => VoiceDocIntegrationTests.Spoken(rig).Contains("one90.")), VoiceDocIntegrationTests.Spoken(rig));

        var before = rig.CompletedTurns;
        rig.Mic.Script.Enqueue(heardNext);   // the REAL Whisper result of the generated WAV
        VoiceKitFeed(rig);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.CompletedTurns > before, 15000), "the spoken turn did not complete");
        Assert.True(await IntegrationRig.UntilAsync(() => VoiceDocIntegrationTests.Spoken(rig).Contains("two90.")), VoiceDocIntegrationTests.Spoken(rig));
        var call = rig.Model.Calls.Last(c => c.Role == ScriptedModelTransport.RolePlanner);
        Assert.Contains(heardNext.Transcript.Trim(), call.User);
        _out.WriteLine("MEASURED spoken after the real transcript: " + VoiceDocIntegrationTests.Spoken(rig)[^120..]);

        // the real transcript of "नीचे स्क्रॉल करो" opens the scroll offer (gate words in Devanagari) - checked on the planner's prompt
        rig.Model.Plans["screen_scroll target down"] = Wire.Act("hindi", "screen_scroll", "down");
        rig.Model.Plans.Remove("READING SESSION is open");
        var before2 = rig.CompletedTurns;
        rig.Mic.Script.Enqueue(heardScroll);
        VoiceKitFeed(rig);
        Assert.True(await IntegrationRig.UntilAsync(() => rig.CompletedTurns > before2, 15000), "the spoken scroll turn did not complete");
        Assert.True(await IntegrationRig.UntilAsync(() => view.Scrolls.Count == 1), "the window was not scrolled; planner prompt: " + rig.Model.Calls.Last(c => c.Role == ScriptedModelTransport.RolePlanner).User);
        Assert.Equal(ScrollMove.Down, view.Scrolls[0].Move);
    }

    private static void VoiceKitFeed(IntegrationRig rig)
    {
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, true, 200);
        VAANI.Tests.Wiring.Voice.VoiceKit.Feed(rig.Mic, rig.VoiceClock, false, 760);
    }
}
