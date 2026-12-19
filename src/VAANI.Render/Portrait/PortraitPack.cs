// PORTRAIT: a textured head+bust scan (Wavefront OBJ + diffuse / normal / specular maps) that the person drops into %LOCALAPPDATA%\Vaani\models\avatar\.
// Vaani ships NO such pack (the licence of a scanned or generated head is the owner's business, see docs/AVATAR.md). This file only reads one.
using System.Globalization;
using System.Numerics;
using System.Runtime.InteropServices;

namespace VAANI.Render.Portrait;

/// <summary>One vertex of the portrait pass (60 bytes). <see cref="A3"/>: expression-morph delta on the head, tangent on hair / gems. <see cref="A4"/>: x jaw weight, y mouth weight, z scalp-hair weight, w random id.</summary>
[StructLayout(LayoutKind.Sequential, Pack = 4)]
public struct PortraitVertex
{
    public Vector3 Pos; public Vector3 Nrm; public Vector2 UV; public Vector3 A3; public Vector4 A4;
    public const int SizeInBytes = 60;
}

/// <summary>Decoded RGBA8 image, rows top to bottom.</summary>
public sealed record PortraitImage(int Width, int Height, byte[] Rgba);

/// <summary>Facial landmarks derived from the mesh itself (proportions of a human head, so another pack with the same layout works).</summary>
public sealed record PortraitLandmarks(float HeadTop, float NoseY, float NoseZ, float MouthY, float ChinY, float EyeY, float EyeX, float EyeZ, float MouthHalfWidth,
    Vector3 JawHinge, Vector3 EarLobeL, Vector3 EarLobeR, float AxisZ);

public sealed class PortraitPackException : Exception
{
    public PortraitPackException(string message) : base(message) { }
}

/// <summary>A loaded pack: head mesh (split by UV seam), optional expression morph, the three maps and landmarks.</summary>
public sealed class PortraitPack
{
    public const string ObjName = "model.obj", ExpressionName = "model_expression.obj", DiffuseName = "texture_diffuse.png", NormalName = "texture_normal.png", SpecularName = "texture_specular.png";

    public required string Folder { get; init; }
    public required PortraitVertex[] Vertices { get; init; }
    public required uint[] Indices { get; init; }
    public required PortraitImage Diffuse { get; init; }
    public PortraitImage? Normal { get; init; }
    public PortraitImage? Specular { get; init; }
    public required PortraitLandmarks Landmarks { get; init; }
    /// <summary>True when model_expression.obj has the same topology and was applied as a morph target.</summary>
    public bool HasExpression { get; init; }
    public float ExpressionMaxDelta { get; init; }
    public string? Note { get; init; }
    /// <summary>The scalp / ear / hair-flow data the hair builder needs.</summary>
    public required Vector3[] HeadPositions { get; init; }

