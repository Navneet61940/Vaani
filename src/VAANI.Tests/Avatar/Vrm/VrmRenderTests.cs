using System.Numerics;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Vrm;
using VAANI.Tests.Render.Renderer;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Avatar.Vrm;

/// <summary>WARP renders of the synthetic VRM through <see cref="AvatarRenderer"/> (VRM mode, built-in lit pipeline).</summary>
public class VrmRenderTests
{
    private readonly ITestOutputHelper _out;
    public VrmRenderTests(ITestOutputHelper output) => _out = output;

    internal static AvatarRenderer Create(string path, AvatarFraming framing, int w, int h, Func<IAvatarScene, IAvatarPoseDriver>? driver = null)
    {
        var r = new AvatarRenderer(new AvatarRendererOptions { Device = DevicePreference.Warp, Framing = framing, PoseDriverFactory = driver });
        try { r.Initialize(path, w, h); }
        catch { r.Dispose(); throw; }
        return r;
    }

    internal static (int MinX, int MinY, int MaxX, int MaxY) Project(AvatarRenderer r, Vector3 center, float halfSize)
    {
        var vp = r.ViewProjection;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = int.MinValue, maxY = int.MinValue;
        for (int i = 0; i < 8; i++)
        {
            var c = center + new Vector3((i & 1) == 0 ? -halfSize : halfSize, (i & 2) == 0 ? -halfSize : halfSize, (i & 4) == 0 ? -halfSize : halfSize);
            var p = RenderTestSupport.ToPixel(c, vp, r.Width, r.Height);
            minX = Math.Min(minX, (int)MathF.Floor(p.X)); minY = Math.Min(minY, (int)MathF.Floor(p.Y));
            maxX = Math.Max(maxX, (int)MathF.Ceiling(p.X)); maxY = Math.Max(maxY, (int)MathF.Ceiling(p.Y));
        }
        return (minX, minY, maxX, maxY);
    }

