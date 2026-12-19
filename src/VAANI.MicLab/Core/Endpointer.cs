// Energy endpointer for the lab. Same idea as the app's voice loop (EnergyVoiceActivity RMS threshold 0.02, StartSpeechMs 60, EndSilenceMs 700, MaxUtteranceMs 30000):
// a block is voiced when its RMS (0..1 of full scale) is at or above the threshold; speech starts after StartSpeechMs of consecutive voiced audio;
// it ends after SilenceMs of silence (hangover). Time is counted in audio samples (16 kHz), not wall time, so it is deterministic.
namespace VAANI.MicLab.Core;

public sealed class Endpointer
{
    public const int SampleRate = 16000;
    private readonly EndpointOptions _o;
    private readonly int _silenceMs;
    private long _samples;
    private double _voicedRunMs, _silentRunMs;
    private bool _maxFired;
    private double _lastVoicedEndMs = -1;

    public Endpointer(EndpointOptions o)
    {
        _o = o ?? throw new ArgumentNullException(nameof(o));
        _silenceMs = Math.Clamp(o.SilenceMs, EndpointOptions.MinSilenceMs, EndpointOptions.MaxSilenceMs);
    }

    public bool InSpeech { get; private set; }
    public double ElapsedMs => _samples * 1000.0 / SampleRate;
    /// <summary>Position in the audio where the last voiced block ended (null = no speech has started yet).</summary>
    public double? SpeechEndOffsetMs => _lastVoicedEndMs >= 0 ? _lastVoicedEndMs : null;
    /// <summary>Silence after the last voiced audio (0 before speech has started).</summary>
    public double TrailingSilenceMs => _lastVoicedEndMs >= 0 ? Math.Max(0, ElapsedMs - _lastVoicedEndMs) : 0;
    /// <summary>SilenceMs after clamping to 300..2000.</summary>
    public int EffectiveSilenceMs => _silenceMs;

    public EndpointEvent Push(ReadOnlySpan<short> block)
    {
        if (block.Length == 0) return EndpointEvent.None;
        var blockMs = block.Length * 1000.0 / SampleRate;
        var voiced = LevelMath.Rms(block) >= _o.Threshold;
        _samples += block.Length;
        var ev = EndpointEvent.None;
        if (!InSpeech)
        {
            _voicedRunMs = voiced ? _voicedRunMs + blockMs : 0;
            if (_voicedRunMs >= Math.Max(_o.StartSpeechMs, 1e-9))
            {
                InSpeech = true; _silentRunMs = 0; _lastVoicedEndMs = ElapsedMs; ev = EndpointEvent.SpeechStarted;
            }
        }
        else if (voiced)
        {
            _silentRunMs = 0; _lastVoicedEndMs = ElapsedMs;
        }
        else
        {
            _silentRunMs += blockMs;
            if (_silentRunMs >= _silenceMs) { InSpeech = false; _voicedRunMs = 0; _silentRunMs = 0; ev = EndpointEvent.SpeechEnded; }
        }
        if (!_maxFired && ElapsedMs >= _o.MaxTakeMs)
        {
            _maxFired = true;
            return EndpointEvent.MaxLengthReached; // the take ends now; a SpeechEnded in the same block is moot
        }
        return ev;
    }

    public void Reset()
    {
        _samples = 0; _voicedRunMs = 0; _silentRunMs = 0; _maxFired = false; _lastVoicedEndMs = -1; InSpeech = false;
    }
}
