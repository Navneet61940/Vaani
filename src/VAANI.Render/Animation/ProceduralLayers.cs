using VAANI.Avatar;

namespace VAANI.Render.Animation;

/// <summary>A model-space Euler offset (degrees) for one rig role. Pitch +X = forward/down, Yaw +Y = toward avatar's left (+X), Roll +Z.</summary>
public readonly record struct RoleOffset(RigRole Role, float Pitch, float Yaw, float Roll);

/// <summary>Idle breathing: ~0.25 Hz chest rise on Spine/Spine1/Spine2 and a matching shoulder lift.</summary>
public sealed class BreathingLayer : IPoseLayer
{
    public const double FrequencyHz = 0.25;
    public string Name => "breathing";

    public void Advance(double deltaSeconds, AnimationContext context) { }

    /// <summary>Breath phase value in -1..1 at a time.</summary>
    public static float Phase(double timeSeconds) => (float)Math.Sin(2.0 * Math.PI * FrequencyHz * timeSeconds);

    public void Apply(PoseBuffer pose, AnimationContext ctx, float weight)
    {
        float s = Phase(ctx.TimeSeconds) * weight;
        float lift = (s + weight) * 0.5f; // 0..weight
        var b = ctx.Binding;
        var local = pose.Local.AsSpan();
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.Spine), -0.5f * s, 0f, 0f);
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.Spine1), -0.7f * s, 0f, 0f);
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.Spine2), -0.9f * s, 0f, 0f);
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.LeftShoulder), 0f, 0f, 1.5f * lift);
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.RightShoulder), 0f, 0f, -1.5f * lift);
    }
}

/// <summary>
/// Blink on eyelid bones and/or a blink morph. Disabled (and stays at 0) when the rig has neither: the reason is
/// <see cref="RigBinding.BlinkDisabledReason"/>. Deterministic schedule: first blink at 1.5 s, then every 2.5-5.5 s
/// from a fixed seed, 0.16 s per blink (40 % closing, 60 % opening).
/// </summary>
public sealed class BlinkLayer : IPoseLayer
{
    public const double BlinkDurationSeconds = 0.16;
    private readonly Random _random = new(0x4B554E54);
    private double _nextBlinkAt = 1.5;
    private double _blinkStart = double.NegativeInfinity;

    public BlinkLayer(bool enabled) { Enabled = enabled; }

    public string Name => "blink";
    public bool Enabled { get; }
    /// <summary>Current lid closure 0..1 (always 0 when disabled).</summary>
    public float Value { get; private set; }

    public void Advance(double deltaSeconds, AnimationContext ctx)
    {
        if (!Enabled) { Value = 0f; return; }
        double t = ctx.TimeSeconds;
        while (t >= _nextBlinkAt)
        {
            _blinkStart = _nextBlinkAt;
            _nextBlinkAt += 2.5 + _random.NextDouble() * 3.0;
        }
        double u = (t - _blinkStart) / BlinkDurationSeconds;
        Value = u is < 0 or > 1 ? 0f : (float)(u < 0.4 ? u / 0.4 : (1.0 - u) / 0.6);
    }

    public void Apply(PoseBuffer pose, AnimationContext ctx, float weight)
    {
        if (!Enabled || Value <= 0f) return;
        float v = Value * weight;
        var b = ctx.Binding;
        var local = pose.Local.AsSpan();
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.LeftEyelid), RigMap.EyelidCloseDegrees * v, 0f, 0f);
        ctx.Space.AddModelEuler(local, b.NodeOf(RigRole.RightEyelid), RigMap.EyelidCloseDegrees * v, 0f, 0f);
        if (b.BlinkMorphs is { } recipe)
        {
            foreach (var (morph, w) in recipe.Channels) pose.MorphWeights[morph] += w * v;
        }
    }
}

/// <summary>Head look-at: target in normalised view space (-1..1 each axis, clamped), smoothed, split Neck 40 % / Head 60 %.</summary>
public sealed class LookAtLayer : IPoseLayer
{
    public const float MaxYawDegrees = 35f;
    public const float MaxPitchUpDegrees = 20f;
    public const float MaxPitchDownDegrees = 15f;
    public const double SmoothingSeconds = 0.12;
    public const float NeckShare = 0.4f;

