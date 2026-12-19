using System.Text;
using VAANI.Render.Model;

namespace VAANI.Render.Animation;

/// <summary>Skeleton roles the procedural animation drives.</summary>
public enum RigRole
{
    Hips,
    Spine,
    Spine1,
    Spine2,
    Neck,
    Head,
    Jaw,
    LeftEyelid,
    RightEyelid,
    LeftBrow,
    RightBrow,
    LeftShoulder,
    RightShoulder
}

/// <summary>One morph channel of a recipe: any of the candidate names (normalised, exact) at the given weight.</summary>
public sealed record MorphDrive(IReadOnlyList<string> Candidates, float Weight);

/// <summary>A complete way of producing a shape from morphs (e.g. the VRM way or the ARKit way). Applies only when every channel is found.</summary>
public sealed record MorphRecipe(string Convention, IReadOnlyList<MorphDrive> Channels);

/// <summary>How a viseme id drives the face: ordered morph recipes (first one fully present wins) and a jaw-open scale (0..1 of <see cref="RigMap.JawOpenMaxDegrees"/>).</summary>
public sealed record VisemeDrive(string VisemeId, IReadOnlyList<MorphRecipe> Recipes, float JawOpenScale);

/// <summary>
/// Data-driven rig mapping. Bone and morph names are matched by NORMALISED EXACT name: lower-case, known rig prefixes
/// (mixamorig:, J_Bip_C_ / J_Bip_L_ / J_Bip_R_, DEF-, Armature|, Bip01, CC_Base_) and side suffixes (.L / _R) folded,
/// separators (_ - . space) removed, then compared with string equality against the candidate table.
/// There is no substring matching anywhere: "JawlineDecor" is not "Jaw", "HeadTop_End" is not "Head".
/// </summary>
public static class RigMap
{
    /// <summary>Jaw rotation (degrees, about model +X = chin down) at jaw-open 1.0.</summary>
    public const float JawOpenMaxDegrees = 18f;

    /// <summary>Eyelid rotation (degrees, about model +X = lid down) at blink 1.0.</summary>
    public const float EyelidCloseDegrees = 30f;

    /// <summary>Viseme ids produced by AvatarStateMachine.TextToVisemeTimeline.</summary>
    public static readonly IReadOnlyList<string> VisemeIds = ["aa", "ee", "ih", "oh", "ou", "pp", "ff", "sil"];

    /// <summary>Role -> candidate names, already in normalised form.</summary>
    public static readonly IReadOnlyDictionary<RigRole, IReadOnlyList<string>> RoleCandidates =
        new Dictionary<RigRole, IReadOnlyList<string>>
        {
            [RigRole.Hips] = ["hips", "hip", "pelvis"],
            [RigRole.Spine] = ["spine", "spine01", "spinelower", "abdomen"],
            [RigRole.Spine1] = ["spine1", "spine02", "chest", "spinemiddle"],
            [RigRole.Spine2] = ["spine2", "spine03", "upperchest", "chestupper", "spineupper"],
            [RigRole.Neck] = ["neck", "neck1", "neck01"],
            [RigRole.Head] = ["head"],
            [RigRole.Jaw] = ["jaw", "jawbone", "jawroot", "lowerjaw", "jawlower", "mandible"],
            [RigRole.LeftEyelid] = ["lefteyelid", "lefteyelidupper", "leftuppereyelid", "lefteyelidup", "leftlid", "leftupperlid"],
            [RigRole.RightEyelid] = ["righteyelid", "righteyelidupper", "rightuppereyelid", "righteyelidup", "rightlid", "rightupperlid"],
            [RigRole.LeftBrow] = ["leftbrow", "lefteyebrow", "leftbrowmid"],
            [RigRole.RightBrow] = ["rightbrow", "righteyebrow", "rightbrowmid"],
            [RigRole.LeftShoulder] = ["leftshoulder", "leftclavicle", "leftcollar"],
            [RigRole.RightShoulder] = ["rightshoulder", "rightclavicle", "rightcollar"],
        };

    private static MorphRecipe Vrm(params string[] names) => new("VRM/Oculus", [new MorphDrive(names, 1f)]);

    private static MorphRecipe Arkit(params (string Name, float Weight)[] channels) =>
        new("ARKit", channels.Select(c => new MorphDrive([c.Name], c.Weight)).ToArray());

