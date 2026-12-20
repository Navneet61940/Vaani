// Code hologram: the procedural silhouette, determinism, the luminous mouth following the mouth parameters, blink, numeric sanity, the frame budget and the
// settings plumbing, and the reference-guided mode on a drawn glow figure. Everything is synthetic; no image of a person is involved.
using System.Diagnostics;
using VAANI.Render.Portrait;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Avatar.Shell;
using Xunit;

namespace VAANI.Tests.Avatar;

public class CodeHologramTests
{
    private const int W = 360, H = 640;

    private static CodeHologramRenderer Make(CodeHologramFraming f = CodeHologramFraming.Bust, int seed = 7, bool speaking = true)
    {
        var r = new CodeHologramRenderer(W, H, null, null, seed) { Framing = f };
        if (speaking) r.Face.Presence = PortraitPresence.Speaking;
        for (int i = 0; i < 90; i++) r.Update(1 / 30.0);
        return r;
    }

    private static byte[] Frame(CodeHologramRenderer r) { r.Render(); return (byte[])r.ReadbackBgra().Clone(); }

    private static double Luma(byte[] f, int w, (int X0, int Y0, int X1, int Y1) rc, int threshold = 0, bool count = false)
    {
        double sum = 0;
        for (int y = Math.Max(0, rc.Y0); y < Math.Min(H, rc.Y1); y++)
            for (int x = Math.Max(0, rc.X0); x < Math.Min(w, rc.X1); x++)
            {
                int o = (y * w + x) * 4; double l = 0.114 * f[o] + 0.587 * f[o + 1] + 0.299 * f[o + 2];
                if (count) { if (l >= threshold) sum += 1; } else sum += l;
            }
        return sum;
    }

    // ------------------------------------------------------------------------------------------ silhouette
    [Fact]
    public void The_procedural_silhouette_is_one_symmetric_standing_woman_of_plausible_size()
    {
        var s = CodeHologramShape.Procedural;
        double frac = s.Area() / (double)(CodeHologramShape.FieldW * CodeHologramShape.FieldH);
        Assert.InRange(frac, 0.08, 0.26);
        Assert.Equal(1, s.Components());
        // mirror symmetry about the body axis (the arms and legs are mirrored, so the mask is symmetric up to pixel rounding)
        int bad = 0, tot = 0, cx2 = (int)(s.BodyCx * 2) - 1;
        for (int y = 0; y < CodeHologramShape.FieldH; y += 3)
            for (int x = 0; x < CodeHologramShape.FieldW; x++)
            {
                int mx = cx2 - x; if (mx < 0 || mx >= CodeHologramShape.FieldW) continue;
                bool a = s.Mask[y * CodeHologramShape.FieldW + x], b = s.Mask[y * CodeHologramShape.FieldW + mx];
                if (a || b) { tot++; if (a != b) bad++; }
            }
        Assert.True(bad < tot * 0.02, $"asymmetric {bad}/{tot}");
        // head above shoulders above hips; neck narrower than head and shoulders; waist narrower than hips and shoulders
        Assert.True(s.HeadCy < 240 && 240 < 500);
        int neck = s.RowWidth(193), head = s.RowWidth((int)s.HeadCy), shoulders = s.RowWidth(245), waist = s.CentralWidth(388), hips = s.CentralWidth(500);
        Assert.True(neck < head && neck < shoulders, $"neck {neck} head {head} shoulders {shoulders}");
        Assert.True(waist < hips && waist < shoulders, $"waist {waist} hips {hips} shoulders {shoulders}");
        Assert.True(s.RowWidth((int)s.FloorY - 2) > 0 && s.RowWidth((int)s.TopY + 1) > 0 && s.RowWidth((int)s.FloorY + 3) == 0);
        Assert.All(s.Field.Take(5000), v => Assert.InRange((int)v, 0, 255));
    }

    // ------------------------------------------------------------------------------------------ determinism and numeric sanity
    [Fact]
    public void The_same_seed_and_the_same_updates_give_identical_frames_and_another_seed_does_not()
    {
        var a = Frame(Make(CodeHologramFraming.FullBody, 5)); var b = Frame(Make(CodeHologramFraming.FullBody, 5)); var c = Frame(Make(CodeHologramFraming.FullBody, 6));
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }

