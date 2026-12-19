using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using VAANI.Avatar;
using VAANI.Render;
using VAANI.Render.Animation;
using VAANI.Render.Device;
using VAANI.Render.Model;
using VAANI.Tests.Render.Animation;
using VAANI.Tests.Render.Fixtures;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Render.Renderer;

public class AvatarRendererTests
{
    private const int W = 256, H = 256;
    private readonly ITestOutputHelper _out;

    public AvatarRendererTests(ITestOutputHelper output) { _out = output; }

    private static AvatarRenderer Create(string path, int w = W, int h = H)
    {
        var r = new AvatarRenderer(DevicePreference.Warp);
        r.Initialize(path, w, h);
        return r;
    }

    private static void FreezeTime(AvatarRenderer r)
    {
        foreach (var (layer, _) in r.Animator.Mixer.Layers) r.Animator.Mixer.SetWeight(layer.Name, 0f);
    }

    [Fact]
    public void BindPose_BaseGlb_RendersFramedLitAvatar_AndWritesPng()
    {
        using var r = Create(AnimationTestAssets.BaseGlbPath);
        Assert.Equal(DeviceKind.Warp, r.DeviceKind);
        FreezeTime(r);
        r.Update(0);
        // with every layer at weight 0 the pose IS the rest (bind) pose
        Assert.Equal(r.Model.Skeleton.CreateRestPose(), r.CurrentLocalPose);
        r.RenderToTexture();
        var px = r.ReadbackBgra();
        Assert.Equal(W * H * 4, px.Length);
        var s = RenderTestSupport.Stats(px, W, H);
        _out.WriteLine($"device {RenderTestSupport.Describe(r)} samples {r.SampleCount}; coverage {s.Coverage:F3} meanRGB ({s.MeanR:F1},{s.MeanG:F1},{s.MeanB:F1}) lumStd {s.LuminanceStdDev:F1}");
        _out.WriteLine($"camera {r.CameraPosition} -> {r.CameraTarget}; bind bounds {r.Model.BindBoundsMin}..{r.Model.BindBoundsMax}");        Assert.InRange(s.Coverage, 0.05, 0.85);
        Assert.True(s.LuminanceStdDev > 8.0, $"luminance std-dev {s.LuminanceStdDev}");
        Assert.True(s.MeanB > s.MeanR, $"B {s.MeanB} R {s.MeanR}");
        Assert.True(s.MeanB > s.MeanG, $"B {s.MeanB} G {s.MeanG}");

        // framing (head-and-shoulders): the top of the head is inside the frame near the top edge (not cropped),
        // the figure is horizontally centred, and the Head joint (base of the skull) projects inside the frame.
        int firstRow = -1; double sumX = 0; long n = 0;
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
                if (px[(y * W + x) * 4 + 3] != 0) { if (firstRow < 0) firstRow = y; sumX += x; n++; }
        Assert.InRange(firstRow, 1, (int)(H * 0.12));
        Assert.InRange(sumX / n, W * 0.4, W * 0.6);
        int head = r.Binding.NodeOf(RigRole.Head);
        var world = new Matrix4x4[r.Model.Skeleton.Nodes.Count];
        SkinningMath.ComputeWorld(r.Model.Skeleton, r.Model.Skeleton.CreateRestPose(), world);
        var hp = RenderTestSupport.ToPixel(world[head].Translation, r.ViewProjection, W, H);
        Assert.InRange(hp.X, W * 0.35f, W * 0.65f);
        Assert.InRange(hp.Y, H * 0.2f, H * 0.85f);

        if (RenderTestSupport.OutputDirectory is { } dir)
        {
            using var big = Create(AnimationTestAssets.BaseGlbPath, 512, 512);
            FreezeTime(big);
            big.Update(0);
            big.RenderToTexture();
            var path = Path.Combine(dir, "bind_pose_base_glb.png");
            RenderTestSupport.WritePng(path, big.ReadbackBgra(), 512, 512);
            _out.WriteLine("wrote " + path);
            Assert.True(new FileInfo(path).Length > 1000);
        }
    }

