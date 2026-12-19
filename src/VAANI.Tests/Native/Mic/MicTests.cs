using VAANI.Native.Mic;
using Xunit;

namespace VAANI.Tests.Native.Mic;

public class MicTests
{
    private static short[] Frame(double amp, int n = 320) =>
        Enumerable.Range(0, n).Select(i => (short)(amp * 32767 * Math.Sin(2 * Math.PI * 300 * i / 16000))).ToArray();

    [Fact]
    public void Vad_starts_after_debounce_and_ends_after_hangover()
    {
        var vad = new EnergyVad(new VadOptions(StartFrames: 3, HangoverFrames: 5));
        var loud = Frame(0.3); var quiet = Frame(0.0);
        Assert.Equal(VadEvent.None, vad.Process(loud));
        Assert.Equal(VadEvent.None, vad.Process(loud));
        Assert.Equal(VadEvent.SpeechStarted, vad.Process(loud));
        for (int i = 0; i < 4; i++) Assert.Equal(VadEvent.None, vad.Process(quiet));
        Assert.True(vad.InSpeech);
        Assert.Equal(VadEvent.SpeechEnded, vad.Process(quiet));
        Assert.False(vad.InSpeech);
    }

    [Fact]
    public void Vad_hangover_bridges_short_pauses()
    {
        var vad = new EnergyVad(new VadOptions(StartFrames: 1, HangoverFrames: 5));
        vad.Process(Frame(0.3));
        for (int i = 0; i < 3; i++) vad.Process(Frame(0));
        Assert.Equal(VadEvent.None, vad.Process(Frame(0.3)));
        Assert.True(vad.InSpeech);
    }

    [Fact]
    public void Vad_ignores_isolated_clicks_and_silence()
    {
        var vad = new EnergyVad(new VadOptions(StartFrames: 3));
        Assert.Equal(VadEvent.None, vad.Process(Frame(0.5)));
        Assert.Equal(VadEvent.None, vad.Process(Frame(0)));
        Assert.Equal(VadEvent.None, vad.Process(Frame(0.5)));
        Assert.False(vad.InSpeech);
        Assert.Equal(VadEvent.None, vad.Process(Array.Empty<short>()));
    }

    [Fact]
    public void Level_meter_scale()
    {
        Assert.Equal(0, LevelMeter.ToUnit(0));
        Assert.Equal(1, LevelMeter.ToUnit(1), 6);
        Assert.Equal(0.5, LevelMeter.ToUnit(0.0316), 2); // -30 dB
        var (rms, peak) = LevelMeter.Measure(Frame(0.5));
        Assert.True(peak > rms && rms > 0.8);
    }

    private sealed class NoDevices : IMicDeviceCatalog { public IReadOnlyList<MicDevice> List() => Array.Empty<MicDevice>(); }
    private sealed class OneDevice : IMicDeviceCatalog { public IReadOnlyList<MicDevice> List() => new[] { new MicDevice(0, "Fake Mic", 1) }; }
    private sealed class FakeCapture : IAudioCapture
    {
        public event Action<short[]>? FrameAvailable; public bool Started, Stopped;
        public void Start() => Started = true; public void Stop() => Stopped = true; public void Dispose() { }
        public void Feed(short[] f) => FrameAvailable?.Invoke(f);
    }

    [Fact]
    public void No_device_gives_Started_false_with_real_reason_and_never_opens_capture()
    {
        bool opened = false;
        var m = new NAudioMicrophoneInput(new NoDevices(), _ => { opened = true; return new FakeCapture(); }, null, new VadOptions());
        var (ok, detail) = m.StartRecording();
        Assert.False(ok); Assert.Contains("No microphone", detail); Assert.False(opened); Assert.False(m.IsRecording);
    }

    [Fact]
    public void Bad_device_index_is_reported()
    {
        var m = new NAudioMicrophoneInput(new OneDevice(), _ => new FakeCapture(), null, new VadOptions()) { DeviceIndex = 7 };
        var (ok, detail) = m.StartRecording();
        Assert.False(ok); Assert.Contains("7", detail); Assert.Contains("Fake Mic", detail);
    }

    [Fact]
    public async Task Fake_capture_records_to_memory_wav_with_levels_and_vad()
    {
        var cap = new FakeCapture();
        var m = new NAudioMicrophoneInput(new OneDevice(), _ => cap, null, new VadOptions(StartFrames: 2, HangoverFrames: 2));
        var vads = new List<VadEvent>(); double lastRms = -1;
        m.VadChanged += vads.Add; m.LevelChanged += (r, p) => lastRms = r;
        var (ok, _) = m.StartRecording(); Assert.True(ok); Assert.True(cap.Started); Assert.True(m.IsRecording);
        for (int i = 0; i < 3; i++) cap.Feed(Frame(0.3));
        for (int i = 0; i < 3; i++) cap.Feed(Frame(0));
        Assert.Equal(new[] { VadEvent.SpeechStarted, VadEvent.SpeechEnded }, vads);
        Assert.Equal(0, lastRms);
        var t = await m.StopAndTranscribeAsync("en-US", "x");
        Assert.True(cap.Stopped); Assert.False(m.IsRecording);
        Assert.False(t.Succeeded); Assert.Contains("No speech-to-text", t.Error);
        var wav = m.StopRecording(); // second stop = empty wav, no crash
        Assert.NotNull(VAANI.Native.Tts.PcmWavData.TryParse(wav));
    }

    [Fact]
    public async Task Recorded_audio_is_16k_mono_and_reaches_the_transcriber_unchanged()
    {
        var cap = new FakeCapture(); byte[]? seen = null;
        var m = new NAudioMicrophoneInput(new OneDevice(), _ => cap, new Stt(b => seen = b), new VadOptions());
        m.StartRecording(); cap.Feed(Frame(0.2, 1600));
        var t = await m.StopAndTranscribeAsync("hi-IN", "whisper");
        Assert.True(t.Succeeded);
        var pcm = VAANI.Native.Tts.PcmWavData.TryParse(seen!);
        Assert.Equal(16000, pcm!.SampleRate); Assert.Equal(1, pcm.Channels); Assert.Equal(1600, pcm.Samples.Length);
    }

    private sealed class Stt(Action<byte[]> cb) : IWavTranscriber
    {
        public Task<VAANI.App.Interact.VoiceTranscription> TranscribeWavAsync(byte[] w, string l, string e, CancellationToken ct)
        { cb(w); return Task.FromResult(new VAANI.App.Interact.VoiceTranscription(true, "ok", 1, e, null)); }
    }

    [Fact]
    public void Device_listing_does_not_throw_on_this_machine()
    {
        var l = new NAudioMicDeviceCatalog().List(); // enumerates only; never opens a device
        Assert.NotNull(l);
    }
}
