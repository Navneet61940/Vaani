using VAANI.Avatar;
using VAANI.Render.Physics;

namespace VAANI.Render.Hologram;

/// <summary>
/// Thread-safe live controls shared by the shell, the <see cref="HologramPipeline"/> and the spring-bone solver: settings
/// (quality, reduce motion), framing, speech envelope, and the mood override for states the presence enum does not carry
/// (error, E-STOP / kill switch). The shell sets these from any thread; the render thread reads them once per frame.
/// </summary>
public sealed class HologramControl : IHologramMotionSource
{
    private readonly object _gate = new();
    private HologramSettings _settings = HologramSettings.Default;
    private HologramMood? _override;
    private float _envelope;
    private CameraFraming? _framing;

    public HologramSettings Settings
    {
        get { lock (_gate) return _settings; }
        set { ArgumentNullException.ThrowIfNull(value); lock (_gate) _settings = value; }
    }

    /// <summary>When set (Error / Stopped), wins over the presence-derived mood. Null = follow the presence state.</summary>
    public HologramMood? MoodOverride
    {
        get { lock (_gate) return _override; }
        set
        {
            if (value is { } m && !Enum.IsDefined(m)) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate) _override = value;
        }
    }

    /// <summary>Convenience: E-STOP / kill switch engaged (dim red, still) or released.</summary>
    public bool EmergencyStopped
    {
        get => MoodOverride == HologramMood.Stopped;
        set
        {
            lock (_gate)
            {
                if (value) _override = HologramMood.Stopped;
                else if (_override == HologramMood.Stopped) _override = null;
            }
        }
    }

    /// <summary>Speech amplitude envelope 0..1 (speaking pulse). NaN/inf are treated as 0.</summary>
    public float SpeechEnvelope
    {
        get { lock (_gate) return _envelope; }
        set { lock (_gate) _envelope = float.IsFinite(value) ? Math.Clamp(value, 0f, 1f) : 0f; }
    }

    /// <summary>Framing override; null = use the renderer's <see cref="AvatarFraming"/> from the frame context.</summary>
    public CameraFraming? Framing
    {
        get { lock (_gate) return _framing; }
        set { lock (_gate) _framing = value; }
    }

    private BackgroundMode _background = BackgroundMode.Black;

    /// <summary>What the hologram composites behind the figure (default <see cref="BackgroundMode.Black"/>, the original look).</summary>
    public BackgroundMode Background
    {
        get { lock (_gate) return _background; }
        set
        {
            if (!Enum.IsDefined(value)) throw new ArgumentOutOfRangeException(nameof(value));
            lock (_gate) _background = value;
        }
    }

    public bool Still => MoodOverride == HologramMood.Stopped;
    public bool ReduceMotion => Settings.ReduceMotion;

    /// <summary>Mood for a presence state, honouring the override.</summary>
    public HologramMood ResolveMood(AvatarPresenceState presence)
    {
        var o = MoodOverride;
        if (o is { } m) return m;
        return presence switch
        {
            AvatarPresenceState.Listening => HologramMood.Listening,
            AvatarPresenceState.Thinking => HologramMood.Thinking,
            AvatarPresenceState.Speaking => HologramMood.Speaking,
            _ => HologramMood.Idle, // Idle and Interrupted (barge-in returns to calm idle)
        };
    }
}
