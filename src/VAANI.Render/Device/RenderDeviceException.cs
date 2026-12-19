namespace VAANI.Render.Device;

/// <summary>Which device the caller wants. Auto = first hardware adapter, WARP automatically if none works.</summary>
public enum DevicePreference
{
    Auto,
    Hardware,
    Warp
}

/// <summary>
/// Typed failure of a Direct3D / DXGI step. <see cref="Step"/> names the call that failed,
/// <see cref="NativeResult"/> carries the HRESULT (0 when the failure was a validation check before any native call).
/// </summary>
public sealed class RenderDeviceException : Exception
{
    public RenderDeviceException(string step, int nativeResult, string message, Exception? inner = null)
        : base($"{step} failed (HRESULT 0x{nativeResult:X8}): {message}", inner)
    {
        Step = step;
        NativeResult = nativeResult;
        HResult = nativeResult != 0 ? nativeResult : HResult;
    }

    /// <summary>The Direct3D / DXGI step that failed, e.g. "D3D11CreateDevice(WARP)".</summary>
    public string Step { get; }

    /// <summary>HRESULT returned by the native call, 0 when no native call was made.</summary>
    public int NativeResult { get; }
}
