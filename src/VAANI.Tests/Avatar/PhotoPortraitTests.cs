// Photo portrait: profile validation, matte, and the 2.5D warp renderer. The pictures here are synthetic (a drawn face on a flat grey backdrop);
// nobody's real photo is in the repository. The owner's real pack is only used by the live screenshots, never by a test that must pass on a clean checkout.
using VAANI.Render.Portrait;
using VAANI.Shell.Ports;
using Xunit;

namespace VAANI.Tests.Avatar;

public class PhotoPortraitTests
{
    private const int W = 256, H = 256;

    /// <summary>Grey backdrop, a skin-coloured face ellipse, dark eyes, red lips.</summary>
    private static PortraitImage Synthetic()
    {
        var px = new byte[W * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                byte r = 140, g = 130, b = 125;
                double ex = (x - 128) / 70.0, ey = (y - 130) / 95.0;
                if (ex * ex + ey * ey < 1) { r = 225; g = 175; b = 150; }
                if (Math.Abs(x - 100) < 12 && Math.Abs(y - 110) < 4 || Math.Abs(x - 156) < 12 && Math.Abs(y - 110) < 4) { r = 40; g = 30; b = 30; }
                if (Math.Abs(x - 128) < 22 && Math.Abs(y - 180) < 7) { r = 190; g = 70; b = 80; }
                int i = (y * W + x) * 4; px[i] = r; px[i + 1] = g; px[i + 2] = b; px[i + 3] = 255;
            }
        return new PortraitImage(W, H, px);
    }

    private static PhotoPortraitProfile Profile() => new()
    {
        Size = new[] { W, H },
        Background = new PhotoBackground { Color = new[] { 140, 130, 125 }, Tolerance = new float[] { 7, 17 } },
        EyeL = new PhotoEye { Iris = new float[] { 100, 110 }, IrisRadius = 6, Outer = new float[] { 86, 110 }, Inner = new float[] { 114, 110 }, UpperLidY = 104, LowerLidY = 116, CreaseY = 98 },
        EyeR = new PhotoEye { Iris = new float[] { 156, 110 }, IrisRadius = 6, Outer = new float[] { 170, 110 }, Inner = new float[] { 142, 110 }, UpperLidY = 104, LowerLidY = 116, CreaseY = 98 },
        BrowL = new float[] { 100, 92 }, BrowR = new float[] { 156, 92 }, NoseTip = new float[] { 128, 150 },
        Mouth = new PhotoMouth { Left = new float[] { 104, 180 }, Right = new float[] { 152, 180 }, SeamY = 180, UpperLipTop = new float[] { 128, 173 }, LowerLipBottom = new float[] { 128, 188 }, MaxOpenPx = 12 },
        Chin = new float[] { 128, 222 }, JawL = new float[] { 80, 195 }, JawR = new float[] { 176, 195 },
        FaceEllipse = new float[] { 128, 130, 70, 95 },
    };

    internal static PhotoPortraitPack Pack(PhotoPortraitProfile? p = null) => new() { Folder = "synthetic", Profile = p ?? Profile(), Image = Synthetic() };

    private static byte[] Frame(PhotoPortraitRenderer r) { r.Render(); return r.ReadbackBgra(); }

    private static long Diff(byte[] a, byte[] b) { long d = 0; for (int i = 0; i < a.Length; i++) d += Math.Abs(a[i] - b[i]); return d; }

    // ------------------------------------------------------------------------------------------ profile
    [Fact]
    public void A_good_profile_validates_and_survives_a_json_round_trip()
    {
        var p = Profile(); p.Validate(W, H);
        var json = System.Text.Json.JsonSerializer.Serialize(p, PhotoPortraitProfile.Json);
        var back = PhotoPortraitProfile.Parse(json); back.Validate(W, H);
        Assert.Equal(p.Mouth.SeamY, back.Mouth.SeamY); Assert.Equal(PhotoPortraitProfile.Format, back.FormatId);
    }

