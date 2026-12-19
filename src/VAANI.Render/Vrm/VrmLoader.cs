using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Render.Model;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

namespace VAANI.Render.Vrm;

/// <summary>
/// Loads VRM 1.0 (VRMC_vrm, VRMC_springBone, VRMC_node_constraint) and VRM 0.x (VRM extension: meta, humanoid,
/// blendShapeMaster, firstPerson lookAt, secondaryAnimation) GLB files into an immutable <see cref="VrmModel"/>.
/// <para>Pipeline: (1) GLB container check, (2) JSON chunk parsed with System.Text.Json (depth-capped) and pre-scanned for
/// counts, cycles and limits BEFORE any big allocation, (3) geometry through SharpGLTF 1.0.7 (ParseGLB, TryFix validation),
/// (4) VRM extensions parsed from the same JSON (SharpGLTF keeps unknown extensions internal, see
/// docs/AVATAR_FACE_RESEARCH.md section 4: we read the JSON chunk ourselves, research option (b)).</para>
/// <para>Every failure is a typed <see cref="VrmLoadError"/>; <see cref="Load"/> never throws for file content.</para>
/// </summary>
public static class VrmLoader
{
    private const uint GlbMagic = 0x46546C67;   // "glTF"
    private const uint ChunkJson = 0x4E4F534A;  // "JSON"
    private const float Vrm0VirtualTail = 0.07f;

