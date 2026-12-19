// Whisper side of the lab: the model catalog, the Hinglish prompt, and the timed wrapper around the app's real WhisperNetTranscriber.
using System.Security.Cryptography;
using VAANI.Native.Stt;

namespace VAANI.MicLab.Core;

public static class HinglishPrompt
{
    /// <summary>Roman Hinglish sample sentence used as Whisper's initial prompt: it biases the decoder to Roman script for Hindi speech (best effort, not a guarantee).</summary>
    public const string Default = "Haan, main Vaani hoon. Kal subah 9 baje reminder laga do, aur file kholo.";
}

public sealed class ModelCatalog : IModelCatalog
{
    public const string ModelsFolder = @"%LOCALAPPDATA%\Vaani\models\whisper-ggml";
    private readonly List<string> _folders;
    private readonly List<string> _browsed = new();

    /// <summary>WhisperNetTranscriber.StandardModelDir and the Vaani models folder.</summary>
    public static IReadOnlyList<string> DefaultFolders => new[] { WhisperNetTranscriber.StandardModelDir, ModelsFolder };

    public ModelCatalog() : this(DefaultFolders) { }
    public ModelCatalog(IEnumerable<string> folders)
        => _folders = (folders ?? throw new ArgumentNullException(nameof(folders))).Where(f => !string.IsNullOrWhiteSpace(f)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    public IReadOnlyList<string> Folders => _folders;

    /// <summary>Adds a model file picked with a file dialog (shown by <see cref="FindModels"/> while it exists).</summary>
    public void AddBrowsed(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        lock (_browsed) { if (!_browsed.Contains(path, StringComparer.OrdinalIgnoreCase)) _browsed.Add(path); }
    }

    /// <summary>Every ggml-*.bin in the folders (missing or unreadable folders are skipped) plus browsed files that still exist; sorted by file name.</summary>
    public IReadOnlyList<string> FindModels()
    {
        var found = new List<string>();
        foreach (var f in _folders)
        {
            try { if (Directory.Exists(f)) found.AddRange(Directory.EnumerateFiles(f, "ggml-*.bin")); }
            catch (Exception) { /* an unreadable folder contributes nothing */ }
        }
        lock (_browsed) found.AddRange(_browsed.Where(File.Exists));
        return found.Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToList();
    }
}

/// <summary>
/// ILabTranscriber over the real WhisperNetTranscriber (one loaded model at a time; calls are serialised). Hinglish = Whisper language "hi" + the Roman
/// <see cref="HinglishPrompt.Default"/> unless the settings carry their own prompt. ModelLoadMs comes from the transcriber (0 on a cache hit);
/// TranscribeMs = wall time of the call minus the load; RealtimeFactor = TranscribeMs / audio ms.
/// </summary>
public sealed class WhisperLabTranscriber : ILabTranscriber
{
    private readonly Func<string, WhisperNetTranscriber> _factory;
    private readonly SemaphoreSlim _one = new(1, 1);
    private WhisperNetTranscriber? _current;
    private string? _currentPath;
    private bool _disposed;

    public WhisperLabTranscriber() : this(path => new WhisperNetTranscriber(k => k == WhisperNetTranscriber.SettingModelPath ? path : null)) { }
    public WhisperLabTranscriber(Func<string, WhisperNetTranscriber> factory) => _factory = factory ?? throw new ArgumentNullException(nameof(factory));

