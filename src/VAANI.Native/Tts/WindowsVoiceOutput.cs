using VAANI.App.Interact;
using VAANI.Core.Models;

namespace VAANI.Native.Tts;

/// <summary>
/// IVoiceOutput over Windows speech: OneCore first, SAPI second. Honest typed results via <see cref="LastResult"/>;
/// no silent English fallback (VoiceNotInstalled). Stop() is immediate (barge-in).
/// </summary>
public sealed class WindowsVoiceOutput : IVoiceOutput, ILipSyncLatency
{
    private readonly IVoiceCatalog _catalog;
    private readonly IReadOnlyList<ISpeechSynthEngine> _engines;
    private readonly IWavPlayer _player;
    private readonly object _gate = new();
    private CancellationTokenSource? _current;
    private VoiceInventory? _inventory;

    public HinglishVoicePolicy HinglishPolicy { get; set; } = HinglishVoicePolicy.HindiVoice;
    public TtsSpeakResult? LastResult { get; private set; }
    /// <summary>Raised on the playback thread as position advances. Kinds: word, sentence, envelope (never "viseme").</summary>
    public event Action<TtsTimingEvent>? Timing;
    /// <summary>Raised when an utterance is about to be played: where its mouth shapes come from (real visemes or only the loudness envelope).</summary>
    public event Action<LipSyncSource>? UtteranceStarting;
    /// <summary>The lip-sync source of the last synthesised utterance (null before the first one).</summary>
    public LipSyncSource? LastLipSync { get; private set; }
    private double _latencyMs;
    /// <summary>Viseme time shift in ms (-125..+45, default 0), applied to engines that produce visemes.</summary>
    public double LatencyCompensationMs
    {
        get => _latencyMs;
        set { _latencyMs = LipSyncLatency.Clamp(value); foreach (var e in _engines) if (e is ILipSyncLatency l) l.LatencyCompensationMs = _latencyMs; }
    }

    public WindowsVoiceOutput() : this(new WindowsVoiceCatalog(), new ISpeechSynthEngine[] { new SapiVisemeSpeaker(TtsEngineKind.OneCore, new OneCoreEngine()), new SapiVisemeSpeaker(TtsEngineKind.Sapi, new SapiEngine()) }, new NAudioWavPlayer()) { }

    public WindowsVoiceOutput(IVoiceCatalog catalog, IEnumerable<ISpeechSynthEngine> engines, IWavPlayer player)
    {
        _catalog = catalog; _engines = engines.ToList(); _player = player;
    }

    public VoiceInventory Inventory => _inventory ??= _catalog.Probe();
    public void RefreshInventory() => _inventory = null;

    public async Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
        => (await SpeakDetailedAsync(text, options, ct).ConfigureAwait(false)).Ok;

    /// <summary>Synthesise only (no playback): used for WAV export and tests.</summary>
    public async Task<(TtsSpeakResult Result, SynthOutput? Output)> SynthesizeAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
    {
        var (pre, voice, sel) = Prepare(text, options);
        if (pre is not null) return (pre, null);
        try
        {
            var out1 = await SynthesizeWithFallbackAsync(voice!, text, options.Rate, ct).ConfigureAwait(false);
            var pcm = PcmWavData.TryParse(out1.Wav);
            var res = new TtsSpeakResult(SpeakOutcome.Spoken, voice, options.Language.ToString(), sel!.ResolvedTag, sel.Note, null, null,
                pcm?.Seconds ?? 0, KindsOf(out1, pcm));
            return (res, out1);
        }
        catch (Exception ex)
        {
            return (new TtsSpeakResult(SpeakOutcome.EngineFailed, voice, options.Language.ToString(), sel!.ResolvedTag, sel.Note, null, ex.Message, 0, ""), null);
        }
    }

