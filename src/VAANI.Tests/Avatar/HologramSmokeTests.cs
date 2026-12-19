// Hologram smoke look of the photo portrait: noise table, the dissolve geometry, the face staying visible, the Natural path being untouched,
// numeric sanity and the frame-time budget, all on synthetic frames (no real photo in the repository).
using System.Diagnostics;
using VAANI.Render.Portrait;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Avatar.Shell;
using Xunit;

namespace VAANI.Tests.Avatar;

public class HologramSmokeTests
{
    private const int W = 320, H = 400;

    private static HologramFxFrame Frame(float t = 1.5f, float level = 0f, PortraitPresence pres = PortraitPresence.Idle, bool calm = false) => new()
    {
        Time = t, Level = level, Presence = pres, ReduceMotion = calm,
        FaceCx = W * 0.5f, FaceCy = H * 0.42f, FaceRx = W * 0.30f, FaceRy = H * 0.30f, ChinY = H * 0.75f, MouthY = H * 0.62f,
    };

    /// <summary>A premultiplied BGRA frame, fully opaque, skin-coloured with some texture.</summary>
    private static byte[] Opaque()
    {
        var b = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int o = (y * W + x) * 4, tex = (x * 7 + y * 13) % 24;
                b[o] = (byte)(120 + tex); b[o + 1] = (byte)(160 + tex); b[o + 2] = (byte)(215 - tex); b[o + 3] = 255;
            }
        return b;
    }

    // ------------------------------------------------------------------------------------------ noise
    [Fact]
    public void The_noise_table_is_deterministic_per_seed_finite_in_range_and_tileable()
    {
        var a = HologramSmokeFx.BuildNoise(5); var b = HologramSmokeFx.BuildNoise(5); var c = HologramSmokeFx.BuildNoise(6);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.All(a, v => { Assert.True(float.IsFinite(v)); Assert.InRange(v, 0f, 1f); });
        const int N = HologramSmokeFx.NoiseSize;
        // tileable: the step across the wrap seam is as small as an ordinary neighbouring step
        double seam = 0, inner = 0;
        for (int i = 0; i < N; i++) { seam += Math.Abs(a[i * N] - a[i * N + N - 1]) + Math.Abs(a[i] - a[(N - 1) * N + i]); inner += Math.Abs(a[i * N + 100] - a[i * N + 101]) + Math.Abs(a[100 * N + i] - a[101 * N + i]); }
        Assert.True(seam < inner * 2.5 + 1, $"seam {seam:F2} inner {inner:F2}");
    }

    // ------------------------------------------------------------------------------------------ dissolve geometry
    [Fact]
    public void The_dissolve_grows_monotonically_towards_the_bottom_and_is_zero_inside_the_face()
    {
        var f = Frame();
        float prev = -1;
        for (int y = (int)f.ChinY; y < H; y += 2)
        {
            float e = HologramSmokeFx.Erosion(W * 0.5f, y, H, f, out _);
            Assert.True(e >= prev - 1e-5f, $"y={y}: {e} < {prev}");
            Assert.InRange(e, 0f, 1f);
            prev = e;
        }
        Assert.True(prev > 0.6f, "the bottom row must be mostly dissolved");
        for (int y = 0; y < (int)f.ChinY; y += 4)
            for (int x = 0; x < W; x += 4)
            {
                float ex = (x - f.FaceCx) / f.FaceRx, ey = (y - f.FaceCy) / f.FaceRy;
                if (ex * ex + ey * ey < 0.9f * 0.9f) Assert.Equal(0f, HologramSmokeFx.Erosion(x, y, H, f, out _), 3);
            }
    }

    [Fact]
    public void Rendered_alpha_falls_towards_the_bottom_and_the_face_stays_at_least_85_percent_visible()
    {
        var fx = new HologramSmokeFx(W, H);
        var f = Frame(2.3f);
        var buf = Opaque();
        fx.Apply(buf, f);
        // face region: ellipse radius <= 0.9, above the chin -> alpha >= 0.85 everywhere
        int faceN = 0;
        for (int y = 0; y < (int)f.ChinY; y++)
            for (int x = 0; x < W; x++)
            {
                float ex = (x - f.FaceCx) / f.FaceRx, ey = (y - f.FaceCy) / f.FaceRy;
                if (ex * ex + ey * ey > 0.81f) continue;
                faceN++;
                Assert.True(buf[(y * W + x) * 4 + 3] >= 0.85f * 255f, $"face alpha {buf[(y * W + x) * 4 + 3]} at {x},{y}");
            }
        Assert.True(faceN > 5000);
        // mean alpha per horizontal band below the chin never rises (small tolerance for the noise)
        double prev = 1e9;
        int y0 = (int)f.ChinY, yEnd = (int)(H * 0.90f), bands = 6;   // the projector base ring (by design) adds light in the last rows
        for (int bnd = 0; bnd < bands; bnd++)
        {
            int a = y0 + (yEnd - y0) * bnd / bands, b = y0 + (yEnd - y0) * (bnd + 1) / bands;
            double sum = 0; int n = 0;
            for (int y = a; y < b; y++) for (int x = 0; x < W; x++) { sum += buf[(y * W + x) * 4 + 3]; n++; }
            double mean = sum / n;
            Assert.True(mean <= prev + 6, $"band {bnd}: {mean:F1} > {prev:F1}");
            prev = mean;
        }
        Assert.True(prev < 200, $"the lowest band should be partly smoke (mean alpha {prev:F0})");
    }

    // ------------------------------------------------------------------------------------------ the effect on a frame
    [Fact]
    public void The_result_is_deterministic_finite_and_a_valid_premultiplied_image()
    {
        var fx = new HologramSmokeFx(W, H);
        foreach (var f in new[] { Frame(0f), Frame(37.7f, 1f, PortraitPresence.Speaking), Frame(1e5f, 0.5f, PortraitPresence.Stopped), Frame(3f, 0f, PortraitPresence.Thinking, calm: true) })
        {
            var a = Opaque(); var b = Opaque();
            fx.Apply(a, f); fx.Apply(b, f);
            Assert.Equal(a, b);
            for (int i = 0; i < a.Length; i += 4) Assert.True(a[i + 3] >= Math.Max(a[i], Math.Max(a[i + 1], a[i + 2])), "premultiplied: alpha >= colour");
            Assert.Contains(a, v => v != 0);
        }
    }

    [Fact]
    public void The_smoke_moves_with_time_and_is_calmer_with_reduce_motion()
    {
        var fx = new HologramSmokeFx(W, H);
        var a = Opaque(); var b = Opaque(); var c = Opaque(); var d = Opaque();
        fx.Apply(a, Frame(1f)); fx.Apply(b, Frame(2f)); fx.Apply(c, Frame(1f, calm: true)); fx.Apply(d, Frame(2f, calm: true));
        long Diff(byte[] p, byte[] q) { long s = 0; for (int i = 0; i < p.Length; i++) s += Math.Abs(p[i] - q[i]); return s; }
        Assert.True(Diff(a, b) > 0);
        Assert.True(Diff(c, d) < Diff(a, b), "reduce motion must move less");
    }

    // ------------------------------------------------------------------------------------------ renderer: Natural is untouched, hologram is on top
    private static byte[] Render(PhotoPortraitRenderer r, int steps)
    {
        r.Face.Presence = PortraitPresence.Idle;
        for (int i = 0; i < steps; i++) r.Update(1 / 30.0);
        r.Render();
        return r.ReadbackBgra();
    }

    [Fact]
    public void Natural_is_bit_identical_to_the_renderer_default_and_the_hologram_look_changes_the_frame()
    {
        var pack = PhotoPortraitTests.Pack();
        using var baseline = new PhotoPortraitRenderer(pack, 256, 320);
        using var natural = new PhotoPortraitRenderer(pack, 256, 320) { Look = PortraitLook.Natural };
        using var holo = new PhotoPortraitRenderer(pack, 256, 320) { Look = PortraitLook.HologramSmoke };
        Assert.Equal(PortraitLook.Natural, baseline.Look);
        var a = Render(baseline, 30); var b = Render(natural, 30); var c = Render(holo, 30);
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
        Assert.Equal(0.0, natural.LastFxMs);
        Assert.True(holo.LastFxMs > 0);
        // switching back to Natural gives the plain photo frame again
        holo.Look = PortraitLook.Natural; holo.Render();
        Assert.Equal(natural.ReadbackBgra(), holo.ReadbackBgra());
    }

    [Fact]
    public void Lip_sync_still_opens_the_mouth_under_the_hologram_look()
    {
        var pack = PhotoPortraitTests.Pack();
        using var r = new PhotoPortraitRenderer(pack, 320, 320) { Look = PortraitLook.HologramSmoke };
        r.Face.Presence = PortraitPresence.Speaking;
        Assert.True(r.PushViseme("v2", 1f));
        for (int i = 0; i < 20; i++) r.Update(0.02);
        r.Render();
        Assert.True(r.LastGapPixels > 4f, "no gap: " + r.LastGapPixels);
    }

    [Fact]
    public void The_hologram_frame_fits_the_time_budget_on_a_synthetic_face()
    {
        var pack = PhotoPortraitTests.Pack();
        using var r = new PhotoPortraitRenderer(pack, 480, 640) { Look = PortraitLook.HologramSmoke };
        r.Face.Presence = PortraitPresence.Speaking; r.PushViseme("v6", 1f);
        for (int i = 0; i < 10; i++) { r.Update(1 / 30.0); r.Render(); }     // warm-up (JIT, noise table, buffers)
        double fxSum = 0, totalSum = 0; const int N = 40;
        for (int i = 0; i < N; i++)
        {
            var sw = Stopwatch.StartNew();
            r.Update(1 / 30.0); r.Render(); _ = r.ReadbackBgra();
            totalSum += sw.Elapsed.TotalMilliseconds; fxSum += r.LastFxMs;
        }
        Assert.True(fxSum / N < 16.0, $"effect {fxSum / N:F2} ms per frame");
        Assert.True(totalSum / N < 33.0, $"whole frame {totalSum / N:F2} ms (30 fps budget)");
    }

    // ------------------------------------------------------------------------------------------ the setting
    [Fact]
    public void The_look_setting_defaults_to_natural_and_parses_its_codes()
    {
        Assert.Equal(AvatarLook.Natural, AvatarOptions.Default.Look);
        Assert.Equal(AvatarLook.Natural, AvatarOptions.ParseLook(null));
        Assert.Equal(AvatarLook.Natural, AvatarOptions.ParseLook(""));
        Assert.Equal(AvatarLook.HologramSmoke, AvatarOptions.ParseLook(" Hologram "));
        Assert.Equal(AvatarLook.Natural, AvatarOptions.ParseLook(" Natural "));
        Assert.Equal("natural", AvatarOptions.LookCode(AvatarLook.Natural));
        Assert.Equal("hologram", AvatarOptions.LookCode(AvatarLook.HologramSmoke));
        Assert.True(AvatarOptions.IsLookCode("natural")); Assert.True(AvatarOptions.IsLookCode("HOLOGRAM")); Assert.False(AvatarOptions.IsLookCode("neon"));
        Assert.Equal("avatar.look", SettingKeys.AvatarLook);
    }

    [Fact]
    public void The_look_box_applies_to_the_photo_portrait_only()
    {
        var vm = new AvatarSettingsViewModel(new AvatarMemoryPort());
        vm.Seed(AvatarOptions.Default with { Style = AvatarStyle.Photo });
        Assert.True(vm.LookApplies); Assert.Equal("", vm.LookNote); Assert.Equal(AvatarLook.Natural, vm.Look);
        vm.Seed(AvatarOptions.Default with { Style = AvatarStyle.Scan3D, Look = AvatarLook.HologramSmoke });
        Assert.False(vm.LookApplies); Assert.NotEqual("", vm.LookNote); Assert.Equal(AvatarLook.HologramSmoke, vm.Look);
        Assert.Equal(2, vm.LookOptions.Count);
    }

    [Fact]
    public void The_face_region_keeps_the_photos_own_colours_under_the_hologram_look()
    {
        var fx = new HologramSmokeFx(W, H);
        var f = Frame(2.3f, 0.6f, PortraitPresence.Speaking);
        var src = Opaque(); var buf = Opaque();
        fx.Apply(buf, f);
        // inside the face (radius <= 0.8, above the chin; the lip band lies in here) the colour is the photo's, within a few levels
        int n = 0; long worst = 0;
        for (int y = 0; y < (int)f.ChinY; y++)
            for (int x = 0; x < W; x++)
            {
                float ex = (x - f.FaceCx) / f.FaceRx, ey = (y - f.FaceCy) / f.FaceRy;
                if (ex * ex + ey * ey > 0.64f) continue;
                int o = (y * W + x) * 4; n++;
                for (int c = 0; c < 3; c++) worst = Math.Max(worst, Math.Abs(buf[o + c] - src[o + c]));
            }
        Assert.True(n > 5000);
        Assert.True(worst <= 12, $"face colour moved by {worst} levels");
    }

    [Fact]
    public void At_rest_the_mouth_region_of_the_natural_frame_is_the_photo()
    {
        // synthetic pack: the rendered rest frame (no animation step, identity warp) against the source sampled at the same scale
        var pack = PhotoPortraitTests.Pack();
        using var r = new PhotoPortraitRenderer(pack, 512, 512);          // 256 px photo -> scale 2, no offset
        r.Render();
        var o = r.ReadbackBgra();
        var m = pack.Profile.Mouth;
        int x0 = (int)(m.Left[0] * 2) - 8, x1 = (int)(m.Right[0] * 2) + 8, y0 = (int)(m.UpperLipTop[1] * 2) - 8, y1 = (int)(m.LowerLipBottom[1] * 2) + 8;
        long sum = 0; int cnt = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int sx = Math.Clamp(x / 2, 0, 255), sy = Math.Clamp(y / 2, 0, 255);
                var img = pack.Image.Rgba; int s = (sy * 256 + sx) * 4, d = (y * 512 + x) * 4;
                sum += Math.Abs(o[d + 2] - img[s]) + Math.Abs(o[d + 1] - img[s + 1]) + Math.Abs(o[d] - img[s + 2]); cnt += 3;
            }
        Assert.True(sum / (double)cnt < 6.0, $"mean difference {sum / (double)cnt:F2} per channel");
    }
}
