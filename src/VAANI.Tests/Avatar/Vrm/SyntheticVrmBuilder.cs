using System.Buffers.Binary;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace VAANI.Tests.Avatar.Vrm;

/// <summary>Options for <see cref="SyntheticVrmBuilder"/>. Defaults produce a valid model.</summary>
internal sealed record SyntheticVrmOptions
{
    /// <summary>true: VRM 1.0 (VRMC_vrm, VRMC_springBone, VRMC_node_constraint). false: VRM 0.x (VRM extension, model faces -Z).</summary>
    public bool Vrm1 { get; init; } = true;
    /// <summary>Morph targets on the face mesh (at least 12; extra ones are small dummy shapes named extra_N). 80 exercises "74+".</summary>
    public int FaceMorphTargets { get; init; } = 12;
    /// <summary>Extra unused joints added to the BODY skin (tests > 128 joints per skin).</summary>
    public int ExtraBodyJoints { get; init; }
    /// <summary>lookAt type: true = bone (eye bones), false = expression.</summary>
    public bool LookAtBone { get; init; }
    /// <summary>happy uses overrideMouth "block" (1.0 only), surprised overrideBlink "blend".</summary>
    public bool HappyBlocksMouth { get; init; }
    /// <summary>Include a "surprised" expression (1.0 preset; 0.x has no such preset, it is never written for 0.x).</summary>
    public bool IncludeSurprised { get; init; } = true;

    // ---- corruption switches (negative corpus) ----
    public bool NanWeights { get; init; }
    public bool NanMorphDelta { get; init; }
    public bool CyclicNodes { get; init; }
    public bool TwoParents { get; init; }
    public long? HugeAccessorCount { get; init; }
    public int? HugeMorphTargetCount { get; init; }
    public bool BindToMissingMorph { get; init; }
    public bool SpringNotAncestorOrdered { get; init; }
    public bool DropHeadBone { get; init; }
    public string? SpecVersionOverride { get; init; }
    public bool OmitVrmExtension { get; init; }
}

/// <summary>
/// Writes a tiny, deterministic VRM (GLB) entirely in memory, for tests of every avatar agent. Layout (scene / avatar axes after
/// the loader: +Z forward, +Y up, +X avatar's left; 0.x files are written facing -Z like UniVRM):
/// <list type="bullet">
/// <item>Nodes: 0 Root, 1 Hips(0,0.9), 2 Spine, 3 Chest, 4 Neck(1.4), 5 Head(1.5), 6 LeftEye, 7 RightEye, 8-10 hair chain
/// (behind the head, pointing down), 11-13 left arm (+X, T-pose), 14-16 right arm, 17-19 left leg, 20-22 right leg,
/// 23 Face mesh node, 24 Body mesh node, 25 Hair mesh node, then ExtraBodyJoints dummy nodes under Hips.</item>
/// <item>Skin 0 (face): joints Head, LeftEye, RightEye. Face = UV sphere r 0.1 at the head; morph targets 0..11 = aa, ih, ou, ee,
/// oh, blinkLeft, blinkRight, happy, sad, surprised, lookLeft, lookUp, then extra_N. aa opens the mouth region (front-lower
/// vertices move down 2.5 cm and back), blink moves the eye band.</item>
/// <item>Skin 1 (body): hips..arms..legs boxes, each box 100 % on one joint (+ extra dummy joints). Skin 2 (hair): a bar on the
/// 3 hair joints.</item>
/// <item>Materials: 0 "Face_00_SKIN", 1 "Body_00_SKIN", 2 "Hair_00_HAIR", 3 "Tops_CLOTH".</item>
/// <item>Expressions: aa ih ou ee oh blink blinkLeft blinkRight happy sad angry(0 binds in 1.0: no effect) relaxed? no;
/// surprised (1.0 only, optional), lookLeft/lookRight/lookUp/lookDown, neutral (no binds), custom "wink" (1.0) /
/// 0.x unknown group "Custom1".</item>
/// <item>Springs: hair chain Head child 8 -&gt; 9 -&gt; 10 with one head sphere collider (1.0: VRMC_springBone; 0.x:
/// secondaryAnimation boneGroup rooted at node 8).</item>
/// <item>Meta: 1.0 name "SynthVRM", authors ["Vaani Tests"], licenseUrl vrm.dev 1.0, corporation; 0.x title "合成テスト",
/// author "テスト作者", licenseName Other + otherLicenseUrl with query parameters.</item>
/// </list>
/// </summary>
internal static class SyntheticVrmBuilder
{
    public const int AaTarget = 0, IhTarget = 1, OuTarget = 2, EeTarget = 3, OhTarget = 4, BlinkLTarget = 5, BlinkRTarget = 6,
        HappyTarget = 7, SadTarget = 8, SurprisedTarget = 9, LookLeftTarget = 10, LookUpTarget = 11;
    public const int HeadNode = 5, LeftEyeNode = 6, RightEyeNode = 7, Hair1 = 8, Hair2 = 9, Hair3 = 10, FaceMeshNode = 23;
    public const string Vrm0Title = "合成テスト";
    public const string Vrm0Author = "テスト作者";

