namespace VAANI.Render.Vrm;

/// <summary>Which VRM specification the file follows.</summary>
public enum VrmSpecVersion
{
    /// <summary>VRM 0.x: root extension "VRM" (UniVRM 0.x). Model faces -Z in the file; the scene turns it 180 degrees about Y.</summary>
    Vrm0,
    /// <summary>VRM 1.0: root extension "VRMC_vrm". Model faces +Z in the file.</summary>
    Vrm1,
}

/// <summary>
/// VRM 1.0 humanoid bone names (VRM 0.x names are mapped on load: leftThumbProximal(0.x) -> LeftThumbMetacarpal,
/// leftThumbIntermediate(0.x) -> LeftThumbProximal, leftThumbDistal -> LeftThumbDistal; same for right).
/// </summary>
public enum VrmHumanBone
{
    Hips, Spine, Chest, UpperChest, Neck, Head, LeftEye, RightEye, Jaw,
    LeftUpperLeg, LeftLowerLeg, LeftFoot, LeftToes,
    RightUpperLeg, RightLowerLeg, RightFoot, RightToes,
    LeftShoulder, LeftUpperArm, LeftLowerArm, LeftHand,
    RightShoulder, RightUpperArm, RightLowerArm, RightHand,
    LeftThumbMetacarpal, LeftThumbProximal, LeftThumbDistal,
    LeftIndexProximal, LeftIndexIntermediate, LeftIndexDistal,
    LeftMiddleProximal, LeftMiddleIntermediate, LeftMiddleDistal,
    LeftRingProximal, LeftRingIntermediate, LeftRingDistal,
    LeftLittleProximal, LeftLittleIntermediate, LeftLittleDistal,
    RightThumbMetacarpal, RightThumbProximal, RightThumbDistal,
    RightIndexProximal, RightIndexIntermediate, RightIndexDistal,
    RightMiddleProximal, RightMiddleIntermediate, RightMiddleDistal,
    RightRingProximal, RightRingIntermediate, RightRingDistal,
    RightLittleProximal, RightLittleIntermediate, RightLittleDistal,
}

/// <summary>
/// VRM 1.0 expression presets. VRM 0.x blendShapeGroup presets map on load: a->Aa, i->Ih, u->Ou, e->Ee, o->Oh, joy->Happy,
/// angry->Angry, sorrow->Sad, fun->Relaxed, blink->Blink, blink_l->BlinkLeft, blink_r->BlinkRight, lookup/down/left/right,
/// neutral. VRM 0.x has no "surprised" preset: <see cref="ExpressionSet.Has(ExpressionPreset)"/> then reports it missing.
/// </summary>
public enum ExpressionPreset
{
    Happy, Angry, Sad, Relaxed, Surprised,
    Aa, Ih, Ou, Ee, Oh,
    Blink, BlinkLeft, BlinkRight,
    LookUp, LookDown, LookLeft, LookRight,
    Neutral,
}

/// <summary>VRM 1.0 override* semantics (VRM 0.x has none: every 0.x expression is <see cref="None"/>).</summary>
public enum ExpressionOverride
{
    /// <summary>No effect on the target group.</summary>
    None,
    /// <summary>The target group's weights become 0 while this expression's (effective) weight is greater than 0.</summary>
    Block,
    /// <summary>The target group's weights are multiplied by (1 - this expression's effective weight).</summary>
    Blend,
}

/// <summary>How gaze is shown (VRM lookAt.type).</summary>
public enum VrmLookAtType
{
    /// <summary>Eye BONES (leftEye / rightEye) are rotated by yaw/pitch through the range maps (degrees).</summary>
    Bone,
    /// <summary>lookUp/lookDown/lookLeft/lookRight expressions are weighted through the range maps (0..1).</summary>
    Expression,
}

/// <summary>Shape of a spring-bone collider.</summary>
public enum VrmColliderShape { Sphere, Capsule }

/// <summary>VRMC_node_constraint kinds.</summary>
public enum VrmConstraintKind { Roll, Aim, Rotation }

/// <summary>Roll axis of a roll constraint.</summary>
public enum VrmRollAxis { X, Y, Z }

/// <summary>Aim axis of an aim constraint.</summary>
public enum VrmAimAxis { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ }
