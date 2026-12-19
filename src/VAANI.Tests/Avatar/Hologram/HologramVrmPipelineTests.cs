using System.Numerics;
using VAANI.Avatar;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Hologram;
using VAANI.Render.Physics;
using VAANI.Render.Vrm;
using VAANI.Tests.Avatar.Vrm;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Hologram;

/// <summary>A fact skipped with an honest reason when a dev-only model (dev-assets/ is gitignored) is not on this machine.</summary>
public sealed class HologramDevModelFactAttribute : FactAttribute
{
    public HologramDevModelFactAttribute(string relativePath)
    {
        if (HologramDevModels.Find(relativePath) is null)
            Skip = $"dev-only model '{relativePath}' is not present on this machine (dev-assets/ is gitignored); test skipped.";
    }
}

internal static class HologramDevModels
{
    public const string SeedSan = "Seed-san/Seed-san.vrm";
    public const string VRoid = "VRoid-pixiv/2818922592115760586.vrm";

    public static string? Find(string relative, [System.Runtime.CompilerServices.CallerFilePath] string thisFile = "")
    {
        foreach (var start in new[] { AppContext.BaseDirectory, Path.GetDirectoryName(thisFile) ?? "" })
        {
            var dir = start.Length == 0 ? null : new DirectoryInfo(start);
            while (dir is not null)
            {
                var p = Path.Combine(dir.FullName, "dev-assets", relative);
                if (File.Exists(p)) return p;
                dir = dir.Parent;
            }
        }
        return null;
    }
}

/// <summary>
/// The hologram as the VRM render pipeline of <see cref="AvatarRenderer"/> (WARP): synthetic VRM 1.0 and 0.x models generated in
/// the test, plus the real dev models when present. Covers integration, spring-bone hair motion through the scene, mouth
/// readability in bust framing, E-STOP stillness, allocation and leaks.
/// </summary>
public sealed class HologramVrmPipelineTests
{
    private readonly ITestOutputHelper _out;
    public HologramVrmPipelineTests(ITestOutputHelper output) => _out = output;

    private sealed class Rig : IDisposable
    {
        public readonly AvatarRenderer Renderer;
        public readonly HologramControl Control = new();
        public IReadOnlyList<IAvatarNodeSolver> Solvers = Array.Empty<IAvatarNodeSolver>();
        private readonly string? _temp;

        public Rig(string path, int w, int h, HologramQuality q = HologramQuality.Medium, bool temp = false)
        {
            _temp = temp ? path : null;
            Control.Settings = new HologramSettings(q);
            Renderer = new AvatarRenderer(new AvatarRendererOptions
            {
                Device = DevicePreference.Warp,
                PipelineFactory = d => new HologramPipeline(d, Control),
                NodeSolverFactory = s => Solvers = HologramPipeline.CreateNodeSolvers(s, Control),
            });
            Renderer.Initialize(path, w, h);
        }

