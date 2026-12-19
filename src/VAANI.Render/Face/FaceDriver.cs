// FaceDriver (AVATAR wave, AV-b): the adapter between the pure FaceEngine and AV-a's IAvatarPose. It is an IAvatarPoseDriver (the scene calls
// Drive every frame) and an IAvatarEventSink (AvatarRenderer forwards its controller calls here). The shell (AV-d) also calls the typed methods
// (SetEmotion, BeginUtterance, PushVisemeId, ...) directly; every method is safe to call from any thread.
//
// What it writes into IAvatarPose each frame (all allocation-free):
//  * expression weights: aa ih ou ee oh, blink (or blinkLeft/blinkRight), happy angry sad surprised relaxed; only presets the model really has
//    an effect for (ExpressionSet.HasEffect). lookUp/Down/Left/Right are NOT written: gaze goes through pose.GazeYaw/PitchDegrees, and the
//    scene turns that into eye-bone rotation (lookAt type Bone) or look* expression weights (type Expression). One path, never both.
//  * bone offsets (avatar axes): head, neck, chest (breathing), spine (sway); RootOffset (breathing bob / sway).
// Angle conversion (engine -> avatar axes of IAvatarPose): pitch + = up  => rotation about +X by -pitch (+X rotation tips the head DOWN);
// yaw + = viewer's right = avatar's left => rotation about +Y by +yaw; roll + = tilt to the viewer's right => rotation about +Z by -roll.
using System;
using System.Collections.Generic;
using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Vrm;

namespace VAANI.Render.Face;

public sealed class FaceDriver : IAvatarPoseDriver, IAvatarEventSink
{
    private const float Deg = MathF.PI / 180f;
    private readonly FaceEngine _engine;
    private ExpressionSet? _boundSet;
    private VrmLookAtType _lookAt = VrmLookAtType.Bone;

    public FaceDriver(FaceEngine? engine = null, int seed = 1, IFaceClock? clock = null) => _engine = engine ?? new FaceEngine(clock, seed);

    public FaceEngine Engine => _engine;

    /// <summary>Binds the face engine to a loaded model (expressions it really has, gaze path). Also done lazily on the first Drive.</summary>
    public void Bind(ExpressionSet expressions, VrmLookAtType lookAt)
    {
        ArgumentNullException.ThrowIfNull(expressions);
        _boundSet = expressions; _lookAt = lookAt;
        var caps = new FaceModelCaps { GazeMode = lookAt == VrmLookAtType.Expression ? FaceGazeMode.Expression : FaceGazeMode.Bone };
        foreach (var fe in Enum.GetValues<FaceExpression>())
        {
            if (!TryPreset(fe, out var preset)) continue;
            bool has = expressions.HasEffect(preset);
            caps.Set(fe, has);
            if (has && expressions.IndexOf(preset) is int i && i >= 0)
                caps.SetMouthOverride(fe, expressions[i].OverrideMouth != ExpressionOverride.None);
        }
        _engine.BindModel(caps);
    }

    public void Bind(VrmModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        Bind(model.Expressions, model.LookAt.Type);
    }

    /// <summary>Expressions the bound model lacks and what the face does instead (empty = nothing missing). For the diagnostics line.</summary>
    public IReadOnlyList<FaceCapabilityGap> Gaps => _engine.Gaps;

    /// <summary>One line for the diagnostics: lip-sync status and the gap count.</summary>
    public string DiagnosticsLine
    {
        get
        {
            var g = _engine.Gaps.Count;
            return _engine.Output.LipSyncLabel + (g == 0 ? "" : $"; face gaps: {g}");
        }
    }

    // ------------------------------------------------------------ typed inputs (any thread)

    public void SetEmotion(FaceEmotion emotion, double intensity) => _engine.SetEmotion(emotion, intensity);
    public void SetPresence(FacePresence presence) => _engine.SetPresence(presence);
    public void BeginUtterance(bool hasVisemeData) => _engine.BeginUtterance(hasVisemeData);
    public void EndUtterance() => _engine.EndUtterance();
    public void PushEnvelope(float level) => _engine.SetEnvelope(level);
    public void NotifyUserPhraseEnd() => _engine.NotifyUserPhraseEnd();
    public void NotifySentenceEnd() => _engine.NotifySentenceEnd();
    public double LatencyCompensationMs { get => _engine.LatencyCompensationMs; set => _engine.LatencyCompensationMs = value; }

