using System.Numerics;
using System.Text.Json;
using VAANI.Render.Model;
using SharpGLTF.Schema2;

namespace VAANI.Render.Vrm;

internal static class VrmMetaText
{
    public static string LicenseNameFromUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "Licence not stated";
        string u = url.Trim().ToLowerInvariant();
        if (u.Contains("vrm.dev") && u.Contains("licenses/1.0")) return "VRM Public License 1.0";
        return "Licence: " + url.Trim();
    }

    public static string LicenseNameFromVrm0(string? name, string? otherUrl)
    {
        switch (name)
        {
            case null or "": return "Licence not stated";
            case "Redistribution_Prohibited": return "Redistribution prohibited";
            case "CC0": return "CC0";
            case "Other": return string.IsNullOrWhiteSpace(otherUrl) ? "Other licence (URL not stated)" : $"Other licence ({otherUrl.Trim()})";
        }
        if (name.StartsWith("CC_", StringComparison.Ordinal)) return "CC " + name[3..].Replace('_', '-');
        return name;
    }

    public static Dictionary<string, string> Raw(JsonElement meta)
    {
        var d = new Dictionary<string, string>(StringComparer.Ordinal);
        if (meta.ValueKind != JsonValueKind.Object) return d;
        foreach (var p in meta.EnumerateObject())
        {
            switch (p.Value.ValueKind)
            {
                case JsonValueKind.String: d[p.Name] = p.Value.GetString() ?? string.Empty; break;
                case JsonValueKind.True or JsonValueKind.False or JsonValueKind.Number: d[p.Name] = p.Value.GetRawText(); break;
                case JsonValueKind.Array:
                    d[p.Name] = string.Join(", ", p.Value.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.GetRawText()));
                    break;
            }
        }
        return d;
    }
}