    [Fact]
    public void Capabilities_ThroughRenderer_BaseGlbIsHonest()
    {
        using var r = Create(AnimationTestAssets.BaseGlbPath, 64, 64);
        Assert.Equal(LipSyncMode.None, r.Capabilities.LipSync);
        Assert.False(r.Capabilities.CanBlink);
        Assert.Equal(RigBinding.NoFaceRigLabel, r.Capabilities.Label);
        Assert.Equal(52, r.Capabilities.JointCount);
    }

    [Fact]
    public void PoseChange_ChangesPixels()
    {
        using var r = Create(AnimationTestAssets.BaseGlbPath);
        r.Animator.Mixer.SetWeight("breathing", 0f);
        r.Update(0.5);
        r.RenderToTexture();
        var idle = r.ReadbackBgra();
        r.SetEmotion(AvatarEmotion.Thinking);
        r.SetPresence(AvatarPresenceState.Thinking);
        r.Update(0.5);
        r.RenderToTexture();
        var thinking = r.ReadbackBgra();
        var d = RenderTestSupport.Diff(idle, thinking, W, H);
        _out.WriteLine($"thinking vs idle: {d.Count} px differ");
        Assert.True(d.Count > W * H / 200, $"only {d.Count} px changed");
    }

    /// <summary>Two renderers driven identically except that <paramref name="speak"/> pushes visemes into the second one.</summary>
    private static (byte[] Silent, byte[] Speaking, AvatarRenderer Ref, AvatarRenderer Spk) RenderPair(string path, Action<AvatarRenderer> speak, int frames)
    {
        var a = Create(path);
        var b = Create(path);
        a.SetPresence(AvatarPresenceState.Speaking);
        b.SetPresence(AvatarPresenceState.Speaking);
        speak(b);
        for (int i = 0; i < frames; i++) { a.Update(1.0 / 60); b.Update(1.0 / 60); }
        a.RenderToTexture(); b.RenderToTexture();
        return (a.ReadbackBgra(), b.ReadbackBgra(), a, b);
    }

    [Fact]
    public void BaseGlb_VisemeWeightOneVsZero_GivesIdenticalPixels()
    {
        var (silent, speaking, a, b) = RenderPair(AnimationTestAssets.BaseGlbPath,
            r => r.PushViseme(new AvatarVisemeFrame("aa", 1f, 0)), 30);
        try
        {
            Assert.Equal(0, RenderTestSupport.Diff(silent, speaking, W, H).Count);
            // a full multilingual timeline, frame by frame
            foreach (var f in AvatarStateMachine.TextToVisemeTimeline("Hello! namaste, आप कैसे हैं? main theek hoon", 1.5)) b.PushViseme(f);
            for (int i = 0; i < 12; i++)
            {
                a.Update(1.0 / 8); b.Update(1.0 / 8);
                a.RenderToTexture(); b.RenderToTexture();
                Assert.Equal(0, RenderTestSupport.Diff(a.ReadbackBgra(), b.ReadbackBgra(), W, H).Count);
            }
        }
        finally { a.Dispose(); b.Dispose(); }
    }

    private static (int MinX, int MinY, int MaxX, int MaxY) MouthBoxPixels(AvatarRenderer r)
    {
        var s = r.Model.Skeleton;
        int headSlot = Array.IndexOf(s.JointNodeIndices, r.Binding.NodeOf(RigRole.Head));
        Assert.True(headSlot >= 0);
        var palette = r.CurrentPalette;
        var (min, max) = SyntheticRigGlb.MouthRegionBind;
        return RenderTestSupport.ProjectBox(min, max, palette[headSlot], r.ViewProjection, r.Width, r.Height, margin: 3);
    }

