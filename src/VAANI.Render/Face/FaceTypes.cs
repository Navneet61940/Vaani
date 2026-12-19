// Face engine vocabulary (AVATAR wave, AV-b). Pure types: no D3D, no model loading. Conventions (the adapter into IAvatarPose converts):
//   angles are DEGREES; yaw + = toward the VIEWER's right, pitch + = up, roll + = tilt toward the viewer's right (clockwise seen by the viewer).
using System;
using System.Collections.Generic;

namespace VAANI.Render.Face;

/// <summary>The closed set of emotions the face can show. Same member names and order as VAANI.Brain.Conversation.AvatarEmotion (a test pins it).</summary>
public enum FaceEmotion { Neutral, Warm, Happy, Amused, Curious, Thinking, Concerned, Apologetic, Serious, Surprised }

/// <summary>What the avatar is doing (the shell's presence plus error / stopped).</summary>
public enum FacePresence { Idle, Listening, Thinking, Speaking, Error, Stopped }

/// <summary>VRM expression channels the engine writes (VRM 1.0 preset names; VRM 0.x names are mapped by <see cref="FaceModelCaps"/>).</summary>
public enum FaceExpression
{
    Aa, Ih, Ou, Ee, Oh,
    Blink, BlinkLeft, BlinkRight,
    Happy, Angry, Sad, Surprised, Relaxed, Neutral,
    LookUp, LookDown, LookLeft, LookRight,
}

/// <summary>How eye gaze reaches the model: through lookUp/Down/Left/Right expressions (VRM lookAt type expression) or through eye bones (type bone).</summary>
public enum FaceGazeMode { Expression, Bone }

/// <summary>Where the mouth shapes come from right now.</summary>
public enum LipSyncStatus
{
    /// <summary>Not speaking.</summary>
    None,
    /// <summary>Real viseme data from the speech engine.</summary>
    Visemes,
    /// <summary>The voice gave no viseme data: the jaw follows the loudness envelope. NOT lip-sync.</summary>
    ApproximateEnvelope,
}

/// <summary>Injected time source (tests use <see cref="ManualFaceClock"/>).</summary>
public interface IFaceClock { double NowSeconds { get; } }

public sealed class ManualFaceClock : IFaceClock
{
    public double NowSeconds { get; set; }
    public void Advance(double seconds) => NowSeconds += seconds;
}

public sealed class SystemFaceClock : IFaceClock
{
    private readonly long _t0 = System.Diagnostics.Stopwatch.GetTimestamp();
    public double NowSeconds => System.Diagnostics.Stopwatch.GetElapsedTime(_t0).TotalSeconds;
}

/// <summary>One expression the model lacks, and what the face does instead. Shown in the avatar diagnostics, never hidden.</summary>
public sealed record FaceCapabilityGap(string Feature, string MissingPreset, string Fallback)
{
    public override string ToString() => $"{Feature}: '{MissingPreset}' missing -> {Fallback}";
}

/// <summary>Seeded PRNG (xorshift64*): identical on every runtime, so the face is reproducible in tests.</summary>
public struct FaceRandom
{
    private ulong _s;
    public FaceRandom(int seed) { _s = (ulong)(uint)seed * 0x9E3779B97F4A7C15UL + 0x1234567UL; if (_s == 0) _s = 1; for (int i = 0; i < 4; i++) NextU64(); }
    public ulong NextU64() { _s ^= _s >> 12; _s ^= _s << 25; _s ^= _s >> 27; return _s * 0x2545F4914F6CDD1DUL; }
    public double NextDouble() => (NextU64() >> 11) * (1.0 / 9007199254740992.0);
    public double Range(double a, double b) => a + (b - a) * NextDouble();
    public double Signed() => NextDouble() * 2.0 - 1.0;
}

/// <summary>What the bound model can do: which expression presets exist and how gaze reaches it.</summary>
public sealed class FaceModelCaps
{
    private readonly bool[] _has = new bool[Enum.GetValues<FaceExpression>().Length];
    private readonly bool[] _mouthOverride = new bool[Enum.GetValues<FaceExpression>().Length];

