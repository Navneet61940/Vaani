using System.Numerics;
using VAANI.Render.Device;
using VAANI.Render.Model;
using VAANI.Render.Shaders;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace VAANI.Render.Vrm;

/// <summary>
/// GPU copy of a VRM scene: per draw an immutable vertex/index buffer, dense morph delta StructuredBuffers (when the mesh has
/// targets) and a dynamic cbuffer with the ACTIVE morph list; per skin a dynamic StructuredBuffer palette (no joint-count cbuffer
/// limit). <see cref="UploadFrame"/> once per frame after the scene update, then <see cref="BindDraw"/> + <see cref="Draw"/> per
/// pass. All D3D objects are tracked on <see cref="D3DDevice.Resources"/>; <see cref="Dispose"/> releases everything.
/// Allocation-free per frame.
/// </summary>
public sealed class VrmGpuScene : IDisposable
{
    private const int MorphCbSize = 16 + VrmShaderSource.MaxActiveMorphs / 2 * 16;

    private readonly D3DDevice _device;
    private readonly IAvatarScene _scene;
    private readonly ID3D11Buffer?[] _vb, _ib, _morphPos, _morphNrm, _morphCb;
    private readonly ID3D11ShaderResourceView?[] _morphPosSrv, _morphNrmSrv;
    private readonly uint[] _indexCount;
    private readonly int[] _vertexCount;
    private readonly ID3D11Buffer?[] _palette;
    private readonly ID3D11ShaderResourceView?[] _paletteSrv;
    private readonly int[] _skinFirstDraw;
    private readonly int[] _skinJointCount;
    private readonly float[] _activeScratch = new float[VrmShaderSource.MaxActiveMorphs * 2];
    private bool _disposed;

    private VrmGpuScene(D3DDevice device, IAvatarScene scene)
    {
        _device = device;
        _scene = scene;
        int n = scene.Draws.Count;
        _vb = new ID3D11Buffer?[n]; _ib = new ID3D11Buffer?[n];
        _morphPos = new ID3D11Buffer?[n]; _morphNrm = new ID3D11Buffer?[n]; _morphCb = new ID3D11Buffer?[n];
        _morphPosSrv = new ID3D11ShaderResourceView?[n]; _morphNrmSrv = new ID3D11ShaderResourceView?[n];
        _indexCount = new uint[n];
        _vertexCount = new int[n];
        int skins = scene.Model.Skins.Count;
        _palette = new ID3D11Buffer?[skins];
        _paletteSrv = new ID3D11ShaderResourceView?[skins];
        _skinFirstDraw = new int[skins];
        _skinJointCount = new int[skins];
        Array.Fill(_skinFirstDraw, -1);
    }

    public int DrawCount => _indexCount.Length;
    public D3DDevice Device => _device;
    public IAvatarScene Scene => _scene;

