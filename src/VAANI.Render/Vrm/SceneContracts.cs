using System.Numerics;
using VAANI.Avatar;
using VAANI.Render.Model;

namespace VAANI.Render.Vrm;

/// <summary>
/// Per-frame WRITABLE pose of a VRM avatar (written by the face engine / pose drivers, read by <see cref="IAvatarScene.Update"/>).
/// Values persist until changed; <see cref="Reset"/> returns everything to rest. All setters are allocation-free; NaN/Inf inputs
/// throw <see cref="ArgumentException"/> (never silently ignored). Not thread-safe: write on the render thread (from a driver).
/// <para>Frames: rotation offsets and <see cref="RootOffset"/> are in the canonical AVATAR frame (= scene space at rest):
/// +Z = the avatar's forward (toward the default camera), +Y up, +X = the avatar's own LEFT. A bone offset O is applied as
/// local' = restLocal * (P * O * P^-1) with P the parent's REST world rotation, i.e. "rotate the bone by O in avatar axes
/// at rest", carried along by parent motion (UniVRM normalized-pose semantics). Example: head pitch down 5 deg =
/// Quaternion.CreateFromAxisAngle(Vector3.UnitX, +5 deg in radians) (rotation about +X turns +Z toward -Y).</para>
/// </summary>
public interface IAvatarPose
{
    ExpressionSet Expressions { get; }

    /// <summary>Raw expression weight 0..1 (clamped) by <see cref="ExpressionSet"/> index. isBinary/override rules are applied by the scene.</summary>
    void SetExpressionWeight(int expressionIndex, float weight);
    /// <summary>Returns false (and changes nothing) when the model lacks the preset.</summary>
    bool SetExpressionWeight(ExpressionPreset preset, float weight);
    /// <summary>By canonical/custom name (case-insensitive). Returns false when the model lacks it.</summary>
    bool SetExpressionWeight(string name, float weight);
    float GetExpressionWeight(int expressionIndex);
    /// <summary>All expression weights to 0.</summary>
    void ClearExpressions();

    /// <summary>Whether the model maps this humanoid bone.</summary>
    bool HasBone(VrmHumanBone bone);
    /// <summary>Rotation offset in avatar axes (see type remarks). Returns false when the model lacks the bone.</summary>
    bool SetBoneRotationOffset(VrmHumanBone bone, Quaternion offset);
    Quaternion GetBoneRotationOffset(VrmHumanBone bone);
    /// <summary>All bone offsets to identity.</summary>
    void ClearBoneOffsets();

    /// <summary>
    /// Gaze in degrees relative to the head's forward: yaw &gt; 0 = the avatar looks to its own left (viewer's right), pitch &gt; 0 = up.
    /// Applied through the model's lookAt (eye BONES for type Bone, lookUp/Down/Left/Right expressions for type Expression)
    /// with the model's range maps. Clamped to +-90.
    /// </summary>
    float GazeYawDegrees { get; set; }
    float GazePitchDegrees { get; set; }

    /// <summary>Translation of the whole avatar in avatar axes (metres), e.g. breathing bob / sway. Default zero.</summary>
    Vector3 RootOffset { get; set; }

    /// <summary>Expressions 0, offsets identity, gaze 0, root offset 0.</summary>
    void Reset();
}

/// <summary>Writes the pose each frame (AV-b face engine adapter). Called by <see cref="IAvatarScene.Update"/> in registration order.</summary>
public interface IAvatarPoseDriver
{
    /// <summary><paramref name="deltaSeconds"/> &gt;= 0 (already clamped by the scene to at most 0.25 s).</summary>
    void Drive(double deltaSeconds, IAvatarPose pose);
}

/// <summary>
/// Optional: a pose driver that also implements this receives the renderer's controller events (presence, legacy emotion,
/// legacy visemes, halt, look-at) forwarded by <see cref="AvatarRenderer"/> in VRM mode.
/// </summary>
public interface IAvatarEventSink
{
    void OnPresence(AvatarPresenceState presence);
    void OnEmotion(AvatarEmotion emotion);
    void OnViseme(AvatarVisemeFrame frame);
    void OnHaltLipSync();
    /// <summary>Normalised view-space look-at target, each axis -1..1 (same as IAvatarRenderer.SetLookAt).</summary>
    void OnLookAt(float x, float y);
}

