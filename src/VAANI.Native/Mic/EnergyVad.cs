namespace VAANI.Native.Mic;

public enum VadEvent { None, SpeechStarted, SpeechEnded }

public sealed record VadOptions(
    int SampleRate = 16000,
    int FrameMs = 20,
    /// <summary>Frame RMS (0..1 of full scale) at or above which a frame counts as voiced.</summary>
    double EnergyThreshold = 0.015,
    /// <summary>Consecutive voiced frames needed to start speech (debounce).</summary>
    int StartFrames = 3,
    /// <summary>Silent frames tolerated inside speech before it ends (hangover).</summary>
    int HangoverFrames = 25);

/// <summary>Energy + hangover voice activity detector (pure, deterministic).</summary>
public sealed class EnergyVad
{
    private readonly VadOptions _o;
    private int _voicedRun, _silentRun;
    public bool InSpeech { get; private set; }
    public EnergyVad(VadOptions? options = null) => _o = options ?? new VadOptions();

    public static double Rms(ReadOnlySpan<short> frame)
    {
        if (frame.Length == 0) return 0;
        double sum = 0;
        foreach (var s in frame) { double v = s / 32768.0; sum += v * v; }
        return Math.Sqrt(sum / frame.Length);
    }

    public VadEvent Process(ReadOnlySpan<short> frame) => ProcessEnergy(Rms(frame));

    public VadEvent ProcessEnergy(double rms)
    {
        bool voiced = rms >= _o.EnergyThreshold;
        if (!InSpeech)
        {
            _voicedRun = voiced ? _voicedRun + 1 : 0;
            if (_voicedRun >= _o.StartFrames) { InSpeech = true; _silentRun = 0; return VadEvent.SpeechStarted; }
            return VadEvent.None;
        }
        if (voiced) { _silentRun = 0; return VadEvent.None; }
        if (++_silentRun >= _o.HangoverFrames) { InSpeech = false; _voicedRun = 0; _silentRun = 0; return VadEvent.SpeechEnded; }
        return VadEvent.None;
    }

    public void Reset() { InSpeech = false; _voicedRun = _silentRun = 0; }
}

/// <summary>Level meter mapping: RMS/peak to 0..1 on a dBFS scale (-60 dB..0 dB).</summary>
public static class LevelMeter
{
    public static double ToUnit(double linear)
    {
        if (linear <= 1e-6) return 0;
        double db = 20 * Math.Log10(linear);
        return Math.Clamp((db + 60.0) / 60.0, 0, 1);
    }
    public static (double Rms, double Peak) Measure(ReadOnlySpan<short> frame)
    {
        if (frame.Length == 0) return (0, 0);
        double peak = 0;
        foreach (var s in frame) { double a = Math.Abs(s / 32768.0); if (a > peak) peak = a; }
        return (ToUnit(EnergyVad.Rms(frame)), ToUnit(peak));
    }
}
