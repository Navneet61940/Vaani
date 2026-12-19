// IVoiceOutputWithVisemes over WindowsVoiceOutput. It lives in VAANI.Wiring (not VAANI.Native.Tts) because the interface is defined in
// VAANI.Wiring.Voice and Native cannot reference Wiring (cycle). The Native side already raises the timing events (WindowsVoiceOutput.Timing).
// AV-b: with SapiVisemeSpeaker the Viseme event carries real SAPI visemes; without viseme data it is not raised and the amplitude envelope is raised on
// Envelope (labelled envelope) and engine word-boundary timings on WordBoundary. The avatar gets loudness, not mouth shapes.
using VAANI.App.Interact;
using VAANI.Native.Tts;
using VAANI.Wiring.Voice;

namespace VAANI.Wiring.Actions;

public sealed record WordTiming(string Word, double TimeSeconds, double DurationSeconds);

public sealed class WindowsVoiceOutputWithVisemes : IVoiceOutputWithVisemes
{
    private readonly WindowsVoiceOutput _inner;

    public WindowsVoiceOutputWithVisemes(WindowsVoiceOutput inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _inner.Timing += OnTiming;
        _inner.UtteranceStarting += src => { try { UtteranceStarting?.Invoke(src == LipSyncSource.Visemes); } catch (Exception) { } };
    }

    /// <summary>Real SAPI viseme frames (VisemeId "v0".."v21", Weight 1, TimestampSeconds = start in the audio). Raised only when the engine produced a viseme timeline (SapiVisemeSpeaker); otherwise never raised and <see cref="UtteranceStarting"/> says false.</summary>
    public event Action<VAANI.Wiring.VisemeFrame>? Viseme;
    /// <summary>true = real visemes follow, false = loudness envelope only (approximate lip-sync).</summary>
    public event Action<bool>? UtteranceStarting;
    public event Action<float>? Envelope;
    /// <summary>Engine word boundaries (kind word-boundary). Not mouth shapes.</summary>
    public event Action<WordTiming>? WordBoundary;

    public WindowsVoiceOutput Inner => _inner;
    public Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default) => _inner.SpeakAsync(text, options, ct);
    public void Stop() => _inner.Stop();

    private void OnTiming(TtsTimingEvent e)
    {
        try
        {
            switch (e.Kind)
            {
                case TtsTimingKind.Envelope: Envelope?.Invoke(e.Weight); break;
                case TtsTimingKind.Viseme: Viseme?.Invoke(new VAANI.Wiring.VisemeFrame(e.Label, e.Weight, e.TimeSeconds)); break;
                case TtsTimingKind.WordBoundary: WordBoundary?.Invoke(new WordTiming(e.Label, e.TimeSeconds, e.DurationSeconds)); break;
            }
        }
        catch (Exception) { /* a faulty subscriber must not stop speech */ }
    }
}