    public static byte[] Build(SyntheticVrmOptions? o = null)
    {
        o ??= new SyntheticVrmOptions();
        if (o.FaceMorphTargets < 12) throw new ArgumentOutOfRangeException(nameof(o), "FaceMorphTargets >= 12");
        float f = o.Vrm1 ? 1f : -1f; // 0.x files face -Z: mirror X and Z (180 deg about Y)
        var w = new Writer();

        // ---- nodes ----
        var nodeDefs = new List<(string Name, int Parent, Vector3 WorldPos)>
        {
            ("Root", -1, new(0, 0, 0)), ("Hips", 0, new(0, 0.9f, 0)), ("Spine", 1, new(0, 1.05f, 0)), ("Chest", 2, new(0, 1.2f, 0)),
            ("Neck", 3, new(0, 1.4f, 0)), ("Head", 4, new(0, 1.5f, 0)),
            ("LeftEye", 5, new(0.035f, 1.53f, 0.08f)), ("RightEye", 5, new(-0.035f, 1.53f, 0.08f)),
            ("Hair1", 5, new(0, 1.55f, -0.11f)), ("Hair2", 8, new(0, 1.45f, -0.12f)), ("Hair3", 9, new(0, 1.35f, -0.13f)),
            ("LeftUpperArm", 3, new(0.18f, 1.35f, 0)), ("LeftLowerArm", 11, new(0.45f, 1.35f, 0)), ("LeftHand", 12, new(0.7f, 1.35f, 0)),
            ("RightUpperArm", 3, new(-0.18f, 1.35f, 0)), ("RightLowerArm", 14, new(-0.45f, 1.35f, 0)), ("RightHand", 15, new(-0.7f, 1.35f, 0)),
            ("LeftUpperLeg", 1, new(0.1f, 0.85f, 0)), ("LeftLowerLeg", 17, new(0.1f, 0.45f, 0)), ("LeftFoot", 18, new(0.1f, 0.08f, 0)),
            ("RightUpperLeg", 1, new(-0.1f, 0.85f, 0)), ("RightLowerLeg", 20, new(-0.1f, 0.45f, 0)), ("RightFoot", 21, new(-0.1f, 0.08f, 0)),
            ("Face", 0, Vector3.Zero), ("Body", 0, Vector3.Zero), ("HairMesh", 0, Vector3.Zero),
        };
        for (int i = 0; i < o.ExtraBodyJoints; i++) nodeDefs.Add(($"Extra{i}", 1, new(0, 0.9f + 0.001f * i, 0)));
        Vector3 Mirror(Vector3 v) => new(v.X * f, v.Y, v.Z * f);
        var world = nodeDefs.Select(n => Mirror(n.WorldPos)).ToArray();

        // ---- face mesh (skin 0: Head, LeftEye, RightEye) ----
        var (fPos, fNrm, fIdx) = Sphere(new Vector3(0, 1.5f, 0), 0.1f, 12, 16);
        int fvc = fPos.Count;
        var fJoints = new ushort[fvc * 4];
        var fWeights = new float[fvc * 4];
        for (int i = 0; i < fvc; i++) fWeights[i * 4] = o.NanWeights ? float.NaN : 1f;
        var targets = new List<Vector3[]>();
        for (int t = 0; t < o.FaceMorphTargets; t++)
        {
            var d = new Vector3[fvc];
            for (int i = 0; i < fvc; i++)
            {
                var p = fPos[i] - new Vector3(0, 1.5f, 0); // canonical (+Z front) local
                bool front = p.Z > 0.05f;
                bool mouth = front && p.Y < -0.02f && p.Y > -0.08f && MathF.Abs(p.X) < 0.05f;
                bool eyeBand = front && p.Y > 0.01f && p.Y < 0.05f;
                Vector3 delta = t switch
                {
                    AaTarget => mouth ? new(0, -0.025f, -0.02f) : Vector3.Zero,
                    IhTarget => mouth ? new(MathF.Sign(p.X) * 0.01f, 0, -0.005f) : Vector3.Zero,
                    OuTarget => mouth ? new(-p.X * 0.3f, 0, 0.01f) : Vector3.Zero,
                    EeTarget => mouth ? new(MathF.Sign(p.X) * 0.015f, -0.005f, 0) : Vector3.Zero,
                    OhTarget => mouth ? new(0, -0.015f, 0.005f) : Vector3.Zero,
                    BlinkLTarget => eyeBand && p.X > 0 ? new(0, -0.01f, -0.005f) : Vector3.Zero,
                    BlinkRTarget => eyeBand && p.X < 0 ? new(0, -0.01f, -0.005f) : Vector3.Zero,
                    HappyTarget => front && p.Y < 0 ? new(0, 0.005f, 0) : Vector3.Zero,
                    SadTarget => front && p.Y < 0 ? new(0, -0.005f, 0) : Vector3.Zero,
                    SurprisedTarget => eyeBand ? new(0, 0.008f, 0) : Vector3.Zero,
                    LookLeftTarget => eyeBand ? new(0.004f, 0, 0) : Vector3.Zero,
                    LookUpTarget => eyeBand ? new(0, 0.004f, 0) : Vector3.Zero,
                    _ => front ? new(0, 0, 0.0005f * ((t % 5) + 1)) : Vector3.Zero,
                };
                d[i] = Mirror(delta);
            }
            if (o.NanMorphDelta && t == 0) d[0] = new Vector3(float.NaN, 0, 0);
            targets.Add(d);
        }
        var fPosM = fPos.Select(Mirror).ToList();
        var fNrmM = fNrm.Select(Mirror).ToList();

        // ---- body mesh (skin 1) ----
        var bodyJoints = new List<int> { 1, 2, 3, 4, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 21, 22 };
        for (int i = 0; i < o.ExtraBodyJoints; i++) bodyJoints.Add(26 + i);
        var bPos = new List<Vector3>(); var bNrm = new List<Vector3>(); var bIdx = new List<uint>(); var bJ = new List<ushort>();
        void Box(Vector3 a, Vector3 b, float r, int jointSlot)
        {
            int baseV = bPos.Count;
            var (p, n, idx) = BoxBetween(a, b, r);
            foreach (var v in p) { bPos.Add(Mirror(v)); bJ.Add((ushort)jointSlot); }
            foreach (var v in n) bNrm.Add(Mirror(v));
            foreach (var i in idx) bIdx.Add((uint)(i + baseV));
        }
        Box(new(0, 0.85f, 0), new(0, 1.4f, 0), 0.12f, 2);            // torso on spine
        Box(new(0.18f, 1.35f, 0), new(0.7f, 1.35f, 0), 0.04f, 4);    // left arm on LeftUpperArm
        Box(new(-0.18f, 1.35f, 0), new(-0.7f, 1.35f, 0), 0.04f, 7);  // right arm
        Box(new(0.1f, 0.85f, 0), new(0.1f, 0.05f, 0), 0.06f, 12);    // left leg on LeftUpperLeg
        Box(new(-0.1f, 0.85f, 0), new(-0.1f, 0.05f, 0), 0.06f, 15);  // right leg
        int bvc = bPos.Count;
        var bJoints = new ushort[bvc * 4]; var bWeights = new float[bvc * 4];
        for (int i = 0; i < bvc; i++) { bJoints[i * 4] = bJ[i]; bWeights[i * 4] = 1f; }

        // ---- hair mesh (skin 2: Hair1..3) ----
        var (hPos, hNrm, hIdx) = BoxBetween(new(0, 1.55f, -0.11f), new(0, 1.3f, -0.13f), 0.02f);
        int hvc = hPos.Count;
        var hJoints = new ushort[hvc * 4]; var hWeights = new float[hvc * 4];
        for (int i = 0; i < hvc; i++)
        {
            float y = hPos[i].Y;
            hJoints[i * 4] = (ushort)(y > 1.5f ? 0 : y > 1.4f ? 1 : 2);
            hWeights[i * 4] = 1f;
        }

        // ---- buffers ----
        int fP = w.Vec3(fPosM, withBounds: true), fN = w.Vec3(fNrmM), fI = w.Indices(fIdx), fJ = w.Joints(fJoints), fW = w.Floats(fWeights, "VEC4");
        var fT = targets.Select(t => w.Vec3(t, withBounds: true)).ToList();
        int bP = w.Vec3(bPos, withBounds: true), bN = w.Vec3(bNrm), bI = w.Indices(bIdx), bJa = w.Joints(bJoints), bWa = w.Floats(bWeights, "VEC4");
        int hP = w.Vec3(hPos.Select(Mirror).ToList(), withBounds: true), hN = w.Vec3(hNrm.Select(Mirror).ToList()), hI = w.Indices(hIdx), hJa = w.Joints(hJoints), hWa = w.Floats(hWeights, "VEC4");
        int Ibm(IEnumerable<int> joints) => w.Floats(joints.SelectMany(j =>
        {
            var m = Matrix4x4.CreateTranslation(-world[j]);
            return new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 };
        }).ToArray(), "MAT4");
        int ibm0 = Ibm(new[] { 5, 6, 7 }), ibm1 = Ibm(bodyJoints), ibm2 = Ibm(new[] { 8, 9, 10 });

