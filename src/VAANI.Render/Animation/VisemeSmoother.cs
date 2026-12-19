namespace VAANI.Render.Animation;

/// <summary>
/// Exponential attack/release smoothing of N channels (jaw open + each morph weight). Every step moves a value
/// toward its target by the fraction 1 - exp(-dt / tau), tau = attack when rising and release when falling:
/// monotonic toward the target, never overshoots, always clamped to 0..1.
/// </summary>
public sealed class VisemeSmoother
{
    private readonly float[] _values;
    private readonly float[] _targets;

    public VisemeSmoother(int channelCount, double attackSeconds = 0.045, double releaseSeconds = 0.09)
    {
        if (channelCount < 0) throw new ArgumentOutOfRangeException(nameof(channelCount));
        if (!(attackSeconds > 0) || double.IsInfinity(attackSeconds)) throw new ArgumentOutOfRangeException(nameof(attackSeconds));
        if (!(releaseSeconds > 0) || double.IsInfinity(releaseSeconds)) throw new ArgumentOutOfRangeException(nameof(releaseSeconds));
        _values = new float[channelCount];
        _targets = new float[channelCount];
        AttackSeconds = attackSeconds;
        ReleaseSeconds = releaseSeconds;
    }

    public double AttackSeconds { get; }
    public double ReleaseSeconds { get; }
    public int ChannelCount => _values.Length;
    public ReadOnlySpan<float> Values => _values;
    public ReadOnlySpan<float> Targets => _targets;

    public float this[int channel] => _values[channel];

    public void SetTarget(int channel, float target)
    {
        if (float.IsNaN(target)) throw new ArgumentException("target is NaN", nameof(target));
        _targets[channel] = Math.Clamp(target, 0f, 1f);
    }

    public void ClearTargets() => Array.Clear(_targets);

    public void Step(double deltaSeconds)
    {
        if (deltaSeconds < 0 || double.IsNaN(deltaSeconds)) throw new ArgumentOutOfRangeException(nameof(deltaSeconds));
        if (deltaSeconds == 0) return;
        float attack = (float)(1.0 - Math.Exp(-deltaSeconds / AttackSeconds));
        float release = (float)(1.0 - Math.Exp(-deltaSeconds / ReleaseSeconds));
        for (int i = 0; i < _values.Length; i++)
        {
            float v = _values[i], t = _targets[i];
            if (v == t) continue;
            float k = t > v ? attack : release;
            float next = v + (t - v) * k;
            // Guard against float rounding stepping past the target.
            if ((t > v && next > t) || (t < v && next < t)) next = t;
            _values[i] = Math.Clamp(next, 0f, 1f);
        }
    }

    /// <summary>Zeroes every value and target at once (no release tail).</summary>
    public void Reset()
    {
        Array.Clear(_values);
        Array.Clear(_targets);
    }
}
