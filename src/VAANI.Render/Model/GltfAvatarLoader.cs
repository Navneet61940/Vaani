using System.Buffers.Binary;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json.Nodes;
using SharpGLTF.Schema2;
using SharpGLTF.Validation;

namespace VAANI.Render.Model;

/// <summary>
/// Loads a GLB (binary) or glTF (JSON + satellite files) avatar through SharpGLTF.Core into <see cref="AvatarModel"/>.
/// <para>Every failure is an <see cref="AvatarModelException"/>; SharpGLTF / IO exceptions are wrapped, never leaked.</para>
/// <para>Skinning: all JOINTS_n / WEIGHTS_n sets are read, influences on the same joint are merged, the 4 largest are kept and
/// renormalised to sum 1. Truncation is reported per primitive and in <see cref="AvatarModelCounts"/>. A skinned vertex whose
/// weights are all zero is a malformed file (glTF requires a non-zero sum) and is rejected, not silently re-bound.</para>
/// <para>Unskinned meshes (exact rule): a mesh instantiated by node N without a skin is attached rigidly to N.
/// If N is already skin joint j, the palette slot is j and the vertices are baked with inverse(InverseBindMatrices[j]) so that
/// palette[j] at rest reproduces N's rest world placement. Otherwise one extra palette slot k is appended with
/// JointNodeIndices[k] = N and InverseBindMatrices[k] = inverse(restWorld(N)), and the vertices are baked with restWorld(N).
/// In both cases Joint0..3 = slot, Weights = (1,0,0,0): at rest the vertex sits at its glTF world position, and when N moves the
/// primitive follows it.</para>
/// <para>Materials: base colour factor, metallic/roughness, double-sided. Texture images are not decoded (honest flags only).</para>
/// <para>Morph targets: POSITION and NORMAL deltas (NORMAL zeros when absent); names from mesh.extras.targetNames when present,
/// else "morph_{i}". Animations: count and names only, no clip sampling.</para>
/// </summary>
public static class GltfAvatarLoader
{
    /// <summary>Palette size of the avatar vertex shader (mirrors AvatarDrawPass.MaxJoints).</summary>
    public const int MaxJoints = 128;
    /// <summary>Morph weight table size of the avatar vertex shader (mirrors AvatarDrawPass.MaxMorphTargets).</summary>
    public const int MaxMorphTargets = 64;

    private const uint GlbMagic = 0x46546C67; // "glTF"
    private const uint ChunkJson = 0x4E4F534A; // "JSON"

    public static AvatarModel Load(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            throw new AvatarModelException(AvatarModelError.FileNotFound, "path is empty");
        string full;
        try { full = Path.GetFullPath(path); }
        catch (Exception ex) { throw new AvatarModelException(AvatarModelError.FileNotFound, $"invalid path '{path}'", ex); }
        if (!File.Exists(full))
            throw new AvatarModelException(AvatarModelError.FileNotFound, $"file not found: {full}");

        byte[] bytes;
        try { bytes = File.ReadAllBytes(full); }
        catch (Exception ex) { throw new AvatarModelException(AvatarModelError.Malformed, $"cannot read {full}: {ex.Message}", ex); }

        string sha = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        // TryFix, not Strict: real exporters (Blender, base.glb) write weight sums that miss SharpGLTF's strict tolerance; schema, link
        // and buffer-range checks still run, and this loader does its own data checks (index / joint ranges, zero-weight vertices)
        // and renormalises weights, reporting the original sum error per primitive (AvatarPrimitive.MaxWeightSumError).
        var settings = new ReadSettings { Validation = ValidationMode.TryFix };

        ModelRoot root;
        if (bytes.Length >= 4 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == GlbMagic)
        {
            CheckGlbContainer(bytes);
            root = Parse(() => ModelRoot.ParseGLB(new ArraySegment<byte>(bytes), settings));
        }
        else if (LooksLikeJson(bytes))
        {
            root = Parse(() => ModelRoot.Load(full, settings));
        }
        else
        {
            throw new AvatarModelException(AvatarModelError.NotGltf,
                bytes.Length == 0 ? "file is empty" : "file is neither a GLB container (magic 'glTF') nor glTF JSON");
        }

        try
        {
            return Build(root, full, sha);
        }
        catch (AvatarModelException) { throw; }
        catch (Exception ex)
        {
            throw new AvatarModelException(AvatarModelError.Malformed, $"invalid glTF content: {ex.Message}", ex);
        }
    }

