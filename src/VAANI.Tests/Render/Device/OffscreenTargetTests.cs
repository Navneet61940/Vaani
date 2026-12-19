using System.Numerics;
using VAANI.Render.Device;
using Xunit;

namespace VAANI.Tests.Render.Device;

public sealed class OffscreenTargetTests
{
    [Fact]
    public void ClearAndReadback_ReturnsExactClearedColour_TightTopDownBgra()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, 37, 21); // odd width: row pitch padding must be stripped
        Assert.True(target.SampleCount is 1 or 4);

        target.Bind();
        // (R,G,B,A) = (1, 0.5, 0, 1) -> BGRA bytes (0, 128, 255, 255) in UNorm (0.5*255 = 127.5 rounds to 128)
        target.Clear(new Vector4(1f, 0.5f, 0f, 1f));
        var px = target.ReadbackBgra();

        Assert.Equal(37 * 21 * 4, px.Length);
        for (int i = 0; i < px.Length; i += 4)
        {
            Assert.Equal(0, px[i]);
            Assert.Equal(128, px[i + 1]);
            Assert.Equal(255, px[i + 2]);
            Assert.Equal(255, px[i + 3]);
        }

        target.Clear(Vector4.Zero);
        Assert.All(target.ReadbackBgra(), b => Assert.Equal(0, b));
    }

    [Fact]
    public void Resize_ChangesReadbackSize()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, 64, 64);
        Assert.Equal(64 * 64 * 4, target.ReadbackBgra().Length);

        target.Resize(100, 30);
        Assert.Equal(100, target.Width);
        Assert.Equal(30, target.Height);
        target.Bind();
        target.Clear(new Vector4(0f, 0f, 1f, 1f));
        var px = target.ReadbackBgra();
        Assert.Equal(100 * 30 * 4, px.Length);
        Assert.Equal(255, px[0]);       // B
        Assert.Equal(0, px[2]);         // R
        Assert.Equal(255, px[^1]);      // A of the last pixel

        Assert.Throws<ArgumentOutOfRangeException>(() => target.Resize(0, 10));
        Assert.Throws<ArgumentException>(() => target.ReadbackBgra(new byte[10]));
    }

    [Fact]
    public void Warp_Uses4xMsaaWithResolve_WhenSupported()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var target = new OffscreenTarget(device, 32, 32);
        bool supported = device.Device.CheckMultisampleQualityLevels(OffscreenTarget.ColorFormat, 4) > 0
                         && device.Device.CheckMultisampleQualityLevels(OffscreenTarget.DepthFormat, 4) > 0;
        Assert.Equal(supported ? 4 : 1, target.SampleCount);
    }
}
