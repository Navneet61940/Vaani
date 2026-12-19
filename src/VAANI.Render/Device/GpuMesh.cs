using System.Numerics;
using VAANI.Render.Model;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace VAANI.Render.Device;

/// <summary>
/// Immutable GPU copy of one skinned primitive: a <see cref="SkinnedVertex"/> vertex buffer (64-byte stride), a
/// 32-bit index buffer (triangle list) and, when the primitive has morph targets, two StructuredBuffer&lt;float3&gt;
/// SRVs (position / normal deltas, layout [target * VertexCount + vertex], read in the vertex shader by SV_VertexID).
/// </summary>
public sealed class GpuMesh : IDisposable
{
    private readonly D3DDevice _device;
    private ID3D11Buffer? _vertexBuffer;
    private ID3D11Buffer? _indexBuffer;
    private ID3D11Buffer? _morphPositionBuffer;
    private ID3D11Buffer? _morphNormalBuffer;
    private ID3D11ShaderResourceView? _morphPositionSrv;
    private ID3D11ShaderResourceView? _morphNormalSrv;
    private bool _disposed;

    private GpuMesh(D3DDevice device, int vertexCount, int indexCount, int morphTargetCount, int maxJointIndex)
    {
        _device = device;
        VertexCount = vertexCount;
        IndexCount = indexCount;
        MorphTargetCount = morphTargetCount;
        MaxJointIndex = maxJointIndex;
    }

    public int VertexCount { get; }
    public int IndexCount { get; }
    public int MorphTargetCount { get; }

    /// <summary>Highest joint index referenced with a non-zero weight (-1 when no vertex is skinned). Draw requires palette.Length &gt; this.</summary>
    public int MaxJointIndex { get; }

    internal ID3D11Buffer VertexBuffer { get { ThrowIfDisposed(); return _vertexBuffer!; } }
    internal ID3D11Buffer IndexBuffer { get { ThrowIfDisposed(); return _indexBuffer!; } }
    internal ID3D11ShaderResourceView? MorphPositionSrv { get { ThrowIfDisposed(); return _morphPositionSrv; } }
    internal ID3D11ShaderResourceView? MorphNormalSrv { get { ThrowIfDisposed(); return _morphNormalSrv; } }

    public static GpuMesh Create(D3DDevice device, ReadOnlySpan<SkinnedVertex> vertices, ReadOnlySpan<uint> indices, MorphTargetSet? morphs)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        if (vertices.IsEmpty) throw new ArgumentException("A mesh needs at least one vertex.", nameof(vertices));
        if (indices.IsEmpty || indices.Length % 3 != 0)
            throw new ArgumentException($"Index count must be a positive multiple of 3 (triangle list), got {indices.Length}.", nameof(indices));
        for (int i = 0; i < indices.Length; i++)
        {
            if (indices[i] >= (uint)vertices.Length)
                throw new ArgumentException($"Index {i} = {indices[i]} is out of range for {vertices.Length} vertices.", nameof(indices));
        }

        int maxJoint = -1;
        for (int i = 0; i < vertices.Length; i++)
        {
            ref readonly var v = ref vertices[i];
            maxJoint = MaxJoint(maxJoint, v.Joint0, v.Weights.X, i);
            maxJoint = MaxJoint(maxJoint, v.Joint1, v.Weights.Y, i);
            maxJoint = MaxJoint(maxJoint, v.Joint2, v.Weights.Z, i);
            maxJoint = MaxJoint(maxJoint, v.Joint3, v.Weights.W, i);
        }

        int morphCount = morphs?.Count ?? 0;
        if (morphs is not null)
        {
            if (morphs.VertexCount != vertices.Length)
                throw new ArgumentException($"Morph set has {morphs.VertexCount} vertices but the mesh has {vertices.Length}.", nameof(morphs));
            if (morphCount > AvatarDrawPass.MaxMorphTargets)
                throw new ArgumentException($"Mesh has {morphCount} morph targets; the avatar pass supports at most {AvatarDrawPass.MaxMorphTargets}.", nameof(morphs));
        }

        var mesh = new GpuMesh(device, vertices.Length, indices.Length, morphCount, maxJoint);
        var d = device.Device;
        var t = device.Resources;
        try
        {
            mesh._vertexBuffer = t.Track(d.CreateBuffer(vertices, BindFlags.VertexBuffer, ResourceUsage.Immutable,
                CpuAccessFlags.None, ResourceOptionFlags.None, (uint)(vertices.Length * SkinnedVertex.SizeInBytes), 0), "GpuMesh.VertexBuffer");
            mesh._indexBuffer = t.Track(d.CreateBuffer(indices, BindFlags.IndexBuffer, ResourceUsage.Immutable,
                CpuAccessFlags.None, ResourceOptionFlags.None, (uint)(indices.Length * sizeof(uint)), 0), "GpuMesh.IndexBuffer");

            if (morphCount > 0)
            {
                (mesh._morphPositionBuffer, mesh._morphPositionSrv) = CreateStructured(device, morphs!.PositionDeltas, "GpuMesh.MorphPosition");
                (mesh._morphNormalBuffer, mesh._morphNormalSrv) = CreateStructured(device, morphs.NormalDeltas, "GpuMesh.MorphNormal");
            }
        }
        catch (SharpGenException ex)
        {
            mesh.Dispose();
            throw new RenderDeviceException("GpuMesh.Create", ex.ResultCode.Code, ex.Message, ex);
        }
        return mesh;
    }

    private static int MaxJoint(int current, uint joint, float weight, int vertex)
    {
        if (weight == 0f) return current;
        if (joint >= AvatarDrawPass.MaxJoints)
            throw new ArgumentException($"Vertex {vertex} references joint {joint} with weight {weight}; the avatar pass supports joints 0..{AvatarDrawPass.MaxJoints - 1}.", "vertices");
        return Math.Max(current, (int)joint);
    }

    private static (ID3D11Buffer, ID3D11ShaderResourceView) CreateStructured(D3DDevice device, Vector3[] data, string label)
    {
        const uint stride = 12; // float3
        var t = device.Resources;
        var buffer = t.Track(device.Device.CreateBuffer(new ReadOnlySpan<Vector3>(data), BindFlags.ShaderResource,
            ResourceUsage.Immutable, CpuAccessFlags.None, ResourceOptionFlags.BufferStructured,
            (uint)data.Length * stride, stride), label + ".Buffer");
        try
        {
            var srvDesc = new ShaderResourceViewDescription(buffer, Format.Unknown, 0, (uint)data.Length, BufferExtendedShaderResourceViewFlags.None);
            var srv = t.Track(device.Device.CreateShaderResourceView(buffer, srvDesc), label + ".SRV");
            return (buffer, srv);
        }
        catch
        {
            t.Release(ref buffer!);
            throw;
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _device.ThrowIfDisposed();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var t = _device.Resources;
        t.Release(ref _morphPositionSrv);
        t.Release(ref _morphNormalSrv);
        t.Release(ref _morphPositionBuffer);
        t.Release(ref _morphNormalBuffer);
        t.Release(ref _indexBuffer);
        t.Release(ref _vertexBuffer);
    }
}