    public async Task<TranscribeResult> TranscribeAsync(short[] pcm16k, TranscribeSettings settings, CancellationToken ct, double recordMs = 0, double vadTailMs = 0)
    {
        var audioSec = (pcm16k?.Length ?? 0) / 16000.0;
        StageTimings T(double load, double tr) => new(recordMs, vadTailMs, load, tr);
        TranscribeResult Fail(string error, string engine = "whisper.net", bool cancelled = false, double load = 0, double tr = 0)
            => new(false, "", null, 0, audioSec, T(load, tr), 0, engine, error, settings, cancelled);

        if (_disposed) return Fail("the transcriber was disposed");
        if (string.IsNullOrWhiteSpace(settings.ModelPath)) return Fail("no model chosen: pick a Whisper ggml model first");
        try { await _one.WaitAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) { return Fail("cancelled", cancelled: true); }
        try
        {
            if (ct.IsCancellationRequested) return Fail("cancelled", cancelled: true);
            WhisperNetTranscriber t;
            lock (_one) // cheap guard for the cache fields (the semaphore already serialises calls)
            {
                if (_current is null || !string.Equals(_currentPath, settings.ModelPath, StringComparison.OrdinalIgnoreCase))
                {
                    _current?.Dispose();
                    _current = _factory(settings.ModelPath); _currentPath = settings.ModelPath;
                }
                t = _current;
            }
            t.Threads = Math.Clamp(settings.Threads, TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads);
            var probe = t.Probe();
            if (probe.Kind != SttProbeKind.Installed) return Fail(probe.Reason ?? $"the speech model is not usable ({probe.Kind})");

            var samples = new float[pcm16k!.Length];
            for (int i = 0; i < samples.Length; i++) samples[i] = pcm16k[i] / 32768f;
            var tag = LanguageTag(settings.Language);
            var options = BuildOptions(settings);

            var sw = System.Diagnostics.Stopwatch.StartNew();
            VAANI.App.Interact.VoiceTranscription v;
            try { v = await t.TranscribeSamplesAsync(samples, tag, options, ct).ConfigureAwait(false); }
            catch (OperationCanceledException) { return Fail("cancelled", cancelled: true, load: t.LastModelLoadMs, tr: Math.Max(0, sw.Elapsed.TotalMilliseconds - t.LastModelLoadMs)); }
            sw.Stop();
            var load = t.LastModelLoadMs;
            var trMs = Math.Max(0, sw.Elapsed.TotalMilliseconds - load);
            var rtf = audioSec > 0 ? trMs / (audioSec * 1000.0) : 0;
            var engine = v.Engine + (load > 0 ? "" : ";model-cache-hit");
            return new TranscribeResult(v.Succeeded, v.Transcript ?? "", ParseDetected(v.Engine), v.Confidence, audioSec, T(load, trMs), rtf, engine, v.Error, settings);
        }
        finally { _one.Release(); }
    }

    /// <summary>The tag WhisperNetTranscriber understands: hi / en / hinglish (decoded as hi). Mic Lab's own "Auto" choice is a LAB EXPERIMENT and
    /// sends the explicit <see cref="WhisperNetTranscriber.LabAutoDetectTag"/> (Vaani's runtime has no auto: a plain "auto" tag decodes as Hinglish there).</summary>
    public static string LanguageTag(LabLanguage l) => l switch { LabLanguage.Hindi => "hi", LabLanguage.English => "en", LabLanguage.Hinglish => "hinglish", _ => WhisperNetTranscriber.LabAutoDetectTag };

    /// <summary>Decode options for the engine: the settings' own prompt wins; Hinglish without one gets <see cref="HinglishPrompt.Default"/>; other languages get no prompt.</summary>
    public static WhisperDecodeOptions BuildOptions(TranscribeSettings s)
    {
        var prompt = !string.IsNullOrWhiteSpace(s.Prompt) ? s.Prompt : s.Language == LabLanguage.Hinglish ? HinglishPrompt.Default : null;
        return new WhisperDecodeOptions(prompt, s.Temperature, s.BeamSize);
    }

    /// <summary>"detected=xx" from the engine label (null when absent).</summary>
    public static string? ParseDetected(string? engine)
    {
        if (string.IsNullOrEmpty(engine)) return null;
        var i = engine.IndexOf("detected=", StringComparison.Ordinal);
        if (i < 0) return null;
        var rest = engine[(i + 9)..];
        var end = rest.IndexOfAny(new[] { ';', ' ', ',' });
        var code = end < 0 ? rest : rest[..end];
        return code.Length == 0 ? null : code;
    }

    public ModelInfo DescribeModel(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return new ModelInfo(path ?? "", 0, "", false, "no model path");
        FileInfo fi;
        try { fi = new FileInfo(path); } catch (Exception e) { return new ModelInfo(path, 0, "", false, $"the model path is not usable: {e.Message}"); }
        if (!fi.Exists) return new ModelInfo(path, 0, "", false, $"the model file '{path}' does not exist");
        string sha;
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1 << 20);
            sha = Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant()[..12];
        }
        catch (Exception e) { return new ModelInfo(path, fi.Length, "", false, $"the model file cannot be read: {e.Message}"); }
        using var probeT = _factory(path);
        var p = probeT.Probe();
        return p.Kind == SttProbeKind.Installed
            ? new ModelInfo(path, fi.Length, sha, true, null)
            : new ModelInfo(path, fi.Length, sha, false, p.Reason ?? p.Kind.ToString());
    }

    public void Dispose()
    {
        _disposed = true;
        lock (_one) { _current?.Dispose(); _current = null; _currentPath = null; }
    }
}
