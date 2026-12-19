using System.IO;
using VAANI.MicLab.Core;
using Xunit;

namespace VAANI.Tests.MicLab.Lab;

/// <summary>Everything that can go wrong between the microphone and the text: each case must end in an honest, typed outcome.</summary>
public class NegativeMatrixTests : IDisposable
{
    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "vaani-miclab-neg-" + Guid.NewGuid().ToString("N"));
    public NegativeMatrixTests() => Directory.CreateDirectory(_tmp);
    public void Dispose() { try { Directory.Delete(_tmp, true); } catch (IOException) { } }

    private static LabController Make(FakeLabAudio a, FakeLabTranscriber t, string model = "fake-model.bin")
        => new(a, t, new FakeLabSession()) { Settings = LabTestData.Settings(model) };

    [Fact]
    public void No_device_is_a_typed_Error_with_the_text_and_the_recorder_state_is_not_stuck()
    {
        var a = new FakeLabAudio { StartResult = new LabAudioStart(false, LabAudioFailure.NoDevice, "no microphone is connected", null) };
        var c = Make(a, new FakeLabTranscriber());
        Assert.False(c.StartRecording(0));
        Assert.Equal(LabState.Error, c.State);
        Assert.Equal(LabAudioFailure.NoDevice, c.LastAudioFailure);
        Assert.Equal("no microphone is connected", c.LastError);
        Assert.Contains("no microphone is connected", c.Errors.Recent);
    }

    [Fact]
    public void Device_busy_is_a_typed_Error_and_retry_after_it_frees_up_works()
    {
        var a = new FakeLabAudio { StartResult = new LabAudioStart(false, LabAudioFailure.DeviceBusy, "the microphone is used by another program", null) };
        var c = Make(a, new FakeLabTranscriber());
        Assert.False(c.StartRecording(0));
        Assert.Equal(LabAudioFailure.DeviceBusy, c.LastAudioFailure);
        a.StartResult = new LabAudioStart(true, LabAudioFailure.None, "ok", null);
        Assert.True(c.StartRecording(0));
        Assert.Equal(LabAudioFailure.None, c.LastAudioFailure);
    }

    [Fact]
    public void No_model_chosen_stops_before_the_microphone_is_touched()
    {
        var a = new FakeLabAudio();
        var c = Make(a, new FakeLabTranscriber(), model: "");
        Assert.False(c.StartRecording(0));
        Assert.Equal(LabState.Error, c.State);
        Assert.Contains("model", c.LastError, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, a.StartCalls);
    }

    [Fact]
    public async Task Silence_only_take_never_reaches_the_transcriber()
    {
        var a = new FakeLabAudio { NextTake = LabTestData.SpeechTake(silenceOnly: true) };
        var t = new FakeLabTranscriber();
        var c = Make(a, t);
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Error));
        await c.PipelineTask;
        Assert.Equal(0, t.Calls);
        Assert.Equal(LabController.NoSpeechError, c.LastError);
    }

    [Fact]
    public async Task Clipped_take_keeps_its_flag_and_is_still_transcribed()
    {
        var a = new FakeLabAudio { NextTake = LabTestData.SpeechTake(clipped: true) };
        var t = new FakeLabTranscriber();
        var c = Make(a, t);
        Take? seen = null; TranscribeResult? res = null;
        c.ResultReady += (r, tk) => { res = r; seen = tk; };
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.True(seen!.Clipped);
        Assert.Equal(1, t.Calls);
        Assert.True(res!.Ok);
    }

    [Fact]
    public async Task Very_long_take_stopped_at_the_maximum_length_is_transcribed_and_labelled()
    {
        var a = new FakeLabAudio { NextTake = LabTestData.SpeechTake(seconds: 30) };
        var t = new FakeLabTranscriber();
        var c = Make(a, t);
        Take? seen = null;
        c.ResultReady += (_, tk) => seen = tk;
        c.StartRecording(0);
        a.AutoComplete(StopReason.MaxLength);
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        await c.PipelineTask;
        Assert.Equal(StopReason.MaxLength, seen!.StopReason);
        Assert.Equal(30.0, seen.AudioSeconds, 3);
        Assert.Equal(1, t.Calls);
    }

    [Fact]
    public async Task Take_ended_by_a_device_error_is_an_Error_and_not_transcribed()
    {
        var a = new FakeLabAudio();
        var t = new FakeLabTranscriber();
        var c = Make(a, t);
        c.StartRecording(0);
        a.AutoComplete(StopReason.DeviceError);
        Assert.True(await LabTestData.WaitFor(c, LabState.Error));
        await c.PipelineTask;
        Assert.Equal(0, t.Calls);
        Assert.False(string.IsNullOrWhiteSpace(c.LastError));
    }

    [Fact]
    public async Task Cancel_while_transcribing_leaves_no_error()
    {
        var a = new FakeLabAudio(); var t = new FakeLabTranscriber { Block = true };
        var c = Make(a, t);
        c.StartRecording(0); c.StopRecording();
        await t.Started.Task;
        Assert.True(c.CancelTranscription());
        Assert.True(await LabTestData.WaitFor(c, LabState.Idle));
        Assert.Null(c.LastError);
    }

    // ---- the real WhisperLabTranscriber against bad model files (no model is loaded: the header check refuses first)

    private string Garbage(string name, int bytes)
    {
        var p = Path.Combine(_tmp, name);
        var b = new byte[bytes]; new Random(7).NextBytes(b);
        File.WriteAllBytes(p, b);
        return p;
    }

    [Theory]
    [InlineData(100)]
    [InlineData(2_000_000)]
    public async Task Corrupt_model_file_is_described_as_unusable_and_transcription_fails_honestly(int size)
    {
        var path = Garbage("ggml-garbage-" + size + ".bin", size);
        using var tr = new WhisperLabTranscriber();
        var info = tr.DescribeModel(path);
        Assert.False(info.Usable);
        Assert.False(string.IsNullOrWhiteSpace(info.Problem));
        Assert.Equal(size, info.SizeBytes);
        Assert.Equal(12, info.Sha256Prefix.Length);

        var r = await tr.TranscribeAsync(new short[16000], new TranscribeSettings(path, LabLanguage.English, 4), CancellationToken.None);
        Assert.False(r.Ok);
        Assert.False(r.Cancelled);
        Assert.False(string.IsNullOrWhiteSpace(r.Error));
        Assert.Equal("", r.Text);
    }

    [Fact]
    public async Task Missing_model_file_and_empty_path_fail_honestly()
    {
        using var tr = new WhisperLabTranscriber();
        var missing = Path.Combine(_tmp, "ggml-not-there.bin");
        var info = tr.DescribeModel(missing);
        Assert.False(info.Usable);
        Assert.Contains("does not exist", info.Problem);
        var r = await tr.TranscribeAsync(new short[16000], new TranscribeSettings(missing, LabLanguage.Hindi, 4), CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("does not exist", r.Error);
        var r2 = await tr.TranscribeAsync(new short[16000], new TranscribeSettings("", LabLanguage.Hindi, 4), CancellationToken.None);
        Assert.False(r2.Ok);
        Assert.Contains("model", r2.Error, StringComparison.OrdinalIgnoreCase);
        Assert.False(tr.DescribeModel("").Usable);
    }

    [Fact]
    public async Task Cancelled_before_start_gives_a_Cancelled_result_from_the_real_transcriber()
    {
        var path = Garbage("ggml-garbage-c.bin", 1000);
        using var tr = new WhisperLabTranscriber();
        using var cts = new CancellationTokenSource(); cts.Cancel();
        var r = await tr.TranscribeAsync(new short[16000], new TranscribeSettings(path, LabLanguage.English, 4), cts.Token);
        Assert.False(r.Ok);
        Assert.True(r.Cancelled);
    }

    [Fact]
    public async Task Corrupt_model_through_the_controller_ends_in_Error_with_the_reason()
    {
        var path = Garbage("ggml-garbage-ctl.bin", 5000);
        using var tr = new WhisperLabTranscriber();
        var a = new FakeLabAudio();
        var c = new LabController(a, tr, new FakeLabSession()) { Settings = new TranscribeSettings(path, LabLanguage.English, 4) };
        c.StartRecording(0); c.StopRecording();
        Assert.True(await LabTestData.WaitFor(c, LabState.Error));
        Assert.False(string.IsNullOrWhiteSpace(c.LastError));
        c.ClearError();
        Assert.Equal(LabState.Idle, c.State);
    }
}
