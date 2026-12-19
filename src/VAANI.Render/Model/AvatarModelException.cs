namespace VAANI.Render.Model;

/// <summary>Why an avatar model could not be loaded. Every loader failure maps to exactly one of these.</summary>
public enum AvatarModelError
{
    /// <summary>The path does not exist.</summary>
    FileNotFound,
    /// <summary>The file is neither a GLB container (magic "glTF") nor glTF JSON (empty files and random bytes land here).</summary>
    NotGltf,
    /// <summary>The file claims to be glTF/GLB but is truncated, inconsistent or fails glTF validation.</summary>
    Malformed,
    /// <summary>No scene node references a mesh: there is nothing to draw.</summary>
    NoMesh,
    /// <summary>The skinning setup is not supported (more than one distinct skin across the drawn meshes).</summary>
    UnsupportedSkin,
    /// <summary>More palette joints than the vertex shader palette holds (<see cref="GltfAvatarLoader.MaxJoints"/>).</summary>
    TooManyJoints,
    /// <summary>A primitive is not a triangle list/strip/fan (points/lines are not an avatar surface).</summary>
    UnsupportedPrimitive,
    /// <summary>More distinct morph targets than the vertex shader weight table holds (<see cref="GltfAvatarLoader.MaxMorphTargets"/>).</summary>
    TooManyMorphTargets,
}

/// <summary>Typed loader failure. SharpGLTF / IO exceptions never leak raw: they are wrapped here as <see cref="Exception.InnerException"/>.</summary>
public sealed class AvatarModelException : Exception
{
    public AvatarModelException(AvatarModelError error, string message, Exception? inner = null)
        : base($"{error}: {message}", inner)
    {
        Error = error;
    }

    public AvatarModelError Error { get; }
}