    private float _targetX, _targetY, _x, _y;

    public string Name => "look-at";
    public float CurrentX => _x;
    public float CurrentY => _y;

    public void SetTarget(float x, float y)
    {
        if (float.IsNaN(x) || float.IsNaN(y)) throw new ArgumentException("look-at target is NaN");
        _targetX = Math.Clamp(x, -1f, 1f);
        _targetY = Math.Clamp(y, -1f, 1f);
    }

    /// <summary>Clamped model-space angles (degrees) for a view-space target: yaw toward screen-right (+X), pitch negative = look up.</summary>
    public static (float YawDegrees, float PitchDegrees) ComputeAngles(float x, float y)
    {
        x = float.IsNaN(x) ? 0f : Math.Clamp(x, -1f, 1f);
        y = float.IsNaN(y) ? 0f : Math.Clamp(y, -1f, 1f);
        float yaw = x * MaxYawDegrees;
        float pitch = y >= 0f ? -y * MaxPitchUpDegrees : -y * MaxPitchDownDegrees;
        return (yaw, pitch);
    }

    public void Advance(double deltaSeconds, AnimationContext ctx)
    {
        float k = (float)(1.0 - Math.Exp(-deltaSeconds / SmoothingSeconds));
        _x += (_targetX - _x) * k;
        _y += (_targetY - _y) * k;
    }

    public void Apply(PoseBuffer pose, AnimationContext ctx, float weight)
    {
        var (yaw, pitch) = ComputeAngles(_x, _y);
        yaw *= weight; pitch *= weight;
        var b = ctx.Binding;
        var local = pose.Local.AsSpan();
        int neck = b.NodeOf(RigRole.Neck), head = b.NodeOf(RigRole.Head);
        float neckShare = neck >= 0 && head >= 0 ? NeckShare : neck >= 0 ? 1f : 0f;
        ctx.Space.AddModelEuler(local, neck, pitch * neckShare, yaw * neckShare, 0f);
        ctx.Space.AddModelEuler(local, head, pitch * (1f - neckShare), yaw * (1f - neckShare), 0f);
    }
}

/// <summary>
/// A keyed table of role offsets (+ optional morph recipes) with a smooth cross-fade between keys.
/// Used for presence states (listening lean, thinking tilt, ...) and for emotion poses.
/// </summary>
public sealed class CrossFadePoseLayer<TKey> : IPoseLayer where TKey : struct, Enum
{
    private static readonly int RoleCount = Enum.GetValues<RigRole>().Length;
    private readonly IReadOnlyDictionary<TKey, IReadOnlyList<RoleOffset>> _table;
    private readonly IReadOnlyDictionary<TKey, BoundMorphRecipe>? _morphs;
    private readonly float[] _from, _to, _current;
    private readonly float[] _fromMorph, _toMorph, _currentMorph;
    private double _elapsed;

    public CrossFadePoseLayer(string name, IReadOnlyDictionary<TKey, IReadOnlyList<RoleOffset>> table, TKey initial,
        double fadeSeconds, int morphCount, IReadOnlyDictionary<TKey, BoundMorphRecipe>? morphs = null)
    {
        if (!(fadeSeconds > 0)) throw new ArgumentOutOfRangeException(nameof(fadeSeconds));
        Name = name;
        _table = table ?? throw new ArgumentNullException(nameof(table));
        _morphs = morphs;
        FadeSeconds = fadeSeconds;
        _from = new float[RoleCount * 3]; _to = new float[RoleCount * 3]; _current = new float[RoleCount * 3];
        _fromMorph = new float[morphCount]; _toMorph = new float[morphCount]; _currentMorph = new float[morphCount];
        Target = initial;
        Fill(initial, _to, _toMorph);
        Array.Copy(_to, _current, _to.Length);
        Array.Copy(_toMorph, _currentMorph, _toMorph.Length);
        _elapsed = fadeSeconds;
    }

