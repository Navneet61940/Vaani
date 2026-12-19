// The non-WPF state machine of the lab: Idle -> Recording -> Transcribing -> Idle | Error. Illegal commands return false and change nothing.
// A take with no speech never reaches the transcriber ("no speech in the take"). Every failure text is kept verbatim in LastError and the error log.
namespace VAANI.MicLab.Core;

public sealed class LabController : ILabController
{
    public const string NoSpeechError = "no speech in the take";

    private readonly ILabAudio _audio;
    private readonly ILabTranscriber _transcriber;
    private readonly ILabSession? _session;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly List<AccuracyItem> _scored = new();
    private readonly List<StreamingSummary> _streaming = new();
    private readonly List<CompareTable> _compares = new();

    private LabState _state = LabState.Idle;
    private CancellationTokenSource? _cts;
    private StreamingExperiment? _stream;
    private bool _disposed, _starting;
    private Take? _early;
    private Task _pipeline = Task.CompletedTask;

    public LabController(ILabAudio audio, ILabTranscriber transcriber, ILabSession? session, TimeProvider? time = null)
    {
        _audio = audio ?? throw new ArgumentNullException(nameof(audio));
        _transcriber = transcriber ?? throw new ArgumentNullException(nameof(transcriber));
        _session = session;
        _time = time ?? TimeProvider.System;
        Errors = new LabErrorLog(session);
        _audio.TakeCompleted += OnTakeCompleted;
        _audio.Fault += OnFault;
        Settings = new TranscribeSettings("", LabLanguage.Hinglish, Math.Clamp(WhisperDefaultThreads(), TranscribeSettings.MinThreads, TranscribeSettings.MaxThreads));
    }

    private static int WhisperDefaultThreads() => VAANI.Native.Stt.WhisperNetTranscriber.DefaultThreads;

    public LabState State { get { lock (_gate) return _state; } }
    public string? LastError { get; private set; }
    public event Action<LabStateChange>? StateChanged;
    public event Action<TranscribeResult, Take>? ResultReady;
    public event Action<PartialResult>? Partial;

    public TranscribeSettings Settings { get; set; }
    public RecorderOptions Recorder { get; set; } = new();
    public bool StreamingEnabled { get; set; }

    // ---- additive members (not in ILabController)
    /// <summary>All errors of this run, verbatim, newest first; also written to the session log.</summary>
    public LabErrorLog Errors { get; }
    /// <summary>The typed reason of the last failed StartRecording (None when it worked).</summary>
    public LabAudioFailure LastAudioFailure { get; private set; }
    /// <summary>The reference sentence the user is reading now; a finished take is scored against it (null = not scored).</summary>
    public ReferenceSentence? CurrentReference { get; set; }
    /// <summary>True when the audio is synthetic speech (marked in the score and the report).</summary>
    public bool CurrentIsSynthetic { get; set; }
    public IReadOnlyList<AccuracyItem> ScoredItems { get { lock (_gate) return _scored.ToList(); } }
    public IReadOnlyList<StreamingSummary> StreamingSummaries { get { lock (_gate) return _streaming.ToList(); } }
    public StreamingSummary? LastStreamingSummary { get { lock (_gate) return _streaming.Count == 0 ? null : _streaming[^1]; } }
    public event Action<StreamingSummary, Take>? StreamingSummaryReady;
    public event Action<AccuracyItem>? Scored;
    public event Action<StreamingSummary>? StreamingFinished;
    /// <summary>The background work of the last take (transcription + bookkeeping); tests and shutdown await it.</summary>
    public Task PipelineTask => _pipeline;

    public void AddCompare(CompareTable table) { lock (_gate) _compares.Add(table); }

    /// <summary>Writes results.csv / results.json / summary.md into the session folder (null = no session).</summary>
    public IReadOnlyList<string>? WriteReport()
    {
        if (_session is null) return null;
        List<AccuracyItem> sc; List<CompareTable> cmp; List<StreamingSummary> st;
        lock (_gate) { sc = _scored.ToList(); cmp = _compares.ToList(); st = _streaming.ToList(); }
        return _session.WriteReport(sc.Count == 0 ? null : AccuracyScorer.Summarize(sc), cmp, st);
    }

