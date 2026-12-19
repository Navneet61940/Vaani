using System.Numerics;

namespace VAANI.Render.Vrm;

/// <summary>Humanoid bone -> glTF node index map (only bones the file defines).</summary>
public sealed class VrmHumanoid
{
    private readonly int[] _nodes;

    public VrmHumanoid(IReadOnlyDictionary<VrmHumanBone, int> bones)
    {
        ArgumentNullException.ThrowIfNull(bones);
        _nodes = new int[Enum.GetValues<VrmHumanBone>().Length];
        Array.Fill(_nodes, -1);
        foreach (var (b, n) in bones) _nodes[(int)b] = n;
        Bones = bones;
    }

    public IReadOnlyDictionary<VrmHumanBone, int> Bones { get; }
    /// <summary>glTF node of the bone, -1 when the model does not define it.</summary>
    public int NodeOf(VrmHumanBone bone) => (uint)bone < (uint)_nodes.Length ? _nodes[(int)bone] : -1;
    public bool Has(VrmHumanBone bone) => NodeOf(bone) >= 0;
}

/// <summary>VRM lookAt range map: output = min(|input|, InputMaxValue) / InputMaxValue * OutputScale.
/// For <see cref="VrmLookAtType.Bone"/> the output is degrees, for <see cref="VrmLookAtType.Expression"/> a weight 0..1.</summary>
public readonly record struct VrmRangeMap(float InputMaxValue, float OutputScale)
{
    public float Map(float inputDegrees)
    {
        float a = MathF.Abs(inputDegrees);
        if (!(InputMaxValue > 0f)) return 0f;
        return MathF.Min(a, InputMaxValue) / InputMaxValue * OutputScale;
    }
}

/// <summary>
/// lookAt settings. Gaze convention used by <see cref="IAvatarPose.GazeYawDegrees"/>: yaw &gt; 0 = the avatar looks to ITS OWN
/// LEFT (viewer's right), pitch &gt; 0 = looks up. Bone type: yaw&gt;0 rotates the left eye by HorizontalOuter and the right eye by
/// HorizontalInner (and mirrored for yaw&lt;0); pitch up uses VerticalUp, down VerticalDown. Expression type: lookLeft/lookRight/
/// lookUp/lookDown weights = range-mapped values (0..1). VRM 0.x: degreeMap curves are reduced to their xRange/yRange
/// (InputMaxValue/OutputScale); the curve shape is not evaluated (linear), reported in <see cref="VrmModel.Notes"/>.
/// </summary>
public sealed record VrmLookAt(
    VrmLookAtType Type,
    Vector3 OffsetFromHeadBone,
    VrmRangeMap HorizontalInner,
    VrmRangeMap HorizontalOuter,
    VrmRangeMap VerticalDown,
    VrmRangeMap VerticalUp)
{
    /// <summary>VRM 1.0 defaults (inputMax 90, outputScale 10 deg for bone / 1 for expression).</summary>
    public static VrmLookAt Default(VrmLookAtType type)
    {
        float s = type == VrmLookAtType.Bone ? 10f : 1f;
        var m = new VrmRangeMap(90f, s);
        return new VrmLookAt(type, Vector3.Zero, m, m, m, m);
    }
}

/// <summary>Spring-bone collider. <see cref="Offset"/> / <see cref="Tail"/> are in the collider node's local space (metres).</summary>
public sealed record VrmCollider(int Node, VrmColliderShape Shape, Vector3 Offset, float Radius, Vector3 Tail);

/// <summary>Named set of collider indices (into <see cref="VrmSpringBoneData.Colliders"/>).</summary>
public sealed record VrmColliderGroup(string Name, IReadOnlyList<int> Colliders);

/// <summary>
/// One spring joint. <see cref="GravityDir"/> is in SCENE space (the space of <see cref="IAvatarNodeAccess.GetWorld"/>);
/// VRM 0.x vectors are converted (see <see cref="VrmSpringBoneData.Vrm0ConversionNote"/>).
/// </summary>
public sealed record VrmSpringJoint(int Node, float HitRadius, float Stiffness, float GravityPower, Vector3 GravityDir, float DragForce);

/// <summary>
/// One spring chain. Invariant (VRM 1.0): Joints[n] is an ancestor of Joints[n+1] (validated on load). In VRM 1.0 the last joint
/// is only the tail of the previous one. <see cref="VirtualTailLength"/> &gt; 0 (VRM 0.x leaf chains, 0.07 m) means: the last
/// joint is ALSO simulated, with a virtual tail of that length along its parent-&gt;joint direction (UniVRM 0.x behaviour).
/// <see cref="Center"/>: node index of the center space, -1 = world.
/// </summary>
public sealed record VrmSpring(string Name, IReadOnlyList<VrmSpringJoint> Joints, IReadOnlyList<int> ColliderGroups, int Center, float VirtualTailLength);

/// <summary>Spring-bone data for the physics solver (AV-c). Empty lists when the model has no springs.</summary>
public sealed record VrmSpringBoneData(
    IReadOnlyList<VrmCollider> Colliders,
    IReadOnlyList<VrmColliderGroup> ColliderGroups,
    IReadOnlyList<VrmSpring> Springs,
    VrmSpecVersion Source)
{
    public static VrmSpringBoneData Empty(VrmSpecVersion source) =>
        new(Array.Empty<VrmCollider>(), Array.Empty<VrmColliderGroup>(), Array.Empty<VrmSpring>(), source);

    /// <summary>How VRM 0.x secondaryAnimation vectors were converted into glTF/scene space.</summary>
    public const string Vrm0ConversionNote =
        "VRM 0.x secondaryAnimation stores collider offsets and gravityDir in Unity (left-handed) axes; the loader negates Z " +
        "(UniVRM 0.x ReverseZ export convention, as three-vrm does on import) to reach glTF node space, then gravityDir is " +
        "rotated into scene space with the 180-degree VRM 0.x facing turn. 0.x boneGroups are trees: each tree is split into " +
        "ancestor-ordered chains (first child first); leaf joints get VirtualTailLength 0.07 m.";
}

/// <summary>
/// One VRMC_node_constraint (VRM 1.0 only; VRM 0.x has none). <see cref="Node"/> is the constrained node, <see cref="Source"/>
/// the source node, <see cref="Weight"/> 0..1. RollAxis is set for Roll, AimAxis for Aim.
/// </summary>
public sealed record VrmNodeConstraint(int Node, VrmConstraintKind Kind, int Source, float Weight, VrmRollAxis? RollAxis, VrmAimAxis? AimAxis);
