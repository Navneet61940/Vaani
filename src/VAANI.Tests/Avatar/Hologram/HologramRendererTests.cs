using System.Numerics;
using VAANI.Avatar;
using VAANI.Render;
using VAANI.Render.Device;
using VAANI.Render.Hologram;
using Xunit;
using Xunit.Abstractions;
using static VAANI.Tests.Avatar.Hologram.HologramTestScene;

namespace VAANI.Tests.Avatar.Hologram;

/// <summary>
/// Hologram pipeline on the WARP software device (deterministic, no GPU-only assertions): non-empty and non-uniform output,
/// state tints change the picture, E-STOP is dim/red/still, allocation-free frame loop, dispose without leaks.
/// Set VAANI_RENDER_OUT to a folder to also get the PNGs.
/// </summary>
public sealed class HologramRendererTests
{
    private const int W = 180, H = 270;
    private readonly ITestOutputHelper _out;
    public HologramRendererTests(ITestOutputHelper output) => _out = output;

    private static readonly Vector3 HeadMin = new(-0.1f, 1.38f, -0.1f), HeadMax = new(0.1f, 1.6f, 0.1f);

    private sealed class Scene : IDisposable
    {
        public readonly D3DDevice Device;
        public readonly HologramRenderer Renderer;
        public readonly GpuMesh Mesh;
        public readonly Matrix4x4[] Palette = Identity(1);

        public Scene(HologramSettings? settings = null, int w = W, int h = H)
        {
            Device = D3DDevice.Create(DevicePreference.Warp);
            Renderer = HologramRenderer.Create(Device, w, h, settings);
            var (v, i) = Figure();
            Mesh = GpuMesh.Create(Device, v, i, null);
            Renderer.Camera.SetSubject(new Vector3(-0.17f, 0, -0.17f), new Vector3(0.17f, Height, 0.17f), HeadMin, HeadMax);
        }

        public void Frame(double t, HologramMood mood, float env = 0f)
        {
            Renderer.BeginFrame(t, mood, env);
            Renderer.SubmitAvatarDraw(Mesh, Palette, ReadOnlySpan<float>.Empty, HologramPartTag.Body);
            Renderer.SetEyes(new Vector3(-0.03f, 1.5f, 0.08f), new Vector3(0.03f, 1.5f, 0.08f), 0.02f, 1f);
            Renderer.EndFrame();
        }

        public byte[] Shot(double t, HologramMood mood, float env = 0f)
        {
            Frame(t, mood, env);
            return Renderer.ReadbackBgra();
        }

        public void Dispose()
        {
            Mesh.Dispose();
            Renderer.Dispose();
            Device.Dispose();
        }
    }

    private void Save(string name, byte[] px, int w = W, int h = H)
    {
        var dir = Environment.GetEnvironmentVariable("VAANI_RENDER_OUT");
        if (string.IsNullOrWhiteSpace(dir)) return;
        HologramPng.Write(Path.Combine(dir, name + ".png"), px, w, h);
    }

    [Fact]
    public void Warp_RendersNonEmptyNonUniformHologram()
    {
        using var s = new Scene();
        Assert.Equal(DeviceKind.Warp, s.Device.Kind);
        var px = s.Shot(3.0, HologramMood.Idle);
        Save("holo_idle", px);
        var st = Stats(px);
        _out.WriteLine($"mean R {st.R:F1} G {st.G:F1} B {st.B:F1}, luma std {st.LumaStd:F1}, lit {st.Lit:P1}");
        Assert.True(st.LumaStd > 8, "output must not be uniform");
        Assert.True(st.Lit > 0.02, "the figure / rain must light some pixels");
        Assert.True(st.B > st.R * 1.3, "idle hologram is blue dominant");
        // the figure centre column is brighter than the far edge column (figure vs background)
        double Column(int x) { double sum = 0; for (int y = H / 4; y < H * 3 / 4; y++) sum += px[(y * W + x) * 4]; return sum; }
        Assert.True(Column(W / 2) > Column(2), "the figure must stand out from the background");
        // opaque output (the hologram owns its background)
        Assert.Equal(255, px[3]);
    }