        if (o.HugeAccessorCount is long huge) w.Accessors[fP]["count"] = huge;

        // ---- JSON ----
        var nodes = new JsonArray();
        for (int i = 0; i < nodeDefs.Count; i++)
        {
            var (name, parent, _) = nodeDefs[i];
            var local = world[i] - (parent >= 0 ? world[parent] : Vector3.Zero);
            var n = new JsonObject { ["name"] = name };
            if (local != Vector3.Zero) n["translation"] = new JsonArray(local.X, local.Y, local.Z);
            var children = Enumerable.Range(0, nodeDefs.Count).Where(c => nodeDefs[c].Parent == i).ToList();
            if (o.CyclicNodes && i == HeadNode) children.Add(0);           // head -> Root: every node keeps one parent, Root..Head..Root is a cycle
            if (o.TwoParents && i == 3) children.Add(HeadNode);
            if (children.Count > 0) n["children"] = new JsonArray(children.Select(c => (JsonNode)c).ToArray());
            nodes.Add(n);
        }
        nodes[23]!["mesh"] = 0; nodes[23]!["skin"] = 0;
        nodes[24]!["mesh"] = 1; nodes[24]!["skin"] = 1;
        nodes[25]!["mesh"] = 2; nodes[25]!["skin"] = 2;

