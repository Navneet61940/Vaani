using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace VAANI.Render.Device;

/// <summary>Immutable R8G8B8A8_UNorm texture (single mip) with a shader resource view, for base colour maps.</summary>
public sealed class GpuTexture : IDisposable
{
    private readonly D3DDevice _device;
    private ID3D11Texture2D? _texture;
    private ID3D11ShaderResourceView? _srv;
    private bool _disposed;

    private GpuTexture(D3DDevice device, int width, int height)
    {
        _device = device;
        Width = width;
        Height = height;
    }

    public int Width { get; }
    public int Height { get; }

    internal ID3D11ShaderResourceView ShaderResourceView
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _device.ThrowIfDisposed();
            return _srv!;
        }
    }

    /// <summary>Creates the texture from tightly packed RGBA8 rows (top row first); rgba.Length must be width*height*4.</summary>
    public static unsafe GpuTexture CreateRgba8(D3DDevice device, int width, int height, byte[] rgba)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(rgba);
        device.ThrowIfDisposed();
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384)
            throw new ArgumentOutOfRangeException(nameof(width), $"Texture size {width}x{height} must be within 1..16384.");
        if (rgba.Length != width * height * 4)
            throw new ArgumentException($"rgba must hold exactly width*height*4 = {width * height * 4} bytes, got {rgba.Length}.", nameof(rgba));

        var tex = new GpuTexture(device, width, height);
        var t = device.Resources;
        try
        {
            var desc = new Texture2DDescription(Format.R8G8B8A8_UNorm, (uint)width, (uint)height, 1, 1,
                BindFlags.ShaderResource, ResourceUsage.Immutable, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None);
            fixed (byte* p = rgba)
            {
                tex._texture = t.Track(device.Device.CreateTexture2D(desc, new SubresourceData(p, (uint)(width * 4), 0)), "GpuTexture.Texture");
            }
            tex._srv = t.Track(device.Device.CreateShaderResourceView(tex._texture, null), "GpuTexture.SRV");
        }
        catch (SharpGenException ex)
        {
            tex.Dispose();
            throw new RenderDeviceException("GpuTexture.CreateRgba8", ex.ResultCode.Code, ex.Message, ex);
        }
        return tex;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        var t = _device.Resources;
        t.Release(ref _srv);
        t.Release(ref _texture);
    }
}
