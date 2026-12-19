using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Device;
using VAANI.Render.Vrm;

namespace VAANI.Render;

public enum DeviceKind { Hardware, Warp }

public enum LipSyncMode
{
    /// <summary>The asset has neither a jaw bone nor viseme morph targets: visemes do not move the face.</summary>
    None,
    /// <summary>Jaw bone only: a jaw-flap driven by viseme weight. NOT real per-viseme lip-sync.</summary>
    JawBone,
    /// <summary>Viseme morph targets present: per-viseme mouth shapes.</summary>
    MorphVisemes
}

public sealed record AvatarCapabilities(
    bool HasMorphTargets,
    int MorphTargetCount,
    bool HasJawBone,
    bool HasEyelidBones,
    bool HasExpressionBones,
    int AnimationClipCount,
    int JointCount,
    LipSyncMode LipSync,
    bool CanBlink,
    string Label);

public interface IAvatarRenderer : IDisposable
{
    bool IsInitialized { get; }
    DeviceKind DeviceKind { get; }
    string AdapterName { get; }
    AvatarCapabilities Capabilities { get; }
    int Width { get; }
    int Height { get; }
    AvatarPresenceState Presence { get; }
    void SetPresence(AvatarPresenceState presence);
    /// <summary>Gaze / head look-at target in normalised view space, each axis -1..1.</summary>
    void SetLookAt(float x, float y);
    void Initialize(string modelPath, int width, int height);
    void Update(double deltaSeconds);
    void RenderToTexture();
    /// <summary>Tightly packed BGRA8 (Width*4 bytes per row, top row first) of the last RenderToTexture.</summary>
    byte[] ReadbackBgra();
    void Resize(int width, int height);
    /// <summary>D3D objects created by this renderer and not yet released (leak check).</summary>
    int LiveGpuResourceCount { get; }
}

/// <summary>What the camera shows: the whole figure (presence panel, portrait), knees-up (wide/short stage) or head-and-shoulders (chat view).
/// New members are appended so the stored integer values of FullBody (0) and Bust (1) never change.</summary>
public enum AvatarFraming
{
    FullBody,
    Bust,
    /// <summary>Three-quarter: top of the hair down to about the knees (the figure reads larger on a wide or short stage).</summary>
    ThreeQuarter,
}

/// <summary>Which avatar format <see cref="AvatarRenderer"/> loaded.</summary>
public enum AvatarModelKind
{
    /// <summary>Not initialised.</summary>
    None,
    /// <summary>Plain glTF/GLB (the built-in clay bust) through the original animator path.</summary>
    Gltf,
    /// <summary>VRM 0.x / 1.0 through <see cref="VrmScene"/>.</summary>
    Vrm,
}

/// <summary>
/// Everything a render pipeline needs for one frame (VRM mode). Camera matrices are the renderer's default framing
/// (<see cref="AvatarFraming"/>); a pipeline may compute its own camera from <see cref="IAvatarScene.Anchors"/> instead.
/// The pipeline renders into <see cref="Target"/> (bound/cleared by the pipeline itself; BGRA8 straight alpha, depth D32).
/// </summary>
public readonly struct AvatarFrameContext
{
    public required D3DDevice Device { get; init; }
    public required OffscreenTarget Target { get; init; }
    public required IAvatarScene Scene { get; init; }
    public required VrmGpuScene Gpu { get; init; }
    public required Matrix4x4 View { get; init; }
    public required Matrix4x4 Projection { get; init; }
    public required Vector3 CameraPosition { get; init; }
    public required AvatarFraming Framing { get; init; }
    public required AvatarPresenceState Presence { get; init; }
    public required double TimeSeconds { get; init; }
    public required double DeltaSeconds { get; init; }
}

/// <summary>
/// A frame renderer for VRM mode (AV-c's hologram implements this). Created by <see cref="AvatarRendererOptions.PipelineFactory"/>
/// once per renderer on the render thread, disposed with the renderer. Must not allocate per frame.
/// </summary>
public interface IAvatarRenderPipeline : IDisposable
{
    string Name { get; }
    void Render(in AvatarFrameContext frame);
    /// <summary>The target was resized (recreate size-dependent intermediates).</summary>
    void Resize(int width, int height);
}

/// <summary>Optional wiring for <see cref="AvatarRenderer"/> (VRM mode only; the clay glTF path ignores these).</summary>
public sealed record AvatarRendererOptions
{
    public DevicePreference Device { get; init; } = DevicePreference.Auto;
    /// <summary>Creates the frame renderer. Null: the built-in lit VRM pass (<see cref="VrmLitPipeline"/>, non-hologram).</summary>
    public Func<D3DDevice, IAvatarRenderPipeline>? PipelineFactory { get; init; }
    /// <summary>Creates the face/pose driver for the loaded scene. If the driver implements <see cref="IAvatarEventSink"/> the
    /// renderer forwards SetPresence/SetEmotion/PushViseme/HaltLipSyncImmediate/SetLookAt to it. Null: no driver (the face stays
    /// at rest and <see cref="AvatarCapabilities.Label"/> says so).</summary>
    public Func<IAvatarScene, IAvatarPoseDriver>? PoseDriverFactory { get; init; }
    /// <summary>Creates node solvers (spring bones, constraints) for the loaded scene, run in list order. The renderer owns the
    /// created driver and solvers: those implementing IDisposable are disposed with the renderer.</summary>
    public Func<IAvatarScene, IReadOnlyList<IAvatarNodeSolver>>? NodeSolverFactory { get; init; }
    public AvatarFraming Framing { get; init; } = AvatarFraming.FullBody;
    /// <summary>Static relaxed stance: upper arms lowered this many degrees from the VRM T-pose (0 keeps the T-pose). 0..90.</summary>
    public float RelaxedArmsDegrees { get; init; } = 70f;
    public VrmLoadLimits Limits { get; init; } = VrmLoadLimits.Default;
}
