using System.Numerics;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using SharpGLTF.Transforms;

namespace VAANI.Tests.Render.Fixtures;

/// <summary>What the synthetic rig contains on top of the always-present body chain Hips > Spine > Spine1 > Spine2 > Neck > Head.</summary>
public sealed record SyntheticRigOptions(bool IncludeJawBone, bool IncludeEyelidBones, bool IncludeMorphTargets);

/// <summary>
/// Writes a REAL skinned .glb (SharpGLTF.Core ModelRoot API, strict validation on write) used to prove the jaw / eyelid / morph
/// paths that base.glb cannot exercise (base.glb has no face rig).
/// <para>Geometry (metres, Y up, centred at x = 0, facing +Z, ~1.73 m tall): a closed elliptic-cylinder torso (radius x 0.20,
/// z 0.13, y 0 .. 1.45, capped) and a closed UV-sphere head (centre (0, 1.60, 0), radius 0.13). 1,764 vertices, 3,392 triangles,
/// no TEXCOORD_0 (the loader reports HasTexCoords = false), one material "synthetic_skin".</para>
/// <para>Nodes: Armature (root, not a joint) > Hips (y 1.00) > Spine (1.10) > Spine1 (1.20) > Spine2 (1.30) > Neck (1.45) > Head (1.55);
/// optional Jaw (child of Head, world (0, 1.58, 0)), optional LeftEyelid / RightEyelid (children of Head, world (+-0.045, 1.645, 0.09));
/// last node "model" carries mesh + skin. Skin joint order: Hips, Spine, Spine1, Spine2, Neck, Head, [Jaw], [LeftEyelid, RightEyelid].</para>
/// <para>Weights: torso vertices blend linearly between the two joints bracketing their height (Hips below 1.0, top cap = Neck);
/// head vertices -> Head, except mouth-region vertices -> Jaw (when present) and eye-region vertices -> Left/RightEyelid by sign of x
/// (when present). Mouth region (head-local, units of radius): z > 0.55, -0.75 &lt; y &lt; -0.10, |x| &lt; 0.55. Eye region:
/// z > 0.55, 0.10 &lt; y &lt; 0.50, 0.15 &lt; |x| &lt; 0.60.</para>
/// <para>Morph targets (mesh.extras.targetNames, POSITION deltas only, no NORMAL deltas): aa, ih, ou, ee, oh (non-zero only on
/// mouth-region vertices) and blink (non-zero only on eye-region vertices).</para>
/// </summary>
public static class SyntheticRigGlb
{
    public const float HeadRadius = 0.13f;
    public static readonly Vector3 HeadCentre = new(0f, 1.60f, 0f);
    public static readonly Vector3 JawWorld = new(0f, 1.58f, 0f);
    public static readonly Vector3 LeftEyelidWorld = new(0.045f, 1.645f, 0.09f);
    public static readonly Vector3 RightEyelidWorld = new(-0.045f, 1.645f, 0.09f);
    /// <summary>Jaw / eyelid rotations (about any axis through the pivot) up to this angle stay inside the region boxes.</summary>
    public const float RegionMaxBoneAngleRadians = 0.5235988f; // 30 degrees
    public static readonly string[] VisemeMorphNames = { "aa", "ih", "ou", "ee", "oh" };
    public const string BlinkMorphName = "blink";

    private static readonly Lazy<Geometry> Geo = new(BuildGeometry);

    public static int VertexCount => Geo.Value.Positions.Length;
    public static int TriangleCount => Geo.Value.Indices.Length / 3;
    public static int MouthVertexCount => Geo.Value.Mouth.Count;
    public static int EyeVertexCount => Geo.Value.LeftEye.Count + Geo.Value.RightEye.Count;
    public static IReadOnlyList<int> MouthVertexIndices => Geo.Value.Mouth;
    public static IReadOnlyList<int> EyeVertexIndices => Geo.Value.LeftEye.Concat(Geo.Value.RightEye).ToArray();

    /// <summary>
    /// Model-space box that contains every triangle that a jaw rotation (|angle| &lt;= <see cref="RegionMaxBoneAngleRadians"/>, any axis
    /// through the Jaw pivot) or a viseme morph at weight 0..1 can move: the bind positions of the mouth vertices and of all their
    /// 1-ring neighbours, the mouth vertices rotated about the Jaw pivot over that angle range (sampled every 1 degree about X, Y, Z),
    /// and mouth vertex + each viseme delta; padded by 5 mm.
    /// </summary>
    public static (Vector3 Min, Vector3 Max) MouthRegionBind => Geo.Value.MouthBox;