        int targetCount = o.HugeMorphTargetCount ?? o.FaceMorphTargets;
        var faceTargets = new JsonArray();
        for (int t = 0; t < targetCount; t++) faceTargets.Add(new JsonObject { ["POSITION"] = fT[Math.Min(t, fT.Count - 1)] });
        var targetNames = new JsonArray();
        string[] baseNames = { "aa", "ih", "ou", "ee", "oh", "blinkLeft", "blinkRight", "happy", "sad", "surprised", "lookLeft", "lookUp" };
        for (int t = 0; t < targetCount; t++) targetNames.Add(t < baseNames.Length ? baseNames[t] : $"extra_{t}");

        JsonObject Prim(int pos, int nrm, int idx, int j, int wts, int mat, JsonArray? tg) =>
            new JsonObject
            {
                ["attributes"] = new JsonObject { ["POSITION"] = pos, ["NORMAL"] = nrm, ["JOINTS_0"] = j, ["WEIGHTS_0"] = wts },
                ["indices"] = idx, ["material"] = mat, ["mode"] = 4,
            }.Also(p => { if (tg != null) p["targets"] = tg; });

        var root = new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0", ["generator"] = "VAANI SyntheticVrmBuilder" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = nodes,
            ["meshes"] = new JsonArray(
                new JsonObject { ["name"] = "Face", ["primitives"] = new JsonArray(Prim(fP, fN, fI, fJ, fW, 0, faceTargets)), ["extras"] = new JsonObject { ["targetNames"] = targetNames } },
                new JsonObject { ["name"] = "Body", ["primitives"] = new JsonArray(Prim(bP, bN, bI, bJa, bWa, 1, null), Prim(bP, bN, bI, bJa, bWa, 3, null)) },
                new JsonObject { ["name"] = "Hair", ["primitives"] = new JsonArray(Prim(hP, hN, hI, hJa, hWa, 2, null)) }),
            ["skins"] = new JsonArray(
                new JsonObject { ["joints"] = new JsonArray(5, 6, 7), ["inverseBindMatrices"] = ibm0 },
                new JsonObject { ["joints"] = new JsonArray(bodyJoints.Select(j => (JsonNode)j).ToArray()), ["inverseBindMatrices"] = ibm1 },
                new JsonObject { ["joints"] = new JsonArray(8, 9, 10), ["inverseBindMatrices"] = ibm2 }),
            ["materials"] = new JsonArray(
                Mat("Face_00_SKIN", 1f, 0.85f, 0.8f), Mat("Body_00_SKIN", 1f, 0.85f, 0.8f), Mat("Hair_00_HAIR", 0.3f, 0.2f, 0.6f), Mat("Tops_CLOTH", 0.2f, 0.3f, 0.8f)),
            ["accessors"] = new JsonArray(w.Accessors.Select(a => (JsonNode)a).ToArray()),
            ["bufferViews"] = new JsonArray(w.Views.Select(v => (JsonNode)v).ToArray()),
            ["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = w.Bin.Count }),
        };

