using System.Numerics;
using VAANI.Render.Model;

namespace VAANI.Render.Physics;

/// <summary>
/// Verlet spring-bone simulation with VRMC_springBone 1.0 semantics (the spec's non-normative reference update), also used
/// for VRM 0.x secondaryAnimation (see <see cref="SpringBoneSetup.ChainsFromVrm0BoneGroup"/>):
/// <code>
/// inertia   = (currentTail - prevTail) * (1 - dragForce)
/// stiffness = dt * parentWorldRotation * initialLocalRotation * boneAxis * stiffnessForce
/// external  = dt * (gravityDir * gravityPower + wind(t))
/// nextTail  = currentTail + inertia + stiffness + external, then length constraint, then collider push-out (+ length again)
/// rotation  = initialLocalRotation * fromTo(boneAxis, localDirection(nextTail))
/// </code>
/// Fixed 60 Hz sub-steps (at most <see cref="MaxSubstepsPerUpdate"/> per <see cref="Update"/>; excess time after a hitch is
/// dropped, never integrated in one big step), verlet history kept in each chain's center space, non-finite results reset the
/// joint to rest (counted in <see cref="ResetCount"/>), a head that jumps more than <see cref="TeleportDistance"/> in one step
/// resets its history. Deterministic for identical inputs. <see cref="Update"/> is allocation-free.
/// Input: the animated local pose (spring joint rotations are overwritten) and the animated world matrices of the same pose
/// (row-vector convention, world = local * parentWorld). After <see cref="Update"/> the caller recomputes world/palette.
/// </summary>
public sealed class SpringBoneSystem
{
    public const float FixedStep = 1f / 60f;
    public const int MaxSubstepsPerUpdate = 4;
    /// <summary>A head moving further than this in one sub-step is treated as a teleport (history reset), metres.</summary>
    public const float TeleportDistance = 1.0f;
    private const float VirtualTailLength = 0.07f;

    private readonly int[] _parents;
    private readonly Matrix4x4 _root;
    private readonly NodeTransform[] _rest;
    private readonly Segment[] _segments;
    private readonly int[] _affectedOrder;     // nodes whose world must be recomputed during a step, parents first
    private readonly int[] _segmentOfNode;     // node -> segment index or -1
    private readonly bool[] _affected;
    private readonly Matrix4x4[] _world;       // scratch world for affected nodes (others read from the animated world)
    private readonly Collider[] _colliders;
    private readonly int[][] _chainColliders;  // per chain: collider indices (flattened groups)
    private readonly int[] _chainCenter;
    private readonly Vector3[] _colliderA;     // per collider world head / centre
    private readonly Vector3[] _colliderB;     // per collider world tail (capsule)
    private readonly float[] _colliderR;
    private double _accumulator;
    private double _time;
    private bool _initialized;

    private struct Segment
    {
        public int Head;
        public int Chain;
        public Vector3 TailLocal;          // tail position in the head's local space at rest
        public Vector3 BoneAxis;           // normalize(TailLocal)
        public Quaternion InitialLocalRotation;
        public float Stiffness, GravityPower, DragForce, HitRadius;
        public Vector3 GravityDir;
        public Vector3 CurrentTail, PrevTail; // in chain center space
        public Vector3 LastHeadWorld;
        public float WindPhase;
    }

    private struct Collider
    {
        public int Node;
        public bool Capsule;
        public Vector3 Offset, Tail;
        public float Radius;
    }

