using System.Numerics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Vortice.Mathematics;

namespace VAANI.Render.Device;

/// <summary>
/// Flip-model (FLIP_DISCARD, 2 buffers) B8G8R8A8_UNorm swap chain over a Win32 window plus a D32_Float depth buffer.
/// Construction over a null / non-window handle fails with <see cref="RenderDeviceException"/>.
/// </summary>
public sealed class SwapChainTarget : IDisposable
{
    public const Format ColorFormat = Format.B8G8R8A8_UNorm;
    private const uint BufferCount = 2;

    private readonly D3DDevice _device;
    private IDXGISwapChain1? _swapChain;
    private ID3D11Texture2D? _depth;
    private ID3D11RenderTargetView? _rtv;
    private ID3D11DepthStencilView? _dsv;
    private bool _disposed;

    public SwapChainTarget(D3DDevice device, IntPtr hwnd, int width, int height)
    {
        ArgumentNullException.ThrowIfNull(device);
        device.ThrowIfDisposed();
        _device = device;
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"Swap chain size {width}x{height} must be positive.");
        if (hwnd == IntPtr.Zero)
            throw new RenderDeviceException("SwapChainTarget(hwnd)", 0, "window handle is IntPtr.Zero; a swap chain needs a real window.");
        if (!IsWindow(hwnd))
            throw new RenderDeviceException("SwapChainTarget(hwnd)", 0, $"0x{hwnd.ToInt64():X} is not a window handle (IsWindow returned false).");

        try
        {
            using var dxgiDevice = device.Device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            using var factory = adapter.GetParent<IDXGIFactory2>();
            var desc = new SwapChainDescription1((uint)width, (uint)height, ColorFormat, false,
                Usage.RenderTargetOutput, BufferCount, Scaling.Stretch, SwapEffect.FlipDiscard,
                AlphaMode.Ignore, SwapChainFlags.None);
            _swapChain = device.Resources.Track(
                factory.CreateSwapChainForHwnd(device.Device, hwnd, desc, null, null), "SwapChainTarget.SwapChain");
        }
        catch (SharpGenException ex)
        {
            throw new RenderDeviceException("IDXGIFactory2.CreateSwapChainForHwnd", ex.ResultCode.Code, ex.Message, ex);
        }

        Width = width;
        Height = height;
        CreateViews();
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsWindow(IntPtr hWnd);

    public int Width { get; private set; }
    public int Height { get; private set; }

    public void Resize(int width, int height)
    {
        ThrowIfDisposed();
        if (width <= 0 || height <= 0)
            throw new ArgumentOutOfRangeException(nameof(width), $"Swap chain size {width}x{height} must be positive.");
        if (width == Width && height == Height) return;
        _device.Context.OMSetRenderTargets((ID3D11RenderTargetView)null!, null);
        ReleaseViews();
        var hr = _swapChain!.ResizeBuffers(BufferCount, (uint)width, (uint)height, ColorFormat, SwapChainFlags.None);
        if (hr.Failure)
            throw new RenderDeviceException("IDXGISwapChain.ResizeBuffers", hr.Code, $"resize to {width}x{height} failed");
        Width = width;
        Height = height;
        CreateViews();
    }

    public void Bind()
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        ctx.OMSetRenderTargets(_rtv!, _dsv);
        ctx.RSSetViewport(new Viewport(0, 0, Width, Height, 0f, 1f));
    }

    public void Clear(Vector4 rgba)
    {
        ThrowIfDisposed();
        var ctx = _device.Context;
        ctx.ClearRenderTargetView(_rtv!, new Color4(rgba.X, rgba.Y, rgba.Z, rgba.W));
        ctx.ClearDepthStencilView(_dsv!, DepthStencilClearFlags.Depth, 1f, 0);
    }

    /// <summary>Presents the back buffer. Flip-model swap chains unbind the back buffer, so call <see cref="Bind"/> before the next frame.</summary>
    public void Present(int syncInterval)
    {
        ThrowIfDisposed();
        if (syncInterval < 0 || syncInterval > 4)
            throw new ArgumentOutOfRangeException(nameof(syncInterval), syncInterval, "syncInterval must be 0..4.");
        var hr = _swapChain!.Present((uint)syncInterval, PresentFlags.None);
        if (hr.Failure)
            throw new RenderDeviceException("IDXGISwapChain.Present", hr.Code, "present failed (device removed or window gone)");
    }

    private void CreateViews()
    {
        var d = _device.Device;
        var t = _device.Resources;
        try
        {
            using (var backBuffer = _swapChain!.GetBuffer<ID3D11Texture2D>(0))
            {
                _rtv = t.Track(d.CreateRenderTargetView(backBuffer, null), "SwapChainTarget.RTV");
            }
            _depth = t.Track(d.CreateTexture2D(new Texture2DDescription(OffscreenTarget.DepthFormat, (uint)Width, (uint)Height,
                1, 1, BindFlags.DepthStencil, ResourceUsage.Default, CpuAccessFlags.None, 1, 0, ResourceOptionFlags.None)),
                "SwapChainTarget.Depth");
            _dsv = t.Track(d.CreateDepthStencilView(_depth, null), "SwapChainTarget.DSV");
        }
        catch (SharpGenException ex)
        {
            ReleaseViews();
            throw new RenderDeviceException("SwapChainTarget.CreateViews", ex.ResultCode.Code, ex.Message, ex);
        }
    }

    private void ReleaseViews()
    {
        var t = _device.Resources;
        t.Release(ref _rtv);
        t.Release(ref _dsv);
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
        ReleaseViews();
        _device.Resources.Release(ref _swapChain);
    }
}