/// <summary>VRM 1.0 extension parsing (VRMC_vrm, VRMC_springBone, VRMC_node_constraint).</summary>
internal static class Vrm1Parser
{
    public static VrmMeta ReadMeta(JsonElement vrm)
    {
        if (!VrmJson.TryObj(vrm, "meta", out var m)) throw new VrmLoadException(VrmLoadError.Malformed, "VRMC_vrm.meta missing");
        var authors = VrmJson.TryArr(m, "authors", out var a)
            ? a.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
            : Array.Empty<string>();
        var refs = VrmJson.TryArr(m, "references", out var r)
            ? r.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).ToArray()
            : Array.Empty<string>();
        string? licenseUrl = VrmJson.Str(m, "licenseUrl");
        string commercial = VrmJson.Str(m, "commercialUsage") ?? "personalNonProfit";
        string? other = VrmJson.Str(m, "otherLicenseUrl");
        return new VrmMeta
        {
            Spec = VrmSpecVersion.Vrm1,
            Name = VrmJson.Str(m, "name") ?? string.Empty,
            Version = VrmJson.Str(m, "version"),
            Authors = authors,
            CopyrightInformation = VrmJson.Str(m, "copyrightInformation"),
            ContactInformation = VrmJson.Str(m, "contactInformation"),
            References = refs,
            ThirdPartyLicenses = VrmJson.Str(m, "thirdPartyLicenses"),
            LicenseUrl = licenseUrl,
            OtherLicenseUrl = other,
            AvatarPermission = VrmJson.Str(m, "avatarPermission") ?? "onlyAuthor",
            CommercialUsage = commercial,
            CreditNotation = VrmJson.Str(m, "creditNotation") ?? "required",
            Modification = VrmJson.Str(m, "modification") ?? "prohibited",
            AllowRedistribution = VrmJson.Bool(m, "allowRedistribution") ?? false,
            AllowExcessivelyViolentUsage = VrmJson.Bool(m, "allowExcessivelyViolentUsage") ?? false,
            AllowExcessivelySexualUsage = VrmJson.Bool(m, "allowExcessivelySexualUsage") ?? false,
            AllowPoliticalOrReligiousUsage = VrmJson.Bool(m, "allowPoliticalOrReligiousUsage") ?? false,
            AllowAntisocialOrHateUsage = VrmJson.Bool(m, "allowAntisocialOrHateUsage") ?? false,
            AllowsCorporateCommercialUse = commercial == "corporation",
            LicenseName = VrmMetaText.LicenseNameFromUrl(licenseUrl),
            LicenseUrlParameters = VrmLoader.QueryParameters(other),
            RawFields = VrmMetaText.Raw(m),
        };
    }

    public static VrmHumanoid ReadHumanoid(JsonElement vrm, int nodeCount)
    {
        var map = new Dictionary<VrmHumanBone, int>();
        if (VrmJson.TryObj(vrm, "humanoid", out var h) && VrmJson.TryObj(h, "humanBones", out var bones))
        {
            foreach (var p in bones.EnumerateObject())
            {
                if (!Enum.TryParse<VrmHumanBone>(p.Name, ignoreCase: true, out var bone)) continue;
                int node = VrmJson.Int(p.Value, "node", -1, VrmLoadError.InvalidHumanoid, "humanBones." + p.Name);
                if (node < 0 || node >= nodeCount) throw new VrmLoadException(VrmLoadError.InvalidHumanoid, $"humanoid bone {p.Name} -> invalid node {node}");
                map[bone] = node;
            }
        }
        return new VrmHumanoid(map);
    }

    public static ExpressionSet ReadExpressions(JsonElement vrm, IReadOnlyList<Node> nodes, VrmMeshInfo[] meshes, VrmLoadLimits limits, List<string> notes)
    {
        var list = new List<VrmExpression>();
        if (VrmJson.TryObj(vrm, "expressions", out var ex))
        {
            if (VrmJson.TryObj(ex, "preset", out var preset))
                foreach (var p in preset.EnumerateObject())
                {
                    var pr = ExpressionSet.PresetFromName(p.Name);
                    if (pr == null) notes.Add($"expressions: unknown preset '{p.Name}' kept as custom");
                    list.Add(Read(p.Name, pr, p.Value, nodes, meshes));
                }
            if (VrmJson.TryObj(ex, "custom", out var custom))
                foreach (var p in custom.EnumerateObject())
                    list.Add(Read(p.Name, null, p.Value, nodes, meshes));
        }
        if (list.Count > limits.MaxExpressions) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{list.Count} expressions, limit {limits.MaxExpressions}");
        try { return new ExpressionSet(list); }
        catch (ArgumentException e) { throw new VrmLoadException(VrmLoadError.InvalidExpression, e.Message, e); }
    }

    private static VrmExpression Read(string name, ExpressionPreset? preset, JsonElement e, IReadOnlyList<Node> nodes, VrmMeshInfo[] meshes)
    {
        string where = "expression " + name;
        var binds = new List<MorphTargetBind>();
        if (VrmJson.TryArr(e, "morphTargetBinds", out var mb))
            foreach (var b in mb.EnumerateArray())
            {
                int node = VrmJson.Int(b, "node", -1, VrmLoadError.InvalidExpression, where);
                int index = VrmJson.Int(b, "index", -1, VrmLoadError.InvalidExpression, where);
                float w = VrmJson.Num(b, "weight", 1f, VrmLoadError.InvalidExpression, where);
                if (node < 0 || node >= nodes.Count || nodes[node].Mesh == null)
                    throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} binds node {node}, which has no mesh");
                int mesh = nodes[node].Mesh.LogicalIndex;
                if (index < 0 || index >= meshes[mesh].MorphTargetNames.Count)
                    throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} binds morph {index} of mesh {mesh} ({meshes[mesh].MorphTargetNames.Count} targets)");
                if (w < 0f || w > 1f) throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} bind weight {w} outside 0..1");
                binds.Add(new MorphTargetBind(mesh, index, w));
            }
        return new VrmExpression(name, preset,
            VrmJson.Bool(e, "isBinary") ?? false,
            Override(VrmJson.Str(e, "overrideBlink"), where),
            Override(VrmJson.Str(e, "overrideLookAt"), where),
            Override(VrmJson.Str(e, "overrideMouth"), where),
            binds, VrmJson.ArrLen(e, "materialColorBinds"), VrmJson.ArrLen(e, "textureTransformBinds"));
    }

    private static ExpressionOverride Override(string? s, string where) => s switch
    {
        null or "none" => ExpressionOverride.None,
        "block" => ExpressionOverride.Block,
        "blend" => ExpressionOverride.Blend,
        _ => throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} has override value '{s}'"),
    };

    public static VrmLookAt ReadLookAt(JsonElement vrm)
    {
        if (!VrmJson.TryObj(vrm, "lookAt", out var l)) return VrmLookAt.Default(VrmLookAtType.Bone);
        var type = VrmJson.Str(l, "type") switch
        {
            null or "bone" => VrmLookAtType.Bone,
            "expression" => VrmLookAtType.Expression,
            var s => throw new VrmLoadException(VrmLoadError.Malformed, $"lookAt.type '{s}'"),
        };
        float defScale = type == VrmLookAtType.Bone ? 10f : 1f;
        VrmRangeMap Map(string n)
        {
            if (!VrmJson.TryObj(l, n, out var m)) return new VrmRangeMap(90f, defScale);
            return new VrmRangeMap(VrmJson.Num(m, "inputMaxValue", 90f, VrmLoadError.Malformed, "lookAt." + n),
                VrmJson.Num(m, "outputScale", defScale, VrmLoadError.Malformed, "lookAt." + n));
        }
        return new VrmLookAt(type, VrmJson.Vec3Array(l, "offsetFromHeadBone", Vector3.Zero, VrmLoadError.Malformed, "lookAt"),
            Map("rangeMapHorizontalInner"), Map("rangeMapHorizontalOuter"), Map("rangeMapVerticalDown"), Map("rangeMapVerticalUp"));
    }

    public static VrmSpringBoneData ReadSpringBones(JsonElement json, IReadOnlyList<SkeletonNode> nodes, VrmLoadLimits limits)
    {
        if (!VrmJson.TryObj(json, "extensions", out var ext) || !VrmJson.TryObj(ext, "VRMC_springBone", out var sb))
            return VrmSpringBoneData.Empty(VrmSpecVersion.Vrm1);
        const VrmLoadError E = VrmLoadError.InvalidSpringBone;
        int N(int n, string where)
        {
            if (n < 0 || n >= nodes.Count) throw new VrmLoadException(E, $"{where} references invalid node {n}");
            return n;
        }
        var colliders = new List<VrmCollider>();
        if (VrmJson.TryArr(sb, "colliders", out var cs))
        {
            int i = 0;
            foreach (var c in cs.EnumerateArray())
            {
                string w = $"springBone.colliders[{i}]";
                int node = N(VrmJson.Int(c, "node", -1, E, w), w);
                if (!VrmJson.TryObj(c, "shape", out var shape)) throw new VrmLoadException(E, w + " has no shape");
                if (VrmJson.TryObj(shape, "sphere", out var s))
                    colliders.Add(new VrmCollider(node, VrmColliderShape.Sphere, VrmJson.Vec3Array(s, "offset", Vector3.Zero, E, w),
                        Radius(VrmJson.Num(s, "radius", 0f, E, w), w), Vector3.Zero));
                else if (VrmJson.TryObj(shape, "capsule", out var cap))
                    colliders.Add(new VrmCollider(node, VrmColliderShape.Capsule, VrmJson.Vec3Array(cap, "offset", Vector3.Zero, E, w),
                        Radius(VrmJson.Num(cap, "radius", 0f, E, w), w), VrmJson.Vec3Array(cap, "tail", Vector3.Zero, E, w)));
                else throw new VrmLoadException(E, w + " shape is neither sphere nor capsule");
                i++;
            }
        }
        if (colliders.Count > limits.MaxColliders) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{colliders.Count} colliders");
        var groups = new List<VrmColliderGroup>();
        if (VrmJson.TryArr(sb, "colliderGroups", out var gs))
        {
            int i = 0;
            foreach (var g in gs.EnumerateArray())
            {
                var idx = Indices(g, "colliders", colliders.Count, $"colliderGroups[{i}]");
                groups.Add(new VrmColliderGroup(VrmJson.Str(g, "name") ?? $"colliderGroup_{i}", idx));
                i++;
            }
        }
        var springs = new List<VrmSpring>();
        int jointTotal = 0;
        if (VrmJson.TryArr(sb, "springs", out var ss))
        {
            int i = 0;
            foreach (var s in ss.EnumerateArray())
            {
                string w = $"springs[{i}]";
                var joints = new List<VrmSpringJoint>();
                if (VrmJson.TryArr(s, "joints", out var js))
                    foreach (var j in js.EnumerateArray())
                    {
                        var dir = VrmJson.Vec3Array(j, "gravityDir", -Vector3.UnitY, E, w);
                        joints.Add(new VrmSpringJoint(N(VrmJson.Int(j, "node", -1, E, w), w),
                            VrmJson.Num(j, "hitRadius", 0f, E, w), VrmJson.Num(j, "stiffness", 1f, E, w),
                            VrmJson.Num(j, "gravityPower", 0f, E, w), dir, VrmJson.Num(j, "dragForce", 0.5f, E, w)));
                    }
                for (int k = 0; k + 1 < joints.Count; k++)
                    if (!IsAncestor(nodes, joints[k].Node, joints[k + 1].Node))
                        throw new VrmLoadException(E, $"{w}: joint node {joints[k].Node} is not an ancestor of {joints[k + 1].Node}");
                jointTotal += joints.Count;
                int center = VrmJson.Int(s, "center", -1, E, w);
                if (center != -1) N(center, w + ".center");
                springs.Add(new VrmSpring(VrmJson.Str(s, "name") ?? $"spring_{i}", joints, Indices(s, "colliderGroups", groups.Count, w), center, 0f));
                i++;
            }
        }
        if (jointTotal > limits.MaxSpringJoints) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{jointTotal} spring joints");
        return new VrmSpringBoneData(colliders, groups, springs, VrmSpecVersion.Vrm1);
    }

    private static float Radius(float r, string where) =>
        r >= 0f ? r : throw new VrmLoadException(VrmLoadError.InvalidSpringBone, $"{where} radius {r} is negative");

    internal static int[] Indices(JsonElement e, string name, int count, string where)
    {
        if (!VrmJson.TryArr(e, name, out var a)) return Array.Empty<int>();
        var r = new int[a.GetArrayLength()];
        int k = 0;
        foreach (var x in a.EnumerateArray())
        {
            if (x.ValueKind != JsonValueKind.Number || !x.TryGetInt32(out int v) || v < 0 || v >= count)
                throw new VrmLoadException(VrmLoadError.InvalidSpringBone, $"{where}.{name} has invalid index {x.GetRawText()}");
            r[k++] = v;
        }
        return r;
    }

    internal static bool IsAncestor(IReadOnlyList<SkeletonNode> nodes, int ancestor, int node)
    {
        int p = nodes[node].ParentIndex;
        while (p >= 0) { if (p == ancestor) return true; p = nodes[p].ParentIndex; }
        return false;
    }

    public static IReadOnlyList<VrmNodeConstraint> ReadConstraints(JsonElement json, int nodeCount)
    {
        var list = new List<VrmNodeConstraint>();
        if (!VrmJson.TryArr(json, "nodes", out var nodes)) return list;
        const VrmLoadError E = VrmLoadError.InvalidSpringBone;
        int i = 0;
        foreach (var n in nodes.EnumerateArray())
        {
            if (VrmJson.TryObj(n, "extensions", out var ex) && VrmJson.TryObj(ex, "VRMC_node_constraint", out var nc)
                && VrmJson.TryObj(nc, "constraint", out var c))
            {
                string w = $"node {i} VRMC_node_constraint";
                foreach (var p in c.EnumerateObject())
                {
                    int src = VrmJson.Int(p.Value, "source", -1, E, w);
                    if (src < 0 || src >= nodeCount || src == i) throw new VrmLoadException(E, $"{w} source {src} invalid");
                    float weight = VrmJson.Num(p.Value, "weight", 1f, E, w);
                    switch (p.Name)
                    {
                        case "roll":
                            list.Add(new VrmNodeConstraint(i, VrmConstraintKind.Roll, src, weight,
                                Enum.TryParse<VrmRollAxis>(VrmJson.Str(p.Value, "rollAxis"), out var ra) ? ra : throw new VrmLoadException(E, $"{w} rollAxis invalid"), null));
                            break;
                        case "aim":
                            list.Add(new VrmNodeConstraint(i, VrmConstraintKind.Aim, src, weight, null,
                                Enum.TryParse<VrmAimAxis>(VrmJson.Str(p.Value, "aimAxis"), out var aa) ? aa : throw new VrmLoadException(E, $"{w} aimAxis invalid")));
                            break;
                        case "rotation":
                            list.Add(new VrmNodeConstraint(i, VrmConstraintKind.Rotation, src, weight, null, null));
                            break;
                        default:
                            throw new VrmLoadException(E, $"{w} unknown constraint kind '{p.Name}'");
                    }
                }
            }
            i++;
        }
        return list;
    }
}