    [Fact]
    public void Odd_inputs_never_produce_a_broken_frame()
    {
        using var r = Make(CodeHologramFraming.Auto, 3, speaking: false);
        r.SetEnvelope(float.NaN); r.PushViseme("v2", float.NaN); r.PushViseme("nonsense", 1f);
        r.Update(5.0); r.Update(-1.0); r.Face.LookX = float.PositiveInfinity;
        r.Face.Presence = PortraitPresence.Stopped; r.Update(0.05); r.Resize(97, 211); r.Update(0.05);
        r.Render();
        var f = r.ReadbackBgra();
        Assert.Equal(97 * 211 * 4, f.Length);
        Assert.True(float.IsFinite(r.MouthOpen) && float.IsFinite(r.BlinkAmount) && float.IsFinite(r.CameraBlend));
        Assert.All(Enumerable.Range(0, 97 * 211).Select(i => f[i * 4 + 3]), a => Assert.Equal(255, a));
        Assert.Contains(f, v => v > 8);     // not black: the figure and rain are there
    }

    // ------------------------------------------------------------------------------------------ the face
    [Fact]
    public void The_luminous_mouth_aperture_grows_with_the_open_parameter()
    {
        using var r = Make();
        var counts = new List<double>();
        foreach (var open in new[] { "v0", "v6", "v2" })      // silence, a half-open vowel, a wide-open vowel
        {
            for (int i = 0; i < 25; i++) { r.PushViseme(open, 1f); r.Update(1 / 30.0); }
            var f = Frame(r); counts.Add(Luma(f, W, r.MouthRect, 235, count: true));
        }
        Assert.True(counts[1] > counts[0] * 1.3 + 3, string.Join(",", counts));
        Assert.True(counts[2] > counts[1] * 1.08, string.Join(",", counts));
        Assert.True(r.MouthRect.X1 - r.MouthRect.X0 >= 40, "the mouth is readable at the close-up (at least 40 px wide)");
    }

    [Fact]
    public void The_envelope_alone_also_opens_the_mouth_and_silence_closes_it()
    {
        using var r = Make();
        for (int i = 0; i < 20; i++) { r.SetEnvelope(0.9f); r.Update(1 / 30.0); }
        double open = Luma(Frame(r), W, r.MouthRect, 235, count: true);
        r.HaltLipSync(); for (int i = 0; i < 5; i++) r.Update(1 / 30.0);
        double shut = Luma(Frame(r), W, r.MouthRect, 235, count: true);
        Assert.True(open > shut + 20, $"{open} vs {shut}");
    }

    [Fact]
    public void A_blink_dims_the_glowing_eyes()
    {
        using var r = Make();
        r.BlinkOverride = 0; r.Update(0.01); var openEyes = Luma(Frame(r), W, r.EyesRect);
        r.BlinkOverride = 1; r.Update(0.01); var shut = Luma(Frame(r), W, r.EyesRect);
        Assert.True(shut < openEyes * 0.8, $"{shut} vs {openEyes}");
    }

    [Fact]
    public void The_camera_pushes_in_while_she_speaks_and_eases_back_when_she_is_quiet()
    {
        using var r = new CodeHologramRenderer(W, H);
        Assert.True(r.CameraBlend < 0.01f);
        r.Face.Presence = PortraitPresence.Speaking; for (int i = 0; i < 120; i++) r.Update(1 / 30.0);
        Assert.True(r.CameraBlend > 0.95f);
        r.Face.Presence = PortraitPresence.Idle; for (int i = 0; i < 200; i++) r.Update(1 / 30.0);
        Assert.True(r.CameraBlend < 0.05f);
        r.Framing = CodeHologramFraming.Bust; for (int i = 0; i < 120; i++) r.Update(1 / 30.0);
        Assert.True(r.CameraBlend > 0.95f);
    }

    [Fact]
    public void Speaking_makes_the_body_brighter_than_idle()
    {
        using var a = Make(CodeHologramFraming.FullBody, 4, speaking: false); using var b = Make(CodeHologramFraming.FullBody, 4, speaking: true);
        for (int i = 0; i < 20; i++) { b.PushViseme("v2", 1f); b.Update(1 / 30.0); a.Update(1 / 30.0); }
        long sa = Frame(a).Sum(v => (long)v), sb = Frame(b).Sum(v => (long)v);
        Assert.True(sb > sa, $"{sb} vs {sa}");
    }

    // ------------------------------------------------------------------------------------------ budget
    [Fact]
    public void A_frame_fits_the_budget_at_the_stage_size()
    {
        using var r = new CodeHologramRenderer(450, 800); r.Face.Presence = PortraitPresence.Speaking;
        for (int i = 0; i < 5; i++) { r.PushViseme("v2", 1f); r.Update(1 / 60.0); r.Render(); }
        var times = new List<double>();
        for (int i = 0; i < 25; i++) { r.PushViseme("v2", 1f); r.Update(1 / 60.0); var sw = Stopwatch.StartNew(); r.Render(); times.Add(sw.Elapsed.TotalMilliseconds); }
        times.Sort();
        Assert.True(times[times.Count / 2] < 45, $"median {times[times.Count / 2]:F1} ms (measured 11-13 ms on an idle 8-core PC; the bound allows a loaded test run)");
    }