/// <summary>
/// Node transform access for post-pose solvers (AV-c spring bones / node constraints). All matrices are SCENE space,
/// row-vector convention (world = local * parentWorld). Allocation-free.
/// </summary>
public interface IAvatarNodeAccess
{
    int NodeCount { get; }
    int ParentOf(int node);
    /// <summary>Current local transform (rest TRS with this frame's pose applied).</summary>
    NodeTransform GetLocal(int node);
    NodeTransform GetRestLocal(int node);
    /// <summary>Sets the local rotation of a node for this frame. World matrices of the node's subtree become stale until
    /// <see cref="UpdateWorld"/> is called for it.</summary>
    void SetLocalRotation(int node, Quaternion rotation);
    /// <summary>Scene-space world matrix (valid for every node whose ancestors have not been changed since the last UpdateWorld).</summary>
    Matrix4x4 GetWorld(int node);
    /// <summary>Scene-space world matrix of the node at rest (bind pose, with the VRM 0.x turn applied).</summary>
    Matrix4x4 GetRestWorld(int node);
    /// <summary>Recomputes the world matrices of <paramref name="node"/> and all its descendants.</summary>
    void UpdateWorld(int node);
    /// <summary>Scene time of this frame (seconds since load).</summary>
    double TimeSeconds { get; }
}

/// <summary>Post-pose node solver (spring bones, constraints). Runs after the pose is applied and before skinning palettes.</summary>
public interface IAvatarNodeSolver
{
    string Name { get; }
    /// <summary><paramref name="deltaSeconds"/> is the real frame delta (clamped to 0.25 s by the scene); sub-stepping is the solver's job.</summary>
    void Solve(double deltaSeconds, IAvatarNodeAccess nodes);
    /// <summary>Forget simulation state and settle at the current pose (load, teleport, pose reset).</summary>
    void Reset(IAvatarNodeAccess nodes);
}

/// <summary>Scene-space reference points at REST (for cameras / effects). Missing points are null, never guessed.</summary>
public sealed record AvatarAnchors(
    Vector3 BoundsMin,
    Vector3 BoundsMax,
    Vector3? Hips,
    Vector3? Neck,
    Vector3? Head,
    Vector3? LeftEye,
    Vector3? RightEye,
    /// <summary>Head bone position + lookAt.offsetFromHeadBone (the VRM eye-gaze origin), null without a head bone.</summary>
    Vector3? LookAtOrigin,
    /// <summary>Highest scene Y of vertices skinned mainly to the head subtree (top of hair).</summary>
    float? HeadTopY,
    /// <summary>Lowest Y of all vertices (floor contact).</summary>
    float FeetY,
    /// <summary>Centre of the region moved by the mouth expressions aa/ih/ou/ee/oh (rest positions of the morphed vertices), null when none.</summary>
    Vector3? MouthCenter);

/// <summary>
/// One draw of the avatar (one glTF primitive). CPU view for render pipelines; the GPU buffers are in <see cref="VrmGpuScene"/>
/// at the same index. <see cref="Palette"/> and <see cref="MorphWeights"/> are this frame's values (valid until the next Update).
/// </summary>
public interface IAvatarDraw
{
    int Index { get; }
    VrmPrimitive Primitive { get; }
    AvatarMaterialTag Tag { get; }
    VrmMaterial? Material { get; }
    int SkinIndex { get; }
    /// <summary>Skinning palette of this draw's skin (scene space).</summary>
    ReadOnlySpan<Matrix4x4> Palette { get; }
    /// <summary>Final morph weights of this draw's mesh (after expression binds, isBinary, overrides), length = mesh target count.</summary>
    ReadOnlySpan<float> MorphWeights { get; }
}

/// <summary>
/// A loaded, animatable VRM avatar (CPU side). Order of <see cref="Update"/>: pose drivers -&gt; expression evaluation (isBinary,
/// override*, lookAt expressions) -&gt; bone offsets + bone gaze -&gt; world matrices -&gt; node solvers (in registration order)
/// -&gt; skin palettes. Allocation-free per frame once constructed. Not thread-safe (render thread).
/// </summary>
public interface IAvatarScene
{
    VrmModel Model { get; }
    IAvatarPose Pose { get; }
    double TimeSeconds { get; }
    long FrameIndex { get; }
    IReadOnlyList<IAvatarDraw> Draws { get; }
    AvatarAnchors Anchors { get; }
    IAvatarNodeAccess Nodes { get; }
    /// <summary>Effective expression weights after isBinary and override rules (index = ExpressionSet index), of the last Update.</summary>
    ReadOnlySpan<float> EffectiveExpressionWeights { get; }
    IReadOnlyList<IAvatarPoseDriver> PoseDrivers { get; }
    IReadOnlyList<IAvatarNodeSolver> NodeSolvers { get; }
    void AddPoseDriver(IAvatarPoseDriver driver);
    bool RemovePoseDriver(IAvatarPoseDriver driver);
    void AddNodeSolver(IAvatarNodeSolver solver);
    bool RemoveNodeSolver(IAvatarNodeSolver solver);
    /// <summary>Advances time and evaluates the frame. Negative/NaN delta throws; delta is clamped to 0.25 s.</summary>
    void Update(double deltaSeconds);
}
