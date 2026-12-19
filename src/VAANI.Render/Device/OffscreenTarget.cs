using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using MapFlags = Vortice.Direct3D11.MapFlags;
using Vortice.Mathematics;

namespace VAANI.Render.Device;

/// <summary>
/// Render-to-texture target: B8G8R8A8_UNorm colour + D32_Float depth. Uses 4x MSAA when the device supports it for both
/// formats (resolved before readback), else 1x. <see cref="ReadbackBgra"/> copies through a staging texture into a
/// tightly packed BGRA byte array (Width*4 bytes per row, top row first).
/// </summary>
public sealed class OffscreenTarget : IDisposable
{
    public const Format ColorFormat = Format.B8G8R8A8_UNorm;
    public const Format DepthFormat = Format.D32_Float;
    private const uint DesiredSamples = 4;

    private readonly D3DDevice _device;
    private ID3D11Texture2D? _color;     // render target (MSAA when SampleCount > 1)
    private ID3D11Texture2D? _resolved;  // 1x resolve target, only when SampleCount > 1
    private ID3D11Texture2D? _staging;   // CPU-readable copy
    private ID3D11Texture2D? _depth;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11DepthStencilView? _dsv;
    private bool _disposed;

    public OffscreenTarget(D3DDevice device, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        _device = device;
        var d = device.Device;
        SampleCount = d.CheckMultisampleQualityLevels(ColorFormat, DesiredSamples) > 0
                      && d.CheckMultisampleQualityLevels(DepthFormat, DesiredSamples) > 0
            ? (int)DesiredSamples
            : 1;
        CreateResources(width, height);
    }

    public int Width { get; private set; }
    public int Height { get; private set; }

    /// <summary>4 when 4x MSAA is used (resolved before readback), else 1.</summary>
    public int SampleCount { get; }

    public ID3D11RenderTargetView RenderTargetView
    {
        get { ThrowIfDisposed(); return _rtv!; }
    }

    public ID3D11DepthStencilView DepthStencilView
    {
        get { ThrowIfDisposed(); return _dsv!; }
    }

    public void Resize(int width, int height)
    {
        ThrowIfDisposed();
        if (width == Width && height == Height) return;
        ValidateSize(width, height);
        _device.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        ReleaseResources();
        CreateResources(width, height);
    }

    /// <summary>Binds colour + depth and sets a full-size viewport.</summary>
    public void Bind()
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        ctx.OMSetRenderTargets(_rtv!, _dsv);
        ctx.RSSetViewport(new Viewport(0, 0, Width, Height, 0f, 1f));
    }

    /// <summary>Clears colour to <paramref name="rgba"/> (straight RGBA 0..1) and depth to 1.</summary>
    public void Clear(Vector4 rgba)
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        ctx.ClearRenderTargetView(_rtv!, new Color4(rgba.X, rgba.Y, rgba.Z, rgba.W));
        ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
    }

    /// <summary>Tightly packed BGRA8 of the current colour contents (Width*4 bytes per row, top row first).</summary>
    public byte[] ReadbackBgra()
    {
        var result = new byte[checked(Width * Height * 4)];
        ReadbackBgra(result);
        return result;
    }

    /// <summary>Allocation-free variant: <paramref name="destination"/> must hold exactly Width*Height*4 bytes.</summary>
    public unsafe void ReadbackBgra(Span<byte> destination)
    {
        ThrowIfDisposed();
        int rowBytes = Width * 4;
        if (destination.Length != rowBytes * Height)
            throw new ArgumentException($"destination must be exactly {rowBytes * Height} bytes (Width*Height*4), got {destination.Length}.", nameof(destination));

        var ctx = _device.Context;
        if (SampleCount > 1)
        {
            ctx.ResolveSubresource(_resolved!, 0, _color!, 0, ColorFormat);
            ctx.CopyResource(_staging!, _resolved!);
        }
        else
        {
            ctx.CopyResource(_staging!, _color!);
        }

        MappedSubresource mapped;
        try
        {
            mapped = ctx.Map(_staging!, 0, MapMode.Read, MapFlags.None);
        }
        catch (SharpGenException ex)
        {
            throw new RenderDeviceException("ID3D11DeviceContext.Map(staging, Read)", ex.ResultCode.Code, ex.Message, ex);
        }
        try
        {
            byte* src = (byte*)mapped.DataPointer;
            for (int y = 0; y < Height; y++)
            {
                new ReadOnlySpan<byte>(src + (long)y * mapped.RowPitch, rowBytes)
                    .CopyTo(destination.Slice(y * rowBytes, rowBytes));
            }
        }
        finally
        {
            ctx.Unmap(_staging!, 0);
        }
    }

    private static void ValidateSize(int width, int height)
    {
        const int max = 16384; // D3D11_REQ_TEXTURE2D_U_OR_V_DIMENSION
        if (width <= 0 || height <= 0 || width > max || height > max)
            throw new ArgumentOutOfRangeException(nameof(width), $"Target size {width}x{height} must be within 1..{max}.");
    }

    private void CreateResources(int width, int height)
    {
        ValidateSize(width, height);
        var d = _device.Device;
        var tracker = _device.Resources;
        uint w = (uint)width, h = (uint)height;
        try
        {
            _color = tracker.Track(d.CreateTexture2D(new Texture2DDescription(ColorFormat, w, h, 1, 1,
                BindFlags.RenderTarget, ResourceUsage.Default, CpuAccessFlags.None, (uint)SampleCount, 0,
                ResourceOptionFlags.None)), "OffscreenTarget.Color");
            if (SampleCount > 1)
            {
                _resolved = tracker.Track(d.CreateTexture2D(new Texture2DDescription(ColorFormat, w, h, 1, 1,
                    BindFlags.None, ResourceUsage.Default, CpuAccessFlags.None, 1, 0,
                    ResourceOptionFlags.None)), "OffscreenTarget.Resolved");
            }
            _staging = tracker.Track(d.CreateTexture2D(new Texture2DDescription(ColorFormat, w, h, 1, 1,
                BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read, 1, 0,
                ResourceOptionFlags.None)), "OffscreenTarget.Staging");
            _depth = tracker.Track(d.CreateTexture2D(new Texture2DDescription(DepthFormat, w, h, 1, 1,
                BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, (uint)SampleCount, 0,
                ResourceOptionFlags.None)), "OffscreenTarget.Depth");
            _rtv = tracker.Track(d.CreateRenderTargetView(_color, null), "OffscreenTarget.RTV");
            _dsv = tracker.Track(d.CreateDepthStencilView(_depth, null), "OffscreenTarget.DSV");
        }
        catch (SharpGenException ex)
        {
            ReleaseResources();
            throw new RenderDeviceException($"OffscreenTarget.Create({width}x{height}, {SampleCount}x)", ex.ResultCode.Code, ex.Message, ex);
        }
        Width = width;
        Height = height;
    }

    private void ReleaseResources()
    {
        var t = _device.Resources;
        t.Release(ref _rtv);
        t.Release(ref _dsv);
        t.Release(ref _color);
        t.Release(ref _resolved);
        t.Release(ref _staging);
        t.Release(ref _depth);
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
        if (!_device.IsDisposed)
            _device.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        ReleaseResources();
    }
}