    /// <summary>Cheap check: GLB whose JSON chunk declares a VRMC_vrm or VRM root extension. Never throws.</summary>
    public static bool IsVrmFile(string path)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(path) || !File.Exists(path)) return false;
            using var fs = File.OpenRead(path);
            Span<byte> head = stackalloc byte[20];
            if (fs.Read(head) != 20) return false;
            if (BinaryPrimitives.ReadUInt32LittleEndian(head) != GlbMagic) return false;
            uint jsonLen = BinaryPrimitives.ReadUInt32LittleEndian(head[12..]);
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(head[16..]);
            if (type != ChunkJson || jsonLen > VrmLoadLimits.Default.MaxJsonBytes || jsonLen > fs.Length - 20) return false;
            var json = new byte[jsonLen];
            fs.ReadExactly(json);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { MaxDepth = VrmLoadLimits.Default.MaxJsonDepth });
            return VrmJson.TryObj(doc.RootElement, "extensions", out var ext)
                   && (VrmJson.TryObj(ext, "VRMC_vrm", out _) || VrmJson.TryObj(ext, "VRM", out _));
        }
        catch (Exception)
        {
            return false;
        }
    }

    public static VrmLoadResult Load(string path, VrmLoadLimits? limits = null)
    {
        try
        {
            return VrmLoadResult.Ok(LoadOrThrow(path, limits));
        }
        catch (VrmLoadException ex)
        {
            return VrmLoadResult.Fail(ex.Error, ex.Reason);
        }
    }

    public static VrmModel LoadOrThrow(string path, VrmLoadLimits? limits = null)
    {
        limits ??= VrmLoadLimits.Default;
        if (string.IsNullOrWhiteSpace(path)) throw new VrmLoadException(VrmLoadError.FileNotFound, "path is empty");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) { throw new VrmLoadException(VrmLoadError.FileNotFound, $"invalid path '{path}'", ex); }
        FileInfo fi = new(full);
        if (!fi.Exists) throw new VrmLoadException(VrmLoadError.FileNotFound, $"file not found: {full}");
        if (fi.Length > limits.MaxFileBytes)
            throw new VrmLoadException(VrmLoadError.FileTooLarge, $"{fi.Length} bytes, limit {limits.MaxFileBytes}");
        byte[] bytes;
        try { bytes = File.ReadAllBytes(full); }
        catch (Exception ex) { throw new VrmLoadException(VrmLoadError.FileNotFound, $"cannot read {full}: {ex.Message}", ex); }
        return LoadFromBytes(bytes, full, limits);
    }

    /// <summary>Loads from GLB bytes (tests use this for in-memory corpora). <paramref name="sourceName"/> is reported as SourcePath.</summary>
    public static VrmLoadResult LoadBytes(byte[] bytes, string sourceName, VrmLoadLimits? limits = null)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        try { return VrmLoadResult.Ok(LoadFromBytes(bytes, sourceName, limits ?? VrmLoadLimits.Default)); }
        catch (VrmLoadException ex) { return VrmLoadResult.Fail(ex.Error, ex.Reason); }
    }

    private static VrmModel LoadFromBytes(byte[] bytes, string sourceName, VrmLoadLimits limits)
    {
        if (bytes.LongLength > limits.MaxFileBytes)
            throw new VrmLoadException(VrmLoadError.FileTooLarge, $"{bytes.LongLength} bytes, limit {limits.MaxFileBytes}");
        var jsonBytes = CheckContainer(bytes, limits);

        JsonDocument doc;
        try { doc = JsonDocument.Parse(jsonBytes, new JsonDocumentOptions { MaxDepth = limits.MaxJsonDepth }); }
        catch (Exception ex) { throw new VrmLoadException(VrmLoadError.InvalidJson, ex.Message, ex); }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) throw new VrmLoadException(VrmLoadError.InvalidJson, "glTF JSON root is not an object");
            VrmSpecVersion spec;
            JsonElement vrmExt;
            if (VrmJson.TryObj(root, "extensions", out var ext) && VrmJson.TryObj(ext, "VRMC_vrm", out vrmExt))
            {
                string? sv = VrmJson.Str(vrmExt, "specVersion");
                if (sv != "1.0") throw new VrmLoadException(VrmLoadError.UnsupportedVrmVersion, $"VRMC_vrm specVersion '{sv ?? "(missing)"}', only 1.0 is supported");
                spec = VrmSpecVersion.Vrm1;
            }
            else if (VrmJson.TryObj(root, "extensions", out ext) && VrmJson.TryObj(ext, "VRM", out vrmExt))
            {
                spec = VrmSpecVersion.Vrm0;
            }
            else
            {
                throw new VrmLoadException(VrmLoadError.NotVrm, "glTF has neither a VRMC_vrm (VRM 1.0) nor a VRM (VRM 0.x) extension");
            }

            int[] parents = PreScan(root, limits);

            ModelRoot model;
            try
            {
                var settings = new ReadSettings { Validation = ValidationMode.TryFix };
                model = ModelRoot.ParseGLB(new ArraySegment<byte>(bytes), settings);
            }
            catch (Exception ex)
            {
                throw new VrmLoadException(VrmLoadError.Malformed, $"glTF parse/validation failed: {ex.Message}", ex);
            }

            try
            {
                return Build(model, root, vrmExt, spec, parents, bytes, sourceName, limits);
            }
            catch (VrmLoadException) { throw; }
            catch (Exception ex)
            {
                throw new VrmLoadException(VrmLoadError.Malformed, $"invalid glTF content: {ex.Message}", ex);
            }
        }
    }

    private static ReadOnlyMemory<byte> CheckContainer(byte[] b, VrmLoadLimits limits)
    {
        if (b.Length < 4 || BinaryPrimitives.ReadUInt32LittleEndian(b) != GlbMagic)
            throw new VrmLoadException(VrmLoadError.NotGlb, b.Length == 0 ? "file is empty" : "not a GLB container (magic 'glTF' missing)");
        if (b.Length < 20) throw new VrmLoadException(VrmLoadError.Truncated, $"GLB has {b.Length} bytes, header + first chunk header need 20");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
        if (version != 2) throw new VrmLoadException(VrmLoadError.NotGlb, $"GLB version {version}, only 2 is supported");
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
        if (declared != (uint)b.Length)
            throw new VrmLoadException(VrmLoadError.Truncated, $"GLB header declares {declared} bytes but the data has {b.Length}");
        long pos = 12;
        int chunk = 0;
        ReadOnlyMemory<byte> json = default;
        while (pos < b.Length)
        {
            if (pos + 8 > b.Length) throw new VrmLoadException(VrmLoadError.Truncated, $"GLB chunk {chunk} header truncated at offset {pos}");
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
            if (pos + 8 + len > b.Length) throw new VrmLoadException(VrmLoadError.Truncated, $"GLB chunk {chunk} declares {len} bytes past the end");
            if (chunk == 0)
            {
                if (type != ChunkJson) throw new VrmLoadException(VrmLoadError.NotGlb, "GLB first chunk is not JSON");
                if (len > limits.MaxJsonBytes) throw new VrmLoadException(VrmLoadError.FileTooLarge, $"JSON chunk {len} bytes, limit {limits.MaxJsonBytes}");
                json = new ReadOnlyMemory<byte>(b, (int)pos + 8, (int)len);
            }
            pos += 8 + len;
            chunk++;
        }
        return json;
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // Pre-scan: counts, limits and node hierarchy from the raw JSON, before SharpGLTF allocates anything big.
    // ------------------------------------------------------------------------------------------------------------------------
    private static int[] PreScan(JsonElement root, VrmLoadLimits limits)
    {
        int nodeCount = VrmJson.ArrLen(root, "nodes");
        Limit(nodeCount, limits.MaxNodes, "nodes");
        var parents = new int[nodeCount];
        Array.Fill(parents, -1);
        if (VrmJson.TryArr(root, "nodes", out var nodes))
        {
            int i = 0;
            foreach (var n in nodes.EnumerateArray())
            {
                if (VrmJson.TryArr(n, "children", out var ch))
                {
                    foreach (var c in ch.EnumerateArray())
                    {
                        if (c.ValueKind != JsonValueKind.Number || !c.TryGetInt32(out int ci) || ci < 0 || ci >= nodeCount)
                            throw new VrmLoadException(VrmLoadError.Malformed, $"node {i} has an invalid child index {c.GetRawText()}");
                        if (ci == i) throw new VrmLoadException(VrmLoadError.CyclicNodeHierarchy, $"node {i} lists itself as a child");
                        if (parents[ci] >= 0) throw new VrmLoadException(VrmLoadError.CyclicNodeHierarchy, $"node {ci} has two parents ({parents[ci]} and {i})");
                        parents[ci] = i;
                    }
                }
                i++;
            }
        }
        for (int i = 0; i < nodeCount; i++)
        {
            int p = parents[i], steps = 0;
            while (p >= 0)
            {
                if (++steps > nodeCount) throw new VrmLoadException(VrmLoadError.CyclicNodeHierarchy, $"node {i} is part of a parent cycle");
                p = parents[p];
            }
        }

        int accessorCount = VrmJson.ArrLen(root, "accessors");
        long AccessorElements(JsonElement idx, string what)
        {
            if (idx.ValueKind != JsonValueKind.Number || !idx.TryGetInt32(out int a) || a < 0 || a >= accessorCount)
                throw new VrmLoadException(VrmLoadError.Malformed, $"{what} references invalid accessor {idx.GetRawText()}");
            var acc = root.GetProperty("accessors")[a];
            if (!acc.TryGetProperty("count", out var c) || !c.TryGetInt64(out long n) || n < 0)
                throw new VrmLoadException(VrmLoadError.Malformed, $"accessor {a} has an invalid count");
            return n;
        }

        int meshCount = VrmJson.ArrLen(root, "meshes");
        Limit(meshCount, limits.MaxMeshes, "meshes");
        long verts = 0, indices = 0, morphBytes = 0;
        int prims = 0;
        if (VrmJson.TryArr(root, "meshes", out var meshes))
        {
            int mi = 0;
            foreach (var m in meshes.EnumerateArray())
            {
                if (VrmJson.TryArr(m, "primitives", out var ps))
                {
                    foreach (var p in ps.EnumerateArray())
                    {
                        prims++;
                        Limit(prims, limits.MaxPrimitives, "primitives");
                        long vc = 0;
                        if (VrmJson.TryObj(p, "attributes", out var attrs) && attrs.TryGetProperty("POSITION", out var pa))
                            vc = AccessorElements(pa, $"mesh {mi} POSITION");
                        verts += vc;
                        if (verts > limits.MaxTotalVertices) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"more than {limits.MaxTotalVertices} vertices");
                        if (p.TryGetProperty("indices", out var ia))
                        {
                            indices += AccessorElements(ia, $"mesh {mi} indices");
                            if (indices > limits.MaxTotalIndices) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"more than {limits.MaxTotalIndices} indices");
                        }
                        int targets = VrmJson.ArrLen(p, "targets");
                        if (targets > limits.MaxMorphTargetsPerMesh)
                            throw new VrmLoadException(VrmLoadError.LimitExceeded, $"mesh {mi} has {targets} morph targets, limit {limits.MaxMorphTargetsPerMesh}");
                        morphBytes += targets * vc * 24L;
                        if (morphBytes > limits.MaxMorphDeltaBytes)
                            throw new VrmLoadException(VrmLoadError.LimitExceeded, $"morph delta memory exceeds {limits.MaxMorphDeltaBytes} bytes");
                    }
                }
                mi++;
            }
        }

        int skinCount = VrmJson.ArrLen(root, "skins");
        Limit(skinCount, limits.MaxSkins, "skins");
        if (VrmJson.TryArr(root, "skins", out var skins))
        {
            int si = 0;
            foreach (var s in skins.EnumerateArray())
            {
                int jc = VrmJson.ArrLen(s, "joints");
                if (jc > limits.MaxJointsPerSkin)
                    throw new VrmLoadException(VrmLoadError.LimitExceeded, $"skin {si} has {jc} joints, limit {limits.MaxJointsPerSkin}");
                si++;
            }
        }
        Limit(VrmJson.ArrLen(root, "materials"), limits.MaxMaterials, "materials");
        return parents;
    }

    private static void Limit(long value, long max, string what)
    {
        if (value > max) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{value} {what}, limit {max}");
    }

    // ------------------------------------------------------------------------------------------------------------------------
    // Build
    // ------------------------------------------------------------------------------------------------------------------------
    private static VrmModel Build(ModelRoot gltf, JsonElement json, JsonElement vrmExt, VrmSpecVersion spec, int[] parents,
        byte[] bytes, string sourceName, VrmLoadLimits limits)
    {
        var notes = new List<string>();
        var logicalNodes = gltf.LogicalNodes;
        int nodeCount = logicalNodes.Count;
        if (nodeCount != parents.Length) throw new VrmLoadException(VrmLoadError.Malformed, "node count differs between JSON and parser");

        // ---- nodes ----
        var nodes = new SkeletonNode[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            Node n = logicalNodes[i];
            var lt = n.LocalTransform;
            Vector3 t, s; Quaternion r;
            if (lt.IsSRT) { t = lt.Translation; r = lt.Rotation; s = lt.Scale; }
            else if (!lt.TryDecompose(out s, out r, out t))
                throw new VrmLoadException(VrmLoadError.Malformed, $"node {i} has a matrix that cannot be decomposed into TRS");
            if (!Finite(t) || !Finite(s) || !float.IsFinite(r.X) || !float.IsFinite(r.Y) || !float.IsFinite(r.Z) || !float.IsFinite(r.W) || r.LengthSquared() < 1e-12f)
                throw new VrmLoadException(VrmLoadError.Malformed, $"node {i} '{n.Name}' has a non-finite or zero transform");
            int p = n.VisualParent?.LogicalIndex ?? -1;
            nodes[i] = new SkeletonNode(i, n.Name ?? string.Empty, p, new NodeTransform(t, Quaternion.Normalize(r), s));
        }
        var (order, subtreeEnd) = BuildDfsOrder(nodes);

        var restWorld = new Matrix4x4[nodeCount];
        foreach (int i in order)
        {
            var local = nodes[i].LocalRest.ToMatrix();
            int p = nodes[i].ParentIndex;
            restWorld[i] = p < 0 ? local : local * restWorld[p];
        }

        // ---- meshes ----
        var meshInfos = new VrmMeshInfo[gltf.LogicalMeshes.Count];
        for (int m = 0; m < meshInfos.Length; m++)
        {
            var mesh = gltf.LogicalMeshes[m];
            int targets = mesh.Primitives.Count > 0 ? mesh.Primitives[0].MorphTargetsCount : 0;
            foreach (var prim in mesh.Primitives)
                if (prim.MorphTargetsCount != targets)
                    throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"mesh {m} primitives have different morph target counts (glTF requires the same)");
            meshInfos[m] = new VrmMeshInfo(m, mesh.Name ?? $"mesh_{m}", ReadTargetNames(mesh, json, m, targets));
        }

        // ---- materials ----
        var materials = ReadMaterials(json, spec, vrmExt);

        // ---- skins + primitives ----
        var skins = new List<VrmSkin>();
        var gltfSkinToVrm = new Dictionary<int, int>();
        var rigidSkinOfNode = new Dictionary<int, int>();
        var rawPrims = new List<(VrmPrimitive Prim, int[] JointNodes)>();
        foreach (Node node in logicalNodes)
        {
            if (node.Mesh == null) continue;
            Mesh mesh = node.Mesh;
            int skinIndex;
            bool skinned = node.Skin != null;
            Matrix4x4 bake = Matrix4x4.Identity;
            if (skinned)
            {
                int gi = node.Skin!.LogicalIndex;
                if (!gltfSkinToVrm.TryGetValue(gi, out skinIndex))
                {
                    skinIndex = skins.Count;
                    skins.Add(ReadSkin(node.Skin, gi, nodeCount, limits));
                    gltfSkinToVrm[gi] = skinIndex;
                }
            }
            else
            {
                if (!rigidSkinOfNode.TryGetValue(node.LogicalIndex, out skinIndex))
                {
                    if (!Matrix4x4.Invert(restWorld[node.LogicalIndex], out var inv))
                        throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"rest world matrix of mesh node {node.LogicalIndex} is singular");
                    skinIndex = skins.Count;
                    skins.Add(new VrmSkin(new[] { node.LogicalIndex }, new[] { inv }, true));
                    rigidSkinOfNode[node.LogicalIndex] = skinIndex;
                }
                bake = restWorld[node.LogicalIndex];
            }
            int jointCount = skins[skinIndex].JointNodes.Length;
            foreach (MeshPrimitive prim in mesh.Primitives)
            {
                var p = ReadPrimitive(prim, node, mesh, skinned, jointCount, bake, skinIndex);
                rawPrims.Add((p, skins[skinIndex].JointNodes));
            }
        }
        if (rawPrims.Count == 0) throw new VrmLoadException(VrmLoadError.InvalidGeometry, "no node instantiates a mesh: nothing to draw");

        // ---- VRM extensions ----
        VrmMeta meta;
        VrmHumanoid humanoid;
        ExpressionSet expressions;
        VrmLookAt lookAt;
        VrmSpringBoneData springs;
        IReadOnlyList<VrmNodeConstraint> constraints;
        Quaternion fileToScene = spec == VrmSpecVersion.Vrm0 ? Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI) : Quaternion.Identity;
        if (spec == VrmSpecVersion.Vrm1)
        {
            meta = Vrm1Parser.ReadMeta(vrmExt);
            humanoid = Vrm1Parser.ReadHumanoid(vrmExt, nodeCount);
            expressions = Vrm1Parser.ReadExpressions(vrmExt, logicalNodes, meshInfos, limits, notes);
            lookAt = Vrm1Parser.ReadLookAt(vrmExt);
            springs = Vrm1Parser.ReadSpringBones(json, nodes, limits);
            constraints = Vrm1Parser.ReadConstraints(json, nodeCount);
        }
        else
        {
            meta = Vrm0Parser.ReadMeta(vrmExt);
            humanoid = Vrm0Parser.ReadHumanoid(vrmExt, nodeCount);
            expressions = Vrm0Parser.ReadExpressions(vrmExt, meshInfos, limits, notes);
            lookAt = Vrm0Parser.ReadLookAt(vrmExt, notes);
            springs = Vrm0Parser.ReadSpringBones(vrmExt, nodes, order, subtreeEnd, fileToScene, limits);
            constraints = Array.Empty<VrmNodeConstraint>();
            notes.Add(VrmSpringBoneData.Vrm0ConversionNote);
        }
        if (!humanoid.Has(VrmHumanBone.Hips) || !humanoid.Has(VrmHumanBone.Head))
            throw new VrmLoadException(VrmLoadError.InvalidHumanoid, "humanoid must map at least hips and head");
        var missingRequired = RequiredBones.Where(b => !humanoid.Has(b)).ToArray();
        if (missingRequired.Length > 0) notes.Add("humanoid: VRM-required bones missing (loaded anyway): " + string.Join(", ", missingRequired));

        // ---- tags ----
        var headSubtree = SubtreeMask(nodes, order, subtreeEnd, humanoid.NodeOf(VrmHumanBone.Head));
        var faceMeshes = new HashSet<int>();
        foreach (var e in expressions.All)
            if (e.Preset is ExpressionPreset.Blink or ExpressionPreset.BlinkLeft or ExpressionPreset.BlinkRight or ExpressionPreset.Aa)
                foreach (var b in e.MorphTargetBinds) faceMeshes.Add(b.MeshIndex);
        var prims = new VrmPrimitive[rawPrims.Count];
        for (int i = 0; i < prims.Length; i++)
        {
            var (p, jointNodes) = rawPrims[i];
            var mat = p.MaterialIndex >= 0 && p.MaterialIndex < materials.Count ? materials[p.MaterialIndex] : null;
            float headFraction = HeadFraction(p, jointNodes, headSubtree);
            var tag = VrmMaterialTagger.Tag(mat?.Name, meshInfos[p.MeshIndex].Name, headFraction, faceMeshes.Contains(p.MeshIndex));
            prims[i] = p with { Tag = tag };
            notes.Add($"draw {i}: mesh '{meshInfos[p.MeshIndex].Name}' material '{mat?.Name ?? "(none)"}' -> {tag} (head-skinned {headFraction:P0})");
        }

        // ---- bounds (scene space) ----
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        int vertexTotal = 0, triTotal = 0, maxTargets = 0; long morphBytes = 0;
        foreach (var p in prims)
        {
            vertexTotal += p.Vertices.Length;
            triTotal += p.Indices.Length / 3;
            maxTargets = Math.Max(maxTargets, p.MorphTargetCount);
            morphBytes += (long)p.MorphTargetCount * p.Vertices.Length * 24;
            var skin = skins[p.SkinIndex];
            foreach (ref readonly var v in p.Vertices.AsSpan())
            {
                Vector3 w = Vector3.Zero;
                Accum(ref w, v.Position, v.Weights.X, v.Joint0, skin, restWorld);
                Accum(ref w, v.Position, v.Weights.Y, v.Joint1, skin, restWorld);
                Accum(ref w, v.Position, v.Weights.Z, v.Joint2, skin, restWorld);
                Accum(ref w, v.Position, v.Weights.W, v.Joint3, skin, restWorld);
                w = Vector3.Transform(w, fileToScene);
                min = Vector3.Min(min, w); max = Vector3.Max(max, w);
            }
        }

        int expressionMaterialBinds = expressions.All.Sum(e => e.MaterialColorBindCount + e.TextureTransformBindCount);
        if (expressionMaterialBinds > 0)
            notes.Add($"expressions: {expressionMaterialBinds} material colour / texture transform binds parsed but NOT applied (hologram ignores model textures)");
        if (constraints.Count > 0) notes.Add($"node constraints: {constraints.Count} parsed (applied only if a constraint solver is attached)");
        if (expressions.MissingPresets.Count > 0) notes.Add("expressions missing: " + string.Join(", ", expressions.MissingPresets.Select(ExpressionSet.NameOf)));

        var counts = new VrmModelCounts(bytes.LongLength, nodeCount, meshInfos.Length, prims.Length,
            skins.Count(s => !s.IsRigidAttachment), skins.Count == 0 ? 0 : skins.Max(s => s.JointNodes.Length), materials.Count,
            gltf.LogicalTextures.Count, vertexTotal, triTotal, maxTargets, morphBytes, expressions.Count,
            springs.Springs.Sum(s => s.Joints.Count), springs.Colliders.Count, constraints.Count);

        return new VrmModel
        {
            SourcePath = sourceName,
            Sha256 = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),
            Spec = spec,
            Meta = meta,
            Humanoid = humanoid,
            Expressions = expressions,
            LookAt = lookAt,
            SpringBones = springs,
            NodeConstraints = constraints,
            Nodes = nodes,
            TopologicalOrder = order,
            SubtreeEnd = subtreeEnd,
            Meshes = meshInfos,
            Skins = skins,
            Primitives = prims,
            Materials = materials,
            Counts = counts,
            FileToScene = fileToScene,
            RestBoundsMin = vertexTotal > 0 ? min : Vector3.Zero,
            RestBoundsMax = vertexTotal > 0 ? max : Vector3.Zero,
            Notes = notes,
        };
    }

    private static readonly VrmHumanBone[] RequiredBones =
    {
        VrmHumanBone.Hips, VrmHumanBone.Spine, VrmHumanBone.Head,
        VrmHumanBone.LeftUpperLeg, VrmHumanBone.LeftLowerLeg, VrmHumanBone.LeftFoot,
        VrmHumanBone.RightUpperLeg, VrmHumanBone.RightLowerLeg, VrmHumanBone.RightFoot,
        VrmHumanBone.LeftUpperArm, VrmHumanBone.LeftLowerArm, VrmHumanBone.LeftHand,
        VrmHumanBone.RightUpperArm, VrmHumanBone.RightLowerArm, VrmHumanBone.RightHand,
    };

    private static void Accum(ref Vector3 acc, Vector3 p, float w, uint joint, VrmSkin skin, Matrix4x4[] restWorld)
    {
        if (w == 0f) return;
        acc += w * Vector3.Transform(p, skin.InverseBindMatrices[joint] * restWorld[skin.JointNodes[joint]]);
    }

    internal static (int[] Order, int[] SubtreeEnd) BuildDfsOrder(IReadOnlyList<SkeletonNode> nodes)
    {
        int n = nodes.Count;
        var children = new List<int>[n];
        for (int i = 0; i < n; i++) children[i] = new List<int>();
        var roots = new List<int>();
        for (int i = 0; i < n; i++)
        {
            if (nodes[i].ParentIndex < 0) roots.Add(i);
            else children[nodes[i].ParentIndex].Add(i);
        }
        var order = new int[n];
        var end = new int[n];
        int k = 0;
        var stack = new Stack<(int Node, int Pos, bool Exit)>();
        for (int r = roots.Count - 1; r >= 0; r--) stack.Push((roots[r], -1, false));
        while (stack.Count > 0)
        {
            var (node, pos, exit) = stack.Pop();
            if (exit) { end[pos] = k; continue; }
            int my = k;
            order[k++] = node;
            stack.Push((node, my, true));
            var ch = children[node];
            for (int c = ch.Count - 1; c >= 0; c--) stack.Push((ch[c], -1, false));
        }
        if (k != n) throw new VrmLoadException(VrmLoadError.CyclicNodeHierarchy, $"only {k} of {n} nodes reachable from roots");
        return (order, end);
    }

    private static bool[] SubtreeMask(IReadOnlyList<SkeletonNode> nodes, int[] order, int[] subtreeEnd, int rootNode)
    {
        var mask = new bool[nodes.Count];
        if (rootNode < 0) return mask;
        int pos = Array.IndexOf(order, rootNode);
        for (int k = pos; k < subtreeEnd[pos]; k++) mask[order[k]] = true;
        return mask;
    }

    private static float HeadFraction(VrmPrimitive p, int[] jointNodes, bool[] headSubtree)
    {
        if (p.Vertices.Length == 0) return 0f;
        int inHead = 0;
        foreach (ref readonly var v in p.Vertices.AsSpan())
        {
            uint slot = v.Joint0; float w = v.Weights.X;
            if (v.Weights.Y > w) { w = v.Weights.Y; slot = v.Joint1; }
            if (v.Weights.Z > w) { w = v.Weights.Z; slot = v.Joint2; }
            if (v.Weights.W > w) { slot = v.Joint3; }
            if (headSubtree[jointNodes[slot]]) inHead++;
        }
        return (float)inHead / p.Vertices.Length;
    }

    private static VrmSkin ReadSkin(Skin skin, int index, int nodeCount, VrmLoadLimits limits)
    {
        int jc = skin.JointsCount;
        if (jc == 0) throw new VrmLoadException(VrmLoadError.InvalidSkin, $"skin {index} has no joints");
        if (jc > limits.MaxJointsPerSkin) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"skin {index} has {jc} joints, limit {limits.MaxJointsPerSkin}");
        var joints = new int[jc];
        var ibms = new Matrix4x4[jc];
        for (int j = 0; j < jc; j++)
        {
            var (jn, ibm) = skin.GetJoint(j);
            joints[j] = jn.LogicalIndex;
            if (!Finite(ibm)) throw new VrmLoadException(VrmLoadError.InvalidSkin, $"skin {index} joint {j} inverse bind matrix is not finite");
            ibms[j] = ibm;
        }
        return new VrmSkin(joints, ibms, false);
    }

    private static IReadOnlyList<string> ReadTargetNames(Mesh mesh, JsonElement json, int meshIndex, int targets)
    {
        string[]? names = null;
        if (mesh.Extras is JsonObject obj && obj.TryGetPropertyValue("targetNames", out var tn) && tn is JsonArray arr)
            names = arr.Select(x => x is JsonValue v && v.TryGetValue(out string? s) ? s ?? string.Empty : string.Empty).ToArray();
        // UniVRM 0.x writes targetNames on each primitive's extras.
        if (names == null && VrmJson.TryArr(json, "meshes", out var meshes) && meshIndex < meshes.GetArrayLength()
            && VrmJson.TryArr(meshes[meshIndex], "primitives", out var ps) && ps.GetArrayLength() > 0
            && VrmJson.TryObj(ps[0], "extras", out var ex) && VrmJson.TryArr(ex, "targetNames", out var pn))
            names = pn.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() ?? string.Empty : string.Empty).ToArray();
        var result = new string[targets];
        for (int t = 0; t < targets; t++)
            result[t] = names != null && t < names.Length && names[t].Length > 0 ? names[t] : $"morph_{t}";
        return result;
    }

    private static List<VrmMaterial> ReadMaterials(JsonElement json, VrmSpecVersion spec, JsonElement vrmExt)
    {
        var list = new List<VrmMaterial>();
        var mtoon0 = new HashSet<string>(StringComparer.Ordinal);
        if (spec == VrmSpecVersion.Vrm0 && VrmJson.TryArr(vrmExt, "materialProperties", out var mp))
            foreach (var m in mp.EnumerateArray())
                if ((VrmJson.Str(m, "shader") ?? string.Empty).Contains("MToon", StringComparison.OrdinalIgnoreCase) && VrmJson.Str(m, "name") is { } nm)
                    mtoon0.Add(nm);
        if (!VrmJson.TryArr(json, "materials", out var mats)) return list;
        int i = 0;
        foreach (var m in mats.EnumerateArray())
        {
            string name = VrmJson.Str(m, "name") ?? $"material_{i}";
            Vector4 baseColor = Vector4.One;
            if (VrmJson.TryObj(m, "pbrMetallicRoughness", out var pbr) && VrmJson.TryArr(pbr, "baseColorFactor", out var bc) && bc.GetArrayLength() == 4)
                baseColor = new Vector4(F(bc[0], 1), F(bc[1], 1), F(bc[2], 1), F(bc[3], 1));
            Vector3 emissive = Vector3.Zero;
            if (VrmJson.TryArr(m, "emissiveFactor", out var ef) && ef.GetArrayLength() == 3)
                emissive = new Vector3(F(ef[0], 0), F(ef[1], 0), F(ef[2], 0));
            bool isMToon = (VrmJson.TryObj(m, "extensions", out var mx) && VrmJson.TryObj(mx, "VRMC_materials_mtoon", out _)) || mtoon0.Contains(name);
            list.Add(new VrmMaterial(i, name, baseColor, emissive, VrmJson.Str(m, "alphaMode") ?? "OPAQUE", VrmJson.Bool(m, "doubleSided") ?? false, isMToon));
            i++;
        }
        return list;
    }

    private static float F(JsonElement e, float fallback) =>
        e.ValueKind == JsonValueKind.Number && e.TryGetDouble(out double d) && double.IsFinite(d) ? (float)d : fallback;

    private static VrmPrimitive ReadPrimitive(MeshPrimitive prim, Node node, Mesh mesh, bool skinned, int jointCount, Matrix4x4 bake, int skinIndex)
    {
        string where = $"mesh {mesh.LogicalIndex} '{mesh.Name}' primitive {prim.LogicalIndex}";
        var mode = prim.DrawPrimitiveType;
        if (mode != PrimitiveType.TRIANGLES && mode != PrimitiveType.TRIANGLE_STRIP && mode != PrimitiveType.TRIANGLE_FAN)
            throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} has mode {mode}; only triangles are supported");
        Accessor? posAcc = prim.GetVertexAccessor("POSITION");
        if (posAcc == null) throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} has no POSITION");
        var positions = posAcc.AsVector3Array();
        int vc = positions.Count;
        Accessor? nrmAcc = prim.GetVertexAccessor("NORMAL");
        Accessor? uvAcc = prim.GetVertexAccessor("TEXCOORD_0");
        CheckCount(nrmAcc, vc, "NORMAL", where);
        CheckCount(uvAcc, vc, "TEXCOORD_0", where);
        var normals = nrmAcc?.AsVector3Array();
        var uvs = uvAcc?.AsVector2Array();

        var tri = new List<uint>(Math.Max(3, prim.IndexAccessor?.Count ?? vc));
        foreach (var (a, b, c) in prim.GetTriangleIndices())
        {
            if ((uint)a >= (uint)vc || (uint)b >= (uint)vc || (uint)c >= (uint)vc)
                throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} index out of range ({a},{b},{c}) for {vc} vertices");
            tri.Add((uint)a); tri.Add((uint)b); tri.Add((uint)c);
        }
        if (tri.Count == 0) throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} has no triangles");
        var indices = tri.ToArray();

        var verts = new SkinnedVertex[vc];
        for (int i = 0; i < vc; i++)
        {
            var p = positions[i];
            if (!Finite(p)) throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} vertex {i} position is not finite");
            verts[i].Position = p;
            var n = normals != null ? normals[i] : Vector3.Zero;
            verts[i].Normal = Finite(n) ? n : Vector3.Zero;
            var uv = uvs != null ? uvs[i] : Vector2.Zero;
            verts[i].TexCoord = float.IsFinite(uv.X) && float.IsFinite(uv.Y) ? uv : Vector2.Zero;
        }
        if (normals == null) GenerateNormals(verts, indices);

        if (skinned) ReadSkinWeights(prim, verts, jointCount, where);
        else
        {
            for (int i = 0; i < vc; i++)
            {
                verts[i].Position = Vector3.Transform(verts[i].Position, bake);
                verts[i].Normal = SafeNormalize(Vector3.TransformNormal(verts[i].Normal, bake));
                verts[i].Joint0 = verts[i].Joint1 = verts[i].Joint2 = verts[i].Joint3 = 0;
                verts[i].Weights = new Vector4(1f, 0f, 0f, 0f);
            }
        }
        var morphs = ReadMorphs(prim, vc, skinned ? null : bake, where);
        (verts, morphs) = CompactToReferenced(verts, indices, morphs);
        return new VrmPrimitive(mesh.LogicalIndex, node.LogicalIndex, skinIndex, prim.Material?.LogicalIndex ?? -1, verts, indices, morphs, AvatarMaterialTag.Other);
    }

    /// <summary>
    /// Keeps only the vertices the primitive's triangles reference (UniVRM / VRoid exports let many primitives share one big vertex
    /// accessor; without this every primitive would carry, skin and morph the whole shared set). Rewrites <paramref name="indices"/>
    /// in place; order of the kept vertices is preserved.
    /// </summary>
    private static (SkinnedVertex[], MorphTargetSet?) CompactToReferenced(SkinnedVertex[] verts, uint[] indices, MorphTargetSet? morphs)
    {
        int vc = verts.Length;
        var remap = new int[vc];
        Array.Fill(remap, -1);
        foreach (uint i in indices) remap[i] = 0;
        int kept = 0;
        for (int v = 0; v < vc; v++) if (remap[v] == 0) remap[v] = kept++;
        if (kept == vc) return (verts, morphs);
        var nv = new SkinnedVertex[kept];
        for (int v = 0; v < vc; v++) if (remap[v] >= 0) nv[remap[v]] = verts[v];
        for (int k = 0; k < indices.Length; k++) indices[k] = (uint)remap[indices[k]];
        if (morphs == null) return (nv, null);
        int tc = morphs.Count;
        var pos = new Vector3[tc * kept];
        var nrm = new Vector3[tc * kept];
        for (int t = 0; t < tc; t++)
            for (int v = 0; v < vc; v++)
            {
                int r = remap[v];
                if (r < 0) continue;
                pos[t * kept + r] = morphs.PositionDeltas[t * vc + v];
                nrm[t * kept + r] = morphs.NormalDeltas[t * vc + v];
            }
        return (nv, new MorphTargetSet(morphs.Names, kept, pos, nrm));
    }

    private static void CheckCount(Accessor? acc, int vc, string name, string where)
    {
        if (acc != null && acc.Count != vc)
            throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} {name} has {acc.Count} elements, POSITION has {vc}");
    }

    private static void ReadSkinWeights(MeshPrimitive prim, SkinnedVertex[] verts, int jointCount, string where)
    {
        int vc = verts.Length;
        var jointSets = new List<SharpGLTF.Memory.IAccessorArray<Vector4>>();
        var weightSets = new List<SharpGLTF.Memory.IAccessorArray<Vector4>>();
        for (int set = 0; ; set++)
        {
            Accessor? ja = prim.GetVertexAccessor($"JOINTS_{set}");
            Accessor? wa = prim.GetVertexAccessor($"WEIGHTS_{set}");
            if (ja == null && wa == null) break;
            if (ja == null || wa == null) throw new VrmLoadException(VrmLoadError.InvalidSkin, $"{where} has JOINTS/WEIGHTS_{set} without its pair");
            CheckCount(ja, vc, $"JOINTS_{set}", where);
            CheckCount(wa, vc, $"WEIGHTS_{set}", where);
            jointSets.Add(ja.AsVector4Array());
            weightSets.Add(wa.AsVector4Array());
        }
        if (jointSets.Count == 0) throw new VrmLoadException(VrmLoadError.InvalidSkin, $"{where} is skinned but has no JOINTS_0/WEIGHTS_0");
        int maxInf = jointSets.Count * 4;
        Span<int> js = stackalloc int[maxInf];
        Span<float> ws = stackalloc float[maxInf];
        int zero = 0, firstZero = -1;
        for (int i = 0; i < vc; i++)
        {
            int n = 0; float total = 0f;
            for (int set = 0; set < jointSets.Count; set++)
            {
                Vector4 jv = jointSets[set][i], wv = weightSets[set][i];
                for (int c = 0; c < 4; c++)
                {
                    float w = c switch { 0 => wv.X, 1 => wv.Y, 2 => wv.Z, _ => wv.W };
                    if (!(w > 0f) || !float.IsFinite(w)) continue; // zero / negative / NaN / Inf carry no influence
                    float jf = c switch { 0 => jv.X, 1 => jv.Y, 2 => jv.Z, _ => jv.W };
                    int j = (int)jf;
                    if (j < 0 || j >= jointCount || j != jf)
                        throw new VrmLoadException(VrmLoadError.InvalidSkin, $"{where} vertex {i} references joint {jf}, skin has {jointCount}");
                    total += w;
                    int existing = -1;
                    for (int k = 0; k < n; k++) if (js[k] == j) { existing = k; break; }
                    if (existing >= 0) ws[existing] += w; else { js[n] = j; ws[n] = w; n++; }
                }
            }
            if (n == 0 || !(total > 0f)) { zero++; if (firstZero < 0) firstZero = i; continue; }
            for (int a = 1; a < n; a++)
            {
                float wa = ws[a]; int ja = js[a]; int b = a - 1;
                while (b >= 0 && ws[b] < wa) { ws[b + 1] = ws[b]; js[b + 1] = js[b]; b--; }
                ws[b + 1] = wa; js[b + 1] = ja;
            }
            int keep = Math.Min(4, n);
            float kept = 0f;
            for (int a = 0; a < keep; a++) kept += ws[a];
            verts[i].Joint0 = (uint)js[0];
            verts[i].Joint1 = keep > 1 ? (uint)js[1] : 0u;
            verts[i].Joint2 = keep > 2 ? (uint)js[2] : 0u;
            verts[i].Joint3 = keep > 3 ? (uint)js[3] : 0u;
            verts[i].Weights = new Vector4(ws[0] / kept, keep > 1 ? ws[1] / kept : 0f, keep > 2 ? ws[2] / kept : 0f, keep > 3 ? ws[3] / kept : 0f);
        }
        if (zero > 0) throw new VrmLoadException(VrmLoadError.InvalidSkin, $"{where}: {zero} skinned vertices have no finite non-zero weight (first: {firstZero})");
    }

    private static MorphTargetSet? ReadMorphs(MeshPrimitive prim, int vc, Matrix4x4? bake, string where)
    {
        int count = prim.MorphTargetsCount;
        if (count == 0) return null;
        var names = new string[count];
        var pos = new Vector3[count * vc];
        var nrm = new Vector3[count * vc];
        for (int t = 0; t < count; t++)
        {
            names[t] = $"morph_{t}";
            var accs = prim.GetMorphTargetAccessors(t);
            if (accs.TryGetValue("POSITION", out Accessor? pa) && pa != null)
            {
                CheckCount(pa, vc, $"morph {t} POSITION", where);
                var arr = pa.AsVector3Array();
                for (int i = 0; i < vc; i++)
                {
                    var d = arr[i];
                    if (!Finite(d)) throw new VrmLoadException(VrmLoadError.InvalidGeometry, $"{where} morph {t} vertex {i} delta is not finite");
                    pos[t * vc + i] = bake.HasValue ? Vector3.TransformNormal(d, bake.Value) : d;
                }
            }
            if (accs.TryGetValue("NORMAL", out Accessor? na) && na != null)
            {
                CheckCount(na, vc, $"morph {t} NORMAL", where);
                var arr = na.AsVector3Array();
                for (int i = 0; i < vc; i++)
                {
                    var d = arr[i];
                    nrm[t * vc + i] = !Finite(d) ? Vector3.Zero : bake.HasValue ? Vector3.TransformNormal(d, bake.Value) : d;
                }
            }
        }
        return new MorphTargetSet(names, vc, pos, nrm);
    }

    private static void GenerateNormals(SkinnedVertex[] verts, uint[] indices)
    {
        var acc = new Vector3[verts.Length];
        for (int t = 0; t + 2 < indices.Length; t += 3)
        {
            uint a = indices[t], b = indices[t + 1], c = indices[t + 2];
            Vector3 n = Vector3.Cross(verts[b].Position - verts[a].Position, verts[c].Position - verts[a].Position);
            acc[a] += n; acc[b] += n; acc[c] += n;
        }
        for (int i = 0; i < verts.Length; i++) verts[i].Normal = SafeNormalize(acc[i]);
    }

    private static Vector3 SafeNormalize(Vector3 v)
    {
        float l = v.Length();
        return l > 1e-20f && float.IsFinite(l) ? v / l : Vector3.Zero;
    }

    internal static bool Finite(Vector3 v) => float.IsFinite(v.X) && float.IsFinite(v.Y) && float.IsFinite(v.Z);

    private static bool Finite(Matrix4x4 m) =>
        float.IsFinite(m.M11) && float.IsFinite(m.M12) && float.IsFinite(m.M13) && float.IsFinite(m.M14) &&
        float.IsFinite(m.M21) && float.IsFinite(m.M22) && float.IsFinite(m.M23) && float.IsFinite(m.M24) &&
        float.IsFinite(m.M31) && float.IsFinite(m.M32) && float.IsFinite(m.M33) && float.IsFinite(m.M34) &&
        float.IsFinite(m.M41) && float.IsFinite(m.M42) && float.IsFinite(m.M43) && float.IsFinite(m.M44);

    /// <summary>Decodes "a=b&amp;c=d" query parameters (VRoid Hub licence URLs). Never throws.</summary>
    internal static IReadOnlyDictionary<string, string> QueryParameters(string? url)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (string.IsNullOrWhiteSpace(url)) return d;
        int q = url.IndexOf('?');
        if (q < 0 || q == url.Length - 1) return d;
        string query = url[(q + 1)..];
        int hash = query.IndexOf('#');
        if (hash >= 0) query = query[..hash];
        foreach (var part in query.Split('&', StringSplitOptions.RemoveEmptyEntries))
        {
            int eq = part.IndexOf('=');
            string k = eq < 0 ? part : part[..eq];
            string v = eq < 0 ? string.Empty : part[(eq + 1)..];
            try { k = Uri.UnescapeDataString(k.Replace('+', ' ')); v = Uri.UnescapeDataString(v.Replace('+', ' ')); }
            catch (Exception) { /* keep raw text */ }
            d.TryAdd(k, v);
        }
        return d;
    }

    internal static string Utf8(ReadOnlySpan<byte> b) => Encoding.UTF8.GetString(b);
}