    [Fact]
    public void The_built_in_glyph_atlas_has_distinct_non_empty_glyphs()
    {
        var a = GlyphAtlas.BuiltIn(); int gsz = a.CellW * a.CellH;
        Assert.True(a.Count >= 30);
        for (int g = 0; g < a.Count; g++) Assert.True(a.Alpha.Skip(g * gsz).Take(gsz).Any(v => v > 100), $"glyph {g} is empty");
    }

    // ------------------------------------------------------------------------------------------ settings plumbing
    [Fact]
    public void The_style_code_for_the_code_hologram_parses_persists_and_is_valid()
    {
        Assert.Equal(AvatarStyle.CodeHologram, AvatarOptions.ParseStyle("code")); Assert.Equal(AvatarStyle.CodeHologram, AvatarOptions.ParseStyle(" Code-Hologram "));
        Assert.Equal("code", AvatarOptions.StyleCode(AvatarStyle.CodeHologram)); Assert.True(AvatarOptions.IsStyleCode("CODE"));
        Assert.Equal(AvatarStyle.Auto, AvatarOptions.ParseStyle("")); Assert.Equal(AvatarStyle.Auto, AvatarOptions.ParseStyle("nonsense"));   // the default is unchanged
        Assert.Equal("photo", AvatarOptions.StyleCode(AvatarStyle.Photo));
    }

    [Fact]
    public void The_style_box_offers_the_code_hologram_and_the_look_box_is_disabled_for_it()
    {
        var port = new AvatarMemoryPort();
        var vm = new AvatarSettingsViewModel(port);
        Assert.Equal(4, vm.StyleOptions.Count);
        Assert.Contains(vm.StyleOptions, o => o.Value == AvatarStyle.CodeHologram && o.Label == "Code hologram");
        vm.Seed(AvatarOptions.Default with { Style = AvatarStyle.CodeHologram });
        Assert.Equal(AvatarStyle.CodeHologram, vm.Style); Assert.False(vm.LookApplies); Assert.NotEqual("", vm.LookNote);
        vm.Seed(AvatarOptions.Default);
        Assert.Equal(AvatarStyle.Photo, vm.Style);      // never chosen = still shown as Photo portrait
        vm.Style = AvatarStyle.CodeHologram;
        Assert.Equal("code", port.Plain.TryGetValue(SettingKeys.AvatarStyle, out var v) ? v : null);
    }

    [Fact]
    public void The_framing_setting_parses_persists_and_only_applies_to_the_code_hologram()
    {
        Assert.Equal(AvatarCodeFraming.Auto, AvatarOptions.ParseFraming("")); Assert.Equal(AvatarCodeFraming.Auto, AvatarOptions.ParseFraming("zoom"));
        Assert.Equal(AvatarCodeFraming.FullBody, AvatarOptions.ParseFraming(" FULL ")); Assert.Equal(AvatarCodeFraming.Bust, AvatarOptions.ParseFraming("bust"));
        Assert.Equal("full", AvatarOptions.FramingCode(AvatarCodeFraming.FullBody)); Assert.Equal("auto", AvatarOptions.FramingCode(AvatarCodeFraming.Auto));
        Assert.True(AvatarOptions.IsFramingCode("Bust")); Assert.False(AvatarOptions.IsFramingCode("zoom"));
        Assert.Equal("avatar.framing", SettingKeys.AvatarFraming);
        var port = new AvatarMemoryPort(); var vm = new AvatarSettingsViewModel(port);
        Assert.Equal(3, vm.FramingOptions.Count);
        vm.Seed(AvatarOptions.Default with { Style = AvatarStyle.Photo, CodeFraming = AvatarCodeFraming.Bust });
        Assert.False(vm.FramingApplies); Assert.NotEqual("", vm.FramingNote); Assert.Equal(AvatarCodeFraming.Bust, vm.Framing); Assert.Equal(AvatarCodeFraming.Bust, vm.Options.CodeFraming);
        vm.Style = AvatarStyle.CodeHologram; Assert.True(vm.FramingApplies); Assert.Equal("", vm.FramingNote);
        vm.Framing = AvatarCodeFraming.FullBody;
        Assert.Equal("full", port.Plain.TryGetValue(SettingKeys.AvatarFraming, out var v) ? v : null);
    }