    private void AssertDiffInsideMouth(byte[] silent, byte[] speaking, AvatarRenderer reference, string what)
    {
        var d = RenderTestSupport.Diff(silent, speaking, W, H);
        var box = MouthBoxPixels(reference);
        _out.WriteLine($"{what}: {d.Count} px differ, diff bbox ({d.MinX},{d.MinY})-({d.MaxX},{d.MaxY}), mouth box ({box.MinX},{box.MinY})-({box.MaxX},{box.MaxY})");
        if (RenderTestSupport.OutputDirectory is { } dir)
        {
            var stem = new string(what.Where(char.IsLetterOrDigit).ToArray());
            RenderTestSupport.WritePng(Path.Combine(dir, $"{stem}_closed.png"), silent, W, H);
            RenderTestSupport.WritePng(Path.Combine(dir, $"{stem}_open.png"), speaking, W, H);
        }
        Assert.True(d.Count > 0, $"{what}: no pixel changed");
        Assert.True(d.MinX >= box.MinX && d.MaxX <= box.MaxX && d.MinY >= box.MinY && d.MaxY <= box.MaxY,
            $"{what}: changed pixels ({d.MinX},{d.MinY})-({d.MaxX},{d.MaxY}) leave the mouth box ({box.MinX},{box.MinY})-({box.MaxX},{box.MaxY})");
        // sanity: the mouth box (which allows up to 30 degrees of jaw rotation) is well under half the frame,
        // so "inside the box" is a real locality claim and not the whole image.
        Assert.True((box.MaxX - box.MinX) * (box.MaxY - box.MinY) < W * H / 2,
            $"mouth box {(box.MaxX - box.MinX)}x{(box.MaxY - box.MinY)} too large for a locality check");
    }

    [Fact]
    public void JawFixture_JawOpenOneVsZero_ChangesOnlyTheMouthRegion()
    {
        var path = AnimationTestAssets.Fixture(AnimationTestAssets.JawOnly);
        var (silent, speaking, a, b) = RenderPair(path, r => r.PushViseme(new AvatarVisemeFrame("aa", 1f, 0)), 30);
        try
        {
            Assert.Equal(LipSyncMode.JawBone, b.Capabilities.LipSync);
            Assert.True(b.CurrentJawOpen > 0.99f, $"jaw {b.CurrentJawOpen}");
            Assert.Equal(0f, a.CurrentJawOpen);
            AssertDiffInsideMouth(silent, speaking, a, "jaw 1 vs 0");
        }
        finally { a.Dispose(); b.Dispose(); }
    }

    [Fact]
    public void MorphFixture_AaOneVsZero_ChangesOnlyTheMouthRegion()
    {
        var path = AnimationTestAssets.Fixture(AnimationTestAssets.MorphsOnly);
        var (silent, speaking, a, b) = RenderPair(path, r => r.PushViseme(new AvatarVisemeFrame("aa", 1f, 0)), 30);
        try
        {
            Assert.Equal(LipSyncMode.MorphVisemes, b.Capabilities.LipSync);
            int aa = b.Model.MorphTargetNames.ToList().IndexOf("aa");
            Assert.True(b.CurrentVisemeMorphWeights[aa] > 0.99f);
            Assert.Equal(0f, a.CurrentVisemeMorphWeights[aa]);
            AssertDiffInsideMouth(silent, speaking, a, "morph aa 1 vs 0");
        }
        finally { a.Dispose(); b.Dispose(); }
    }

