using VAANI.MicLab.Core;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

public class ControllerStateTests
{
    private static (LabController c, FakeLabAudio a, FakeLabTranscriber t, FakeLabSession s, List<LabStateChange> changes) Make(string model = "fake-model.bin")
    {
        var a = new FakeLabAudio(); var t = new FakeLabTranscriber(); var s = new FakeLabSession();
        var c = new LabController(a, t, s) { Settings = LabTestData.Settings(model) };
        var changes = new List<LabStateChange>();
        c.StateChanged += ch => { lock (changes) changes.Add(ch); };
        return (c, a, t, s, changes);
    }

    [Fact]
    public async Task Happy_path_goes_Idle_Recording_Transcribing_Idle()
    {
        var (c, a, t, s, changes) = Make();
        TranscribeResult? got = null; Take? gotTake = null;
        c.ResultReady += (r, tk) => { got = r; gotTake = tk; };
        Assert.Equal(LabState.Idle, c.State);
        Assert.True(c.StartRecording(0));
        Assert.Equal(LabState.Recording, c.State);
        Assert.True(c.StopRecording());
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.Equal(1, t.Calls);
        Assert.NotNull(got); Assert.True(got!.Ok); Assert.Equal("hello world", got.Text);
        Assert.Equal(gotTake!.Id, a.NextTake.Id);
        Assert.Equal(new[] { (LabState.Idle, LabState.Recording), (LabState.Recording, LabState.Transcribing), (LabState.Transcribing, LabState.Idle) },
            changes.Select(x => (x.From, x.To)).ToArray());
        Assert.Contains(a.NextTake.Id, s.SavedWavs);
        Assert.Contains(s.Lines, l => l.Contains("Recording -> Transcribing"));
    }

    [Fact]
    public void Illegal_commands_return_false_and_change_nothing()
    {
        var (c, _, _, _, changes) = Make();
        Assert.False(c.StopRecording());
        Assert.False(c.CancelTranscription());
        c.ClearError();
        Assert.Equal(LabState.Idle, c.State);
        Assert.Empty(changes);
        Assert.True(c.StartRecording(0));
        Assert.False(c.StartRecording(0));          // already recording
        Assert.False(c.CancelTranscription());      // not transcribing
        Assert.Equal(LabState.Recording, c.State);
        Assert.Single(changes);
    }

    [Fact]
    public async Task Retranscribe_is_refused_while_busy()
    {
        var (c, _, t, _, _) = Make();
        t.Block = true;
        Assert.True(c.StartRecording(0));
        Assert.True(c.StopRecording());
        await t.Started.Task;
        Assert.Equal(LabState.Transcribing, c.State);
        Assert.Null(await c.RetranscribeAsync(LabTestData.SpeechTake(), LabTestData.Settings(), CancellationToken.None));
        Assert.True(c.CancelTranscription());
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
    }

    [Fact]
    public async Task Retranscribe_from_idle_runs_with_the_given_settings_and_returns_to_idle()
    {
        var (c, _, t, _, _) = Make();
        var settings = LabTestData.Settings("other.bin", LabLanguage.Hindi);
        var r = await c.RetranscribeAsync(LabTestData.SpeechTake(), settings, CancellationToken.None);
        Assert.NotNull(r); Assert.True(r!.Ok);
        Assert.Equal("other.bin", t.LastSettings!.ModelPath);
        Assert.Equal(LabState.Idle, c.State);
    }

    [Fact]
    public void Error_keeps_the_text_verbatim_and_ClearError_returns_to_Idle()
    {
        var (c, a, _, _, changes) = Make();
        a.StartResult = new LabAudioStart(false, LabAudioFailure.OpenFailed, "driver said: MME error 7", null);
        Assert.False(c.StartRecording(0));
        Assert.Equal(LabState.Error, c.State);
        Assert.Equal("driver said: MME error 7", c.LastError);
        Assert.Equal(LabAudioFailure.OpenFailed, c.LastAudioFailure);
        Assert.False(c.StopRecording());
        c.ClearError();
        Assert.Equal(LabState.Idle, c.State);
        Assert.Null(c.LastError);
        Assert.Equal(new[] { LabState.Error, LabState.Idle }, changes.Select(x => x.To).ToArray());
    }

