using VAANI.MicLab.Core;
using VAANI.MicLab.Ui;

namespace VAANI.Tests.MicLab.Ui;

/// <summary>Fakes for the view-model tests (they stand in for the engine so the binding logic can be tested; they never pretend to be a measurement).</summary>
internal sealed class FakeAudio : ILabAudio
{
    public List<LabDevice> Devices { get; } = new();
    public event Action<SignalStatus>? Level;
    public event Action<EndpointEvent>? Endpoint;
    public event Action<Take>? TakeCompleted;
    public event Action<string>? Fault;
    public bool IsMonitoring { get; private set; }
    public bool IsRecording => false;
    public LabDevice? Device { get; private set; }
    public List<int> Opened { get; } = new();
    public LabAudioStart NextOpen { get; set; } = new(true, LabAudioFailure.None, "", null);
    public IReadOnlyList<LabDevice> ListDevices() => Devices;
    public LabAudioStart OpenMonitor(int deviceIndex) { Opened.Add(deviceIndex); IsMonitoring = NextOpen.Started; return NextOpen; }
    public void CloseMonitor() => IsMonitoring = false;
    public Task<RoomCheckResult> RoomCheckAsync(TimeSpan duration, CancellationToken ct)
        => Task.FromResult(new RoomCheckResult(true, -58.5, -40.0, 1.5, "Quiet room.", "कमरा शांत है।", null));
    public LabAudioStart StartTake(int deviceIndex, RecorderOptions options) => new(true, LabAudioFailure.None, "", null);
    public Take? StopTake(StopReason reason = StopReason.User) => null;
    public void CancelTake() { }
    public short[] SnapshotTake() => Array.Empty<short>();
    public void Dispose() { }
    public void RaiseLevel(SignalStatus s) => Level?.Invoke(s);
    public void RaiseFault(string m) => Fault?.Invoke(m);
    public void RaiseEndpoint(EndpointEvent e) => Endpoint?.Invoke(e);
    public void RaiseTake(Take t) => TakeCompleted?.Invoke(t);
}

internal sealed class FakeController : ILabController
{
    public LabState State { get; private set; } = LabState.Idle;
    public string? LastError { get; set; }
    public event Action<LabStateChange>? StateChanged;
    public event Action<TranscribeResult, Take>? ResultReady;
    public event Action<PartialResult>? Partial;
    public TranscribeSettings Settings { get; set; } = new("", LabLanguage.Auto, 4);
    public RecorderOptions Recorder { get; set; } = new();
    public bool StreamingEnabled { get; set; }

    public List<int> Started { get; } = new();
    public int Stops, CancelTranscriptions, ClearErrors;
    public bool StartResult { get; set; } = true;
    public Func<Take, TranscribeSettings, TranscribeResult?>? OnRetranscribe { get; set; }

    public bool StartRecording(int deviceIndex)
    {
        Started.Add(deviceIndex);
        if (!StartResult) return false;
        Move(LabState.Recording);
        return true;
    }
    public event Action<StreamingSummary, Take>? StreamingSummaryReady;
    public StreamingSummary? LastStreamingSummary { get; private set; }
    public List<StreamingSummary> Summaries { get; } = new();
    public IReadOnlyList<StreamingSummary> StreamingSummaries => Summaries;
    public int CancelRecordings;
    public bool CancelRecording() { CancelRecordings++; if (State != LabState.Recording) return false; Move(LabState.Idle); return true; }
    public void RaiseSummary(StreamingSummary s, Take t) { LastStreamingSummary = s; Summaries.Add(s); StreamingSummaryReady?.Invoke(s, t); }
    public bool StopRecording() { Stops++; Move(LabState.Transcribing); return true; }
    public bool CancelTranscription() { CancelTranscriptions++; Move(LabState.Idle); return true; }
    public Task<TranscribeResult?> RetranscribeAsync(Take take, TranscribeSettings settings, CancellationToken ct)
        => Task.FromResult(OnRetranscribe?.Invoke(take, settings));
    public void ClearError() { ClearErrors++; LastError = null; Move(LabState.Idle); }
    public void Dispose() { }