    /// <summary>Viseme -> drive table (morph names normalised: "jawOpen" is stored as "jawopen").</summary>
    public static readonly IReadOnlyDictionary<string, VisemeDrive> VisemeDrives =
        new Dictionary<string, VisemeDrive>(StringComparer.Ordinal)
        {
            ["aa"] = new("aa", [Vrm("aa", "a"), Arkit(("jawopen", 0.7f))], 1.0f),
            ["ee"] = new("ee", [Vrm("ee", "e"), Arkit(("jawopen", 0.25f), ("mouthsmileleft", 0.4f), ("mouthsmileright", 0.4f))], 0.35f),
            ["ih"] = new("ih", [Vrm("ih", "i"), Arkit(("jawopen", 0.2f), ("mouthstretchleft", 0.3f), ("mouthstretchright", 0.3f))], 0.3f),
            ["oh"] = new("oh", [Vrm("oh", "o"), Arkit(("jawopen", 0.45f), ("mouthfunnel", 0.6f))], 0.7f),
            ["ou"] = new("ou", [Vrm("ou", "u"), Arkit(("jawopen", 0.2f), ("mouthpucker", 0.8f))], 0.4f),
            ["pp"] = new("pp", [Vrm("pp"), Arkit(("mouthclose", 0.5f))], 0.0f),
            ["ff"] = new("ff", [Vrm("ff"), Arkit(("mouthrolllower", 0.6f))], 0.15f),
            ["sil"] = new("sil", [], 0.0f),
        };

    /// <summary>Blink recipes: a single both-eyes morph, or a left/right pair.</summary>
    public static readonly IReadOnlyList<MorphRecipe> BlinkRecipes =
    [
        new("VRM", [new MorphDrive(["blink", "eyeblink", "blinkboth", "eyesclosed", "fcleyeclose"], 1f)]),
        new("ARKit", [new MorphDrive(["eyeblinkleft", "blinkleft", "leftblink"], 1f), new MorphDrive(["eyeblinkright", "blinkright", "rightblink"], 1f)]),
    ];

    /// <summary>Emotion face recipes (only applied when the model has the morphs). Emotions without an entry are body/head only.</summary>
    public static readonly IReadOnlyDictionary<VAANI.Avatar.AvatarEmotion, IReadOnlyList<MorphRecipe>> EmotionRecipes =
        new Dictionary<VAANI.Avatar.AvatarEmotion, IReadOnlyList<MorphRecipe>>
        {
            [VAANI.Avatar.AvatarEmotion.Happy] = [new("VRM", [new MorphDrive(["happy", "joy"], 0.7f)]), Arkit(("mouthsmileleft", 0.6f), ("mouthsmileright", 0.6f))],
            [VAANI.Avatar.AvatarEmotion.Excited] = [new("VRM", [new MorphDrive(["fun", "happy", "joy"], 1f)]), Arkit(("mouthsmileleft", 0.9f), ("mouthsmileright", 0.9f), ("browinnerup", 0.4f))],
            [VAANI.Avatar.AvatarEmotion.Surprised] = [new("VRM", [new MorphDrive(["surprised", "surprise"], 0.8f)]), Arkit(("browinnerup", 0.7f), ("eyewideleft", 0.5f), ("eyewideright", 0.5f))],
            [VAANI.Avatar.AvatarEmotion.Concerned] = [new("VRM", [new MorphDrive(["sad", "sorrow"], 0.6f)]), Arkit(("browinnerup", 0.5f), ("mouthfrownleft", 0.3f), ("mouthfrownright", 0.3f))],
            [VAANI.Avatar.AvatarEmotion.Curious] = [Arkit(("browouterupleft", 0.5f), ("browouterupright", 0.2f))],
        };

    private static readonly (string Prefix, string Replacement)[] BonePrefixes =
    [
        ("j_bip_c_", ""), ("j_bip_l_", "left"), ("j_bip_r_", "right"),
        ("j_adj_c_", ""), ("j_adj_l_", "left"), ("j_adj_r_", "right"),
        ("armature|", ""), ("armature/", ""), ("def-", ""), ("def_", ""),
        ("cc_base_", ""), ("bip01_", ""), ("bip01 ", ""), ("bip001_", ""), ("bip001 ", ""),
    ];

    private static readonly string[] MorphPrefixes = ["vrc.v_", "viseme_", "blendshape1.", "blendshape.", "fcl_mth_"];

    /// <summary>Normalises a bone/node name for exact table matching (see class remarks).</summary>
    public static string NormalizeBoneName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var s = name.Trim().ToLowerInvariant();

        // mixamorig, mixamorig1, mixamorig12 ... followed by ':' or '_'
        if (s.StartsWith("mixamorig", StringComparison.Ordinal))
        {
            int i = "mixamorig".Length;
            while (i < s.Length && char.IsAsciiDigit(s[i])) i++;
            if (i < s.Length && (s[i] == ':' || s[i] == '_')) s = s[(i + 1)..];
        }
        foreach (var (prefix, replacement) in BonePrefixes)
        {
            if (s.StartsWith(prefix, StringComparison.Ordinal))
            {
                s = replacement + s[prefix.Length..];
                break;
            }
        }
        // Side prefixes "l_" / "r_" and side suffixes ".l" / "_l" / "-l" / " l".
        if (s.Length > 2 && (s[1] == '_' || s[1] == '.') && (s[0] == 'l' || s[0] == 'r'))
            s = (s[0] == 'l' ? "left" : "right") + s[2..];
        else if (s.Length > 2 && (s[^2] == '.' || s[^2] == '_' || s[^2] == '-' || s[^2] == ' ') && (s[^1] == 'l' || s[^1] == 'r'))
            s = (s[^1] == 'l' ? "left" : "right") + s[..^2];

