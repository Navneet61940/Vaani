using SharpGen.Runtime;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;

namespace VAANI.Render.Device;

/// <summary>
/// Direct3D 11 device + immediate context (feature level 11_0 or better, BGRA support).
/// <see cref="DevicePreference.Auto"/> tries every non-software DXGI adapter and falls back to WARP automatically,
/// recording why in <see cref="FallbackReason"/>; <see cref="DevicePreference.Hardware"/> throws instead of falling back;
/// <see cref="DevicePreference.Warp"/> creates the WARP software rasteriser only (deterministic, no GPU contention).
/// </summary>
public sealed class D3DDevice : IDisposable
{
    private static readonly FeatureLevel[] FeatureLevels = { FeatureLevel.Level_11_1, FeatureLevel.Level_11_0 };
    private const DeviceCreationFlags CreationFlags = DeviceCreationFlags.BgraSupport;

    private ID3D11Device? _device;
    private ID3D11DeviceContext? _context;
    private bool _disposed;

    private D3DDevice(ID3D11Device device, ID3D11DeviceContext context, DeviceKind kind, string adapterName,
        FeatureLevel featureLevel, string? fallbackReason)
    {
        Resources = new GpuResourceTracker();
        _device = Resources.Track(device, "ID3D11Device");
        _context = Resources.Track(context, "ID3D11DeviceContext");
        Kind = kind;
        AdapterName = adapterName;
        FeatureLevel = featureLevel;
        FallbackReason = fallbackReason;
    }

    public DeviceKind Kind { get; }

    /// <summary>DXGI adapter description, e.g. "NVIDIA GeForce RTX 4060 Ti" or "Microsoft Basic Render Driver" (WARP).</summary>
    public string AdapterName { get; }

    public FeatureLevel FeatureLevel { get; }

    /// <summary>Why hardware was not used (Auto fell back to WARP, or Warp was requested); null when the device is hardware.</summary>
    public string? FallbackReason { get; }

    public GpuResourceTracker Resources { get; }

    /// <summary>Objects (other than the device and context) still alive when <see cref="Dispose"/> ran; they were force-released.</summary>
    public int LeakedAtDispose { get; private set; }

    public bool IsDisposed => _disposed;

    public ID3D11Device Device
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _device!;
        }
    }

    public ID3D11DeviceContext Context
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            return _context!;
        }
    }

    public static D3DDevice Create(DevicePreference preference = DevicePreference.Auto)
    {
        switch (preference)
        {
            case DevicePreference.Warp:
                return CreateWarp("WARP requested by the caller (DevicePreference.Warp).");
            case DevicePreference.Hardware:
            {
                var hw = TryCreateHardware(out var reason);
                return hw ?? throw new RenderDeviceException("D3D11CreateDevice(hardware)", reason.HResult, reason.Message);
            }
            case DevicePreference.Auto:
            {
                var hw = TryCreateHardware(out var reason);
                return hw ?? CreateWarp("No usable hardware adapter: " + reason.Message);
            }
            default:
                throw new ArgumentOutOfRangeException(nameof(preference), preference, "Unknown device preference.");
        }
    }

    private static D3DDevice CreateWarp(string fallbackReason)
    {
        Result hr;
        ID3D11Device? device;
        ID3D11DeviceContext? context;
        FeatureLevel level;
        try
        {
            hr = D3D11.D3D11CreateDevice(IntPtr.Zero, DriverType.Warp, CreationFlags, FeatureLevels,
                out device, out level, out context);
        }
        catch (SharpGenException ex)
        {
            throw new RenderDeviceException("D3D11CreateDevice(WARP)", ex.ResultCode.Code, ex.Message, ex);
        }
        if (hr.Failure || device is null || context is null)
        {
            device?.Dispose();
            context?.Dispose();
            throw new RenderDeviceException("D3D11CreateDevice(WARP)", hr.Code, "WARP device not created: " + hr);
        }
        var name = QueryAdapterName(device);
        return new D3DDevice(device, context, DeviceKind.Warp, name, level, fallbackReason);
    }

    private readonly record struct HardwareFailure(int HResult, string Message);

    private static D3DDevice? TryCreateHardware(out HardwareFailure failure)
    {
        var reasons = new List<string>();
        int lastHr = 0;
        IDXGIFactory1 factory;
        try
        {
            factory = DXGI.CreateDXGIFactory1<IDXGIFactory1>();
        }
        catch (SharpGenException ex)
        {
            failure = new HardwareFailure(ex.ResultCode.Code, "CreateDXGIFactory1 failed: " + ex.Message);
            return null;
        }

        using (factory)
        {
            for (uint i = 0; ; i++)
            {
                var enumHr = factory.EnumAdapters1(i, out IDXGIAdapter1? adapter);
                if (enumHr.Failure || adapter is null) break;
                using (adapter)
                {
                    var desc = adapter.Description1;
                    if ((desc.Flags & AdapterFlags.Software) != 0)
                    {
                        reasons.Add($"adapter {i} '{desc.Description}' is a software adapter (skipped)");
                        continue;
                    }

                    Result hr;
                    ID3D11Device? device = null;
                    ID3D11DeviceContext? context = null;
                    FeatureLevel level = default;
                    try
                    {
                        hr = D3D11.D3D11CreateDevice(adapter, DriverType.Unknown, CreationFlags, FeatureLevels,
                            out device, out level, out context);
                    }
                    catch (SharpGenException ex)
                    {
                        hr = ex.ResultCode;
                    }

                    if (hr.Failure || device is null || context is null)
                    {
                        device?.Dispose();
                        context?.Dispose();
                        lastHr = hr.Code;
                        reasons.Add($"adapter {i} '{desc.Description}': D3D11CreateDevice HRESULT 0x{hr.Code:X8} (needs feature level 11_0)");
                        continue;
                    }

                    failure = default;
                    return new D3DDevice(device, context, DeviceKind.Hardware, desc.Description.Trim(), level, null);
                }
            }
        }

        if (reasons.Count == 0) reasons.Add("DXGI enumerated no adapters");
        failure = new HardwareFailure(lastHr, string.Join("; ", reasons));
        return null;
    }

    private static string QueryAdapterName(ID3D11Device device)
    {
        try
        {
            using var dxgiDevice = device.QueryInterface<IDXGIDevice>();
            using var adapter = dxgiDevice.GetAdapter();
            return adapter.Description.Description.Trim();
        }
        catch (SharpGenException ex)
        {
            throw new RenderDeviceException("IDXGIDevice.GetAdapter", ex.ResultCode.Code, ex.Message, ex);
        }
    }

    internal void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    /// <summary>
    /// Releases the context and device. Never throws. Objects created on this device and still alive are counted in
    /// <see cref="LeakedAtDispose"/> and force-released so the native device really goes away.
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _context?.ClearState();
            _context?.Flush();
        }
        catch (SharpGenException)
        {
            // Device removed / already broken: nothing left to unbind. Release below still runs.
        }

        var keep = new ComObject[] { _device!, _context! };
        LeakedAtDispose = Resources.ReleaseAllExcept(keep);
        Resources.Release(ref _context);
        Resources.Release(ref _device);
    }
}
