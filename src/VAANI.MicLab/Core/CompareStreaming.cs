// A/B compare (one take through several settings) and the streaming experiment (periodic partials while recording). Everything is measured, nothing modelled.
namespace VAANI.MicLab.Core;

public sealed class CompareEngine
{
    private readonly ILabTranscriber _t;
    public CompareEngine(ILabTranscriber t) => _t = t ?? throw new ArgumentNullException(nameof(t));

    /// <summary>Runs the variants one after the other (one model in memory at a time). With a reference, every successful row carries WER / CER. A cancelled run returns the rows finished so far.</summary>
    public async Task<CompareTable> RunAsync(Take take, IReadOnlyList<TranscribeSettings> variants, ReferenceSentence? reference, IProgress<CompareRow>? progress, CancellationToken ct)
    {
        var rows = new List<CompareRow>();
        foreach (var v in variants)
        {
            if (ct.IsCancellationRequested) break;
            var res = await _t.TranscribeAsync(take.Pcm16k, v, ct, take.RecordMs, take.VadTailMs).ConfigureAwait(false);
            EditResult? wer = null, cer = null;
            if (reference is not null && res.Ok)
            {
                var item = AccuracyScorer.Score(reference, res.Text, take.Id, false, res);
                wer = item.Wer; cer = item.Cer;
            }
            var row = new CompareRow(v, res, wer, cer);
            rows.Add(row);
            progress?.Report(row);
            if (res.Cancelled) break;
        }
        return new CompareTable(take.Id, rows);
    }

    /// <summary>Cross product of the given thread counts, models and languages (null or empty = keep the baseline's value). Order: model, language, threads.</summary>
    public static IReadOnlyList<TranscribeSettings> Grid(TranscribeSettings baseline, IEnumerable<int>? threads, IEnumerable<string>? models, IEnumerable<LabLanguage>? languages)
    {
        var ts = (threads?.Distinct().ToList() is { Count: > 0 } t) ? t : new List<int> { baseline.Threads };
        var ms = (models?.Distinct(StringComparer.OrdinalIgnoreCase).ToList() is { Count: > 0 } m) ? m : new List<string> { baseline.ModelPath };
        var ls = (languages?.Distinct().ToList() is { Count: > 0 } l) ? l : new List<LabLanguage> { baseline.Language };
        var list = new List<TranscribeSettings>();
        foreach (var model in ms)
            foreach (var lang in ls)
                foreach (var th in ts)
                    list.Add(baseline with { ModelPath = model, Language = lang, Threads = Math.Clamp(th, TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads) });
        return list.Distinct().ToList();
    }
}

/// <summary>
/// Streaming experiment: while a take records, every <c>intervalMs</c> the audio so far is transcribed again (one partial at a time; a tick is skipped while
/// the previous partial still runs). It exists to MEASURE whether partials would shorten the wait after the user stops. FinishAsync compares:
/// FinalLatencyMs = what the full transcription at the end cost (load + transcribe, from the stop of the take);
/// StreamingFinalLatencyMs = the wait after the stop if the last partial already covered all speech (the partial text is reused: how long after the stop it
/// became ready, 0 when it was ready earlier), else the same as FinalLatencyMs. Partial text can differ from the final text (it saw slightly less audio).
/// </summary>
public sealed class StreamingExperiment : IDisposable
{
    private readonly ILabTranscriber _t;
    private readonly Func<short[]> _snapshot;
    private readonly TranscribeSettings _settings;
    private readonly int _intervalMs;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<(PartialResult P, DateTimeOffset DoneAt)> _done = new();
    private readonly CancellationTokenSource _cts = new();
    private ITimer? _timer;
    private Task? _inFlight;
    private int _busy;
    private int _seq;
    private int _failed;
    private string? _lastFailure;
    private bool _stopped;

    public event Action<PartialResult>? Partial;

    /// <summary>True while a partial transcription is running.</summary>
    public bool IsBusy => Volatile.Read(ref _busy) == 1;

