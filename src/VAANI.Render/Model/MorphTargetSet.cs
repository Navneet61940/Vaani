using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>Morph (blend shape) deltas of one primitive. Layout: [target * VertexCount + vertex].</summary>
public sealed class MorphTargetSet
{
    public MorphTargetSet(IReadOnlyList<string> names, int vertexCount, Vector3[] positionDeltas, Vector3[] normalDeltas)
    {
        if (positionDeltas.Length != names.Count * vertexCount) throw new ArgumentException("positionDeltas length must be Count * VertexCount", nameof(positionDeltas));
        if (normalDeltas.Length != names.Count * vertexCount) throw new ArgumentException("normalDeltas length must be Count * VertexCount", nameof(normalDeltas));
        Names = names; VertexCount = vertexCount; PositionDeltas = positionDeltas; NormalDeltas = normalDeltas;
    }
    public IReadOnlyList<string> Names { get; }
    public int VertexCount { get; }
    public Vector3[] PositionDeltas { get; }
    public Vector3[] NormalDeltas { get; }   // zeros when the target has no NORMAL deltas
    public int Count => Names.Count;
}
