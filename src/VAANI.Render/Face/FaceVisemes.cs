// SAPI 5 viseme (SP_VISEME_0..21, "based on the Disney visemes") -> VRM vowel shapes aa/ih/ou/ee/oh, from docs/AVATAR_FACE_RESEARCH.md section 2.3.
// Viseme 21 (p b m) is a hard closure: it overrides every opening shape (VRM overrideMouth semantics) and always wins over emotion mouth shapes.
using System;

namespace VAANI.Render.Face;

public static class FaceVisemes
{
    public const int Count = 22;
    public const int Silence = 0;
    public const int Closure = 21;
    /// <summary>f / v: lower lip touches the upper teeth, the jaw stays nearly shut.</summary>
    public const int LabioDental = 18;

    // order of the five channels in a row
    private const int AA = 0, IH = 1, OU = 2, EE = 3, OH = 4;

    // A (start) and B (end) rows per viseme; non-diphthongs have B == A. Row = 5 floats.
    private static readonly float[] A = new float[Count * 5];
    private static readonly float[] B = new float[Count * 5];

    static FaceVisemes()
    {
        void S(int id, float aa = 0, float ih = 0, float ou = 0, float ee = 0, float oh = 0)
        {
            int o = id * 5; A[o + AA] = aa; A[o + IH] = ih; A[o + OU] = ou; A[o + EE] = ee; A[o + OH] = oh;
            for (int k = 0; k < 5; k++) B[o + k] = A[o + k];
        }
        void Diph(int id, float aa, float ih, float ou, float ee, float oh, int ob0, float baa, float bih, float bou, float bee, float boh)
        {
            S(id, aa, ih, ou, ee, oh);
            int o = id * 5; B[o + AA] = baa; B[o + IH] = bih; B[o + OU] = bou; B[o + EE] = bee; B[o + OH] = boh;
        }
        S(0);
        S(1, aa: .6f, ee: .2f);
        S(2, aa: 1f);
        S(3, aa: .3f, oh: .8f);
        S(4, aa: .2f, ee: .7f);
        S(5, ih: .3f, ou: .4f);
        S(6, ih: .9f);
        S(7, ou: 1f);
        S(8, oh: 1f);
        Diph(9, 1f, 0, 0, 0, 0, 0, 0, 0, .8f, 0, 0);       // aw: aa -> ou
        Diph(10, 0, 0, 0, 0, .9f, 0, 0, .7f, 0, 0, 0);     // oy: oh -> ih
        Diph(11, .9f, 0, 0, 0, 0, 0, 0, .7f, 0, 0, 0);     // ay: aa -> ih
        S(12, aa: .3f);
        S(13, ou: .5f);
        S(14, aa: .3f, ih: .2f);
        S(15, ih: .5f);
        S(16, ih: .3f, ou: .5f);
        S(17, aa: .2f, ih: .4f);
        S(18, ih: .3f);
        S(19, aa: .2f, ih: .4f);
        S(20, aa: .4f, ih: .2f);
        S(21);   // closure: all open shapes 0
    }

    public static bool IsValid(int id) => id >= 0 && id < Count;
    public static bool IsClosure(int id) => id == Closure;

    /// <summary>Target of one vowel channel (0 aa, 1 ih, 2 ou, 3 ee, 4 oh) for viseme <paramref name="id"/> at progress 0..1 (diphthongs blend A to B).</summary>
    public static float Weight(int id, int channel, float progress)
    {
        if (!IsValid(id) || channel < 0 || channel > 4) return 0f;
        int o = id * 5 + channel;
        float p = progress < 0 ? 0 : progress > 1 ? 1 : progress;
        return A[o] + (B[o] - A[o]) * p;
    }

    /// <summary>The five channels as the VRM presets they drive, in order aa, ih, ou, ee, oh.</summary>
    public static FaceExpression ChannelPreset(int channel) => channel switch
    {
        0 => FaceExpression.Aa, 1 => FaceExpression.Ih, 2 => FaceExpression.Ou, 3 => FaceExpression.Ee, _ => FaceExpression.Oh,
    };

    /// <summary>Parses "v21", "V21" or "21" (the id string the wiring sends through IVisemeSink). False for anything else, including "envelope".</summary>
    public static bool TryParseId(string? s, out int id)
    {
        id = -1;
        if (string.IsNullOrEmpty(s)) return false;
        var span = s.AsSpan().Trim();
        if (span.Length > 0 && (span[0] == 'v' || span[0] == 'V')) span = span[1..];
        return int.TryParse(span, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out id) && IsValid(id);
    }

    public static string Name(int id) => IsValid(id) ? "v" + id.ToString(System.Globalization.CultureInfo.InvariantCulture) : "v?";
}
