using System.Numerics;
using VAANI.Render.Model;
using VAANI.Render.Physics;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Physics;

/// <summary>Spring-bone verlet solver: gravity, stiffness, colliders, hitches, determinism, allocation, VRM 0.x trees.</summary>
public sealed class SpringBoneSystemTests
{
    private readonly ITestOutputHelper _out;
    public SpringBoneSystemTests(ITestOutputHelper output) => _out = output;

    /// <summary>Root (node 0) at (0,1.5,0); nodes 1..n form a chain pointing +X, 0.1 m per segment.</summary>
    internal sealed class Rig
    {
        public readonly int[] Parents;
        public readonly NodeTransform[] Rest;
        public readonly NodeTransform[] Local;
        public readonly Matrix4x4[] World;

        public Rig(int chainLength, Vector3? rootPos = null, Vector3? segment = null)
        {
            int n = chainLength + 1;
            Parents = new int[n];
            Rest = new NodeTransform[n];
            Parents[0] = -1;
            Rest[0] = new NodeTransform(rootPos ?? new Vector3(0, 1.5f, 0), Quaternion.Identity, Vector3.One);
            for (int i = 1; i < n; i++)
            {
                Parents[i] = i - 1;
                Rest[i] = new NodeTransform(i == 1 ? Vector3.Zero : segment ?? new Vector3(0.1f, 0, 0), Quaternion.Identity, Vector3.One);
            }
            Local = (NodeTransform[])Rest.Clone();
            World = new Matrix4x4[n];
            ComputeWorld();
        }

        public void ResetLocal() => Array.Copy(Rest, Local, Rest.Length);

        public void ComputeWorld()
        {
            for (int i = 0; i < Parents.Length; i++)
            {
                var m = Local[i].ToMatrix();
                World[i] = Parents[i] < 0 ? m : m * World[Parents[i]];
            }
        }

        /// <summary>One animation frame: rest pose with the root moved/rotated, world computed, then springs.</summary>
        public int Frame(SpringBoneSystem s, double dt, Vector3? rootPos = null, Quaternion? rootRot = null)
        {
            ResetLocal();
            if (rootPos is { } p) Local[0] = Local[0] with { Translation = p };
            if (rootRot is { } q) Local[0] = Local[0] with { Rotation = q };
            ComputeWorld();
            int steps = s.Update(dt, Local, World);
            ComputeWorld();
            return steps;
        }

        public Vector3 Pos(int node) => World[node].Translation;
    }

    internal static SpringBoneSetup Chain(int length, float stiffness, float gravity, float drag, float hitRadius = 0.02f,
        SpringColliderSpec[]? colliders = null, int center = -1, bool simulateLast = false)
    {
        var joints = new SpringJointSpec[length];
        for (int i = 0; i < length; i++)
            joints[i] = new SpringJointSpec(i + 1, hitRadius, stiffness, gravity, -Vector3.UnitY, drag);
        colliders ??= Array.Empty<SpringColliderSpec>();
        var groups = colliders.Length > 0
            ? new[] { new SpringColliderGroupSpec("g", Enumerable.Range(0, colliders.Length).ToArray()) }
            : Array.Empty<SpringColliderGroupSpec>();
        var chain = new SpringChainSpec("hair", joints, groups.Length > 0 ? new[] { 0 } : Array.Empty<int>(), center, simulateLast);
        return new SpringBoneSetup(new[] { chain }, colliders, groups);
    }

    private static void AssertFinite(Rig rig)
    {
        foreach (var w in rig.World)
        {
            Assert.True(float.IsFinite(w.M11 + w.M12 + w.M13 + w.M21 + w.M22 + w.M23 + w.M31 + w.M32 + w.M33 + w.M41 + w.M42 + w.M43),
                "world matrix has NaN/Inf");
        }
    }

    private static void AssertSegmentLengths(Rig rig, int chainLength, float expected, float tol = 1e-3f)
    {
        for (int i = 2; i <= chainLength; i++)
        {
            float len = Vector3.Distance(rig.Pos(i - 1), rig.Pos(i));
            Assert.InRange(len, expected - tol, expected + tol);
        }
    }