    // ------------------------------------------------------------------------------------------ reference-guided mode (synthetic glow figure)
    private const int RW = 228, RH = 404;

    /// <summary>A drawn glow figure: faint vertical rain, a lit body with speckles, a head with two bright eyes and a bright smile, and violet hair strands on the left.</summary>
    private static (PortraitImage Img, HologramReferenceProfile Profile) Glow()
    {
        var px = new byte[RW * RH * 4];
        bool Body(int x, int y, out double e)
        {
            e = 0; double hx = (x - 114) / 22.0, hy = (y - 50) / 30.0;
            if (hx * hx + hy * hy < 1) { e = 1 - Math.Sqrt(hx * hx + hy * hy); return true; }                      // head
            if (Math.Abs(x - 114) < 9 && y >= 78 && y < 98) return true;                                          // neck
            if (Math.Abs(x - 114) < 42 && y >= 98 && y < 200) { e = 1 - Math.Abs(x - 114) / 42.0; return true; }  // torso
            if ((Math.Abs(x - 100) < 15 || Math.Abs(x - 128) < 15) && y >= 200 && y < 395) { e = 0.5; return true; } // legs
            return false;
        }
        for (int y = 0; y < RH; y++)
            for (int x = 0; x < RW; x++)
            {
                int o = (y * RW + x) * 4; double r = 0, g = 0, b = 0;
                if (x % 14 == 3 && (y / 5) % 3 != 0) { r = 0.04; g = 0.18; b = 0.20; }          // rain: dim, thin, vertical
                if (Body(x, y, out var e))
                {
                    double speck = ((x * 7 + y * 13) % 11 == 0) ? 0.55 : 0.0;
                    double rim = e < 0.1 ? 0.5 : 0.0;
                    r = 0.10 + speck * 0.5 + rim * 0.4; g = 0.42 + speck + rim; b = 0.75 + speck * 0.4 + rim * 0.4;
                    double ex = (x - 104) * (x - 104) + (y - 46) * (y - 46), ex2 = (x - 124) * (x - 124) + (y - 46) * (y - 46);
                    if (ex < 12 || ex2 < 12) { r = g = b = 0.95; }                                   // eyes
                    if (y >= 64 && y <= 66 && Math.Abs(x - 114) < 12) { r = g = b = 0.95; }          // smile
                }
                else if (y > 60 && y < 220 && x < 80 && x > 20 && (x + y) % 9 == 0 && x > 95 - (y - 60) * 0.3 - 60) { r = 0.4; g = 0.3; b = 0.9; }   // hair strands on the left
                px[o] = (byte)(Math.Min(1, r) * 255); px[o + 1] = (byte)(Math.Min(1, g) * 255); px[o + 2] = (byte)(Math.Min(1, b) * 255); px[o + 3] = 255;
            }
        var pr = new HologramReferenceProfile
        {
            Size = new[] { RW, RH }, EyeL = new float[] { 104, 46 }, EyeR = new float[] { 124, 46 }, EyeRadius = 5, Mouth = new float[] { 114, 65, 12 }, Head = new float[] { 114, 50, 22, 30 },
            TopY = 20, FloorY = 395, BodyCx = 114, HairTopY = 20, HairBottomY = 300,
            BodyLeft = new[] { new float[] { 0, 85 }, new float[] { 404, 80 } }, BodyRight = new[] { new float[] { 0, 145 }, new float[] { 404, 150 } },
        };
        return (new PortraitImage(RW, RH, px), pr);
    }

    private static HologramReference Ref() { var (i, p) = Glow(); return HologramReference.Prepare(i, p); }

    [Fact]
    public void The_reference_is_prepared_into_a_clean_body_a_hair_layer_and_a_shape_without_the_rain()
    {
        var r = Ref();
        Assert.True(r.BodyPixels > 5000 && r.HairPixels > 50, $"body {r.BodyPixels} hair {r.HairPixels}");
        Assert.Equal(1, r.Shape.Components());
        double frac = r.Shape.Area() / (double)(CodeHologramShape.FieldW * CodeHologramShape.FieldH);
        Assert.InRange(frac, 0.04, 0.30);
        // the faint rain column x = 17 is gone from the body layer (and from the hair layer: outside any strand)
        int rainLit = 0; for (int y = 250; y < 390; y++) { int i = (y * RW + 17) * 3; if (r.Body[i] + r.Body[i + 1] + r.Body[i + 2] > 0.05f || r.Hair[i] + r.Hair[i + 1] + r.Hair[i + 2] > 0.05f) rainLit++; }
        Assert.Equal(0, rainLit);
        Assert.All(r.Body, v => Assert.True(float.IsFinite(v) && v >= 0)); Assert.All(r.Hair, v => Assert.True(float.IsFinite(v) && v >= 0));
        Assert.InRange(r.Skin.B, 0.01, 3.0);
        // landmarks land inside the field, mouth below the eyes
        Assert.True(r.Shape.MouthCy > r.Shape.EyeY && r.Shape.EyeDx > 4);
    }

