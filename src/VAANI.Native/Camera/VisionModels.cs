// Owner 2026-12-15 (CCTV, "use a light model allowed for commercial use, and identify people"): three small ONNX models run on the CPU with
// ONNX Runtime, offline. Licenses and hashes are recorded in docs\MODELS.md; each file is checked against its pinned SHA-256 before it is loaded.
//   - YOLOX-Nano (Megvii, Apache-2.0, 0.91 M parameters, COCO): PERSONS in a picture. Input 416 x 416 BGR 0..255 (letterbox at the top-left, pad 114),
//     output 3549 x 85 = [dx, dy, log w, log h, objectness, 80 class scores] on the 8 / 16 / 32 grids (decoded here, class 0 = person).
//   - YuNet 2023mar (OpenCV Zoo, MIT): FACES + 5 landmarks. Input 640 x 640 BGR 0..255; per stride cls / obj / bbox / kps (decoded here like OpenCV's
//     FaceDetectorYN: score = sqrt(cls * obj), centre = (cell + d) * stride, size = exp(d) * stride).
//   - SFace 2021dec (OpenCV Zoo, Apache-2.0): a 128-number face FEATURE of a face aligned to 112 x 112 by its 5 landmarks (similarity transform to the
//     ArcFace template, like OpenCV's FaceRecognizerSF.alignCrop), RGB 0..255. Two faces are the same person when their cosine similarity >= 0.363
//     (OpenCV's documented threshold for this model).
using System.IO;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace VAANI.Native.Camera;

public sealed record DetectedBox(float X, float Y, float W, float H, float Score)
{
    public float Area => W * H;
}

public sealed record DetectedFace(DetectedBox Box, (float X, float Y)[] Landmarks);

public sealed class VisionModels : IDisposable
{
    public const string PersonFile = "yolox_nano.onnx";
    public const string FaceFile = "face_detection_yunet_2023mar.onnx";
    public const string FeatureFile = "face_recognition_sface_2021dec.onnx";

    /// <summary>The pinned SHA-256 of each model (docs\MODELS.md): a different file is never loaded.</summary>
    public static readonly IReadOnlyDictionary<string, string> Pinned = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
    {
        [PersonFile] = "c789161ed43c8269fcd4e67c67eeeb4e80c622da2eb296a20bc6007bd18a0b7d",
        [FaceFile] = "8f2383e4dd3cfbb4553ea8718107fc0423210dc964f9f4280604804ed2552fa4",
        [FeatureFile] = "0ba9fbfa01b5270c96627c4ef784da859931e02f04419c829e83484087c34e79",
    };

    /// <summary>OpenCV's threshold for SFace (cosine).</summary>
    public const float SameFaceCosine = 0.363f;

    public float PersonThreshold { get; init; } = 0.40f;
    public float FaceThreshold { get; init; } = 0.80f;

    private readonly InferenceSession _person;
    private readonly InferenceSession _face;
    private readonly InferenceSession _feature;
    private readonly object _personLock = new(), _faceLock = new(), _featureLock = new();

    public string Folder { get; }

    private VisionModels(string folder, InferenceSession person, InferenceSession face, InferenceSession feature)
    {
        Folder = folder;
        _person = person;
        _face = face;
        _feature = feature;
    }

    public void Dispose()
    {
        _person.Dispose();
        _face.Dispose();
        _feature.Dispose();
    }

    /// <summary>The first folder that holds all three models (null = none).</summary>
    public static string? FindFolder(IEnumerable<string?> candidates) =>
        candidates.Where(c => !string.IsNullOrWhiteSpace(c)).Select(c => c!).FirstOrDefault(c => Pinned.Keys.All(f => File.Exists(Path.Combine(c, f))));