    // ------------------------------------------------------------------ transitions
    private bool Move(LabState to, string? detail, params LabState[] from)
    {
        LabState was;
        lock (_gate)
        {
            if (_disposed || !from.Contains(_state)) return false;
            was = _state; _state = to;
            if (to == LabState.Error) LastError = detail;
            else if (to != LabState.Error && was == LabState.Error) LastError = null;
        }
        if (to == LabState.Error && detail is not null) Errors.Add(detail);
        _session?.Log($"state {was} -> {to}" + (detail is null ? "" : $": {detail}"));
        StateChanged?.Invoke(new LabStateChange(was, to, detail));
        return true;
    }

    // ------------------------------------------------------------------ commands
    public bool StartRecording(int deviceIndex)
    {
        lock (_gate) { if (_disposed || (_state != LabState.Idle && _state != LabState.Error)) return false; }
        if (State == LabState.Error) Move(LabState.Idle, null, LabState.Error);
        var s = Settings;
        if (string.IsNullOrWhiteSpace(s.ModelPath))
            return Fail("no Whisper model is chosen: pick a ggml model in Settings before recording", LabAudioFailure.None);
        lock (_gate) { _starting = true; _early = null; }
        var start = _audio.StartTake(deviceIndex, Recorder);
        if (!start.Started) { lock (_gate) { _starting = false; } return Fail(start.Detail, start.Failure); }
        LastAudioFailure = LabAudioFailure.None;
        if (!Move(LabState.Recording, start.Detail, LabState.Idle)) { lock (_gate) { _starting = false; } _audio.CancelTake(); return false; }
        Take? early;
        lock (_gate) { _starting = false; early = _early; _early = null; }
        if (early is not null) { OnTakeCompleted(early); return true; }
        if (StreamingEnabled)
        {
            var exp = new StreamingExperiment(_transcriber, _audio.SnapshotTake, s, 2000, _time);
            exp.Partial += p => Partial?.Invoke(p);
            lock (_gate) _stream = exp;
            exp.Start();
        }
        return true;

        bool Fail(string detail, LabAudioFailure f)
        {
            LastAudioFailure = f;
            Move(LabState.Error, detail, LabState.Idle);
            return false;
        }
    }

    public bool StopRecording()
    {
        if (State != LabState.Recording) return false;
        return _audio.StopTake(StopReason.User) is not null;
    }

    public bool CancelRecording()
    {
        if (State != LabState.Recording) return false;
        StopStreamQuietly();
        _audio.CancelTake();
        return Move(LabState.Idle, "cancelled", LabState.Recording);
    }

    public bool CancelTranscription()
    {
        CancellationTokenSource? c;
        lock (_gate) { if (_state != LabState.Transcribing) return false; c = _cts; }
        try { c?.Cancel(); } catch (ObjectDisposedException) { return false; }
        return true;
    }

    public void ClearError() => Move(LabState.Idle, null, LabState.Error);