    public StreamingExperiment(ILabTranscriber t, Func<short[]> snapshot, TranscribeSettings s, int intervalMs = 2000, TimeProvider? time = null)
    {
        _t = t ?? throw new ArgumentNullException(nameof(t));
        _snapshot = snapshot ?? throw new ArgumentNullException(nameof(snapshot));
        _settings = s ?? throw new ArgumentNullException(nameof(s));
        _intervalMs = Math.Max(100, intervalMs);
        _time = time ?? TimeProvider.System;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_timer is not null || _stopped) return;
            _timer = _time.CreateTimer(_ => Tick(), null, TimeSpan.FromMilliseconds(_intervalMs), TimeSpan.FromMilliseconds(_intervalMs));
        }
    }

    /// <summary>Runs one tick now (what the timer does); public so tests and the UI can drive it. Returns false when skipped (busy, stopped, or too little audio).</summary>
    public bool Tick()
    {
        if (_stopped) return false;
        if (Interlocked.CompareExchange(ref _busy, 1, 0) != 0) return false; // one partial at a time
        short[] pcm;
        try { pcm = _snapshot(); } catch (Exception) { Interlocked.Exchange(ref _busy, 0); return false; }
        if (pcm.Length < Take.SampleRate / 2) { Interlocked.Exchange(ref _busy, 0); return false; }
        var started = _time.GetTimestamp();
        var seq = Interlocked.Increment(ref _seq);
        _inFlight = Task.Run(async () =>
        {
            try
            {
                var res = await _t.TranscribeAsync(pcm, _settings, _cts.Token).ConfigureAwait(false);
                var latency = _time.GetElapsedTime(started).TotalMilliseconds;
                if (res.Ok && !string.IsNullOrWhiteSpace(res.Text))
                {
                    var p = new PartialResult(seq, res.Text, pcm.Length / (double)Take.SampleRate, latency);
                    lock (_gate) _done.Add((p, _time.GetUtcNow()));
                    try { Partial?.Invoke(p); } catch (Exception) { /* a subscriber never breaks the experiment */ }
                }
                else if (!res.Cancelled) { lock (_gate) { _failed++; _lastFailure = res.Error; } }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { lock (_gate) { _failed++; _lastFailure = ex.Message; } }
            finally { Interlocked.Exchange(ref _busy, 0); }
        });
        return true;
    }

    /// <summary>Stops the timer and cancels a partial still running (call before the final transcription starts so it is not blocked).</summary>
    public async Task StopAsync()
    {
        ITimer? t;
        Task? f;
        lock (_gate) { _stopped = true; t = _timer; _timer = null; f = _inFlight; }
        t?.Dispose();
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
        if (f is not null) { try { await f.ConfigureAwait(false); } catch (Exception) { } }
    }

    public async Task<StreamingSummary> FinishAsync(Take take, TranscribeResult finalResult)
    {
        await StopAsync().ConfigureAwait(false);
        List<(PartialResult P, DateTimeOffset DoneAt)> done;
        int failed; string? lastFailure;
        lock (_gate) { done = _done.ToList(); failed = _failed; lastFailure = _lastFailure; }
        var finalMs = finalResult.Timings.ModelLoadMs + finalResult.Timings.TranscribeMs;
        var mean = done.Count == 0 ? 0 : done.Average(d => d.P.LatencyMs);
        var needMs = take.SpeechEndOffsetMs ?? take.AudioSeconds * 1000.0;
        var stopAt = take.StartedAt.AddMilliseconds(take.RecordMs);
        string note;
        double streamingMs = finalMs;
        var last = done.Count == 0 ? default : done[^1];
        if (done.Count == 0)
            note = failed > 0 ? $"No partial succeeded ({failed} failed: {lastFailure}); the full transcription at the end was used." : "No partial finished before the take ended (too short or the engine was slower than the interval); the full transcription at the end was used.";
        else if (last.P.AudioSeconds * 1000.0 + 1 >= needMs && finalResult.Ok)
        {
            streamingMs = Math.Max(0, (last.DoneAt - stopAt).TotalMilliseconds);
            note = $"The last partial (#{last.P.Sequence}, {last.P.AudioSeconds:F2} s of audio) already covered all speech and is reused; its text may differ slightly from the final text.";
        }
        else
            note = $"The last partial covered {last.P.AudioSeconds:F2} s but speech ran to {needMs / 1000.0:F2} s; the full transcription at the end was used.";
        var saved = Math.Max(0, finalMs - streamingMs);
        return new StreamingSummary(done.Count, mean, finalMs, streamingMs, saved, note);
    }

    public void Dispose()
    {
        lock (_gate) { _stopped = true; _timer?.Dispose(); _timer = null; }
        try { _cts.Cancel(); } catch (ObjectDisposedException) { }
    }
}
