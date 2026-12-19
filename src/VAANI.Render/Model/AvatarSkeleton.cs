using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>
/// Node hierarchy + skin of an avatar.
/// <para><see cref="Nodes"/> holds ALL glTF nodes, list index == glTF node index.</para>
/// <para><see cref="JointNodeIndices"/>[j] is the node driving palette slot j; palette[j] = InverseBindMatrices[j] * World[JointNodeIndices[j]]
/// (row-vector convention). The first <see cref="SkinJointCount"/> slots are the glTF skin joints in skin order. Slots after that exist only
/// when the model has UNSKINNED meshes: each such mesh node gets one slot (see <see cref="GltfAvatarLoader"/> for the exact baking rule).</para>
/// </summary>
public sealed class AvatarSkeleton
{
    private readonly Dictionary<string, int> _byName;

    public AvatarSkeleton(IReadOnlyList<SkeletonNode> nodes, int[] jointNodeIndices, Matrix4x4[] inverseBindMatrices, int skinnedMeshNodeIndex, int skinJointCount)
    {
        ArgumentNullException.ThrowIfNull(nodes);
        ArgumentNullException.ThrowIfNull(jointNodeIndices);
        ArgumentNullException.ThrowIfNull(inverseBindMatrices);
        if (jointNodeIndices.Length != inverseBindMatrices.Length)
            throw new ArgumentException("jointNodeIndices and inverseBindMatrices must have the same length", nameof(inverseBindMatrices));
        if (skinJointCount < 0 || skinJointCount > jointNodeIndices.Length)
            throw new ArgumentOutOfRangeException(nameof(skinJointCount));
        for (int i = 0; i < nodes.Count; i++)
        {
            if (nodes[i].Index != i) throw new ArgumentException($"node at list position {i} has Index {nodes[i].Index}", nameof(nodes));
            int p = nodes[i].ParentIndex;
            if (p < -1 || p >= nodes.Count || p == i) throw new ArgumentException($"node {i} has invalid parent {p}", nameof(nodes));
        }
        foreach (int j in jointNodeIndices)
            if (j < 0 || j >= nodes.Count) throw new ArgumentException($"joint node index {j} out of range", nameof(jointNodeIndices));
        if (skinnedMeshNodeIndex < -1 || skinnedMeshNodeIndex >= nodes.Count)
            throw new ArgumentOutOfRangeException(nameof(skinnedMeshNodeIndex));

        Nodes = nodes;
        JointNodeIndices = jointNodeIndices;
        InverseBindMatrices = inverseBindMatrices;
        SkinnedMeshNodeIndex = skinnedMeshNodeIndex;
        SkinJointCount = skinJointCount;
        TopologicalOrder = BuildTopologicalOrder(nodes);

        _byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < nodes.Count; i++)
            _byName.TryAdd(nodes[i].Name, i); // first node wins for duplicate names (glTF does not require unique names)
    }

    /// <summary>Convenience overload: every palette slot is a skin joint.</summary>
    public AvatarSkeleton(IReadOnlyList<SkeletonNode> nodes, int[] jointNodeIndices, Matrix4x4[] inverseBindMatrices, int skinnedMeshNodeIndex)
        : this(nodes, jointNodeIndices, inverseBindMatrices, skinnedMeshNodeIndex, jointNodeIndices.Length)
    {
    }

    public IReadOnlyList<SkeletonNode> Nodes { get; }
    public int[] JointNodeIndices { get; }
    public Matrix4x4[] InverseBindMatrices { get; }
    /// <summary>First node that carries both a mesh and a skin; -1 when the model has no skinned mesh.</summary>
    public int SkinnedMeshNodeIndex { get; }
    /// <summary>Number of glTF skin joints (palette slots 0..SkinJointCount-1). Extra slots are unskinned-mesh attachment slots.</summary>
    public int SkinJointCount { get; }
    /// <summary>Palette length the renderer must provide (= JointNodeIndices.Length).</summary>
    public int PaletteLength => JointNodeIndices.Length;
    /// <summary>Every node index exactly once, parents before children.</summary>
    public int[] TopologicalOrder { get; }

    /// <summary>Exact, ordinal (case-sensitive) name lookup; -1 when missing.</summary>
    public int FindNode(string name) => name is not null && _byName.TryGetValue(name, out int i) ? i : -1;

    /// <summary>A fresh copy of every node's local rest transform (index = node index).</summary>
    public NodeTransform[] CreateRestPose()
    {
        var pose = new NodeTransform[Nodes.Count];
        for (int i = 0; i < pose.Length; i++) pose[i] = Nodes[i].LocalRest;
        return pose;
    }

    private static int[] BuildTopologicalOrder(IReadOnlyList<SkeletonNode> nodes)
    {
        int n = nodes.Count;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new List<int>();
        var order = new List<int>(n);
        var queue = new Queue<int>();
        for (int i = 0; i < n; i++)
        {
            if (nodes[i].ParentIndex < 0) queue.Enqueue(i);
            else children[nodes[i].ParentIndex].Add(i);
        }
        while (queue.Count > 0)
        {
            int i = queue.Dequeue();
            order.Add(i);
            foreach (int c in children[i]) queue.Enqueue(c);
        }
        if (order.Count != n)
            throw new ArgumentException($"node hierarchy has a cycle: only {order.Count} of {n} nodes reachable from roots", nameof(nodes));
        return order.ToArray();
    }
}
