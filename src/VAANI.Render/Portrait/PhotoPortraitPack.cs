// PhotoPortraitPack: the person's own photo + its landmark profile (docs/AVATAR.md, "Your own photo"), read from
// %LOCALAPPDATA%\Vaani\models\avatar\photo\ (VAANI_MODELS_DIR honoured). Vaani ships NO photo; this file only reads one.
// Prepare() turns the flat-backdrop photo into a premultiplied RGBA matte (backdrop removed, halo cleaned, soft border fade, rim light) at 2x size.
using System.Numerics;

namespace VAANI.Render.Portrait;

public sealed class PhotoPortraitPack
{
    public required string Folder { get; init; }
    public required PhotoPortraitProfile Profile { get; init; }
    /// <summary>The photo as decoded (straight RGBA8, rows top to bottom).</summary>
    public required PortraitImage Image { get; init; }

    /// <summary>The folder Vaani looks in: <see cref="PortraitPack.DefaultFolder"/>\photo.</summary>
    public static string DefaultFolder() => Path.Combine(PortraitPack.DefaultFolder(), "photo");

    /// <summary>The folder that holds the profile json, or null when no photo is installed.</summary>
    public static string? Locate(string? folder = null)
    {
        var f = folder ?? DefaultFolder();
        return File.Exists(Path.Combine(f, PhotoPortraitProfile.FileName)) ? f : null;
    }

    /// <summary>Reads profile + picture and checks them. Throws <see cref="PortraitPackException"/> with a plain reason.</summary>
    public static PhotoPortraitPack Load(string folder, Func<string, int, PortraitImage> decode, int maxWidth = 2048)
    {
        var jsonPath = Path.Combine(folder, PhotoPortraitProfile.FileName);
        if (!File.Exists(jsonPath)) throw new PortraitPackException($"{PhotoPortraitProfile.FileName} not found in {folder}");
        var profile = PhotoPortraitProfile.Parse(File.ReadAllText(jsonPath));
        var imgName = Path.GetFileName(profile.Image ?? "");
        if (string.IsNullOrEmpty(imgName)) throw new PortraitPackException("the profile names no image file");
        var imgPath = Path.Combine(folder, imgName);
        if (!File.Exists(imgPath)) throw new PortraitPackException($"the picture {imgName} named by the profile is not in {folder}");
        PortraitImage img;
        try { img = decode(imgPath, maxWidth); }
        catch (Exception ex) { throw new PortraitPackException($"the picture {imgName} could not be read ({ex.GetType().Name})"); }
        if (profile.Size is { Length: 2 } s && s[0] > 0 && s[1] > 0 && (s[0] != img.Width || s[1] != img.Height))
            throw new PortraitPackException($"the profile was made for a {s[0]}x{s[1]} picture but {imgName} is {img.Width}x{img.Height}");
        profile.Validate(img.Width, img.Height);
        return new PhotoPortraitPack { Folder = folder, Profile = profile, Image = img };
    }

    /// <summary>Premultiplied RGBA8 matte at <see cref="MatteImage.Scale"/> times the photo size.</summary>
    public sealed record MatteImage(int Width, int Height, int Scale, byte[] Premul);

    public MatteImage Prepare() => PhotoMatte.Build(Image, Profile.Background);
}

