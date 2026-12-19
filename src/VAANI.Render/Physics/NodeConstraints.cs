using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Physics;

/// <summary>VRMC_node_constraint 1.0 constraint kinds.</summary>
public enum NodeConstraintKind
{
    Rotation,
    Roll,
    Aim,
}

/// <summary>Roll axis (roll constraint) in the destination's rest local space.</summary>
public enum ConstraintRollAxis { X, Y, Z }

/// <summary>Aim axis (aim constraint) in the destination's rest local space.</summary>
public enum ConstraintAimAxis { PositiveX, NegativeX, PositiveY, NegativeY, PositiveZ, NegativeZ }

/// <summary>One VRMC_node_constraint entry on node <see cref="Destination"/> driven by <see cref="Source"/>, weight 0..1.</summary>
public sealed record NodeConstraintSpec(int Destination, NodeConstraintKind Kind, int Source, float Weight,
    ConstraintRollAxis RollAxis = ConstraintRollAxis.X, ConstraintAimAxis AimAxis = ConstraintAimAxis.PositiveX);

/// <summary>
/// Applies VRMC_node_constraint 1.0 (rotation, roll, aim) to a local pose, following the spec's formulas:
/// <list type="bullet">
/// <item>rotation: <c>dst = slerp(dstRest, dstRest * (srcRest^-1 * src), weight)</c></item>
/// <item>roll: the source's rest-relative delta, expressed in the destination's rest frame, reduced to its twist about the roll axis</item>
/// <item>aim: the destination's aim axis (rest, in world) turned toward the source's world position</item>
/// </list>
/// Constraints are evaluated in dependency order (a constraint whose source is another constraint's destination runs after it).
/// Cyclic constraint graphs are rejected at construction (spec: must not be applied). Allocation-free <see cref="Apply"/>.
/// </summary>
public sealed class NodeConstraintSolver
{
    private readonly int[] _parents;
    private readonly Matrix4x4 _root;
    private readonly NodeTransform[] _rest;
    private readonly NodeConstraintSpec[] _ordered;
    private readonly int[] _topo;
    private readonly Matrix4x4[] _world;

    /// <param name="rootTransform">World transform above the root nodes; identity by default.</param>
    public NodeConstraintSolver(ReadOnlySpan<int> parents, ReadOnlySpan<NodeTransform> restLocal, IReadOnlyList<NodeConstraintSpec> constraints, Matrix4x4? rootTransform = null)
    {
        _root = rootTransform ?? Matrix4x4.Identity;
        ArgumentNullException.ThrowIfNull(constraints);
        int n = parents.Length;
        if (restLocal.Length != n) throw new ArgumentException("restLocal and parents differ in length", nameof(restLocal));
        _parents = parents.ToArray();
        _rest = restLocal.ToArray();
        _topo = SpringBoneSystem.TopologicalOrder(_parents);
        _world = new Matrix4x4[n];

        var list = new List<NodeConstraintSpec>();
        var dstSeen = new HashSet<int>();
        foreach (var c in constraints)
        {
            if (c is null) throw new SpringBoneSetupException("null node constraint");
            if (c.Destination < 0 || c.Destination >= n || c.Source < 0 || c.Source >= n)
                throw new SpringBoneSetupException($"node constraint {c.Destination} <- {c.Source}: node index out of range");
            if (c.Destination == c.Source) throw new SpringBoneSetupException($"node constraint on node {c.Destination} uses itself as source");
            if (!float.IsFinite(c.Weight)) throw new SpringBoneSetupException($"node constraint on node {c.Destination} has a non-finite weight");
            if (!dstSeen.Add(c.Destination)) throw new SpringBoneSetupException($"node {c.Destination} has more than one constraint (spec: one per node)");
            list.Add(c);
        }

        // dependency order: Kahn over "source is destination of another constraint"
        var byDst = new Dictionary<int, NodeConstraintSpec>();
        foreach (var c in list) byDst[c.Destination] = c;
        var ordered = new List<NodeConstraintSpec>(list.Count);
        var state = new Dictionary<int, int>(); // 0 new, 1 visiting, 2 done
        foreach (var c in list) Visit(c.Destination);
        _ordered = ordered.ToArray();

        void Visit(int dst)
        {
            state.TryGetValue(dst, out int st);
            if (st == 2) return;
            if (st == 1) throw new SpringBoneSetupException($"node constraints form a cycle through node {dst}");
            state[dst] = 1;
            var c = byDst[dst];
            if (byDst.ContainsKey(c.Source)) Visit(c.Source);
            // an ancestor of the source that is itself constrained must run first too (it moves the source in world)
            int p = _parents[c.Source];
            while (p >= 0) { if (byDst.ContainsKey(p) && p != dst) Visit(p); p = _parents[p]; }
            state[dst] = 2;
            ordered.Add(c);
        }
    }

