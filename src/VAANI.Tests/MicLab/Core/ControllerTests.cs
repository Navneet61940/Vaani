using VAANI.MicLab.Core;
using VAANI.Native.Stt;
using Xunit;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Tests.MicLab.Core;

public class LabControllerTests
{
    private const string Model = @"C:\models\ggml-small.bin";

    private sealed class Rig
    {
        public FakeLabAudio Audio = new();
        public FakeTranscriber Tr = new();
        public FakeSession Session = new();
        public LabController C;
        public List<LabStateChange> Changes = new();
        public List<(TranscribeResult R, Take T)> Results = new();
        public Rig(bool withSession = true, ILabTranscriber? tr = null, string model = Model)
        {
            C = new LabController(Audio, tr ?? Tr, withSession ? Session : null, new ManualTime());
            C.Settings = C.Settings with { ModelPath = model, Language = LabLanguage.Hinglish };
            C.StateChanged += Changes.Add;
            C.ResultReady += (r, t) => Results.Add((r, t));
        }
        public string[] Path() => Changes.Select(c => $"{c.From}>{c.To}").ToArray();
        public async Task Finish() => await C.PipelineTask.WaitAsync(TimeSpan.FromSeconds(10));
    }

    [Fact]
    public void Defaults_streaming_off_idle_and_a_default_recorder()
    {
        var r = new Rig();
        Assert.False(r.C.StreamingEnabled); Assert.Equal(LabState.Idle, r.C.State); Assert.Null(r.C.LastError);
        Assert.Equal(RecordMode.Toggle, r.C.Recorder.Mode); Assert.True(r.C.Recorder.AutoStop);
        Assert.InRange(r.C.Settings.Threads, TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads);
    }

    [Fact]
    public async Task Happy_path_Idle_Recording_Transcribing_Idle_with_result_and_session_record()
    {
        var r = new Rig();
        Assert.True(r.C.StartRecording(0));
        Assert.Equal(LabState.Recording, r.C.State);
        Assert.True(r.C.StopRecording());
        await r.Finish();
        Assert.Equal(new[] { "Idle>Recording", "Recording>Transcribing", "Transcribing>Idle" }, r.Path());
        Assert.Equal(LabState.Idle, r.C.State);
        var (res, take) = Assert.Single(r.Results);
        Assert.True(res.Ok); Assert.Equal("hello", res.Text);
        Assert.Equal(Model, r.Tr.SeenSettings.Single().ModelPath);
        Assert.Equal(take.RecordMs, res.Timings.RecordMs); Assert.Equal(take.VadTailMs, res.Timings.VadTailMs);
        Assert.Single(r.Session.SavedWavs);
        var rec = Assert.Single(r.Session.Results);
        Assert.Same(res, rec.Result); Assert.Null(rec.Ref); Assert.Null(rec.Item);
    }

    [Fact]
    public async Task Auto_stopped_take_flows_through_without_StopRecording()
    {
        var r = new Rig(); r.C.StartRecording(0);
        r.Audio.CompleteByItself(FakeLabAudio.MakeTake(Pcm.Cat(Pcm.Tone(800), Pcm.Silence(700)), StopReason.Silence));
        await r.Finish();
        Assert.Equal(LabState.Idle, r.C.State); Assert.Single(r.Results);
    }

    [Fact]
    public async Task A_take_that_finishes_before_the_start_call_returns_is_not_lost()
    {
        var r = new Rig();
        r.Audio.OnStart = () => r.Audio.CompleteByItself(FakeLabAudio.MakeTake(Pcm.Cat(Pcm.Tone(800), Pcm.Silence(700)), StopReason.MaxLength));
        Assert.True(r.C.StartRecording(0));
        await r.Finish();
        Assert.Equal(LabState.Idle, r.C.State); Assert.Single(r.Results);
    }

