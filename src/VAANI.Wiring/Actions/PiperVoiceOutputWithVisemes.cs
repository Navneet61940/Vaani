// IVoiceOutputWithVisemes over PiperVoiceOutput (Windows voice by default, the optional Piper voice when chosen and installed). Same shape as
// WindowsVoiceOutputWithVisemes: the Piper audio gives the loudness envelope only (no viseme data exists: UtteranceStarting says false); when the
// Windows voice speaks, its own timing events (real SAPI visemes when present) pass through. The engine notices and the voice test are forwarded
// so the runtime and Settings reach them through the wrapper.
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Native.Tts;
using VAANI.Wiring.Voice;

namespace VAANI.Wiring.Actions;

public sealed class PiperVoiceOutputWithVisemes : IVoiceOutputWithVisemes, IVoiceEngineNotices, IVoiceEngineTest, IVoiceFailureReason
{
    private readonly PiperVoiceOutput _inner;

    public PiperVoiceOutputWithVisemes(PiperVoiceOutput inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _inner.Timing += OnTiming;
        _inner.UtteranceStarting += src => { try { UtteranceStarting?.Invoke(src == LipSyncSource.Visemes); } catch (Exception) { } };
        _inner.EngineNotice += code => { try { EngineNotice?.Invoke(code); } catch (Exception) { } };
    }

    public string? LastFailureReason => _inner.LastFailureReason;
    public event Action<VAANI.Wiring.VisemeFrame>? Viseme;
    public event Action<bool>? UtteranceStarting;
    public event Action<float>? Envelope;
    public event Action<WordTiming>? WordBoundary;
    public event Action<string>? EngineNotice;

    public PiperVoiceOutput Inner => _inner;
    public Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default) => _inner.SpeakAsync(text, options, ct);
    public void Stop() => _inner.Stop();
    public Task<VoiceEngineTestResult> TestVoiceAsync(string text, LanguageCode language, CancellationToken ct = default) => _inner.TestVoiceAsync(text, language, ct);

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
