using System.Diagnostics;
using System.Windows.Threading;
using VAANI.MicLab.Content;
using VAANI.MicLab.Core;
using Microsoft.Win32;

namespace VAANI.MicLab.Ui;

/// <summary>Real wiring: the only place the UI meets ML-a's concrete classes. Everything below it binds to the contract interfaces.</summary>
public static class Composition
{
    public static MainViewModel CreateViewModel(Dispatcher dispatcher)
    {
        var session = new SessionStore().CreateSession(DateTimeOffset.Now);
        var audio = new LabAudio();
        var transcriber = new WhisperLabTranscriber();
        var controller = new LabController(audio, transcriber, session);
        var services = new LabServices(controller, audio, transcriber, new ModelCatalog(), ReferenceSet.Load(), new WindowsSyntheticSpeech(), session,
            new CompareAdapter(transcriber), AccuracyScorer.Score, items => AccuracyScorer.Summarize(items))
        {
            Diagnostics = (model, threads) =>
            {
                var d = DiagnosticsInfo.Collect(model, threads);
                return new DiagnosticsSnapshot(d.CpuName, d.LogicalCores, d.ThreadsUsed, d.ModelPath, d.ModelSizeBytes, d.ModelSha256Prefix,
                    d.WhisperRuntimeFound ? d.WhisperDllPath : "NOT FOUND: " + d.WhisperDllDetail, controller.Errors.Recent);
            },
            BrowseModel = BrowseForModel,
            OpenFolder = folder => Process.Start(new ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true }),
            Post = a => dispatcher.BeginInvoke(a),
        };
        return new MainViewModel(services);
    }

    private static string? BrowseForModel()
    {
        var dlg = new OpenFileDialog { Title = "Choose a Whisper ggml model", Filter = "ggml models (ggml-*.bin)|ggml-*.bin|All files|*.*", CheckFileExists = true };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private sealed class CompareAdapter : ICompareRunner
    {
        private readonly CompareEngine _engine;
        public CompareAdapter(ILabTranscriber t) => _engine = new CompareEngine(t);
        public IReadOnlyList<TranscribeSettings> Grid(TranscribeSettings baseline, IEnumerable<int>? threads, IEnumerable<string>? models, IEnumerable<LabLanguage>? languages)
            => CompareEngine.Grid(baseline, threads, models, languages);
        public Task<CompareTable> RunAsync(Take take, IReadOnlyList<TranscribeSettings> variants, ReferenceSentence? reference, IProgress<CompareRow>? progress, CancellationToken ct)
            => _engine.RunAsync(take, variants, reference, progress, ct);
    }
}