    [Fact]
    public void Illegal_commands_return_false_and_change_nothing()
    {
        var r = new Rig();
        Assert.False(r.C.StopRecording()); Assert.False(r.C.CancelTranscription());
        r.C.ClearError();
        Assert.Empty(r.Changes); Assert.Equal(LabState.Idle, r.C.State);
        Assert.True(r.C.StartRecording(0));
        Assert.False(r.C.StartRecording(0));            // already recording
        Assert.False(r.C.CancelTranscription());        // not transcribing
        Assert.Equal(1, r.Audio.StartCalls); Assert.Equal(new[] { "Idle>Recording" }, r.Path());
    }

    // ------------------------------------------------------------ negatives
    [Fact]
    public void No_device_goes_to_Error_with_the_detail_verbatim_and_can_be_cleared()
    {
        var r = new Rig();
        r.Audio.NextStart = new LabAudioStart(false, LabAudioFailure.NoDevice, "No microphone / capture device was found on this computer.", null);
        Assert.False(r.C.StartRecording(0));
        Assert.Equal(LabState.Error, r.C.State);
        Assert.Equal("No microphone / capture device was found on this computer.", r.C.LastError);
        Assert.Equal(LabAudioFailure.NoDevice, r.C.LastAudioFailure);
        Assert.Equal(new[] { "Idle>Error" }, r.Path());
        Assert.Contains(r.C.LastError, r.C.Errors.Recent); Assert.Contains(r.Session.Logs, l => l.StartsWith("ERROR No microphone"));
        r.C.ClearError();
        Assert.Equal(LabState.Idle, r.C.State); Assert.Null(r.C.LastError);
    }

    [Fact]
    public void Device_busy_is_an_error_and_the_next_start_works_again()
    {
        var r = new Rig();
        r.Audio.NextStart = new LabAudioStart(false, LabAudioFailure.DeviceBusy, "Could not open 'Microphone': AlreadyAllocated calling waveInOpen", null);
        Assert.False(r.C.StartRecording(0));
        Assert.Equal(LabAudioFailure.DeviceBusy, r.C.LastAudioFailure); Assert.Equal(LabState.Error, r.C.State);
        r.Audio.NextStart = new LabAudioStart(true, LabAudioFailure.None, "ok", null);
        Assert.True(r.C.StartRecording(0));                 // Error -> Idle -> Recording
        Assert.Equal(LabState.Recording, r.C.State); Assert.Null(r.C.LastError);
        Assert.Equal(new[] { "Idle>Error", "Error>Idle", "Idle>Recording" }, r.Path());
    }

    [Fact]
    public void No_model_chosen_stops_before_the_microphone_is_touched()
    {
        var r = new Rig(model: "");
        Assert.False(r.C.StartRecording(0));
        Assert.Equal(LabState.Error, r.C.State); Assert.Contains("no Whisper model", r.C.LastError);
        Assert.Equal(0, r.Audio.StartCalls);
    }

    [Fact]
    public async Task Silence_only_take_is_an_error_and_never_reaches_the_transcriber()
    {
        var r = new Rig(); r.C.StartRecording(0);
        r.Audio.NextTake = FakeLabAudio.MakeTake(Pcm.Silence(2000), silenceOnly: true);
        Assert.True(r.C.StopRecording());
        await r.Finish();
        Assert.Equal(LabState.Error, r.C.State); Assert.Equal("no speech in the take", r.C.LastError);
        Assert.Equal(0, r.Tr.Calls); Assert.Empty(r.Results); Assert.Empty(r.Session.Results);
        Assert.Equal(new[] { "Idle>Recording", "Recording>Transcribing", "Transcribing>Error" }, r.Path());
    }

    [Fact]
    public async Task Transcriber_failure_is_shown_verbatim_and_the_result_is_still_delivered()
    {
        const string why = "the model file 'C:\\models\\ggml-small.bin' does not exist";
        var r = new Rig();
        r.Tr.Handler = (_, s) => new TranscribeResult(false, "", null, 0, 1, new StageTimings(0, 0, 0, 0), 0, "whisper.net", why, s);
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.Equal(LabState.Error, r.C.State); Assert.Equal(why, r.C.LastError);
        Assert.False(Assert.Single(r.Results).R.Ok);
        Assert.Single(r.Session.Results);
    }