    /// <summary>Loads the three models from <paramref name="folder"/> after checking each SHA-256; null + the reason when that is not possible.</summary>
    public static VisionModels? TryLoad(string? folder, out string? problem)
    {
        problem = null;
        if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) { problem = "the vision model folder does not exist"; return null; }
        foreach (var (file, sha) in Pinned)
        {
            var p = Path.Combine(folder, file);
            if (!File.Exists(p)) { problem = $"the model {file} is missing in {folder}"; return null; }
            string actual;
            using (var s = File.OpenRead(p)) actual = Convert.ToHexString(SHA256.HashData(s)).ToLowerInvariant();
            if (actual != sha) { problem = $"the model {file} is not the recorded file (SHA-256 {actual[..12]}..., expected {sha[..12]}...)"; return null; }
        }
        SessionOptions Opt()
        {
            var o = new SessionOptions { GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL, LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR };
            o.IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 4);   // CPU only; leaves the rest of the machine to the person
            return o;
        }
        try
        {
            return new VisionModels(folder, new InferenceSession(Path.Combine(folder, PersonFile), Opt()), new InferenceSession(Path.Combine(folder, FaceFile), Opt()),
                new InferenceSession(Path.Combine(folder, FeatureFile), Opt()));
        }
        catch (OnnxRuntimeException ex) { problem = "ONNX Runtime could not load the models (" + ex.Message + ")"; return null; }
    }

    // ------------------------------------------------------------ pixels

    /// <summary>Letterbox at the top-left into size x size (scale = min(size / w, size / h)), bilinear, BGR planes (CHW) as floats 0..255.</summary>
    internal static (DenseTensor<float> Tensor, float Scale) Letterbox(BgraPicture img, int size, float pad)
    {
        var t = new DenseTensor<float>(new[] { 1, 3, size, size });
        var buf = t.Buffer.Span;
        buf.Fill(pad);
        float scale = Math.Min((float)size / img.Width, (float)size / img.Height);
        int nw = Math.Max(1, (int)(img.Width * scale)), nh = Math.Max(1, (int)(img.Height * scale));
        int plane = size * size;
        for (int y = 0; y < nh; y++)
        {
            float sy = (y + 0.5f) / scale - 0.5f;
            for (int x = 0; x < nw; x++)
            {
                float sx = (x + 0.5f) / scale - 0.5f;
                Sample(img, sx, sy, out var b, out var g, out var r);
                int k = y * size + x;
                buf[k] = b; buf[plane + k] = g; buf[2 * plane + k] = r;
            }
        }
        return (t, scale);
    }

    private static void Sample(BgraPicture img, float sx, float sy, out float b, out float g, out float r)
    {
        sx = Math.Clamp(sx, 0, img.Width - 1);
        sy = Math.Clamp(sy, 0, img.Height - 1);
        int x0 = (int)sx, y0 = (int)sy, x1 = Math.Min(x0 + 1, img.Width - 1), y1 = Math.Min(y0 + 1, img.Height - 1);
        float fx = sx - x0, fy = sy - y0;
        var p = img.Pixels;
        int w = img.Width;
        float L(int x, int y, int c) => p[(y * w + x) * 4 + c];
        float Mix(int c) => (L(x0, y0, c) * (1 - fx) + L(x1, y0, c) * fx) * (1 - fy) + (L(x0, y1, c) * (1 - fx) + L(x1, y1, c) * fx) * fy;
        b = Mix(0); g = Mix(1); r = Mix(2);
    }

    // ------------------------------------------------------------ persons (YOLOX-Nano)

    public IReadOnlyList<DetectedBox> Persons(BgraPicture img)
    {
        const int size = 416;
        var (input, scale) = Letterbox(img, size, 114f);
        float[] o;
        lock (_personLock)
        {
            using var res = _person.Run(new[] { NamedOnnxValue.CreateFromTensor(_person.InputMetadata.Keys.First(), input) });
            o = res.First().AsEnumerable<float>().ToArray();
        }
        var boxes = new List<DetectedBox>();
        int row = 0;
        foreach (var stride in new[] { 8, 16, 32 })
        {
            int g = size / stride;
            for (int gy = 0; gy < g; gy++)
                for (int gx = 0; gx < g; gx++, row++)
                {
                    int k = row * 85;
                    float score = o[k + 4] * o[k + 5];
                    if (score < PersonThreshold) continue;
                    float cx = (o[k] + gx) * stride, cy = (o[k + 1] + gy) * stride, w = MathF.Exp(o[k + 2]) * stride, h = MathF.Exp(o[k + 3]) * stride;
                    boxes.Add(new DetectedBox((cx - w / 2) / scale, (cy - h / 2) / scale, w / scale, h / scale, score));
                }
        }
        return Nms(boxes, 0.45f);
    }

    // ------------------------------------------------------------ faces (YuNet)

    public IReadOnlyList<DetectedFace> Faces(BgraPicture img)
    {
        const int size = 640;
        var (input, scale) = Letterbox(img, size, 0f);
        Dictionary<string, float[]> outs;
        lock (_faceLock)
        {
            using var res = _face.Run(new[] { NamedOnnxValue.CreateFromTensor(_face.InputMetadata.Keys.First(), input) });
            outs = res.ToDictionary(r => r.Name, r => r.AsEnumerable<float>().ToArray());
        }
        var faces = new List<(DetectedBox Box, (float, float)[] Kps)>();
        foreach (var s in new[] { 8, 16, 32 })
        {
            float[] cls = outs[$"cls_{s}"], obj = outs[$"obj_{s}"], bb = outs[$"bbox_{s}"], kp = outs[$"kps_{s}"];
            int cols = size / s;
            for (int i = 0; i < cls.Length; i++)
            {
                float score = MathF.Sqrt(Math.Clamp(cls[i], 0, 1) * Math.Clamp(obj[i], 0, 1));
                if (score < FaceThreshold) continue;
                int r = i / cols, c = i % cols;
                float cx = (c + bb[i * 4]) * s, cy = (r + bb[i * 4 + 1]) * s, w = MathF.Exp(bb[i * 4 + 2]) * s, h = MathF.Exp(bb[i * 4 + 3]) * s;
                var pts = new (float, float)[5];
                for (int n = 0; n < 5; n++) pts[n] = ((kp[i * 10 + 2 * n] + c) * s / scale, (kp[i * 10 + 2 * n + 1] + r) * s / scale);
                faces.Add((new DetectedBox((cx - w / 2) / scale, (cy - h / 2) / scale, w / scale, h / scale, score), pts));
            }
        }
        var kept = Nms(faces.Select(f => f.Box).ToList(), 0.3f);
        return kept.Select(k => new DetectedFace(k, faces.First(f => ReferenceEquals(f.Box, k)).Kps)).ToList();
    }

    // ------------------------------------------------------------ face feature (SFace)

    private static readonly (float X, float Y)[] Template =
    {
        (38.2946f, 51.6963f), (73.5318f, 51.5014f), (56.0252f, 71.7366f), (41.5493f, 92.3655f), (70.7299f, 92.2041f),
    };

    /// <summary>The 128-number feature of one face (unit length).</summary>
    public float[] Feature(BgraPicture img, DetectedFace face)
    {
        // least-squares similarity transform landmarks -> template: x' = a x - b y + tx, y' = b x + a y + ty
        var src = face.Landmarks;
        float msx = src.Average(p => p.X), msy = src.Average(p => p.Y), mdx = Template.Average(p => p.X), mdy = Template.Average(p => p.Y);
        double num1 = 0, num2 = 0, den = 0;
        for (int i = 0; i < 5; i++)
        {
            double xs = src[i].X - msx, ys = src[i].Y - msy, xd = Template[i].X - mdx, yd = Template[i].Y - mdy;
            num1 += xs * xd + ys * yd;
            num2 += xs * yd - ys * xd;
            den += xs * xs + ys * ys;
        }
        if (den <= 1e-6) throw new InvalidDataException("the face landmarks are degenerate");
        double a = num1 / den, b = num2 / den;
        double tx = mdx - (a * msx - b * msy), ty = mdy - (b * msx + a * msy);
        double inv = 1.0 / (a * a + b * b);
        var t = new DenseTensor<float>(new[] { 1, 3, 112, 112 });
        var buf = t.Buffer.Span;
        const int plane = 112 * 112;
        for (int v = 0; v < 112; v++)
            for (int u = 0; u < 112; u++)
            {
                double du = u - tx, dv = v - ty;
                float sx = (float)((a * du + b * dv) * inv), sy = (float)((-b * du + a * dv) * inv);
                float bl = 0, gr = 0, rd = 0;
                if (sx >= 0 && sy >= 0 && sx <= img.Width - 1 && sy <= img.Height - 1) Sample(img, sx, sy, out bl, out gr, out rd);
                int k = v * 112 + u;
                buf[k] = rd; buf[plane + k] = gr; buf[2 * plane + k] = bl;   // RGB (swapRB like OpenCV's blobFromImage(..., true))
            }
        float[] f;
        lock (_featureLock)
        {
            using var res = _feature.Run(new[] { NamedOnnxValue.CreateFromTensor(_feature.InputMetadata.Keys.First(), t) });
            f = res.First().AsEnumerable<float>().ToArray();
        }
        var norm = MathF.Sqrt(f.Sum(x => x * x));
        if (norm > 0) for (int i = 0; i < f.Length; i++) f[i] /= norm;
        return f;
    }

    public static float Cosine(float[] a, float[] b)
    {
        if (a.Length != b.Length) return 0;
        double d = 0, na = 0, nb = 0;
        for (int i = 0; i < a.Length; i++) { d += a[i] * b[i]; na += a[i] * a[i]; nb += b[i] * b[i]; }
        return na <= 0 || nb <= 0 ? 0 : (float)(d / Math.Sqrt(na * nb));
    }

    private static List<DetectedBox> Nms(List<DetectedBox> boxes, float iouMax)
    {
        var keep = new List<DetectedBox>();
        foreach (var b in boxes.OrderByDescending(b => b.Score))
            if (keep.All(k => Iou(k, b) <= iouMax)) keep.Add(b);
        return keep;
    }

    private static float Iou(DetectedBox a, DetectedBox b)
    {
        float x0 = Math.Max(a.X, b.X), y0 = Math.Max(a.Y, b.Y), x1 = Math.Min(a.X + a.W, b.X + b.W), y1 = Math.Min(a.Y + a.H, b.Y + b.H);
        float inter = Math.Max(0, x1 - x0) * Math.Max(0, y1 - y0);
        return inter <= 0 ? 0 : inter / (a.Area + b.Area - inter);
    }
}
