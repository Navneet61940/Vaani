// Session folder: takes\<id>.wav (16 kHz mono PCM16), results.csv, results.json, summary.md, miclab.log. The report writer is pure (strings in, strings out).
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VAANI.MicLab.Core;

/// <summary>One recorded take with its transcription and (when a reference was chosen) its score. This is the row of results.csv / results.json.</summary>
public sealed record SessionRow(
    string TakeId, DateTimeOffset StartedAt, string Device, StopReason StopReason, double RecordMs, double VadTailMs, double? SpeechEndOffsetMs,
    bool Clipped, bool SilenceOnly, string? WavFile, TranscribeResult Result,
    string? ReferenceId, LabLanguage? ReferenceLanguage, string? ReferenceText, string? NormalizedReference, string? NormalizedHypothesis,
    EditResult? Wer, EditResult? Cer, bool Synthetic, string? Comparison);

/// <summary>Everything results.json holds (and <see cref="SessionStore.Load"/> returns).</summary>
public sealed record SessionData(
    string Folder, DateTimeOffset StartedAt, IReadOnlyList<SessionRow> Rows,
    IReadOnlyList<LanguageAverage> PerLanguage, double? OverallWer, double? OverallCer,
    IReadOnlyList<CompareTable> Compares, IReadOnlyList<StreamingSummary> Streaming);

public sealed class SessionStore
{
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Documents", "VaaniMicLab", "sessions");
    private readonly string _root;

    public SessionStore(string? root = null) => _root = string.IsNullOrWhiteSpace(root) ? DefaultRoot : root;
    public string Root => _root;

    public ILabSession CreateSession(DateTimeOffset now)
    {
        var name = now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var folder = Path.Combine(_root, name);
        for (int n = 2; Directory.Exists(folder); n++) folder = Path.Combine(_root, $"{name}-{n}");
        return new LabSession(folder, now);
    }

    /// <summary>Reads results.json of a session folder. Throws FileNotFoundException (no results.json) or InvalidDataException (not readable) with the reason.</summary>
    public static SessionData Load(string folder)
    {
        var path = Path.Combine(folder, "results.json");
        if (!File.Exists(path)) throw new FileNotFoundException($"no results.json in session folder '{folder}'", path);
        try
        {
            return JsonSerializer.Deserialize<SessionData>(File.ReadAllText(path, Encoding.UTF8), ReportWriter.JsonOptions)
                   ?? throw new InvalidDataException($"results.json in '{folder}' is empty");
        }
        catch (JsonException e) { throw new InvalidDataException($"results.json in '{folder}' is not readable: {e.Message}", e); }
    }
}

public sealed class LabSession : ILabSession
{
    private readonly object _gate = new();
    private readonly List<SessionRow> _rows = new();
    private readonly Dictionary<string, string> _wav = new();
    private readonly DateTimeOffset _started;
    private AccuracySummary? _lastAccuracy;

    public LabSession(string folder, DateTimeOffset started)
    {
        Folder = folder; _started = started;
        Directory.CreateDirectory(Path.Combine(folder, "takes"));
        LogPath = Path.Combine(folder, "miclab.log");
        Log($"session started {started:O}");
    }

    public string Folder { get; }
    public string LogPath { get; }
    /// <summary>Set when a log line could not be written (disk full, folder gone): the log is the one place that cannot report its own failure.</summary>
    public string? LastLogError { get; private set; }

    public string SaveTakeWav(Take take)
    {
        var rel = Path.Combine("takes", take.Id + ".wav");
        var path = Path.Combine(Folder, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, EncodeWav(take.Pcm16k));
        lock (_gate) _wav[take.Id] = rel.Replace('\\', '/');
        return path;
    }