    /// <param name="parents">Parent index per node (-1 for roots); index == node index.</param>
    /// <param name="restLocal">Rest local transform per node (initial local rotation and bone axes come from here).</param>
    /// <param name="rootTransform">World transform above the root nodes (e.g. the VRM 0.x 180-degree scene turn); identity by default.</param>
    public SpringBoneSystem(ReadOnlySpan<int> parents, ReadOnlySpan<NodeTransform> restLocal, SpringBoneSetup setup, Matrix4x4? rootTransform = null)
    {
        _root = rootTransform ?? Matrix4x4.Identity;
        ArgumentNullException.ThrowIfNull(setup);
        int n = parents.Length;
        if (restLocal.Length != n) throw new ArgumentException($"restLocal has {restLocal.Length} entries, parents has {n}", nameof(restLocal));
        _parents = parents.ToArray();
        _rest = restLocal.ToArray();
        for (int i = 0; i < n; i++)
        {
            int p = _parents[i];
            if (p < -1 || p >= n || p == i) throw new SpringBoneSetupException($"node {i} has invalid parent {p}");
        }
        var topo = TopologicalOrder(_parents);
        var depth = new int[n];
        foreach (int i in topo) depth[i] = _parents[i] < 0 ? 0 : depth[_parents[i]] + 1;

        // rest world (for tails that are not direct children and for virtual tails)
        var restWorld = new Matrix4x4[n];
        foreach (int i in topo)
        {
            var m = _rest[i].ToMatrix();
            restWorld[i] = _parents[i] < 0 ? m * _root : m * restWorld[_parents[i]];
        }
        var firstChild = new int[n];
        Array.Fill(firstChild, -1);
        // lowest-index child = "first child"
        for (int i = n - 1; i >= 0; i--) if (_parents[i] >= 0) firstChild[_parents[i]] = i;

        // colliders
        _colliders = new Collider[setup.Colliders.Length];
        for (int c = 0; c < _colliders.Length; c++)
        {
            var s = setup.Colliders[c] ?? throw new SpringBoneSetupException($"collider {c} is null");
            if (s.Node < 0 || s.Node >= n) throw new SpringBoneSetupException($"collider {c} node {s.Node} out of range");
            if (!float.IsFinite(s.Radius) || s.Radius < 0f || !IsFinite(s.Offset) || !IsFinite(s.Tail))
                throw new SpringBoneSetupException($"collider {c} has a non-finite or negative value");
            _colliders[c] = new Collider { Node = s.Node, Capsule = s.Shape == SpringColliderShape.Capsule, Offset = s.Offset, Tail = s.Tail, Radius = s.Radius };
        }
        _colliderA = new Vector3[_colliders.Length];
        _colliderB = new Vector3[_colliders.Length];
        _colliderR = new float[_colliders.Length];

        // segments
        var segs = new List<Segment>();
        _chainColliders = new int[setup.Chains.Length][];
        _chainCenter = new int[setup.Chains.Length];
        var segmentOfNode = new int[n];
        Array.Fill(segmentOfNode, -1);
        for (int ci = 0; ci < setup.Chains.Length; ci++)
        {
            var chain = setup.Chains[ci] ?? throw new SpringBoneSetupException($"chain {ci} is null");
            if (chain.CenterNode < -1 || chain.CenterNode >= n) throw new SpringBoneSetupException($"chain '{chain.Name}' center {chain.CenterNode} out of range");
            _chainCenter[ci] = chain.CenterNode;
            var cols = new List<int>();
            foreach (int g in chain.ColliderGroups ?? Array.Empty<int>())
            {
                if (g < 0 || g >= setup.ColliderGroups.Length) throw new SpringBoneSetupException($"chain '{chain.Name}' collider group {g} out of range");
                foreach (int c in setup.ColliderGroups[g].Colliders)
                {
                    if (c < 0 || c >= _colliders.Length) throw new SpringBoneSetupException($"collider group {g} collider {c} out of range");
                    if (!cols.Contains(c)) cols.Add(c);
                }
            }
            _chainColliders[ci] = cols.ToArray();

            var joints = chain.Joints ?? Array.Empty<SpringJointSpec>();
            for (int j = 0; j < joints.Length; j++)
            {
                var js = joints[j] ?? throw new SpringBoneSetupException($"chain '{chain.Name}' joint {j} is null");
                int head = js.Node;
                if (head < 0 || head >= n) throw new SpringBoneSetupException($"chain '{chain.Name}' joint {j} node {head} out of range");
                if (!float.IsFinite(js.Stiffness) || !float.IsFinite(js.GravityPower) || !float.IsFinite(js.DragForce) || !float.IsFinite(js.HitRadius) || !IsFinite(js.GravityDir))
                    throw new SpringBoneSetupException($"chain '{chain.Name}' joint {j} has a non-finite setting");
                if (segmentOfNode[head] >= 0) continue; // a node is simulated once (VRM 0.x branches share the branching joint)

                Vector3 tailLocal;
                if (j + 1 < joints.Length)
                {
                    int tail = joints[j + 1].Node;
                    if (tail < 0 || tail >= n || !IsAncestor(head, tail)) throw new SpringBoneSetupException($"chain '{chain.Name}': joint {j} node {head} is not an ancestor of joint {j + 1} node {tail}");
                    Matrix4x4.Invert(restWorld[head], out var invHead);
                    tailLocal = Vector3.Transform(restWorld[tail].Translation, invHead);
                }
                else if (!chain.SimulateLastJoint)
                {
                    continue; // VRM 1.0: the last joint is the chain end
                }
                else if (firstChild[head] >= 0)
                {
                    tailLocal = _rest[firstChild[head]].Translation;
                }
                else
                {
                    // UniVRM: virtual tail 7 cm further along parent -> head direction
                    int p = _parents[head];
                    Vector3 dirWorld = p >= 0 ? restWorld[head].Translation - restWorld[p].Translation : Vector3.UnitY;
                    if (dirWorld.LengthSquared() < 1e-12f) dirWorld = Vector3.UnitY;
                    var tailWorld = restWorld[head].Translation + Vector3.Normalize(dirWorld) * VirtualTailLength;
                    Matrix4x4.Invert(restWorld[head], out var invHead);
                    tailLocal = Vector3.Transform(tailWorld, invHead);
                }
                if (tailLocal.LengthSquared() < 1e-12f || !IsFinite(tailLocal)) continue; // zero-length bone: cannot define a direction

                var gdir = js.GravityDir.LengthSquared() > 1e-12f ? Vector3.Normalize(js.GravityDir) : Vector3.Zero;
                segmentOfNode[head] = segs.Count;
                segs.Add(new Segment
                {
                    Head = head,
                    Chain = ci,
                    TailLocal = tailLocal,
                    BoneAxis = Vector3.Normalize(tailLocal),
                    InitialLocalRotation = Quaternion.Normalize(_rest[head].Rotation),
                    Stiffness = js.Stiffness,
                    GravityPower = js.GravityPower,
                    GravityDir = gdir,
                    DragForce = Math.Clamp(js.DragForce, 0f, 1f),
                    HitRadius = MathF.Max(0f, js.HitRadius),
                    WindPhase = 0.37f * ci + 0.11f * j,
                });
            }
        }
        // parents first
        segs.Sort((a, b) => depth[a.Head] != depth[b.Head] ? depth[a.Head].CompareTo(depth[b.Head]) : a.Head.CompareTo(b.Head));
        _segments = segs.ToArray();
        _segmentOfNode = new int[n];
        Array.Fill(_segmentOfNode, -1);
        for (int s = 0; s < _segments.Length; s++) _segmentOfNode[_segments[s].Head] = s;

        // affected nodes: every spring head and all its descendants (their world changes with the head rotation)
        _affected = new bool[n];
        foreach (int i in topo)
        {
            int p = _parents[i];
            _affected[i] = _segmentOfNode[i] >= 0 || (p >= 0 && _affected[p]);
        }
        var order = new List<int>();
        foreach (int i in topo) if (_affected[i]) order.Add(i);
        _affectedOrder = order.ToArray();
        _world = new Matrix4x4[n];
    }