    public void Move(LabState to, string? detail = null)
    {
        var from = State; State = to;
        StateChanged?.Invoke(new LabStateChange(from, to, detail));
    }
    public void RaiseResult(TranscribeResult r, Take t) => ResultReady?.Invoke(r, t);
    public void RaisePartial(PartialResult p) => Partial?.Invoke(p);
}

internal sealed class FakeTranscriber : ILabTranscriber
{
    public Task<TranscribeResult> TranscribeAsync(short[] pcm16k, TranscribeSettings settings, CancellationToken ct, double recordMs = 0, double vadTailMs = 0)
        => throw new NotSupportedException("the view-model goes through the controller");
    public ModelInfo DescribeModel(string path) => new(path, 600_000_000, "abcdef123456", true, null);
    public void Dispose() { }
}

internal sealed class FakeModels : IModelCatalog
{
    public List<string> Found { get; } = new();
    public IReadOnlyList<string> Folders { get; } = new[] { @"C:\fake\models" };
    public IReadOnlyList<string> FindModels() => Found;
}

internal sealed class FakeRefs : IReferenceSet
{
    public IReadOnlyList<ReferenceSentence> All { get; } = new[]
    {
        new ReferenceSentence("hi-001", LabLanguage.Hindi, "नमस्ते कैसे हैं आप", "greeting", false),
        new ReferenceSentence("en-001", LabLanguage.English, "Open the calendar", "command", false),
    };
}

internal sealed class FakeSynth : ISyntheticSpeech
{
    public Task<SyntheticAudio> SynthesizeAsync(string text, LabLanguage language, CancellationToken ct)
        => Task.FromResult(new SyntheticAudio(true, new short[16000], "Fake Voice", null));
}

internal sealed class FakeCompare : ICompareRunner
{
    public IReadOnlyList<TranscribeSettings> Grid(TranscribeSettings baseline, IEnumerable<int>? threads, IEnumerable<string>? models, IEnumerable<LabLanguage>? languages)
        => (threads ?? new[] { baseline.Threads }).Select(t => baseline with { Threads = t }).ToList();
    public Task<CompareTable> RunAsync(Take take, IReadOnlyList<TranscribeSettings> variants, ReferenceSentence? reference, IProgress<CompareRow>? progress, CancellationToken ct)
        => Task.FromResult(new CompareTable(take.Id, Array.Empty<CompareRow>()));
}

internal static class UiTestData
{
    public static readonly LabDevice Mic = new(0, "Microphone (Test)", 1, DeviceKind.Physical, null, null);
    public static readonly LabDevice Rdp = new(1, "Remote Audio", 2, DeviceKind.RdpRemoteAudio, "RDP audio warning", "RDP चेतावनी");
    public const string Model = @"C:\fake\models\ggml-test.bin";

    public static (MainViewModel Vm, FakeController Ctl, FakeAudio Audio) Create(bool withModel = true, bool withDevices = true)
    {
        var audio = new FakeAudio();
        if (withDevices) { audio.Devices.Add(Mic); audio.Devices.Add(Rdp); }
        var ctl = new FakeController();
        var models = new FakeModels();
        if (withModel) models.Found.Add(Model);
        var svc = new LabServices(ctl, audio, new FakeTranscriber(), models, new FakeRefs(), new FakeSynth(), null, new FakeCompare(),
            (r, h, id, syn, res) => throw new NotSupportedException(), _ => throw new NotSupportedException());
        return (new MainViewModel(svc), ctl, audio);
    }

    public static Take MakeTake(string id = "t1") => new(id, DateTimeOffset.Now, new short[16000], StopReason.User, "Microphone (Test)", 1000, 100, 900, false, false, null);

    public static TranscribeResult Ok(string text, TranscribeSettings? s = null) => new(true, text, "hi", 0.9, 1.0, new StageTimings(1000, 100, 0, 500), 0.5, "fake engine", null,
        s ?? new TranscribeSettings(Model, LabLanguage.Hindi, 4));
    public static TranscribeResult Fail(string error) => new(false, "", null, 0, 1.0, new StageTimings(1000, 100, 0, 0), 0, "fake engine", error, new TranscribeSettings(Model, LabLanguage.Hindi, 4));
}
