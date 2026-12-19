using VAANI.Avatar;

namespace VAANI.Render.Animation;

/// <summary>
/// What <see cref="RigMap.Resolve(VAANI.Render.Model.AvatarModel)"/> found on one model: role -> node index,
/// bound viseme / blink / emotion morph recipes, and the honest capabilities derived from them.
/// </summary>
public sealed class RigBinding
{
    /// <summary>Exact label for a model with no face rig at all (no jaw, eyelids, brows or usable morphs).</summary>
    public const string NoFaceRigLabel = "interim bone-driven: body/head poses only - no lip-sync, no blink (asset has no face rig)";

    private readonly Dictionary<RigRole, int> _roles;

    public RigBinding(
        IReadOnlyDictionary<RigRole, int> roles,
        IReadOnlyList<string> morphNames,
        IReadOnlyDictionary<string, BoundMorphRecipe> visemeMorphs,
        BoundMorphRecipe? blinkMorphs,
        IReadOnlyDictionary<AvatarEmotion, BoundMorphRecipe> emotionMorphs,
        int animationClipCount,
        int jointCount)
    {
        _roles = new Dictionary<RigRole, int>(roles);
        MorphNames = morphNames;
        VisemeMorphs = visemeMorphs;
        BlinkMorphs = blinkMorphs;
        EmotionMorphs = emotionMorphs;
        AnimationClipCount = animationClipCount;
        JointCount = jointCount;

        HasJawBone = HasRole(RigRole.Jaw);
        HasEyelidBones = HasRole(RigRole.LeftEyelid) || HasRole(RigRole.RightEyelid);
        HasExpressionBones = HasRole(RigRole.LeftBrow) || HasRole(RigRole.RightBrow);
        bool anyVisemeMorph = visemeMorphs.Any(kv => kv.Key != "sil" && kv.Value.Channels.Count > 0);
        LipSync = anyVisemeMorph ? LipSyncMode.MorphVisemes : HasJawBone ? LipSyncMode.JawBone : LipSyncMode.None;
        CanBlink = HasEyelidBones || blinkMorphs is not null;
        Capabilities = new AvatarCapabilities(
            HasMorphTargets: morphNames.Count > 0,
            MorphTargetCount: morphNames.Count,
            HasJawBone: HasJawBone,
            HasEyelidBones: HasEyelidBones,
            HasExpressionBones: HasExpressionBones,
            AnimationClipCount: animationClipCount,
            JointCount: jointCount,
            LipSync: LipSync,
            CanBlink: CanBlink,
            Label: BuildLabel());
    }

    public IReadOnlyDictionary<RigRole, int> Roles => _roles;
    public IReadOnlyList<string> MorphNames { get; }
    public IReadOnlyDictionary<string, BoundMorphRecipe> VisemeMorphs { get; }
    public BoundMorphRecipe? BlinkMorphs { get; }
    public IReadOnlyDictionary<AvatarEmotion, BoundMorphRecipe> EmotionMorphs { get; }
    public int AnimationClipCount { get; }
    public int JointCount { get; }
    public bool HasJawBone { get; }
    public bool HasEyelidBones { get; }
    public bool HasExpressionBones { get; }
    public LipSyncMode LipSync { get; }
    public bool CanBlink { get; }
    public AvatarCapabilities Capabilities { get; }

    public bool HasRole(RigRole role) => _roles.ContainsKey(role);

    /// <summary>Node index for the role, or -1 when the model has no such bone.</summary>
    public int NodeOf(RigRole role) => _roles.TryGetValue(role, out var i) ? i : -1;

    /// <summary>Why blinking is off, or null when it is on.</summary>
    public string? BlinkDisabledReason => CanBlink ? null : "no eyelid bones and no blink morph target on this asset";

    private string BuildLabel()
    {
        string label;
        if (LipSync == LipSyncMode.None && !CanBlink && !HasExpressionBones && EmotionMorphs.Count == 0)
        {
            label = NoFaceRigLabel;
        }
        else
        {
            var lip = LipSync switch
            {
                LipSyncMode.MorphVisemes => $"lip-sync by viseme morphs ({VisemeMorphs.Count(kv => kv.Key != "sil")} of 7 visemes bound)",
                LipSyncMode.JawBone => "jaw-flap from viseme weight (jaw bone only, not per-viseme lip-sync)",
                _ => "no lip-sync (no jaw bone, no viseme morphs)",
            };
            var blink = !CanBlink ? "no blink" : HasEyelidBones ? "blink by eyelid bones" : "blink by morph";
            var face = HasExpressionBones || EmotionMorphs.Count > 0 ? ", face expressions" : string.Empty;
            label = $"rigged: body/head poses, {lip}, {blink}{face}";
        }
        if (!HasRole(RigRole.Head))
            label += "; no Head joint found - camera framed from the top of the bind bounds";
        if (AnimationClipCount > 0)
            label += $"; {AnimationClipCount} animation clip(s) in the asset are not sampled (procedural animation only)";
        return label;
    }
}
