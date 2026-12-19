using System.Numerics;
using VAANI.Render;
using VAANI.Render.Device;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Render.Device;

public sealed class D3DDeviceTests
{
    private readonly ITestOutputHelper _out;

    public D3DDeviceTests(ITestOutputHelper output) => _out = output;

    [Fact]
    public void Warp_CreatesAndReportsWarpKindAdapterAndReason()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        Assert.Equal(DeviceKind.Warp, device.Kind);
        Assert.False(string.IsNullOrWhiteSpace(device.AdapterName));
        Assert.NotNull(device.FallbackReason);
        Assert.NotNull(device.Device);
        Assert.NotNull(device.Context);
        Assert.True(device.FeatureLevel >= Vortice.Direct3D.FeatureLevel.Level_11_0);
        // device + immediate context are tracked
        Assert.Equal(2, device.Resources.LiveCount);
        _out.WriteLine($"WARP adapter: '{device.AdapterName}', feature level {device.FeatureLevel}");
    }

    /// <summary>The single test allowed to create with Auto: reports what Auto picks on this machine.</summary>
    [Fact]
    public void Auto_ReportsKindAndAdapterName()
    {
        using var device = D3DDevice.Create(DevicePreference.Auto);
        Assert.True(device.Kind is DeviceKind.Hardware or DeviceKind.Warp);
        Assert.False(string.IsNullOrWhiteSpace(device.AdapterName));
        if (device.Kind == DeviceKind.Hardware) Assert.Null(device.FallbackReason);
        else Assert.False(string.IsNullOrWhiteSpace(device.FallbackReason));
        _out.WriteLine($"Auto picked {device.Kind}: '{device.AdapterName}', feature level {device.FeatureLevel}, fallback: {device.FallbackReason ?? "(none)"}");
    }

    [Fact]
    public void ResourceTracker_ReturnsToBaselineAfterDisposingCreatedObjects()
    {
        var device = D3DDevice.Create(DevicePreference.Warp);
        int baseline = device.Resources.LiveCount;
        int createdBefore = device.Resources.TotalCreated;

        var target = new OffscreenTarget(device, 64, 48);
        var mesh = GpuMesh.Create(device, DeviceTestScene.QuadVertices(), DeviceTestScene.QuadIndices, null);
        var pass = AvatarDrawPass.Create(device);
        var texture = GpuTexture.CreateRgba8(device, 2, 2, new byte[16]);
        Assert.True(device.Resources.LiveCount > baseline + 10, $"live {device.Resources.LiveCount}: {string.Join(", ", device.Resources.LiveLabels())}");

        target.Resize(80, 60); // resize releases + recreates, must not leak
        target.Dispose();
        mesh.Dispose();
        pass.Dispose();
        texture.Dispose();
        target.Dispose(); // double dispose is safe

        Assert.Equal(baseline, device.Resources.LiveCount);
        Assert.True(device.Resources.TotalCreated > createdBefore);

        device.Dispose();
        Assert.Equal(0, device.Resources.LiveCount);
        Assert.Equal(0, device.LeakedAtDispose);
        device.Dispose(); // double dispose is safe
    }

    [Fact]
    public void DeviceDispose_CountsAndReleasesLeakedObjects_ThenUseAfterDisposeThrows()
    {
        var device = D3DDevice.Create(DevicePreference.Warp);
        var leaked = new OffscreenTarget(device, 16, 16); // deliberately not disposed before the device
        int targetObjects = device.Resources.LiveCount - 2;
        Assert.True(targetObjects >= 5);

        device.Dispose();
        Assert.Equal(targetObjects, device.LeakedAtDispose);
        Assert.Equal(0, device.Resources.LiveCount);

        Assert.Throws<ObjectDisposedException>(() => device.Context);
        Assert.Throws<ObjectDisposedException>(() => new OffscreenTarget(device, 8, 8));
        Assert.Throws<ObjectDisposedException>(() => leaked.ReadbackBgra());
        leaked.Dispose(); // safe after the device is gone
    }

    [Fact]
    public void SwapChainTarget_OverInvalidHwnd_ThrowsRenderDeviceException()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        int baseline = device.Resources.LiveCount;

        var zero = Assert.Throws<RenderDeviceException>(() => new SwapChainTarget(device, IntPtr.Zero, 64, 64));
        Assert.Contains("SwapChainTarget", zero.Step);

        var bogus = Assert.Throws<RenderDeviceException>(() => new SwapChainTarget(device, new IntPtr(0x7FFF_0123), 64, 64));
        Assert.Contains("not a window", bogus.Message);

        Assert.Equal(baseline, device.Resources.LiveCount);
    }

    [Fact]
    public void ConstantStructs_HaveCbufferSizes()
    {
        Assert.Equal(FrameConstants.SizeInBytes, System.Runtime.InteropServices.Marshal.SizeOf<FrameConstants>());
        Assert.Equal(0, FrameConstants.SizeInBytes % 16);
        Assert.Equal(MaterialConstants.SizeInBytes, System.Runtime.InteropServices.Marshal.SizeOf<MaterialConstants>());
        Assert.Equal(0, MaterialConstants.SizeInBytes % 16);
        Assert.Equal(VAANI.Render.Model.SkinnedVertex.SizeInBytes, System.Runtime.InteropServices.Marshal.SizeOf<VAANI.Render.Model.SkinnedVertex>());

        var f = FrameConstants.Default(Matrix4x4.Identity, Matrix4x4.Identity, Vector3.Zero);
        Assert.Equal(new Vector4(0x0B / 255f, 0x3C / 255f, 0xF2 / 255f, 1f), f.RimColor);
        Assert.Equal(new Vector4(0x5B / 255f, 0x7B / 255f, 0xFF / 255f, 1f), f.RimColorHi);
        Assert.Equal(new Vector4(0xFF / 255f, 0x8F / 255f, 0x3C / 255f, 1f), f.AccentColor);
        Assert.Equal(1f, f.KeyLightDirection.Length(), 4);
    }
}
