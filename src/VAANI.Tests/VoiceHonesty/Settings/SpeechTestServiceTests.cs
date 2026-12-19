// VX-c: the speech test of Settings > Speech (record N seconds from the chosen microphone, transcribe locally). Fakes only: no microphone, no model.
using VAANI.App.Interact;
using VAANI.Native.Mic;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Settings;

internal sealed class FakeCatalog : IMicDeviceCatalog
{
    public List<MicDevice> Devices = new() { new MicDevice(0, "Realtek Mic", 1), new MicDevice(2, "USB Headset", 1) };
    public Exception? Throw;
    public IReadOnlyList<MicDevice> List() => Throw is null ? Devices : throw Throw;
}

internal sealed class FakeCapture : IAudioCapture
{
    public event Action<short[]>? FrameAvailable;
    public bool Started, Stopped, Disposed; public Exception? StartThrows; public short[][] Frames = { new short[1600], new short[1600] };
    public void Start() { if (StartThrows is not null) throw StartThrows; Started = true; foreach (var f in Frames) FrameAvailable?.Invoke(f); }
    public void Stop() => Stopped = true;
    public void Dispose() => Disposed = true;
}

internal sealed class FakeWavStt : IWavTranscriber
{
    public int Calls; public byte[]? LastWav; public string? LastTag;
    public Func<CancellationToken, Task<VoiceTranscription>> Result = _ => Task.FromResult(new VoiceTranscription(true, "hello there", 0.9, "fake", null));
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wav16kMono, string languageTag, string engine, CancellationToken ct)
    { Calls++; LastWav = wav16kMono; LastTag = languageTag; return Result(ct); }
}

public class SpeechTestServiceTests
{
    private sealed class Rig
    {
        public FakeCatalog Cat = new(); public FakeCapture Cap = new(); public FakeWavStt Stt = new();
        public SttAvailability Avail = new(SttAvailabilityKind.Installed, null, "m.bin");
        public List<int> Opened = new(); public List<TimeSpan> Delays = new(); public Func<TimeSpan, CancellationToken, Task>? Delay;
        public SpeechTestService Svc => new(Cat, i => { Opened.Add(i); return Cap; }, Stt, () => Avail, Delay ?? ((d, _) => { Delays.Add(d); return Task.CompletedTask; }));
    }

