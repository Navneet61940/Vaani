// TEST ONLY (owner 2026-12-18: "do the testing with voice mode" on a PC whose only audio device is the RDP "Remote Audio" with nobody speaking).
// Switched on ONLY by the environment variable VAANI_TEST_MIC_DIR. The microphone is then a folder: every *.wav dropped there is played into the live
// microphone path as real-time 16 kHz mono blocks (silence in between), so VAD, wake-word logic, speech-to-text and Live Mode run exactly as for a person speaking.
// Spoken text comes from the Windows speech voice, so it is synthetic speech, NOT a person: results say so. A played file is renamed to *.played.
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace VAANI.Native.Mic;

public sealed class FileTestMicCatalog : IMicDeviceCatalog
{
    public IReadOnlyList<MicDevice> List() => new[] { new MicDevice(0, "TEST file microphone (VAANI_TEST_MIC_DIR)", 1) };
}

public sealed class FileTestCapture : IAudioCapture
{
    private const int Block = 320;   // 20 ms at 16 kHz
    private readonly string _dir;
    private CancellationTokenSource? _cts;
    private Task? _pump;
    public event Action<short[]>? FrameAvailable;

    public FileTestCapture(string dir) { _dir = dir; Directory.CreateDirectory(dir); }

    public void Start()
    {
        _cts = new CancellationTokenSource(); var ct = _cts.Token;
        _pump = Task.Run(() => Pump(ct));
    }

    public void Stop() { try { _cts?.Cancel(); _pump?.Wait(1000); } catch (Exception) { } }
    public void Dispose() => Stop();

    private void Pump(CancellationToken ct)
    {
        var clock = System.Diagnostics.Stopwatch.StartNew(); long sent = 0;
        short[]? current = null; var pos = 0;
        while (!ct.IsCancellationRequested)
        {
            if (current is null || pos >= current.Length)
            {
                current = null;
                var next = Directory.EnumerateFiles(_dir, "*.wav").OrderBy(p => p, StringComparer.Ordinal).FirstOrDefault();
                if (next is not null)
                {
                    try { current = Load(next); pos = 0; File.Move(next, Path.ChangeExtension(next, ".played"), true); }
                    catch (Exception) { try { File.Move(next, Path.ChangeExtension(next, ".bad"), true); } catch (Exception) { } current = null; }
                }
            }
            var block = new short[Block];
            if (current is not null) { var n = Math.Min(Block, current.Length - pos); Array.Copy(current, pos, block, 0, n); pos += n; }
            try { FrameAvailable?.Invoke(block); } catch (Exception) { }
            sent++;
            var wait = (int)(sent * 20 - clock.ElapsedMilliseconds);
            if (wait > 0) Thread.Sleep(wait);
        }
    }

    /// <summary>Any wav to 16 kHz mono PCM16, with 400 ms of silence before and 900 ms after (so the VAD sees a clean start and a clean end).</summary>
    private static short[] Load(string path)
    {
        using var reader = new AudioFileReader(path);
        ISampleProvider sp = reader;
        if (reader.WaveFormat.Channels > 1) sp = new StereoToMonoSampleProvider(sp);
        if (sp.WaveFormat.SampleRate != 16000) sp = new WdlResamplingSampleProvider(sp, 16000);
        var all = new List<short>(); all.AddRange(new short[6400]);
        var buf = new float[4096]; int r;
        while ((r = sp.Read(buf.AsSpan())) > 0) for (var i = 0; i < r; i++) all.Add((short)Math.Clamp(buf[i] * 32767f, short.MinValue, short.MaxValue));
        all.AddRange(new short[14400]);
        return all.ToArray();
    }
}
