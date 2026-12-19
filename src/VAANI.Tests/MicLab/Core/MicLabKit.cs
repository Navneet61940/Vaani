// Shared fakes and synthetic audio for the Mic Lab core tests (no real microphone, no model, temp folders only).
using VAANI.MicLab.Core;
using VAANI.Native.Mic;

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Tests.MicLab.Core;

internal static class Pcm
{
    public const int Rate = 16000;
    public static short[] Silence(int ms) => new short[Rate * ms / 1000];
    public static short[] Tone(int ms, double amp = 0.3, double hz = 300)
    {
        var a = new short[Rate * ms / 1000];
        for (int i = 0; i < a.Length; i++) a[i] = (short)Math.Round(amp * 32767 * Math.Sin(2 * Math.PI * hz * i / Rate));
        return a;
    }
    public static short[] Noise(int ms, int amp, int seed = 1)
    {
        var r = new Random(seed); var a = new short[Rate * ms / 1000];
        for (int i = 0; i < a.Length; i++) a[i] = (short)r.Next(-amp, amp + 1);
        return a;
    }
    public static short[] Cat(params short[][] parts) => parts.SelectMany(p => p).ToArray();
    /// <summary>20 ms blocks.</summary>
    public static IEnumerable<short[]> Blocks(short[] pcm, int ms = 20)
    {
        var n = Rate * ms / 1000;
        for (int i = 0; i < pcm.Length; i += n) yield return pcm.AsSpan(i, Math.Min(n, pcm.Length - i)).ToArray();
    }
}

/// <summary>Manual clock: only moves when the test says so. Timers are the real ones of the base class (never fire in a short test).</summary>
internal sealed class ManualTime : TimeProvider
{
    private long _ms;
    private readonly DateTimeOffset _t0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    public void Advance(double ms) => _ms += (long)ms;
    public void Set(double ms) => _ms = (long)ms;
    public override long GetTimestamp() => _ms;
    public override long TimestampFrequency => 1000;
    public override DateTimeOffset GetUtcNow() => _t0.AddMilliseconds(_ms);
    public DateTimeOffset T0 => _t0;
    /// <summary>No real timers: the tests drive CheckStall / Tick themselves.</summary>
    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) => new NoTimer();
    private sealed class NoTimer : ITimer
    {
        public bool Change(TimeSpan dueTime, TimeSpan period) => true;
        public void Dispose() { }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}

internal sealed class FakeCatalog : ILabDeviceCatalog
{
    public List<LabDevice> Devices { get; } = new() { new LabDevice(0, "Microphone (Test)", 1, DeviceKind.Physical, null, null) };
    public IReadOnlyList<LabDevice> List() => Devices.ToList();
}

internal sealed class FakeSource : IMicFrameSource
{
    private readonly List<short> _all = new();
    public event Action<short[]>? Frame;
    public bool IsRunning { get; private set; }
    public MicDevice? Device { get; private set; }
    public MicStartResult? NextStart { get; set; }
    public int StartCalls, StopCalls;
    public IReadOnlyList<MicDevice> ListDevices() => new[] { new MicDevice(0, "Microphone (Test)", 1) };
    public MicStartResult Start(int deviceIndex = -1)
    {
        StartCalls++;
        if (NextStart is { } r) { NextStart = null; return r; }
        IsRunning = true; Device = new MicDevice(Math.Max(0, deviceIndex), "Microphone (Test)", 1);
        return new MicStartResult(true, MicStartFailure.None, "Listening (fake).", Device);
    }
    public void Stop() { StopCalls++; IsRunning = false; }
    public short[] PreRoll(int ms) { var n = Math.Min(_all.Count, Pcm.Rate * ms / 1000); return _all.Skip(_all.Count - n).ToArray(); }
    public void Dispose() { IsRunning = false; }
    /// <summary>Delivers audio as 20 ms blocks on the calling thread.</summary>
    public void Emit(short[] pcm)
    {
        foreach (var b in Pcm.Blocks(pcm)) { _all.AddRange(b); Frame?.Invoke(b); }
    }
}

internal sealed class FakeTranscriber : ILabTranscriber
{
    public Func<short[], TranscribeSettings, TranscribeResult>? Handler { get; set; }
    public Func<CancellationToken, Task>? Gate { get; set; }
    public int Calls;
    public List<TranscribeSettings> SeenSettings { get; } = new();

    public static TranscribeResult Ok(string text, TranscribeSettings s, double audioSec = 1, double transcribeMs = 100, double loadMs = 0)
        => new(true, text, "hi", 0.9, audioSec, new StageTimings(0, 0, loadMs, transcribeMs), transcribeMs / (audioSec * 1000), "fake", null, s);