        public static Rig Synthetic(bool vrm1, int w = 120, int h = 200, HologramQuality q = HologramQuality.Medium) =>
            new(SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = vrm1, LookAtBone = !vrm1 })), w, h, q, temp: true);

        public HologramPipeline Pipeline => (HologramPipeline)Renderer.Pipeline!;
        public IAvatarScene Scene => Renderer.Scene!;
        public byte[] Shot() { Renderer.RenderToTexture(); return Renderer.ReadbackBgra(); }

        public void Dispose()
        {
            Renderer.Dispose();
            if (_temp is not null) try { File.Delete(_temp); } catch (IOException) { }
        }
    }

    private static void Save(string name, byte[] px, int w, int h)
    {
        var dir = Environment.GetEnvironmentVariable("VAANI_RENDER_OUT");
        if (!string.IsNullOrWhiteSpace(dir)) HologramPng.Write(Path.Combine(dir, name + ".png"), px, w, h);
    }

    private static int HairTip(IAvatarScene scene)
    {
        var springs = scene.Model.SpringBones.Springs;
        var last = springs[0].Joints[^1];
        return last.Node;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void SyntheticVrm_RendersHologram_AndHairFollowsPhysics(bool vrm1)
    {
        using var rig = Rig.Synthetic(vrm1);
        Assert.Equal(DeviceKind.Warp, rig.Renderer.DeviceKind);
        Assert.Contains(rig.Solvers, s => s is VrmSpringBoneNodeSolver);
        for (int i = 0; i < 30; i++) rig.Renderer.Update(1.0 / 30);
        var px = rig.Shot();
        Save($"holo_synth_{(vrm1 ? "vrm1" : "vrm0")}", px, 120, 200);
        var st = HologramTestScene.Stats(px);
        _out.WriteLine($"{rig.Pipeline.Diagnostics}; luma std {st.LumaStd:F1}");
        Assert.True(st.LumaStd > 8);
        Assert.Contains("eye glow billboards at humanoid eye bones", rig.Pipeline.Diagnostics); // synthetic model has no eye mesh

        // sway the body: the hair tail must lag behind the head (spring physics), and stay finite through a 1 s hitch
        var nodes = rig.Scene.Nodes;
        int tip = HairTip(rig.Scene);
        int head = rig.Scene.Model.Humanoid.NodeOf(VrmHumanBone.Head);
        Vector3 Rel() => nodes.GetWorld(tip).Translation - nodes.GetWorld(head).Translation;
        var rest = Rel();
        float maxDev = 0;
        for (int i = 0; i < 40; i++)
        {
            rig.Scene.Pose.RootOffset = new Vector3(MathF.Sin(i * 0.5f) * 0.15f, 0, 0);
            rig.Renderer.Update(i == 20 ? 1.0 : 1.0 / 30);
            var r = Rel();
            Assert.True(float.IsFinite(r.X + r.Y + r.Z), "hair tail became non-finite");
            maxDev = MathF.Max(maxDev, Vector3.Distance(r, rest));
        }
        _out.WriteLine($"max hair-tail deviation from rest {maxDev:F4} m");
        Assert.True(maxDev > 0.002f, "the hair chain must move relative to the head when the body sways");
        var spring = rig.Solvers.OfType<VrmSpringBoneNodeSolver>().Single();
        Assert.Equal(0, spring.Simulation.ResetCount);
        rig.Shot();
    }

    [Fact]
    public void Bust_MouthExpressionChangesMouthPixels()
    {
        using var rig = Rig.Synthetic(true, 256, 256);
        rig.Renderer.Framing = AvatarFraming.Bust;
        rig.Control.Settings = new HologramSettings(HologramQuality.Medium, ReduceMotion: true);
        rig.Control.EmergencyStopped = false;
        rig.Renderer.Update(1.0 / 30);
        var mouth = rig.Scene.Anchors.MouthCenter!.Value;
        // freeze time-varying effects: same scene time for both shots
        var closed = rig.Shot();
        rig.Scene.Pose.SetExpressionWeight(ExpressionPreset.Aa, 1f);
        rig.Renderer.Update(0);
        var open = rig.Shot();
        Save("holo_synth_bust_closed", closed, 256, 256);
        Save("holo_synth_bust_aa", open, 256, 256);
        var cam = rig.Pipeline.Renderer!.Camera;
        var clip = Vector4.Transform(new Vector4(mouth, 1), cam.ViewProjection);
        int mx = (int)((clip.X / clip.W * 0.5f + 0.5f) * 256), my = (int)((0.5f - clip.Y / clip.W * 0.5f) * 256);
        var head = cam.ProjectHeadRect(256, 256);
        _out.WriteLine($"mouth at ({mx},{my}), head rect {head}");
        Assert.True(head.Height >= 110, "bust framing: the head must be large");
        int changed = 0, near = 0;
        for (int y = 0; y < 256; y++)
        for (int x = 0; x < 256; x++)
        {
            int i = (y * 256 + x) * 4;
            if (Math.Abs(closed[i] - open[i]) + Math.Abs(closed[i + 1] - open[i + 1]) + Math.Abs(closed[i + 2] - open[i + 2]) < 6) continue;
            changed++;
            if (Math.Abs(x - mx) < 40 && Math.Abs(y - my) < 40) near++;
        }
        _out.WriteLine($"changed pixels {changed}, near mouth {near}");
        Assert.True(near > 20, "opening the mouth must change pixels around the mouth");
        Assert.True(near > changed * 0.5, "the change must be concentrated around the mouth");
    }

    [Fact]
    public void EStop_FreezesTheWholeFrame()
    {
        using var rig = Rig.Synthetic(false);
        for (int i = 0; i < 10; i++) rig.Renderer.Update(1.0 / 30);
        rig.Control.EmergencyStopped = true;
        rig.Renderer.Update(1.0 / 30);
        var a = rig.Shot();
        for (int i = 0; i < 20; i++) rig.Renderer.Update(1.0 / 30);
        var b = rig.Shot();
        Assert.Equal(0.0, HologramTestScene.MeanAbsDiff(a, b));
        rig.Control.EmergencyStopped = false;
        for (int i = 0; i < 20; i++) rig.Renderer.Update(1.0 / 30);
        Assert.True(HologramTestScene.MeanAbsDiff(a, rig.Shot()) > 0.1, "released: the hologram animates again");
    }

    [Fact]
    public void FrameLoop_ThroughAvatarRenderer_IsAllocationFree()
    {
        using var rig = Rig.Synthetic(true, 64, 96, HologramQuality.Low);
        for (int i = 0; i < 20; i++) { rig.Renderer.Update(1.0 / 60); rig.Renderer.RenderToTexture(); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 600; i++) { rig.Renderer.Update(1.0 / 60); rig.Renderer.RenderToTexture(); }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        _out.WriteLine($"allocated {allocated} bytes over 600 update+render frames");
        Assert.True(allocated <= 2048, $"allocated {allocated} bytes");
    }

    [Fact]
    public void LoadUnload_50Cycles_NoGpuLeak()
    {
        var path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = true }));
        try
        {
            for (int c = 0; c < 50; c++)
            {
                var control = new HologramControl { Settings = new HologramSettings(HologramQuality.Low) };
                var r = new AvatarRenderer(new AvatarRendererOptions
                {
                    Device = DevicePreference.Warp,
                    PipelineFactory = d => new HologramPipeline(d, control),
                    NodeSolverFactory = s => HologramPipeline.CreateNodeSolvers(s, control),
                });
                r.Initialize(path, 48, 64);
                r.Update(1.0 / 30);
                r.RenderToTexture();
                Assert.True(r.LiveGpuResourceCount > 0);
                r.Dispose();
                Assert.Equal(0, r.LiveGpuResourceCount);
            }
        }
        finally { File.Delete(path); }
    }

    [HologramDevModelFact(HologramDevModels.SeedSan)]
    public void DevModel_SeedSan_Vrm1() => DevModel(HologramDevModels.SeedSan, expectEyeWhites: false);

    [HologramDevModelFact(HologramDevModels.VRoid)]
    public void DevModel_VRoid_Vrm0() => DevModel(HologramDevModels.VRoid, expectEyeWhites: true);

    private void DevModel(string relative, bool expectEyeWhites)
    {
        using var rig = new Rig(HologramDevModels.Find(relative)!, 180, 320);
        var diag = rig.Pipeline.Diagnostics;
        for (int i = 0; i < 30; i++) rig.Renderer.Update(1.0 / 30);
        var px = rig.Shot();
        diag = rig.Pipeline.Diagnostics;
        _out.WriteLine(diag);
        Save("holo_dev_" + Path.GetFileNameWithoutExtension(relative), px, 180, 320);
        Assert.True(HologramTestScene.Stats(px).LumaStd > 8);
        Assert.Contains("hair", diag);
        Assert.DoesNotContain("no Eye-tagged mesh", diag);
        Assert.DoesNotContain("no Hair-tagged mesh", diag);
        Assert.Contains("eye glow on", diag);                       // iris meshes glow (depth-correct), no billboards
        Assert.Equal(expectEyeWhites, diag.Contains("eye-white meshes not glowing"));

        var spring = rig.Solvers.OfType<VrmSpringBoneNodeSolver>().Single();
        _out.WriteLine($"spring segments {spring.Simulation.SegmentCount}, chains {spring.Simulation.ChainCount}, colliders {spring.Simulation.ColliderCount}");
        Assert.True(spring.Simulation.SegmentCount > 5);
        double worst = 0;
        for (int i = 0; i < 300; i++)
        {
            rig.Scene.Pose.RootOffset = new Vector3(MathF.Sin(i * 0.3f) * 0.1f, 0, MathF.Cos(i * 0.21f) * 0.05f);
            rig.Renderer.Update(i % 100 == 50 ? 1.0 : 1.0 / 60);
            worst = Math.Max(worst, spring.LastSolveMilliseconds);
            for (int n = 0; n < rig.Scene.Nodes.NodeCount; n++)
            {
                var t = rig.Scene.Nodes.GetWorld(n).Translation;
                Assert.True(float.IsFinite(t.X + t.Y + t.Z), $"node {n} non-finite at frame {i}");
            }
        }
        Assert.Equal(0, spring.Simulation.ResetCount);
        _out.WriteLine($"worst spring solve {worst:F3} ms (incl. 1 s hitches, WARP machine load)");
        Assert.True(worst < 5.0, "spring solve must stay small even after a 1 s hitch");
    }
}
