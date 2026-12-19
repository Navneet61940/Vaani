using System.Numerics;

namespace VAANI.Render.Physics;

/// <summary>Collider shape of a <see cref="SpringColliderSpec"/> (VRMC_springBone 1.0 core shapes).</summary>
public enum SpringColliderShape
{
    Sphere,
    Capsule,
}

/// <summary>
/// One collider attached to a node. <see cref="Offset"/> (and <see cref="Tail"/> for a capsule) are in the node's local space,
/// <see cref="Radius"/> in the node's local units (scaled by the node's world scale at runtime).
/// </summary>
public sealed record SpringColliderSpec(int Node, SpringColliderShape Shape, Vector3 Offset, float Radius, Vector3 Tail);

/// <summary>Named group of collider indices (into <see cref="SpringBoneSetup.Colliders"/>).</summary>
public sealed record SpringColliderGroupSpec(string Name, int[] Colliders);

/// <summary>
/// Settings of one spring joint (VRMC_springBone 1.0 <c>joints[]</c>): stiffness force, gravity power / direction (world),
/// drag force 0..1 and hit radius (local units).
/// </summary>
public sealed record SpringJointSpec(int Node, float HitRadius, float Stiffness, float GravityPower, Vector3 GravityDir, float DragForce);

/// <summary>
/// One spring chain. VRM 1.0 semantics: <see cref="Joints"/>[n] must be an ancestor of <see cref="Joints"/>[n+1];
/// joint n is simulated with joint n+1 as its tail; the last joint is the chain end and is not simulated (VRM 1.0).
/// <see cref="SimulateLastJoint"/> = true (VRM 0.x semantics) also simulates the last joint, with its first child node as tail
/// or, for a leaf, a virtual tail 7 cm further along the parent -> joint direction (UniVRM 0.x behaviour).
/// <see cref="CenterNode"/> (-1 = world) is the space the verlet history is kept in, so moving the whole body does not whip the chain.
/// </summary>
public sealed record SpringChainSpec(string Name, SpringJointSpec[] Joints, int[] ColliderGroups, int CenterNode = -1, bool SimulateLastJoint = false);

/// <summary>Everything the spring-bone system needs, as plain data (filled from VRMC_springBone or VRM 0.x secondaryAnimation).</summary>
public sealed record SpringBoneSetup(SpringChainSpec[] Chains, SpringColliderSpec[] Colliders, SpringColliderGroupSpec[] ColliderGroups)
{
    public static SpringBoneSetup Empty { get; } = new(Array.Empty<SpringChainSpec>(), Array.Empty<SpringColliderSpec>(), Array.Empty<SpringColliderGroupSpec>());

    /// <summary>
    /// VRM 0.x <c>secondaryAnimation.boneGroups[]</c> entry: every root in <paramref name="rootNodes"/> and ALL its descendants
    /// are simulated with the group's settings (VRM 0.x semantics), each node using its first child as tail (a leaf gets a
    /// virtual 7 cm tail). <paramref name="stiffiness"/> keeps the VRM 0.x spelling on purpose. Branches become extra chains.
    /// </summary>
    public static SpringChainSpec[] ChainsFromVrm0BoneGroup(string comment, IReadOnlyList<int> rootNodes, ReadOnlySpan<int> parents,
        float stiffiness, float gravityPower, Vector3 gravityDir, float dragForce, float hitRadius, int[] colliderGroups, int centerNode)
    {
        ArgumentNullException.ThrowIfNull(rootNodes);
        ArgumentNullException.ThrowIfNull(colliderGroups);
        int n = parents.Length;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new List<int>();
        for (int i = 0; i < n; i++)
        {
            int p = parents[i];
            if (p >= 0 && p < n) children[p].Add(i);
        }

        var chains = new List<SpringChainSpec>();
        var stack = new Stack<(int Node, List<SpringJointSpec> Current)>();
        foreach (int root in rootNodes)
        {
            if (root < 0 || root >= n) throw new ArgumentOutOfRangeException(nameof(rootNodes), root, "VRM 0.x bone group root is not a node index");
            stack.Push((root, new List<SpringJointSpec>()));
            while (stack.Count > 0)
            {
                var (node, current) = stack.Pop();
                current.Add(new SpringJointSpec(node, hitRadius, stiffiness, gravityPower, gravityDir, dragForce));
                var kids = children[node];
                if (kids.Count == 0)
                {
                    chains.Add(new SpringChainSpec($"{comment}#{chains.Count}", current.ToArray(), colliderGroups, centerNode, SimulateLastJoint: true));
                    continue;
                }
                // first child continues this chain; other children start a branch that begins at the branching joint
                for (int k = kids.Count - 1; k >= 1; k--)
                    stack.Push((kids[k], new List<SpringJointSpec> { current[^1] }));
                stack.Push((kids[0], current));
            }
        }
        return chains.ToArray();
    }
}

/// <summary>Wind applied to every spring joint as an extra external force (world units per second, like gravity).</summary>
public readonly record struct SpringWind(Vector3 Direction, float Strength, float GustStrength, float GustFrequencyHz, int Seed)
{
    public static SpringWind None => new(Vector3.UnitX, 0f, 0f, 0.3f, 0);

    /// <summary>A soft drifting breeze for the hologram look (side wind with slow gusts).</summary>
    public static SpringWind HologramBreeze => new(Vector3.Normalize(new Vector3(-1f, 0.15f, -0.35f)), 0.25f, 0.55f, 0.35f, 7);
}