    public async Task<TranscribeResult?> RetranscribeAsync(Take take, TranscribeSettings settings, CancellationToken ct)
    {
        if (!Move(LabState.Transcribing, "retranscribe " + take.Id, LabState.Idle, LabState.Error)) return null;
        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) _cts = cts;
        return await RunTranscription(take, settings, cts, null).ConfigureAwait(false);
    }

    // ------------------------------------------------------------------ audio events
    private void OnTakeCompleted(Take take)
    {
        lock (_gate) { if (_starting && _state == LabState.Idle) { _early = take; return; } }
        if (!Move(LabState.Transcribing, $"take {take.Id} ({take.AudioSeconds:F1} s, {take.StopReason})", LabState.Recording)) return;
        var cts = new CancellationTokenSource();
        lock (_gate) _cts = cts;
        StreamingExperiment? exp;
        lock (_gate) { exp = _stream; _stream = null; }
        _pipeline = Task.Run(() => RunTranscription(take, Settings, cts, exp));
    }

    private void OnFault(string message)
    {
        LastError = message;
        Errors.Add(message);
        // a device fault in Idle/Recording makes the lab show the error; a running transcription is not interrupted (its audio is already complete)
        var st = State;
        if (st == LabState.Recording) { _audio.CancelTake(); StopStreamQuietly(); Move(LabState.Error, message, LabState.Recording); }
        else if (st == LabState.Idle) Move(LabState.Error, message, LabState.Idle);
    }

    private void StopStreamQuietly()
    {
        StreamingExperiment? e;
        lock (_gate) { e = _stream; _stream = null; }
        e?.Dispose();
    }

    // ------------------------------------------------------------------ transcription pipeline (state is Transcribing on entry)
    private async Task<TranscribeResult?> RunTranscription(Take take, TranscribeSettings settings, CancellationTokenSource cts, StreamingExperiment? exp)
    {
        try
        {
            if (exp is not null) await exp.StopAsync().ConfigureAwait(false);
            if (take.StopReason == StopReason.DeviceError)
            {
                Move(LabState.Error, LastError ?? "the audio device stopped delivering audio during the take", LabState.Transcribing);
                return null;
            }
            if (take.SilenceOnly)
            {
                Move(LabState.Error, NoSpeechError, LabState.Transcribing);
                return null;
            }
            if (_session is not null)
            {
                try { _session.SaveTakeWav(take); }
                catch (Exception ex) { Errors.Add(ex, "could not save the take WAV"); }
            }
            TranscribeResult result;
            try { result = await _transcriber.TranscribeAsync(take.Pcm16k, settings, cts.Token, take.RecordMs, take.VadTailMs).ConfigureAwait(false); }
            catch (OperationCanceledException) { result = CancelledResult(take, settings); }
            catch (Exception ex)
            {
                var msg = $"transcription crashed ({ex.GetType().Name}): {ex.Message}";
                Move(LabState.Error, msg, LabState.Transcribing);
                return null;
            }
            if (cts.IsCancellationRequested && !result.Cancelled) result = CancelledResult(take, settings);
            if (result.Cancelled)
            {
                _session?.Log($"transcription of {take.Id} cancelled");
                ResultReady?.Invoke(result, take);
                Move(LabState.Idle, "cancelled", LabState.Transcribing);
                return result;
            }
            AccuracyItem? item = null;
            var reference = CurrentReference;
            if (reference is not null && result.Ok)
            {
                item = AccuracyScorer.Score(reference, result.Text, take.Id, CurrentIsSynthetic, result);
                lock (_gate) _scored.Add(item);
            }
            try { _session?.RecordResult(take, result, reference, item); }
            catch (Exception ex) { Errors.Add(ex, "could not record the result in the session"); }
            if (exp is not null)
            {
                try
                {
                    var sum = await exp.FinishAsync(take, result).ConfigureAwait(false);
                    lock (_gate) _streaming.Add(sum);
                    StreamingFinished?.Invoke(sum);
                    StreamingSummaryReady?.Invoke(sum, take);
                }
                catch (Exception ex) { Errors.Add(ex, "streaming summary failed"); }
            }
            ResultReady?.Invoke(result, take);
            if (item is not null) Scored?.Invoke(item);
            if (result.Ok) Move(LabState.Idle, null, LabState.Transcribing);
            else Move(LabState.Error, result.Error ?? "transcription failed", LabState.Transcribing);
            return result;
        }
        catch (Exception ex)
        {
            Move(LabState.Error, $"internal error in the lab pipeline ({ex.GetType().Name}): {ex.Message}", LabState.Transcribing);
            return null;
        }
        finally { exp?.Dispose(); lock (_gate) { if (ReferenceEquals(_cts, cts)) _cts = null; } cts.Dispose(); }
    }

    private static TranscribeResult CancelledResult(Take take, TranscribeSettings s)
        => new(false, "", null, 0, take.AudioSeconds, new StageTimings(take.RecordMs, take.VadTailMs, 0, 0), 0, "cancelled", "cancelled", s, true);

    public void Dispose()
    {
        CancellationTokenSource? c; StreamingExperiment? e;
        lock (_gate) { if (_disposed) return; _disposed = true; c = _cts; e = _stream; _stream = null; }
        _audio.TakeCompleted -= OnTakeCompleted;
        _audio.Fault -= OnFault;
        try { c?.Cancel(); } catch (ObjectDisposedException) { }
        e?.Dispose();
    }
}