    [Fact]
    public async Task A_crashing_transcriber_becomes_an_error_not_a_hang()
    {
        var r = new Rig(); r.Tr.Handler = (_, _) => throw new InvalidOperationException("native boom");
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.Equal(LabState.Error, r.C.State); Assert.Contains("InvalidOperationException", r.C.LastError); Assert.Contains("native boom", r.C.LastError);
    }

    [Fact]
    public async Task Corrupt_model_file_end_to_end_with_the_real_transcriber_wrapper()
    {
        using var td = new TempDir();
        var bad = ModelFiles.Garbage(td);
        using var real = new WhisperLabTranscriber(p => ModelFiles.Transcriber(p));
        var r = new Rig(tr: real, model: bad);
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.Equal(LabState.Error, r.C.State);
        Assert.Contains("not a Whisper ggml model", r.C.LastError); Assert.Contains("wrong magic", r.C.LastError);
        Assert.Contains(r.C.LastError!, r.C.Errors.Recent);
    }

    [Fact]
    public async Task Cancel_while_transcribing_returns_to_Idle_with_a_cancelled_result()
    {
        var started = new TaskCompletionSource();
        var r = new Rig();
        r.Tr.Gate = async ct => { started.SetResult(); await Task.Delay(Timeout.Infinite, ct); };
        r.C.StartRecording(0); r.C.StopRecording();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(LabState.Transcribing, r.C.State);
        Assert.True(r.C.CancelTranscription());
        await r.Finish();
        Assert.Equal(LabState.Idle, r.C.State);
        var (res, _) = Assert.Single(r.Results);
        Assert.True(res.Cancelled); Assert.False(res.Ok);
        Assert.Empty(r.Session.Results);   // a cancelled run is not a result
        Assert.Null(r.C.LastError);
        Assert.Equal("Transcribing>Idle", r.Path().Last());
    }