    [Fact]
    public void HaltLipSyncImmediate_MouthClosedInTheVeryNextFrame()
    {
        var path = AnimationTestAssets.Fixture(AnimationTestAssets.JawOnly);
        using var a = Create(path);
        using var b = Create(path);
        a.SetPresence(AvatarPresenceState.Speaking);
        b.SetPresence(AvatarPresenceState.Speaking);
        foreach (var f in AvatarStateMachine.TextToVisemeTimeline("aaaa aaaa aaaa", 2.0)) b.PushViseme(f);
        for (int i = 0; i < 20; i++) { a.Update(1.0 / 60); b.Update(1.0 / 60); }
        Assert.True(b.CurrentJawOpen > 0.5f);
        b.RenderToTexture(); a.RenderToTexture();
        Assert.True(RenderTestSupport.Diff(a.ReadbackBgra(), b.ReadbackBgra(), W, H).Count > 0, "jaw was open before the halt");

        a.HaltLipSyncImmediate();
        b.HaltLipSyncImmediate();
        a.Update(1.0 / 60);
        b.Update(1.0 / 60);
        Assert.Equal(0f, b.CurrentJawOpen);
        Assert.Equal(AvatarPresenceState.Interrupted, b.Presence);
        a.RenderToTexture(); b.RenderToTexture();
        Assert.Equal(0, RenderTestSupport.Diff(a.ReadbackBgra(), b.ReadbackBgra(), W, H).Count);
    }

    [Fact]
    public void OneHundredTwentyFrames_NoLeak_AndMeasuredFrameTime()
    {
        const int size = 512, frames = 120;
        using var r = Create(AnimationTestAssets.BaseGlbPath, size, size);
        r.SetPresence(AvatarPresenceState.Speaking);
        r.SetEmotion(AvatarEmotion.Happy);
        for (int i = 0; i < 10; i++) { r.Update(1.0 / 60); r.RenderToTexture(); } // warm-up (JIT, shader cache)
        _ = r.ReadbackBgra();
        int liveBefore = r.LiveGpuResourceCount;
        long managedBefore = GC.GetTotalMemory(forceFullCollection: true);

        var times = new double[frames];
        var emotions = Enum.GetValues<AvatarEmotion>();
        var wall = Stopwatch.StartNew();
        var sw = new Stopwatch();
        for (int i = 0; i < frames; i++)
        {
            if (i % 20 == 0) r.SetEmotion(emotions[(i / 20) % emotions.Length]);
            if (i % 30 == 0) r.SetLookAt(MathF.Sin(i), MathF.Cos(i) * 0.5f);
            sw.Restart();
            r.Update(1.0 / 60);
            r.RenderToTexture();
            sw.Stop();
            times[i] = sw.Elapsed.TotalMilliseconds;
        }
        long managedAfter = GC.GetTotalMemory(forceFullCollection: true);
        var readSw = Stopwatch.StartNew();
        var px = r.ReadbackBgra();
        readSw.Stop();
        wall.Stop();
        int liveAfter = r.LiveGpuResourceCount;

        Assert.Equal(size * size * 4, px.Length);
        Assert.True(RenderTestSupport.Stats(px, size, size).Coverage > 0.05);
        Assert.Equal(liveBefore, liveAfter);
        long growth = managedAfter - managedBefore;
        Assert.True(growth < 1_000_000, $"managed memory grew {growth} bytes over {frames} frames");

        var sorted = times.OrderBy(t => t).ToArray();
        double mean = times.Average(), p50 = sorted[frames / 2], p95 = sorted[(int)Math.Ceiling(frames * 0.95) - 1], max = sorted[^1];
        var report = new StringBuilder();
        var ci = CultureInfo.InvariantCulture;
        report.AppendLine("VAANI.Render AvatarRenderer - 120 frames Update(1/60 s) + RenderToTexture, base.glb, measured with Stopwatch");
        report.AppendLine(string.Create(ci, $"date_utc: {DateTime.UtcNow:O}"));
        report.AppendLine($"device_kind: {r.DeviceKind}");
        report.AppendLine($"adapter: {r.AdapterName}");
        report.AppendLine($"target: {size}x{size} BGRA8, MSAA samples {r.SampleCount}");
        report.AppendLine(string.Create(ci, $"per_frame_cpu_submit_ms: mean {mean:F3} p50 {p50:F3} p95 {p95:F3} max {max:F3}"));
        report.AppendLine(string.Create(ci, $"wall_total_ms_including_final_readback: {wall.Elapsed.TotalMilliseconds:F1} (= {wall.Elapsed.TotalMilliseconds / frames:F3} ms/frame effective, final readback {readSw.Elapsed.TotalMilliseconds:F2} ms)"));
        report.AppendLine("note: per-frame times measure CPU work + command submission; GPU (WARP) execution is drained by the final readback, so the effective wall figure is the honest throughput number");
        report.AppendLine($"live_gpu_resources: before {liveBefore} after {liveAfter}");
        report.AppendLine($"managed_bytes_growth: {growth}");
        _out.WriteLine(report.ToString());
        if (RenderTestSupport.OutputDirectory is { } dir)
            File.WriteAllText(Path.Combine(dir, "frame_times_120.txt"), report.ToString());
    }

