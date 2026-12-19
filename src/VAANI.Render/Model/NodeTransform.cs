using System.Numerics;

namespace VAANI.Render.Model;

/// <summary>Local TRS of a node. Row-vector convention (v' = v * M): <see cref="ToMatrix"/> = Scale * Rotation * Translation.</summary>
public readonly record struct NodeTransform(Vector3 Translation, Quaternion Rotation, Vector3 Scale)
{
    public static NodeTransform Identity { get; } = new(Vector3.Zero, Quaternion.Identity, Vector3.One);

    public Matrix4x4 ToMatrix() =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);
}