    public FaceGazeMode GazeMode { get; init; } = FaceGazeMode.Expression;

    public bool Has(FaceExpression e) => _has[(int)e];

    /// <summary>True when the preset's own shape also moves the mouth (VRM overrideMouth block/blend), so speech and the preset fight. Default true for emotion presets (conservative).</summary>
    public bool MouthOverride(FaceExpression e) => _mouthOverride[(int)e];

    public bool BlinkSplit => Has(FaceExpression.BlinkLeft) && Has(FaceExpression.BlinkRight);

    public FaceModelCaps Set(FaceExpression e, bool has) { _has[(int)e] = has; return this; }
    public FaceModelCaps SetMouthOverride(FaceExpression e, bool v) { _mouthOverride[(int)e] = v; return this; }

    /// <summary>Everything present (a full VRM 1.0 preset set, expression gaze).</summary>
    public static FaceModelCaps All(FaceGazeMode gaze = FaceGazeMode.Expression)
    {
        var c = new FaceModelCaps { GazeMode = gaze };
        foreach (var e in Enum.GetValues<FaceExpression>()) c._has[(int)e] = true;
        c.DefaultOverrides();
        return c;
    }

    /// <summary>Nothing present (bone pose only).</summary>
    public static FaceModelCaps None(FaceGazeMode gaze = FaceGazeMode.Bone) => new() { GazeMode = gaze };

    /// <summary>
    /// Builds the caps from the model's expression names: VRM 1.0 presets (aa ih ou ee oh blink blinkLeft blinkRight happy angry sad surprised
    /// relaxed neutral lookUp lookDown lookLeft lookRight) and VRM 0.x names (a i u e o blink blink_l blink_r joy sorrow fun angry neutral
    /// lookup lookdown lookleft lookright), case-insensitive.
    /// </summary>
    public static FaceModelCaps FromNames(IEnumerable<string> names, FaceGazeMode gaze)
    {
        var c = new FaceModelCaps { GazeMode = gaze };
        foreach (var n in names)
        {
            if (TryMap(n, out var e)) c._has[(int)e] = true;
        }
        c.DefaultOverrides();
        return c;
    }

    public static bool TryMap(string? name, out FaceExpression e)
    {
        e = FaceExpression.Neutral;
        if (string.IsNullOrEmpty(name)) return false;
        switch (name.Trim().ToLowerInvariant())
        {
            case "aa": case "a": e = FaceExpression.Aa; return true;
            case "ih": case "i": e = FaceExpression.Ih; return true;
            case "ou": case "u": e = FaceExpression.Ou; return true;
            case "ee": case "e": e = FaceExpression.Ee; return true;
            case "oh": case "o": e = FaceExpression.Oh; return true;
            case "blink": e = FaceExpression.Blink; return true;
            case "blinkleft": case "blink_l": e = FaceExpression.BlinkLeft; return true;
            case "blinkright": case "blink_r": e = FaceExpression.BlinkRight; return true;
            case "happy": case "joy": e = FaceExpression.Happy; return true;
            case "angry": e = FaceExpression.Angry; return true;
            case "sad": case "sorrow": e = FaceExpression.Sad; return true;
            case "surprised": e = FaceExpression.Surprised; return true;
            case "relaxed": case "fun": e = FaceExpression.Relaxed; return true;
            case "neutral": e = FaceExpression.Neutral; return true;
            case "lookup": e = FaceExpression.LookUp; return true;
            case "lookdown": e = FaceExpression.LookDown; return true;
            case "lookleft": e = FaceExpression.LookLeft; return true;
            case "lookright": e = FaceExpression.LookRight; return true;
            default: return false;
        }
    }

    private void DefaultOverrides()
    {
        foreach (var e in new[] { FaceExpression.Happy, FaceExpression.Angry, FaceExpression.Sad, FaceExpression.Surprised, FaceExpression.Relaxed })
            _mouthOverride[(int)e] = true;
    }

