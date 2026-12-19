// Live microphone blocks for hands-free listening (wave 5, W5Ca). Unlike NAudioMicrophoneInput (which records ONE utterance after
// StartRecording), this keeps the device open and publishes 16 kHz mono PCM16 blocks, and keeps a ~1 s ring buffer so the first
// moments of an utterance (before the VAD confirmed speech) can be fetched afterwards (PreRoll). No STT, no VAD here: pure capture.
// Honest limits: one device at a time; no resampling (the capture is opened as 16 kHz mono and a driver that cannot do that fails with
// OpenFailed and its reason); no echo cancellation (see VoiceConversationLoop for the level-based echo gate).
namespace VAANI.Native.Mic;

public enum MicStartFailure { None, NoDevice, DeviceNotFound, OpenFailed, Disposed }

/// <summary>Result of opening the microphone: a typed reason plus a plain sentence.</summary>
public sealed record MicStartResult(bool Started, MicStartFailure Failure, string Detail, MicDevice? Device);

/// <summary>A live source of 16 kHz mono PCM16 blocks.</summary>
public interface IMicFrameSource : IDisposable
{
    /// <summary>One block (about 20 ms on the real device). Raised on the capture thread.</summary>
    event Action<short[]>? Frame;
    bool IsRunning { get; }
    MicDevice? Device { get; }
    IReadOnlyList<MicDevice> ListDevices();
    /// <summary>Opens the device (-1 = first available). Never throws; the failure is typed.</summary>
    MicStartResult Start(int deviceIndex = -1);
    void Stop();
    /// <summary>The most recent <paramref name="ms"/> milliseconds of audio (at most the ring capacity), oldest first.</summary>
    short[] PreRoll(int ms);
}

/// <summary>Thread-safe PCM ring buffer.</summary>
public sealed class PcmRingBuffer
{
    private readonly short[] _buf;
    private readonly object _gate = new();
    private int _write;
    private int _count;

    public PcmRingBuffer(int capacitySamples)
    {
        if (capacitySamples <= 0) throw new ArgumentOutOfRangeException(nameof(capacitySamples));
        _buf = new short[capacitySamples];
    }

    public int Capacity => _buf.Length;
    public int Count { get { lock (_gate) return _count; } }

    public void Append(short[] pcm)
    {
        if (pcm is null || pcm.Length == 0) return;
        lock (_gate)
        {
            var src = pcm.Length > _buf.Length ? pcm.AsSpan(pcm.Length - _buf.Length) : pcm.AsSpan();
            foreach (var s in src) { _buf[_write] = s; _write = (_write + 1) % _buf.Length; }
            _count = Math.Min(_buf.Length, _count + src.Length);
        }
    }

    public short[] Last(int samples)
    {
        lock (_gate)
        {
            var n = Math.Clamp(samples, 0, _count);
            var r = new short[n];
            var start = (_write - n + _buf.Length * 2) % _buf.Length;
            for (var i = 0; i < n; i++) r[i] = _buf[(start + i) % _buf.Length];
            return r;
        }
    }

    public void Clear() { lock (_gate) { _write = 0; _count = 0; } }
}

public sealed class NAudioMicFrameSource : IMicFrameSource
{
    public const int SampleRate = 16000;
    public const int DefaultRingMs = 1000;
    private readonly IMicDeviceCatalog _devices;
    private readonly Func<int, IAudioCapture> _captureFactory;
    private readonly PcmRingBuffer _ring;
    private readonly object _gate = new();
    private IAudioCapture? _capture;
    private bool _disposed;

    public NAudioMicFrameSource() : this(new NAudioMicDeviceCatalog(), i => new NAudioCapture(i)) { }

    public NAudioMicFrameSource(IMicDeviceCatalog devices, Func<int, IAudioCapture> captureFactory, int ringMs = DefaultRingMs)
    {
        _devices = devices ?? throw new ArgumentNullException(nameof(devices));
        _captureFactory = captureFactory ?? throw new ArgumentNullException(nameof(captureFactory));
        _ring = new PcmRingBuffer(SampleRate * Math.Max(100, ringMs) / 1000);
    }

    public event Action<short[]>? Frame;
    public bool IsRunning { get { lock (_gate) return _capture is not null; } }
    public MicDevice? Device { get; private set; }
    public IReadOnlyList<MicDevice> ListDevices() => _devices.List();

    public MicStartResult Start(int deviceIndex = -1)
    {
        lock (_gate)
        {
            if (_disposed) return new(false, MicStartFailure.Disposed, "The microphone source was closed.", null);
            if (_capture is not null) return new(true, MicStartFailure.None, "Already listening.", Device);
            var list = _devices.List();
            if (list.Count == 0) return new(false, MicStartFailure.NoDevice, "No microphone / capture device was found.", null);
            var idx = deviceIndex < 0 ? list[0].Index : deviceIndex;
            var dev = list.FirstOrDefault(d => d.Index == idx);
            if (dev is null)
                return new(false, MicStartFailure.DeviceNotFound,
                    $"Capture device {idx} does not exist. Available: {string.Join(", ", list.Select(d => $"{d.Index}={d.Name}"))}.", null);
            IAudioCapture? cap = null;
            try
            {
                _ring.Clear();
                cap = _captureFactory(idx);
                cap.FrameAvailable += OnCapture;
                cap.Start();
                _capture = cap; Device = dev;
                return new(true, MicStartFailure.None, $"Listening on '{dev.Name}' (16 kHz mono).", dev);
            }
            catch (Exception ex)
            {
                try { if (cap is not null) { cap.FrameAvailable -= OnCapture; cap.Dispose(); } } catch (Exception) { }
                return new(false, MicStartFailure.OpenFailed, $"Could not open '{dev.Name}': {ex.Message}", dev);
            }
        }
    }

    private void OnCapture(short[] block)
    {
        if (block is null || block.Length == 0) return;
        _ring.Append(block); // the ring is filled before subscribers run, so PreRoll() inside a Frame handler already contains this block
        try { Frame?.Invoke(block); } catch (Exception) { /* a subscriber never stops the capture thread */ }
    }

    public void Stop()
    {
        IAudioCapture? c;
        lock (_gate) { c = _capture; _capture = null; }
        if (c is null) return;
        try { c.FrameAvailable -= OnCapture; } catch (Exception) { }
        try { c.Stop(); } catch (Exception) { }
        try { c.Dispose(); } catch (Exception) { }
    }

    public short[] PreRoll(int ms) => _ring.Last(SampleRate * Math.Max(0, ms) / 1000);

    public void Dispose()
    {
        lock (_gate) _disposed = true;
        Stop();
    }
}