/// <summary>VRM 0.x extension parsing (VRM: meta, humanoid, blendShapeMaster, firstPerson, secondaryAnimation).</summary>
internal static class Vrm0Parser
{
    public static VrmMeta ReadMeta(JsonElement vrm)
    {
        VrmJson.TryObj(vrm, "meta", out var m);
        string? author = VrmJson.Str(m, "author");
        string? licence = VrmJson.Str(m, "licenseName");
        string? other = VrmJson.Str(m, "otherLicenseUrl");
        string? commercial = VrmJson.Str(m, "commercialUssageName");
        string? user = VrmJson.Str(m, "allowedUserName");
        string? reference = VrmJson.Str(m, "reference");
        bool? Allow(string n) => VrmJson.Str(m, n) switch { "Allow" => true, "Disallow" => false, _ => null };
        return new VrmMeta
        {
            Spec = VrmSpecVersion.Vrm0,
            Name = VrmJson.Str(m, "title") ?? string.Empty,
            Version = VrmJson.Str(m, "version"),
            Authors = string.IsNullOrWhiteSpace(author) ? Array.Empty<string>() : new[] { author },
            ContactInformation = VrmJson.Str(m, "contactInformation"),
            References = string.IsNullOrWhiteSpace(reference) ? Array.Empty<string>() : new[] { reference },
            OtherLicenseUrl = other,
            OtherPermissionUrl = VrmJson.Str(m, "otherPermissionUrl"),
            Vrm0LicenseName = licence,
            AvatarPermission = user switch
            {
                "OnlyAuthor" => "onlyAuthor",
                "ExplicitlyLicensedPerson" => "onlySeparatelyLicensedPerson",
                "Everyone" => "everyone",
                _ => user,
            },
            CommercialUsage = commercial switch { "Allow" => "allow", "Disallow" => "disallow", _ => commercial },
            AllowExcessivelyViolentUsage = Allow("violentUssageName"),
            AllowExcessivelySexualUsage = Allow("sexualUssageName"),
            AllowsCorporateCommercialUse = commercial switch { "Allow" => true, "Disallow" => false, _ => null },
            LicenseName = VrmMetaText.LicenseNameFromVrm0(licence, other),
            LicenseUrlParameters = VrmLoader.QueryParameters(other),
            RawFields = VrmMetaText.Raw(m),
        };
    }