        if (!o.OmitVrmExtension)
        {
            if (o.Vrm1) AddVrm1(root, o, targetCount);
            else AddVrm0(root, o);
        }
        return w.ToGlb(root);
    }

    private static JsonObject Mat(string name, float r, float g, float b) => new()
    {
        ["name"] = name,
        ["pbrMetallicRoughness"] = new JsonObject { ["baseColorFactor"] = new JsonArray(r, g, b, 1f), ["metallicFactor"] = 0f, ["roughnessFactor"] = 1f },
    };

    private static JsonObject Bind1(int index, float weight = 1f) => new() { ["node"] = FaceMeshNode, ["index"] = index, ["weight"] = weight };

    private static void AddVrm1(JsonObject root, SyntheticVrmOptions o, int targetCount)
    {
        JsonObject Expr(params JsonObject[] binds) => new()
        {
            ["morphTargetBinds"] = new JsonArray(binds.Select(b => (JsonNode)b).ToArray()),
            ["isBinary"] = false, ["overrideBlink"] = "none", ["overrideLookAt"] = "none", ["overrideMouth"] = "none",
        };
        var preset = new JsonObject
        {
            ["aa"] = Expr(Bind1(o.BindToMissingMorph ? targetCount + 5 : AaTarget)),
            ["ih"] = Expr(Bind1(IhTarget)), ["ou"] = Expr(Bind1(OuTarget)), ["ee"] = Expr(Bind1(EeTarget)), ["oh"] = Expr(Bind1(OhTarget)),
            ["blink"] = Expr(Bind1(BlinkLTarget), Bind1(BlinkRTarget)),
            ["blinkLeft"] = Expr(Bind1(BlinkLTarget)), ["blinkRight"] = Expr(Bind1(BlinkRTarget)),
            ["happy"] = Expr(Bind1(HappyTarget)).Also(e => { if (o.HappyBlocksMouth) e["overrideMouth"] = "block"; }),
            ["sad"] = Expr(Bind1(SadTarget)).Also(e => e["overrideMouth"] = "blend"),
            ["angry"] = Expr().Also(e => { e["isBinary"] = true; e["textureTransformBinds"] = new JsonArray(new JsonObject { ["material"] = 0 }); }),
            ["lookLeft"] = Expr(Bind1(LookLeftTarget)), ["lookUp"] = Expr(Bind1(LookUpTarget)),
            ["lookRight"] = Expr(), ["lookDown"] = Expr(),
            ["neutral"] = Expr(),
        };
        if (o.IncludeSurprised) preset["surprised"] = Expr(Bind1(SurprisedTarget)).Also(e => e["overrideBlink"] = "blend");
        var humanBones = new JsonObject();
        foreach (var (bone, node) in Bones())
            if (!(o.DropHeadBone && bone == "head")) humanBones[bone] = new JsonObject { ["node"] = node };
        var vrm = new JsonObject
        {
            ["specVersion"] = o.SpecVersionOverride ?? "1.0",
            ["meta"] = new JsonObject
            {
                ["name"] = "SynthVRM", ["version"] = "1", ["authors"] = new JsonArray("Vaani Tests"),
                ["licenseUrl"] = "https://vrm.dev/licenses/1.0/", ["avatarPermission"] = "everyone", ["commercialUsage"] = "corporation",
                ["creditNotation"] = "required", ["allowRedistribution"] = true, ["modification"] = "allowModificationRedistribution",
            },
            ["humanoid"] = new JsonObject { ["humanBones"] = humanBones },
            ["expressions"] = new JsonObject { ["preset"] = preset, ["custom"] = new JsonObject { ["wink"] = Expr(Bind1(BlinkLTarget, 0.8f)) } },
            ["lookAt"] = new JsonObject
            {
                ["type"] = o.LookAtBone ? "bone" : "expression",
                ["offsetFromHeadBone"] = new JsonArray(0f, 0.03f, 0.09f),
                ["rangeMapHorizontalInner"] = new JsonObject { ["inputMaxValue"] = 90f, ["outputScale"] = o.LookAtBone ? 8f : 1f },
                ["rangeMapHorizontalOuter"] = new JsonObject { ["inputMaxValue"] = 90f, ["outputScale"] = o.LookAtBone ? 12f : 1f },
                ["rangeMapVerticalDown"] = new JsonObject { ["inputMaxValue"] = 90f, ["outputScale"] = o.LookAtBone ? 10f : 1f },
                ["rangeMapVerticalUp"] = new JsonObject { ["inputMaxValue"] = 90f, ["outputScale"] = o.LookAtBone ? 10f : 1f },
            },
        };
        JsonObject Joint(int node) => new() { ["node"] = node, ["hitRadius"] = 0.02f, ["stiffness"] = 1f, ["gravityPower"] = 0.5f, ["gravityDir"] = new JsonArray(0f, -1f, 0f), ["dragForce"] = 0.4f };
        var joints = o.SpringNotAncestorOrdered ? new JsonArray(Joint(Hair2), Joint(Hair1), Joint(Hair3)) : new JsonArray(Joint(Hair1), Joint(Hair2), Joint(Hair3));
        var spring = new JsonObject
        {
            ["specVersion"] = "1.0",
            ["colliders"] = new JsonArray(new JsonObject { ["node"] = HeadNode, ["shape"] = new JsonObject { ["sphere"] = new JsonObject { ["offset"] = new JsonArray(0f, 0.02f, 0f), ["radius"] = 0.1f } } },
                new JsonObject { ["node"] = 3, ["shape"] = new JsonObject { ["capsule"] = new JsonObject { ["offset"] = new JsonArray(0f, 0f, 0f), ["radius"] = 0.1f, ["tail"] = new JsonArray(0f, 0.2f, 0f) } } }),
            ["colliderGroups"] = new JsonArray(new JsonObject { ["name"] = "head", ["colliders"] = new JsonArray(0, 1) }),
            ["springs"] = new JsonArray(new JsonObject { ["name"] = "hair", ["joints"] = joints, ["colliderGroups"] = new JsonArray(0), ["center"] = 1 }),
        };
        root["extensionsUsed"] = new JsonArray("VRMC_vrm", "VRMC_springBone", "VRMC_node_constraint");
        root["extensions"] = new JsonObject { ["VRMC_vrm"] = vrm, ["VRMC_springBone"] = spring };
        // one rotation constraint: RightHand follows LeftHand rotation (data only)
        var nodes = (JsonArray)root["nodes"]!;
        nodes[16]!["extensions"] = new JsonObject
        {
            ["VRMC_node_constraint"] = new JsonObject { ["specVersion"] = "1.0", ["constraint"] = new JsonObject { ["rotation"] = new JsonObject { ["source"] = 13, ["weight"] = 0.5f } } },
        };
    }

    private static void AddVrm0(JsonObject root, SyntheticVrmOptions o)
    {
        JsonObject Group(string name, string preset, params (int Index, float Weight)[] binds) => new()
        {
            ["name"] = name, ["presetName"] = preset, ["isBinary"] = false, ["materialValues"] = new JsonArray(),
            ["binds"] = new JsonArray(binds.Select(b => (JsonNode)new JsonObject { ["mesh"] = 0, ["index"] = b.Index, ["weight"] = b.Weight }).ToArray()),
        };
        var groups = new JsonArray(
            Group("Neutral", "neutral"),
            Group("A", "a", (AaTarget, 100f)), Group("I", "i", (IhTarget, 100f)), Group("U", "u", (OuTarget, 100f)),
            Group("E", "e", (EeTarget, 100f)), Group("O", "o", (OhTarget, 100f)),
            Group("Blink", "blink", (BlinkLTarget, 100f), (BlinkRTarget, 100f)),
            Group("Blink_L", "blink_l", (BlinkLTarget, 100f)), Group("Blink_R", "blink_r", (BlinkRTarget, 100f)),
            Group("Joy", "joy", (HappyTarget, 100f)), Group("Sorrow", "sorrow", (SadTarget, 50f)),
            Group("Angry", "angry"), Group("Fun", "fun", (HappyTarget, 40f)),
            Group("Custom1", "unknown", (SurprisedTarget, 100f)));
        var bones = new JsonArray();
        foreach (var (bone, node) in Bones())
        {
            if (o.DropHeadBone && bone == "head") continue;
            string name = bone switch { _ => bone };
            bones.Add(new JsonObject { ["bone"] = name, ["node"] = node });
        }
        var vrm = new JsonObject
        {
            ["exporterVersion"] = "UniVRM-0.44",
            ["meta"] = new JsonObject
            {
                ["title"] = Vrm0Title, ["version"] = "0.1", ["author"] = Vrm0Author, ["contactInformation"] = "", ["reference"] = "",
                ["allowedUserName"] = "Everyone", ["violentUssageName"] = "Disallow", ["sexualUssageName"] = "Disallow",
                ["commercialUssageName"] = "Allow", ["otherPermissionUrl"] = "", ["licenseName"] = "Other",
                ["otherLicenseUrl"] = "https://hub.vroid.com/license?allowed_to_use_user=everyone&characterization_allowed_user=everyone&corporate_commercial_use=allow&credit=unnecessary&modification=allow&personal_commercial_use=profit&redistribution=allow&sexual_expression=disallow&version=1&violent_expression=disallow",
            },
            ["humanoid"] = new JsonObject { ["humanBones"] = bones },
            ["blendShapeMaster"] = new JsonObject { ["blendShapeGroups"] = groups },
            ["firstPerson"] = new JsonObject
            {
                ["firstPersonBone"] = HeadNode,
                ["firstPersonBoneOffset"] = new JsonObject { ["x"] = 0f, ["y"] = 0.06f, ["z"] = 0f },
                ["lookAtTypeName"] = "Bone",
                ["lookAtHorizontalInner"] = new JsonObject { ["curve"] = new JsonArray(0, 0, 0, 1, 1, 1, 1, 0), ["xRange"] = 90f, ["yRange"] = 8f },
                ["lookAtHorizontalOuter"] = new JsonObject { ["xRange"] = 90f, ["yRange"] = 12f },
                ["lookAtVerticalDown"] = new JsonObject { ["xRange"] = 90f, ["yRange"] = 10f },
                ["lookAtVerticalUp"] = new JsonObject { ["xRange"] = 90f, ["yRange"] = 10f },
            },
            ["secondaryAnimation"] = new JsonObject
            {
                ["boneGroups"] = new JsonArray(new JsonObject
                {
                    ["comment"] = "hair", ["stiffiness"] = 1f, ["gravityPower"] = 0.5f,
                    ["gravityDir"] = new JsonObject { ["x"] = 0f, ["y"] = -1f, ["z"] = 0f }, ["dragForce"] = 0.4f, ["center"] = -1,
                    ["hitRadius"] = 0.02f, ["bones"] = new JsonArray(Hair1), ["colliderGroups"] = new JsonArray(0),
                }),
                ["colliderGroups"] = new JsonArray(new JsonObject
                {
                    ["node"] = HeadNode,
                    ["colliders"] = new JsonArray(new JsonObject { ["offset"] = new JsonObject { ["x"] = 0f, ["y"] = 0.02f, ["z"] = 0.01f }, ["radius"] = 0.1f }),
                }),
            },
        };
        root["extensionsUsed"] = new JsonArray("VRM");
        root["extensions"] = new JsonObject { ["VRM"] = vrm };
    }

    private static IEnumerable<(string Bone, int Node)> Bones() => new (string, int)[]
    {
        ("hips", 1), ("spine", 2), ("chest", 3), ("neck", 4), ("head", 5), ("leftEye", 6), ("rightEye", 7),
        ("leftUpperArm", 11), ("leftLowerArm", 12), ("leftHand", 13), ("rightUpperArm", 14), ("rightLowerArm", 15), ("rightHand", 16),
        ("leftUpperLeg", 17), ("leftLowerLeg", 18), ("leftFoot", 19), ("rightUpperLeg", 20), ("rightLowerLeg", 21), ("rightFoot", 22),
    };

    // ---- geometry helpers ------------------------------------------------------------------------------------------------
    private static (List<Vector3>, List<Vector3>, List<uint>) Sphere(Vector3 c, float r, int stacks, int slices)
    {
        var p = new List<Vector3>(); var n = new List<Vector3>(); var idx = new List<uint>();
        for (int i = 0; i <= stacks; i++)
        {
            float phi = MathF.PI * i / stacks;
            for (int j = 0; j <= slices; j++)
            {
                float th = 2 * MathF.PI * j / slices;
                var d = new Vector3(MathF.Sin(phi) * MathF.Sin(th), MathF.Cos(phi), MathF.Sin(phi) * MathF.Cos(th));
                p.Add(c + d * r); n.Add(d);
            }
        }
        int row = slices + 1;
        for (int i = 0; i < stacks; i++)
            for (int j = 0; j < slices; j++)
            {
                uint a = (uint)(i * row + j), b = (uint)(a + row);
                idx.AddRange(new[] { a, b, a + 1, a + 1, b, b + 1 });
            }
        return (p, n, idx);
    }

    private static (List<Vector3>, List<Vector3>, List<uint>) BoxBetween(Vector3 a, Vector3 b, float r)
    {
        var min = Vector3.Min(a, b) - new Vector3(r, 0, r);
        var max = Vector3.Max(a, b) + new Vector3(r, 0, r);
        if (MathF.Abs(a.Y - b.Y) < 1e-4f) { min.Y -= r; max.Y += r; min.X = MathF.Min(a.X, b.X); max.X = MathF.Max(a.X, b.X); }
        var p = new List<Vector3>(); var n = new List<Vector3>(); var idx = new List<uint>();
        void Face(Vector3 normal, Vector3 c0, Vector3 c1, Vector3 c2, Vector3 c3)
        {
            uint s = (uint)p.Count;
            p.AddRange(new[] { c0, c1, c2, c3 }); n.AddRange(new[] { normal, normal, normal, normal });
            idx.AddRange(new[] { s, s + 1, s + 2, s, s + 2, s + 3 });
        }
        Vector3 V(float x, float y, float z) => new(x, y, z);
        Face(Vector3.UnitZ, V(min.X, min.Y, max.Z), V(max.X, min.Y, max.Z), V(max.X, max.Y, max.Z), V(min.X, max.Y, max.Z));
        Face(-Vector3.UnitZ, V(max.X, min.Y, min.Z), V(min.X, min.Y, min.Z), V(min.X, max.Y, min.Z), V(max.X, max.Y, min.Z));
        Face(Vector3.UnitX, V(max.X, min.Y, max.Z), V(max.X, min.Y, min.Z), V(max.X, max.Y, min.Z), V(max.X, max.Y, max.Z));
        Face(-Vector3.UnitX, V(min.X, min.Y, min.Z), V(min.X, min.Y, max.Z), V(min.X, max.Y, max.Z), V(min.X, max.Y, min.Z));
        Face(Vector3.UnitY, V(min.X, max.Y, max.Z), V(max.X, max.Y, max.Z), V(max.X, max.Y, min.Z), V(min.X, max.Y, min.Z));
        Face(-Vector3.UnitY, V(min.X, min.Y, min.Z), V(max.X, min.Y, min.Z), V(max.X, min.Y, max.Z), V(min.X, min.Y, max.Z));
        return (p, n, idx);
    }

    private static T Also<T>(this T value, Action<T> action) { action(value); return value; }

    private sealed class Writer
    {
        public readonly List<byte> Bin = new();
        public readonly List<JsonObject> Accessors = new();
        public readonly List<JsonObject> Views = new();

        private int View(byte[] data)
        {
            while (Bin.Count % 4 != 0) Bin.Add(0);
            int offset = Bin.Count;
            Bin.AddRange(data);
            Views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = offset, ["byteLength"] = data.Length });
            return Views.Count - 1;
        }

        private int Accessor(byte[] data, int componentType, string type, int count, JsonArray? min = null, JsonArray? max = null)
        {
            var a = new JsonObject { ["bufferView"] = View(data), ["componentType"] = componentType, ["count"] = count, ["type"] = type };
            if (min != null) { a["min"] = min; a["max"] = max; }
            Accessors.Add(a);
            return Accessors.Count - 1;
        }

        public int Vec3(IReadOnlyList<Vector3> v, bool withBounds = false)
        {
            var bytes = new byte[v.Count * 12];
            for (int i = 0; i < v.Count; i++)
            {
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12), v[i].X);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12 + 4), v[i].Y);
                BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 12 + 8), v[i].Z);
            }
            JsonArray? mn = null, mx = null;
            if (withBounds)
            {
                var finite = v.Where(x => float.IsFinite(x.X) && float.IsFinite(x.Y) && float.IsFinite(x.Z)).ToList();
                var lo = finite.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
                var hi = finite.Aggregate(new Vector3(float.MinValue), Vector3.Max);
                mn = new JsonArray(lo.X, lo.Y, lo.Z); mx = new JsonArray(hi.X, hi.Y, hi.Z);
            }
            return Accessor(bytes, 5126, "VEC3", v.Count, mn, mx);
        }

        public int Floats(float[] f, string type)
        {
            var bytes = new byte[f.Length * 4];
            for (int i = 0; i < f.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * 4), f[i]);
            int comps = type switch { "VEC4" => 4, "MAT4" => 16, "VEC3" => 3, _ => 1 };
            return Accessor(bytes, 5126, type, f.Length / comps);
        }

        public int Joints(ushort[] j)
        {
            var bytes = new byte[j.Length * 2];
            for (int i = 0; i < j.Length; i++) BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(i * 2), j[i]);
            return Accessor(bytes, 5123, "VEC4", j.Length / 4);
        }

        public int Indices(IReadOnlyList<uint> idx)
        {
            var bytes = new byte[idx.Count * 4];
            for (int i = 0; i < idx.Count; i++) BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4), idx[i]);
            return Accessor(bytes, 5125, "SCALAR", idx.Count);
        }

        public byte[] ToGlb(JsonObject root)
        {
            while (Bin.Count % 4 != 0) Bin.Add(0);
            root["buffers"] = new JsonArray(new JsonObject { ["byteLength"] = Bin.Count });
            var json = Encoding.UTF8.GetBytes(root.ToJsonString(new JsonSerializerOptions { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping }));
            int jsonPad = (4 - json.Length % 4) % 4;
            int total = 12 + 8 + json.Length + jsonPad + 8 + Bin.Count;
            var glb = new byte[total];
            var s = glb.AsSpan();
            BinaryPrimitives.WriteUInt32LittleEndian(s, 0x46546C67);
            BinaryPrimitives.WriteUInt32LittleEndian(s[4..], 2);
            BinaryPrimitives.WriteUInt32LittleEndian(s[8..], (uint)total);
            BinaryPrimitives.WriteUInt32LittleEndian(s[12..], (uint)(json.Length + jsonPad));
            BinaryPrimitives.WriteUInt32LittleEndian(s[16..], 0x4E4F534A);
            json.CopyTo(s[20..]);
            for (int i = 0; i < jsonPad; i++) s[20 + json.Length + i] = (byte)' ';
            int binHeader = 20 + json.Length + jsonPad;
            BinaryPrimitives.WriteUInt32LittleEndian(s[binHeader..], (uint)Bin.Count);
            BinaryPrimitives.WriteUInt32LittleEndian(s[(binHeader + 4)..], 0x004E4942);
            Bin.ToArray().CopyTo(s[(binHeader + 8)..]);
            return glb;
        }
    }

    /// <summary>Writes the GLB to a unique temp file (caller deletes) and returns its path.</summary>
    public static string WriteTemp(byte[] glb, string extension = ".vrm")
    {
        string path = Path.Combine(Path.GetTempPath(), "vaani-vrm-" + Guid.NewGuid().ToString("N") + extension);
        File.WriteAllBytes(path, glb);
        return path;
    }
}
