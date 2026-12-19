using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>
/// Converts model-space rotation offsets (model axes: +X avatar's left, +Y up, +Z facing direction) into
/// local-rotation edits, using the parent chain's REST world rotation. Row-vector convention:
/// world = local * parentWorld, so a model-space rotation D about the bone's pivot is
/// R' = R * P * D * P^-1 where P is the parent's rest world rotation.
/// </summary>
public sealed class RigSpace
{
    private readonly int[] _parents;
    private readonly Quaternion[] _parentRestWorld;
    private readonly Quaternion[] _parentRestWorldInverse;

    public RigSpace(IReadOnlyList<int> parentIndices, ReadOnlySpan<NodeTransform> restLocal, IReadOnlyList<int> topologicalOrder)
    {
        ArgumentNullException.ThrowIfNull(parentIndices);
        ArgumentNullException.ThrowIfNull(topologicalOrder);
        int n = parentIndices.Count;
        if (restLocal.Length != n) throw new ArgumentException("rest pose length differs from the node count", nameof(restLocal));
        if (topologicalOrder.Count != n) throw new ArgumentException("topological order length differs from the node count", nameof(topologicalOrder));
        _parents = parentIndices.ToArray();
        var world = new Quaternion[n];
        var visited = new bool[n];
        foreach (var i in topologicalOrder)
        {
            int p = _parents[i];
            if (p >= 0 && !visited[p]) throw new ArgumentException("topological order lists a child before its parent", nameof(topologicalOrder));
            var parentWorld = p >= 0 ? world[p] : Quaternion.Identity;
            world[i] = Quaternion.Normalize(Quaternion.Concatenate(restLocal[i].Rotation, parentWorld));
            visited[i] = true;
        }
        _parentRestWorld = new Quaternion[n];
        _parentRestWorldInverse = new Quaternion[n];
        for (int i = 0; i < n; i++)
        {
            int p = _parents[i];
            _parentRestWorld[i] = p >= 0 ? world[p] : Quaternion.Identity;
            _parentRestWorldInverse[i] = Quaternion.Inverse(_parentRestWorld[i]);
        }
    }

    public static RigSpace FromSkeleton(AvatarSkeleton skeleton)
    {
        ArgumentNullException.ThrowIfNull(skeleton);
        var parents = new int[skeleton.Nodes.Count];
        for (int i = 0; i < parents.Length; i++) parents[i] = skeleton.Nodes[i].ParentIndex;
        return new RigSpace(parents, skeleton.CreateRestPose(), skeleton.TopologicalOrder);
    }

    public int NodeCount => _parents.Length;

    /// <summary>Applies a model-space rotation (scaled by weight via slerp from identity) to one node's local rotation.</summary>
    public void AddModelRotation(Span<NodeTransform> local, int node, Quaternion modelDelta, float weight = 1f)
    {
        if (node < 0) return;
        if (node >= local.Length) throw new ArgumentOutOfRangeException(nameof(node));
        var d = PoseBlend.Partial(modelDelta, weight);
        if (d.IsIdentity) return;
        var p = _parentRestWorld[node];
        var localDelta = Quaternion.Concatenate(Quaternion.Concatenate(p, d), _parentRestWorldInverse[node]);
        var t = local[node];
        local[node] = t with { Rotation = Quaternion.Normalize(Quaternion.Concatenate(t.Rotation, localDelta)) };
    }

    /// <summary>Model-space rotation from Euler degrees (pitch about X: + = look down; yaw about Y: + = turn toward +X; roll about Z).</summary>
    public void AddModelEuler(Span<NodeTransform> local, int node, float pitchDeg, float yawDeg, float rollDeg, float weight = 1f)
    {
        if (node < 0) return;
        if (pitchDeg == 0f && yawDeg == 0f && rollDeg == 0f) return;
        AddModelRotation(local, node, PoseBlend.FromEulerDegrees(pitchDeg, yawDeg, rollDeg), weight);
    }
}
