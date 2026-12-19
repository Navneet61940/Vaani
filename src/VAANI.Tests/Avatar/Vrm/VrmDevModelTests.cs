using System.Diagnostics;
using System.Numerics;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Model;
using VAANI.Render.Vrm;
using VAANI.Tests.Render.Model;
using VAANI.Tests.Render.Renderer;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Vrm;

/// <summary>Paths of the gitignored dev-only models (never committed or bundled).</summary>
internal static class DevModels
{
    public static string SeedSan => Path.Combine(ModelTestPaths.RepoRoot, "dev-assets", "Seed-san", "Seed-san.vrm");
    public static string VRoid => Path.Combine(ModelTestPaths.RepoRoot, "dev-assets", "VRoid-pixiv", "2818922592115760586.vrm");
}

/// <summary>Fact that is SKIPPED (reported as skipped, with the reason) when the dev model file is absent.</summary>
public sealed class DevModelFactAttribute : FactAttribute
{
    public DevModelFactAttribute(string which)
    {
        string path = which == "seed" ? DevModels.SeedSan : DevModels.VRoid;
        if (!File.Exists(path))
            Skip = $"dev model absent: {path} (dev-assets/ is gitignored and never committed; place the file there to run this test)";
    }
}

public class VrmDevModelTests
{
    private readonly ITestOutputHelper _out;
    public VrmDevModelTests(ITestOutputHelper output) => _out = output;

    private VrmModel Load(string path)
    {
        var sw = Stopwatch.StartNew();
        var r = VrmLoader.Load(path);
        sw.Stop();
        Assert.True(r.Success, $"{r.Error}: {r.Message}");
        var m = r.Model!;
        _out.WriteLine($"load {Path.GetFileName(path)}: {sw.ElapsedMilliseconds} ms; {m.Counts}");
        _out.WriteLine("attribution: " + m.Meta.Attribution);
        foreach (var n in m.Notes) _out.WriteLine("note: " + n);
        return m;
    }

    [DevModelFact("seed")]
    public void SeedSan_vrm1_loads_with_meta_expressions_springs_constraints()
    {
        var m = Load(DevModels.SeedSan);
        Assert.Equal(VrmSpecVersion.Vrm1, m.Spec);
        Assert.Equal("Seed-san by VirtualCast, Inc., VRM Public License 1.0", m.Meta.Attribution);
        Assert.Equal("corporation", m.Meta.CommercialUsage);
        Assert.Equal(true, m.Meta.AllowRedistribution);
        Assert.Equal("allowModificationRedistribution", m.Meta.Modification);
        Assert.Equal("required", m.Meta.CreditNotation);
        Assert.Equal(147, m.Counts.Nodes);
        Assert.Equal(5, m.Counts.Skins);
        Assert.Equal(80, m.Counts.MaxJointsPerSkin);
        Assert.Equal(43, m.Counts.MaxMorphTargetsPerMesh);
        foreach (var p in Enum.GetValues<ExpressionPreset>()) Assert.True(m.Expressions.Has(p), p.ToString());
        Assert.Empty(m.Expressions.MissingPresets);
        Assert.Equal(VrmLookAtType.Expression, m.LookAt.Type);
        Assert.Equal(9, m.SpringBones.Springs.Count);
        Assert.Equal(8, m.SpringBones.Colliders.Count);
        Assert.Equal(23, m.NodeConstraints.Count);
        var relaxed = m.Expressions[m.Expressions.IndexOf(ExpressionPreset.Relaxed)];
        Assert.Equal(ExpressionOverride.Block, relaxed.OverrideBlink);
        Assert.True(relaxed.IsBinary);
        Assert.Contains(m.Primitives, p => p.Tag == AvatarMaterialTag.Eye);
        Assert.Contains(m.Primitives, p => p.Tag == AvatarMaterialTag.Hair);
        Assert.Contains(m.Primitives, p => p.Tag == AvatarMaterialTag.Face);
        var scene = new VrmScene(m);
        Assert.NotNull(scene.Anchors.MouthCenter);
        _out.WriteLine($"anchors: {scene.Anchors}");
    }