    [Fact]
    public void Next_StartRecording_clears_a_pending_error()
    {
        var (c, a, _, _, _) = Make();
        a.StartResult = new LabAudioStart(false, LabAudioFailure.DeviceBusy, "busy", null);
        Assert.False(c.StartRecording(0));
        Assert.Equal(LabState.Error, c.State);
        a.StartResult = new LabAudioStart(true, LabAudioFailure.None, "ok", null);
        Assert.True(c.StartRecording(0));
        Assert.Equal(LabState.Recording, c.State);
        Assert.Null(c.LastError);
    }

    [Fact]
    public async Task Auto_stop_by_silence_completes_the_take_without_StopRecording()
    {
        var (c, a, t, _, _) = Make();
        Take? seen = null;
        c.ResultReady += (_, tk) => seen = tk;
        Assert.True(c.StartRecording(0));
        a.AutoComplete(StopReason.Silence);
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.Equal(StopReason.Silence, seen!.StopReason);
        Assert.Equal(1, t.Calls);
        Assert.Equal(0, a.StopCalls);
    }

    [Fact]
    public async Task Cancel_while_transcribing_gives_Idle_and_a_Cancelled_result()
    {
        var (c, _, t, _, changes) = Make();
        t.Block = true;
        TranscribeResult? got = null;
        c.ResultReady += (r, _) => got = r;
        Assert.True(c.StartRecording(0));
        Assert.True(c.StopRecording());
        await t.Started.Task;
        Assert.True(c.CancelTranscription());
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.NotNull(got); Assert.True(got!.Cancelled); Assert.False(got.Ok);
        Assert.Null(c.LastError);
        Assert.DoesNotContain(changes, x => x.To == LabState.Error);
    }

    [Fact]
    public async Task Cancel_also_works_when_the_transcriber_throws_OperationCanceled()
    {
        var (c, _, t, _, _) = Make();
        t.Block = true; t.ThrowCancelledException = true;
        TranscribeResult? got = null;
        c.ResultReady += (r, _) => got = r;
        c.StartRecording(0); c.StopRecording();
        await t.Started.Task;
        Assert.True(c.CancelTranscription());
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.True(got!.Cancelled);
    }

    [Fact]
    public async Task Failed_transcription_result_becomes_an_Error_with_the_engine_text()
    {
        var (c, _, t, _, _) = Make();
        t.FailWith = "the speech model is not usable (ModelInvalid)";
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Error));
        Assert.Equal("the speech model is not usable (ModelInvalid)", c.LastError);
        c.ClearError();
        Assert.Equal(LabState.Idle, c.State);
    }

    [Fact]
    public async Task Transcriber_exception_is_an_Error_not_a_crash()
    {
        var (c, _, t, _, _) = Make();
        t.Throw = new InvalidOperationException("native crash simulated");
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Error));
        Assert.Contains("native crash simulated", c.LastError);
    }

    [Fact]
    public void Device_fault_while_recording_is_an_Error_and_the_take_is_cancelled()
    {
        var (c, a, _, _, _) = Make();
        c.StartRecording(0);
        a.RaiseFault("USB microphone was unplugged");
        Assert.Equal(LabState.Error, c.State);
        Assert.Equal("USB microphone was unplugged", c.LastError);
        Assert.Equal(1, a.CancelCalls);
    }

    [Fact]
    public async Task Streaming_is_off_by_default_and_a_take_produces_no_partials()
    {
        var (c, _, _, _, _) = Make();
        Assert.False(c.StreamingEnabled);
        Assert.False(new LabController(new FakeLabAudio(), new FakeLabTranscriber(), null).StreamingEnabled);
        var partials = 0; c.Partial += _ => partials++;
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        Assert.Equal(0, partials);
    }

    [Fact]
    public void Settings_and_recorder_defaults_are_sane()
    {
        var c = new LabController(new FakeLabAudio(), new FakeLabTranscriber(), null);
        Assert.InRange(c.Settings.Threads, TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads);
        Assert.Equal(RecordMode.Toggle, c.Recorder.Mode);
        Assert.True(c.Recorder.AutoStop);
        Assert.Equal(700, c.Recorder.EffectiveEndpoint.SilenceMs);
    }
}
