using VAANI.Render.Animation;
using VAANI.Render.Model;
using VAANI.Tests.Render.Fixtures;

namespace VAANI.Tests.Render.Animation;

/// <summary>Locates base.glb (walk up to Vaani.sln) and writes the synthetic rig fixtures into one temp folder per process.</summary>
internal static class AnimationTestAssets
{
    private static readonly Lazy<string> RepoRoot = new(() =>
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vaani.sln"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException($"Vaani.sln not found above {AppContext.BaseDirectory}");
    });

    private static readonly Lazy<string> FixtureDir = new(() =>
    {
        var d = Path.Combine(Path.GetTempPath(), "vaani_w3dc_fixtures_" + Environment.ProcessId);
        Directory.CreateDirectory(d);
        return d;
    });

    public static string BaseGlbPath
    {
        get
        {
            var p = Path.Combine(RepoRoot.Value, "src", "VAANI.Render", "Assets", "avatar", "base.glb");
            if (!File.Exists(p)) throw new FileNotFoundException("base.glb asset missing", p);
            return p;
        }
    }

    public static readonly SyntheticRigOptions JawOnly = new(IncludeJawBone: true, IncludeEyelidBones: false, IncludeMorphTargets: false);
    public static readonly SyntheticRigOptions EyelidsOnly = new(IncludeJawBone: false, IncludeEyelidBones: true, IncludeMorphTargets: false);
    public static readonly SyntheticRigOptions MorphsOnly = new(IncludeJawBone: false, IncludeEyelidBones: false, IncludeMorphTargets: true);
    public static readonly SyntheticRigOptions Bare = new(IncludeJawBone: false, IncludeEyelidBones: false, IncludeMorphTargets: false);

    public static string Fixture(SyntheticRigOptions options)
    {
        lock (FixtureDir)
        {
            return SyntheticRigGlb.Write(FixtureDir.Value, options);
        }
    }

    private static readonly Lazy<AvatarModel> BaseModelLazy = new(() => GltfAvatarLoader.Load(BaseGlbPath));
    public static AvatarModel BaseModel => BaseModelLazy.Value;

    public static AvatarModel LoadFixture(SyntheticRigOptions options) => GltfAvatarLoader.Load(Fixture(options));

    public static AvatarAnimator Animator(AvatarModel model) =>
        new(model.Skeleton, RigMap.Resolve(model), model.MorphTargetNames.Count);
}