    [Fact]
    public void StateTints_ChangeThePicture_AndStopIsDimRedStill()
    {
        using var s = new Scene();
        var idle = s.Shot(5.0, HologramMood.Idle);
        var listen = s.Shot(5.0, HologramMood.Listening);
        var think = s.Shot(5.0, HologramMood.Thinking);
        var speak = s.Shot(5.0, HologramMood.Speaking, 1f);
        var error = s.Shot(5.0, HologramMood.Error);
        var stop = s.Shot(5.0, HologramMood.Stopped);
        Save("holo_listen", listen); Save("holo_think", think); Save("holo_speak", speak); Save("holo_error", error); Save("holo_stop", stop);
        var shots = new[] { idle, listen, think, speak, error, stop };
        for (int a = 0; a < shots.Length; a++)
        for (int b = a + 1; b < shots.Length; b++)
            Assert.True(MeanAbsDiff(shots[a], shots[b]) > 0.3, $"mood {a} and {b} look the same");

        var si = Stats(idle);
        var ss = Stats(stop);
        var se = Stats(error);
        _out.WriteLine($"idle R/B {si.R / si.B:F2} stop R/B {ss.R / ss.B:F2} error R/B {se.R / se.B:F2}; luma idle {si.R + si.G + si.B:F1} stop {ss.R + ss.G + ss.B:F1}");
        Assert.True(ss.R / ss.B > si.R / si.B * 2, "E-STOP must be red-tinted");
        Assert.True(ss.R + ss.G + ss.B < si.R + si.G + si.B, "E-STOP must be dimmer than idle");
        Assert.True(se.R / se.B > si.R / si.B * 2, "error must be amber-tinted");

        // still: time passing does not change the E-STOP frame (no rain, flicker, drift)
        var stop2 = s.Shot(9.0, HologramMood.Stopped);
        Assert.Equal(0.0, MeanAbsDiff(stop, stop2));
        // but idle animates
        var idle2 = s.Shot(9.0, HologramMood.Idle);
        Assert.True(MeanAbsDiff(idle, idle2) > 0.05, "idle must animate over time");
    }

    [Fact]
    public void SpeakingEnvelope_RaisesBrightness()
    {
        using var s = new Scene();
        var quiet = Stats(s.Shot(2.0, HologramMood.Speaking, 0f));
        var loud = Stats(s.Shot(2.0, HologramMood.Speaking, 1f));
        Assert.True(loud.R + loud.G + loud.B > quiet.R + quiet.G + quiet.B, "a louder envelope pulses brighter");
        Assert.True(loud.R > quiet.R, "the speaking pulse is a warm accent");
    }

    [Fact]
    public void Qualities_AllRender_AndReduceMotionStillWorks()
    {
        foreach (var q in Enum.GetValues<HologramQuality>())
        {
            using var s = new Scene(new HologramSettings(q, ReduceMotion: q == HologramQuality.Medium));
            var px = s.Shot(1.0, HologramMood.Idle);
            Save("holo_quality_" + q, px);
            Assert.True(Stats(px).LumaStd > 8, $"quality {q} renders");
            _out.WriteLine($"{q}: samples {s.Renderer.SampleCount}, draws {s.Renderer.LastStats.Draws}, tris {s.Renderer.LastStats.Triangles}");
        }
    }

    [Fact]
    public void BustFraming_HeadFillsTheFaceCrop()
    {
        using var s = new Scene(w: 512, h: 512);
        s.Renderer.Camera.Framing = CameraFraming.Bust;
        var px = s.Shot(1.0, HologramMood.Idle);
        Save("holo_bust_512", px, 512, 512);
        var rect = s.Renderer.Camera.ProjectHeadRect(512, 512);
        _out.WriteLine($"head rect {rect}");
        Assert.True(rect.Height >= 256, "bust framing must make the head at least half of a 512 px crop");
        Assert.InRange(rect.X, 0, 512);
        Assert.InRange(rect.Y, -10, 256);
    }