    public int SegmentCount => _segments.Length;
    public int ChainCount => _chainColliders.Length;
    public int ColliderCount => _colliders.Length;
    /// <summary>Joints reset to rest because a step produced a non-finite value (should stay 0).</summary>
    public int ResetCount { get; private set; }
    /// <summary>Sub-steps executed so far.</summary>
    public long StepCount { get; private set; }
    /// <summary>Simulated time dropped because an update exceeded <see cref="MaxSubstepsPerUpdate"/> steps (hitches).</summary>
    public double DroppedSeconds { get; private set; }

    public SpringWind Wind { get; set; } = SpringWind.None;
    /// <summary>Multiplier on wind (0 disables, e.g. reduce motion / E-STOP still).</summary>
    public float WindScale { get; set; } = 1f;
    /// <summary>When true <see cref="Update"/> keeps the last simulated rotations and does not advance (E-STOP "still").</summary>
    public bool Frozen { get; set; }

    /// <summary>Current tail world position of the segment whose head is <paramref name="node"/> (tests / diagnostics).</summary>
    public Vector3 TailWorldOf(int node, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        int s = node >= 0 && node < _segmentOfNode.Length ? _segmentOfNode[node] : -1;
        if (s < 0) throw new ArgumentException($"node {node} is not a spring head", nameof(node));
        return ToWorld(_segments[s].CurrentTail, _chainCenter[_segments[s].Chain], animatedWorld);
    }

