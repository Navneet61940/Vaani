namespace VAANI.Render.Model;

/// <summary>One glTF node. <see cref="Index"/> is the glTF node index; <see cref="ParentIndex"/> is -1 for roots.</summary>
public sealed record SkeletonNode(int Index, string Name, int ParentIndex, NodeTransform LocalRest);
