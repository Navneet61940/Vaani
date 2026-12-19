// Vaani's speaking voice with the optional Piper Hindi female voice next to the Windows voices.
//   - setting voice.engine: "windows" (default) or "piper". Piper is used only when it is chosen AND installed (PiperLocator); a Piper failure
//     (not installed, process failed, no audio) is said ONCE through EngineNotice as "piper:<failure>:windows" and the Windows voice speaks the line
//     instead (never a silent substitution: the notice reaches the screen); "piper:<failure>:silent" when the Windows voice has none either.
//   - the audio plays through the same IWavPlayer path as the Windows voice; Stop() kills a running piper.exe and stops the player at once, so
//     pause / resume / back / again and the echo gate (which listen to SpeakAsync ending) behave exactly as before.
//   - logs tts.speak with engine=Piper, first_audio_ms, total_ms (never the text).
using VAANI.App.Interact;
using VAANI.Core.Models;

namespace VAANI.Native.Tts;

/// <summary>Which voice engine speaks (setting voice.engine: "windows" default, "piper").</summary>
public enum VoiceEngineChoice { Windows, Piper }

public sealed class PiperVoiceOutput : IVoiceOutput, IVoiceEngineNotices, IVoiceEngineTest, IVoiceFailureReason
{
    public const string SettingKey = "voice.engine";
    public const string EngineName = "Piper";

    private readonly WindowsVoiceOutput _windows;
    private readonly IWavPlayer _player;
    private readonly Func<VoiceEngineChoice> _choice;
    private readonly Func<PiperEngine?> _engineSource;
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private string? _lastNotice;

    /// <param name="engineSource">Returns the Piper engine when piper.exe and the model are installed now (re-checked per utterance, so an install while Vaani runs is picked up), else null.</param>
    public PiperVoiceOutput(WindowsVoiceOutput windows, IWavPlayer player, Func<VoiceEngineChoice> choice, Func<PiperEngine?>? engineSource = null)
    {
        _windows = windows ?? throw new ArgumentNullException(nameof(windows));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _choice = choice ?? throw new ArgumentNullException(nameof(choice));
        _engineSource = engineSource ?? DefaultEngine;
        _windows.Timing += e => { try { Timing?.Invoke(e); } catch (Exception) { } };
        _windows.UtteranceStarting += s => { try { UtteranceStarting?.Invoke(s); } catch (Exception) { } };
    }

    public static VoiceEngineChoice ParseChoice(string? raw) =>
        raw?.Trim().ToLowerInvariant() is "piper" or "piper voice" ? VoiceEngineChoice.Piper : VoiceEngineChoice.Windows;

    private static PiperEngine? DefaultEngine()
    {
        var where = PiperLocator.Locate();
        return where.Available ? new PiperEngine(where) : null;
    }

    public WindowsVoiceOutput Windows => _windows;

    /// <summary>Envelope frames of the Piper audio (no visemes exist) and every timing event of the Windows voice.</summary>
    public event Action<TtsTimingEvent>? Timing;
    public event Action<LipSyncSource>? UtteranceStarting;
    /// <summary>Raised ONCE per failure streak: "piper:&lt;failure&gt;:windows" (the Windows voice spoke instead) or "piper:&lt;failure&gt;:silent" (nothing could speak it).</summary>
    public event Action<string>? EngineNotice;
    public string? LastFailureReason { get; private set; }
    /// <summary>What the last speak call did: the engine that spoke, whether it finished, first-audio and total milliseconds, and a reason when it failed.</summary>
    public PiperSpeakReport? LastReport { get; private set; }

