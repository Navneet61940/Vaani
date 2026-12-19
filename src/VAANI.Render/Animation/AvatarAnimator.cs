using VAANI.Avatar;
using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>
/// GPU-free animation state of one avatar: emotion, presence, look-at, viseme playback and the layer stack
/// (breathing, presence cross-fade, emotion cross-fade, look-at, blink, lip-sync). Thread-safe: controller calls
/// (SetEmotion / PushViseme / HaltLipSyncImmediate ...) may come from any thread; Update produces the pose.
/// Viseme playback: frames carry timeline timestamps; the first frame of a timeline anchors it to the current
/// animation clock, each frame becomes the active target when its time is reached, and the
/// <see cref="VisemeSmoother"/> eases jaw/morph values toward that target.
/// </summary>
public sealed class AvatarAnimator : IAvatarController
{
    public const double PresenceFadeSeconds = 0.2;
    public const double EmotionFadeSeconds = 0.25;

    private readonly object _gate = new();
    private readonly AnimationContext _context;
    private readonly AnimationMixer _mixer;
    private readonly PoseBuffer _pose;
    private readonly VisemeSmoother _smoother;
    private readonly BlinkLayer _blink;
    private readonly LookAtLayer _lookAt;
    private readonly CrossFadePoseLayer<AvatarPresenceState> _presence;
    private readonly CrossFadePoseLayer<AvatarEmotion> _emotion;
    private readonly Queue<AvatarVisemeFrame> _visemeQueue = new();
    private readonly float[] _morphTargetScratch;
    private double _timelineBase = double.NaN;
    private double _lastQueuedTimestamp = double.NegativeInfinity;
    private AvatarVisemeFrame? _activeViseme;
    private AvatarEmotion _currentEmotion = AvatarEmotion.Neutral;
    private AvatarPresenceState _currentPresence = AvatarPresenceState.Idle;