    [Fact]
    public void Vrm_renders_non_empty_non_uniform_on_warp_for_both_specs()
    {
        foreach (bool v1 in new[] { true, false })
        {
            string path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { Vrm1 = v1 }));
            try
            {
                using var r = Create(path, AvatarFraming.FullBody, 192, 256);
                Assert.Equal(AvatarModelKind.Vrm, r.ModelKind);
                Assert.Equal(DeviceKind.Warp, r.DeviceKind);
                r.Update(1 / 60.0);
                r.RenderToTexture();
                var px = r.ReadbackBgra();
                var st = RenderTestSupport.Stats(px, r.Width, r.Height);
                _out.WriteLine($"vrm1={v1}: coverage {st.Coverage:P1}, lum sd {st.LuminanceStdDev:F1}");
                Assert.InRange(st.Coverage, 0.03, 0.8);
                Assert.True(st.LuminanceStdDev > 3, "uniform image");
                Assert.Contains(v1 ? "VRM 1.0" : "VRM 0.x", r.Capabilities.Label);
                Assert.Contains("face not animated", r.Capabilities.Label);
                Assert.Equal(LipSyncMode.MorphVisemes, r.Capabilities.LipSync);
                Assert.True(r.Capabilities.CanBlink);
                Assert.Throws<InvalidOperationException>(() => r.Binding);
                if (RenderTestSupport.OutputDirectory is { } dir) RenderTestSupport.WritePng(Path.Combine(dir, $"vrm_synth_{(v1 ? "1" : "0")}.png"), px, r.Width, r.Height);
            }
            finally { File.Delete(path); }
        }
    }

    [Fact]
    public void Aa_expression_changes_pixels_only_in_the_mouth_region()
    {
        string path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build());
        try
        {
            using var r = Create(path, AvatarFraming.Bust, 256, 256);
            r.Update(0);
            r.RenderToTexture();
            var neutral = r.ReadbackBgra();
            Assert.True(r.Scene!.Pose.SetExpressionWeight(ExpressionPreset.Aa, 1f));
            r.Update(0);
            r.RenderToTexture();
            var open = r.ReadbackBgra();
            var d = RenderTestSupport.Diff(neutral, open, r.Width, r.Height);
            // The synthetic head is a coarse 12x16 sphere: moving the mouth vertices re-shades the neighbouring big triangles, so the
            // allowed box is 8 cm around the mouth centre; the eye line (5 cm above the head centre region) must stay untouched.
            var box = Project(r, r.Scene.Anchors.MouthCenter!.Value, 0.08f);
            var eye = RenderTestSupport.ToPixel(r.Scene.Anchors.LeftEye!.Value, r.ViewProjection, r.Width, r.Height);
            Assert.True(d.MinY > eye.Y, $"diff reaches the eye line (minY {d.MinY}, eye y {eye.Y})");
            _out.WriteLine($"diff {d.Count} px in ({d.MinX},{d.MinY})-({d.MaxX},{d.MaxY}); mouth box ({box.MinX},{box.MinY})-({box.MaxX},{box.MaxY})");
            Assert.True(d.Count > 30, $"only {d.Count} pixels changed");
            Assert.InRange(d.MinX, box.MinX, box.MaxX);
            Assert.InRange(d.MaxX, box.MinX, box.MaxX);
            Assert.InRange(d.MinY, box.MinY, box.MaxY);
            Assert.InRange(d.MaxY, box.MinY, box.MaxY);
            if (RenderTestSupport.OutputDirectory is { } dir)
            {
                RenderTestSupport.WritePng(Path.Combine(dir, "vrm_synth_bust_neutral.png"), neutral, r.Width, r.Height);
                RenderTestSupport.WritePng(Path.Combine(dir, "vrm_synth_bust_aa.png"), open, r.Width, r.Height);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Pose_driver_and_event_sink_receive_controller_calls()
    {
        string path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build());
        try
        {
            RecordingDriver? created = null;
            using var r = Create(path, AvatarFraming.FullBody, 64, 96, s => created = new RecordingDriver());
            Assert.NotNull(created);
            Assert.Same(created, r.PoseDriver);
            r.SetPresence(VAANI.Avatar.AvatarPresenceState.Speaking);
            r.SetEmotion(VAANI.Avatar.AvatarEmotion.Happy);
            r.PushViseme(new VAANI.Avatar.AvatarVisemeFrame("aa", 1f, 0));
            r.HaltLipSyncImmediate();
            r.SetLookAt(0.5f, -2f);
            r.Update(0.02);
            Assert.Contains("presence:Speaking", created!.Log);
            Assert.Contains("emotion:Happy", created.Log);
            Assert.Contains("viseme:aa", created.Log);
            Assert.Contains("halt", created.Log);
            Assert.Contains("look:0.5,-1", created.Log);
            Assert.Equal(2, created.Drives); // Initialize evaluates frame 0 once, then one Update
            Assert.Contains("face driver: RecordingDriver", r.Capabilities.Label);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Bad_vrm_fails_typed_before_any_gpu_object_and_clay_path_still_works()
    {
        var glb = SyntheticVrmBuilder.Build(new SyntheticVrmOptions { SpringNotAncestorOrdered = true });
        string path = SyntheticVrmBuilder.WriteTemp(glb);
        try
        {
            using var r = new AvatarRenderer(DevicePreference.Warp);
            var ex = Assert.Throws<VrmLoadException>(() => r.Initialize(path, 64, 64));
            Assert.Equal(VrmLoadError.InvalidSpringBone, ex.Error);
            Assert.Equal(VrmLoadError.InvalidSpringBone, r.VrmLoadFailure);
            Assert.False(r.IsInitialized);
            Assert.Equal(0, r.LiveGpuResourceCount);
        }
        finally { File.Delete(path); }

        using var clay = new AvatarRenderer(DevicePreference.Warp);
        clay.Initialize(VAANI.Tests.Render.Model.ModelTestPaths.BaseGlb, 64, 64);
        Assert.Equal(AvatarModelKind.Gltf, clay.ModelKind);
        clay.Update(1 / 60.0);
        clay.RenderToTexture();
        Assert.True(RenderTestSupport.Stats(clay.ReadbackBgra(), 64, 64).Coverage > 0.05);
    }

    [Fact]
    public void Fifty_load_unload_cycles_release_every_gpu_object_and_do_not_grow_memory()
    {
        var bytes = SyntheticVrmBuilder.Build(new SyntheticVrmOptions { FaceMorphTargets = 40 });
        var model = VrmLoader.LoadBytes(bytes, "leak.vrm").Model!;
        using var device = D3DDevice.Create(DevicePreference.Warp);
        int baseline = device.Resources.LiveCount; // device + context
        long memBefore = 0;
        for (int cycle = 0; cycle < 50; cycle++)
        {
            var scene = new VrmScene(VrmLoader.LoadBytes(bytes, "leak.vrm").Model!);
            using (var target = new OffscreenTarget(device, 64, 64))
            using (var gpu = VrmGpuScene.Create(device, scene))
            using (var pipe = new VrmLitPipeline(device))
            {
                scene.Pose.SetExpressionWeight(ExpressionPreset.Aa, 0.5f);
                scene.Update(1 / 60.0);
                gpu.UploadFrame();
                var ctx = new AvatarFrameContext
                {
                    Device = device, Target = target, Scene = scene, Gpu = gpu, View = Matrix4x4.CreateLookAt(new(0, 1.2f, 3), new(0, 1.2f, 0), Vector3.UnitY),
                    Projection = Matrix4x4.CreatePerspectiveFieldOfView(0.6f, 1f, 0.1f, 10f), CameraPosition = new(0, 1.2f, 3),
                    Framing = AvatarFraming.FullBody, Presence = VAANI.Avatar.AvatarPresenceState.Idle, TimeSeconds = 0, DeltaSeconds = 0,
                };
                pipe.Render(in ctx);
                Assert.True(device.Resources.LiveCount > baseline);
            }
            Assert.Equal(baseline, device.Resources.LiveCount);
            if (cycle == 4)
            {
                GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
                memBefore = GC.GetTotalMemory(true);
            }
        }
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
        long growth = GC.GetTotalMemory(true) - memBefore;
        _out.WriteLine($"managed growth cycles 5..50: {growth / 1024} KiB");
        Assert.True(growth < 8 * 1024 * 1024, $"managed memory grew {growth} bytes over 45 cycles");
        Assert.NotNull(model);

        // and through the renderer: every cycle ends with zero live D3D objects
        string path = SyntheticVrmBuilder.WriteTemp(bytes);
        try
        {
            for (int i = 0; i < 10; i++)
            {
                var r = Create(path, AvatarFraming.Bust, 64, 64);
                r.Update(0.01); r.RenderToTexture();
                Assert.True(r.LiveGpuResourceCount > 2);
                r.Dispose();
                Assert.Equal(0, r.LiveGpuResourceCount);
            }
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Render_loop_allocations_over_600_frames_are_small()
    {
        string path = SyntheticVrmBuilder.WriteTemp(SyntheticVrmBuilder.Build(new SyntheticVrmOptions { FaceMorphTargets = 80 }));
        try
        {
            using var r = Create(path, AvatarFraming.Bust, 96, 96);
            var pose = r.Scene!.Pose;
            for (int i = 0; i < 20; i++) { r.Update(1 / 60.0); r.RenderToTexture(); }
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; i++)
            {
                pose.SetExpressionWeight(ExpressionPreset.Aa, (i % 30) / 30f);
                r.Update(1 / 60.0);
                r.RenderToTexture();
            }
            long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
            _out.WriteLine($"Update+RenderToTexture x600 allocated {allocated} bytes");
            Assert.True(allocated < 16 * 1024, $"render loop allocated {allocated} bytes over 600 frames");
        }
        finally { File.Delete(path); }
    }

    private sealed class RecordingDriver : IAvatarPoseDriver, IAvatarEventSink
    {
        public readonly List<string> Log = new();
        public int Drives;
        public void Drive(double deltaSeconds, IAvatarPose pose) => Drives++;
        public void OnPresence(VAANI.Avatar.AvatarPresenceState presence) => Log.Add("presence:" + presence);
        public void OnEmotion(VAANI.Avatar.AvatarEmotion emotion) => Log.Add("emotion:" + emotion);
        public void OnViseme(VAANI.Avatar.AvatarVisemeFrame frame) => Log.Add("viseme:" + frame.VisemeId);
        public void OnHaltLipSync() => Log.Add("halt");
        public void OnLookAt(float x, float y) => Log.Add(FormattableString.Invariant($"look:{x},{y}"));
    }
}