    public string Name { get; }
    public double FadeSeconds { get; }
    public TKey Target { get; private set; }
    /// <summary>Fade progress 0..1 (1 = fully at Target).</summary>
    public float Progress => (float)Math.Clamp(_elapsed / FadeSeconds, 0.0, 1.0);

    public void SetTarget(TKey key)
    {
        if (EqualityComparer<TKey>.Default.Equals(key, Target)) return;
        Array.Copy(_current, _from, _current.Length);
        Array.Copy(_currentMorph, _fromMorph, _currentMorph.Length);
        Target = key;
        Fill(key, _to, _toMorph);
        _elapsed = 0;
    }

    private void Fill(TKey key, float[] offsets, float[] morphs)
    {
        Array.Clear(offsets);
        Array.Clear(morphs);
        if (_table.TryGetValue(key, out var list))
        {
            foreach (var o in list)
            {
                int i = (int)o.Role * 3;
                offsets[i] += o.Pitch; offsets[i + 1] += o.Yaw; offsets[i + 2] += o.Roll;
            }
        }
        if (_morphs is not null && _morphs.TryGetValue(key, out var recipe))
        {
            foreach (var (morph, w) in recipe.Channels) morphs[morph] += w;
        }
    }

    public void Advance(double deltaSeconds, AnimationContext ctx)
    {
        _elapsed += deltaSeconds;
        float t = Progress;
        float s = t * t * (3f - 2f * t); // smoothstep
        for (int i = 0; i < _current.Length; i++) _current[i] = _from[i] + (_to[i] - _from[i]) * s;
        for (int i = 0; i < _currentMorph.Length; i++) _currentMorph[i] = _fromMorph[i] + (_toMorph[i] - _fromMorph[i]) * s;
    }

    public void Apply(PoseBuffer pose, AnimationContext ctx, float weight)
    {
        var local = pose.Local.AsSpan();
        for (int r = 0; r < RoleCount; r++)
        {
            int node = ctx.Binding.NodeOf((RigRole)r);
            if (node < 0) continue;
            int i = r * 3;
            ctx.Space.AddModelEuler(local, node, _current[i] * weight, _current[i + 1] * weight, _current[i + 2] * weight);
        }
        for (int m = 0; m < _currentMorph.Length; m++) pose.MorphWeights[m] += _currentMorph[m] * weight;
    }
}

/// <summary>Pose tables for presence states and emotions (model-space degrees).</summary>
public static class PoseTables
{
    public static readonly IReadOnlyDictionary<AvatarPresenceState, IReadOnlyList<RoleOffset>> Presence =
        new Dictionary<AvatarPresenceState, IReadOnlyList<RoleOffset>>
        {
            [AvatarPresenceState.Idle] = [],
            // Listening: lean in, small attentive head tilt.
            [AvatarPresenceState.Listening] = [new(RigRole.Spine1, 3f, 0f, 0f), new(RigRole.Spine2, 2f, 0f, 0f), new(RigRole.Neck, 2f, 0f, 0f), new(RigRole.Head, 2f, 0f, 4f)],
            // Thinking: head tilted and lifted, gaze off to one side.
            [AvatarPresenceState.Thinking] = [new(RigRole.Spine2, -1f, 0f, 0f), new(RigRole.Neck, 0f, -6f, 0f), new(RigRole.Head, -6f, -4f, 7f)],
            // Speaking: open, slightly forward chest, chin level toward the listener.
            [AvatarPresenceState.Speaking] = [new(RigRole.Spine2, 1.5f, 0f, 0f), new(RigRole.Neck, 0f, 3f, 0f), new(RigRole.Head, 2f, 0f, -1.5f)],
            // Interrupted: small lean back, stop.
            [AvatarPresenceState.Interrupted] = [new(RigRole.Spine1, -2f, 0f, 0f), new(RigRole.Head, -1f, 0f, -2f)],
        };