    [Fact]
    public void FrameLoop_IsAllocationFree()
    {
        using var s = new Scene(new HologramSettings(HologramQuality.Low), 96, 144);
        for (int i = 0; i < 20; i++) s.Frame(i / 30.0, HologramMood.Speaking, (i % 7) / 7f);
        var buffer = new byte[96 * 144 * 4];
        s.Renderer.ReadbackBgra(buffer);
        // RF2 2026-12-14: failed once (full suite under heavy concurrent load: a live Vaani + hosting run), 0 bytes in 5 runs alone. Same remedy as
        // FaceEngineTests: a steady-state allocation shows up in EVERY window, a one-off (tiered-JIT promotion, runtime housekeeping on this thread)
        // only in some, so the minimum over several 600-frame windows is judged.
        long allocated = long.MaxValue;
        for (int attempt = 0; attempt < 3; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; i++)
            {
                s.Frame(1 + i / 30.0, (HologramMood)(i / 100 % 6), (i % 9) / 9f);
                if (i % 60 == 0) s.Renderer.ReadbackBgra(buffer);
            }
            allocated = Math.Min(allocated, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        _out.WriteLine($"allocated {allocated} bytes over 600 frames (best of 3 windows)");
        Assert.True(allocated <= 1024, $"frame loop allocated {allocated} bytes (best of 3 windows)");
    }

    [Fact]
    public void Dispose_ReleasesEverything_50Cycles()
    {
        using var device = D3DDevice.Create(DevicePreference.Warp);
        int baseline = device.Resources.LiveCount;
        var (v, i) = Figure(8, 8);
        for (int c = 0; c < 50; c++)
        {
            var r = HologramRenderer.Create(device, 64, 96, new HologramSettings(c % 2 == 0 ? HologramQuality.High : HologramQuality.Low));
            using (var mesh = GpuMesh.Create(device, v, i, null))
            {
                r.BeginFrame(c, HologramMood.Idle, 0f);
                r.SubmitAvatarDraw(mesh, Identity(1), ReadOnlySpan<float>.Empty, HologramPartTag.Hair);
                r.EndFrame();
            }
            r.Dispose();
            r.Dispose(); // idempotent
            Assert.Equal(baseline, device.Resources.LiveCount);
        }
        var leftovers = device.Resources.LiveLabels();
        Assert.Equal(baseline, leftovers.Count);
    }

    [Fact]
    public void Misuse_FailsLoudly()
    {
        using var s = new Scene();
        Assert.Throws<InvalidOperationException>(() => s.Renderer.EndFrame());
        Assert.Throws<InvalidOperationException>(() => s.Renderer.SubmitAvatarDraw(s.Mesh, s.Palette, ReadOnlySpan<float>.Empty, HologramPartTag.Body));
        s.Renderer.BeginFrame(0, HologramMood.Idle, 0);
        Assert.Throws<InvalidOperationException>(() => s.Renderer.BeginFrame(0, HologramMood.Idle, 0));
        Assert.Throws<ArgumentException>(() => s.Renderer.SubmitAvatarDraw(s.Mesh, ReadOnlySpan<Matrix4x4>.Empty, ReadOnlySpan<float>.Empty, HologramPartTag.Body));
        Assert.Throws<ArgumentException>(() => s.Renderer.SubmitAvatarDraw(s.Mesh, s.Palette, new float[] { 1f }, HologramPartTag.Body));
        s.Renderer.EndFrame();
        Assert.Throws<ArgumentOutOfRangeException>(() => HologramRenderer.Create(s.Device, 2, 2));
    }

    [Fact]
    public void Control_ResolvesMoodWithOverride()
    {
        var c = new HologramControl();
        Assert.Equal(HologramMood.Speaking, c.ResolveMood(AvatarPresenceState.Speaking));
        Assert.Equal(HologramMood.Idle, c.ResolveMood(AvatarPresenceState.Interrupted));
        c.EmergencyStopped = true;
        Assert.True(c.Still);
        Assert.Equal(HologramMood.Stopped, c.ResolveMood(AvatarPresenceState.Speaking));
        c.EmergencyStopped = false;
        Assert.Equal(HologramMood.Listening, c.ResolveMood(AvatarPresenceState.Listening));
        c.MoodOverride = HologramMood.Error;
        c.EmergencyStopped = false; // releasing E-STOP does not clear an error override
        Assert.Equal(HologramMood.Error, c.ResolveMood(AvatarPresenceState.Idle));
        c.SpeechEnvelope = float.NaN;
        Assert.Equal(0f, c.SpeechEnvelope);
    }
}
