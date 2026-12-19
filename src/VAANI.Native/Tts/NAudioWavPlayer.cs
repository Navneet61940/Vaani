using System.IO;
using System.Diagnostics;
using NAudio.Wave;

namespace VAANI.Native.Tts;

/// <summary>Plays WAV bytes through NAudio WaveOutEvent. Stop() stops the device immediately.</summary>
public sealed class NAudioWavPlayer : IWavPlayer
{
    private readonly object _gate = new();
    private WaveOutEvent? _out;
    private TaskCompletionSource<bool>? _stopped;
    private volatile bool _stopRequested;

    public static bool HasOutputDevice() { try { return WaveOut.DeviceCount > 0; } catch { return false; } }

    public async Task<PlayResult> PlayAsync(byte[] wav, double volume, Action<double>? onPosition, CancellationToken ct)
    {
        if (!HasOutputDevice()) return new PlayResult(PlayEnd.NoDevice, "No audio output device (WaveOut.DeviceCount == 0).");
        _stopRequested = false;
        WaveFileReader reader; WaveOutEvent dev;
        var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            reader = new WaveFileReader(new MemoryStream(wav));
            dev = new WaveOutEvent { DeviceNumber = -1 };
            dev.Init(reader);
            dev.Volume = (float)Math.Clamp(volume, 0, 1);
            dev.PlaybackStopped += (_, e) => done.TrySetResult(true);
        }
        catch (Exception ex) { return new PlayResult(PlayEnd.NoDevice, "Audio device could not be opened: " + ex.Message); }

        lock (_gate) { _out = dev; _stopped = done; }
        using var reg = ct.Register(() => Stop());
        try
        {
            if (_stopRequested || ct.IsCancellationRequested) return new PlayResult(PlayEnd.Stopped, null);
            dev.Play();
            while (!done.Task.IsCompleted)
            {
                if (onPosition is not null)
                {
                    try { onPosition(reader.CurrentTime.TotalSeconds); } catch { }
                }
                await Task.WhenAny(done.Task, Task.Delay(15)).ConfigureAwait(false);
            }
            return new PlayResult(_stopRequested || ct.IsCancellationRequested ? PlayEnd.Stopped : PlayEnd.Finished, null);
        }
        catch (Exception ex) { return new PlayResult(PlayEnd.Failed, ex.Message); }
        finally
        {
            lock (_gate) { _out = null; _stopped = null; }
            try { dev.Dispose(); } catch { }
            try { reader.Dispose(); } catch { }
        }
    }

    public void Stop()
    {
        WaveOutEvent? d; 
        lock (_gate) { _stopRequested = true; d = _out; }
        try { d?.Stop(); } catch { }
    }
}
