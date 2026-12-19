// PhotoPortraitProfile: the landmarks of ONE photo, in pixels of that photo (x right, y down), as a small JSON file next to the picture.
// The person supplies the photo and this profile (docs/AVATAR.md has the format). Nothing about a particular person ships with Vaani.
using System.Text.Json;
using System.Text.Json.Serialization;

namespace VAANI.Render.Portrait;

/// <summary>One eye: where the eyeball is and how far the lid travels. All values are photo pixels.</summary>
public sealed class PhotoEye
{
    [JsonPropertyName("iris")] public float[] Iris { get; set; } = new float[2];          // iris centre
    [JsonPropertyName("irisRadius")] public float IrisRadius { get; set; } = 9;
    [JsonPropertyName("outer")] public float[] Outer { get; set; } = new float[2];        // outer corner
    [JsonPropertyName("inner")] public float[] Inner { get; set; } = new float[2];        // inner corner
    [JsonPropertyName("upperLidY")] public float UpperLidY { get; set; }                  // lash line above the iris (open eye)
    [JsonPropertyName("lowerLidY")] public float LowerLidY { get; set; }                  // lower lid line under the iris
    [JsonPropertyName("creaseY")] public float CreaseY { get; set; }                      // the lid fold above the lash line (0 = upperLidY - 9)
}

public sealed class PhotoMouth
{
    [JsonPropertyName("left")] public float[] Left { get; set; } = new float[2];          // left corner (viewer's left)
    [JsonPropertyName("right")] public float[] Right { get; set; } = new float[2];
    [JsonPropertyName("seamY")] public float SeamY { get; set; }                          // y of the line where the lips meet (closed mouth)
    [JsonPropertyName("upperLipTop")] public float[] UpperLipTop { get; set; } = new float[2];   // centre of the upper lip's top edge
    [JsonPropertyName("lowerLipBottom")] public float[] LowerLipBottom { get; set; } = new float[2];
    [JsonPropertyName("maxOpenPx")] public float MaxOpenPx { get; set; } = 20;            // jaw travel at Open = 1 (photo pixels)
}

public sealed class PhotoEarring
{
    [JsonPropertyName("top")] public float[] Top { get; set; } = new float[2];            // where it hangs from (stays put)
    [JsonPropertyName("bottom")] public float[] Bottom { get; set; } = new float[2];      // the free end (swings)
    [JsonPropertyName("radius")] public float Radius { get; set; } = 18;
}

public sealed class PhotoBackground
{
    /// <summary>The flat backdrop colour of the photo (RGB). Pixels connected to the border that are close to it become transparent.</summary>
    [JsonPropertyName("color")] public int[] Color { get; set; } = { 128, 128, 128 };
    /// <summary>Colour distance where the matte starts (fully transparent below) and ends (fully opaque above).</summary>
    [JsonPropertyName("tolerance")] public float[] Tolerance { get; set; } = { 14, 34 };
    /// <summary>Soft fade in photo pixels at each border where the picture is cut off (left, top, right, bottom).</summary>
    [JsonPropertyName("fade")] public float[] Fade { get; set; } = { 16, 10, 0, 70 };
    /// <summary>Colour of the soft rim light along the silhouette (RGB, 0..255) and its strength 0..1.</summary>
    [JsonPropertyName("rim")] public int[] Rim { get; set; } = { 120, 150, 255 };
    [JsonPropertyName("rimStrength")] public float RimStrength { get; set; } = 0.35f;
}

public sealed class PhotoPortraitProfile
{
    public const string FileName = "photo-portrait.json";
    public const string Format = "vaani-photo-portrait/1";

