// Level maths (dBFS), the running signal monitor and the 1.5 s room check. Pure and deterministic.
namespace VAANI.MicLab.Core;

public static class LevelMath
{
    /// <summary>Digital silence / lowest value shown.</summary>
    public const double FloorDbfs = -96;

    /// <summary>Linear amplitude (1.0 = full scale) to dBFS, clamped at <see cref="FloorDbfs"/>. Zero, negative and NaN give the floor.</summary>
    public static double ToDbfs(double linear)
    {
        if (!(linear > 0)) return FloorDbfs;
        var db = 20 * Math.Log10(linear);
        return db < FloorDbfs ? FloorDbfs : db;
    }

    /// <summary>Mean square of a block in full-scale units (0..1).</summary>
    public static double MeanSquare(ReadOnlySpan<short> block)
    {
        if (block.Length == 0) return 0;
        double sum = 0;
        foreach (var s in block) { var v = s / 32768.0; sum += v * v; }
        return sum / block.Length;
    }

    public static double Rms(ReadOnlySpan<short> block) => Math.Sqrt(MeanSquare(block));

    /// <summary>Peak / RMS in dBFS. Clipped = any sample at +-32767 or -32768. DigitalSilence = every sample is 0 or |s| &lt;= 1 (an empty block counts as silent).</summary>
    public static LevelReading Measure(ReadOnlySpan<short> block)
    {
        if (block.Length == 0) return new LevelReading(FloorDbfs, FloorDbfs, false, true);
        int maxAbs = 0; bool clipped = false; bool silent = true; double sum = 0;
        foreach (var s in block)
        {
            int a = Math.Abs((int)s);
            if (a > maxAbs) maxAbs = a;
            if (a >= 32767) clipped = true;
            if (a > 1) silent = false;
            var v = s / 32768.0; sum += v * v;
        }
        return new LevelReading(ToDbfs(maxAbs / 32768.0), ToDbfs(Math.Sqrt(sum / block.Length)), clipped, silent);
    }
}

/// <summary>
/// Running signal state over consecutive blocks. NoSignal = digital silence for at least <c>noSignalSeconds</c> (3 s: a muted / disconnected / blocked
/// microphone delivers exact zeros). ClippingWarning stays on for about 1 s after the last clipped block.
/// </summary>
public sealed class SignalMonitor
{
    private readonly double _noSignalSeconds;
    private readonly int _rate;
    private long _silentSamples;
    private long _clipHoldSamples;

    public SignalMonitor(double noSignalSeconds = 3.0, int sampleRate = 16000)
    {
        if (!(noSignalSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(noSignalSeconds));
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        _noSignalSeconds = noSignalSeconds; _rate = sampleRate;
    }

    public SignalStatus Push(ReadOnlySpan<short> block, bool speechDetected)
    {
        var level = LevelMath.Measure(block);
        if (level.DigitalSilence) _silentSamples += block.Length; else _silentSamples = 0;
        if (level.Clipped) _clipHoldSamples = _rate;
        else _clipHoldSamples = Math.Max(0, _clipHoldSamples - block.Length);
        var silentSeconds = _silentSamples / (double)_rate;
        return new SignalStatus(level, silentSeconds >= _noSignalSeconds, _clipHoldSamples > 0, silentSeconds, speechDetected);
    }

    public void Reset() { _silentSamples = 0; _clipHoldSamples = 0; }
}

/// <summary>
/// Room check: the user stays quiet for about 1.5 s. Noise floor = RMS dBFS (pooled) of the quietest 50 % of the 20 ms blocks, so a short cough
/// or click does not decide it. <c>Ok</c> = the measurement could be made (enough audio and some signal); the quality is the verdict text:
/// quiet (floor &lt;= -55 dBFS), ok (&lt;= -45), noisy (&lt;= -35), very noisy (above). All-zero audio = no-signal (Ok false, Error set).
/// </summary>
public static class RoomCheck
{
    public const int BlockMs = 20;

    public static RoomCheckResult Analyze(short[] pcm16k, int sampleRate = 16000)
    {
        if (pcm16k is null || sampleRate <= 0) return Fail(0, 0, "no audio was captured for the room check");
        var seconds = pcm16k.Length / (double)sampleRate;
        var blockLen = sampleRate * BlockMs / 1000;
        if (pcm16k.Length < blockLen * 5)
            return Fail(seconds, LevelMath.FloorDbfs, $"only {seconds:F2} s of audio arrived (need about 1.5 s): the room check cannot be measured");
        var all = LevelMath.Measure(pcm16k);
        if (all.DigitalSilence)
            return new RoomCheckResult(false, LevelMath.FloorDbfs, all.PeakDbfs, seconds,
                "No signal: the microphone delivers pure silence (muted, disconnected, or an RDP remote-audio device without 'Record from this computer').",
                "कोई सिग्नल नहीं: माइक से बिल्कुल सन्नाटा आ रहा है (म्यूट, डिसकनेक्ट, या RDP रिमोट-ऑडियो में 'Record from this computer' बंद)।",
                "no-signal: every sample is digital silence");
        var energies = new List<double>();
        for (int i = 0; i + blockLen <= pcm16k.Length; i += blockLen)
            energies.Add(LevelMath.MeanSquare(pcm16k.AsSpan(i, blockLen)));
        energies.Sort();
        var take = Math.Max(1, energies.Count / 2);
        double sum = 0; for (int i = 0; i < take; i++) sum += energies[i];
        var floor = LevelMath.ToDbfs(Math.Sqrt(sum / take));
        var (en, hi) = Verdict(floor);
        return new RoomCheckResult(true, floor, all.PeakDbfs, seconds, en, hi, null);
    }

    public static (string En, string Hi) Verdict(double floorDbfs)
    {
        if (floorDbfs <= -55) return ($"Quiet room (noise floor {floorDbfs:F1} dBFS): good for recognition.", $"कमरा शांत है (शोर {floorDbfs:F1} dBFS): पहचान के लिए अच्छा।");
        if (floorDbfs <= -45) return ($"Room is OK (noise floor {floorDbfs:F1} dBFS): fine for recognition.", $"कमरा ठीक है (शोर {floorDbfs:F1} dBFS): पहचान के लिए चलेगा।");
        if (floorDbfs <= -35) return ($"Noisy room (noise floor {floorDbfs:F1} dBFS): accuracy will drop; move closer to the mic or reduce the noise.", $"कमरे में शोर है ({floorDbfs:F1} dBFS): सटीकता घटेगी; माइक के पास आएँ या शोर कम करें।");
        return ($"Very noisy room (noise floor {floorDbfs:F1} dBFS): recognition will be unreliable.", $"कमरा बहुत शोर वाला है ({floorDbfs:F1} dBFS): पहचान भरोसेमंद नहीं होगी।");
    }

    private static RoomCheckResult Fail(double seconds, double floor, string error)
        => new(false, floor, LevelMath.FloorDbfs, seconds, error, "कमरे की जाँच नहीं हो सकी: " + error, error);
}