    [DevModelFact("vroid")]
    public void VRoid_vrm0_loads_139_joint_skins_bone_lookat_and_reports_missing_surprised()
    {
        var m = Load(DevModels.VRoid);
        Assert.Equal(VrmSpecVersion.Vrm0, m.Spec);
        Assert.Equal(139, m.Counts.MaxJointsPerSkin);
        Assert.Equal(VrmLookAtType.Bone, m.LookAt.Type);
        Assert.False(m.Expressions.Has(ExpressionPreset.Surprised));
        Assert.Contains(ExpressionPreset.Surprised, m.Expressions.MissingPresets);
        foreach (var p in new[] { ExpressionPreset.Aa, ExpressionPreset.Ih, ExpressionPreset.Ou, ExpressionPreset.Ee, ExpressionPreset.Oh,
                     ExpressionPreset.Blink, ExpressionPreset.BlinkLeft, ExpressionPreset.BlinkRight, ExpressionPreset.Happy,
                     ExpressionPreset.Sad, ExpressionPreset.Angry, ExpressionPreset.Relaxed, ExpressionPreset.Neutral })
            Assert.True(m.Expressions.HasEffect(p) || p == ExpressionPreset.Neutral, p.ToString());
        Assert.True(m.Expressions.CustomNames.Count >= 1);
        Assert.True(m.SpringBones.Springs.Count >= 16);
        Assert.Equal(12, m.SpringBones.ColliderGroups.Count);
        Assert.Equal("Other", m.Meta.Vrm0LicenseName);
        Assert.False(string.IsNullOrWhiteSpace(m.Meta.Name));
        Assert.DoesNotContain('�', m.Meta.Name);
        Assert.DoesNotContain('�', string.Join("", m.Meta.Authors));
        Assert.True(m.Humanoid.Has(VrmHumanBone.LeftEye) && m.Humanoid.Has(VrmHumanBone.RightEye));
        _out.WriteLine("licence params: " + string.Join("; ", m.Meta.LicenseUrlParameters.Select(kv => kv.Key + "=" + kv.Value)));
        _out.WriteLine("custom: " + string.Join(", ", m.Expressions.CustomNames));
        var scene = new VrmScene(m);
        Assert.True(scene.Anchors.LeftEye!.Value.X > scene.Anchors.RightEye!.Value.X, "scene +X must be the avatar's left");
        Assert.True(scene.Anchors.MouthCenter!.Value.Z > scene.Anchors.Head!.Value.Z, "VRM 0.x must face +Z in scene space");
    }

    [DevModelFact("seed")]
    public void SeedSan_warp_render_mouth_changes_with_aa() => RenderMouth(DevModels.SeedSan, "seed");

    [DevModelFact("vroid")]
    public void VRoid_warp_render_mouth_changes_with_aa() => RenderMouth(DevModels.VRoid, "vroid");

    private void RenderMouth(string path, string tag)
    {
        using var r = VrmRenderTests.Create(path, AvatarFraming.Bust, 512, 512);
        r.Update(0);
        r.RenderToTexture();
        var neutral = r.ReadbackBgra();
        r.Scene!.Pose.SetExpressionWeight(ExpressionPreset.Aa, 1f);
        r.Update(0);
        r.RenderToTexture();
        var open = r.ReadbackBgra();
        var d = RenderTestSupport.Diff(neutral, open, r.Width, r.Height);
        var box = VrmRenderTests.Project(r, r.Scene.Anchors.MouthCenter!.Value, 0.05f);
        _out.WriteLine($"{tag}: diff {d.Count} px in ({d.MinX},{d.MinY})-({d.MaxX},{d.MaxY}); mouth box {box}; {r.Capabilities.Label}");
        Assert.True(d.Count > 50, $"aa changed only {d.Count} pixels");
        Assert.InRange((d.MinX + d.MaxX) / 2, box.MinX, box.MaxX);
        Assert.InRange((d.MinY + d.MaxY) / 2, box.MinY, box.MaxY);

        r.Framing = AvatarFraming.FullBody;
        r.Scene.Pose.Reset();
        r.Update(0);
        r.RenderToTexture();
        var full = r.ReadbackBgra();
        var st = RenderTestSupport.Stats(full, r.Width, r.Height);
        Assert.InRange(st.Coverage, 0.05, 0.7);
        if (RenderTestSupport.OutputDirectory is { } dir)
        {
            RenderTestSupport.WritePng(Path.Combine(dir, $"vrm_{tag}_bust_neutral.png"), neutral, r.Width, r.Height);
            RenderTestSupport.WritePng(Path.Combine(dir, $"vrm_{tag}_bust_aa.png"), open, r.Width, r.Height);
            RenderTestSupport.WritePng(Path.Combine(dir, $"vrm_{tag}_full.png"), full, r.Width, r.Height);
        }
    }

    [DevModelFact("vroid")]
    public void VRoid_bone_gaze_turns_eye_bones()
    {
        var m = Load(DevModels.VRoid);
        var s = new VrmScene(m);
        int eye = m.Humanoid.NodeOf(VrmHumanBone.LeftEye);
        var rest = s.Nodes.GetWorld(eye);
        s.Pose.GazeYawDegrees = 30f;
        s.Update(0.01);
        var fwdRest = Vector3.TransformNormal(Vector3.UnitZ, rest);
        var fwd = Vector3.TransformNormal(Vector3.UnitZ, s.Nodes.GetWorld(eye));
        _out.WriteLine($"eye forward rest {fwdRest} gaze {fwd}; outer range {m.LookAt.HorizontalOuter}");
        Assert.True(Vector3.Distance(Vector3.Normalize(fwdRest), Vector3.Normalize(fwd)) > 0.01f, "eye bone did not rotate");
    }

    /// <summary>
    /// Measurement (prints numbers, asserts only the CPU budget): scene update (pose -> morph weights -> world -> palettes) and a
    /// CPU-morph alternative (dense delta accumulation of the active targets for every morphed primitive), on each dev model.
    /// </summary>
    [DevModelFact("seed")]
    public void Measure_cpu_costs_seed() => MeasureCpu(DevModels.SeedSan);

