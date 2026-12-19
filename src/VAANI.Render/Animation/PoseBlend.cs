using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>Pure pose math: lerp translation/scale, slerp rotation, additive rotation layers.</summary>
public static class PoseBlend
{
    /// <summary>Blends two node transforms (t clamped to 0..1).</summary>
    public static NodeTransform Blend(in NodeTransform a, in NodeTransform b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        return new NodeTransform(
            Vector3.Lerp(a.Translation, b.Translation, t),
            Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, t)),
            Vector3.Lerp(a.Scale, b.Scale, t));
    }

    /// <summary>dst = blend(a, b, t) for every node and morph weight. dst may alias a or b.</summary>
    public static void Blend(PoseBuffer a, PoseBuffer b, float t, PoseBuffer dst)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        ArgumentNullException.ThrowIfNull(dst);
        if (a.NodeCount != b.NodeCount || a.NodeCount != dst.NodeCount || a.MorphCount != b.MorphCount || a.MorphCount != dst.MorphCount)
            throw new ArgumentException("pose buffers have different shapes");
        t = Math.Clamp(t, 0f, 1f);
        for (int i = 0; i < a.NodeCount; i++) dst.Local[i] = Blend(a.Local[i], b.Local[i], t);
        for (int m = 0; m < a.MorphCount; m++) dst.MorphWeights[m] = a.MorphWeights[m] + (b.MorphWeights[m] - a.MorphWeights[m]) * t;
    }

    /// <summary>
    /// Adds a rotation expressed in the node's own local frame: R' = (identity slerp delta by weight) applied before R
    /// (row-vector convention: M(R') = M(partialDelta) * M(R)).
    /// </summary>
    public static void AddLocalRotation(Span<NodeTransform> local, int node, Quaternion delta, float weight)
    {
        if ((uint)node >= (uint)local.Length) throw new ArgumentOutOfRangeException(nameof(node));
        var d = Partial(delta, weight);
        var t = local[node];
        local[node] = t with { Rotation = Quaternion.Normalize(Quaternion.Concatenate(d, t.Rotation)) };
    }

    /// <summary>Identity slerped toward delta by weight (weight clamped to 0..1).</summary>
    public static Quaternion Partial(Quaternion delta, float weight)
    {
        weight = Math.Clamp(weight, 0f, 1f);
        if (weight >= 1f) return Quaternion.Normalize(delta);
        if (weight <= 0f) return Quaternion.Identity;
        return Quaternion.Normalize(Quaternion.Slerp(Quaternion.Identity, delta, weight));
    }

    /// <summary>Angle in radians between two rotations (0..pi).</summary>
    public static float AngleBetween(Quaternion a, Quaternion b)
    {
        // Numerically stable (acos of a dot near 1 is not): rotation angle = 4 * atan2(|a - b|, |a + b|)
        // with b sign-flipped onto a's hemisphere. Identical inputs give exactly 0.
        a = Quaternion.Normalize(a);
        b = Quaternion.Normalize(b);
        if (Quaternion.Dot(a, b) < 0f) b = Quaternion.Negate(b);
        float diff = (a - b).Length();
        float sum = (a + b).Length();
        return 4f * MathF.Atan2(diff, sum);
    }

    /// <summary>Rotation from Euler angles in DEGREES about model X (pitch), Y (yaw), Z (roll), applied X then Y then Z.</summary>
    public static Quaternion FromEulerDegrees(float pitchX, float yawY, float rollZ)
    {
        const float d2r = MathF.PI / 180f;
        var qx = Quaternion.CreateFromAxisAngle(Vector3.UnitX, pitchX * d2r);
        var qy = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yawY * d2r);
        var qz = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, rollZ * d2r);
        return Quaternion.Normalize(Quaternion.Concatenate(Quaternion.Concatenate(qx, qy), qz));
    }
}