    public async Task<TranscribeResult> TranscribeAsync(short[] pcm16k, TranscribeSettings settings, CancellationToken ct, double recordMs = 0, double vadTailMs = 0)
    {
        Interlocked.Increment(ref Calls);
        lock (SeenSettings) SeenSettings.Add(settings);
        if (Gate is not null)
        {
            try { await Gate(ct); }
            catch (OperationCanceledException) { return new TranscribeResult(false, "", null, 0, pcm16k.Length / 16000.0, new StageTimings(recordMs, vadTailMs, 0, 0), 0, "fake", "cancelled", settings, true); }
        }
        var r = Handler?.Invoke(pcm16k, settings) ?? Ok("hello", settings, pcm16k.Length / 16000.0);
        return r with { Timings = r.Timings with { RecordMs = recordMs, VadTailMs = vadTailMs } };
    }

    public ModelInfo DescribeModel(string path) => new(path, 0, "", true, null);
    public void Dispose() { }
}

internal sealed class FakeSession : ILabSession
{
    public string Folder => "fake";
    public string LogPath => "fake.log";
    public List<string> Logs { get; } = new();
    public List<string> SavedWavs { get; } = new();
    public List<(Take Take, TranscribeResult Result, ReferenceSentence? Ref, AccuracyItem? Item)> Results { get; } = new();
    public int Reports;
    public string SaveTakeWav(Take take) { SavedWavs.Add(take.Id); return "fake/" + take.Id + ".wav"; }
    public void RecordResult(Take take, TranscribeResult result, ReferenceSentence? reference, AccuracyItem? accuracy) => Results.Add((take, result, reference, accuracy));
    public void Log(string line) { lock (Logs) Logs.Add(line); }
    public IReadOnlyList<string> WriteReport(AccuracySummary? accuracy, IReadOnlyList<CompareTable> compares, IReadOnlyList<StreamingSummary> streaming) { Reports++; return Array.Empty<string>(); }
}

internal sealed class FakeLabAudio : ILabAudio
{
    public event Action<SignalStatus>? Level;
    public event Action<EndpointEvent>? Endpoint;
    public event Action<Take>? TakeCompleted;
    public event Action<string>? Fault;
    public bool IsMonitoring { get; set; }
    public bool IsRecording { get; private set; }
    public LabDevice? Device { get; private set; }
    public LabAudioStart NextStart { get; set; } = new(true, LabAudioFailure.None, "Recording (fake).", new LabDevice(0, "Microphone (Test)", 1, DeviceKind.Physical, null, null));
    public Take? NextTake { get; set; }
    public int StartCalls, CancelCalls;
    public Action? OnStart { get; set; }
    public short[] Snapshot { get; set; } = Array.Empty<short>();
    public IReadOnlyList<LabDevice> ListDevices() => Array.Empty<LabDevice>();
    public LabAudioStart OpenMonitor(int deviceIndex) => NextStart;
    public void CloseMonitor() { }
    public Task<RoomCheckResult> RoomCheckAsync(TimeSpan duration, CancellationToken ct) => Task.FromResult(RoomCheck.Analyze(Pcm.Noise(1500, 20)));
    public LabAudioStart StartTake(int deviceIndex, RecorderOptions options)
    {
        StartCalls++;
        if (NextStart.Started) { IsRecording = true; Device = NextStart.Device; OnStart?.Invoke(); }
        return NextStart;
    }
    public Take? StopTake(StopReason reason = StopReason.User)
    {
        if (!IsRecording) return null;
        IsRecording = false;
        var t = NextTake ?? MakeTake(Pcm.Cat(Pcm.Silence(200), Pcm.Tone(800), Pcm.Silence(700)), reason);
        TakeCompleted?.Invoke(t);
        return t;
    }
    public void CancelTake() { CancelCalls++; IsRecording = false; }
    public short[] SnapshotTake() => Snapshot;
    public void RaiseFault(string m) => Fault?.Invoke(m);
    /// <summary>The audio finished a take by itself (auto-stop).</summary>
    public void CompleteByItself(Take t) { IsRecording = false; TakeCompleted?.Invoke(t); }
    public void Dispose() { }

    public static Take MakeTake(short[] pcm, StopReason reason = StopReason.User, bool silenceOnly = false, bool clipped = false)
        => new("take-001", new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero), pcm, reason, "Microphone (Test)", pcm.Length / 16.0, silenceOnly ? 0 : 700,
            silenceOnly ? null : pcm.Length / 16.0 - 700, clipped, silenceOnly, null);
}

internal sealed class TempDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "miclab-core-" + Guid.NewGuid().ToString("N")[..8]);
    public TempDir() => Directory.CreateDirectory(Path);
    public string File(string name) => System.IO.Path.Combine(Path, name);
    public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
}
