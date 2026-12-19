using System.IO;
using NAudio.Wave;

namespace VAANI.Native.Mic;

public sealed record MicDevice(int Index, string Name, int Channels);

public interface IMicDeviceCatalog { IReadOnlyList<MicDevice> List(); }

public sealed class NAudioMicDeviceCatalog : IMicDeviceCatalog
{
    public IReadOnlyList<MicDevice> List()
    {
        var l = new List<MicDevice>();
        try
        {
            for (int i = 0; i < WaveInEvent.DeviceCount; i++)
            {
                var c = WaveInEvent.GetCapabilities(i);
                l.Add(new MicDevice(i, c.ProductName, c.Channels));
            }
        }
        catch { /* enumeration failure == no devices; caller reports honestly */ }
        return l;
    }
}

/// <summary>Capture abstraction so the recording flow is testable without a real microphone.</summary>
public interface IAudioCapture : IDisposable
{
    event Action<short[]>? FrameAvailable; // 16 kHz mono 16-bit PCM
    void Start();
    void Stop();
}

public sealed class NAudioCapture : IAudioCapture
{
    // Owner 2026-12-19 ("recording voice is wrong"): the real clip from his microphone was 0.6 s of choppy sound, then silence, and Whisper wrote a different wrong sentence for it every time.
    // Before: 20 ms buffers x 3 (60 ms of slack) and EVERY subscriber (voice-activity detector, levels, ring buffer ...) ran inside Windows' capture callback; one slow frame and Windows drops audio.
    // Now: 8 buffers (160 ms of slack), the callback only copies the block into a queue, and ONE worker thread hands the blocks to the subscribers in order.
    // mic.stats (every 10 s while listening) shows what really arrives: samples per second (16000 expected), the largest gap between two callbacks and the longest wait in the queue.
    private readonly WaveInEvent _in;
    private readonly System.Collections.Concurrent.BlockingCollection<(short[] Block, long At)> _queue = new(new System.Collections.Concurrent.ConcurrentQueue<(short[], long)>());
    private readonly Thread _worker;
    private long _startTicks, _lastTicks, _samples, _maxGapTicks, _maxWaitTicks, _statsAt; private int _maxQueued, _blocks;
    public event Action<short[]>? FrameAvailable;
    public NAudioCapture(int deviceIndex)
    {
        _in = new WaveInEvent { DeviceNumber = deviceIndex, WaveFormat = new WaveFormat(16000, 16, 1), BufferMilliseconds = 20, NumberOfBuffers = 8 };
        _in.DataAvailable += (_, e) =>
        {
            var now = System.Diagnostics.Stopwatch.GetTimestamp();
            var s = new short[e.BytesRecorded / 2];
            Buffer.BlockCopy(e.Buffer, 0, s, 0, s.Length * 2);
            if (_lastTicks != 0) _maxGapTicks = Math.Max(_maxGapTicks, now - _lastTicks);
            _lastTicks = now; _samples += s.Length; _blocks++;
            try { _queue.Add((s, now)); } catch (Exception) { /* closed while stopping */ }
            _maxQueued = Math.Max(_maxQueued, _queue.Count);
        };
        _worker = new Thread(Work) { IsBackground = true, Name = "vaani-mic-frames" };
        _worker.Start();
    }

    private void Work()
    {
        try
        {
            foreach (var (block, at) in _queue.GetConsumingEnumerable())
            {
                var now = System.Diagnostics.Stopwatch.GetTimestamp();
                _maxWaitTicks = Math.Max(_maxWaitTicks, now - at);
                try { FrameAvailable?.Invoke(block); } catch (Exception) { /* a subscriber never stops the capture */ }
                if (_startTicks != 0 && now - _statsAt >= System.Diagnostics.Stopwatch.Frequency * 10) LogStats(now);
            }
        }
        catch (Exception) { }
    }

    private void LogStats(long now)
    {
        var f = (double)System.Diagnostics.Stopwatch.Frequency; var secs = Math.Max(0.001, (now - (_statsAt == 0 ? _startTicks : _statsAt)) / f);
        try
        {
            VAANI.Diagnostics.VaaniLog.Info("mic.stats", new { samples_per_sec = (long)(Interlocked.Exchange(ref _samples, 0) / secs), blocks = Interlocked.Exchange(ref _blocks, 0),
                max_gap_ms = (long)(Interlocked.Exchange(ref _maxGapTicks, 0) * 1000 / f), max_queue_wait_ms = (long)(Interlocked.Exchange(ref _maxWaitTicks, 0) * 1000 / f), max_queued = Interlocked.Exchange(ref _maxQueued, 0) });
        }
        catch (Exception) { }
        _statsAt = now;
    }

    public void Start() { _startTicks = _statsAt = System.Diagnostics.Stopwatch.GetTimestamp(); _in.StartRecording(); }
    public void Stop() { try { _in.StopRecording(); } catch { } }
    public void Dispose() { try { _in.Dispose(); } catch { } try { _queue.CompleteAdding(); } catch { } }
}