    /// <summary>Exact 16 kHz mono PCM16 WAV (44-byte header + the samples as they are).</summary>
    public static byte[] EncodeWav(short[] pcm)
    {
        var data = pcm.Length * 2;
        using var ms = new MemoryStream(44 + data);
        using var w = new BinaryWriter(ms);
        w.Write("RIFF"u8.ToArray()); w.Write(36 + data); w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray()); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write(Take.SampleRate); w.Write(Take.SampleRate * 2); w.Write((short)2); w.Write((short)16);
        w.Write("data"u8.ToArray()); w.Write(data);
        foreach (var s in pcm) w.Write(s);
        w.Flush();
        return ms.ToArray();
    }

    public void RecordResult(Take take, TranscribeResult result, ReferenceSentence? reference, AccuracyItem? accuracy)
    {
        SessionRow row;
        lock (_gate)
        {
            _wav.TryGetValue(take.Id, out var wav);
            row = new SessionRow(take.Id, take.StartedAt, take.DeviceName, take.StopReason, take.RecordMs, take.VadTailMs, take.SpeechEndOffsetMs,
                take.Clipped, take.SilenceOnly, wav, result, reference?.Id, reference?.Language, reference?.Text,
                accuracy?.NormalizedReference, accuracy?.NormalizedHypothesis, accuracy?.Wer, accuracy?.Cer, accuracy?.Synthetic ?? false, accuracy?.Comparison);
            _rows.Add(row);
        }
        Log($"result {take.Id}: ok={result.Ok} cancelled={result.Cancelled} lang={result.Settings.Language} model={Path.GetFileName(result.Settings.ModelPath)} " +
            $"transcribe={result.Timings.TranscribeMs:F0}ms text=\"{result.Text}\"" + (result.Error is null ? "" : $" error=\"{result.Error}\""));
        // keep the files current so a crash loses nothing
        try
        {
            File.WriteAllText(Path.Combine(Folder, "results.csv"), ReportWriter.Csv(Rows()), new UTF8Encoding(true));
            File.WriteAllText(Path.Combine(Folder, "results.json"), ReportWriter.Json(Build(_lastAccuracy, Array.Empty<CompareTable>(), Array.Empty<StreamingSummary>())), new UTF8Encoding(false));
        }
        catch (Exception e) { Log($"could not update results files: {e.Message}"); }
    }

    private IReadOnlyList<SessionRow> Rows() { lock (_gate) return _rows.ToList(); }

    private SessionData Build(AccuracySummary? acc, IReadOnlyList<CompareTable> compares, IReadOnlyList<StreamingSummary> streaming)
        => new(Folder, _started, Rows(), acc?.PerLanguage ?? Array.Empty<LanguageAverage>(), acc?.OverallWer, acc?.OverallCer, compares, streaming);

    public void Log(string line)
    {
        try
        {
            lock (_gate) File.AppendAllText(LogPath, $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff} {line}{Environment.NewLine}", Encoding.UTF8);
        }
        catch (Exception e) { LastLogError = e.Message; }
    }

    public IReadOnlyList<string> WriteReport(AccuracySummary? accuracy, IReadOnlyList<CompareTable> compares, IReadOnlyList<StreamingSummary> streaming)
    {
        _lastAccuracy = accuracy;
        var data = Build(accuracy, compares ?? Array.Empty<CompareTable>(), streaming ?? Array.Empty<StreamingSummary>());
        Directory.CreateDirectory(Folder);
        var csv = Path.Combine(Folder, "results.csv");
        var json = Path.Combine(Folder, "results.json");
        var md = Path.Combine(Folder, "summary.md");
        File.WriteAllText(csv, ReportWriter.Csv(data.Rows), new UTF8Encoding(true));
        File.WriteAllText(json, ReportWriter.Json(data), new UTF8Encoding(false));
        File.WriteAllText(md, ReportWriter.Markdown(data, accuracy), new UTF8Encoding(false));
        Log($"report written: {data.Rows.Count} takes");
        return new[] { csv, json, md };
    }
}