    public static VrmHumanoid ReadHumanoid(JsonElement vrm, int nodeCount)
    {
        var map = new Dictionary<VrmHumanBone, int>();
        if (VrmJson.TryObj(vrm, "humanoid", out var h) && VrmJson.TryArr(h, "humanBones", out var bones))
        {
            foreach (var b in bones.EnumerateArray())
            {
                string? name = VrmJson.Str(b, "bone");
                int node = VrmJson.Int(b, "node", -1, VrmLoadError.InvalidHumanoid, "humanBones");
                if (name == null || node < 0) continue;
                if (node >= nodeCount) throw new VrmLoadException(VrmLoadError.InvalidHumanoid, $"humanoid bone {name} -> invalid node {node}");
                string mapped = name switch
                {
                    "leftThumbProximal" => "leftThumbMetacarpal",
                    "leftThumbIntermediate" => "leftThumbProximal",
                    "rightThumbProximal" => "rightThumbMetacarpal",
                    "rightThumbIntermediate" => "rightThumbProximal",
                    _ => name,
                };
                if (Enum.TryParse<VrmHumanBone>(mapped, ignoreCase: true, out var bone)) map[bone] = node;
            }
        }
        return new VrmHumanoid(map);
    }

    private static readonly Dictionary<string, ExpressionPreset> PresetMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["a"] = ExpressionPreset.Aa, ["i"] = ExpressionPreset.Ih, ["u"] = ExpressionPreset.Ou, ["e"] = ExpressionPreset.Ee, ["o"] = ExpressionPreset.Oh,
        ["joy"] = ExpressionPreset.Happy, ["angry"] = ExpressionPreset.Angry, ["sorrow"] = ExpressionPreset.Sad, ["fun"] = ExpressionPreset.Relaxed,
        ["blink"] = ExpressionPreset.Blink, ["blink_l"] = ExpressionPreset.BlinkLeft, ["blink_r"] = ExpressionPreset.BlinkRight,
        ["lookup"] = ExpressionPreset.LookUp, ["lookdown"] = ExpressionPreset.LookDown, ["lookleft"] = ExpressionPreset.LookLeft,
        ["lookright"] = ExpressionPreset.LookRight, ["neutral"] = ExpressionPreset.Neutral,
    };

    public static ExpressionSet ReadExpressions(JsonElement vrm, VrmMeshInfo[] meshes, VrmLoadLimits limits, List<string> notes)
    {
        var list = new List<VrmExpression>();
        var presetsSeen = new HashSet<ExpressionPreset>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in Enum.GetValues<ExpressionPreset>()) names.Add(ExpressionSet.NameOf(p));
        if (VrmJson.TryObj(vrm, "blendShapeMaster", out var bm) && VrmJson.TryArr(bm, "blendShapeGroups", out var groups))
        {
            int gi = 0;
            foreach (var g in groups.EnumerateArray())
            {
                string where = $"blendShapeGroups[{gi}]";
                string groupName = VrmJson.Str(g, "name") ?? $"group_{gi}";
                string presetName = VrmJson.Str(g, "presetName") ?? "unknown";
                ExpressionPreset? preset = PresetMap.TryGetValue(presetName, out var pr) ? pr : null;
                var binds = new List<MorphTargetBind>();
                if (VrmJson.TryArr(g, "binds", out var bs))
                    foreach (var b in bs.EnumerateArray())
                    {
                        int mesh = VrmJson.Int(b, "mesh", -1, VrmLoadError.InvalidExpression, where);
                        int index = VrmJson.Int(b, "index", -1, VrmLoadError.InvalidExpression, where);
                        float w = VrmJson.Num(b, "weight", 100f, VrmLoadError.InvalidExpression, where);
                        if (mesh < 0 || mesh >= meshes.Length) throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} binds invalid mesh {mesh}");
                        if (index < 0 || index >= meshes[mesh].MorphTargetNames.Count)
                            throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} binds morph {index} of mesh {mesh} ({meshes[mesh].MorphTargetNames.Count} targets)");
                        if (w < 0f || w > 100f) throw new VrmLoadException(VrmLoadError.InvalidExpression, $"{where} bind weight {w} outside 0..100");
                        binds.Add(new MorphTargetBind(mesh, index, w / 100f));
                    }
                int materialValues = VrmJson.ArrLen(g, "materialValues");
                bool binary = VrmJson.Bool(g, "isBinary") ?? false;
                if (preset is { } p0)
                {
                    if (!presetsSeen.Add(p0))
                    {
                        notes.Add($"expressions: second 0.x group for preset '{presetName}' ('{groupName}') ignored");
                        gi++; continue;
                    }
                    list.Add(new VrmExpression(ExpressionSet.NameOf(p0), p0, binary, ExpressionOverride.None, ExpressionOverride.None, ExpressionOverride.None, binds, materialValues, 0));
                }
                else
                {
                    if (!presetName.Equals("unknown", StringComparison.OrdinalIgnoreCase))
                        notes.Add($"expressions: 0.x preset '{presetName}' has no VRM 1.0 equivalent; kept as custom '{groupName}'");
                    if (!names.Add(groupName))
                    {
                        notes.Add($"expressions: 0.x custom group '{groupName}' duplicates an existing name; ignored");
                        gi++; continue;
                    }
                    list.Add(new VrmExpression(groupName, null, binary, ExpressionOverride.None, ExpressionOverride.None, ExpressionOverride.None, binds, materialValues, 0));
                }
                gi++;
            }
        }
        if (list.Count > limits.MaxExpressions) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{list.Count} expressions");
        try { return new ExpressionSet(list); }
        catch (ArgumentException e) { throw new VrmLoadException(VrmLoadError.InvalidExpression, e.Message, e); }
    }

    public static VrmLookAt ReadLookAt(JsonElement vrm, List<string> notes)
    {
        if (!VrmJson.TryObj(vrm, "firstPerson", out var fp)) return VrmLookAt.Default(VrmLookAtType.Bone);
        var type = VrmJson.Str(fp, "lookAtTypeName") switch
        {
            "BlendShape" => VrmLookAtType.Expression,
            _ => VrmLookAtType.Bone,
        };
        float defScale = type == VrmLookAtType.Bone ? 10f : 1f;
        bool curves = false;
        VrmRangeMap Map(string n)
        {
            if (!VrmJson.TryObj(fp, n, out var m)) return new VrmRangeMap(90f, defScale);
            if (VrmJson.ArrLen(m, "curve") > 0) curves = true;
            return new VrmRangeMap(VrmJson.Num(m, "xRange", 90f, VrmLoadError.Malformed, n), VrmJson.Num(m, "yRange", defScale, VrmLoadError.Malformed, n));
        }
        var off = VrmJson.Vec3Object(fp, "firstPersonBoneOffset", Vector3.Zero, VrmLoadError.Malformed, "firstPerson");
        var la = new VrmLookAt(type, new Vector3(off.X, off.Y, -off.Z),
            Map("lookAtHorizontalInner"), Map("lookAtHorizontalOuter"), Map("lookAtVerticalDown"), Map("lookAtVerticalUp"));
        if (curves) notes.Add("lookAt (0.x): degreeMap curves reduced to xRange/yRange (linear); curve shape not evaluated");
        return la;
    }

    public static VrmSpringBoneData ReadSpringBones(JsonElement vrm, IReadOnlyList<SkeletonNode> nodes, int[] order, int[] subtreeEnd,
        Quaternion fileToScene, VrmLoadLimits limits)
    {
        if (!VrmJson.TryObj(vrm, "secondaryAnimation", out var sa)) return VrmSpringBoneData.Empty(VrmSpecVersion.Vrm0);
        const VrmLoadError E = VrmLoadError.InvalidSpringBone;
        static Vector3 UnityToGltf(Vector3 v) => new(v.X, v.Y, -v.Z);
        var colliders = new List<VrmCollider>();
        var groups = new List<VrmColliderGroup>();
        if (VrmJson.TryArr(sa, "colliderGroups", out var cgs))
        {
            int gi = 0;
            foreach (var g in cgs.EnumerateArray())
            {
                string w = $"secondaryAnimation.colliderGroups[{gi}]";
                int node = VrmJson.Int(g, "node", -1, E, w);
                if (node < 0 || node >= nodes.Count) throw new VrmLoadException(E, $"{w} invalid node {node}");
                var idx = new List<int>();
                if (VrmJson.TryArr(g, "colliders", out var cs))
                    foreach (var c in cs.EnumerateArray())
                    {
                        float r = VrmJson.Num(c, "radius", 0f, E, w);
                        if (r < 0f) throw new VrmLoadException(E, $"{w} negative radius");
                        idx.Add(colliders.Count);
                        colliders.Add(new VrmCollider(node, VrmColliderShape.Sphere, UnityToGltf(VrmJson.Vec3Object(c, "offset", Vector3.Zero, E, w)), r, Vector3.Zero));
                    }
                groups.Add(new VrmColliderGroup($"colliderGroup_{gi}", idx));
                gi++;
            }
        }
        if (colliders.Count > limits.MaxColliders) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{colliders.Count} colliders");

        var children = new List<int>[nodes.Count];
        for (int i = 0; i < nodes.Count; i++) children[i] = new List<int>();
        for (int i = 0; i < nodes.Count; i++) if (nodes[i].ParentIndex >= 0) children[nodes[i].ParentIndex].Add(i);

        var springs = new List<VrmSpring>();
        var used = new HashSet<int>();
        int jointTotal = 0;
        if (VrmJson.TryArr(sa, "boneGroups", out var bgs))
        {
            int gi = 0;
            foreach (var g in bgs.EnumerateArray())
            {
                string w = $"secondaryAnimation.boneGroups[{gi}]";
                float stiff = VrmJson.Num(g, "stiffiness", 1f, E, w);
                float grav = VrmJson.Num(g, "gravityPower", 0f, E, w);
                var dir = Vector3.Transform(UnityToGltf(VrmJson.Vec3Object(g, "gravityDir", new Vector3(0, -1, 0), E, w)), fileToScene);
                float drag = VrmJson.Num(g, "dragForce", 0.4f, E, w);
                float hit = VrmJson.Num(g, "hitRadius", 0.02f, E, w);
                int center = VrmJson.Int(g, "center", -1, E, w);
                if (center >= nodes.Count || center < -1) throw new VrmLoadException(E, $"{w} invalid center {center}");
                var cgIdx = Vrm1Parser.Indices(g, "colliderGroups", groups.Count, w);
                string comment = VrmJson.Str(g, "comment") ?? $"boneGroup_{gi}";
                if (VrmJson.TryArr(g, "bones", out var bones))
                {
                    foreach (var b in bones.EnumerateArray())
                    {
                        if (b.ValueKind != JsonValueKind.Number || !b.TryGetInt32(out int rootNode) || rootNode < 0 || rootNode >= nodes.Count)
                            throw new VrmLoadException(E, $"{w}.bones has invalid node {b.GetRawText()}");
                        foreach (var chain in SplitTree(rootNode, children, used))
                        {
                            var joints = chain.Select(n => new VrmSpringJoint(n, hit, stiff, grav, dir, drag)).ToList();
                            jointTotal += joints.Count;
                            springs.Add(new VrmSpring($"{comment}/{nodes[chain[0]].Name}", joints, cgIdx, center, Vrm0VirtualTail));
                        }
                    }
                }
                gi++;
            }
        }
        if (jointTotal > limits.MaxSpringJoints) throw new VrmLoadException(VrmLoadError.LimitExceeded, $"{jointTotal} spring joints");
        return new VrmSpringBoneData(colliders, groups, springs, VrmSpecVersion.Vrm0);
    }

    private const float Vrm0VirtualTail = 0.07f;

    /// <summary>Splits the subtree at <paramref name="root"/> into ancestor-ordered chains (first child continues the chain,
    /// every other child starts a new chain emitted after the current one). Nodes already used by an earlier group are skipped.</summary>
    private static List<List<int>> SplitTree(int root, List<int>[] children, HashSet<int> used)
    {
        var result = new List<List<int>>();
        var starts = new Queue<int>();
        starts.Enqueue(root);
        while (starts.Count > 0)
        {
            int s = starts.Dequeue();
            var chain = new List<int>();
            int cur = s;
            while (true)
            {
                if (!used.Add(cur)) break;
                chain.Add(cur);
                var ch = children[cur];
                if (ch.Count == 0) break;
                for (int k = 1; k < ch.Count; k++) starts.Enqueue(ch[k]);
                cur = ch[0];
            }
            if (chain.Count > 0) result.Add(chain);
        }
        return result;
    }
}
