using System.IO;
using VAANI.App.Interact;
using VAANI.Native.Tts;

namespace VAANI.Native.Mic;

/// <summary>Speech-to-text hook (the Stt worker's engine plugs in here).</summary>
public interface IWavTranscriber
{
    Task<VoiceTranscription> TranscribeWavAsync(byte[] wav16kMono, string languageTag, string engine, CancellationToken ct);
}

/// <summary>
/// 16 kHz mono capture with device selection, level meter and VAD. Recording stays in memory (or an explicit temp wav);
/// nothing else is written. Started=false carries the real reason when no device exists.
/// </summary>
public sealed class NAudioMicrophoneInput : IMicrophoneInput, IDisposable
{
    public const int SampleRate = 16000;
    private readonly IMicDeviceCatalog _devices;
    private readonly Func<int, IAudioCapture> _captureFactory;
    private IWavTranscriber? _stt;

    /// <summary>True when a speech-to-text engine is attached (without one every transcription fails with a typed error).</summary>
    public bool HasTranscriber => _stt is not null;

    /// <summary>Attaches the speech-to-text engine when none is set yet. Returns false (and changes nothing) when one is already attached.</summary>
    public bool AttachTranscriber(IWavTranscriber transcriber)
    {
        if (transcriber is null) throw new ArgumentNullException(nameof(transcriber));
        if (_stt is not null) return false;
        _stt = transcriber; return true;
    }
    private readonly VadOptions _vadOptions;
    private readonly object _gate = new();
    private IAudioCapture? _capture;
    private List<short> _buffer = new();
    private EnergyVad _vad;

    public int DeviceIndex { get; set; } = -1; // -1 = first available
    public bool IsRecording { get; private set; }
    public bool InSpeech => _vad.InSpeech;
    public double LastLevel { get; private set; }
    public double LastPeak { get; private set; }
    public event Action<double, double>? LevelChanged; // (rms 0..1, peak 0..1)
    public event Action<VadEvent>? VadChanged;

    public NAudioMicrophoneInput(IWavTranscriber? stt = null)
        : this(new NAudioMicDeviceCatalog(), i => new NAudioCapture(i), stt, new VadOptions()) { }

    public NAudioMicrophoneInput(IMicDeviceCatalog devices, Func<int, IAudioCapture> captureFactory, IWavTranscriber? stt, VadOptions vad)
    {
        _devices = devices; _captureFactory = captureFactory; _stt = stt; _vadOptions = vad; _vad = new EnergyVad(vad);
    }

    public IReadOnlyList<MicDevice> ListDevices() => _devices.List();

    public (bool Started, string Detail) StartRecording()
    {
        lock (_gate)
        {
            if (IsRecording) return (true, "Already recording.");
            var list = _devices.List();
            if (list.Count == 0) return (false, "No microphone/capture device found (WaveIn device count is 0).");
            int idx = DeviceIndex < 0 ? list[0].Index : DeviceIndex;
            var dev = list.FirstOrDefault(d => d.Index == idx);
            if (dev is null) return (false, $"Capture device index {idx} does not exist. Available: {string.Join(", ", list.Select(d => $"{d.Index}={d.Name}"))}.");
            try
            {
                _buffer = new List<short>(SampleRate * 10);
                _vad = new EnergyVad(_vadOptions);
                _capture = _captureFactory(idx);
                _capture.FrameAvailable += OnFrame;
                _capture.Start();
                IsRecording = true;
                return (true, $"Recording 16 kHz mono from '{dev.Name}'.");
            }
            catch (Exception ex)
            {
                try { _capture?.Dispose(); } catch { }
                _capture = null;
                return (false, $"Could not open '{dev.Name}': {ex.Message}");
            }
        }
    }

    internal void OnFrame(short[] frame)
    {
        lock (_gate) { if (!IsRecording) return; _buffer.AddRange(frame); }
        var (rms, peak) = LevelMeter.Measure(frame);
        LastLevel = rms; LastPeak = peak;
        LevelChanged?.Invoke(rms, peak);
        var ev = _vad.Process(frame);
        if (ev != VadEvent.None) VadChanged?.Invoke(ev);
    }

    /// <summary>Stops capture and returns the 16 kHz mono WAV bytes (in memory).</summary>
    public byte[] StopRecording()
    {
        short[] data;
        lock (_gate)
        {
            if (!IsRecording) return PcmWavData.Build(Array.Empty<short>(), SampleRate);
            IsRecording = false;
            try { _capture?.Stop(); } catch { }
            try { _capture?.Dispose(); } catch { }
            _capture = null;
            data = _buffer.ToArray();
        }
        return PcmWavData.Build(data, SampleRate);
    }

    /// <summary>Optional: write a recording to an explicit temp wav (never elsewhere).</summary>
    public static string SaveTempWav(byte[] wav)
    {
        string p = Path.Combine(Path.GetTempPath(), "vaani-mic-" + Guid.NewGuid().ToString("N") + ".wav");
        File.WriteAllBytes(p, wav);
        return p;
    }

    public async Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default)
    {
        bool was = IsRecording;
        var wav = StopRecording();
        if (!was) return new VoiceTranscription(false, "", 0, "none", "Not recording.");
        return await TranscribeWavAsync(wav, languageTag, engine, ct).ConfigureAwait(false);
    }

    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default)
    {
        if (_stt is null)
            return Task.FromResult(new VoiceTranscription(false, "", 0, "none", "No speech-to-text engine is configured for the microphone input."));
        return _stt.TranscribeWavAsync(wavBytes, languageTag, engine, ct);
    }

    public void Dispose() { if (IsRecording) StopRecording(); }
}