    /// <summary>The expressions the model lacks that the emotion / listening / gaze mapping wants, with the fallback the engine uses. Computed from the caps only.</summary>
    public IReadOnlyList<FaceCapabilityGap> Gaps()
    {
        var gaps = new List<FaceCapabilityGap>();
        void Need(string feature, FaceExpression e, string preset, string fallback)
        { if (!Has(e)) gaps.Add(new FaceCapabilityGap(feature, preset, fallback)); }
        Need("emotion happy / amused / warm", FaceExpression.Happy, "happy", "no smile shape; head pose only");
        Need("emotion concerned / apologetic", FaceExpression.Sad, "sad", "no brow/mouth shape; head lowered and gaze down only");
        Need("emotion serious", FaceExpression.Angry, "angry", "upright head, damped sway only");
        Need("emotion curious / surprised, listening brow raise", FaceExpression.Surprised, "surprised", "head lift and tilt only (no brow raise)");
        Need("emotion warm", FaceExpression.Relaxed, "relaxed", "happy only (or nothing)");
        Need("blink", FaceExpression.Blink, "blink", "eyelids do not close (no blink possible)");
        Need("lip-sync vowel aa", FaceExpression.Aa, "aa", "open mouth shape missing");
        Need("lip-sync vowel ih", FaceExpression.Ih, "ih", "vowel shape missing");
        Need("lip-sync vowel ou", FaceExpression.Ou, "ou", "vowel shape missing");
        Need("lip-sync vowel ee", FaceExpression.Ee, "ee", "vowel shape missing");
        Need("lip-sync vowel oh", FaceExpression.Oh, "oh", "vowel shape missing");
        if (GazeMode == FaceGazeMode.Expression)
        {
            Need("gaze up", FaceExpression.LookUp, "lookUp", "eyes do not look up (thinking gaze reduced to head pose)");
            Need("gaze down", FaceExpression.LookDown, "lookDown", "eyes do not look down");
            Need("gaze left", FaceExpression.LookLeft, "lookLeft", "eyes do not look left");
            Need("gaze right", FaceExpression.LookRight, "lookRight", "eyes do not look right");
        }
        return gaps;
    }
}

/// <summary>Per-frame result: expression weights (0..1) and bone pose offsets (degrees, additive to the rest pose). One instance, mutated in place (no per-frame allocation).</summary>
public sealed class FaceOutput
{
    public static readonly int ExpressionCount = Enum.GetValues<FaceExpression>().Length;

    /// <summary>Weights indexed by <see cref="FaceExpression"/>.</summary>
    public readonly float[] Weights = new float[ExpressionCount];
    public float this[FaceExpression e] => Weights[(int)e];

    // head / neck / spine offsets (degrees)
    public float HeadPitch, HeadYaw, HeadRoll;
    public float NeckPitch, NeckYaw, NeckRoll;
    public float ChestPitch, ChestRoll;
    public float SpineRoll;
    // eyes (degrees), used when the model's gaze mode is Bone; also reported in Expression mode for diagnostics
    public float LeftEyeYaw, LeftEyePitch, RightEyeYaw, RightEyePitch;
    /// <summary>Whole-body breathing lift and side sway (metres), for the root / hips.</summary>
    public float RootOffsetX, RootOffsetY;

    public LipSyncStatus LipSync;
    /// <summary>Human label of <see cref="LipSync"/> for the diagnostics line (constant strings).</summary>
    public string LipSyncLabel => LipSync switch
    {
        LipSyncStatus.Visemes => "lip-sync: visemes",
        LipSyncStatus.ApproximateEnvelope => "lip-sync: approximate (no viseme data)",
        _ => "lip-sync: idle",
    };

    /// <summary>Set while a blink is in progress.</summary>
    public bool Blinking;
    /// <summary>The SAPI viseme id currently shaping the mouth (-1 none).</summary>
    public int CurrentViseme;

    public void Clear()
    {
        Array.Clear(Weights);
        HeadPitch = HeadYaw = HeadRoll = NeckPitch = NeckYaw = NeckRoll = ChestPitch = ChestRoll = SpineRoll = 0;
        LeftEyeYaw = LeftEyePitch = RightEyeYaw = RightEyePitch = RootOffsetX = RootOffsetY = 0;
        LipSync = LipSyncStatus.None; Blinking = false; CurrentViseme = -1;
    }
}