    [Fact]
    public async Task No_model_means_the_microphone_is_never_opened_and_the_exact_reason_comes_back()
    {
        var r = new Rig { Avail = new(SttAvailabilityKind.NotConfigured, "setting 'stt.model.path' is empty (no Whisper ggml model is configured)", null) };
        var res = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttUnavailable, res.Kind);
        Assert.Equal("setting 'stt.model.path' is empty (no Whisper ggml model is configured)", res.Reason);
        Assert.Empty(r.Opened); Assert.Equal(0, r.Stt.Calls);
    }

    [Theory]
    [InlineData(SttAvailabilityKind.ModelMissing)]
    [InlineData(SttAvailabilityKind.ModelInvalid)]
    [InlineData(SttAvailabilityKind.RuntimeMissing)]
    [InlineData(SttAvailabilityKind.NoTranscriber)]
    public async Task Every_unavailable_kind_is_a_typed_failure_without_recording(SttAvailabilityKind kind)
    {
        var r = new Rig { Avail = new(kind, "cause for " + kind, null) };
        var res = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttUnavailable, res.Kind); Assert.Equal("cause for " + kind, res.Reason);
        Assert.Empty(r.Opened);
    }

    [Fact]
    public async Task An_availability_check_that_throws_is_reported()
    {
        var svc = new SpeechTestService(new FakeCatalog(), _ => new FakeCapture(), new FakeWavStt(), () => throw new InvalidOperationException("probe broke"));
        var res = await svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttUnavailable, res.Kind); Assert.Contains("probe broke", res.Reason);
    }

    [Fact]
    public async Task Heard_text_comes_back_from_the_chosen_device_after_exactly_the_requested_time()
    {
        var r = new Rig();
        var res = await r.Svc.RunAsync(2, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.Heard, res.Kind); Assert.Equal("hello there", res.Text); Assert.Equal("USB Headset", res.Device);
        Assert.Equal(new[] { 2 }, r.Opened); Assert.Equal(new[] { TimeSpan.FromSeconds(3) }, r.Delays);
        Assert.True(r.Cap.Started && r.Cap.Stopped && r.Cap.Disposed);
        Assert.NotNull(r.Stt.LastWav); Assert.True(r.Stt.LastWav!.Length > 44);                // a real WAV of what the fake mic delivered
        Assert.Equal("auto", r.Stt.LastTag);
    }

    [Fact]
    public async Task Default_means_the_first_listed_device()
    {
        var r = new Rig();
        await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(new[] { 0 }, r.Opened);
    }

    [Theory]
    [InlineData("hello there", 0.30, SpeechTestKind.LowConfidence)]
    [InlineData("hello there", 0.59, SpeechTestKind.LowConfidence)]
    [InlineData("hello there", 0.60, SpeechTestKind.Heard)]
    public async Task Low_confidence_is_its_own_kind(string text, double conf, SpeechTestKind expected)
    {
        var r = new Rig(); r.Stt.Result = _ => Task.FromResult(new VoiceTranscription(true, text, conf, "fake", null));
        var res = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(expected, res.Kind); Assert.Equal(text, res.Text); Assert.Equal(conf, res.Confidence);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   \t ")]
    public async Task An_empty_or_blank_transcript_is_NoSpeech_not_a_result(string blank)
    {
        var r = new Rig(); r.Stt.Result = _ => Task.FromResult(new VoiceTranscription(true, blank, 0.9, "fake", null));
        Assert.Equal(SpeechTestKind.NoSpeech, (await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default)).Kind);
    }

    [Fact]
    public async Task The_engines_no_speech_answer_is_NoSpeech_and_any_other_error_is_SttFailed_with_its_text()
    {
        var r = new Rig();
        r.Stt.Result = _ => Task.FromResult(new VoiceTranscription(false, "", 0, "w", VAANI.Native.Stt.WhisperNetTranscriber.NoSpeechError));
        Assert.Equal(SpeechTestKind.NoSpeech, (await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default)).Kind);
        r.Stt.Result = _ => Task.FromResult(new VoiceTranscription(false, "", 0, "w", "speech engine failed to run (DllNotFoundException): whisper.dll"));
        var f = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttFailed, f.Kind); Assert.Contains("whisper.dll", f.Reason);
        r.Stt.Result = _ => Task.FromResult(new VoiceTranscription(false, "", 0, "w", null));
        var g = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttFailed, g.Kind); Assert.False(string.IsNullOrWhiteSpace(g.Reason));
    }

    [Fact]
    public async Task An_engine_that_throws_is_SttFailed_not_swallowed()
    {
        var r = new Rig(); r.Stt.Result = _ => throw new InvalidOperationException("model load blew up");
        var res = await r.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.SttFailed, res.Kind); Assert.Contains("model load blew up", res.Reason);
    }

    [Fact]
    public async Task No_devices_a_wrong_index_a_busy_device_and_a_silent_device_are_each_MicFailed_with_the_cause()
    {
        var none = new Rig(); none.Cat.Devices.Clear();
        var a = await none.Svc.RunAsync(null, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.MicFailed, a.Kind); Assert.Contains("no microphone", a.Reason);

        var wrong = new Rig();
        var b = await wrong.Svc.RunAsync(9, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.MicFailed, b.Kind); Assert.Contains("9", b.Reason); Assert.Contains("Realtek Mic", b.Reason);

        var busy = new Rig(); busy.Cap.StartThrows = new InvalidOperationException("MmSystemException: device already in use");
        var c = await busy.Svc.RunAsync(0, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.MicFailed, c.Kind); Assert.Contains("already in use", c.Reason); Assert.Contains("Realtek Mic", c.Reason);
        Assert.Equal(0, busy.Stt.Calls);

        var silent = new Rig(); silent.Cap.Frames = Array.Empty<short[]>();
        var d = await silent.Svc.RunAsync(0, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.MicFailed, d.Kind); Assert.Contains("no audio", d.Reason);

        var broken = new Rig(); broken.Cat.Throw = new InvalidOperationException("enumeration failed");
        var e = await broken.Svc.RunAsync(0, TimeSpan.FromSeconds(3), "auto", default);
        Assert.Equal(SpeechTestKind.MicFailed, e.Kind); Assert.Contains("enumeration failed", e.Reason);
    }

    [Fact]
    public async Task Pressing_stop_during_the_recording_closes_the_microphone_and_never_transcribes()
    {
        var r = new Rig(); using var cts = new CancellationTokenSource();
        r.Delay = async (d, ct) => { cts.Cancel(); await Task.Delay(Timeout.Infinite, ct); };   // the "3 seconds" never pass: the user stopped it
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Svc.RunAsync(0, TimeSpan.FromSeconds(3), "auto", cts.Token));
        Assert.True(r.Cap.Stopped && r.Cap.Disposed); Assert.Equal(0, r.Stt.Calls);
    }

    [Fact]
    public async Task Stop_while_the_engine_is_slow_ends_the_test_without_waiting_for_it()
    {
        var r = new Rig(); using var cts = new CancellationTokenSource();
        r.Stt.Result = async ct => { cts.Cancel(); await Task.Delay(TimeSpan.FromSeconds(30), ct); return new VoiceTranscription(true, "never", 1, "f", null); };
        var sw = System.Diagnostics.Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => r.Svc.RunAsync(0, TimeSpan.FromSeconds(3), "auto", cts.Token));
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(5));
        Assert.True(r.Cap.Disposed);
    }
}