    public AvatarAnimator(AvatarSkeleton skeleton, RigBinding binding, int morphCount)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        ArgumentNullException.ThrowIfNull(binding);
        if (morphCount != binding.MorphNames.Count)
            throw new ArgumentException($"morphCount {morphCount} differs from the binding's {binding.MorphNames.Count} morph names", nameof(morphCount));
        Binding = binding;
        var rest = skeleton.CreateRestPose();
        _context = new AnimationContext(RigSpace.FromSkeleton(skeleton), binding);
        _pose = new PoseBuffer(rest.Length, morphCount);
        _smoother = new VisemeSmoother(1 + morphCount);
        _morphTargetScratch = new float[morphCount];
        _blink = new BlinkLayer(binding.CanBlink);
        _lookAt = new LookAtLayer();
        _presence = new CrossFadePoseLayer<AvatarPresenceState>("presence", PoseTables.Presence, AvatarPresenceState.Idle, PresenceFadeSeconds, morphCount);
        _emotion = new CrossFadePoseLayer<AvatarEmotion>("emotion", PoseTables.Emotion, AvatarEmotion.Neutral, EmotionFadeSeconds, morphCount, binding.EmotionMorphs);
        _mixer = new AnimationMixer(rest);
        _mixer.AddLayer(new BreathingLayer());
        _mixer.AddLayer(_presence);
        _mixer.AddLayer(_emotion);
        _mixer.AddLayer(_lookAt);
        _mixer.AddLayer(_blink);
        _mixer.AddLayer(new LipSyncLayer(_smoother));
        _mixer.Evaluate(_pose, _context);
    }

    public RigBinding Binding { get; }
    public AnimationMixer Mixer => _mixer;

    public double TimeSeconds { get { lock (_gate) return _context.TimeSeconds; } }
    public AvatarEmotion CurrentEmotion { get { lock (_gate) return _currentEmotion; } }
    public AvatarPresenceState Presence { get { lock (_gate) return _currentPresence; } }
    public bool BlinkEnabled => _blink.Enabled;
    public float CurrentBlink { get { lock (_gate) return _blink.Value; } }
    public int QueuedVisemeCount { get { lock (_gate) return _visemeQueue.Count; } }
    public string ActiveVisemeId { get { lock (_gate) return _activeViseme?.VisemeId ?? "sil"; } }

    /// <summary>Jaw-open 0..1 actually driven onto a jaw bone (0 when LipSync is not JawBone).</summary>
    public float CurrentJawOpen { get { lock (_gate) return Binding.LipSync == LipSyncMode.JawBone ? _smoother[0] : 0f; } }

    /// <summary>Copy of the lip-sync (viseme) contribution per morph after smoothing, excluding blink and emotion.</summary>
    public float[] CurrentVisemeMorphWeights
    {
        get
        {
            lock (_gate)
            {
                var r = new float[_pose.MorphCount];
                if (Binding.LipSync == LipSyncMode.MorphVisemes)
                    for (int m = 0; m < r.Length; m++) r[m] = _smoother[1 + m];
                return r;
            }
        }
    }

    /// <summary>Copy of the final morph weights of the last Update.</summary>
    public float[] CurrentMorphWeights { get { lock (_gate) return (float[])_pose.MorphWeights.Clone(); } }

    /// <summary>Copy of the local pose of the last Update.</summary>
    public NodeTransform[] CurrentLocalPose { get { lock (_gate) return (NodeTransform[])_pose.Local.Clone(); } }

    /// <summary>Copy of the full pose of the last Update.</summary>
    public PoseBuffer SnapshotPose() { lock (_gate) return _pose.Clone(); }

    /// <summary>Allocation-free copy of the current local pose and morph weights (for the per-frame render path).</summary>
    public void CopyPoseTo(Span<NodeTransform> local, Span<float> morphWeights)
    {
        lock (_gate)
        {
            if (local.Length != _pose.NodeCount) throw new ArgumentException($"local has {local.Length} entries, pose has {_pose.NodeCount}", nameof(local));
            if (morphWeights.Length != _pose.MorphCount) throw new ArgumentException($"morphWeights has {morphWeights.Length} entries, pose has {_pose.MorphCount}", nameof(morphWeights));
            _pose.Local.CopyTo(local);
            _pose.MorphWeights.CopyTo(morphWeights);
        }
    }

    public void SetEmotion(AvatarEmotion emotion)
    {
        if (!Enum.IsDefined(emotion)) throw new ArgumentOutOfRangeException(nameof(emotion));
        lock (_gate)
        {
            _currentEmotion = emotion;
            _emotion.SetTarget(emotion);
        }
    }

    public void SetPresence(AvatarPresenceState presence)
    {
        if (!Enum.IsDefined(presence)) throw new ArgumentOutOfRangeException(nameof(presence));
        lock (_gate)
        {
            _currentPresence = presence;
            _presence.SetTarget(presence);
            if (presence == AvatarPresenceState.Interrupted) HaltCore();
            else if (presence is AvatarPresenceState.Idle or AvatarPresenceState.Listening)
            {
                // Mouth closes with its normal release (like AvatarStateMachine zeroing mouthOpen on these states).
                _visemeQueue.Clear();
                _activeViseme = null;
                _timelineBase = double.NaN;
                _lastQueuedTimestamp = double.NegativeInfinity;
                _smoother.ClearTargets();
            }
        }
    }

    public void SetLookAt(float x, float y)
    {
        lock (_gate) _lookAt.SetTarget(x, y);
    }

    public void PushViseme(AvatarVisemeFrame frame)
    {
        ArgumentNullException.ThrowIfNull(frame);
        if (!RigMap.VisemeDrives.ContainsKey(frame.VisemeId))
            throw new ArgumentException($"unknown viseme id '{frame.VisemeId}' (expected one of {string.Join(", ", RigMap.VisemeIds)})", nameof(frame));
        if (float.IsNaN(frame.Weight) || double.IsNaN(frame.TimestampSeconds))
            throw new ArgumentException("viseme frame has NaN weight or timestamp", nameof(frame));
        lock (_gate)
        {
            // Mirrors AvatarStateMachine: after a barge-in the mouth stays shut until presence changes.
            if (_currentPresence == AvatarPresenceState.Interrupted) return;
            bool newTimeline = double.IsNaN(_timelineBase) || (_visemeQueue.Count == 0 && frame.TimestampSeconds < _lastQueuedTimestamp);
            if (newTimeline) _timelineBase = _context.TimeSeconds - frame.TimestampSeconds;
            _visemeQueue.Enqueue(frame);
            _lastQueuedTimestamp = frame.TimestampSeconds;
        }
    }

    /// <summary>Zeroes jaw and every viseme weight and drops queued visemes: the next Update outputs exactly 0 (no release tail).</summary>
    public void HaltLipSyncImmediate()
    {
        lock (_gate)
        {
            _currentPresence = AvatarPresenceState.Interrupted;
            _presence.SetTarget(AvatarPresenceState.Interrupted);
            HaltCore();
        }
    }

    private void HaltCore()
    {
        _visemeQueue.Clear();
        _activeViseme = null;
        _timelineBase = double.NaN;
        _lastQueuedTimestamp = double.NegativeInfinity;
        _smoother.Reset();
    }

    public void Update(double deltaSeconds)
    {
        if (double.IsNaN(deltaSeconds) || deltaSeconds < 0 || double.IsInfinity(deltaSeconds))
            throw new ArgumentOutOfRangeException(nameof(deltaSeconds), "delta must be a finite non-negative number of seconds");
        lock (_gate)
        {
            _context.TimeSeconds += deltaSeconds;
            double now = _context.TimeSeconds;
            bool changed = false;
            while (_visemeQueue.Count > 0 && _timelineBase + _visemeQueue.Peek().TimestampSeconds <= now)
            {
                _activeViseme = _visemeQueue.Dequeue();
                changed = true;
            }
            if (changed) ApplyVisemeTargets(_activeViseme!);
            _smoother.Step(deltaSeconds);
            _mixer.Advance(deltaSeconds, _context);
            _mixer.Evaluate(_pose, _context);
        }
    }

    private void ApplyVisemeTargets(AvatarVisemeFrame frame)
    {
        float w = Math.Clamp(frame.Weight, 0f, 1f);
        var drive = RigMap.VisemeDrives[frame.VisemeId];
        _smoother.SetTarget(0, Binding.LipSync == LipSyncMode.JawBone ? w * drive.JawOpenScale : 0f);
        Array.Clear(_morphTargetScratch);
        if (Binding.LipSync == LipSyncMode.MorphVisemes && Binding.VisemeMorphs.TryGetValue(frame.VisemeId, out var recipe))
        {
            foreach (var (morph, cw) in recipe.Channels) _morphTargetScratch[morph] += w * cw;
        }
        for (int m = 0; m < _morphTargetScratch.Length; m++) _smoother.SetTarget(1 + m, _morphTargetScratch[m]);
    }
}