    /// <summary>A viseme frame as the shell's sink receives it: "v0".."v21" is a real SAPI viseme (starts now, lasts <paramref name="durationSeconds"/>); "envelope" is a loudness level. Anything else is ignored and false is returned.</summary>
    public bool PushVisemeId(string? visemeId, float weight, double durationSeconds = 0.09)
    {
        if (string.Equals(visemeId, "envelope", StringComparison.OrdinalIgnoreCase)) { _engine.SetEnvelope(weight); return true; }
        if (!FaceVisemes.TryParseId(visemeId, out int id)) return false;
        _engine.PushViseme(id, durationSeconds);
        return true;
    }

    public void HaltLipSync() => _engine.HaltLipSync();

    // ------------------------------------------------------------ IAvatarEventSink (legacy controller events)

    public void OnPresence(AvatarPresenceState presence) => _engine.SetPresence(presence switch
    {
        AvatarPresenceState.Listening => FacePresence.Listening,
        AvatarPresenceState.Thinking => FacePresence.Thinking,
        AvatarPresenceState.Speaking => FacePresence.Speaking,
        AvatarPresenceState.Interrupted => FacePresence.Idle,
        _ => FacePresence.Idle,
    });

    /// <summary>The old 7-value emotion: mapped by name where it exists; Excited is a stronger Happy. Prefer <see cref="SetEmotion"/>.</summary>
    public void OnEmotion(VAANI.Avatar.AvatarEmotion emotion)
    {
        switch (emotion)
        {
            case VAANI.Avatar.AvatarEmotion.Happy: _engine.SetEmotion(FaceEmotion.Happy, 0.6); break;
            case VAANI.Avatar.AvatarEmotion.Excited: _engine.SetEmotion(FaceEmotion.Happy, 0.85); break;
            case VAANI.Avatar.AvatarEmotion.Curious: _engine.SetEmotion(FaceEmotion.Curious, 0.6); break;
            case VAANI.Avatar.AvatarEmotion.Thinking: _engine.SetEmotion(FaceEmotion.Thinking, 0.6); break;
            case VAANI.Avatar.AvatarEmotion.Surprised: _engine.SetEmotion(FaceEmotion.Surprised, 0.7); break;
            case VAANI.Avatar.AvatarEmotion.Concerned: _engine.SetEmotion(FaceEmotion.Concerned, 0.6); break;
            default: _engine.SetEmotion(FaceEmotion.Neutral, 0.3); break;
        }
    }

    public void OnViseme(AvatarVisemeFrame frame)
    {
        if (frame is null) return;
        PushVisemeId(frame.VisemeId, frame.Weight);
    }

    public void OnHaltLipSync() => _engine.HaltLipSync();

    /// <summary>Normalised look-at (-1..1 each axis, y + = up): the eyes follow it (+-15 deg yaw, +-10 deg pitch); (0,0) = back to the user.</summary>
    public void OnLookAt(float x, float y)
    {
        if (!float.IsFinite(x) || !float.IsFinite(y) || (x == 0f && y == 0f)) { _engine.ClearGazeTarget(); return; }
        _engine.SetGazeTarget(Math.Clamp(x, -1f, 1f) * 15.0, Math.Clamp(y, -1f, 1f) * 10.0);
    }

    // ------------------------------------------------------------ IAvatarPoseDriver

