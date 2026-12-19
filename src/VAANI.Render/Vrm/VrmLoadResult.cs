namespace VAANI.Render.Vrm;

/// <summary>Why a VRM could not be loaded. Every loader failure maps to exactly one value; nothing escapes untyped.</summary>
public enum VrmLoadError
{
    None = 0,
    FileNotFound,
    /// <summary>File (or JSON chunk) larger than <see cref="VrmLoadLimits"/> allow.</summary>
    FileTooLarge,
    /// <summary>Not a GLB container (VRM files are GLB).</summary>
    NotGlb,
    /// <summary>GLB container truncated / inconsistent chunk lengths.</summary>
    Truncated,
    /// <summary>The JSON chunk is not valid JSON (or nests too deep).</summary>
    InvalidJson,
    /// <summary>Valid glTF but neither VRMC_vrm (1.0) nor VRM (0.x) extension.</summary>
    NotVrm,
    /// <summary>VRMC_vrm specVersion other than 1.0.</summary>
    UnsupportedVrmVersion,
    /// <summary>A count exceeds <see cref="VrmLoadLimits"/> (nodes, vertices, joints per skin, morph targets, expressions, ...).</summary>
    LimitExceeded,
    /// <summary>Node hierarchy has a cycle or a node with two parents.</summary>
    CyclicNodeHierarchy,
    /// <summary>Required humanoid bones (hips, head) missing, or a bone references an invalid node.</summary>
    InvalidHumanoid,
    /// <summary>Skin data invalid (joint index out of range, singular inverse bind matrix, zero-weight skinned vertex).</summary>
    InvalidSkin,
    /// <summary>Geometry invalid (NaN/Inf positions, index out of range, non-triangle primitive, count mismatch).</summary>
    InvalidGeometry,
    /// <summary>Expression invalid (bind to a missing mesh/target, NaN weight, duplicate name).</summary>
    InvalidExpression,
    /// <summary>Spring-bone / collider / constraint data invalid (bad node, chain not ancestor-ordered, NaN parameters).</summary>
    InvalidSpringBone,
    /// <summary>glTF content SharpGLTF rejects, or anything else malformed.</summary>
    Malformed,
}

/// <summary>Size and count caps checked BEFORE big allocations (from the JSON, then again on the real data).</summary>
public sealed record VrmLoadLimits
{
    public long MaxFileBytes { get; init; } = 512L * 1024 * 1024;
    public int MaxJsonBytes { get; init; } = 64 * 1024 * 1024;
    public int MaxJsonDepth { get; init; } = 128;
    public int MaxNodes { get; init; } = 8192;
    public int MaxMeshes { get; init; } = 512;
    public int MaxPrimitives { get; init; } = 2048;
    public int MaxSkins { get; init; } = 256;
    /// <summary>Joints per skin. The VRM pass uploads palettes through a StructuredBuffer, so this is not a shader cbuffer limit.</summary>
    public int MaxJointsPerSkin { get; init; } = 1024;
    public long MaxTotalVertices { get; init; } = 4_000_000;
    public long MaxTotalIndices { get; init; } = 12_000_000;
    public int MaxMorphTargetsPerMesh { get; init; } = 256;
    public long MaxMorphDeltaBytes { get; init; } = 768L * 1024 * 1024;
    public int MaxMaterials { get; init; } = 512;
    public int MaxExpressions { get; init; } = 1024;
    public int MaxSpringJoints { get; init; } = 8192;
    public int MaxColliders { get; init; } = 2048;

    public static VrmLoadLimits Default { get; } = new();
}

/// <summary>Result of <see cref="VrmLoader.Load"/>: either a model or a typed error with a human-readable reason.</summary>
public sealed record VrmLoadResult(VrmModel? Model, VrmLoadError Error, string Message)
{
    public bool Success => Model is not null && Error == VrmLoadError.None;
    public static VrmLoadResult Ok(VrmModel model) => new(model, VrmLoadError.None, "loaded");
    public static VrmLoadResult Fail(VrmLoadError error, string message) => new(null, error, message);
}

/// <summary>Typed load failure (thrown by <see cref="VrmLoader.LoadOrThrow"/> and inside the loader; mapped to a result by Load).</summary>
public sealed class VrmLoadException : Exception
{
    public VrmLoadException(VrmLoadError error, string message, Exception? inner = null) : base($"{error}: {message}", inner)
    {
        Error = error;
        Reason = message;
    }

    public VrmLoadError Error { get; }
    public string Reason { get; }
}
