using System.Numerics;
using System.Runtime.CompilerServices;
using VAANI.Render.Model;
using VAANI.Render.Shaders;
using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace VAANI.Render.Device;

/// <summary>
/// The skinned avatar draw: input layout for <see cref="SkinnedVertex"/>, the four constant buffers of
/// <see cref="AvatarShaderSource"/>, cull-none rasteriser (the asset is doubleSided; glTF front faces are CCW), depth test
/// LESS with writes, straight alpha blend. <see cref="Draw"/> renders into whatever target is currently bound
/// (<see cref="OffscreenTarget.Bind"/> / <see cref="SwapChainTarget.Bind"/>). Per-frame path is allocation-free.
/// </summary>
public sealed class AvatarDrawPass : IDisposable
{
    public const int MaxJoints = 128;
    public const int MaxMorphTargets = 64;

    private const int SkinConstantsSize = MaxJoints * 64;          // row_major float4x4[128]
    private const int MorphConstantsSize = MaxMorphTargets * 4 + 16; // float4[16] + uint + uint3 pad

    private readonly D3DDevice _device;
    private readonly Matrix4x4[] _paletteScratch = new Matrix4x4[MaxJoints];
    private readonly float[] _morphScratch = new float[MaxMorphTargets];
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private ID3D11InputLayout? _layout;
    private ID3D11Buffer? _frameCb;
    private ID3D11Buffer? _materialCb;
    private ID3D11Buffer? _skinCb;
    private ID3D11Buffer? _morphCb;
    private ID3D11RasterizerState? _rasterizer;
    private ID3D11DepthStencilState? _depthState;
    private ID3D11BlendState? _blendState;
    private ID3D11SamplerState? _sampler;
    private bool _disposed;

    private AvatarDrawPass(D3DDevice device) => _device = device;

    /// <summary>Compiles <see cref="AvatarShaderSource.Hlsl"/> and creates the pipeline state.</summary>
    public static AvatarDrawPass Create(D3DDevice device) => Create(device, AvatarShaderSource.Hlsl, AvatarShaderSource.SourceName);

    /// <summary>Creates the pass from custom HLSL with the same entry points / registers. Throws <see cref="ShaderCompileException"/> on compile errors.</summary>
    public static AvatarDrawPass Create(D3DDevice device, string hlsl, string sourceName)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        var vsCode = ShaderCompiler.CompileOrThrow(hlsl, AvatarShaderSource.VertexEntryPoint, AvatarShaderSource.VertexProfile, sourceName);
        var psCode = ShaderCompiler.CompileOrThrow(hlsl, AvatarShaderSource.PixelEntryPoint, AvatarShaderSource.PixelProfile, sourceName);