    public static VrmGpuScene Create(D3DDevice device, IAvatarScene scene)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(scene);
        device.ThrowIfDisposed();
        var g = new VrmGpuScene(device, scene);
        var d = device.Device;
        var t = device.Resources;
        try
        {
            for (int i = 0; i < scene.Draws.Count; i++)
            {
                var prim = scene.Draws[i].Primitive;
                g._vertexCount[i] = prim.Vertices.Length;
                g._indexCount[i] = (uint)prim.Indices.Length;
                g._vb[i] = t.Track(d.CreateBuffer(new ReadOnlySpan<SkinnedVertex>(prim.Vertices), BindFlags.VertexBuffer, ResourceUsage.Immutable,
                    CpuAccessFlags.None, ResourceOptionFlags.None, (uint)(prim.Vertices.Length * SkinnedVertex.SizeInBytes), 0), $"VrmGpuScene.VB[{i}]");
                g._ib[i] = t.Track(d.CreateBuffer(new ReadOnlySpan<uint>(prim.Indices), BindFlags.IndexBuffer, ResourceUsage.Immutable,
                    CpuAccessFlags.None, ResourceOptionFlags.None, (uint)(prim.Indices.Length * 4), 0), $"VrmGpuScene.IB[{i}]");
                if (prim.Morphs is { Count: > 0 } m)
                {
                    (g._morphPos[i], g._morphPosSrv[i]) = Structured(device, m.PositionDeltas, $"VrmGpuScene.MorphPos[{i}]");
                    (g._morphNrm[i], g._morphNrmSrv[i]) = Structured(device, m.NormalDeltas, $"VrmGpuScene.MorphNrm[{i}]");
                }
                g._morphCb[i] = t.Track(d.CreateBuffer(new BufferDescription(MorphCbSize, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
                    CpuAccessFlags.Write, ResourceOptionFlags.None, 0)), $"VrmGpuScene.MorphCB[{i}]");
                int s = prim.SkinIndex;
                if (g._skinFirstDraw[s] < 0) g._skinFirstDraw[s] = i;
            }
            for (int s = 0; s < g._palette.Length; s++)
            {
                int joints = scene.Model.Skins[s].JointNodes.Length;
                g._skinJointCount[s] = joints;
                g._palette[s] = t.Track(d.CreateBuffer(new BufferDescription((uint)(joints * 64), BindFlags.ShaderResource, ResourceUsage.Dynamic,
                    CpuAccessFlags.Write, ResourceOptionFlags.BufferStructured, 64)), $"VrmGpuScene.Palette[{s}]");
                g._paletteSrv[s] = t.Track(d.CreateShaderResourceView(g._palette[s]!,
                    new ShaderResourceViewDescription(g._palette[s]!, Format.Unknown, 0, (uint)joints, BufferExtendedShaderResourceViewFlags.None)),
                    $"VrmGpuScene.PaletteSRV[{s}]");
            }
        }
        catch (SharpGenException ex)
        {
            g.Dispose();
            throw new RenderDeviceException("VrmGpuScene.Create", ex.ResultCode.Code, ex.Message, ex);
        }
        catch
        {
            g.Dispose();
            throw;
        }
        g.UploadFrame();
        return g;
    }

    private static (ID3D11Buffer, ID3D11ShaderResourceView) Structured(D3DDevice device, Vector3[] data, string label)
    {
        var t = device.Resources;
        var buffer = t.Track(device.Device.CreateBuffer(new ReadOnlySpan<Vector3>(data), BindFlags.ShaderResource, ResourceUsage.Immutable,
            CpuAccessFlags.None, ResourceOptionFlags.BufferStructured, (uint)data.Length * 12, 12), label);
        try
        {
            var srv = t.Track(device.Device.CreateShaderResourceView(buffer,
                new ShaderResourceViewDescription(buffer, Format.Unknown, 0, (uint)data.Length, BufferExtendedShaderResourceViewFlags.None)), label + ".SRV");
            return (buffer, srv);
        }
        catch
        {
            t.Release(ref buffer!);
            throw;
        }
    }

    public uint IndexCount(int drawIndex) => _indexCount[drawIndex];

    /// <summary>Number of non-zero morph weights uploaded for a draw in the last <see cref="UploadFrame"/>.</summary>
    public int ActiveMorphCount(int drawIndex) => _lastActive is { } a ? a[drawIndex] : 0;
    private int[]? _lastActive;

    /// <summary>Uploads every skin palette and every draw's active morph list from the scene's current frame.</summary>
    public unsafe void UploadFrame()
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        _lastActive ??= new int[DrawCount];
        for (int s = 0; s < _palette.Length; s++)
        {
            int draw = _skinFirstDraw[s];
            if (draw < 0) continue;
            var pal = _scene.Draws[draw].Palette;
            var mapped = ctx.Map(_palette[s]!, MapMode.WriteDiscard, MapFlags.None);
            try
            {
                fixed (Matrix4x4* src = pal)
                    Buffer.MemoryCopy(src, (void*)mapped.DataPointer, _skinJointCount[s] * 64L, pal.Length * 64L);
            }
            finally { ctx.Unmap(_palette[s]!, 0); }
        }
        for (int i = 0; i < DrawCount; i++)
        {
            var weights = _scene.Draws[i].MorphWeights;
            int active = 0;
            if (_morphPos[i] != null)
            {
                for (int tIdx = 0; tIdx < weights.Length && active < VrmShaderSource.MaxActiveMorphs; tIdx++)
                {
                    float w = weights[tIdx];
                    if (w == 0f) continue;
                    _activeScratch[active * 2] = tIdx;
                    _activeScratch[active * 2 + 1] = w;
                    active++;
                }
            }
            _lastActive[i] = active;
            var mapped = ctx.Map(_morphCb[i]!, MapMode.WriteDiscard, MapFlags.None);
            try
            {
                uint* head = (uint*)mapped.DataPointer;
                head[0] = (uint)active;
                head[1] = (uint)_vertexCount[i];
                head[2] = 0; head[3] = 0;
                fixed (float* src = _activeScratch)
                    Buffer.MemoryCopy(src, head + 4, MorphCbSize - 16, active * 2 * sizeof(float));
            }
            finally { ctx.Unmap(_morphCb[i]!, 0); }
        }
    }

    /// <summary>Binds the draw's vertex/index buffers (triangle list) and the VS resources of <see cref="VrmShaderSource.SkinningLibrary"/>
    /// (t0 palette, t1/t2 morph deltas, b3 active morphs). Shaders, input layout, b0-b2 and states are the caller's.</summary>
    public void BindDraw(int drawIndex)
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        int skin = _scene.Draws[drawIndex].SkinIndex;
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetVertexBuffer(0, _vb[drawIndex]!, SkinnedVertex.SizeInBytes, 0);
        ctx.IASetIndexBuffer(_ib[drawIndex]!, Format.R32_UInt, 0);
        ctx.VSSetShaderResource(0, _paletteSrv[skin]!);
        if (_morphPosSrv[drawIndex] != null)
        {
            ctx.VSSetShaderResource(1, _morphPosSrv[drawIndex]!);
            ctx.VSSetShaderResource(2, _morphNrmSrv[drawIndex]!);
        }
        else
        {
            ctx.VSUnsetShaderResources(1, 2);
        }
        ctx.VSSetConstantBuffer(3, _morphCb[drawIndex]!);
    }

    public void Draw(int drawIndex)
    {
        ThrowIfDisposed();
        _device.Context.DrawIndexed(_indexCount[drawIndex], 0, 0);
    }

    /// <summary>Input layout for a VS that uses <c>VrmVertexInput</c>. Tracked on the device; the caller releases it.</summary>
    public ID3D11InputLayout CreateInputLayout(byte[] vertexShaderBytecode)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(vertexShaderBytecode);
        return _device.Resources.Track(_device.Device.CreateInputLayout(AvatarDrawPass.InputElements, vertexShaderBytecode), "VrmGpuScene.InputLayout");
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
        if (_device.IsDisposed) return;
        var t = _device.Resources;
        for (int i = 0; i < _vb.Length; i++)
        {
            t.Release(ref _morphPosSrv[i]); t.Release(ref _morphNrmSrv[i]);
            t.Release(ref _morphPos[i]); t.Release(ref _morphNrm[i]); t.Release(ref _morphCb[i]);
            t.Release(ref _ib[i]); t.Release(ref _vb[i]);
        }
        for (int s = 0; s < _palette.Length; s++) { t.Release(ref _paletteSrv[s]); t.Release(ref _palette[s]); }
    }
}