    [Fact]
    public void A_bad_profile_gives_a_typed_reason_not_a_crash()
    {
        var p = Profile(); p.Mouth.SeamY = 100;                                    // above the upper lip
        Assert.Contains("seamY", Assert.Throws<PortraitPackException>(() => p.Validate(W, H)).Message);
        p = Profile(); p.Chin = new float[] { 128, 9999 };
        Assert.Contains("outside", Assert.Throws<PortraitPackException>(() => p.Validate(W, H)).Message);
        p = Profile(); p.FormatId = "other/9";
        Assert.Contains("format", Assert.Throws<PortraitPackException>(() => p.Validate(W, H)).Message);
        Assert.Contains("not valid JSON", Assert.Throws<PortraitPackException>(() => PhotoPortraitProfile.Parse("{ nope")).Message);
    }

    [Fact]
    public void Loading_a_folder_checks_the_files_and_the_picture_size()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-photo-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(PhotoPortraitPack.Locate(dir));
            Assert.Contains("not found", Assert.Throws<PortraitPackException>(() => PhotoPortraitPack.Load(dir, (_, _) => Synthetic())).Message);
            File.WriteAllText(Path.Combine(dir, PhotoPortraitProfile.FileName), System.Text.Json.JsonSerializer.Serialize(Profile(), PhotoPortraitProfile.Json));
            Assert.Equal(dir, PhotoPortraitPack.Locate(dir));
            Assert.Contains("portrait.png", Assert.Throws<PortraitPackException>(() => PhotoPortraitPack.Load(dir, (_, _) => Synthetic())).Message);      // picture missing
            File.WriteAllBytes(Path.Combine(dir, "portrait.png"), new byte[] { 1 });
            Assert.Equal(W, PhotoPortraitPack.Load(dir, (_, _) => Synthetic()).Image.Width);
            Assert.Contains("256x256", Assert.Throws<PortraitPackException>(() => PhotoPortraitPack.Load(dir, (_, _) => new PortraitImage(128, 128, new byte[128 * 128 * 4]))).Message);
            Assert.Contains("could not be read", Assert.Throws<PortraitPackException>(() => PhotoPortraitPack.Load(dir, (_, _) => throw new InvalidDataException())).Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void The_photo_folder_lives_beside_the_head_pack_and_honours_the_models_variable()
    {
        var old = Environment.GetEnvironmentVariable("VAANI_MODELS_DIR");
        try
        {
            Environment.SetEnvironmentVariable("VAANI_MODELS_DIR", Path.Combine(Path.GetTempPath(), "vaani-models-x"));
            Assert.Equal(Path.Combine(Path.GetTempPath(), "vaani-models-x", "avatar", "photo"), PhotoPortraitPack.DefaultFolder());
        }
        finally { Environment.SetEnvironmentVariable("VAANI_MODELS_DIR", old); }
    }

    // ------------------------------------------------------------------------------------------ matte
    [Fact]
    public void The_matte_removes_the_flat_backdrop_and_keeps_the_face()
    {
        var m = Pack().Prepare();
        int At(int x, int y) => m.Premul[(y * m.Scale * m.Width + x * m.Scale) * 4 + 3];
        Assert.True(At(8, 128) < 30, "backdrop is still opaque");
        Assert.True(At(128, 130) > 240, "face is not opaque");
    }

    // ------------------------------------------------------------------------------------------ renderer
    [Fact]
    public void An_open_mouth_cuts_the_mesh_and_changes_the_picture_and_closing_restores_it()
    {
        using var r = new PhotoPortraitRenderer(Pack(), 320, 320);
        r.Update(0.1); var closed = Frame(r); Assert.True(r.LastGapPixels < 0.9f, "gap " + r.LastGapPixels);
        Assert.True(r.PushViseme("v2", 1f));
        for (int i = 0; i < 20; i++) r.Update(0.02);
        var open = Frame(r);
        Assert.True(r.LastGapPixels > 4f, "no gap: " + r.LastGapPixels);
        Assert.True(Diff(closed, open) > 20000, "the open mouth looks like the closed one: " + Diff(closed, open));
        r.HaltLipSync(); for (int i = 0; i < 30; i++) r.Update(0.02); Frame(r);
        Assert.True(r.LastGapPixels < 0.9f, "gap " + r.LastGapPixels);
    }

    [Fact]
    public void Different_mouth_shapes_look_different()
    {
        using var r = new PhotoPortraitRenderer(Pack(), 320, 320);
        byte[] Shape(string id) { r.HaltLipSync(); r.PushViseme(id, 1f); for (int i = 0; i < 25; i++) r.Update(0.02); return Frame(r); }
        var aa = Shape("v2"); var oo = Shape("v7"); var ee = Shape("v6"); var mm = Shape("v21");
        Assert.True(Diff(aa, oo) > 5000); Assert.True(Diff(oo, ee) > 5000); Assert.True(Diff(aa, ee) > 5000); Assert.True(Diff(aa, mm) > 20000);
    }

    [Fact]
    public void The_envelope_alone_drives_the_jaw_and_a_zero_frame_closes_it()
    {
        using var r = new PhotoPortraitRenderer(Pack(), 320, 320);
        var open = new List<float>();
        foreach (var level in new[] { 0f, 0.9f, 0.9f, 0f, 0f, 0.5f, 0f })
        {
            r.SetEnvelope(level);
            for (int i = 0; i < 2; i++) { r.Update(0.02); }          // one 40 ms audio frame
            open.Add(r.MouthOpen);
        }
        Assert.True(open[2] > open[0] + 0.3f); Assert.True(open[4] < open[2] - 0.2f); Assert.True(open.Max() - open.Min() > 0.4f);
    }

    [Fact]
    public void Blinking_changes_the_eye_region_and_time_alone_moves_the_head_a_little()
    {
        using var r = new PhotoPortraitRenderer(Pack(), 320, 320);
        r.BlinkOverride = 0f; r.Update(0.05); var openEyes = Frame(r);
        r.BlinkOverride = 1f; r.Update(0.05); var shut = Frame(r);
        Assert.True(Diff(openEyes, shut) > 3000, "blink did not change the picture");
        Assert.True(r.BlinkAmount > 0.9f);
        r.BlinkOverride = null; var a = Frame(r); for (int i = 0; i < 90; i++) r.Update(1 / 30.0); var b = Frame(r);
        Assert.True(Diff(a, b) > 0, "breathing / sway never changes the picture");
    }

    [Fact]
    public void Rendering_is_deterministic_and_resize_keeps_working()
    {
        using var a = new PhotoPortraitRenderer(Pack(), 200, 260); using var b = new PhotoPortraitRenderer(Pack(), 200, 260);
        a.BlinkOverride = b.BlinkOverride = 0f; a.Update(0.1); b.Update(0.1);
        Assert.Equal(Frame(a), Frame(b));
        a.Resize(300, 300); Assert.Equal(300 * 300 * 4, Frame(a).Length);
        Assert.True(a.TriangleCount > 1000);
    }

    // ------------------------------------------------------------------------------------------ style setting
    [Theory]
    [InlineData("photo", AvatarStyle.Photo)]
    [InlineData("SCAN", AvatarStyle.Scan3D)]
    [InlineData("builtin", AvatarStyle.BuiltIn)]
    [InlineData("", AvatarStyle.Auto)]
    [InlineData("nonsense", AvatarStyle.Auto)]
    public void The_style_setting_parses_and_unknown_values_fall_back_to_auto(string code, AvatarStyle expected)
    {
        Assert.Equal(expected, AvatarOptions.ParseStyle(code));
        Assert.True(AvatarOptions.IsStyleCode("photo")); Assert.False(AvatarOptions.IsStyleCode("nonsense"));
    }
}