    public int Count => _ordered.Length;

    /// <summary>Applies every constraint to <paramref name="localPose"/> in place.</summary>
    public void Apply(Span<NodeTransform> localPose)
    {
        int n = _parents.Length;
        if (localPose.Length < n) throw new ArgumentException($"localPose has {localPose.Length} entries, need {n}", nameof(localPose));
        bool worldValid = false;
        for (int k = 0; k < _ordered.Length; k++)
        {
            var c = _ordered[k];
            float w = Math.Clamp(c.Weight, 0f, 1f);
            var dstRest = Quaternion.Normalize(_rest[c.Destination].Rotation);
            var srcRest = Quaternion.Normalize(_rest[c.Source].Rotation);
            var src = Quaternion.Normalize(localPose[c.Source].Rotation);
            Quaternion result;
            switch (c.Kind)
            {
                case NodeConstraintKind.Rotation:
                {
                    var delta = Quaternion.Inverse(srcRest) * src;
                    result = Quaternion.Slerp(dstRest, dstRest * delta, w);
                    break;
                }
                case NodeConstraintKind.Roll:
                {
                    var delta = Quaternion.Inverse(srcRest) * src;
                    var deltaInParent = srcRest * delta * Quaternion.Inverse(srcRest);
                    var deltaInDst = Quaternion.Inverse(dstRest) * deltaInParent * dstRest;
                    var axis = c.RollAxis switch { ConstraintRollAxis.X => Vector3.UnitX, ConstraintRollAxis.Y => Vector3.UnitY, _ => Vector3.UnitZ };
                    var to = Vector3.Transform(axis, deltaInDst);
                    var fromTo = SpringBoneSystem.FromTo(axis, to);
                    var dst = dstRest * Quaternion.Inverse(fromTo) * deltaInDst;
                    result = Quaternion.Slerp(dstRest, dst, w);
                    break;
                }
                default: // Aim
                {
                    if (!worldValid) { ComputeWorld(localPose); worldValid = true; }
                    int dp = _parents[c.Destination];
                    var parentWorld = dp < 0 ? _root : _world[dp];
                    var parentWorldRot = SpringBoneSystem.RotationOf(parentWorld);
                    // destination world position with its rest rotation (position does not depend on its own rotation)
                    var dstLocal = localPose[c.Destination] with { Rotation = dstRest };
                    var dstWorld = dstLocal.ToMatrix() * parentWorld;
                    var axis = c.AimAxis switch
                    {
                        ConstraintAimAxis.PositiveX => Vector3.UnitX, ConstraintAimAxis.NegativeX => -Vector3.UnitX,
                        ConstraintAimAxis.PositiveY => Vector3.UnitY, ConstraintAimAxis.NegativeY => -Vector3.UnitY,
                        ConstraintAimAxis.PositiveZ => Vector3.UnitZ, _ => -Vector3.UnitZ,
                    };
                    var fromVec = Vector3.Transform(axis, parentWorldRot * dstRest);
                    var toVec = _world[c.Source].Translation - dstWorld.Translation;
                    var fromTo = SpringBoneSystem.FromTo(Vector3.Normalize(fromVec), toVec);
                    var dst = Quaternion.Inverse(parentWorldRot) * fromTo * parentWorldRot * dstRest;
                    result = Quaternion.Slerp(dstRest, dst, w);
                    break;
                }
            }
            result = Quaternion.Normalize(result);
            if (!float.IsFinite(result.X) || !float.IsFinite(result.Y) || !float.IsFinite(result.Z) || !float.IsFinite(result.W)) result = dstRest;
            localPose[c.Destination] = localPose[c.Destination] with { Rotation = result };
            worldValid = false;
        }
    }

    private void ComputeWorld(ReadOnlySpan<NodeTransform> localPose)
    {
        for (int k = 0; k < _topo.Length; k++)
        {
            int i = _topo[k];
            var m = localPose[i].ToMatrix();
            int p = _parents[i];
            _world[i] = p < 0 ? m * _root : m * _world[p];
        }
    }
}