public static class ReportWriter
{
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping, // keep Devanagari readable
    };

    private static string N(double v) => v.ToString("0.###", CultureInfo.InvariantCulture);
    private static string N(double? v) => v is null ? "" : N(v.Value);

    public static string Json(SessionData d) => JsonSerializer.Serialize(d, JsonOptions);

    private static string Q(string? s)
    {
        s ??= "";
        return s.IndexOfAny(new[] { ',', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    public const string CsvHeader = "take_id,started_at,device,stop_reason,record_ms,vad_tail_ms,model_load_ms,transcribe_ms,after_speech_ms,audio_s,realtime_factor,ok,cancelled," +
        "language_mode,detected_language,threads,model,prompt,temperature,beam,confidence,engine,error,transcript,reference_id,reference_language,reference_text," +
        "wer,cer,wer_sub,wer_del,wer_ins,wer_ref_words,synthetic,comparison,clipped,silence_only,wav";

    public static string Csv(IReadOnlyList<SessionRow> rows)
    {
        var sb = new StringBuilder(CsvHeader).Append("\r\n");
        foreach (var r in rows)
        {
            var x = r.Result; var t = x.Timings; var s = x.Settings;
            var cols = new[]
            {
                r.TakeId, r.StartedAt.ToString("O", CultureInfo.InvariantCulture), r.Device, r.StopReason.ToString(), N(r.RecordMs), N(r.VadTailMs), N(t.ModelLoadMs), N(t.TranscribeMs),
                N(t.AfterSpeechMs), N(x.AudioSeconds), N(x.RealtimeFactor), x.Ok ? "true" : "false", x.Cancelled ? "true" : "false",
                s.Language.ToString(), x.DetectedLanguage ?? "", s.Threads.ToString(CultureInfo.InvariantCulture), s.ModelPath, s.Prompt ?? "", s.Temperature?.ToString(CultureInfo.InvariantCulture) ?? "",
                s.BeamSize?.ToString(CultureInfo.InvariantCulture) ?? "", N(x.Confidence), x.Engine, x.Error ?? "", x.Text, r.ReferenceId ?? "", r.ReferenceLanguage?.ToString() ?? "", r.ReferenceText ?? "",
                N(r.Wer?.Rate), N(r.Cer?.Rate), r.Wer?.Substitutions.ToString(CultureInfo.InvariantCulture) ?? "", r.Wer?.Deletions.ToString(CultureInfo.InvariantCulture) ?? "",
                r.Wer?.Insertions.ToString(CultureInfo.InvariantCulture) ?? "", r.Wer?.RefCount.ToString(CultureInfo.InvariantCulture) ?? "",
                r.Synthetic ? "true" : "false", r.Comparison ?? "", r.Clipped ? "true" : "false", r.SilenceOnly ? "true" : "false", r.WavFile ?? "",
            };
            sb.Append(string.Join(',', cols.Select(Q))).Append("\r\n");
        }
        return sb.ToString();
    }

    private static string Cell(string? s) => (s ?? "").Replace("|", "\\|").Replace("\r", " ").Replace("\n", " ");

    public static string Markdown(SessionData d, AccuracySummary? acc)
    {
        var sb = new StringBuilder();
        sb.AppendLine("# Vaani Mic Lab session").AppendLine();
        sb.AppendLine($"- Started: {d.StartedAt:yyyy-MM-dd HH:mm:ss zzz}");
        sb.AppendLine($"- Folder: `{d.Folder}`");
        sb.AppendLine($"- Takes: {d.Rows.Count}");
        sb.AppendLine().AppendLine("## Settings used");
        if (d.Rows.Count == 0) sb.AppendLine().AppendLine("No takes were recorded.");
        else
        {
            var groups = d.Rows.GroupBy(r => (r.Result.Settings.ModelPath, r.Result.Settings.Language, r.Result.Settings.Threads, r.Result.Settings.Prompt, r.Result.Settings.Temperature, r.Result.Settings.BeamSize));
            sb.AppendLine().AppendLine("| Model | Language | Threads | Prompt | Temperature | Beam | Takes |").AppendLine("|---|---|---|---|---|---|---|");
            foreach (var g in groups)
                sb.AppendLine($"| {Cell(Path.GetFileName(g.Key.ModelPath))} | {g.Key.Language} | {g.Key.Threads} | {Cell(g.Key.Prompt ?? (g.Key.Language == LabLanguage.Hinglish ? "(default Hinglish prompt)" : "-"))} | {(g.Key.Temperature?.ToString(CultureInfo.InvariantCulture) ?? "-")} | {(g.Key.BeamSize?.ToString(CultureInfo.InvariantCulture) ?? "-")} | {g.Count()} |");
            var devices = d.Rows.Select(r => r.Device).Distinct().ToList();
            sb.AppendLine().AppendLine($"Devices: {string.Join("; ", devices)}");
        }

        sb.AppendLine().AppendLine("## Accuracy (per language)").AppendLine();
        if (d.PerLanguage.Count == 0) sb.AppendLine("No scored takes (no reference sentence was chosen).");
        else
        {
            sb.AppendLine("| Language | Scored takes | Mean WER | Mean CER |").AppendLine("|---|---|---|---|");
            foreach (var l in d.PerLanguage) sb.AppendLine($"| {l.Language} | {l.Count} | {l.MeanWer:P1} | {l.MeanCer:P1} |");
            if (d.OverallWer is { } ow && d.OverallCer is { } oc) sb.AppendLine().AppendLine($"Overall (total errors / total reference words or characters): WER {ow:P1}, CER {oc:P1}.");
            sb.AppendLine().AppendLine("Hinglish WER is approximate: both sides are transliterated with a simple table (see docs/MICLAB.md).");
        }

        sb.AppendLine().AppendLine("## Worst sentences").AppendLine();
        var worst = acc?.Worst.Select(i => (i.Reference.Id, i.Reference.Text, i.Hypothesis, i.Wer.Rate, i.Cer.Rate, i.Synthetic)).ToList()
            ?? d.Rows.Where(r => r.Wer is not null).OrderByDescending(r => r.Wer!.Rate).Take(5)
                .Select(r => (r.ReferenceId ?? "", r.ReferenceText ?? "", r.Result.Text, r.Wer!.Rate, r.Cer?.Rate ?? 0, r.Synthetic)).ToList();
        if (worst.Count == 0) sb.AppendLine("None (nothing was scored).");
        else
        {
            sb.AppendLine("| Id | Reference | Heard | WER | CER | Synthetic |").AppendLine("|---|---|---|---|---|---|");
            foreach (var w in worst) sb.AppendLine($"| {Cell(w.Item1)} | {Cell(w.Item2)} | {Cell(w.Item3)} | {w.Item4:P0} | {w.Item5:P0} | {(w.Item6 ? "yes" : "no")} |");
        }

        sb.AppendLine().AppendLine("## Stage timings").AppendLine();
        var ok = d.Rows.Where(r => !r.Result.Cancelled).ToList();
        if (ok.Count == 0) sb.AppendLine("No timings.");
        else
        {
            sb.AppendLine("| Stage | Mean ms | Max ms |").AppendLine("|---|---|---|");
            void Row(string name, Func<SessionRow, double> f) => sb.AppendLine($"| {name} | {ok.Average(f):F0} | {ok.Max(f):F0} |");
            Row("Recording (wall)", r => r.RecordMs);
            Row("VAD tail (silence before auto-stop)", r => r.VadTailMs);
            Row("Model load", r => r.Result.Timings.ModelLoadMs);
            Row("Transcribe", r => r.Result.Timings.TranscribeMs);
            Row("After speech (tail + load + transcribe)", r => r.Result.Timings.AfterSpeechMs);
            sb.AppendLine().AppendLine($"Mean real-time factor (transcribe time / audio time, lower is faster): {ok.Average(r => r.Result.RealtimeFactor):F2}.");
        }

        sb.AppendLine().AppendLine("## Streaming experiment").AppendLine();
        if (d.Streaming.Count == 0) sb.AppendLine("Not used in this session.");
        else
        {
            sb.AppendLine("| Partials | Mean partial ms | Final ms | Streaming final ms | Saved ms | Note |").AppendLine("|---|---|---|---|---|---|");
            foreach (var s in d.Streaming) sb.AppendLine($"| {s.Partials} | {s.MeanPartialLatencyMs:F0} | {s.FinalLatencyMs:F0} | {s.StreamingFinalLatencyMs:F0} | {s.SavedMs:F0} | {Cell(s.Note)} |");
        }

        sb.AppendLine().AppendLine("## A/B comparisons").AppendLine();
        if (d.Compares.Count == 0) sb.AppendLine("None.");
        foreach (var c in d.Compares)
        {
            sb.AppendLine($"### Take {c.TakeId}").AppendLine();
            sb.AppendLine("| Model | Language | Threads | Ok | Transcribe ms | RTF | WER | CER | Text / error |").AppendLine("|---|---|---|---|---|---|---|---|---|");
            foreach (var row in c.Rows)
                sb.AppendLine($"| {Cell(Path.GetFileName(row.Settings.ModelPath))} | {row.Settings.Language} | {row.Settings.Threads} | {(row.Result.Ok ? "yes" : "no")} | {row.Result.Timings.TranscribeMs:F0} | {row.Result.RealtimeFactor:F2} | {(row.Wer is null ? "-" : row.Wer.Rate.ToString("P0"))} | {(row.Cer is null ? "-" : row.Cer.Rate.ToString("P0"))} | {Cell(row.Result.Ok ? row.Result.Text : row.Result.Error)} |");
            sb.AppendLine();
        }
        return sb.ToString();
    }
}