    [JsonPropertyName("format")] public string FormatId { get; set; } = Format;
    /// <summary>The picture file name inside the same folder.</summary>
    [JsonPropertyName("image")] public string Image { get; set; } = "portrait.png";
    [JsonPropertyName("size")] public int[] Size { get; set; } = { 0, 0 };
    [JsonPropertyName("background")] public PhotoBackground Background { get; set; } = new();
    [JsonPropertyName("eyeL")] public PhotoEye EyeL { get; set; } = new();
    [JsonPropertyName("eyeR")] public PhotoEye EyeR { get; set; } = new();
    [JsonPropertyName("browL")] public float[] BrowL { get; set; } = new float[2];       // brow centre
    [JsonPropertyName("browR")] public float[] BrowR { get; set; } = new float[2];
    [JsonPropertyName("noseTip")] public float[] NoseTip { get; set; } = new float[2];
    [JsonPropertyName("mouth")] public PhotoMouth Mouth { get; set; } = new();
    [JsonPropertyName("chin")] public float[] Chin { get; set; } = new float[2];
    [JsonPropertyName("jawL")] public float[] JawL { get; set; } = new float[2];
    [JsonPropertyName("jawR")] public float[] JawR { get; set; } = new float[2];
    /// <summary>The face as an ellipse (centre x, centre y, radius x, radius y); everything outside it is treated as hair and sways a little.</summary>
    [JsonPropertyName("faceEllipse")] public float[] FaceEllipse { get; set; } = new float[4];
    [JsonPropertyName("earrings")] public List<PhotoEarring> Earrings { get; set; } = new();

    public static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true, WriteIndented = true, ReadCommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true };

    /// <summary>Throws <see cref="PortraitPackException"/> with a plain reason when a value is missing or impossible.</summary>
    public void Validate(int imageWidth, int imageHeight)
    {
        if (!string.Equals(FormatId, Format, StringComparison.Ordinal)) throw new PortraitPackException($"profile format must be \"{Format}\" (found \"{FormatId}\")");
        void Pt(string name, float[]? p)
        {
            if (p is null || p.Length != 2 || !float.IsFinite(p[0]) || !float.IsFinite(p[1])) throw new PortraitPackException($"profile point \"{name}\" must be [x, y]");
            if (p[0] < 0 || p[1] < 0 || p[0] > imageWidth || p[1] > imageHeight) throw new PortraitPackException($"profile point \"{name}\" ({p[0]}, {p[1]}) is outside the {imageWidth}x{imageHeight} picture");
        }
        foreach (var (n, e) in new[] { ("eyeL", EyeL), ("eyeR", EyeR) })
        {
            Pt(n + ".iris", e.Iris); Pt(n + ".outer", e.Outer); Pt(n + ".inner", e.Inner);
            if (!(e.UpperLidY > 0 && e.LowerLidY > e.UpperLidY + 3)) throw new PortraitPackException($"{n}: lowerLidY must be below upperLidY");
        }
        Pt("browL", BrowL); Pt("browR", BrowR); Pt("noseTip", NoseTip); Pt("chin", Chin); Pt("jawL", JawL); Pt("jawR", JawR);
        Pt("mouth.left", Mouth.Left); Pt("mouth.right", Mouth.Right); Pt("mouth.upperLipTop", Mouth.UpperLipTop); Pt("mouth.lowerLipBottom", Mouth.LowerLipBottom);
        if (!(Mouth.Right[0] - Mouth.Left[0] > 10)) throw new PortraitPackException("mouth.right must be to the right of mouth.left");
        if (!(Mouth.SeamY > Mouth.UpperLipTop[1] && Mouth.SeamY < Mouth.LowerLipBottom[1])) throw new PortraitPackException("mouth.seamY must lie between the upper lip top and the lower lip bottom");
        if (!(Mouth.MaxOpenPx >= 2 && Mouth.MaxOpenPx <= 60)) throw new PortraitPackException("mouth.maxOpenPx must be 2..60");
        if (FaceEllipse is null || FaceEllipse.Length != 4 || FaceEllipse[2] <= 10 || FaceEllipse[3] <= 10) throw new PortraitPackException("faceEllipse must be [cx, cy, rx, ry]");
        if (Background.Color is null || Background.Color.Length != 3) throw new PortraitPackException("background.color must be [r, g, b]");
        if (Background.Tolerance is null || Background.Tolerance.Length != 2 || Background.Tolerance[1] <= Background.Tolerance[0]) throw new PortraitPackException("background.tolerance must be [low, high] with high > low");
    }

    public static PhotoPortraitProfile Parse(string json)
    {
        try { return JsonSerializer.Deserialize<PhotoPortraitProfile>(json, Json) ?? throw new PortraitPackException("the profile is empty"); }
        catch (JsonException ex) { throw new PortraitPackException("the profile is not valid JSON: " + ex.Message); }
    }
}
