#pragma warning disable CS0067 // events of the fakes that a given test never raises
using VAANI.MicLab.Core;

namespace VAANI.Tests.MicLab.Lab;

/// <summary>Scripted microphone: StartTake answers with <see cref="StartResult"/>, StopTake raises TakeCompleted with <see cref="NextTake"/>.</summary>
internal sealed class FakeLabAudio : ILabAudio
{
    public LabAudioStart StartResult { get; set; } = new(true, LabAudioFailure.None, "fake mic", null);
    public Take NextTake { get; set; } = LabTestData.SpeechTake();
    public int StartCalls, CancelCalls, StopCalls;

    public event Action<SignalStatus>? Level;
    public event Action<EndpointEvent>? Endpoint;
    public event Action<Take>? TakeCompleted;
    public event Action<string>? Fault;

    public bool IsMonitoring => false;
    public bool IsRecording { get; private set; }
    public LabDevice? Device => null;
    public IReadOnlyList<LabDevice> ListDevices() => Array.Empty<LabDevice>();
    public LabAudioStart OpenMonitor(int deviceIndex) => StartResult;
    public void CloseMonitor() { }
    public Task<RoomCheckResult> RoomCheckAsync(TimeSpan duration, CancellationToken ct) => throw new NotSupportedException();

    public LabAudioStart StartTake(int deviceIndex, RecorderOptions options)
    {
        StartCalls++;
        IsRecording = StartResult.Started;
        return StartResult;
    }

    public Take? StopTake(StopReason reason = StopReason.User)
    {
        StopCalls++;
        if (!IsRecording) return null;
        IsRecording = false;
        var t = NextTake with { StopReason = reason };
        TakeCompleted?.Invoke(t);
        return t;
    }

    /// <summary>The recorder ended the take itself (auto-stop on silence, maximum length).</summary>
    public void AutoComplete(StopReason reason)
    {
        IsRecording = false;
        TakeCompleted?.Invoke(NextTake with { StopReason = reason });
    }

    public void RaiseFault(string message) => Fault?.Invoke(message);
    public void CancelTake() { CancelCalls++; IsRecording = false; }
    public short[] SnapshotTake() => Array.Empty<short>();
    public void Dispose() { }
}

/// <summary>Scripted transcriber. Reply = text to return; Block = wait until cancelled (the cancel tests).</summary>
internal sealed class FakeLabTranscriber : ILabTranscriber
{
    public string Reply { get; set; } = "hello world";
    public bool Block { get; set; }
    public bool ThrowCancelledException { get; set; }
    public Exception? Throw { get; set; }
    public string? FailWith { get; set; }
    public int Calls;
    public TranscribeSettings? LastSettings;
    public readonly TaskCompletionSource Started = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<TranscribeResult> TranscribeAsync(short[] pcm16k, TranscribeSettings settings, CancellationToken ct, double recordMs = 0, double vadTailMs = 0)
    {
        Interlocked.Increment(ref Calls);
        LastSettings = settings;
        Started.TrySetResult();
        var timings = new StageTimings(recordMs, vadTailMs, 0, 10);
        double secs = pcm16k.Length / 16000.0;
        if (Throw is not null) throw Throw;
        if (Block)
        {
            try { await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                if (ThrowCancelledException) throw;
                return new TranscribeResult(false, "", null, 0, secs, timings, 0, "fake", "cancelled", settings, true);
            }
        }
        if (FailWith is not null) return new TranscribeResult(false, "", null, 0, secs, timings, 0, "fake", FailWith, settings);
        return new TranscribeResult(true, Reply, "en", 0.9, secs, timings, 0.1, "fake", null, settings);
    }

    public ModelInfo DescribeModel(string path) => new(path, 1, "abc", true, null);
    public void Dispose() { }
}

/// <summary>In-memory session: records what the controller did.</summary>
internal sealed class FakeLabSession : ILabSession
{
    public string Folder => "fake-session";
    public string LogPath => "fake-session\\miclab.log";
    public List<string> Lines { get; } = new();
    public List<string> SavedWavs { get; } = new();
    public List<(string takeId, AccuracyItem? acc)> Results { get; } = new();
    public string SaveTakeWav(Take take) { SavedWavs.Add(take.Id); return "fake\\" + take.Id + ".wav"; }
    public void RecordResult(Take take, TranscribeResult result, ReferenceSentence? reference, AccuracyItem? accuracy) => Results.Add((take.Id, accuracy));
    public void Log(string line) { lock (Lines) Lines.Add(line); }
    public IReadOnlyList<string> WriteReport(AccuracySummary? accuracy, IReadOnlyList<CompareTable> compares, IReadOnlyList<StreamingSummary> streaming) => Array.Empty<string>();
}

internal static class LabTestData
{
    private static int _n;

    /// <summary>A take of <paramref name="seconds"/> of a quiet sine (speech stand-in; the fakes never look at the samples).</summary>
    public static Take SpeechTake(double seconds = 2.0, bool clipped = false, bool silenceOnly = false, StopReason reason = StopReason.User)
    {
        var pcm = new short[(int)(seconds * Take.SampleRate)];
        if (!silenceOnly) for (int i = 0; i < pcm.Length; i++) pcm[i] = (short)(3000 * Math.Sin(2 * Math.PI * 200 * i / Take.SampleRate));
        if (clipped && pcm.Length > 10) pcm[5] = short.MaxValue;
        return new Take("take-" + Interlocked.Increment(ref _n), DateTimeOffset.Now, pcm, reason, "fake mic", seconds * 1000, 700,
            silenceOnly ? null : seconds * 1000 - 700, clipped, silenceOnly, null);
    }

    public static TranscribeSettings Settings(string model = "fake-model.bin", LabLanguage lang = LabLanguage.English) => new(model, lang, 4);

    public static async Task<bool> WaitUntil(Func<bool> cond, int timeoutMs = 5000)
    {
        var until = Environment.TickCount64 + timeoutMs;
        while (Environment.TickCount64 < until) { if (cond()) return true; await Task.Delay(10); }
        return cond();
    }

    public static async Task<bool> WaitFor(ILabController c, LabState s, int timeoutMs = 5000) => await WaitUntil(() => c.State == s, timeoutMs);
}