    public void Drive(double deltaSeconds, IAvatarPose pose)
    {
        if (!ReferenceEquals(_boundSet, pose.Expressions)) Bind(pose.Expressions, _lookAt);
        _engine.Update(deltaSeconds);
        var o = _engine.Output;

        WritePreset(pose, o, FaceExpression.Aa, ExpressionPreset.Aa);
        WritePreset(pose, o, FaceExpression.Ih, ExpressionPreset.Ih);
        WritePreset(pose, o, FaceExpression.Ou, ExpressionPreset.Ou);
        WritePreset(pose, o, FaceExpression.Ee, ExpressionPreset.Ee);
        WritePreset(pose, o, FaceExpression.Oh, ExpressionPreset.Oh);
        WritePreset(pose, o, FaceExpression.Blink, ExpressionPreset.Blink);
        WritePreset(pose, o, FaceExpression.BlinkLeft, ExpressionPreset.BlinkLeft);
        WritePreset(pose, o, FaceExpression.BlinkRight, ExpressionPreset.BlinkRight);
        WritePreset(pose, o, FaceExpression.Happy, ExpressionPreset.Happy);
        WritePreset(pose, o, FaceExpression.Angry, ExpressionPreset.Angry);
        WritePreset(pose, o, FaceExpression.Sad, ExpressionPreset.Sad);
        WritePreset(pose, o, FaceExpression.Surprised, ExpressionPreset.Surprised);
        WritePreset(pose, o, FaceExpression.Relaxed, ExpressionPreset.Relaxed);

        pose.SetBoneRotationOffset(VrmHumanBone.Head, Rot(o.HeadPitch, o.HeadYaw, o.HeadRoll));
        pose.SetBoneRotationOffset(VrmHumanBone.Neck, Rot(o.NeckPitch, o.NeckYaw, o.NeckRoll));
        pose.SetBoneRotationOffset(VrmHumanBone.Chest, Rot(o.ChestPitch, 0f, o.ChestRoll));
        pose.SetBoneRotationOffset(VrmHumanBone.Spine, Rot(0f, 0f, o.SpineRoll));

        // gaze: one path through the scene (bone or expression, by the model's lookAt type)
        pose.GazeYawDegrees = 0.5f * (o.LeftEyeYaw + o.RightEyeYaw);
        pose.GazePitchDegrees = 0.5f * (o.LeftEyePitch + o.RightEyePitch);
        pose.RootOffset = new Vector3(o.RootOffsetX, o.RootOffsetY, 0f);
    }

    private static void WritePreset(IAvatarPose pose, FaceOutput o, FaceExpression fe, ExpressionPreset preset)
    {
        // only presets the model has an effect for are ever non-zero in the output; the call is a no-op (false) otherwise
        pose.SetExpressionWeight(preset, o[fe]);
    }

    /// <summary>pitch + = up, yaw + = viewer's right (avatar's left), roll + = tilt to the viewer's right, degrees -> avatar-axes offset.</summary>
    public static Quaternion Rot(float pitchUpDeg, float yawDeg, float rollRightDeg)
    {
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, -pitchUpDeg * Deg);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawDeg * Deg);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, -rollRightDeg * Deg);
        return Quaternion.Normalize(qz * qx * qy);
    }

    private static bool TryPreset(FaceExpression fe, out ExpressionPreset preset)
    {
        switch (fe)
        {
            case FaceExpression.Aa: preset = ExpressionPreset.Aa; return true;
            case FaceExpression.Ih: preset = ExpressionPreset.Ih; return true;
            case FaceExpression.Ou: preset = ExpressionPreset.Ou; return true;
            case FaceExpression.Ee: preset = ExpressionPreset.Ee; return true;
            case FaceExpression.Oh: preset = ExpressionPreset.Oh; return true;
            case FaceExpression.Blink: preset = ExpressionPreset.Blink; return true;
            case FaceExpression.BlinkLeft: preset = ExpressionPreset.BlinkLeft; return true;
            case FaceExpression.BlinkRight: preset = ExpressionPreset.BlinkRight; return true;
            case FaceExpression.Happy: preset = ExpressionPreset.Happy; return true;
            case FaceExpression.Angry: preset = ExpressionPreset.Angry; return true;
            case FaceExpression.Sad: preset = ExpressionPreset.Sad; return true;
            case FaceExpression.Surprised: preset = ExpressionPreset.Surprised; return true;
            case FaceExpression.Relaxed: preset = ExpressionPreset.Relaxed; return true;
            case FaceExpression.Neutral: preset = ExpressionPreset.Neutral; return true;
            case FaceExpression.LookUp: preset = ExpressionPreset.LookUp; return true;
            case FaceExpression.LookDown: preset = ExpressionPreset.LookDown; return true;
            case FaceExpression.LookLeft: preset = ExpressionPreset.LookLeft; return true;
            case FaceExpression.LookRight: preset = ExpressionPreset.LookRight; return true;
        }
        preset = default; return false;
    }
}