    [Fact]
    public void Gravity_PullsHorizontalChainDown_LengthsPreserved()
    {
        var rig = new Rig(5);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(5, stiffness: 0f, gravity: 2f, drag: 0.4f));
        Assert.Equal(4, s.SegmentCount); // VRM 1.0: the last joint is only the tail
        float startY = rig.Pos(5).Y;
        for (int f = 0; f < 300; f++) rig.Frame(s, 1.0 / 60);
        AssertFinite(rig);
        AssertSegmentLengths(rig, 5, 0.1f);
        _out.WriteLine($"tip y {startY:F3} -> {rig.Pos(5).Y:F3}, x {rig.Pos(5).X:F3}");
        Assert.True(rig.Pos(5).Y < startY - 0.3f, "the tip must hang down under gravity");
        Assert.True(MathF.Abs(rig.Pos(5).X) < 0.12f, "a chain with no stiffness hangs almost straight down");
        Assert.Equal(0, s.ResetCount);
    }

    [Fact]
    public void Stiffness_HoldsRestDirectionAgainstWeakGravity()
    {
        var rig = new Rig(4);
        var stiff = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, stiffness: 4f, gravity: 0.1f, drag: 0.4f));
        for (int f = 0; f < 240; f++) rig.Frame(stiff, 1.0 / 60);
        float stiffDrop = 1.5f - rig.Pos(4).Y;
        var rig2 = new Rig(4);
        var soft = new SpringBoneSystem(rig2.Parents, rig2.Rest, Chain(4, stiffness: 0.05f, gravity: 0.1f, drag: 0.4f));
        for (int f = 0; f < 240; f++) rig2.Frame(soft, 1.0 / 60);
        float softDrop = 1.5f - rig2.Pos(4).Y;
        _out.WriteLine($"drop stiff {stiffDrop:F4} soft {softDrop:F4}");
        Assert.True(stiffDrop < softDrop * 0.5f, "a stiff chain sags much less than a soft one");
        Assert.True(stiffDrop < 0.08f);
    }

    [Fact]
    public void OneSecondHitch_IsSubSteppedAndBounded_NoNaN()
    {
        var rig = new Rig(6);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(6, 1f, 1f, 0.2f));
        for (int f = 0; f < 30; f++) rig.Frame(s, 1.0 / 60, rootPos: new Vector3(MathF.Sin(f * 0.3f) * 0.2f, 1.5f, 0));
        int steps = rig.Frame(s, 1.0, rootPos: new Vector3(0.5f, 1.2f, 0.3f)); // 1 s stall + big move
        Assert.Equal(SpringBoneSystem.MaxSubstepsPerUpdate, steps);
        Assert.InRange(s.DroppedSeconds, 0.9, 1.0);
        AssertFinite(rig);
        AssertSegmentLengths(rig, 6, 0.1f);
        // and it keeps running sanely afterwards, with more hitches
        var rnd = new Random(5);
        for (int f = 0; f < 600; f++)
        {
            double dt = f % 97 == 0 ? 1.0 : 1.0 / 60;
            rig.Frame(s, dt, rootPos: new Vector3((float)rnd.NextDouble() - 0.5f, 1.5f, 0), rootRot: Quaternion.CreateFromYawPitchRoll(f * 0.05f, 0, 0));
            AssertFinite(rig);
        }
        AssertSegmentLengths(rig, 6, 0.1f);
        Assert.Equal(0, s.ResetCount);
    }

    [Fact]
    public void Teleport_ResetsHistory_NoWhip()
    {
        var rig = new Rig(4);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 1f, 0f, 0f));
        for (int f = 0; f < 60; f++) rig.Frame(s, 1.0 / 60);
        rig.Frame(s, 1.0 / 60, rootPos: new Vector3(50f, 1.5f, 0f));
        for (int f = 0; f < 3; f++) rig.Frame(s, 1.0 / 60, rootPos: new Vector3(50f, 1.5f, 0f));
        // drag 0, no gravity: without the teleport reset the 50 m jump would keep the chain swinging hard
        var d = Vector3.Normalize(rig.Pos(4) - rig.Pos(1));
        Assert.True(d.X > 0.95f, $"chain should still point along +X after a teleport, got {d}");
    }

    [Fact]
    public void SphereCollider_PushesTailOut()
    {
        // collider right under the chain: hanging tail must stay outside radius + hitRadius
        var colliderCentre = new Vector3(0.05f, 1.33f, 0f);
        var col = new SpringColliderSpec(0, SpringColliderShape.Sphere, colliderCentre - new Vector3(0, 1.5f, 0), 0.12f, Vector3.Zero);
        var rig = new Rig(4);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 0f, 3f, 0.3f, hitRadius: 0.02f, colliders: new[] { col }));
        for (int f = 0; f < 300; f++) rig.Frame(s, 1.0 / 60);
        AssertFinite(rig);
        for (int i = 2; i <= 4; i++)
        {
            float d = Vector3.Distance(rig.Pos(i), colliderCentre);
            _out.WriteLine($"joint {i} distance {d:F4}");
            // spec algorithm: the length constraint re-applied after the push-out may re-enter a few millimetres
            Assert.True(d >= 0.12f + 0.02f - 6e-3f, $"joint {i} inside the collider ({d:F4})");
        }
        // control: without the collider the tip goes through that region
        var rig2 = new Rig(4);
        var s2 = new SpringBoneSystem(rig2.Parents, rig2.Rest, Chain(4, 0f, 3f, 0.3f));
        for (int f = 0; f < 300; f++) rig2.Frame(s2, 1.0 / 60);
        Assert.True(Vector3.Distance(rig2.Pos(3), colliderCentre) < 0.14f, "control: the free chain passes inside the collider volume");
    }

    [Fact]
    public void CapsuleCollider_PushesTailOut()
    {
        var a = new Vector3(0.05f, 1.33f, -0.3f);
        var b = new Vector3(0.05f, 1.33f, 0.3f);
        var col = new SpringColliderSpec(0, SpringColliderShape.Capsule, a - new Vector3(0, 1.5f, 0), 0.08f, b - new Vector3(0, 1.5f, 0));
        var rig = new Rig(4);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 0f, 3f, 0.3f, hitRadius: 0.01f, colliders: new[] { col }));
        for (int f = 0; f < 300; f++) rig.Frame(s, 1.0 / 60);
        for (int i = 2; i <= 4; i++)
        {
            var p = rig.Pos(i);
            float d = MathF.Sqrt((p.X - 0.05f) * (p.X - 0.05f) + (p.Y - 1.33f) * (p.Y - 1.33f));
            Assert.True(d >= 0.09f - 6e-3f, $"joint {i} inside the capsule ({d:F4})");
        }
    }

    [Fact]
    public void Deterministic_SameInputsSameBits()
    {
        float[] Run()
        {
            var rig = new Rig(5);
            var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(5, 1.2f, 0.5f, 0.3f)) { Wind = SpringWind.HologramBreeze };
            for (int f = 0; f < 400; f++)
                rig.Frame(s, f % 50 == 0 ? 0.2 : 1.0 / 60, rootPos: new Vector3(MathF.Sin(f * 0.1f) * 0.1f, 1.5f, 0));
            return rig.Local.SelectMany(l => new[] { l.Rotation.X, l.Rotation.Y, l.Rotation.Z, l.Rotation.W }).ToArray();
        }
        Assert.Equal(Run(), Run());
    }

    [Fact]
    public void Wind_MovesChainAndZeroScaleDoesNot()
    {
        var rig = new Rig(4, segment: new Vector3(0, -0.1f, 0));
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 0.5f, 0f, 0.4f)) { Wind = SpringWind.HologramBreeze };
        for (int f = 0; f < 240; f++) rig.Frame(s, 1.0 / 60);
        float movedX = rig.Pos(4).X;
        var rig2 = new Rig(4, segment: new Vector3(0, -0.1f, 0));
        var s2 = new SpringBoneSystem(rig2.Parents, rig2.Rest, Chain(4, 0.5f, 0f, 0.4f)) { Wind = SpringWind.HologramBreeze, WindScale = 0f };
        for (int f = 0; f < 240; f++) rig2.Frame(s2, 1.0 / 60);
        _out.WriteLine($"tip x with wind {movedX:F4}, without {rig2.Pos(4).X:F4}");
        Assert.True(MathF.Abs(movedX) > 0.01f);
        Assert.True(MathF.Abs(rig2.Pos(4).X) < 1e-4f);
    }

    [Fact]
    public void Frozen_KeepsPoseStill()
    {
        var rig = new Rig(4);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 0f, 2f, 0.2f));
        for (int f = 0; f < 20; f++) rig.Frame(s, 1.0 / 60);
        s.Frozen = true;
        var before = rig.Pos(4);
        for (int f = 0; f < 60; f++) rig.Frame(s, 1.0 / 60);
        Assert.True(Vector3.Distance(before, rig.Pos(4)) < 1e-5f);
    }

    [Fact]
    public void CenterSpace_TranslationOfCenterCarriesTheChain()
    {
        var rig = new Rig(4);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 1f, 0f, 0f, center: 0));
        var w = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(4, 1f, 0f, 0f, center: -1));
        var rigW = new Rig(4);
        for (int f = 0; f < 30; f++)
        {
            var p = new Vector3(0, 1.5f, f * 0.05f); // move across the chain direction
            rig.Frame(s, 1.0 / 60, rootPos: p);
            rigW.Frame(w, 1.0 / 60, rootPos: p);
        }
        var dCenter = Vector3.Normalize(rig.Pos(4) - rig.Pos(1));
        var dWorld = Vector3.Normalize(rigW.Pos(4) - rigW.Pos(1));
        _out.WriteLine($"center-space dir {dCenter}, world-space dir {dWorld}");
        Assert.True(dCenter.X > 0.999f, "in center space a moving body does not drag the hair");
        Assert.True(dWorld.X < dCenter.X, "in world space the same motion lags the chain");
    }

    [Fact]
    public void Update_IsAllocationFree()
    {
        var rig = new Rig(8);
        var col = new SpringColliderSpec(0, SpringColliderShape.Sphere, new Vector3(0.2f, -0.2f, 0), 0.1f, Vector3.Zero);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(8, 1f, 1f, 0.3f, colliders: new[] { col })) { Wind = SpringWind.HologramBreeze };
        for (int f = 0; f < 10; f++) rig.Frame(s, 1.0 / 60);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < 600; f++) rig.Frame(s, 1.0 / 60);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(allocated <= 64, $"allocated {allocated} bytes over 600 frames");
    }

    [Fact]
    public void Budget_200Joints_UnderOneMillisecond()
    {
        // 20 chains x 10 joints off one root
        int chains = 20, len = 10;
        int n = 1 + chains * len;
        var parents = new int[n];
        var rest = new NodeTransform[n];
        parents[0] = -1;
        rest[0] = new NodeTransform(new Vector3(0, 1.5f, 0), Quaternion.Identity, Vector3.One);
        var specs = new List<SpringChainSpec>();
        for (int c = 0; c < chains; c++)
        {
            var joints = new SpringJointSpec[len];
            for (int j = 0; j < len; j++)
            {
                int node = 1 + c * len + j;
                parents[node] = j == 0 ? 0 : node - 1;
                rest[node] = new NodeTransform(j == 0 ? new Vector3(MathF.Cos(c), 0, MathF.Sin(c)) * 0.1f : new Vector3(0, -0.05f, 0), Quaternion.Identity, Vector3.One);
                joints[j] = new SpringJointSpec(node, 0.02f, 1f, 1f, -Vector3.UnitY, 0.4f);
            }
            specs.Add(new SpringChainSpec("c" + c, joints, new[] { 0 }, 0, true));
        }
        var cols = new[] { new SpringColliderSpec(0, SpringColliderShape.Sphere, Vector3.Zero, 0.1f, Vector3.Zero), new SpringColliderSpec(0, SpringColliderShape.Capsule, new Vector3(0, -0.3f, 0), 0.12f, new Vector3(0, -0.6f, 0)) };
        var s = new SpringBoneSystem(parents, rest, new SpringBoneSetup(specs.ToArray(), cols, new[] { new SpringColliderGroupSpec("body", new[] { 0, 1 }) })) { Wind = SpringWind.HologramBreeze };
        var local = (NodeTransform[])rest.Clone();
        var world = new Matrix4x4[n];
        void World() { for (int i = 0; i < n; i++) { var m = local[i].ToMatrix(); world[i] = parents[i] < 0 ? m : m * world[parents[i]]; } }
        World();
        for (int f = 0; f < 60; f++) { Array.Copy(rest, local, n); World(); s.Update(1.0 / 60, local, world); }
        // wall-clock budget: a real slowdown is slow in EVERY window, a busy machine only in some, so take the best of 5 windows
        int frames = 300;
        double ms = double.MaxValue;
        for (int w = 0; w < 5; w++)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < frames; f++) { Array.Copy(rest, local, n); World(); s.Update(1.0 / 60, local, world); }
            ms = Math.Min(ms, sw.Elapsed.TotalMilliseconds / frames);
        }
        _out.WriteLine($"{s.SegmentCount} segments: {ms:F4} ms per frame (one 60 Hz step + world)");
        Assert.True(ms < 1.0, $"physics took {ms:F3} ms per frame");
    }

    [Fact]
    public void Vrm0BoneGroup_SplitsTreeAndSimulatesLeavesWithVirtualTail()
    {
        // 0 root, 1 hair root, 2-3 strand A, 4 strand B branch from 1
        int[] parents = { -1, 0, 1, 2, 1 };
        var chains = SpringBoneSetup.ChainsFromVrm0BoneGroup("hair", new[] { 1 }, parents, 0.5f, 1f, -Vector3.UnitY, 0.4f, 0.02f, Array.Empty<int>(), -1);
        Assert.Equal(2, chains.Length);
        Assert.Equal(new[] { 1, 2, 3 }, chains[0].Joints.Select(j => j.Node));
        Assert.Equal(new[] { 1, 4 }, chains[1].Joints.Select(j => j.Node));
        Assert.All(chains, c => Assert.True(c.SimulateLastJoint));
        var rest = new[]
        {
            new NodeTransform(new Vector3(0, 1.5f, 0), Quaternion.Identity, Vector3.One),
            new NodeTransform(Vector3.Zero, Quaternion.Identity, Vector3.One),
            new NodeTransform(new Vector3(0.1f, 0, 0), Quaternion.Identity, Vector3.One),
            new NodeTransform(new Vector3(0.1f, 0, 0), Quaternion.Identity, Vector3.One),
            new NodeTransform(new Vector3(0, 0, 0.1f), Quaternion.Identity, Vector3.One),
        };
        var s = new SpringBoneSystem(parents, rest, new SpringBoneSetup(chains, Array.Empty<SpringColliderSpec>(), Array.Empty<SpringColliderGroupSpec>()));
        // node 1 (once, shared), 2, 3 (leaf, virtual tail), 4 (leaf, virtual tail)
        Assert.Equal(4, s.SegmentCount);
    }

    [Fact]
    public void InvalidSetup_ThrowsTypedException()
    {
        var rig = new Rig(3);
        var notAncestor = new SpringBoneSetup(new[] { new SpringChainSpec("x", new[] { new SpringJointSpec(3, 0, 1, 0, -Vector3.UnitY, 0.5f), new SpringJointSpec(1, 0, 1, 0, -Vector3.UnitY, 0.5f) }, Array.Empty<int>()) },
            Array.Empty<SpringColliderSpec>(), Array.Empty<SpringColliderGroupSpec>());
        Assert.Throws<SpringBoneSetupException>(() => new SpringBoneSystem(rig.Parents, rig.Rest, notAncestor));
        var badNode = Chain(3, 1, 0, 0) with { };
        var outOfRange = new SpringBoneSetup(new[] { new SpringChainSpec("x", new[] { new SpringJointSpec(99, 0, 1, 0, -Vector3.UnitY, 0.5f) }, Array.Empty<int>()) },
            Array.Empty<SpringColliderSpec>(), Array.Empty<SpringColliderGroupSpec>());
        Assert.Throws<SpringBoneSetupException>(() => new SpringBoneSystem(rig.Parents, rig.Rest, outOfRange));
        var nan = new SpringBoneSetup(new[] { new SpringChainSpec("x", new[] { new SpringJointSpec(1, 0, float.NaN, 0, -Vector3.UnitY, 0.5f), new SpringJointSpec(2, 0, 1, 0, -Vector3.UnitY, 0.5f) }, Array.Empty<int>()) },
            Array.Empty<SpringColliderSpec>(), Array.Empty<SpringColliderGroupSpec>());
        Assert.Throws<SpringBoneSetupException>(() => new SpringBoneSystem(rig.Parents, rig.Rest, nan));
        int[] cyclic = { 1, 0 };
        Assert.Throws<SpringBoneSetupException>(() => new SpringBoneSystem(cyclic, new NodeTransform[2], SpringBoneSetup.Empty));
        Assert.NotNull(badNode);
    }

    [Fact]
    public void NaNInputDelta_IsTreatedAsZero()
    {
        var rig = new Rig(3);
        var s = new SpringBoneSystem(rig.Parents, rig.Rest, Chain(3, 1, 1, 0.3f));
        Assert.Equal(0, rig.Frame(s, double.NaN));
        Assert.Equal(0, rig.Frame(s, -1));
        AssertFinite(rig);
    }
}