internal static class PhotoMatte
{
    public static PhotoPortraitPack.MatteImage Build(PortraitImage img, PhotoBackground bg)
    {
        int w = img.Width, h = img.Height, n = w * h;
        float br = bg.Color[0], bgG = bg.Color[1], bb = bg.Color[2];
        float lo = bg.Tolerance[0], hi = bg.Tolerance[1];
        var d = new float[n]; var a0 = new float[n];
        for (int i = 0; i < n; i++)
        {
            float dr = img.Rgba[i * 4] - br, dg = img.Rgba[i * 4 + 1] - bgG, db = img.Rgba[i * 4 + 2] - bb;
            d[i] = MathF.Sqrt((2 * dr * dr + 4 * dg * dg + 3 * db * db) / 9f);
        }
        // backdrop = pixels close to the backdrop colour that are connected to the picture border (a similar colour inside the hair or skin is kept)
        // and flat: a backdrop has no texture, a light hair strand that happens to have the backdrop's colour does (3x3 range of the luminance)
        var flat = new bool[n];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float mn = 1e9f, mx = -1e9f;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        int j = Math.Clamp(y + dy, 0, h - 1) * w + Math.Clamp(x + dx, 0, w - 1);
                        float l = 0.3f * img.Rgba[j * 4] + 0.59f * img.Rgba[j * 4 + 1] + 0.11f * img.Rgba[j * 4 + 2];
                        mn = MathF.Min(mn, l); mx = MathF.Max(mx, l);
                    }
                flat[y * w + x] = mx - mn < 10f;
            }
        var reach = new bool[n]; var stack = new Stack<int>();
        void Seed(int x, int y) { int i = y * w + x; if (!reach[i] && flat[i] && d[i] < hi + 8) { reach[i] = true; stack.Push(i); } }
        for (int x = 0; x < w; x++) { Seed(x, 0); Seed(x, h - 1); }
        for (int y = 0; y < h; y++) { Seed(0, y); Seed(w - 1, y); }
        while (stack.Count > 0)
        {
            int i = stack.Pop(), x = i % w, y = i / w;
            if (x > 0) Seed(x - 1, y); if (x < w - 1) Seed(x + 1, y); if (y > 0) Seed(x, y - 1); if (y < h - 1) Seed(x, y + 1);
        }
        // the two-pixel ring around the flat backdrop is the anti-aliased edge: matted by colour as well
        var near = (bool[])reach.Clone();
        for (int pass = 0; pass < 2; pass++)
        {
            var nx = (bool[])near.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    if (near[y * w + x]) continue;
                    if ((x > 0 && near[y * w + x - 1]) || (x < w - 1 && near[y * w + x + 1]) || (y > 0 && near[(y - 1) * w + x]) || (y < h - 1 && near[(y + 1) * w + x])) nx[y * w + x] = true;
                }
            near = nx;
        }
        for (int i = 0; i < n; i++) a0[i] = near[i] ? Smooth(lo, hi, d[i]) : 1f;

        // colour bleed: halo pixels (mostly backdrop) take the colour of the solid pixels next to them
        var col = new float[n * 3];
        for (int i = 0; i < n; i++) { col[i * 3] = img.Rgba[i * 4]; col[i * 3 + 1] = img.Rgba[i * 4 + 1]; col[i * 3 + 2] = img.Rgba[i * 4 + 2]; }
        var solid = new bool[n]; for (int i = 0; i < n; i++) solid[i] = a0[i] >= 0.92f;
        for (int pass = 0; pass < 4; pass++)
        {
            var nc = (float[])col.Clone(); var ns = (bool[])solid.Clone();
            for (int y = 0; y < h; y++)
                for (int x = 0; x < w; x++)
                {
                    int i = y * w + x; if (solid[i]) continue;
                    float r = 0, g = 0, b = 0; int c = 0;
                    for (int dy = -1; dy <= 1; dy++)
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int xx = x + dx, yy = y + dy; if (xx < 0 || yy < 0 || xx >= w || yy >= h) continue;
                            int j = yy * w + xx; if (!solid[j]) continue;
                            r += col[j * 3]; g += col[j * 3 + 1]; b += col[j * 3 + 2]; c++;
                        }
                    if (c > 0) { nc[i * 3] = r / c; nc[i * 3 + 1] = g / c; nc[i * 3 + 2] = b / c; ns[i] = true; }
                }
            col = nc; solid = ns;
        }
        // softer edge: one pixel of erosion, then a 3x3 blur of the alpha
        var er = new float[n];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float m = a0[y * w + x];
                for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
                { int xx = Math.Clamp(x + dx, 0, w - 1), yy = Math.Clamp(y + dy, 0, h - 1); m = MathF.Min(m, a0[yy * w + xx]); }
                er[y * w + x] = m;
            }
        var alpha = Box(er, w, h, 1);
        // rim light from the silhouette (before the border fade, so the cut edges of the picture do not glow)
        var blurA = Box(Box(alpha, w, h, 4), w, h, 4);
        float rr = bg.Rim[0], rg = bg.Rim[1], rb = bg.Rim[2], rs = Math.Clamp(bg.RimStrength, 0f, 1f);
        for (int i = 0; i < n; i++)
        {
            float k = MathF.Min(1f, MathF.Max(0f, (1f - blurA[i]) * 1.6f)) * alpha[i] * rs;
            col[i * 3] = col[i * 3] * (1 - k) + rr * k; col[i * 3 + 1] = col[i * 3 + 1] * (1 - k) + rg * k; col[i * 3 + 2] = col[i * 3 + 2] * (1 - k) + rb * k;
        }
        // soft fade where the picture itself is cut off (left, top, right, bottom)
        float fl = bg.Fade.Length > 0 ? bg.Fade[0] : 0, ft = bg.Fade.Length > 1 ? bg.Fade[1] : 0, fr = bg.Fade.Length > 2 ? bg.Fade[2] : 0, fb = bg.Fade.Length > 3 ? bg.Fade[3] : 0;
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                float f = 1f;
                if (fl > 0) f *= Smooth(0, fl, x + 0.5f); if (fr > 0) f *= Smooth(0, fr, w - x - 0.5f);
                if (ft > 0) f *= Smooth(0, ft, y + 0.5f); if (fb > 0) f *= Smooth(0, fb, h - y - 0.5f);
                alpha[y * w + x] *= f;
            }

        // 2x bicubic (Catmull-Rom) on premultiplied channels
        int scale = w <= 640 ? 2 : 1; int W = w * scale, H = h * scale;
        var pm = new float[n * 4];
        for (int i = 0; i < n; i++) { float a = alpha[i]; pm[i * 4] = col[i * 3] * a; pm[i * 4 + 1] = col[i * 3 + 1] * a; pm[i * 4 + 2] = col[i * 3 + 2] * a; pm[i * 4 + 3] = a * 255f; }
        var up = scale == 1 ? pm : Resample(pm, w, h, W, H);
        var outb = new byte[W * H * 4];
        for (int i = 0; i < W * H; i++)
        {
            float a = Math.Clamp(up[i * 4 + 3], 0f, 255f);
            outb[i * 4 + 3] = (byte)(a + 0.5f);
            for (int c = 0; c < 3; c++) outb[i * 4 + c] = (byte)Math.Clamp(MathF.Min(up[i * 4 + c], a) + 0.5f, 0f, 255f);
        }
        return new PhotoPortraitPack.MatteImage(W, H, scale, outb);
    }

    private static float Smooth(float e0, float e1, float x) { float t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f); return t * t * (3 - 2 * t); }

    private static float[] Box(float[] src, int w, int h, int r)
    {
        var tmp = new float[src.Length]; var dst = new float[src.Length]; float inv = 1f / (2 * r + 1);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { float s = 0; for (int k = -r; k <= r; k++) s += src[y * w + Math.Clamp(x + k, 0, w - 1)]; tmp[y * w + x] = s * inv; }
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) { float s = 0; for (int k = -r; k <= r; k++) s += tmp[Math.Clamp(y + k, 0, h - 1) * w + x]; dst[y * w + x] = s * inv; }
        return dst;
    }

    private static float Cr(float t, float p0, float p1, float p2, float p3) =>
        0.5f * ((2 * p1) + (-p0 + p2) * t + (2 * p0 - 5 * p1 + 4 * p2 - p3) * t * t + (-p0 + 3 * p1 - 3 * p2 + p3) * t * t * t);

    private static float[] Resample(float[] src, int sw, int sh, int dw, int dh)
    {
        var tmp = new float[dw * sh * 4]; var dst = new float[dw * dh * 4];
        for (int y = 0; y < sh; y++)
            for (int x = 0; x < dw; x++)
            {
                float fx = (x + 0.5f) * sw / dw - 0.5f; int ix = (int)MathF.Floor(fx); float t = fx - ix;
                for (int c = 0; c < 4; c++)
                {
                    float P(int k) => src[(y * sw + Math.Clamp(ix + k, 0, sw - 1)) * 4 + c];
                    tmp[(y * dw + x) * 4 + c] = Cr(t, P(-1), P(0), P(1), P(2));
                }
            }
        for (int y = 0; y < dh; y++)
        {
            float fy = (y + 0.5f) * sh / dh - 0.5f; int iy = (int)MathF.Floor(fy); float t = fy - iy;
            for (int x = 0; x < dw; x++)
                for (int c = 0; c < 4; c++)
                {
                    float P(int k) => tmp[(Math.Clamp(iy + k, 0, sh - 1) * dw + x) * 4 + c];
                    dst[(y * dw + x) * 4 + c] = Cr(t, P(-1), P(0), P(1), P(2));
                }
        }
        return dst;
    }
}
