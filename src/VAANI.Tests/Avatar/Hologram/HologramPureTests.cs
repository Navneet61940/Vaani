using System.Numerics;
using VAANI.Render.Hologram;
using Xunit;

namespace VAANI.Tests.Avatar.Hologram;

/// <summary>GPU-free parts: glyph atlas, state tints, camera framing and drift.</summary>
public sealed class HologramPureTests
{
    [Fact]
    public void GlyphAtlas_HasSixteenDistinctNonEmptyGlyphs_Deterministic()
    {
        var a = GlyphAtlas.Build();
        Assert.Equal(GlyphAtlas.Width * GlyphAtlas.Height, a.Length);
        Assert.Equal(a, GlyphAtlas.Build());
        var cells = new HashSet<string>();
        for (int g = 0; g < GlyphAtlas.GlyphCount; g++)
        {
            Assert.InRange(GlyphAtlas.LitPixels(a, g), 20, 200);
            var cell = new byte[GlyphAtlas.CellSize * GlyphAtlas.CellSize];
            for (int y = 0; y < GlyphAtlas.CellSize; y++)
                Array.Copy(a, y * GlyphAtlas.Width + g * GlyphAtlas.CellSize, cell, y * GlyphAtlas.CellSize, GlyphAtlas.CellSize);
            Assert.True(cells.Add(Convert.ToBase64String(cell)), $"glyph {GlyphAtlas.Characters[g]} duplicates another");
        }
        // '1' is thinner than '0' and '8'
        Assert.True(GlyphAtlas.LitPixels(a, 1) < GlyphAtlas.LitPixels(a, 8));
    }

    [Fact]
    public void Tints_DifferPerMood_AndFollowRules()
    {
        var moods = Enum.GetValues<HologramMood>();
        var tints = moods.Select(m => HologramStateTints.Evaluate(m, 1.3, 0.5f, false)).ToArray();
        for (int a = 0; a < tints.Length; a++)
        for (int b = a + 1; b < tints.Length; b++)
            Assert.NotEqual(tints[a], tints[b]);

        var idle = HologramStateTints.Evaluate(HologramMood.Idle, 0, 0, false);
        Assert.True(idle.Rim.Z > idle.Rim.X, "idle rim is blue");
        var listen = HologramStateTints.Evaluate(HologramMood.Listening, 0, 0, false);
        Assert.True(listen.Brightness > idle.Brightness && listen.Rim.Y > idle.Rim.Y, "listening is brighter cyan");
        var stop = HologramStateTints.Evaluate(HologramMood.Stopped, 0, 0, false);
        Assert.True(stop.Still && stop.Flicker == 0 && stop.RainSpeed == 0 && stop.Glitch == 0);
        Assert.True(stop.Rim.X > stop.Rim.Z && stop.Brightness < idle.Brightness, "E-STOP is dim red");
        var err = HologramStateTints.Evaluate(HologramMood.Error, 0, 0, false);
        Assert.True(err.Rim.X > err.Rim.Z, "error is amber");
        var s0 = HologramStateTints.Evaluate(HologramMood.Speaking, 0, 0f, false);
        var s1 = HologramStateTints.Evaluate(HologramMood.Speaking, 0, 1f, false);
        Assert.True(s1.Brightness > s0.Brightness && s1.Glyph.X > s0.Glyph.X, "speaking pulses warm with the envelope");
        // thinking pulses slowly over time
        var t0 = HologramStateTints.Evaluate(HologramMood.Thinking, 0.0, 0, false);
        var t1 = HologramStateTints.Evaluate(HologramMood.Thinking, 0.6, 0, false);
        Assert.NotEqual(t0.Rim, t1.Rim);
        // reduce motion lowers flicker and rain speed, no glitch
        var rm = HologramStateTints.Evaluate(HologramMood.Idle, 0, 0, true);
        Assert.True(rm.Flicker < idle.Flicker && rm.RainSpeed < idle.RainSpeed && rm.Glitch == 0);
        // deterministic and NaN-safe
        Assert.Equal(HologramStateTints.Evaluate(HologramMood.Thinking, 7.7, 0.2f, false), HologramStateTints.Evaluate(HologramMood.Thinking, 7.7, 0.2f, false));
        var nan = HologramStateTints.Evaluate(HologramMood.Speaking, double.NaN, float.NaN, false);
        Assert.True(float.IsFinite(nan.Brightness));
        Assert.Throws<ArgumentOutOfRangeException>(() => HologramStateTints.Evaluate((HologramMood)99, 0, 0, false));
    }

    private static HologramCamera Cam(CameraFraming f, int w, int h)
    {
        var c = new HologramCamera { Framing = f };
        c.SetSubject(new Vector3(-0.3f, 0, -0.15f), new Vector3(0.3f, 1.6f, 0.15f), new Vector3(-0.1f, 1.38f, -0.1f), new Vector3(0.1f, 1.6f, 0.12f));
        c.SetViewport(w, h);
        return c;
    }

    private static Vector2 Px(HologramCamera c, Vector3 p, int w, int h)
    {
        var clip = Vector4.Transform(new Vector4(p, 1), c.ViewProjection);
        return new Vector2((clip.X / clip.W * 0.5f + 0.5f) * w, (0.5f - clip.Y / clip.W * 0.5f) * h);
    }

    [Fact]
    public void FullBody_PortraitShowsFeetToHairWithFloorRoom()
    {
        var c = Cam(CameraFraming.FullBody, 360, 640);
        c.Update(0, reduceMotion: true, still: false);
        var feet = Px(c, new Vector3(0, 0, 0), 360, 640);
        var top = Px(c, new Vector3(0, 1.6f, 0), 360, 640);
        Assert.InRange(top.Y, 5, 80);
        Assert.InRange(feet.Y, 560, 635);
        Assert.InRange(feet.X, 170, 190);
    }

    [Fact]
    public void Drift_IsSubtle_AndOffForReduceMotionOrStill()
    {
        var c = Cam(CameraFraming.FullBody, 360, 640);
        c.Update(10, reduceMotion: true, still: false);
        var a = c.Position;
        c.Update(20, reduceMotion: true, still: false);
        Assert.Equal(a, c.Position);
        c.Update(20, reduceMotion: false, still: true);
        Assert.Equal(a, c.Position);
        float maxMove = 0;
        for (int i = 0; i < 300; i++)
        {
            c.Update(i * 0.5, false, false);
            maxMove = MathF.Max(maxMove, Vector3.Distance(c.Position, a));
        }
        Assert.InRange(maxMove, 0.005f, 0.08f);
    }

    [Fact]
    public void Bust_MakesHeadLargeAt512()
    {
        var c = Cam(CameraFraming.Bust, 512, 512);
        c.Update(0, true, false);
        var r = c.ProjectHeadRect(512, 512);
        Assert.True(r.Height >= 300, $"head is {r.Height} px tall in a 512 px bust frame");
        Assert.InRange(r.Y, -20, 80);
    }
}
