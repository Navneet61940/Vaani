using VAANI.MicLab.Core;

namespace VAANI.MicLab.Ui;

/// <summary>Plain-text diagnostics (built from ML-a's DiagnosticsInfo in <see cref="Composition"/>, or by a fake in tests).</summary>
public sealed record DiagnosticsSnapshot(string Cpu, int LogicalCores, int ThreadsUsed, string ModelPath, long ModelSizeBytes, string ModelShaPrefix,
    string WhisperDllPath, IReadOnlyList<string> RecentErrors);

/// <summary>Runs one take through several settings variants (CompareEngine in production).</summary>
public interface ICompareRunner
{
    IReadOnlyList<TranscribeSettings> Grid(TranscribeSettings baseline, IEnumerable<int>? threads, IEnumerable<string>? models, IEnumerable<LabLanguage>? languages);
    Task<CompareTable> RunAsync(Take take, IReadOnlyList<TranscribeSettings> variants, ReferenceSentence? reference, IProgress<CompareRow>? progress, CancellationToken ct);
}

/// <summary>Everything the main view model needs, injected (fakes in tests). Null on the SAMPLE selftest path: no engine exists there.</summary>
public sealed record LabServices(
    ILabController Controller, ILabAudio Audio, ILabTranscriber Transcriber, IModelCatalog Models, IReferenceSet References,
    ISyntheticSpeech Synthetic, ILabSession? Session, ICompareRunner Compare,
    Func<ReferenceSentence, string, string?, bool, TranscribeResult?, AccuracyItem> Score,
    Func<IEnumerable<AccuracyItem>, AccuracySummary> Summarize)
{
    /// <summary>Diagnostics source (model + threads in, snapshot out). Null = diagnostics tab shows "not available".</summary>
    public Func<ModelInfo?, int, DiagnosticsSnapshot>? Diagnostics { get; init; }
    /// <summary>Open-file dialog for a ggml model (null result = cancelled).</summary>
    public Func<string?>? BrowseModel { get; init; }
    /// <summary>Opens a folder in Explorer.</summary>
    public Action<string>? OpenFolder { get; init; }
    /// <summary>Marshals a call onto the UI thread. Default = run inline (tests); the app passes Dispatcher.BeginInvoke.</summary>
    public Action<Action>? Post { get; init; }
}