    private static ModelRoot Parse(Func<ModelRoot> parse)
    {
        try { return parse(); }
        catch (Exception ex) { throw new AvatarModelException(AvatarModelError.Malformed, $"glTF parse/validation failed: {ex.Message}", ex); }
    }

    /// <summary>GLB container sanity: header length must equal the file length and chunks must lie inside it (catches truncation).</summary>
    private static void CheckGlbContainer(byte[] b)
    {
        if (b.Length < 20) throw new AvatarModelException(AvatarModelError.Malformed, $"GLB truncated: {b.Length} bytes, header + first chunk header need 20");
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(4));
        if (version != 2) throw new AvatarModelException(AvatarModelError.Malformed, $"GLB version {version}, only 2 is supported");
        uint declared = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(8));
        if (declared != (uint)b.Length)
            throw new AvatarModelException(AvatarModelError.Malformed, $"GLB header declares {declared} bytes but the file has {b.Length} (truncated or padded)");
        long pos = 12;
        int chunk = 0;
        while (pos < b.Length)
        {
            if (pos + 8 > b.Length) throw new AvatarModelException(AvatarModelError.Malformed, $"GLB chunk {chunk} header truncated at offset {pos}");
            uint len = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan((int)pos + 4));
            if (chunk == 0 && type != ChunkJson) throw new AvatarModelException(AvatarModelError.Malformed, "GLB first chunk is not JSON");
            if (pos + 8 + len > b.Length) throw new AvatarModelException(AvatarModelError.Malformed, $"GLB chunk {chunk} declares {len} bytes past the end of the file");
            pos += 8 + len;
            chunk++;
        }
    }

    private static bool LooksLikeJson(byte[] b)
    {
        int i = 0;
        if (b.Length >= 3 && b[0] == 0xEF && b[1] == 0xBB && b[2] == 0xBF) i = 3; // UTF-8 BOM
        for (; i < b.Length; i++)
        {
            byte c = b[i];
            if (c == (byte)' ' || c == (byte)'\t' || c == (byte)'\r' || c == (byte)'\n') continue;
            return c == (byte)'{';
        }
        return false;
    }

    private static AvatarModel Build(ModelRoot root, string path, string sha)
    {
        var logicalNodes = root.LogicalNodes;
        int nodeCount = logicalNodes.Count;

        // ---- nodes + rest TRS -------------------------------------------------------------------------------------------------
        var nodes = new SkeletonNode[nodeCount];
        for (int i = 0; i < nodeCount; i++)
        {
            Node n = logicalNodes[i];
            var lt = n.LocalTransform;
            Vector3 t, s; Quaternion r;
            if (lt.IsSRT) { t = lt.Translation; r = lt.Rotation; s = lt.Scale; }
            else if (!lt.TryDecompose(out s, out r, out t))
                throw new AvatarModelException(AvatarModelError.Malformed, $"node {i} '{n.Name}' has a matrix that cannot be decomposed into TRS");
            nodes[i] = new SkeletonNode(i, n.Name ?? string.Empty, n.VisualParent?.LogicalIndex ?? -1, new NodeTransform(t, Quaternion.Normalize(r), s));
        }

        // ---- mesh instances ---------------------------------------------------------------------------------------------------
        var meshNodes = logicalNodes.Where(n => n.Mesh != null).ToList();
        if (meshNodes.Count == 0)
            throw new AvatarModelException(AvatarModelError.NoMesh, $"no node references a mesh ({root.LogicalMeshes.Count} meshes, {nodeCount} nodes)");

        var skins = meshNodes.Where(n => n.Skin != null).Select(n => n.Skin).Distinct().ToList();
        if (skins.Count > 1)
            throw new AvatarModelException(AvatarModelError.UnsupportedSkin, $"{skins.Count} distinct skins are used by the meshes; one shared skin is supported");
        Skin? skin = skins.Count == 1 ? skins[0] : null;

        var jointNodes = new List<int>();
        var ibms = new List<Matrix4x4>();
        if (skin != null)
        {
            int jc = skin.JointsCount;
            if (jc == 0) throw new AvatarModelException(AvatarModelError.UnsupportedSkin, "skin has no joints");
            for (int j = 0; j < jc; j++)
            {
                var (jn, ibm) = skin.GetJoint(j);
                jointNodes.Add(jn.LogicalIndex);
                ibms.Add(ibm);
            }
        }
        int skinJointCount = jointNodes.Count;

        // rest world matrices, needed for baking unskinned meshes
        var tmpSkeleton = new AvatarSkeleton(nodes, jointNodes.ToArray(), ibms.ToArray(), -1, skinJointCount);
        var restWorld = new Matrix4x4[nodeCount];
        SkinningMath.ComputeWorld(tmpSkeleton, tmpSkeleton.CreateRestPose(), restWorld);

        // ---- materials ----------------------------------------------------------------------------------------------------------
        var materials = new List<AvatarMaterial>();
        foreach (var m in root.LogicalMaterials) materials.Add(ReadMaterial(m));
        int defaultMaterialIndex = -1;

        // ---- primitives ---------------------------------------------------------------------------------------------------------
        var primitives = new List<AvatarPrimitive>();
        var morphNames = new List<string>();
        var morphNameSet = new HashSet<string>(StringComparer.Ordinal);
        int skinnedMeshNodeIndex = -1;
        var skinnedMeshes = new HashSet<int>();
        int over4 = 0; float maxDropped = 0f;

        foreach (Node node in meshNodes)
        {
            Mesh mesh = node.Mesh;
            bool skinned = node.Skin != null;
            int slot = -1;
            Matrix4x4 bake = Matrix4x4.Identity;
            if (skinned)
            {
                if (skinnedMeshNodeIndex < 0) skinnedMeshNodeIndex = node.LogicalIndex;
                skinnedMeshes.Add(mesh.LogicalIndex);
            }
            else
            {
                int existing = skinJointCount > 0 ? jointNodes.IndexOf(node.LogicalIndex, 0, skinJointCount) : -1;
                if (existing >= 0)
                {
                    slot = existing;
                    if (!Matrix4x4.Invert(ibms[existing], out bake))
                        throw new AvatarModelException(AvatarModelError.Malformed, $"inverse bind matrix of joint {existing} is singular");
                }
                else
                {
                    slot = jointNodes.IndexOf(node.LogicalIndex, skinJointCount);
                    if (slot < 0)
                    {
                        if (!Matrix4x4.Invert(restWorld[node.LogicalIndex], out Matrix4x4 inv))
                            throw new AvatarModelException(AvatarModelError.Malformed, $"rest world matrix of node {node.LogicalIndex} is singular");
                        slot = jointNodes.Count;
                        jointNodes.Add(node.LogicalIndex);
                        ibms.Add(inv);
                    }
                    bake = restWorld[node.LogicalIndex];
                }
            }

            string[]? targetNames = ReadTargetNames(mesh);
            foreach (MeshPrimitive prim in mesh.Primitives)
            {
                var p = ReadPrimitive(prim, node, mesh, skinned, skinJointCount, slot, bake, targetNames);
                if (p.MaterialIndex < 0)
                {
                    if (defaultMaterialIndex < 0)
                    {
                        defaultMaterialIndex = materials.Count;
                        materials.Add(new AvatarMaterial("glTF default material", Vector4.One, false, false)
                        { SourceIndex = -1, DoubleSided = false, MetallicFactor = 1f, RoughnessFactor = 1f });
                    }
                    p = p with { MaterialIndex = defaultMaterialIndex };
                }
                primitives.Add(p);
                over4 += p.VerticesWithMoreThan4Influences;
                maxDropped = MathF.Max(maxDropped, p.MaxDroppedInfluenceWeight);
                if (p.Morphs != null)
                    foreach (var name in p.Morphs.Names)
                        if (morphNameSet.Add(name)) morphNames.Add(name);
            }
        }

        if (jointNodes.Count > MaxJoints)
            throw new AvatarModelException(AvatarModelError.TooManyJoints, $"{jointNodes.Count} palette joints ({skinJointCount} skin joints), the shader palette holds {MaxJoints}");
        if (morphNames.Count > MaxMorphTargets)
            throw new AvatarModelException(AvatarModelError.TooManyMorphTargets, $"{morphNames.Count} distinct morph targets, the shader holds {MaxMorphTargets}");

        var skeleton = new AvatarSkeleton(nodes, jointNodes.ToArray(), ibms.ToArray(), skinnedMeshNodeIndex, skinJointCount);

        // ---- bounds + counts -----------------------------------------------------------------------------------------------------
        Vector3 min = new(float.PositiveInfinity), max = new(float.NegativeInfinity);
        int vertexCount = 0, triangleCount = 0;
        foreach (var p in primitives)
        {
            vertexCount += p.Vertices.Length;
            triangleCount += p.Indices.Length / 3;
            foreach (ref readonly var v in p.Vertices.AsSpan())
            {
                min = Vector3.Min(min, v.Position);
                max = Vector3.Max(max, v.Position);
            }
        }
        if (vertexCount == 0) { min = Vector3.Zero; max = Vector3.Zero; }

        var animationNames = root.LogicalAnimations
            .Select(a => string.IsNullOrEmpty(a.Name) ? $"animation_{a.LogicalIndex}" : a.Name)
            .ToArray();

        var counts = new AvatarModelCounts(
            NodeCount: nodeCount,
            MeshCount: root.LogicalMeshes.Count,
            SkinnedMeshCount: skinnedMeshes.Count,
            PrimitiveCount: primitives.Count,
            JointCount: skinJointCount,
            MorphTargetCount: morphNames.Count,
            AnimationCount: root.LogicalAnimations.Count,
            MaterialCount: root.LogicalMaterials.Count,
            TextureCount: root.LogicalTextures.Count,
            VertexCount: vertexCount,
            TriangleCount: triangleCount,
            VerticesWithMoreThan4Influences: over4,
            MaxDroppedInfluenceWeight: maxDropped);

        return new AvatarModel(path, sha, primitives, materials, skeleton, counts, morphNames, animationNames, min, max);
    }

    private static AvatarMaterial ReadMaterial(Material m)
    {
        MaterialChannel? baseColor = m.FindChannel("BaseColor") ?? m.FindChannel("Diffuse");
        Vector4 factor = baseColor?.Color ?? Vector4.One;
        bool hasTexture = baseColor?.Texture != null;
        float metallic = 1f, roughness = 1f;
        MaterialChannel? mr = m.FindChannel("MetallicRoughness");
        if (mr != null)
        {
            metallic = mr.Value.GetFactor("MetallicFactor");
            roughness = mr.Value.GetFactor("RoughnessFactor");
        }
        return new AvatarMaterial(m.Name ?? $"material_{m.LogicalIndex}", factor, hasTexture, BaseColorTextureDecoded: false)
        {
            SourceIndex = m.LogicalIndex,
            DoubleSided = m.DoubleSided,
            MetallicFactor = metallic,
            RoughnessFactor = roughness,
        };
    }

    private static string[]? ReadTargetNames(Mesh mesh)
    {
        if (mesh.Extras is not JsonObject obj) return null;
        if (!obj.TryGetPropertyValue("targetNames", out JsonNode? node) || node is not JsonArray arr) return null;
        var names = new string[arr.Count];
        for (int i = 0; i < arr.Count; i++)
        {
            if (arr[i] is not JsonValue v || !v.TryGetValue(out string? s) || s is null)
                throw new AvatarModelException(AvatarModelError.Malformed, $"mesh '{mesh.Name}' extras.targetNames[{i}] is not a string");
            names[i] = s;
        }
        return names;
    }

    private static AvatarPrimitive ReadPrimitive(MeshPrimitive prim, Node node, Mesh mesh, bool skinned, int skinJointCount,
        int rigidSlot, Matrix4x4 bake, string[]? targetNames)
    {
        string where = $"mesh {mesh.LogicalIndex} '{mesh.Name}' primitive {prim.LogicalIndex}";
        var mode = prim.DrawPrimitiveType;
        if (mode != PrimitiveType.TRIANGLES && mode != PrimitiveType.TRIANGLE_STRIP && mode != PrimitiveType.TRIANGLE_FAN)
            throw new AvatarModelException(AvatarModelError.UnsupportedPrimitive, $"{where} has mode {mode}; only triangles are supported");

        Accessor? posAcc = prim.GetVertexAccessor("POSITION");
        if (posAcc == null) throw new AvatarModelException(AvatarModelError.Malformed, $"{where} has no POSITION attribute");
        var positions = posAcc.AsVector3Array();
        int vc = positions.Count;

        Accessor? nrmAcc = prim.GetVertexAccessor("NORMAL");
        Accessor? uvAcc = prim.GetVertexAccessor("TEXCOORD_0");
        CheckCount(nrmAcc, vc, "NORMAL", where);
        CheckCount(uvAcc, vc, "TEXCOORD_0", where);
        var normals = nrmAcc?.AsVector3Array();
        var uvs = uvAcc?.AsVector2Array();

        // indices
        var tri = new List<uint>(Math.Max(3, prim.IndexAccessor?.Count ?? vc));
        foreach (var (a, b, c) in prim.GetTriangleIndices())
        {
            if ((uint)a >= (uint)vc || (uint)b >= (uint)vc || (uint)c >= (uint)vc)
                throw new AvatarModelException(AvatarModelError.Malformed, $"{where} index out of range ({a},{b},{c}) for {vc} vertices");
            tri.Add((uint)a); tri.Add((uint)b); tri.Add((uint)c);
        }
        uint[] indices = tri.ToArray();

        var verts = new SkinnedVertex[vc];
        for (int i = 0; i < vc; i++)
        {
            verts[i].Position = positions[i];
            verts[i].Normal = normals != null ? normals[i] : Vector3.Zero;
            verts[i].TexCoord = uvs != null ? uvs[i] : Vector2.Zero;
        }
        bool normalsGenerated = false;
        if (normals == null)
        {
            GenerateNormals(verts, indices);
            normalsGenerated = true;
        }

        int over4 = 0; float maxDropped = 0f, maxSumError = 0f;
        if (skinned)
        {
            (over4, maxDropped, maxSumError) = ReadSkinWeights(prim, verts, skinJointCount, where);
        }
        else
        {
            for (int i = 0; i < vc; i++)
            {
                verts[i].Position = Vector3.Transform(verts[i].Position, bake);
                verts[i].Normal = SafeNormalize(Vector3.TransformNormal(verts[i].Normal, bake));
                verts[i].Joint0 = verts[i].Joint1 = verts[i].Joint2 = verts[i].Joint3 = (uint)rigidSlot;
                verts[i].Weights = new Vector4(1f, 0f, 0f, 0f);
            }
        }

        MorphTargetSet? morphs = ReadMorphs(prim, vc, targetNames, skinned ? (Matrix4x4?)null : bake, where);

        return new AvatarPrimitive(verts, indices, prim.Material?.LogicalIndex ?? -1, morphs, skinned)
        {
            NodeIndex = node.LogicalIndex,
            MeshName = mesh.Name ?? string.Empty,
            NormalsGenerated = normalsGenerated,
            HasTexCoords = uvs != null,
            VerticesWithMoreThan4Influences = over4,
            MaxDroppedInfluenceWeight = maxDropped,
            MaxWeightSumError = maxSumError,
        };
    }

    private static void CheckCount(Accessor? acc, int vc, string name, string where)
    {
        if (acc != null && acc.Count != vc)
            throw new AvatarModelException(AvatarModelError.Malformed, $"{where} {name} has {acc.Count} elements, POSITION has {vc}");
    }

    private static (int Over4, float MaxDropped, float MaxSumError) ReadSkinWeights(MeshPrimitive prim, SkinnedVertex[] verts, int skinJointCount, string where)
    {
        int vc = verts.Length;
        var jointSets = new List<SharpGLTF.Memory.IAccessorArray<Vector4>>();
        var weightSets = new List<SharpGLTF.Memory.IAccessorArray<Vector4>>();
        for (int set = 0; ; set++)
        {
            Accessor? ja = prim.GetVertexAccessor($"JOINTS_{set}");
            Accessor? wa = prim.GetVertexAccessor($"WEIGHTS_{set}");
            if (ja == null && wa == null) break;
            if (ja == null || wa == null)
                throw new AvatarModelException(AvatarModelError.Malformed, $"{where} has {(ja == null ? "WEIGHTS" : "JOINTS")}_{set} without its {(ja == null ? "JOINTS" : "WEIGHTS")}_{set}");
            CheckCount(ja, vc, $"JOINTS_{set}", where);
            CheckCount(wa, vc, $"WEIGHTS_{set}", where);
            jointSets.Add(ja.AsVector4Array());
            weightSets.Add(wa.AsVector4Array());
        }
        if (jointSets.Count == 0)
            throw new AvatarModelException(AvatarModelError.UnsupportedSkin, $"{where} is instantiated with a skin but has no JOINTS_0/WEIGHTS_0");

        int maxInf = jointSets.Count * 4;
        Span<int> js = stackalloc int[maxInf];
        Span<float> ws = stackalloc float[maxInf];
        int over4 = 0; float maxDropped = 0f, maxSumError = 0f;
        int zeroWeightVerts = 0; int firstZero = -1;

        for (int i = 0; i < vc; i++)
        {
            int n = 0;
            float total = 0f;
            for (int set = 0; set < jointSets.Count; set++)
            {
                Vector4 jv = jointSets[set][i];
                Vector4 wv = weightSets[set][i];
                for (int c = 0; c < 4; c++)
                {
                    float w = c switch { 0 => wv.X, 1 => wv.Y, 2 => wv.Z, _ => wv.W };
                    if (!(w > 0f)) continue; // zero / negative / NaN weights carry no influence
                    float jf = c switch { 0 => jv.X, 1 => jv.Y, 2 => jv.Z, _ => jv.W };
                    int j = (int)jf;
                    if (j < 0 || j >= skinJointCount || j != jf)
                        throw new AvatarModelException(AvatarModelError.Malformed, $"{where} vertex {i} references joint {jf}, skin has {skinJointCount}");
                    total += w;
                    int existing = -1;
                    for (int k = 0; k < n; k++) if (js[k] == j) { existing = k; break; }
                    if (existing >= 0) ws[existing] += w;
                    else { js[n] = j; ws[n] = w; n++; }
                }
            }
            if (n == 0 || !(total > 0f))
            {
                zeroWeightVerts++;
                if (firstZero < 0) firstZero = i;
                continue;
            }
            maxSumError = MathF.Max(maxSumError, MathF.Abs(total - 1f));
            // stable insertion sort by weight, descending (ties keep file order: JOINTS_0 slot 0 first, then later slots/sets)
            for (int a = 1; a < n; a++)
            {
                float wa = ws[a]; int ja = js[a];
                int b = a - 1;
                while (b >= 0 && ws[b] < wa) { ws[b + 1] = ws[b]; js[b + 1] = js[b]; b--; }
                ws[b + 1] = wa; js[b + 1] = ja;
            }
            int keep = Math.Min(4, n);
            float keptSum = 0f;
            for (int a = 0; a < keep; a++) keptSum += ws[a];
            if (n > 4)
            {
                over4++;
                float dropped = (total - keptSum) / total;
                if (dropped > maxDropped) maxDropped = dropped;
            }
            Vector4 w4 = new(
                keep > 0 ? ws[0] / keptSum : 0f,
                keep > 1 ? ws[1] / keptSum : 0f,
                keep > 2 ? ws[2] / keptSum : 0f,
                keep > 3 ? ws[3] / keptSum : 0f);
            verts[i].Joint0 = (uint)js[0];
            verts[i].Joint1 = keep > 1 ? (uint)js[1] : 0u;
            verts[i].Joint2 = keep > 2 ? (uint)js[2] : 0u;
            verts[i].Joint3 = keep > 3 ? (uint)js[3] : 0u;
            verts[i].Weights = w4;
        }
        if (zeroWeightVerts > 0)
            throw new AvatarModelException(AvatarModelError.Malformed, $"{where}: {zeroWeightVerts} skinned vertices have no non-zero weight (first: vertex {firstZero})");
        return (over4, maxDropped, maxSumError);
    }

    private static MorphTargetSet? ReadMorphs(MeshPrimitive prim, int vc, string[]? targetNames, Matrix4x4? bake, string where)
    {
        int count = prim.MorphTargetsCount;
        if (count == 0) return null;
        if (targetNames != null && targetNames.Length != count)
            throw new AvatarModelException(AvatarModelError.Malformed, $"{where} has {count} morph targets but mesh extras.targetNames has {targetNames.Length}");
        var names = new string[count];
        var pos = new Vector3[count * vc];
        var nrm = new Vector3[count * vc];
        for (int t = 0; t < count; t++)
        {
            names[t] = targetNames != null ? targetNames[t] : $"morph_{t}";
            var accs = prim.GetMorphTargetAccessors(t);
            if (accs.TryGetValue("POSITION", out Accessor? pa) && pa != null)
            {
                CheckCount(pa, vc, $"morph {t} POSITION", where);
                var arr = pa.AsVector3Array();
                for (int i = 0; i < vc; i++)
                    pos[t * vc + i] = bake.HasValue ? Vector3.TransformNormal(arr[i], bake.Value) : arr[i];
            }
            if (accs.TryGetValue("NORMAL", out Accessor? na) && na != null)
            {
                CheckCount(na, vc, $"morph {t} NORMAL", where);
                var arr = na.AsVector3Array();
                for (int i = 0; i < vc; i++)
                    nrm[t * vc + i] = bake.HasValue ? Vector3.TransformNormal(arr[i], bake.Value) : arr[i];
            }
        }
        return new MorphTargetSet(names, vc, pos, nrm);
    }

    /// <summary>Area-weighted smooth normals (cross products are not normalised before accumulation).</summary>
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
        return l > 1e-20f ? v / l : Vector3.Zero;
    }
}