    [Fact]
    public void The_hair_wave_is_zero_at_the_roots_and_grows_towards_the_tips()
    {
        var r = Ref();
        float Amp(int x, int y) => r.Amp[y * RW + x];
        Assert.Equal(0f, Amp(114, 60));                  // on the head
        Assert.Equal(0f, Amp(110, 150));                 // inside the body corridor
        float near = Amp(75, 80), far = Amp(25, 200);
        Assert.True(far > near && far > 0.1f, $"near {near} far {far}");
        Assert.All(r.Amp, v => Assert.InRange(v, 0f, 1f));
        // and the renderer moves hair pixels only where the amplitude is non-zero: two times, same body, different hair
        using var a = new CodeHologramRenderer(W, H, r) { Framing = CodeHologramFraming.FullBody };
        a.Update(0.5); var f1 = Frame(a); for (int i = 0; i < 10; i++) a.Update(0.1); var f2 = Frame(a);
        Assert.NotEqual(f1, f2);
    }

    [Fact]
    public void The_reference_guided_figure_is_deterministic_lip_syncs_blinks_and_stays_finite()
    {
        var r = Ref();
        byte[] Run() { using var q = new CodeHologramRenderer(W, H, r, null, 9) { Framing = CodeHologramFraming.Bust }; q.Face.Presence = PortraitPresence.Speaking; for (int i = 0; i < 90; i++) q.Update(1 / 30.0); return Frame(q); }
        Assert.Equal(Run(), Run());
        using var rr = new CodeHologramRenderer(W, H, r) { Framing = CodeHologramFraming.Bust }; rr.Face.Presence = PortraitPresence.Speaking;
        Assert.True(rr.ReferenceGuided);
        for (int i = 0; i < 90; i++) rr.Update(1 / 30.0);
        var counts = new List<double>();
        foreach (var v in new[] { "v0", "v6", "v2" })
        {
            for (int i = 0; i < 25; i++) { rr.PushViseme(v, 1f); rr.Update(1 / 30.0); }
            counts.Add(Luma(Frame(rr), W, rr.MouthRect, 235, count: true));
        }
        Assert.True(counts[2] > counts[0] * 1.3 + 3, string.Join(",", counts));
        rr.HaltLipSync(); rr.Update(0.2); rr.BlinkOverride = 0; rr.Update(0.01); var open = Luma(Frame(rr), W, rr.EyesRect); rr.BlinkOverride = 1; rr.Update(0.01); var shut = Luma(Frame(rr), W, rr.EyesRect);
        Assert.True(shut < open * 0.9, $"{shut} vs {open}");
        rr.SetEnvelope(float.NaN); rr.Update(5.0); rr.Resize(101, 223); rr.Render();
        Assert.Contains(rr.ReadbackBgra(), b => b > 8);
    }

    [Fact]
    public void A_reference_profile_that_does_not_fit_the_picture_is_refused_with_a_reason_and_missing_files_mean_no_reference()
    {
        var (img, p) = Glow();
        p.Size = new[] { 10, 10 };
        Assert.Throws<PortraitPackException>(() => HologramReference.Prepare(img, p));
        var (_, p2) = Glow(); p2.BodyLeft = Array.Empty<float[]>();
        Assert.Throws<PortraitPackException>(() => HologramReference.Prepare(img, p2));
        Assert.Throws<PortraitPackException>(() => HologramReferenceProfile.Parse("{ nope"));
        var back = HologramReferenceProfile.Parse(System.Text.Json.JsonSerializer.Serialize(Glow().Profile, HologramReferenceProfile.Json)); back.Validate(RW, RH);
        Assert.Null(HologramReference.Locate(Path.Combine(Path.GetTempPath(), "vaani-no-such-reference-" + Guid.NewGuid().ToString("N"))));
        // without a reference the renderer is the procedural figure
        using var plain = new CodeHologramRenderer(W, H); Assert.False(plain.ReferenceGuided); Assert.False(plain.Shape.FromImage);
    }
}
