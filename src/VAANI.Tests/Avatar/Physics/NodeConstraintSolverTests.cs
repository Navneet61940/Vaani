using System.Numerics;
using VAANI.Render.Model;
using VAANI.Render.Physics;
using Xunit;

namespace VAANI.Tests.Avatar.Physics;

/// <summary>VRMC_node_constraint rotation / roll / aim formulas, weights, dependency order and rejection of cycles.</summary>
public sealed class NodeConstraintSolverTests
{
    private static readonly Quaternion Turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.8f);

    // 0 root; 1 source (child of root at +X); 2 destination (child of root at -X); 3 aim target (child of root, ahead)
    private static (int[] Parents, NodeTransform[] RestPose) Rig()
    {
        int[] parents = { -1, 0, 0, 0 };
        var rest = new[]
        {
            NodeTransform.Identity,
            new NodeTransform(new Vector3(0.2f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.3f), Vector3.One),
            new NodeTransform(new Vector3(-0.2f, 0, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.2f), Vector3.One),
            new NodeTransform(new Vector3(-0.2f, 0, 1f), Quaternion.Identity, Vector3.One),
        };
        return (parents, rest);
    }

    private static float Angle(Quaternion a, Quaternion b) => 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))), 0f, 1f));

    [Fact]
    public void Rotation_CopiesSourceDelta_ScaledByWeight()
    {
        var (p, rest) = Rig();
        var full = new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(2, NodeConstraintKind.Rotation, 1, 1f) });
        var half = new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(2, NodeConstraintKind.Rotation, 1, 0.5f) });
        var pose = (NodeTransform[])rest.Clone();
        pose[1] = pose[1] with { Rotation = rest[1].Rotation * Turn };
        var a = (NodeTransform[])pose.Clone();
        full.Apply(a);
        var expected = rest[2].Rotation * Turn;
        Assert.True(Angle(a[2].Rotation, expected) < 1e-4f);
        var b = (NodeTransform[])pose.Clone();
        half.Apply(b);
        Assert.InRange(Angle(b[2].Rotation, rest[2].Rotation), 0.39f, 0.41f);
        // source untouched, at rest -> destination at rest
        var c = (NodeTransform[])rest.Clone();
        full.Apply(c);
        Assert.True(Angle(c[2].Rotation, rest[2].Rotation) < 1e-5f);
    }

    [Fact]
    public void Roll_KeepsOnlyTwistAboutAxis()
    {
        int[] p = { -1, 0, 0 };
        var rest = new[] { NodeTransform.Identity, NodeTransform.Identity, new NodeTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One) };
        var solver = new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(2, NodeConstraintKind.Roll, 1, 1f, ConstraintRollAxis.X) });
        var pose = (NodeTransform[])rest.Clone();
        // source: 0.6 rad twist about X combined with a 0.5 rad swing about Z
        var twist = Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.6f);
        var swing = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.5f);
        pose[1] = pose[1] with { Rotation = swing * twist };
        solver.Apply(pose);
        var r = pose[2].Rotation;
        // the X axis is not swung, and the twist angle about X is the source's
        var x = Vector3.Transform(Vector3.UnitX, r);
        Assert.True(Vector3.Distance(x, Vector3.UnitX) < 1e-4f, $"roll must not swing the roll axis: {x}");
        Assert.InRange(Angle(r, Quaternion.Identity), 0.59f, 0.61f);
    }

    [Fact]
    public void Aim_TurnsAxisTowardSource()
    {
        var (p, rest) = Rig();
        // destination 2 aims its +X axis at node 3
        var solver = new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(2, NodeConstraintKind.Aim, 3, 1f, AimAxis: ConstraintAimAxis.PositiveX) });
        var pose = (NodeTransform[])rest.Clone();
        solver.Apply(pose);
        var dirWorld = Vector3.Transform(Vector3.UnitX, pose[2].Rotation); // root is identity
        var expected = Vector3.Normalize(rest[3].Translation - rest[2].Translation);
        Assert.True(Vector3.Distance(dirWorld, expected) < 1e-3f, $"{dirWorld} vs {expected}");
    }

    [Fact]
    public void Chained_EvaluatesInDependencyOrder()
    {
        int[] p = { -1, 0, 0, 0 };
        var rest = new[] { NodeTransform.Identity, NodeTransform.Identity, NodeTransform.Identity, NodeTransform.Identity };
        // listed in the "wrong" order: 3 copies 2, 2 copies 1
        var solver = new NodeConstraintSolver(p, rest, new[]
        {
            new NodeConstraintSpec(3, NodeConstraintKind.Rotation, 2, 1f),
            new NodeConstraintSpec(2, NodeConstraintKind.Rotation, 1, 1f),
        });
        var pose = (NodeTransform[])rest.Clone();
        pose[1] = pose[1] with { Rotation = Turn };
        solver.Apply(pose);
        Assert.True(Angle(pose[3].Rotation, Turn) < 1e-4f);
    }

    [Fact]
    public void Cycle_AndBadInput_Rejected()
    {
        int[] p = { -1, 0, 0 };
        var rest = new[] { NodeTransform.Identity, NodeTransform.Identity, NodeTransform.Identity };
        Assert.Throws<SpringBoneSetupException>(() => new NodeConstraintSolver(p, rest, new[]
        {
            new NodeConstraintSpec(1, NodeConstraintKind.Rotation, 2, 1f),
            new NodeConstraintSpec(2, NodeConstraintKind.Rotation, 1, 1f),
        }));
        Assert.Throws<SpringBoneSetupException>(() => new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(1, NodeConstraintKind.Rotation, 1, 1f) }));
        Assert.Throws<SpringBoneSetupException>(() => new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(1, NodeConstraintKind.Rotation, 7, 1f) }));
        Assert.Throws<SpringBoneSetupException>(() => new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(1, NodeConstraintKind.Rotation, 2, float.NaN) }));
    }

    [Fact]
    public void Apply_IsAllocationFree()
    {
        var (p, rest) = Rig();
        var solver = new NodeConstraintSolver(p, rest, new[] { new NodeConstraintSpec(2, NodeConstraintKind.Aim, 3, 0.7f) });
        var pose = (NodeTransform[])rest.Clone();
        solver.Apply(pose);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++) { Array.Copy(rest, pose, rest.Length); solver.Apply(pose); }
        Assert.True(GC.GetAllocatedBytesForCurrentThread() - before <= 64);
    }
}