        return StripSeparators(s);
    }

    /// <summary>Normalises a morph target name for exact table matching.</summary>
    public static string NormalizeMorphName(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        var s = name.Trim().ToLowerInvariant();
        foreach (var prefix in MorphPrefixes)
        {
            if (s.StartsWith(prefix, StringComparison.Ordinal))
            {
                s = s[prefix.Length..];
                break;
            }
        }
        return StripSeparators(s);
    }

    private static string StripSeparators(string s)
    {
        var sb = new StringBuilder(s.Length);
        foreach (var c in s)
        {
            if (c is '_' or '-' or '.' or ' ' or ':' or '|') continue;
            sb.Append(c);
        }
        return sb.ToString();
    }

    /// <summary>Finds the role for one bone name (exact normalised match), or null.</summary>
    public static RigRole? MatchRole(string boneName)
    {
        var n = NormalizeBoneName(boneName);
        foreach (var (role, candidates) in RoleCandidates)
        {
            foreach (var c in candidates)
            {
                if (string.Equals(n, c, StringComparison.Ordinal)) return role;
            }
        }
        return null;
    }

    /// <summary>Resolves a loaded model.</summary>
    public static RigBinding Resolve(AvatarModel model)
    {
        ArgumentNullException.ThrowIfNull(model);
        var names = new string[model.Skeleton.Nodes.Count];
        for (int i = 0; i < names.Length; i++) names[i] = model.Skeleton.Nodes[i].Name ?? string.Empty;
        return Resolve(names, model.MorphTargetNames, model.Counts.AnimationCount, model.Counts.JointCount);
    }

    /// <summary>
    /// Resolves raw node names (index = node index) and morph names. When several nodes map to the same role,
    /// the lowest node index wins (deterministic).
    /// </summary>
    public static RigBinding Resolve(IReadOnlyList<string> nodeNames, IReadOnlyList<string> morphNames, int animationClipCount, int jointCount)
    {
        ArgumentNullException.ThrowIfNull(nodeNames);
        ArgumentNullException.ThrowIfNull(morphNames);

        var roles = new Dictionary<RigRole, int>();
        for (int i = 0; i < nodeNames.Count; i++)
        {
            var role = MatchRole(nodeNames[i] ?? string.Empty);
            if (role is { } r && !roles.ContainsKey(r)) roles[r] = i;
        }

        var normalizedMorphs = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = 0; i < morphNames.Count; i++)
        {
            var n = NormalizeMorphName(morphNames[i] ?? string.Empty);
            if (n.Length > 0) normalizedMorphs.TryAdd(n, i);
        }

        var visemes = new Dictionary<string, BoundMorphRecipe>(StringComparer.Ordinal);
        foreach (var (id, drive) in VisemeDrives)
        {
            var bound = BindFirst(drive.Recipes, normalizedMorphs);
            if (bound is not null) visemes[id] = bound;
        }
        var blink = BindFirst(BlinkRecipes, normalizedMorphs);
        var emotions = new Dictionary<VAANI.Avatar.AvatarEmotion, BoundMorphRecipe>();
        foreach (var (emotion, recipes) in EmotionRecipes)
        {
            var bound = BindFirst(recipes, normalizedMorphs);
            if (bound is not null) emotions[emotion] = bound;
        }

        return new RigBinding(roles, morphNames.ToArray(), visemes, blink, emotions, animationClipCount, jointCount);
    }

    private static BoundMorphRecipe? BindFirst(IReadOnlyList<MorphRecipe> recipes, Dictionary<string, int> morphs)
    {
        foreach (var recipe in recipes)
        {
            if (recipe.Channels.Count == 0) continue;
            var channels = new List<(int MorphIndex, float Weight)>(recipe.Channels.Count);
            bool all = true;
            foreach (var ch in recipe.Channels)
            {
                int found = -1;
                foreach (var c in ch.Candidates)
                {
                    if (morphs.TryGetValue(c, out var idx)) { found = idx; break; }
                }
                if (found < 0) { all = false; break; }
                channels.Add((found, ch.Weight));
            }
            if (all) return new BoundMorphRecipe(recipe.Convention, channels);
        }
        return null;
    }
}

/// <summary>A recipe bound to concrete morph indices of one model.</summary>
public sealed record BoundMorphRecipe(string Convention, IReadOnlyList<(int MorphIndex, float Weight)> Channels);
