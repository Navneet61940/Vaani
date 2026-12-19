using System.Numerics;
using VAANI.Render.Model;
using VAANI.Render.Vrm;

namespace VAANI.Render.Physics;

/// <summary>
/// <see cref="IAvatarNodeSolver"/> running <see cref="SpringBoneSystem"/> on a VRM scene (VRMC_springBone 1.0 and VRM 0.x
/// secondaryAnimation, already converted to scene space by the loader). Allocation-free per frame.
/// Register AFTER <see cref="VrmNodeConstraintNodeSolver"/> (constraints first, then springs, as UniVRM 1.0 does).
/// </summary>
public sealed class VrmSpringBoneNodeSolver : IAvatarNodeSolver
{
    private readonly SpringBoneSystem _system;
    private readonly NodeTransform[] _local;
    private readonly Matrix4x4[] _world;
    private readonly int[] _heads;
    private readonly int[] _updateRoots;
    private readonly IHologramMotionSource? _motion;

    /// <param name="motion">Optional live motion source (wind / E-STOP freeze / reduce motion), e.g. the hologram control.</param>
    public VrmSpringBoneNodeSolver(VrmModel model, IAvatarNodeAccess nodes, IHologramMotionSource? motion = null)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(nodes);
        int n = nodes.NodeCount;
        var parents = new int[n];
        var rest = new NodeTransform[n];
        for (int i = 0; i < n; i++) { parents[i] = nodes.ParentOf(i); rest[i] = nodes.GetRestLocal(i); }
        Setup = ToSetup(model.SpringBones);
        _system = new SpringBoneSystem(parents, rest, Setup, Matrix4x4.CreateFromQuaternion(model.FileToScene));
        _local = new NodeTransform[n];
        _world = new Matrix4x4[n];
        _heads = _system.HeadNodes();
        // UpdateWorld roots: heads with no spring-head ancestor
        var isHead = new bool[n];
        foreach (int h in _heads) isHead[h] = true;
        var roots = new List<int>();
        foreach (int h in _heads)
        {
            int p = parents[h];
            bool covered = false;
            while (p >= 0) { if (isHead[p]) { covered = true; break; } p = parents[p]; }
            if (!covered) roots.Add(h);
        }
        _updateRoots = roots.ToArray();
        _motion = motion;
        _system.Wind = SpringWind.HologramBreeze;
    }

    public string Name => "spring-bones (VRMC_springBone / VRM 0.x secondaryAnimation)";
    public SpringBoneSetup Setup { get; }
    public SpringBoneSystem Simulation => _system;
    /// <summary>Wall-clock milliseconds of the last <see cref="Solve"/>.</summary>
    public double LastSolveMilliseconds { get; private set; }

    public void Solve(double deltaSeconds, IAvatarNodeAccess nodes)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_motion is not null)
        {
            _system.Frozen = _motion.Still;
            _system.WindScale = _motion.Still ? 0f : (_motion.ReduceMotion ? 0.35f : 1f);
        }
        int n = _local.Length;
        for (int i = 0; i < n; i++) { _local[i] = nodes.GetLocal(i); _world[i] = nodes.GetWorld(i); }
        _system.Update(deltaSeconds, _local, _world);
        for (int k = 0; k < _heads.Length; k++) nodes.SetLocalRotation(_heads[k], _local[_heads[k]].Rotation);
        for (int k = 0; k < _updateRoots.Length; k++) nodes.UpdateWorld(_updateRoots[k]);
        LastSolveMilliseconds = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    public void Reset(IAvatarNodeAccess nodes) => _system.Reset();

    /// <summary>Maps the loader's spring data to the solver's plain setup (VirtualTailLength &gt; 0 = VRM 0.x leaf semantics).</summary>
    public static SpringBoneSetup ToSetup(VrmSpringBoneData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        var colliders = new SpringColliderSpec[data.Colliders.Count];
        for (int i = 0; i < colliders.Length; i++)
        {
            var c = data.Colliders[i];
            colliders[i] = new SpringColliderSpec(c.Node, c.Shape == VrmColliderShape.Capsule ? SpringColliderShape.Capsule : SpringColliderShape.Sphere, c.Offset, c.Radius, c.Tail);
        }
        var groups = new SpringColliderGroupSpec[data.ColliderGroups.Count];
        for (int i = 0; i < groups.Length; i++)
            groups[i] = new SpringColliderGroupSpec(data.ColliderGroups[i].Name, data.ColliderGroups[i].Colliders.ToArray());
        var chains = new SpringChainSpec[data.Springs.Count];
        for (int i = 0; i < chains.Length; i++)
        {
            var s = data.Springs[i];
            var joints = new SpringJointSpec[s.Joints.Count];
            for (int j = 0; j < joints.Length; j++)
            {
                var js = s.Joints[j];
                joints[j] = new SpringJointSpec(js.Node, js.HitRadius, js.Stiffness, js.GravityPower, js.GravityDir, js.DragForce);
            }
            chains[i] = new SpringChainSpec(s.Name, joints, s.ColliderGroups.ToArray(), s.Center, SimulateLastJoint: s.VirtualTailLength > 0f);
        }
        return new SpringBoneSetup(chains, colliders, groups);
    }
}