    [Fact]
    public async Task Cancel_is_honoured_even_when_the_transcriber_ignores_the_token()
    {
        var release = new TaskCompletionSource(); var started = new TaskCompletionSource();
        var r = new Rig();
        r.Tr.Gate = async _ => { started.SetResult(); await release.Task; };
        r.C.StartRecording(0); r.C.StopRecording();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r.C.CancelTranscription());
        release.SetResult();
        await r.Finish();
        Assert.Equal(LabState.Idle, r.C.State); Assert.True(Assert.Single(r.Results).R.Cancelled);
    }

    [Fact]
    public async Task Device_fault_while_recording_discards_the_take_and_shows_the_error()
    {
        var r = new Rig(); r.C.StartRecording(0);
        r.Audio.RaiseFault("No audio from 'Microphone (Test)' for 3.0 s: the device was unplugged");
        Assert.Equal(LabState.Error, r.C.State); Assert.Contains("unplugged", r.C.LastError);
        Assert.Equal(1, r.Audio.CancelCalls); Assert.False(r.Audio.IsRecording);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task A_take_ended_by_a_device_error_is_an_error_not_a_transcription()
    {
        var r = new Rig(); r.C.StartRecording(0);
        r.Audio.CompleteByItself(FakeLabAudio.MakeTake(Pcm.Tone(500), StopReason.DeviceError));
        await r.Finish();
        Assert.Equal(LabState.Error, r.C.State); Assert.Equal(0, r.Tr.Calls);
    }

    [Fact]
    public async Task Very_long_take_stopped_at_max_length_is_transcribed_normally()
    {
        var r = new Rig(); r.C.StartRecording(0);
        r.Audio.CompleteByItself(FakeLabAudio.MakeTake(Pcm.Cat(Pcm.Tone(30000)), StopReason.MaxLength));
        await r.Finish();
        Assert.Equal(LabState.Idle, r.C.State);
        Assert.Equal(StopReason.MaxLength, Assert.Single(r.Results).T.StopReason);
    }

    // ------------------------------------------------------------ scoring, retranscribe, streaming
    [Fact]
    public async Task A_chosen_reference_scores_the_take_and_the_item_goes_to_the_session()
    {
        var r = new Rig();
        r.C.CurrentReference = new ReferenceSentence("en-01", LabLanguage.English, "Open the file", "x", false); r.C.CurrentIsSynthetic = true;
        r.Tr.Handler = (_, s) => FakeTranscriber.Ok("open a file", s);
        AccuracyItem? scored = null; r.C.Scored += i => scored = i;
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.NotNull(scored); Assert.Equal(1 / 3.0, scored!.Wer.Rate, 6); Assert.True(scored.Synthetic);
        Assert.Same(scored, r.Session.Results.Single().Item);
        Assert.Single(r.C.ScoredItems);
        r.C.WriteReport(); Assert.Equal(1, r.Session.Reports);
    }

    [Fact]
    public async Task Retranscribe_works_from_Idle_and_not_while_recording()
    {
        var r = new Rig();
        var take = FakeLabAudio.MakeTake(Pcm.Tone(1000));
        var s2 = r.C.Settings with { Language = LabLanguage.English, Threads = 4 };
        var res = await r.C.RetranscribeAsync(take, s2, CancellationToken.None);
        Assert.True(res!.Ok); Assert.Equal(LabState.Idle, r.C.State);
        Assert.Equal(LabLanguage.English, r.Tr.SeenSettings.Single().Language);
        Assert.Equal(new[] { "Idle>Transcribing", "Transcribing>Idle" }, r.Path());
        r.C.StartRecording(0);
        Assert.Null(await r.C.RetranscribeAsync(take, s2, CancellationToken.None));
        Assert.Equal(LabState.Recording, r.C.State);
    }

    [Fact]
    public async Task Streaming_when_enabled_produces_a_summary_for_the_report()
    {
        var r = new Rig();
        r.C.StreamingEnabled = true;
        StreamingSummary? sum = null; r.C.StreamingFinished += s => sum = s;
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.NotNull(sum); Assert.Single(r.C.StreamingSummaries);
        Assert.Equal(LabState.Idle, r.C.State);
    }

    [Fact]
    public async Task No_streaming_summary_when_streaming_is_off()
    {
        var r = new Rig(); r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.Empty(r.C.StreamingSummaries);
    }

    [Fact]
    public void Disposed_controller_ignores_commands()
    {
        var r = new Rig(); r.C.Dispose();
        Assert.False(r.C.StartRecording(0));
    }

    [Fact]
    public async Task CancelRecording_discards_the_take_without_transcribing()
    {
        var r = new Rig();
        Assert.False(r.C.CancelRecording());                       // Idle: illegal
        r.C.StartRecording(0);
        Assert.True(r.C.CancelRecording());
        Assert.Equal(LabState.Idle, r.C.State); Assert.Equal(1, r.Audio.CancelCalls);
        Assert.Equal("cancelled", r.Changes.Last().Detail); Assert.Equal("Recording>Idle", r.Path().Last());
        Assert.Equal(0, r.Tr.Calls); Assert.Empty(r.Results); Assert.Empty(r.Session.Results);
        Assert.False(r.C.CancelRecording());
        await Task.CompletedTask;
    }

    [Fact]
    public async Task CancelRecording_is_illegal_while_transcribing()
    {
        var started = new TaskCompletionSource(); var release = new TaskCompletionSource();
        var r = new Rig(); r.Tr.Gate = async _ => { started.SetResult(); await release.Task; };
        r.C.StartRecording(0); r.C.StopRecording();
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(r.C.CancelRecording()); Assert.Equal(LabState.Transcribing, r.C.State);
        release.SetResult(); await r.Finish();
    }

    [Fact]
    public async Task StreamingSummaryReady_fires_with_the_take_and_LastStreamingSummary_is_set()
    {
        var r = new Rig(); r.C.StreamingEnabled = true;
        Assert.Null(r.C.LastStreamingSummary);
        (StreamingSummary S, Take T)? got = null; r.C.StreamingSummaryReady += (s, t) => got = (s, t);
        r.C.StartRecording(0); r.C.StopRecording(); await r.Finish();
        Assert.NotNull(got); Assert.Equal("take-001", got!.Value.T.Id);
        Assert.Same(got.Value.S, r.C.LastStreamingSummary);
        ILabController i = r.C; Assert.Single(i.StreamingSummaries);
    }
}