    public async Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default) =>
        (await SpeakDetailedAsync(text, options, ct).ConfigureAwait(false)).Ok;

    public async Task<VoiceEngineTestResult> TestVoiceAsync(string text, LanguageCode language, CancellationToken ct = default)
    {
        lock (_gate) _lastNotice = null;   // a test always says what happened
        var r = await SpeakDetailedAsync(text, new VoiceSpeakOptions(Language: language), ct).ConfigureAwait(false);
        return new VoiceEngineTestResult(r.Engine, r.Ok && !r.Stopped, r.FirstAudioMs, r.TotalMs, r.Reason);
    }

    public void Stop()
    {
        CancellationTokenSource? c;
        lock (_gate) c = _current;
        try { c?.Cancel(); } catch (ObjectDisposedException) { }   // kills a running piper.exe
        _player.Stop();
        try { _windows.Stop(); } catch (Exception) { }
    }

    public async Task<PiperSpeakReport> SpeakDetailedAsync(string text, VoiceSpeakOptions options, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_choice() != VoiceEngineChoice.Piper)
        {
            var ok = await _windows.SpeakAsync(text, options, ct).ConfigureAwait(false);
            var last = _windows.LastResult;
            LastFailureReason = ok ? null : last?.Error ?? last?.Note ?? "the Windows voice did not speak";
            return LastReport = new PiperSpeakReport("Windows", ok, last?.Outcome == SpeakOutcome.Stopped, null, Ms(started), LastFailureReason, null);
        }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) { _current?.Cancel(); _current = cts; }
        try
        {
            var engine = _engineSource();
            string? failureCode; string failureText;
            if (engine is null) { failureCode = nameof(PiperFailure.NotInstalled); failureText = PiperLocator.Locate().Reason; }
            else
            {
                try
                {
                    var synth = await engine.SynthesizeAsync(text, options.Rate, cts.Token).ConfigureAwait(false);
                    var first = Ms(started);
                    VAANI.Diagnostics.VaaniLog.CurrentTurn?.Mark(VAANI.Diagnostics.TurnStages.Tts, first);
                    var pcm = PcmWavData.TryParse(synth.Wav);
                    var events = new List<TtsTimingEvent>();
                    if (pcm is not null) events.AddRange(PcmEnvelope.Compute(pcm));
                    var sched = new TimingScheduler(events);
                    try { UtteranceStarting?.Invoke(LipSyncSource.ApproximateEnvelope); } catch (Exception) { /* a subscriber never stops speech */ }
                    var play = await _player.PlayAsync(synth.Wav, options.Volume, pos => { foreach (var e in sched.Due(pos)) Timing?.Invoke(e); }, cts.Token).ConfigureAwait(false);
                    var total = Ms(started);
                    VAANI.Diagnostics.VaaniLog.Info("tts.speak", new { engine = EngineName, chars = text.Length, first_audio_ms = first, total_ms = total, audio_s = Math.Round(pcm?.Seconds ?? 0, 2), outcome = play.End.ToString(), error = play.Error });
                    lock (_gate) _lastNotice = null;
                    if (play.End == PlayEnd.Finished) { LastFailureReason = null; return LastReport = new PiperSpeakReport(EngineName, true, false, first, total, null, null); }
                    if (play.End == PlayEnd.Stopped) { LastFailureReason = null; return LastReport = new PiperSpeakReport(EngineName, false, true, first, total, null, null); }
                    LastFailureReason = play.Error ?? "the audio device could not play the Piper voice";
                    return LastReport = new PiperSpeakReport(EngineName, false, false, first, total, LastFailureReason, null);
                }
                catch (OperationCanceledException)
                {
                    return LastReport = new PiperSpeakReport(EngineName, false, true, null, Ms(started), null, null);
                }
                catch (PiperException pe) { failureCode = pe.Failure.ToString(); failureText = pe.Message; }
                catch (Exception ex) when (ex is not OperationCanceledException) { failureCode = "Other"; failureText = "the Piper voice failed (" + ex.GetType().Name + ")"; }
            }

            // Piper could not speak: the Windows voice speaks instead and the person is told once (never a silent substitution)
            VAANI.Diagnostics.VaaniLog.Warn("tts.piper_failed", new { failure = failureCode });
            var spoke = await _windows.SpeakAsync(text, options, ct).ConfigureAwait(false);
            var code = "piper:" + failureCode.ToLowerInvariant() + (spoke ? ":windows" : ":silent");
            RaiseNoticeOnce(code);
            LastFailureReason = failureText;
            return LastReport = new PiperSpeakReport(spoke ? "Windows" : EngineName, spoke, false, null, Ms(started), failureText, code);
        }
        finally { lock (_gate) { if (ReferenceEquals(_current, cts)) _current = null; } cts.Dispose(); }
    }

    private void RaiseNoticeOnce(string code)
    {
        lock (_gate) { if (_lastNotice == code) return; _lastNotice = code; }
        try { EngineNotice?.Invoke(code); } catch (Exception) { /* a subscriber never stops speech */ }
    }

    private static long Ms(long started) => (long)System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
}

/// <summary>What one SpeakDetailedAsync did.</summary>
public sealed record PiperSpeakReport(string Engine, bool Ok, bool Stopped, long? FirstAudioMs, long TotalMs, string? Reason, string? NoticeCode);