    /// <summary>Spring head node indices (parents first).</summary>
    public int[] HeadNodes()
    {
        var r = new int[_segments.Length];
        for (int i = 0; i < r.Length; i++) r[i] = _segments[i].Head;
        return r;
    }

    /// <summary>Forgets the verlet history: tails go back to the current animated pose (call after a model reload or teleport).</summary>
    public void Reset() => _initialized = false;

    /// <summary>
    /// Advances the simulation by <paramref name="deltaSeconds"/> in fixed sub-steps and writes the spring joints' local
    /// rotations into <paramref name="localPose"/>. <paramref name="animatedWorld"/> = world matrices of the animated pose
    /// (before springs). Returns the number of sub-steps executed.
    /// </summary>
    public int Update(double deltaSeconds, Span<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        int n = _parents.Length;
        if (localPose.Length < n) throw new ArgumentException($"localPose has {localPose.Length} entries, need {n}", nameof(localPose));
        if (animatedWorld.Length < n) throw new ArgumentException($"animatedWorld has {animatedWorld.Length} entries, need {n}", nameof(animatedWorld));
        if (_segments.Length == 0) return 0;
        if (!double.IsFinite(deltaSeconds) || deltaSeconds < 0) deltaSeconds = 0;

        if (!_initialized)
        {
            InitializeTails(localPose, animatedWorld);
            _initialized = true;
            _accumulator = 0;
        }

        if (Frozen)
        {
            ApplyCurrentRotations(localPose, animatedWorld);
            return 0;
        }

        _accumulator += deltaSeconds;
        double max = MaxSubstepsPerUpdate * (double)FixedStep;
        if (_accumulator > max)
        {
            DroppedSeconds += _accumulator - max;
            _accumulator = max;
        }
        int steps = 0;
        while (_accumulator >= FixedStep - 1e-9)
        {
            _accumulator -= FixedStep;
            _time += FixedStep;
            Step(FixedStep, localPose, animatedWorld);
            steps++;
        }
        if (steps == 0) ApplyCurrentRotations(localPose, animatedWorld);
        StepCount += steps;
        return steps;
    }

    private void InitializeTails(Span<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        for (int k = 0; k < _affectedOrder.Length; k++)
        {
            int i = _affectedOrder[k];
            int s = _segmentOfNode[i];
            if (s >= 0) localPose[i] = localPose[i] with { Rotation = _segments[s].InitialLocalRotation };
            ComputeAffectedWorld(i, localPose, animatedWorld);
            if (s >= 0)
            {
                ref var seg = ref _segments[s];
                var tailWorld = Vector3.Transform(seg.TailLocal, _world[i]);
                var c = ToCenter(tailWorld, _chainCenter[seg.Chain], animatedWorld);
                seg.CurrentTail = c;
                seg.PrevTail = c;
                seg.LastHeadWorld = _world[i].Translation;
            }
        }
    }