    public async Task<TtsSpeakResult> SpeakDetailedAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
    {
        var (pre, voice, sel) = Prepare(text, options);
        if (pre is not null) { VAANI.Diagnostics.VaaniLog.Warn("tts.speak", new { chars = text?.Length ?? 0, outcome = pre.Outcome.ToString(), language = pre.RequestedLanguage }); return LastResult = pre; }

        var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_gate) { _current?.Cancel(); _current = cts; }
        string req = options.Language.ToString();
        var ttsStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            SynthOutput synth;
            try { synth = await SynthesizeWithFallbackAsync(voice!, text, options.Rate, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException)
            {
                return LastResult = new TtsSpeakResult(SpeakOutcome.Stopped, voice, req, sel!.ResolvedTag, sel.Note, null, null, 0, "");
            }
            catch (Exception ex)
            {
                VAANI.Diagnostics.VaaniLog.Error("tts.speak", new { voice = voice?.DisplayName, chars = text.Length, outcome = "EngineFailed" }, ex);
                return LastResult = new TtsSpeakResult(SpeakOutcome.EngineFailed, voice, req, sel!.ResolvedTag, sel.Note, null, ex.Message, 0, "");
            }

            var firstAudioMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(ttsStart).TotalMilliseconds;   // synthesis done = playback starts now
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Mark(VAANI.Diagnostics.TurnStages.Tts, firstAudioMs);
            var pcm = PcmWavData.TryParse(synth.Wav);
            var events = new List<TtsTimingEvent>(synth.Boundaries);
            if (pcm is not null) events.AddRange(PcmEnvelope.Compute(pcm));
            var sched = new TimingScheduler(events);
            var kinds = KindsOf(synth, pcm);
            LastLipSync = synth.LipSync;
            try { UtteranceStarting?.Invoke(synth.LipSync); } catch (Exception) { /* a subscriber never stops speech */ }

            var play = await _player.PlayAsync(synth.Wav, options.Volume, pos =>
            {
                foreach (var e in sched.Due(pos)) Timing?.Invoke(e);
            }, cts.Token).ConfigureAwait(false);

            var outcome = play.End switch
            {
                PlayEnd.Finished => SpeakOutcome.Spoken,
                PlayEnd.Stopped => SpeakOutcome.Stopped,
                PlayEnd.NoDevice => SpeakOutcome.NoAudioDevice,
                _ => SpeakOutcome.EngineFailed
            };
            var result = new TtsSpeakResult(outcome, voice, req, sel!.ResolvedTag, sel.Note, null, play.Error, pcm?.Seconds ?? 0, kinds);
            VAANI.Diagnostics.VaaniLog.Info("tts.speak", new
            {
                voice = voice?.DisplayName, engine = voice?.Engine.ToString(), language = voice?.LanguageTag, chars = text.Length, first_audio_ms = firstAudioMs,
                total_ms = (long)System.Diagnostics.Stopwatch.GetElapsedTime(ttsStart).TotalMilliseconds, audio_s = Math.Round(pcm?.Seconds ?? 0, 2), outcome = outcome.ToString(), error = play.Error,
            });
            return LastResult = result;
        }
        finally { lock (_gate) { if (ReferenceEquals(_current, cts)) _current = null; } cts.Dispose(); }
    }

    /// <summary>Immediate barge-in stop.</summary>
    public void Stop()
    {
        CancellationTokenSource? c;
        lock (_gate) c = _current;
        try { c?.Cancel(); } catch (ObjectDisposedException) { }
        _player.Stop();
    }

    private (TtsSpeakResult? Early, VoiceInfo? Voice, VoiceSelection? Sel) Prepare(string text, VoiceSpeakOptions options)
    {
        string req = options.Language.ToString();
        if (string.IsNullOrWhiteSpace(text))
            return (new TtsSpeakResult(SpeakOutcome.EmptyText, null, req, "", "Nothing to speak.", null, null, 0, ""), null, null);
        var sel = VoiceSelector.Select(Inventory, options.Language, options.VoiceName, HinglishPolicy, text.Any(c => c >= 'ऀ' && c <= 'ॿ'));
        if (!sel.Found)
            return (new TtsSpeakResult(SpeakOutcome.VoiceNotInstalled, null, req, sel.ResolvedTag, sel.Note, sel.InstallHint, null, 0, ""), null, null);
        return (null, sel.Voice, sel);
    }

    private async Task<SynthOutput> SynthesizeWithFallbackAsync(VoiceInfo voice, string text, double rate, CancellationToken ct)
    {
        var eng = _engines.FirstOrDefault(e => e.Kind == voice.Engine)
            ?? throw new InvalidOperationException($"No synthesis engine registered for {voice.Engine}");
        return await eng.SynthesizeAsync(voice, text, rate, ct).ConfigureAwait(false);
    }

    private static string KindsOf(SynthOutput o, PcmWavData? pcm)
    {
        var k = new List<string>();
        if (o.Boundaries.Any(b => b.Kind == TtsTimingKind.WordBoundary)) k.Add("word-boundary");
        if (o.Boundaries.Any(b => b.Kind == TtsTimingKind.SentenceBoundary)) k.Add("sentence-boundary");
        if (o.Boundaries.Any(b => b.Kind == TtsTimingKind.Viseme)) k.Add("viseme");
        if (pcm is not null) k.Add("envelope");
        return string.Join(",", k);
    }
}