    [Fact]
    public void Resize_ChangesReadbackSize_AndKeepsTheAvatarVisible()
    {
        using var r = Create(AnimationTestAssets.BaseGlbPath, 128, 128);
        r.Resize(320, 200);
        Assert.Equal(320, r.Width);
        Assert.Equal(200, r.Height);
        r.Update(1.0 / 60);
        r.RenderToTexture();
        var px = r.ReadbackBgra();
        Assert.Equal(320 * 200 * 4, px.Length);
        Assert.InRange(RenderTestSupport.Stats(px, 320, 200).Coverage, 0.03, 0.9);
        Assert.Throws<ArgumentOutOfRangeException>(() => r.Resize(0, 10));
    }

    [Fact]
    public void Dispose_ReleasesEverything_DoubleDisposeSafe_UseAfterDisposeThrows()
    {
        var r = Create(AnimationTestAssets.BaseGlbPath, 64, 64);
        r.Update(1.0 / 60);
        r.RenderToTexture();
        Assert.True(r.LiveGpuResourceCount > 0);
        r.Dispose();
        Assert.Equal(0, r.LiveGpuResourceCount);
        r.Dispose();
        Assert.Equal(0, r.LiveGpuResourceCount);
        Assert.Throws<ObjectDisposedException>(() => r.RenderToTexture());
        Assert.Throws<ObjectDisposedException>(() => r.Update(0.1));
        Assert.Throws<ObjectDisposedException>(() => r.ReadbackBgra());
        Assert.Throws<ObjectDisposedException>(() => r.Resize(10, 10));
        Assert.Throws<ObjectDisposedException>(() => r.SetEmotion(AvatarEmotion.Happy));
        Assert.Throws<ObjectDisposedException>(() => r.PushViseme(new AvatarVisemeFrame("aa", 1f, 0)));
        Assert.Throws<ObjectDisposedException>(() => r.Initialize(AnimationTestAssets.BaseGlbPath, 8, 8));
    }

    [Fact]
    public void Initialize_MissingFile_ThrowsTypedError_AndCreatesNoGpuObjects()
    {
        using var r = new AvatarRenderer(DevicePreference.Warp);
        var ex = Assert.Throws<AvatarModelException>(() => r.Initialize(Path.Combine(Path.GetTempPath(), "vaani_no_such_avatar.glb"), 64, 64));
        Assert.Equal(AvatarModelError.FileNotFound, ex.Error);
        Assert.False(r.IsInitialized);
        Assert.Equal(0, r.LiveGpuResourceCount);
        Assert.Throws<InvalidOperationException>(() => r.Update(0.1));
        Assert.Throws<InvalidOperationException>(() => r.RenderToTexture());
    }

    [Fact]
    public void ControllerState_SetBeforeInitialize_IsApplied()
    {
        using var r = new AvatarRenderer(DevicePreference.Warp);
        r.SetEmotion(AvatarEmotion.Curious);
        r.SetPresence(AvatarPresenceState.Listening);
        r.Initialize(AnimationTestAssets.BaseGlbPath, 64, 64);
        Assert.Equal(AvatarEmotion.Curious, r.CurrentEmotion);
        Assert.Equal(AvatarPresenceState.Listening, r.Presence);
        Assert.Throws<InvalidOperationException>(() => r.Initialize(AnimationTestAssets.BaseGlbPath, 64, 64));
    }
}