    [DevModelFact("vroid")]
    public void Measure_cpu_costs_vroid() => MeasureCpu(DevModels.VRoid);

    private void MeasureCpu(string path)
    {
        var m = Load(path);
        var s = new VrmScene(m);
        s.SetRelaxedArms(70f);
        var ex = m.Expressions;
        int[] active = new[] { ExpressionPreset.Aa, ExpressionPreset.Blink, ExpressionPreset.Happy, ExpressionPreset.LookLeft }
            .Select(ex.IndexOf).Where(i => i >= 0).ToArray();
        for (int i = 0; i < 60; i++) s.Update(1 / 60.0);
        const int frames = 600;
        var sw = Stopwatch.StartNew();
        for (int f = 0; f < frames; f++)
        {
            foreach (int i in active) s.Pose.SetExpressionWeight(i, 0.5f + 0.4f * MathF.Sin(f * 0.1f + i));
            s.Pose.SetBoneRotationOffset(VrmHumanBone.Head, Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.1f * MathF.Sin(f * 0.05f)));
            s.Update(1 / 60.0);
        }
        double updateMs = sw.Elapsed.TotalMilliseconds / frames;

        // CPU morph alternative: what a CPU path would do per frame before uploading dynamic vertex buffers.
        var morphed = m.Primitives.Where(p => p.Morphs != null).ToArray();
        var outPos = morphed.Select(p => new Vector3[p.Vertices.Length]).ToArray();
        var outNrm = morphed.Select(p => new Vector3[p.Vertices.Length]).ToArray();
        int activeTargets = 0;
        sw.Restart();
        for (int f = 0; f < frames; f++)
        {
            for (int k = 0; k < morphed.Length; k++)
            {
                var p = morphed[k];
                var w = s.GetMeshMorphWeights(p.MeshIndex);
                int vc = p.Vertices.Length;
                var dp = outPos[k]; var dn = outNrm[k];
                for (int v = 0; v < vc; v++) { dp[v] = p.Vertices[v].Position; dn[v] = p.Vertices[v].Normal; }
                for (int t = 0; t < w.Length; t++)
                {
                    float wt = w[t];
                    if (wt == 0f) continue;
                    if (f == 0) activeTargets++;
                    var pd = p.Morphs!.PositionDeltas.AsSpan(t * vc, vc);
                    var nd = p.Morphs.NormalDeltas.AsSpan(t * vc, vc);
                    for (int v = 0; v < vc; v++) { dp[v] += wt * pd[v]; dn[v] += wt * nd[v]; }
                }
            }
        }
        double cpuMorphMs = sw.Elapsed.TotalMilliseconds / frames;
        int morphedVerts = morphed.Sum(p => p.Vertices.Length);
        _out.WriteLine($"{Path.GetFileName(path)}: VrmScene.Update {updateMs:F4} ms/frame (expressions+bones+world+{m.Skins.Count} palettes); " +
                       $"CPU-morph alternative {cpuMorphMs:F4} ms/frame over {morphedVerts} morphed vertices, {activeTargets} active target-primitive pairs " +
                       "(excludes the dynamic vertex-buffer upload a CPU path would add)");
        Assert.True(updateMs < 1.0, $"VrmScene.Update {updateMs:F3} ms exceeds the 1 ms CPU budget");
    }

    /// <summary>Frame time on WARP and (only when VAANI_MEASURE_HW=1) on the hardware adapter, presence-panel size 360x640.</summary>
    [DevModelFact("seed")]
    public void Measure_frame_time_seed() => MeasureFrames(DevModels.SeedSan);

    [DevModelFact("vroid")]
    public void Measure_frame_time_vroid() => MeasureFrames(DevModels.VRoid);

    private void MeasureFrames(string path)
    {
        var prefs = new List<DevicePreference> { DevicePreference.Warp };
        if (Environment.GetEnvironmentVariable("VAANI_MEASURE_HW") == "1") prefs.Add(DevicePreference.Hardware);
        foreach (var pref in prefs)
        {
            using var r = new AvatarRenderer(new AvatarRendererOptions { Device = pref, Framing = AvatarFraming.FullBody });
            r.Initialize(path, 360, 640);
            for (int i = 0; i < 10; i++) { r.Update(1 / 60.0); r.RenderToTexture(); }
            r.ReadbackBgra();
            int frames = pref == DevicePreference.Warp ? 60 : 600;
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++)
            {
                r.Scene!.Pose.SetExpressionWeight(ExpressionPreset.Aa, (i % 20) / 20f);
                r.Update(1 / 60.0);
                r.RenderToTexture();
            }
            r.ReadbackBgra(); // forces GPU completion
            double ms = sw.Elapsed.TotalMilliseconds / frames;
            _out.WriteLine($"{Path.GetFileName(path)} {r.DeviceKind} ({r.AdapterName}) 360x640 {r.SampleCount}x MSAA lit pipeline: {ms:F3} ms/frame (CPU submit + GPU, readback once at the end)");
        }
    }
}