    private void Step(float dt, Span<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        // colliders (on the animated body)
        for (int c = 0; c < _colliders.Length; c++)
        {
            ref readonly var col = ref _colliders[c];
            var w = _affected[col.Node] ? _world[col.Node] : animatedWorld[col.Node];
            _colliderA[c] = Vector3.Transform(col.Offset, w);
            _colliderB[c] = col.Capsule ? Vector3.Transform(col.Tail, w) : _colliderA[c];
            _colliderR[c] = col.Radius * UniformScale(w);
        }

        var wind = Wind;
        float windScale = WindScale;
        for (int k = 0; k < _affectedOrder.Length; k++)
        {
            int i = _affectedOrder[k];
            int s = _segmentOfNode[i];
            if (s < 0)
            {
                ComputeAffectedWorld(i, localPose, animatedWorld);
                continue;
            }

            ref var seg = ref _segments[s];
            int parent = _parents[i];
            Matrix4x4 parentWorld = parent < 0 ? _root : (_affected[parent] ? _world[parent] : animatedWorld[parent]);
            Quaternion parentRot = RotationOf(parentWorld);

            // head with the initial local rotation (position does not depend on its own rotation)
            localPose[i] = localPose[i] with { Rotation = seg.InitialLocalRotation };
            ComputeAffectedWorld(i, localPose, animatedWorld);
            Vector3 headPos = _world[i].Translation;
            float scale = UniformScale(_world[i]);
            float length = seg.TailLocal.Length() * scale;
            int center = _chainCenter[seg.Chain];

            if (Vector3.DistanceSquared(headPos, seg.LastHeadWorld) > TeleportDistance * TeleportDistance)
            {
                var restTail = ToCenter(Vector3.Transform(seg.TailLocal, _world[i]), center, animatedWorld);
                seg.CurrentTail = restTail;
                seg.PrevTail = restTail;
            }
            seg.LastHeadWorld = headPos;

            Vector3 currentTail = ToWorld(seg.CurrentTail, center, animatedWorld);
            Vector3 prevTail = ToWorld(seg.PrevTail, center, animatedWorld);

            Vector3 inertia = (currentTail - prevTail) * (1f - seg.DragForce);
            Vector3 restDir = Vector3.Transform(seg.BoneAxis, Quaternion.Concatenate(seg.InitialLocalRotation, parentRot));
            Vector3 stiffness = dt * restDir * seg.Stiffness;
            Vector3 external = dt * seg.GravityDir * seg.GravityPower;
            if (windScale != 0f && (wind.Strength != 0f || wind.GustStrength != 0f))
            {
                float gust = GustNoise((float)_time * wind.GustFrequencyHz + seg.WindPhase, wind.Seed);
                external += dt * windScale * (wind.Strength + wind.GustStrength * gust) * wind.Direction;
            }

            Vector3 next = currentTail + inertia + stiffness + external;
            next = Constrain(headPos, next, length, currentTail);

            // collisions
            float hit = seg.HitRadius * scale;
            var cols = _chainColliders[seg.Chain];
            for (int q = 0; q < cols.Length; q++)
            {
                int c = cols[q];
                Vector3 closest = _colliderA[c];
                if (_colliders[c].Capsule) closest = ClosestOnSegment(_colliderA[c], _colliderB[c], next);
                float r = _colliderR[c] + hit;
                Vector3 d = next - closest;
                float d2 = d.LengthSquared();
                if (d2 < r * r)
                {
                    float len = MathF.Sqrt(d2);
                    Vector3 dir = len > 1e-6f ? d / len : SafeAwayDirection(next, headPos);
                    next = closest + dir * r;
                    next = Constrain(headPos, next, length, currentTail);
                }
            }

            if (!IsFinite(next))
            {
                ResetCount++;
                next = Vector3.Transform(seg.TailLocal, _world[i]);
                currentTail = next;
            }

            seg.PrevTail = ToCenter(currentTail, center, animatedWorld);
            seg.CurrentTail = ToCenter(next, center, animatedWorld);

            localPose[i] = localPose[i] with { Rotation = RotationToward(seg, parentRot, next - headPos) };
            ComputeAffectedWorld(i, localPose, animatedWorld);
        }
    }