    public static readonly IReadOnlyDictionary<AvatarEmotion, IReadOnlyList<RoleOffset>> Emotion =
        new Dictionary<AvatarEmotion, IReadOnlyList<RoleOffset>>
        {
            [AvatarEmotion.Neutral] = [],
            [AvatarEmotion.Happy] =
            [
                new(RigRole.Spine2, -2f, 0f, 0f), new(RigRole.Head, -4f, 0f, 5f),
                new(RigRole.LeftShoulder, 0f, 0f, 2f), new(RigRole.RightShoulder, 0f, 0f, -2f),
                new(RigRole.LeftBrow, -6f, 0f, 0f), new(RigRole.RightBrow, -6f, 0f, 0f),
            ],
            [AvatarEmotion.Curious] =
            [
                new(RigRole.Spine1, 2f, 0f, 0f), new(RigRole.Neck, 3f, 0f, 0f), new(RigRole.Head, 0f, 6f, -10f),
                new(RigRole.LeftBrow, -8f, 0f, 0f), new(RigRole.RightBrow, -2f, 0f, 0f),
            ],
            [AvatarEmotion.Thinking] =
            [
                new(RigRole.Neck, 0f, 0f, 2f), new(RigRole.Head, -8f, -10f, 4f),
                new(RigRole.LeftBrow, -4f, 0f, 0f), new(RigRole.RightBrow, 3f, 0f, 0f),
            ],
            [AvatarEmotion.Surprised] =
            [
                new(RigRole.Spine1, -2f, 0f, 0f), new(RigRole.Spine2, -4f, 0f, 0f), new(RigRole.Head, -7f, 0f, 0f),
                new(RigRole.LeftShoulder, 0f, 0f, 6f), new(RigRole.RightShoulder, 0f, 0f, -6f),
                new(RigRole.LeftBrow, -12f, 0f, 0f), new(RigRole.RightBrow, -12f, 0f, 0f),
            ],
            [AvatarEmotion.Concerned] =
            [
                new(RigRole.Spine2, 3f, 0f, 0f), new(RigRole.Head, 8f, 0f, -5f),
                new(RigRole.LeftShoulder, 0f, 0f, 3f), new(RigRole.RightShoulder, 0f, 0f, -3f),
                new(RigRole.LeftBrow, 6f, 0f, 0f), new(RigRole.RightBrow, 6f, 0f, 0f),
            ],
            [AvatarEmotion.Excited] =
            [
                new(RigRole.Spine1, -3f, 0f, 0f), new(RigRole.Spine2, -5f, 0f, 0f), new(RigRole.Head, -9f, 0f, 3f),
                new(RigRole.LeftShoulder, 0f, 0f, 7f), new(RigRole.RightShoulder, 0f, 0f, -7f),
                new(RigRole.LeftBrow, -8f, 0f, 0f), new(RigRole.RightBrow, -8f, 0f, 0f),
            ],
        };
}

/// <summary>
/// Speaking layer: jaw bone (LipSyncMode.JawBone) or viseme morphs (LipSyncMode.MorphVisemes) from smoothed channels.
/// Channel 0 = jaw open 0..1, channel 1 + m = morph m. With LipSyncMode.None it writes nothing.
/// </summary>
public sealed class LipSyncLayer : IPoseLayer
{
    private readonly VisemeSmoother _smoother;

    public LipSyncLayer(VisemeSmoother smoother) { _smoother = smoother ?? throw new ArgumentNullException(nameof(smoother)); }

    public string Name => "lip-sync";
    public void Advance(double deltaSeconds, AnimationContext context) { }

    public void Apply(PoseBuffer pose, AnimationContext ctx, float weight)
    {
        var b = ctx.Binding;
        if (b.LipSync == LipSyncMode.JawBone)
        {
            float jaw = _smoother[0] * weight;
            if (jaw > 0f) ctx.Space.AddModelEuler(pose.Local, b.NodeOf(RigRole.Jaw), RigMap.JawOpenMaxDegrees * jaw, 0f, 0f);
        }
        else if (b.LipSync == LipSyncMode.MorphVisemes)
        {
            int n = Math.Min(pose.MorphCount, _smoother.ChannelCount - 1);
            for (int m = 0; m < n; m++) pose.MorphWeights[m] += _smoother[1 + m] * weight;
        }
    }
}
