using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>One full pose: local transform per skeleton node (index = node index) and one weight per morph target.</summary>
public sealed class PoseBuffer
{
    public PoseBuffer(int nodeCount, int morphCount)
    {
        if (nodeCount < 0) throw new ArgumentOutOfRangeException(nameof(nodeCount));
        if (morphCount < 0) throw new ArgumentOutOfRangeException(nameof(morphCount));
        Local = new NodeTransform[nodeCount];
        MorphWeights = new float[morphCount];
        for (int i = 0; i < nodeCount; i++) Local[i] = NodeTransform.Identity;
    }

    public NodeTransform[] Local { get; }
    public float[] MorphWeights { get; }
    public int NodeCount => Local.Length;
    public int MorphCount => MorphWeights.Length;

    public void CopyFrom(PoseBuffer other)
    {
        ArgumentNullException.ThrowIfNull(other);
        if (other.NodeCount != NodeCount || other.MorphCount != MorphCount)
            throw new ArgumentException("pose buffers have different shapes", nameof(other));
        Array.Copy(other.Local, Local, Local.Length);
        Array.Copy(other.MorphWeights, MorphWeights, MorphWeights.Length);
    }

    /// <summary>Sets the local transforms from a rest pose and zeroes every morph weight.</summary>
    public void SetRest(ReadOnlySpan<NodeTransform> rest)
    {
        if (rest.Length != Local.Length) throw new ArgumentException("rest pose length differs from the node count", nameof(rest));
        rest.CopyTo(Local);
        Array.Clear(MorphWeights);
    }

    public PoseBuffer Clone()
    {
        var c = new PoseBuffer(NodeCount, MorphCount);
        c.CopyFrom(this);
        return c;
    }

    /// <summary>
    /// Pose distance: sum over nodes of translation distance + rotation angle (radians) + scale distance,
    /// plus the sum of absolute morph weight differences.
    /// </summary>
    public static float Distance(PoseBuffer a, PoseBuffer b)
    {
        ArgumentNullException.ThrowIfNull(a);
        ArgumentNullException.ThrowIfNull(b);
        if (a.NodeCount != b.NodeCount || a.MorphCount != b.MorphCount)
            throw new ArgumentException("pose buffers have different shapes");
        float d = 0f;
        for (int i = 0; i < a.NodeCount; i++)
        {
            d += Vector3.Distance(a.Local[i].Translation, b.Local[i].Translation);
            d += Vector3.Distance(a.Local[i].Scale, b.Local[i].Scale);
            d += PoseBlend.AngleBetween(a.Local[i].Rotation, b.Local[i].Rotation);
        }
        for (int m = 0; m < a.MorphCount; m++) d += MathF.Abs(a.MorphWeights[m] - b.MorphWeights[m]);
        return d;
    }
}