    /// <summary>No step this frame: re-apply the rotations implied by the current tails (the animation may have reset them).</summary>
    private void ApplyCurrentRotations(Span<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        for (int k = 0; k < _affectedOrder.Length; k++)
        {
            int i = _affectedOrder[k];
            int s = _segmentOfNode[i];
            if (s < 0) { ComputeAffectedWorld(i, localPose, animatedWorld); continue; }
            ref var seg = ref _segments[s];
            int parent = _parents[i];
            Matrix4x4 parentWorld = parent < 0 ? _root : (_affected[parent] ? _world[parent] : animatedWorld[parent]);
            localPose[i] = localPose[i] with { Rotation = seg.InitialLocalRotation };
            ComputeAffectedWorld(i, localPose, animatedWorld);
            var tail = ToWorld(seg.CurrentTail, _chainCenter[seg.Chain], animatedWorld);
            var dir = tail - _world[i].Translation;
            if (IsFinite(dir) && dir.LengthSquared() > 1e-12f)
                localPose[i] = localPose[i] with { Rotation = RotationToward(seg, RotationOf(parentWorld), dir) };
            ComputeAffectedWorld(i, localPose, animatedWorld);
        }
    }

    private static Quaternion RotationToward(in Segment seg, Quaternion parentRot, Vector3 worldDir)
    {
        var restWorldRot = Quaternion.Concatenate(seg.InitialLocalRotation, parentRot); // parentRot * initialLocal (Hamilton)
        var local = Vector3.Transform(worldDir, Quaternion.Inverse(restWorldRot));
        var q = seg.InitialLocalRotation * FromTo(seg.BoneAxis, local);
        q = Quaternion.Normalize(q);
        return IsFinite(q) ? q : seg.InitialLocalRotation;
    }

    private static Vector3 Constrain(Vector3 head, Vector3 tail, float length, Vector3 fallback)
    {
        Vector3 d = tail - head;
        float l = d.Length();
        if (l < 1e-7f || !float.IsFinite(l))
        {
            d = fallback - head;
            l = d.Length();
            if (l < 1e-7f || !float.IsFinite(l)) return head + Vector3.UnitY * -length;
        }
        return head + d * (length / l);
    }

    private static Vector3 SafeAwayDirection(Vector3 point, Vector3 head)
    {
        var d = point - head;
        return d.LengthSquared() > 1e-12f ? Vector3.Normalize(d) : Vector3.UnitY;
    }

    private static Vector3 ClosestOnSegment(Vector3 a, Vector3 b, Vector3 p)
    {
        var ab = b - a;
        float l2 = ab.LengthSquared();
        if (l2 < 1e-12f) return a;
        float t = Math.Clamp(Vector3.Dot(p - a, ab) / l2, 0f, 1f);
        return a + ab * t;
    }

    private void ComputeAffectedWorld(int i, ReadOnlySpan<NodeTransform> localPose, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        int p = _parents[i];
        var m = localPose[i].ToMatrix();
        _world[i] = p < 0 ? m * _root : m * (_affected[p] ? _world[p] : animatedWorld[p]);
    }

    private Vector3 ToCenter(Vector3 world, int center, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        if (center < 0) return world;
        var cw = _affected[center] ? _world[center] : animatedWorld[center];
        return Matrix4x4.Invert(cw, out var inv) ? Vector3.Transform(world, inv) : world;
    }

    private Vector3 ToWorld(Vector3 local, int center, ReadOnlySpan<Matrix4x4> animatedWorld)
    {
        if (center < 0) return local;
        var cw = _affected[center] ? _world[center] : animatedWorld[center];
        return Vector3.Transform(local, cw);
    }