/// <summary><see cref="IAvatarNodeSolver"/> applying VRMC_node_constraint (rotation / roll / aim) to a VRM 1.0 scene.</summary>
public sealed class VrmNodeConstraintNodeSolver : IAvatarNodeSolver
{
    private readonly NodeConstraintSolver _solver;
    private readonly NodeTransform[] _local;
    private readonly int[] _destinations;
    private readonly int[] _updateRoots;

    public VrmNodeConstraintNodeSolver(VrmModel model, IAvatarNodeAccess nodes)
    {
        ArgumentNullException.ThrowIfNull(model);
        ArgumentNullException.ThrowIfNull(nodes);
        int n = nodes.NodeCount;
        var parents = new int[n];
        var rest = new NodeTransform[n];
        for (int i = 0; i < n; i++) { parents[i] = nodes.ParentOf(i); rest[i] = nodes.GetRestLocal(i); }
        var specs = new List<NodeConstraintSpec>();
        foreach (var c in model.NodeConstraints)
        {
            var kind = c.Kind switch { VrmConstraintKind.Roll => NodeConstraintKind.Roll, VrmConstraintKind.Aim => NodeConstraintKind.Aim, _ => NodeConstraintKind.Rotation };
            var roll = c.RollAxis switch { VrmRollAxis.Y => ConstraintRollAxis.Y, VrmRollAxis.Z => ConstraintRollAxis.Z, _ => ConstraintRollAxis.X };
            var aim = c.AimAxis switch
            {
                VrmAimAxis.NegativeX => ConstraintAimAxis.NegativeX, VrmAimAxis.PositiveY => ConstraintAimAxis.PositiveY,
                VrmAimAxis.NegativeY => ConstraintAimAxis.NegativeY, VrmAimAxis.PositiveZ => ConstraintAimAxis.PositiveZ,
                VrmAimAxis.NegativeZ => ConstraintAimAxis.NegativeZ, _ => ConstraintAimAxis.PositiveX,
            };
            specs.Add(new NodeConstraintSpec(c.Node, kind, c.Source, c.Weight, roll, aim));
        }
        _solver = new NodeConstraintSolver(parents, rest, specs, Matrix4x4.CreateFromQuaternion(model.FileToScene));
        _local = new NodeTransform[n];
        _destinations = specs.Select(s => s.Destination).ToArray();
        var isDst = new bool[n];
        foreach (int d in _destinations) isDst[d] = true;
        _updateRoots = _destinations.Where(d =>
        {
            int p = parents[d];
            while (p >= 0) { if (isDst[p]) return false; p = parents[p]; }
            return true;
        }).ToArray();
    }

    public string Name => "node-constraints (VRMC_node_constraint rotation/roll/aim)";
    public int Count => _solver.Count;

    public void Solve(double deltaSeconds, IAvatarNodeAccess nodes)
    {
        if (_destinations.Length == 0) return;
        int n = _local.Length;
        for (int i = 0; i < n; i++) _local[i] = nodes.GetLocal(i);
        _solver.Apply(_local);
        for (int k = 0; k < _destinations.Length; k++) nodes.SetLocalRotation(_destinations[k], _local[_destinations[k]].Rotation);
        for (int k = 0; k < _updateRoots.Length; k++) nodes.UpdateWorld(_updateRoots[k]);
    }

    public void Reset(IAvatarNodeAccess nodes) { }
}

/// <summary>Live motion flags shared by the hologram pipeline and the physics (implemented by <see cref="Hologram.HologramControl"/>).</summary>
public interface IHologramMotionSource
{
    /// <summary>E-STOP / kill switch: everything still (no wind, no spring motion, no flicker).</summary>
    bool Still { get; }
    bool ReduceMotion { get; }
}