        var pass = new AvatarDrawPass(device);
        var d = device.Device;
        var t = device.Resources;
        try
        {
            pass._vs = t.Track(d.CreateVertexShader(vsCode), "AvatarDrawPass.VS");
            pass._ps = t.Track(d.CreatePixelShader(psCode), "AvatarDrawPass.PS");
            pass._layout = t.Track(d.CreateInputLayout(InputElements, vsCode), "AvatarDrawPass.InputLayout");

            pass._frameCb = t.Track(CreateDynamicCb(d, FrameConstants.SizeInBytes), "AvatarDrawPass.FrameCB");
            pass._materialCb = t.Track(CreateDynamicCb(d, MaterialConstants.SizeInBytes), "AvatarDrawPass.MaterialCB");
            pass._skinCb = t.Track(CreateDynamicCb(d, SkinConstantsSize), "AvatarDrawPass.SkinCB");
            pass._morphCb = t.Track(CreateDynamicCb(d, MorphConstantsSize), "AvatarDrawPass.MorphCB");

            pass._rasterizer = t.Track(d.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = FillMode.Solid,
                CullMode = CullMode.None,            // doubleSided material: both faces drawn, PS flips the normal of back faces
                FrontCounterClockwise = true,        // glTF front faces are counter-clockwise
                DepthClipEnable = true,
                MultisampleEnable = true,
                AntialiasedLineEnable = false,
                ScissorEnable = false,
            }), "AvatarDrawPass.Rasterizer");
            pass._depthState = t.Track(d.CreateDepthStencilState(
                new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.Less)), "AvatarDrawPass.DepthState");

            var blend = new BlendDescription { AlphaToCoverageEnable = false, IndependentBlendEnable = false };
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.SourceAlpha,
                DestinationBlend = Blend.InverseSourceAlpha,
                BlendOperation = BlendOperation.Add,
                SourceBlendAlpha = Blend.One,
                DestinationBlendAlpha = Blend.InverseSourceAlpha,
                BlendOperationAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            pass._blendState = t.Track(d.CreateBlendState(blend), "AvatarDrawPass.Blend");
            pass._sampler = t.Track(d.CreateSamplerState(SamplerDescription.LinearWrap), "AvatarDrawPass.Sampler");
        }
        catch (SharpGenException ex)
        {
            pass.Dispose();
            throw new RenderDeviceException("AvatarDrawPass.Create", ex.ResultCode.Code, ex.Message, ex);
        }
        return pass;
    }

    /// <summary>D3D11 input layout matching the fixed 64-byte <see cref="SkinnedVertex"/>.</summary>
    public static readonly InputElementDescription[] InputElements =
    {
        new("POSITION", 0, Format.R32G32B32_Float, 0, 0),
        new("NORMAL", 0, Format.R32G32B32_Float, 12, 0),
        new("TEXCOORD", 0, Format.R32G32_Float, 24, 0),
        new("BLENDINDICES", 0, Format.R32G32B32A32_UInt, 32, 0),
        new("BLENDWEIGHT", 0, Format.R32G32B32A32_Float, 48, 0),
    };

    private static ID3D11Buffer CreateDynamicCb(ID3D11Device d, int size) =>
        d.CreateBuffer(new BufferDescription((uint)size, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
            CpuAccessFlags.Write, ResourceOptionFlags.None, 0));

    /// <summary>
    /// Draws <paramref name="mesh"/> into the currently bound target.
    /// <paramref name="palette"/>: skinning matrices (InverseBind * JointWorld), at most <see cref="MaxJoints"/> and more than
    /// <see cref="GpuMesh.MaxJointIndex"/>. <paramref name="morphWeights"/>: at most <see cref="MaxMorphTargets"/>; entries past
    /// the mesh's morph count must be zero. <paramref name="baseColor"/> is required when material.HasBaseColorTexture != 0.
    /// Never truncates silently: violations throw <see cref="ArgumentException"/>.
    /// </summary>
    public unsafe void Draw(GpuMesh mesh, in FrameConstants frame, ReadOnlySpan<Matrix4x4> palette, ReadOnlySpan<float> morphWeights,
        in MaterialConstants material, GpuTexture? baseColor)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _device.ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(mesh);
        if (palette.Length > MaxJoints)
            throw new ArgumentException($"Palette has {palette.Length} matrices; the avatar pass supports at most {MaxJoints}.", nameof(palette));
        if (palette.Length <= mesh.MaxJointIndex)
            throw new ArgumentException($"Mesh references joint {mesh.MaxJointIndex} but the palette has only {palette.Length} matrices.", nameof(palette));
        if (morphWeights.Length > MaxMorphTargets)
            throw new ArgumentException($"{morphWeights.Length} morph weights given; the avatar pass supports at most {MaxMorphTargets}.", nameof(morphWeights));
        for (int i = mesh.MorphTargetCount; i < morphWeights.Length; i++)
        {
            if (morphWeights[i] != 0f)
                throw new ArgumentException($"Morph weight {i} = {morphWeights[i]} but the mesh has only {mesh.MorphTargetCount} morph targets.", nameof(morphWeights));
        }
        if (material.MorphTargetCount != 0 && material.MorphTargetCount != mesh.MorphTargetCount)
            throw new ArgumentException($"material.MorphTargetCount {material.MorphTargetCount} does not match the mesh ({mesh.MorphTargetCount}).", nameof(material));
        if (material.HasBaseColorTexture != 0 && baseColor is null)
            throw new ArgumentException("material.HasBaseColorTexture is set but no base colour texture was given.", nameof(baseColor));

        var ctx = _device.Context;

        // b0 frame
        WriteStruct(ctx, _frameCb!, frame);

        // b1 material (texture flag and morph count are authoritative from the arguments)
        var mat = material;
        mat.HasBaseColorTexture = baseColor is null ? 0 : 1;
        mat.MorphTargetCount = mesh.MorphTargetCount;
        WriteStruct(ctx, _materialCb!, mat);

        // b2 palette: given matrices, unused slots identity (never read: MaxJointIndex < palette.Length)
        palette.CopyTo(_paletteScratch);
        for (int i = palette.Length; i < MaxJoints; i++) _paletteScratch[i] = Matrix4x4.Identity;
        var mapped = ctx.Map(_skinCb!, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            fixed (Matrix4x4* src = _paletteScratch)
                Buffer.MemoryCopy(src, (void*)mapped.DataPointer, SkinConstantsSize, SkinConstantsSize);
        }
        finally { ctx.Unmap(_skinCb!, 0); }

        // b3 morph weights + vertex count
        Array.Clear(_morphScratch);
        morphWeights.CopyTo(_morphScratch);
        mapped = ctx.Map(_morphCb!, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            byte* dst = (byte*)mapped.DataPointer;
            fixed (float* src = _morphScratch)
                Buffer.MemoryCopy(src, dst, MaxMorphTargets * 4, MaxMorphTargets * 4);
            uint* tail = (uint*)(dst + MaxMorphTargets * 4);
            tail[0] = (uint)mesh.VertexCount;
            tail[1] = 0; tail[2] = 0; tail[3] = 0;
        }
        finally { ctx.Unmap(_morphCb!, 0); }

        ctx.IASetInputLayout(_layout!);
        ctx.IASetPrimitiveTopology(PrimitiveTopology.TriangleList);
        ctx.IASetVertexBuffer(0, mesh.VertexBuffer, SkinnedVertex.SizeInBytes, 0);
        ctx.IASetIndexBuffer(mesh.IndexBuffer, Format.R32_UInt, 0);

        ctx.VSSetShader(_vs!);
        ctx.VSSetConstantBuffer(0, _frameCb!);
        ctx.VSSetConstantBuffer(1, _materialCb!);
        ctx.VSSetConstantBuffer(2, _skinCb!);
        ctx.VSSetConstantBuffer(3, _morphCb!);
        if (mesh.MorphTargetCount > 0)
        {
            ctx.VSSetShaderResource(0, mesh.MorphPositionSrv!);
            ctx.VSSetShaderResource(1, mesh.MorphNormalSrv!);
        }
        else
        {
            ctx.VSUnsetShaderResources(0, 2);
        }

        ctx.PSSetShader(_ps!);
        ctx.PSSetConstantBuffer(0, _frameCb!);
        ctx.PSSetConstantBuffer(1, _materialCb!);
        ctx.PSSetSampler(0, _sampler!);
        if (baseColor is not null) ctx.PSSetShaderResource(2, baseColor.ShaderResourceView);
        else ctx.PSUnsetShaderResource(2);

        ctx.RSSetState(_rasterizer!);
        ctx.OMSetDepthStencilState(_depthState!, 0);
        ctx.OMSetBlendState(_blendState!);

        ctx.DrawIndexed((uint)mesh.IndexCount, 0, 0);
    }

    private static unsafe void WriteStruct<T>(ID3D11DeviceContext ctx, ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var mapped = ctx.Map(buffer, MapMode.WriteDiscard, MapFlags.None);
        try
        {
            Unsafe.WriteUnaligned((void*)mapped.DataPointer, value);
        }
        finally
        {
            ctx.Unmap(buffer, 0);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var t = _device.Resources;
        t.Release(ref _sampler);
        t.Release(ref _blendState);
        t.Release(ref _depthState);
        t.Release(ref _rasterizer);
        t.Release(ref _morphCb);
        t.Release(ref _skinCb);
        t.Release(ref _materialCb);
        t.Release(ref _frameCb);
        t.Release(ref _layout);
        t.Release(ref _ps);
        t.Release(ref _vs);
    }
}