    /// <summary>Rotation part of a world matrix (scale removed per row).</summary>
    internal static Quaternion RotationOf(in Matrix4x4 m)
    {
        var r0 = new Vector3(m.M11, m.M12, m.M13);
        var r1 = new Vector3(m.M21, m.M22, m.M23);
        var r2 = new Vector3(m.M31, m.M32, m.M33);
        float l0 = r0.Length(), l1 = r1.Length(), l2 = r2.Length();
        if (l0 < 1e-12f || l1 < 1e-12f || l2 < 1e-12f) return Quaternion.Identity;
        r0 /= l0; r1 /= l1; r2 /= l2;
        var rm = new Matrix4x4(r0.X, r0.Y, r0.Z, 0, r1.X, r1.Y, r1.Z, 0, r2.X, r2.Y, r2.Z, 0, 0, 0, 0, 1);
        var q = Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(rm));
        return IsFinite(q) ? q : Quaternion.Identity;
    }

    internal static float UniformScale(in Matrix4x4 m)
    {
        float s = new Vector3(m.M11, m.M12, m.M13).Length();
        return float.IsFinite(s) && s > 1e-12f ? s : 1f;
    }

    /// <summary>Shortest-arc rotation taking unit <paramref name="from"/> to the direction of <paramref name="to"/>.</summary>
    internal static Quaternion FromTo(Vector3 from, Vector3 to)
    {
        float tl = to.Length();
        if (tl < 1e-9f || !float.IsFinite(tl)) return Quaternion.Identity;
        var t = to / tl;
        float d = Vector3.Dot(from, t);
        if (d >= 1f - 1e-7f) return Quaternion.Identity;
        if (d <= -1f + 1e-7f)
        {
            var axis = Vector3.Cross(Vector3.UnitX, from);
            if (axis.LengthSquared() < 1e-6f) axis = Vector3.Cross(Vector3.UnitY, from);
            return Quaternion.CreateFromAxisAngle(Vector3.Normalize(axis), MathF.PI);
        }
        var c = Vector3.Cross(from, t);
        return Quaternion.Normalize(new Quaternion(c.X, c.Y, c.Z, 1f + d));
    }

    /// <summary>Smooth 1-D value noise in [-1, 1], deterministic for (x, seed).</summary>
    internal static float GustNoise(float x, int seed)
    {
        float fl = MathF.Floor(x);
        float f = x - fl;
        int i = (int)fl;
        float a = Hash(i, seed), b = Hash(i + 1, seed);
        float u = f * f * (3f - 2f * f);
        // two octaves for a less regular gust
        float x2 = x * 2.37f + 13.1f;
        float fl2 = MathF.Floor(x2);
        float f2 = x2 - fl2;
        int i2 = (int)fl2;
        float u2 = f2 * f2 * (3f - 2f * f2);
        float o2 = Hash(i2, seed ^ 0x5bd1e995) * (1 - u2) + Hash(i2 + 1, seed ^ 0x5bd1e995) * u2;
        return (a + (b - a) * u) * 0.7f + o2 * 0.3f;
    }

    private static float Hash(int i, int seed)
    {
        unchecked
        {
            uint h = (uint)i * 0x9E3779B1u ^ (uint)seed * 0x85EBCA77u;
            h ^= h >> 15; h *= 0x2C1B3C6Du; h ^= h >> 12; h *= 0x297A2D39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0x7FFFFF - 1f;
        }
    }

    private bool IsAncestor(int ancestor, int node)
    {
        int p = _parents[node];
        int guard = 0;
        while (p >= 0 && guard++ < _parents.Length)
        {
            if (p == ancestor) return true;
            p = _parents[p];
        }
        return false;
    }

    internal static int[] TopologicalOrder(int[] parents)
    {
        int n = parents.Length;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new List<int>();
        var queue = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            if (parents[i] < 0) queue.Enqueue(i);
            else children[parents[i]].Add(i);
        }
        var order = new List<int>(n);
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            order.Add(i);
            foreach (int c in children[i]) queue.Enqueue(c);
        }
        if (order.Count != n) throw new SpringBoneSetupException($"node hierarchy has a cycle ({order.Count} of {n} nodes reachable)");
        return order.ToArray();
    }

    private static bool IsFinite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);
    private static bool IsFinite(Quaternion q) => float.IsFinite(q.X) && float.IsFinite(q.Y) && float.IsFinite(q.Z) && float.IsFinite(q.W);
}

/// <summary>The spring-bone data is unusable (bad indices, non-ancestor chain, cycles, non-finite settings).</summary>
public sealed class SpringBoneSetupException : Exception
{
    public SpringBoneSetupException(string message) : base(message) { }
}