    /// <summary>Same construction as <see cref="MouthRegionBind"/> for the eye-region vertices, the eyelid pivots and the blink delta.</summary>
    public static (Vector3 Min, Vector3 Max) EyeRegionBind => Geo.Value.EyeBox;

    public static int ExpectedNodeCount(SyntheticRigOptions o) => 1 + 6 + (o.IncludeJawBone ? 1 : 0) + (o.IncludeEyelidBones ? 2 : 0) + 1;
    public static int ExpectedJointCount(SyntheticRigOptions o) => 6 + (o.IncludeJawBone ? 1 : 0) + (o.IncludeEyelidBones ? 2 : 0);
    public static int ExpectedMorphTargetCount(SyntheticRigOptions o) => o.IncludeMorphTargets ? 6 : 0;

    /// <summary>Writes the rig into <paramref name="directory"/> (created if missing) and returns the .glb path.</summary>
    public static string Write(string directory, SyntheticRigOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Directory.CreateDirectory(directory);
        string file = Path.Combine(directory,
            $"synthetic_rig_j{(options.IncludeJawBone ? 1 : 0)}_e{(options.IncludeEyelidBones ? 1 : 0)}_m{(options.IncludeMorphTargets ? 1 : 0)}.glb");
        Geometry g = Geo.Value;

        var model = ModelRoot.CreateModel();
        var scene = model.UseScene("Scene");
        var armature = scene.CreateNode("Armature");
        var hips = armature.CreateNode("Hips"); hips.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 1.00f, 0f));
        var spine = hips.CreateNode("Spine"); spine.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.10f, 0f));
        var spine1 = spine.CreateNode("Spine1"); spine1.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.10f, 0f));
        var spine2 = spine1.CreateNode("Spine2"); spine2.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.10f, 0f));
        var neck = spine2.CreateNode("Neck"); neck.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.15f, 0f));
        var head = neck.CreateNode("Head"); head.LocalTransform = AffineTransform.Identity.WithTranslation(new Vector3(0f, 0.10f, 0f));
        Vector3 headWorld = new(0f, 1.55f, 0f);
        var joints = new List<Node> { hips, spine, spine1, spine2, neck, head };
        int jawJoint = -1, leftEyeJoint = -1, rightEyeJoint = -1;
        if (options.IncludeJawBone)
        {
            var jaw = head.CreateNode("Jaw"); jaw.LocalTransform = AffineTransform.Identity.WithTranslation(JawWorld - headWorld);
            jawJoint = joints.Count; joints.Add(jaw);
        }
        if (options.IncludeEyelidBones)
        {
            var le = head.CreateNode("LeftEyelid"); le.LocalTransform = AffineTransform.Identity.WithTranslation(LeftEyelidWorld - headWorld);
            var re = head.CreateNode("RightEyelid"); re.LocalTransform = AffineTransform.Identity.WithTranslation(RightEyelidWorld - headWorld);
            leftEyeJoint = joints.Count; joints.Add(le);
            rightEyeJoint = joints.Count; joints.Add(re);
        }

        // skin weights
        int vc = g.Positions.Length;
        var j4 = new ushort[vc * 4];
        var w4 = new Vector4[vc];
        for (int i = 0; i < vc; i++)
        {
            var (ja, jb, wb) = g.BodyBinding[i];
            int a = ja, b = jb;
            if (g.Region[i] == RegionKind.Mouth && jawJoint >= 0) { a = jawJoint; b = jawJoint; wb = 0f; }
            else if (g.Region[i] == RegionKind.LeftEye && leftEyeJoint >= 0) { a = leftEyeJoint; b = leftEyeJoint; wb = 0f; }
            else if (g.Region[i] == RegionKind.RightEye && rightEyeJoint >= 0) { a = rightEyeJoint; b = rightEyeJoint; wb = 0f; }
            if (wb <= 0f)
            {
                j4[i * 4] = (ushort)a; w4[i] = new Vector4(1f, 0f, 0f, 0f);
            }
            else
            {
                j4[i * 4] = (ushort)a; j4[i * 4 + 1] = (ushort)b; w4[i] = new Vector4(1f - wb, wb, 0f, 0f);
            }
        }

        var mesh = model.CreateMesh("synthetic_body");
        var prim = mesh.CreatePrimitive();
        prim.SetVertexAccessor("POSITION", GlbBuild.Vec3(model, g.Positions, "POSITION"));
        prim.SetVertexAccessor("NORMAL", GlbBuild.Vec3(model, g.Normals, "NORMAL"));
        prim.SetVertexAccessor("JOINTS_0", GlbBuild.JointsU16(model, j4, "JOINTS_0"));
        prim.SetVertexAccessor("WEIGHTS_0", GlbBuild.Vec4(model, w4, "WEIGHTS_0"));
        prim.SetIndexAccessor(GlbBuild.Indices(model, g.Indices, "INDICES"));
        prim.Material = GlbBuild.Material(model, "synthetic_skin", new Vector4(0.8f, 0.7f, 0.65f, 1f));

        if (options.IncludeMorphTargets)
        {
            string[] names = VisemeMorphNames.Append(BlinkMorphName).ToArray();
            for (int t = 0; t < names.Length; t++)
            {
                Vector3[] deltas = g.MorphDeltas[names[t]];
                var acc = GlbBuild.Vec3(model, deltas, "MORPH_" + names[t]);
                prim.SetMorphTargetAccessors(t, new Dictionary<string, Accessor> { ["POSITION"] = acc });
            }
            mesh.SetMorphWeights(new float[names.Length]);
            mesh.Extras = new JsonObject { ["targetNames"] = new JsonArray(names.Select(n => (JsonNode)JsonValue.Create(n)!).ToArray()) };
        }

        var skin = model.CreateSkin("Armature");
        GlbBuild.BindAtRest(skin, joints.ToArray());
        var meshNode = scene.CreateNode("model");
        meshNode.Mesh = mesh;
        meshNode.Skin = skin;

        model.SaveGLB(file);
        return file;
    }

    // ------------------------------------------------------------------------------------------------------------------------------
    internal enum RegionKind : byte { None, Mouth, LeftEye, RightEye }

    private sealed class Geometry
    {
        public Vector3[] Positions = Array.Empty<Vector3>();
        public Vector3[] Normals = Array.Empty<Vector3>();
        public uint[] Indices = Array.Empty<uint>();
        public (int A, int B, float WeightB)[] BodyBinding = Array.Empty<(int, int, float)>();
        public RegionKind[] Region = Array.Empty<RegionKind>();
        public List<int> Mouth = new(), LeftEye = new(), RightEye = new();
        public Dictionary<string, Vector3[]> MorphDeltas = new();
        public (Vector3, Vector3) MouthBox, EyeBox;
    }

    private const int Segments = 32;
    private const int TorsoRings = 30;
    private const int HeadLatitudes = 24;
    private const float TorsoTop = 1.45f, TorsoRx = 0.20f, TorsoRz = 0.13f;
    // joint heights of the body chain (indices 0..5 = Hips, Spine, Spine1, Spine2, Neck, Head)
    private static readonly float[] ChainY = { 1.00f, 1.10f, 1.20f, 1.30f, 1.45f, 1.55f };

    private static Geometry BuildGeometry()
    {
        var pos = new List<Vector3>();
        var nrm = new List<Vector3>();
        var bind = new List<(int, int, float)>();
        var idx = new List<uint>();

        // torso side
        for (int r = 0; r < TorsoRings; r++)
        {
            float y = TorsoTop * r / (TorsoRings - 1);
            for (int s = 0; s < Segments; s++)
            {
                float th = 2f * MathF.PI * s / Segments;
                float x = TorsoRx * MathF.Cos(th), z = TorsoRz * MathF.Sin(th);
                pos.Add(new Vector3(x, y, z));
                nrm.Add(Vector3.Normalize(new Vector3(x / (TorsoRx * TorsoRx), 0f, z / (TorsoRz * TorsoRz))));
                bind.Add(TorsoBinding(y));
            }
        }
        for (int r = 0; r < TorsoRings - 1; r++)
            for (int s = 0; s < Segments; s++)
            {
                uint p0 = (uint)(r * Segments + s), p1 = (uint)(r * Segments + (s + 1) % Segments);
                uint p2 = p0 + Segments, p3 = p1 + Segments;
                idx.AddRange(new[] { p0, p2, p1, p1, p2, p3 });
            }
        // caps (own vertices so the cap normal is flat)
        foreach (bool top in new[] { false, true })
        {
            float y = top ? TorsoTop : 0f;
            uint centre = (uint)pos.Count;
            pos.Add(new Vector3(0f, y, 0f)); nrm.Add(top ? Vector3.UnitY : -Vector3.UnitY); bind.Add(TorsoBinding(y));
            for (int s = 0; s < Segments; s++)
            {
                float th = 2f * MathF.PI * s / Segments;
                pos.Add(new Vector3(TorsoRx * MathF.Cos(th), y, TorsoRz * MathF.Sin(th)));
                nrm.Add(top ? Vector3.UnitY : -Vector3.UnitY);
                bind.Add(TorsoBinding(y));
            }
            for (int s = 0; s < Segments; s++)
            {
                uint a = centre + 1 + (uint)s, b = centre + 1 + (uint)((s + 1) % Segments);
                idx.AddRange(new[] { centre, a, b });
            }
        }

        // head UV sphere
        int headStart = pos.Count;
        pos.Add(HeadCentre + new Vector3(0f, HeadRadius, 0f)); nrm.Add(Vector3.UnitY); bind.Add((5, 5, 0f));
        for (int l = 1; l < HeadLatitudes; l++)
        {
            float phi = MathF.PI * l / HeadLatitudes;
            for (int s = 0; s < Segments; s++)
            {
                float th = 2f * MathF.PI * s / Segments;
                var n = new Vector3(MathF.Sin(phi) * MathF.Cos(th), MathF.Cos(phi), MathF.Sin(phi) * MathF.Sin(th));
                pos.Add(HeadCentre + HeadRadius * n); nrm.Add(n); bind.Add((5, 5, 0f));
            }
        }
        int southPole = pos.Count;
        pos.Add(HeadCentre - new Vector3(0f, HeadRadius, 0f)); nrm.Add(-Vector3.UnitY); bind.Add((5, 5, 0f));
        int Ring(int l, int s) => headStart + 1 + (l - 1) * Segments + (s % Segments);
        for (int s = 0; s < Segments; s++) idx.AddRange(new[] { (uint)headStart, (uint)Ring(1, s), (uint)Ring(1, s + 1) });
        for (int l = 1; l < HeadLatitudes - 1; l++)
            for (int s = 0; s < Segments; s++)
            {
                uint p0 = (uint)Ring(l, s), p1 = (uint)Ring(l, s + 1), p2 = (uint)Ring(l + 1, s), p3 = (uint)Ring(l + 1, s + 1);
                idx.AddRange(new[] { p0, p2, p1, p1, p2, p3 });
            }
        for (int s = 0; s < Segments; s++) idx.AddRange(new[] { (uint)southPole, (uint)Ring(HeadLatitudes - 1, s + 1), (uint)Ring(HeadLatitudes - 1, s) });

        // make every triangle wind counter-clockwise seen from outside (face normal agrees with the vertex normals)
        for (int t = 0; t < idx.Count; t += 3)
        {
            Vector3 a = pos[(int)idx[t]], b = pos[(int)idx[t + 1]], c = pos[(int)idx[t + 2]];
            Vector3 fn = Vector3.Cross(b - a, c - a);
            Vector3 vn = nrm[(int)idx[t]] + nrm[(int)idx[t + 1]] + nrm[(int)idx[t + 2]];
            if (Vector3.Dot(fn, vn) < 0f) (idx[t + 1], idx[t + 2]) = (idx[t + 2], idx[t + 1]);
        }

        var g = new Geometry
        {
            Positions = pos.ToArray(),
            Normals = nrm.ToArray(),
            Indices = idx.ToArray(),
            BodyBinding = bind.ToArray(),
            Region = new RegionKind[pos.Count],
        };

        // regions on the head
        for (int i = headStart; i < pos.Count; i++)
        {
            Vector3 q = (pos[i] - HeadCentre) / HeadRadius;
            if (q.Z > 0.55f && q.Y > -0.75f && q.Y < -0.10f && MathF.Abs(q.X) < 0.55f) { g.Region[i] = RegionKind.Mouth; g.Mouth.Add(i); }
            else if (q.Z > 0.55f && q.Y > 0.10f && q.Y < 0.50f && MathF.Abs(q.X) > 0.15f && MathF.Abs(q.X) < 0.60f)
            {
                if (q.X > 0f) { g.Region[i] = RegionKind.LeftEye; g.LeftEye.Add(i); }
                else { g.Region[i] = RegionKind.RightEye; g.RightEye.Add(i); }
            }
        }
        if (g.Mouth.Count == 0 || g.LeftEye.Count == 0 || g.RightEye.Count == 0)
            throw new InvalidOperationException("synthetic rig: a face region selected no vertices");

        // morph deltas
        int vc = pos.Count;
        float mouthCentreY = HeadCentre.Y - 0.42f * HeadRadius;
        Vector3[] Make(Func<Vector3, Vector3> f, IEnumerable<int> verts)
        {
            var d = new Vector3[vc];
            foreach (int i in verts) d[i] = f(pos[i]);
            return d;
        }
        float Low(Vector3 p) => Math.Clamp((mouthCentreY + 0.10f * HeadRadius - p.Y) / (0.40f * HeadRadius), 0f, 1f); // 1 at the chin side
        g.MorphDeltas["aa"] = Make(p => new Vector3(0f, -0.022f * Low(p), 0.002f * Low(p)), g.Mouth);
        g.MorphDeltas["ih"] = Make(p => new Vector3(0.10f * (p.X - HeadCentre.X), -0.006f * Low(p), 0f), g.Mouth);
        g.MorphDeltas["ou"] = Make(p => new Vector3(-0.25f * (p.X - HeadCentre.X), -0.008f * Low(p), 0.010f), g.Mouth);
        g.MorphDeltas["ee"] = Make(p => new Vector3(0.15f * (p.X - HeadCentre.X), -0.004f * Low(p), -0.002f), g.Mouth);
        g.MorphDeltas["oh"] = Make(p => new Vector3(-0.15f * (p.X - HeadCentre.X), -0.016f * Low(p), 0.006f), g.Mouth);
        float eyeLineY = HeadCentre.Y + 0.30f * HeadRadius;
        g.MorphDeltas["blink"] = Make(p => new Vector3(0f, 0.85f * (eyeLineY - p.Y), 0.003f), g.LeftEye.Concat(g.RightEye));

        g.MouthBox = RegionBox(g, g.Mouth, new[] { JawWorld }, VisemeMorphNames);
        g.EyeBox = RegionBox(g, g.LeftEye.Concat(g.RightEye).ToList(), new[] { LeftEyelidWorld, RightEyelidWorld }, new[] { BlinkMorphName });
        return g;
    }

    private static (int, int, float) TorsoBinding(float y)
    {
        if (y <= ChainY[0]) return (0, 0, 0f);
        for (int k = 0; k < 4; k++)
            if (y <= ChainY[k + 1])
            {
                float f = (y - ChainY[k]) / (ChainY[k + 1] - ChainY[k]);
                return f <= 0f ? (k, k, 0f) : f >= 1f ? (k + 1, k + 1, 0f) : (k, k + 1, f);
            }
        return (4, 4, 0f);
    }

    private static (Vector3, Vector3) RegionBox(Geometry g, List<int> verts, Vector3[] pivots, string[] morphs)
    {
        var set = new HashSet<int>(verts);
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        void Add(Vector3 p) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        // bind positions of the region vertices and their 1-ring (every vertex of a triangle touching the region)
        for (int t = 0; t < g.Indices.Length; t += 3)
        {
            int a = (int)g.Indices[t], b = (int)g.Indices[t + 1], c = (int)g.Indices[t + 2];
            if (set.Contains(a) || set.Contains(b) || set.Contains(c)) { Add(g.Positions[a]); Add(g.Positions[b]); Add(g.Positions[c]); }
        }
        // bone rotations about every pivot, -30..+30 degrees about X, Y and Z
        foreach (var pivot in pivots)
            for (int deg = -30; deg <= 30; deg++)
            {
                float ang = deg * MathF.PI / 180f;
                foreach (var axis in new[] { Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ })
                {
                    var rot = Matrix4x4.CreateFromAxisAngle(axis, ang);
                    foreach (int i in verts) Add(pivot + Vector3.Transform(g.Positions[i] - pivot, rot));
                }
            }
        // morph deltas at full weight (deltas are linear, so weights 0..1 lie between bind and full)
        foreach (var m in morphs)
            foreach (int i in verts) Add(g.Positions[i] + g.MorphDeltas[m][i]);
        var pad = new Vector3(0.005f);
        return (min - pad, max + pad);
    }
}
