using System.Numerics;
using System.Runtime.CompilerServices;
using VAANI.Render.Device;
using VAANI.Render.Shaders;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using MapFlags = Vortice.Direct3D11.MapFlags;

namespace VAANI.Render.Vrm;

/// <summary>
/// Built-in non-hologram VRM pipeline (used when no <see cref="AvatarRendererOptions.PipelineFactory"/> is given, and by the
/// VRM tests): clears the target to transparent, draws opaque/mask primitives with depth writes, then BLEND primitives with depth
/// writes off, shaded like the clay pass (material base colour factor; textures are not decoded). Works on WARP.
/// </summary>
public sealed class VrmLitPipeline : IAvatarRenderPipeline
{
    private readonly D3DDevice _device;
    private ID3D11VertexShader? _vs;
    private ID3D11PixelShader? _ps;
    private byte[] _vsCode;
    private ID3D11Buffer? _frameCb, _materialCb;
    private ID3D11RasterizerState? _raster;
    private ID3D11DepthStencilState? _depthWrite, _depthRead;
    private ID3D11BlendState? _blend;
    private ID3D11InputLayout? _layout;
    private VrmGpuScene? _layoutFor;
    private bool _disposed;

    public VrmLitPipeline(D3DDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        _device = device;
        _vsCode = ShaderCompiler.CompileOrThrow(VrmShaderSource.LitHlsl, "VSMain", VrmShaderSource.VertexProfile, "VrmLit.hlsl");
        var psCode = ShaderCompiler.CompileOrThrow(VrmShaderSource.LitHlsl, "PSMain", VrmShaderSource.PixelProfile, "VrmLit.hlsl");
        var d = device.Device;
        var t = device.Resources;
        try
        {
            _vs = t.Track(d.CreateVertexShader(_vsCode), "VrmLit.VS");
            _ps = t.Track(d.CreatePixelShader(psCode), "VrmLit.PS");
            _frameCb = t.Track(d.CreateBuffer(new BufferDescription(FrameConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
                CpuAccessFlags.Write, ResourceOptionFlags.None, 0)), "VrmLit.FrameCB");
            _materialCb = t.Track(d.CreateBuffer(new BufferDescription(MaterialConstants.SizeInBytes, BindFlags.ConstantBuffer, ResourceUsage.Dynamic,
                CpuAccessFlags.Write, ResourceOptionFlags.None, 0)), "VrmLit.MaterialCB");
            _raster = t.Track(d.CreateRasterizerState(new RasterizerDescription
            {
                FillMode = FillMode.Solid, CullMode = CullMode.None, FrontCounterClockwise = true,
                DepthClipEnable = true, MultisampleEnable = true,
            }), "VrmLit.Raster");
            _depthWrite = t.Track(d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.All, ComparisonFunction.LessEqual)), "VrmLit.DepthWrite");
            _depthRead = t.Track(d.CreateDepthStencilState(new DepthStencilDescription(true, DepthWriteMask.Zero, ComparisonFunction.LessEqual)), "VrmLit.DepthRead");
            var blend = new BlendDescription();
            blend.RenderTarget[0] = new RenderTargetBlendDescription
            {
                BlendEnable = true,
                SourceBlend = Blend.SourceAlpha, DestinationBlend = Blend.InverseSourceAlpha, BlendOperation = BlendOperation.Add,
                SourceBlendAlpha = Blend.One, DestinationBlendAlpha = Blend.InverseSourceAlpha, BlendOperationAlpha = BlendOperation.Add,
                RenderTargetWriteMask = ColorWriteEnable.All,
            };
            _blend = t.Track(d.CreateBlendState(blend), "VrmLit.Blend");
        }
        catch (SharpGenException ex)
        {
            Dispose();
            throw new RenderDeviceException("VrmLitPipeline.Create", ex.ResultCode.Code, ex.Message, ex);
        }
    }

    public string Name => "VRM lit (non-hologram)";

    public void Render(in AvatarFrameContext frame)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        var ctx = _device.Context;
        var gpu = frame.Gpu;
        if (!ReferenceEquals(_layoutFor, gpu))
        {
            _device.Resources.Release(ref _layout);
            _layout = gpu.CreateInputLayout(_vsCode);
            _layoutFor = gpu;
        }
        frame.Target.Bind();
        frame.Target.Clear(Vector4.Zero);

        var fc = FrameConstants.Default(frame.View, frame.Projection, frame.CameraPosition);
        fc.TimeSeconds = (float)frame.TimeSeconds;
        Write(ctx, _frameCb!, fc);

        ctx.IASetInputLayout(_layout!);
        ctx.VSSetShader(_vs!);
        ctx.PSSetShader(_ps!);
        ctx.VSSetConstantBuffer(0, _frameCb!);
        ctx.PSSetConstantBuffer(0, _frameCb!);
        ctx.VSSetConstantBuffer(1, _materialCb!);
        ctx.PSSetConstantBuffer(1, _materialCb!);
        ctx.RSSetState(_raster!);
        ctx.OMSetBlendState(_blend!);

        var draws = frame.Scene.Draws;
        for (int pass = 0; pass < 2; pass++)
        {
            ctx.OMSetDepthStencilState(pass == 0 ? _depthWrite! : _depthRead!, 0);
            for (int i = 0; i < draws.Count; i++)
            {
                var mat = draws[i].Material;
                bool blend = mat is not null && mat.AlphaMode == "BLEND";
                if (blend != (pass == 1)) continue;
                var color = mat?.BaseColorFactor ?? Vector4.One;
                color.W = blend ? MathF.Min(color.W, 0.35f) : 1f;
                Write(ctx, _materialCb!, MaterialConstants.FromBaseColor(color));
                gpu.BindDraw(i);
                gpu.Draw(i);
            }
        }
    }

    private static unsafe void Write<T>(ID3D11DeviceContext ctx, ID3D11Buffer buffer, in T value) where T : unmanaged
    {
        var mapped = ctx.Map(buffer, MapMode.WriteDiscard, MapFlags.None);
        try { Unsafe.WriteUnaligned((void*)mapped.DataPointer, value); }
        finally { ctx.Unmap(buffer, 0); }
    }

    public void Resize(int width, int height) { }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        if (_device.IsDisposed) return;
        var t = _device.Resources;
        t.Release(ref _layout);
        t.Release(ref _blend);
        t.Release(ref _depthRead);
        t.Release(ref _depthWrite);
        t.Release(ref _raster);
        t.Release(ref _materialCb);
        t.Release(ref _frameCb);
        t.Release(ref _ps);
        t.Release(ref _vs);
    }
}