    /// <summary>The folder Vaani looks in: VAANI_MODELS_DIR\avatar when set, else %LOCALAPPDATA%\Vaani\models\avatar. A "MHHighPack" sub folder is accepted as well.</summary>
    public static string DefaultFolder()
    {
        var env = Environment.GetEnvironmentVariable("VAANI_MODELS_DIR");
        var root = !string.IsNullOrWhiteSpace(env) ? env! : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "models");
        return Path.Combine(root, "avatar");
    }

    /// <summary>The folder that holds model.obj, or null when no pack is installed.</summary>
    public static string? Locate(string? folder = null)
    {
        var f = folder ?? DefaultFolder();
        if (!Directory.Exists(f)) return null;
        if (File.Exists(Path.Combine(f, ObjName))) return f;
        foreach (var sub in Directory.EnumerateDirectories(f))
            if (File.Exists(Path.Combine(sub, ObjName))) return sub;
        return null;
    }

    /// <summary>Reads the pack. <paramref name="decode"/> turns a PNG file into RGBA8 no larger than the given width (the shell supplies a WPF decoder). Throws <see cref="PortraitPackException"/> with a plain reason.</summary>
    public static PortraitPack Load(string folder, Func<string, int, PortraitImage> decode, int maxTexture = 2048)
    {
        var objPath = Path.Combine(folder, ObjName);
        if (!File.Exists(objPath)) throw new PortraitPackException($"{ObjName} not found in {folder}");
        var diffusePath = Path.Combine(folder, DiffuseName);
        if (!File.Exists(diffusePath)) throw new PortraitPackException($"{DiffuseName} not found in {folder}");

        // the three maps decode in parallel (4096 px PNGs)
        var tDiffuse = Task.Run(() => decode(diffusePath, maxTexture));
        Task<PortraitImage?> tNormal = Task.Run<PortraitImage?>(() => File.Exists(Path.Combine(folder, NormalName)) ? decode(Path.Combine(folder, NormalName), maxTexture) : null);
        Task<PortraitImage?> tSpec = Task.Run<PortraitImage?>(() => File.Exists(Path.Combine(folder, SpecularName)) ? decode(Path.Combine(folder, SpecularName), maxTexture / 2) : null);

        var obj = ObjData.Parse(objPath);
        string? note = null; var exprMax = 0f; Vector3[]? exprDelta = null;
        var exprPath = Path.Combine(folder, ExpressionName);
        if (File.Exists(exprPath))
        {
            var e = ObjData.ParsePositionsOnly(exprPath);
            if (e.Length == obj.Positions.Length)
            {
                exprDelta = new Vector3[e.Length];
                for (int i = 0; i < e.Length; i++) { exprDelta[i] = e[i] - obj.Positions[i]; exprMax = Math.Max(exprMax, exprDelta[i].Length()); }
            }
            else note = $"{ExpressionName} has {e.Length} vertices but {ObjName} has {obj.Positions.Length}: the expression morph is not used";
        }

        var lm = ComputeLandmarks(obj.Positions);
        var front = FrontDepth.Build(obj.Positions, lm);
        var verts = new PortraitVertex[obj.SplitPos.Length];
        for (int i = 0; i < verts.Length; i++)
        {
            int o = obj.SplitOrig[i];
            var p = obj.SplitPos[i];
            var v = new PortraitVertex { Pos = p, Nrm = obj.Normals[o], UV = obj.SplitUv[i], A3 = exprDelta is null ? Vector3.Zero : exprDelta[o] };
            var mw = MouthWeight(p, lm);
            v.A4 = new Vector4(JawWeight(p, lm), mw, ScalpWeight(p, lm), SeamFlag(p, lm, mw, front));
            verts[i] = v;
        }
        var diffuse = tDiffuse.GetAwaiter().GetResult();
        return new PortraitPack
        {
            Folder = folder, Vertices = verts, Indices = obj.Indices, Diffuse = diffuse, Normal = tNormal.GetAwaiter().GetResult(), Specular = tSpec.GetAwaiter().GetResult(),
            Landmarks = lm, HasExpression = exprDelta is not null, ExpressionMaxDelta = exprMax, Note = note, HeadPositions = obj.Positions,
        };
    }

    // ---------------------------------------------------------------- landmarks and weights (proportions of a human head, y up, +z front, ~cm)

    private static PortraitLandmarks ComputeLandmarks(Vector3[] P)
    {
        float top = float.MinValue, noseZ = float.MinValue, noseY = 0;
        foreach (var p in P) if (p.Y > top) top = p.Y;
        foreach (var p in P) if (MathF.Abs(p.X) < 0.6f && p.Y < top - 8f && p.Y > top - 22f && p.Z > noseZ) { noseZ = p.Z; noseY = p.Y; }
        float H = top - noseY;
        float mouthY = noseY - 0.235f * H, chinY = noseY - 0.60f * H, eyeY = noseY + 0.28f * H, eyeX = 0.24f * H;
        // the eye socket recess: its back wall, searched near the expected centre
        float eyeZ = noseZ - 3.0f;
        var near = P.Where(p => MathF.Abs(p.X - eyeX) < 1.2f && MathF.Abs(p.Y - eyeY) < 0.8f && p.Z > noseZ - 6f).Select(p => p.Z).ToList();
        if (near.Count > 4) eyeZ = near.Min() + 0.2f;
        var earR = P.Where(p => p.X > 0.52f * H && p.Z < noseZ - 8f && p.Z > noseZ - 15f && p.Y > noseY - 7f && p.Y < noseY + 3f).ToList();
        var lobeR = earR.Count > 0 ? earR.OrderBy(p => p.Y).First() : new Vector3(0.55f * H, noseY - 2f, noseZ - 11f);
        var lobeL = new Vector3(-lobeR.X, lobeR.Y, lobeR.Z);
        float axisZ = noseZ - 11.5f;
        return new PortraitLandmarks(top, noseY, noseZ, mouthY, chinY, eyeY, eyeX, eyeZ, 0.2f * H, new Vector3(0, noseY - 0.1f * H, axisZ - 1f), lobeL, lobeR, axisZ);
    }

    private static float Smooth(float a, float b, float x) { var t = Math.Clamp((x - a) / (b - a), 0f, 1f); return t * t * (3 - 2 * t); }

    /// <summary>1 below the lip line on the lower face (the part the jaw carries), 0 on the upper face, ears, neck and back of the head.</summary>
    private static float JawWeight(Vector3 p, PortraitLandmarks lm)
    {
        float H = lm.HeadTop - lm.NoseY;
        float c = lm.MouthY - 0.006f * H;   // the lip contact line; a narrow step so the upper lip stays and the lower lip goes with the jaw
        float w = Smooth(c + 0.008f * H, c - 0.008f * H, p.Y);
        w *= 1f - Smooth(lm.ChinY - 0.03f * H, lm.ChinY - 0.28f * H, p.Y);          // fades into the neck under the chin
        w *= Smooth(lm.NoseZ - 11.5f, lm.NoseZ - 7.5f, p.Z);                         // the back half of the head stays
        w *= 1f - Smooth(0.38f * H, 0.60f * H, MathF.Abs(p.X));                      // towards the ears the hinge is near: little motion
        return w;
    }

    /// <summary>1 on the strip of skin between the lips (the quads that would stretch when the jaw drops); the shader cuts them out so the mouth really opens.</summary>
    private static float SeamFlag(Vector3 p, PortraitLandmarks lm, float mouthW, FrontDepth front)
    {
        float H = lm.HeadTop - lm.NoseY;
        float c = lm.MouthY - 0.006f * H;
        float ramp = Smooth(c + 0.008f * H, c - 0.008f * H, p.Y);
        if (ramp > 0.003f && ramp < 0.997f && mouthW > 0.2f && p.Z > lm.NoseZ - 2.1f) return 1f;                 // the strip of skin between the lips: cut out when the mouth opens
        if (mouthW > 0.15f && p.Z < front.MaxZ(p.X, p.Y) - 0.62f && MathF.Abs(p.X) < 0.22f * H && MathF.Abs(p.Y - lm.MouthY) < 0.1f * H && p.Z > lm.NoseZ - 7f) return 0.5f;   // behind the frontmost skin at the mouth: the pocket behind the lips, dark when seen
        return 0f;
    }

    /// <summary>Frontmost z per (x, y) cell around the mouth: anything clearly behind it is inside the head.</summary>
    private sealed class FrontDepth
    {
        private const float Cell = 0.2f; private const float X0 = -7f, Y0 = -10f; private const int NX = 70, NY = 60;
        private readonly float[] _z = new float[NX * NY];
        public static FrontDepth Build(Vector3[] P, PortraitLandmarks lm)
        {
            var f = new FrontDepth(); Array.Fill(f._z, float.MinValue);
            foreach (var p in P)
            {
                int ix = (int)((p.X - X0) / Cell), iy = (int)((p.Y - Y0) / Cell);
                if (ix < 0 || ix >= NX || iy < 0 || iy >= NY || p.Z < lm.NoseZ - 7f) continue;
                if (p.Z > f._z[iy * NX + ix]) f._z[iy * NX + ix] = p.Z;
            }
            return f;
        }
        public float MaxZ(float x, float y)
        {
            int ix = (int)((x - X0) / Cell), iy = (int)((y - Y0) / Cell); float m = float.MinValue;
            for (int dy = -1; dy <= 1; dy++) for (int dx = -1; dx <= 1; dx++)
            { int a = ix + dx, b = iy + dy; if (a >= 0 && a < NX && b >= 0 && b < NY) m = MathF.Max(m, _z[b * NX + a]); }
            return m;
        }
    }

    /// <summary>Soft mask of the lips and their surroundings (width, pucker, lip colour).</summary>
    private static float MouthWeight(Vector3 p, PortraitLandmarks lm)
    {
        float H = lm.HeadTop - lm.NoseY;
        float dx = MathF.Abs(p.X) / (lm.MouthHalfWidth * 1.2f), dy = MathF.Abs(p.Y - (lm.MouthY - 0.015f * H)) / (0.115f * H);
        float r = MathF.Sqrt(dx * dx + dy * dy);
        return (1f - Smooth(0.75f, 1.15f, r)) * Smooth(lm.NoseZ - 5f, lm.NoseZ - 3.5f, p.Z);
    }

    /// <summary>1 on the scalp (where painted hair covers the bald scan), 0 on the face, ears and neck.</summary>
    private static float ScalpWeight(Vector3 p, PortraitLandmarks lm)
    {
        float H = lm.HeadTop - lm.NoseY;
        float ax = MathF.Abs(p.X);
        float lineY = lm.NoseY + 0.74f * H - 1.25f * MathF.Max(0, ax - 0.2f * H);   // hairline: forehead, then sloping down at the temples
        float front = Smooth(lineY - 0.02f * H, lineY + 0.03f * H, p.Y) * (1f - Smooth(lm.NoseY + 0.2f * H, lm.NoseY + 0.3f * H, -p.Y + 2 * lm.NoseY) * 0f);
        float back = Smooth(lm.NoseZ - 7.5f, lm.NoseZ - 10.5f, p.Z) * Smooth(lm.NoseY - 0.38f * H, lm.NoseY - 0.30f * H, p.Y);
        float sides = Smooth(lm.NoseY + 0.32f * H, lm.NoseY + 0.40f * H, p.Y) * Smooth(lm.NoseZ - 5.5f, lm.NoseZ - 7.5f, p.Z) * Smooth(0.22f * H, 0.30f * H, ax);
        float w = MathF.Max(front, MathF.Max(back, sides));
        // ears stay bare
        float ear = Smooth(0.42f * H, 0.5f * H, ax) * Smooth(lm.NoseY - 0.30f * H, lm.NoseY - 0.18f * H, p.Y) * Smooth(lm.NoseY + 0.45f * H, lm.NoseY + 0.33f * H, p.Y) * Smooth(lm.NoseZ - 3f, lm.NoseZ - 5f, p.Z);
        return Math.Clamp(w * (1f - ear), 0f, 1f);
    }

    // ---------------------------------------------------------------- OBJ

    private sealed class ObjData
    {
        public Vector3[] Positions = Array.Empty<Vector3>();
        public Vector3[] Normals = Array.Empty<Vector3>();      // per original position (smooth across UV seams)
        public Vector3[] SplitPos = Array.Empty<Vector3>();
        public Vector2[] SplitUv = Array.Empty<Vector2>();
        public int[] SplitOrig = Array.Empty<int>();
        public uint[] Indices = Array.Empty<uint>();

        public static Vector3[] ParsePositionsOnly(string path)
        {
            var list = new List<Vector3>();
            foreach (var line in File.ReadLines(path))
                if (line.Length > 2 && line[0] == 'v' && line[1] == ' ') list.Add(ParseV3(line));
            return list.ToArray();
        }

        private static Vector3 ParseV3(string line)
        {
            var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            return new Vector3(F(parts[1]), F(parts[2]), F(parts[3]));
        }
        private static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        public static ObjData Parse(string path)
        {
            var pos = new List<Vector3>(); var uvs = new List<Vector2>();
            var faces = new List<(int V, int T)[]>();
            foreach (var line in File.ReadLines(path))
            {
                if (line.Length < 3) continue;
                if (line[0] == 'v' && line[1] == ' ') pos.Add(ParseV3(line));
                else if (line[0] == 'v' && line[1] == 't' && line[2] == ' ')
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    uvs.Add(new Vector2(F(p[1]), 1f - F(p[2])));   // OBJ v is bottom-up
                }
                else if (line[0] == 'f' && line[1] == ' ')
                {
                    var p = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    var f = new (int, int)[p.Length - 1];
                    for (int i = 1; i < p.Length; i++)
                    {
                        var a = p[i].Split('/');
                        int v = int.Parse(a[0], CultureInfo.InvariantCulture); if (v < 0) v = pos.Count + v + 1;
                        int t = a.Length > 1 && a[1].Length > 0 ? int.Parse(a[1], CultureInfo.InvariantCulture) : 0; if (t < 0) t = uvs.Count + t + 1;
                        f[i - 1] = (v - 1, t - 1);
                    }
                    faces.Add(f);
                }
            }
            if (pos.Count == 0 || faces.Count == 0) throw new PortraitPackException($"{Path.GetFileName(path)} has no geometry");
            var d = new ObjData { Positions = pos.ToArray() };
            var map = new Dictionary<long, int>(); var sp = new List<Vector3>(); var su = new List<Vector2>(); var so = new List<int>(); var idx = new List<uint>();
            int Split((int V, int T) k)
            {
                if (k.V < 0 || k.V >= pos.Count) throw new PortraitPackException("OBJ face references a missing vertex");
                long key = ((long)k.V << 32) | (uint)(k.T + 1);
                if (map.TryGetValue(key, out var i)) return i;
                i = sp.Count; map[key] = i; sp.Add(pos[k.V]); su.Add(k.T >= 0 && k.T < uvs.Count ? uvs[k.T] : Vector2.Zero); so.Add(k.V); return i;
            }
            foreach (var f in faces)
                for (int i = 1; i + 1 < f.Length; i++) { idx.Add((uint)Split(f[0])); idx.Add((uint)Split(f[i])); idx.Add((uint)Split(f[i + 1])); }
            d.SplitPos = sp.ToArray(); d.SplitUv = su.ToArray(); d.SplitOrig = so.ToArray(); d.Indices = idx.ToArray();
            // smooth normals per original vertex; the face order is flipped when most normals point into the head
            var n = new Vector3[pos.Count];
            for (int i = 0; i < d.Indices.Length; i += 3)
            {
                int a = so[(int)d.Indices[i]], b = so[(int)d.Indices[i + 1]], c = so[(int)d.Indices[i + 2]];
                var fn = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);   // area weighted
                n[a] += fn; n[b] += fn; n[c] += fn;
            }
            var centre = new Vector3(0, pos.Average(p => p.Y), pos.Average(p => p.Z));
            int outward = 0, sample = 0;
            for (int i = 0; i < n.Length; i += 7) { sample++; if (Vector3.Dot(n[i], pos[i] - centre) > 0) outward++; }
            bool flip = outward < sample / 2;
            for (int i = 0; i < n.Length; i++) { var q = n[i].LengthSquared() > 1e-12f ? Vector3.Normalize(n[i]) : Vector3.UnitZ; n[i] = flip ? -q : q; }
            if (flip) for (int i = 0; i < d.Indices.Length; i += 3) (d.Indices[i + 1], d.Indices[i + 2]) = (d.Indices[i + 2], d.Indices[i + 1]);
            d.Normals = n;
            return d;
        }
    }
}
