using System.Numerics;

namespace VAANI.Render.Hologram;

/// <summary>
/// Pure state -> tint mapping (no GPU): idle blue; listening brighter cyan; thinking slow violet pulse; speaking warm accent
/// pulses with the speech envelope; error amber; Stopped (E-STOP / kill switch) dim red and still. Reduce-motion lowers
/// flicker, glitch, pulse depth and rain speed. Deterministic in (mood, time, envelope, reduceMotion).
/// </summary>
public static class HologramStateTints
{
    // Reference palette (girl.mp4 frames): cyan-white rim, deep blue fill, violet hair streaks, pale cyan glyphs, grey-teal rain.
    private static readonly Vector3 RimIdle = Rgb(0x6F, 0xC4, 0xFF);
    private static readonly Vector3 FillLowIdle = Rgb(0x1C, 0x8C, 0xFF);   // cyan-blue (feet / legs)
    private static readonly Vector3 FillHighIdle = Rgb(0x3A, 0x4C, 0xFF);  // blue -> violet toward the head
    private static readonly Vector3 GlyphIdle = Rgb(0xA8, 0xE8, 0xFF);
    private static readonly Vector3 HairStreakIdle = Rgb(0xA0, 0x4E, 0xFF);
    private static readonly Vector3 EyeIdle = Rgb(0x9C, 0xEC, 0xFF);
    private static readonly Vector3 RainIdle = Rgb(0x7F, 0xB4, 0xB8);
    private static readonly Vector3 FloorIdle = Rgb(0x4E, 0x5C, 0xFF);

    private static readonly Vector3 Cyan = Rgb(0x5C, 0xF0, 0xFF);
    private static readonly Vector3 Violet = Rgb(0x9A, 0x5C, 0xFF);
    private static readonly Vector3 Warm = Rgb(0xFF, 0x9A, 0x4A);      // brand warm accent #FF8F3C family
    private static readonly Vector3 Amber = Rgb(0xFF, 0xB0, 0x2E);
    private static readonly Vector3 StopRed = Rgb(0xC0, 0x24, 0x2C);

    public static HologramTint Evaluate(HologramMood mood, double timeSeconds, float envelope, bool reduceMotion)
    {
        if (!Enum.IsDefined(mood)) throw new ArgumentOutOfRangeException(nameof(mood));
        float t = double.IsFinite(timeSeconds) ? (float)(timeSeconds % 3600.0) : 0f;
        float env = float.IsFinite(envelope) ? Math.Clamp(envelope, 0f, 1f) : 0f;
        float motion = reduceMotion ? 0.3f : 1f;

        var tint = new HologramTint(
            Rim: RimIdle, FillLow: FillLowIdle, FillHigh: FillHighIdle, Glyph: GlyphIdle, HairStreak: HairStreakIdle,
            Eye: EyeIdle, Rain: RainIdle, Floor: FloorIdle,
            Brightness: 1f, Flicker: 0.05f * motion, Glitch: (reduceMotion ? 0f : 1f), RainSpeed: reduceMotion ? 0.35f : 1f,
            EyeGlow: 1f, Still: false);

        switch (mood)
        {
            case HologramMood.Idle:
            {
                float breathe = 0.5f + 0.5f * MathF.Sin(t * 2f * MathF.PI / 6f);
                tint = tint with { Brightness = 0.96f + 0.04f * breathe * motion };
                break;
            }
            case HologramMood.Listening:
                tint = tint with
                {
                    Rim = Vector3.Lerp(RimIdle, Cyan, 0.55f),
                    FillLow = Vector3.Lerp(FillLowIdle, Cyan, 0.35f),
                    FillHigh = Vector3.Lerp(FillHighIdle, Cyan, 0.25f),
                    Glyph = Vector3.Lerp(GlyphIdle, Cyan, 0.3f),
                    Brightness = 1.12f,
                    EyeGlow = 1.2f,
                };
                break;
            case HologramMood.Thinking:
            {
                float pulse = 0.5f + 0.5f * MathF.Sin(t * 2f * MathF.PI / 2.4f); // slow 2.4 s pulse
                float k = (0.25f + 0.35f * pulse * motion);
                tint = tint with
                {
                    Rim = Vector3.Lerp(RimIdle, Violet, k),
                    FillHigh = Vector3.Lerp(FillHighIdle, Violet, k),
                    FillLow = Vector3.Lerp(FillLowIdle, Violet, k * 0.5f),
                    Glyph = Vector3.Lerp(GlyphIdle, Violet, k * 0.5f),
                    Floor = Vector3.Lerp(FloorIdle, Violet, k),
                    Brightness = 0.95f + 0.1f * pulse * motion,
                };
                break;
            }
            case HologramMood.Speaking:
            {
                float k = 0.08f + 0.32f * env;
                tint = tint with
                {
                    Rim = Vector3.Lerp(RimIdle, Warm, k * 0.6f),
                    Glyph = Vector3.Lerp(GlyphIdle, Warm, k),
                    Floor = Vector3.Lerp(FloorIdle, Warm, k * 0.5f),
                    Brightness = 1f + 0.18f * env,
                    EyeGlow = 1.1f + 0.2f * env,
                };
                break;
            }
            case HologramMood.Error:
                tint = tint with
                {
                    Rim = Vector3.Lerp(RimIdle, Amber, 0.85f),
                    FillLow = Vector3.Lerp(FillLowIdle, Amber, 0.6f),
                    FillHigh = Vector3.Lerp(FillHighIdle, Amber, 0.6f),
                    Glyph = Vector3.Lerp(GlyphIdle, Amber, 0.75f),
                    HairStreak = Vector3.Lerp(HairStreakIdle, Amber, 0.5f),
                    Floor = Vector3.Lerp(FloorIdle, Amber, 0.7f),
                    Rain = Vector3.Lerp(RainIdle, Amber, 0.6f),
                    Brightness = 0.9f,
                };
                break;
            case HologramMood.Stopped:
                tint = tint with
                {
                    Rim = StopRed * 0.7f,
                    FillLow = Vector3.Lerp(FillLowIdle, StopRed, 0.9f) * 0.45f,
                    FillHigh = Vector3.Lerp(FillHighIdle, StopRed, 0.9f) * 0.45f,
                    Glyph = Vector3.Lerp(GlyphIdle, StopRed, 0.85f) * 0.5f,
                    HairStreak = Vector3.Lerp(HairStreakIdle, StopRed, 0.8f) * 0.5f,
                    Eye = Vector3.Lerp(EyeIdle, StopRed, 0.75f),
                    Floor = StopRed * 0.5f,
                    Rain = Vector3.Lerp(RainIdle, StopRed, 0.8f) * 0.4f,
                    Brightness = 0.55f,
                    Flicker = 0f,
                    Glitch = 0f,
                    RainSpeed = 0f,
                    EyeGlow = 0.45f,
                    Still = true,
                };
                break;
        }
        return tint;
    }

    private static Vector3 Rgb(byte r, byte g, byte b) => new(r / 255f, g / 255f, b / 255f);
}
