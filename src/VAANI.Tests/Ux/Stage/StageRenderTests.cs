using System;
using System.Numerics;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Hologram;
using Xunit;
using static VAANI.Tests.Avatar.Hologram.HologramTestScene;

namespace VAANI.Tests.Ux.Stage;

/// <summary>
/// Renderer options added for the Talk stage: defaults stay the original (Black background, full body), the new background modes
/// produce the expected clear (WARP device, deterministic), three-quarter framing sits between full body and bust, non-square targets.
/// </summary>
public sealed class StageRenderTests
{
    private static readonly Vector3 HeadMin = new(-0.1f, 1.38f, -0.1f), HeadMax = new(0.1f, 1.6f, 0.1f);

    private static byte[] Render(BackgroundMode? mode, int w, int h)
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        using var r = HologramRenderer.Create(device, w, h, new HologramSettings(HologramQuality.Low, ReduceMotion: true));
        if (mode is { } m) r.Background = m;
        var (v, i) = Figure();
        using var mesh = GpuMesh.Create(device, v, i, null);
        r.Camera.SetSubject(new Vector3(-0.17f, 0, -0.17f), new Vector3(0.17f, Height, 0.17f), HeadMin, HeadMax);
        r.BeginFrame(1.0, HologramMood.Idle, 0f);
        r.SubmitAvatarDraw(mesh, Identity(1), ReadOnlySpan<float>.Empty, HologramPartTag.Body);
        r.EndFrame();
        return r.ReadbackBgra();
    }

    private static (byte B, byte G, byte R, byte A) Px(byte[] bgra, int w, int x, int y)
    {
        int i = (y * w + x) * 4;
        return (bgra[i], bgra[i + 1], bgra[i + 2], bgra[i + 3]);
    }

    [Fact]
    public void Defaults_are_the_original_black_background_and_full_body()
    {
        Assert.Equal(BackgroundMode.Black, new HologramControl().Background);
        Assert.Equal(AvatarFraming.FullBody, new AvatarRendererOptions().Framing);
        Assert.Equal(CameraFraming.FullBody, new HologramCamera().Framing);
        // appended enum members: stored values of the old ones never change
        Assert.Equal(0, (int)AvatarFraming.FullBody); Assert.Equal(1, (int)AvatarFraming.Bust); Assert.Equal(2, (int)AvatarFraming.ThreeQuarter);
        Assert.Equal(0, (int)CameraFraming.FullBody); Assert.Equal(1, (int)CameraFraming.Bust); Assert.Equal(2, (int)CameraFraming.ThreeQuarter);
        Assert.Equal(CameraFraming.ThreeQuarter, HologramPipeline.MapFraming(AvatarFraming.ThreeQuarter));
        Assert.Equal(CameraFraming.Bust, HologramPipeline.MapFraming(AvatarFraming.Bust));
        Assert.Equal(CameraFraming.FullBody, HologramPipeline.MapFraming(AvatarFraming.FullBody));
        Assert.Throws<ArgumentOutOfRangeException>(() => new HologramControl().Background = (BackgroundMode)9);
    }

    [Fact]
    public void Black_default_is_bit_identical_to_an_explicit_Black_and_opaque()
    {
        var a = Render(null, 96, 160);
        var b = Render(BackgroundMode.Black, 96, 160);
        Assert.Equal(a, b);
        for (int i = 3; i < a.Length; i += 4) Assert.Equal(255, a[i]);
    }

    [Fact]
    public void PremultipliedAlpha_has_transparent_corners_and_valid_premultiplied_pixels()
    {
        const int w = 120, h = 200;
        var px = Render(BackgroundMode.PremultipliedAlpha, w, h);
        foreach (var (x, y) in new[] { (0, 0), (w - 1, 0), (0, h - 1), (w - 1, h - 1) })
            Assert.Equal(0, Px(px, w, x, y).A);
        int lit = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3];
            Assert.True(px[i] <= a && px[i + 1] <= a && px[i + 2] <= a, $"pixel {i / 4}: colour above alpha (not premultiplied)");
            if (a > 40) lit++;
        }
        Assert.True(lit > 200, "the figure is drawn (" + lit + " lit pixels)");
    }

    [Fact]
    public void NightGradient_is_opaque_and_its_edge_matches_the_window_Night0()
    {
        const int w = 120, h = 200;
        var px = Render(BackgroundMode.NightGradient, w, h);
        for (int i = 3; i < px.Length; i += 4) Assert.Equal(255, px[i]);
        var c = Px(px, w, 0, 0);
        Assert.InRange(c.R, 0x07 - 2, 0x07 + 2); Assert.InRange(c.G, 0x0C - 2, 0x0C + 2); Assert.InRange(c.B, 0x26 - 2, 0x26 + 2);
        // the centre is lifted above Night0 (glow / figure), and the pure backdrop formula fades to Night0 at the edge
        var mid = Px(px, w, w / 2, h / 2);
        Assert.True(mid.B > 0x26 + 10, "centre is brighter than the edge");
        Assert.Equal(HologramBackdrop.Night0, HologramBackdrop.At(0, 0));
        Assert.True(HologramBackdrop.At(0.5f, 0.42f).Z > HologramBackdrop.Night0.Z + 0.05f);
        Assert.Equal(0f, HologramBackdrop.EdgeFade(0, 0.5f));
        Assert.Equal(1f, HologramBackdrop.EdgeFade(0.5f, 0.5f));
    }

    [Fact]
    public void Non_square_wide_target_renders_and_rain_fills_the_whole_width()
    {
        const int w = 320, h = 160;
        var px = Render(BackgroundMode.Black, w, h);
        // the brightest column pixel in each horizontal third is above the clear colour: rain reaches every part of the frame
        for (int third = 0; third < 3; third++)
        {
            int max = 0;
            for (int x = third * w / 3; x < (third + 1) * w / 3; x++)
                for (int y = 0; y < h; y++) { var p = Px(px, w, x, y); max = Math.Max(max, p.G); }
            Assert.True(max > 30, $"third {third}: no rain (max G {max})");
        }
    }

    [Fact]
    public void ThreeQuarter_framing_shows_hair_to_knees_bigger_than_full_body()
    {
        static HologramCamera Cam(CameraFraming f)
        {
            var c = new HologramCamera { Framing = f };
            c.SetSubject(new Vector3(-0.3f, 0, -0.15f), new Vector3(0.3f, 1.6f, 0.15f), new Vector3(-0.1f, 1.38f, -0.1f), new Vector3(0.1f, 1.6f, 0.12f));
            c.SetViewport(640, 400);
            c.Update(0, reduceMotion: true, still: false);
            return c;
        }
        static Vector2 P(HologramCamera c, Vector3 p)
        {
            var clip = Vector4.Transform(new Vector4(p, 1), c.ViewProjection);
            return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * 640, (0.5f - clip.Y / clip.W * 0.5f) * 400);
        }
        var tq = Cam(CameraFraming.ThreeQuarter);
        var full = Cam(CameraFraming.FullBody);
        var top = P(tq, new Vector3(0, 1.6f, 0)); var knee = P(tq, new Vector3(0, 0.45f, 0)); var feet = P(tq, new Vector3(0, 0, 0));
        Assert.InRange(top.Y, 0, 60);              // hair in frame
        Assert.InRange(knee.Y, 340, 420);          // knees near the bottom edge
        Assert.True(feet.Y > 400, "feet are below the frame");
        float tqHead = P(tq, new Vector3(0, 1.38f, 0)).Y - top.Y, fullHead = P(full, new Vector3(0, 1.38f, 0)).Y - P(full, new Vector3(0, 1.6f, 0)).Y;
        Assert.True(tqHead > fullHead * 1.2f, "three-quarter makes her larger than full body");
    }
}
