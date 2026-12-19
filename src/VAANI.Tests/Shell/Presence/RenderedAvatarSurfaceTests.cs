using System;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using VAANI.Avatar;
using VAANI.Render.Device;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Shell.Presence;

public class AvatarStateMappingTests
{
    [Theory]
    [InlineData(AvatarState.Idle, AvatarPresenceState.Idle, AvatarEmotion.Neutral)]
    [InlineData(AvatarState.Listening, AvatarPresenceState.Listening, AvatarEmotion.Curious)]
    [InlineData(AvatarState.Thinking, AvatarPresenceState.Thinking, AvatarEmotion.Thinking)]
    [InlineData(AvatarState.Speaking, AvatarPresenceState.Speaking, AvatarEmotion.Happy)]
    [InlineData(AvatarState.Working, AvatarPresenceState.Thinking, AvatarEmotion.Thinking)]
    public void Shell_state_maps_to_presence_and_emotion(AvatarState s, AvatarPresenceState p, AvatarEmotion e)
    {
        Assert.Equal(p, AvatarStateMapping.ToPresence(s));
        Assert.Equal(e, AvatarStateMapping.ToEmotion(s));
    }

    [Fact]
    public void Every_shell_state_is_mapped_and_never_to_Interrupted()
    {
        foreach (var s in Enum.GetValues<AvatarState>())
            Assert.NotEqual(AvatarPresenceState.Interrupted, AvatarStateMapping.ToPresence(s));
    }

    [Theory]
    [InlineData(AvatarState.Speaking, AvatarState.Idle, false, true)]
    [InlineData(AvatarState.Speaking, AvatarState.Listening, false, true)]
    [InlineData(AvatarState.Speaking, AvatarState.Speaking, false, false)]
    [InlineData(AvatarState.Idle, AvatarState.Speaking, false, false)]
    [InlineData(AvatarState.Thinking, AvatarState.Idle, false, false)]
    [InlineData(AvatarState.Thinking, AvatarState.Idle, true, true)]
    public void Halt_only_when_leaving_speech_or_stopped(AvatarState from, AvatarState to, bool stopped, bool halt)
        => Assert.Equal(halt, AvatarStateMapping.ShouldHaltLipSync(from, to, stopped));

    [Theory]
    [InlineData(0f, "sil")]
    [InlineData(0.02f, "sil")]
    [InlineData(float.NaN, "sil")]
    [InlineData(0.5f, "aa")]
    [InlineData(7f, "aa")]
    public void Envelope_maps_to_open_viseme_or_silence(float level, string id)
    {
        var f = AvatarStateMapping.EnvelopeToViseme(level, 1.25);
        Assert.Equal(id, f.VisemeId); Assert.Equal(1.25, f.TimestampSeconds);
        Assert.InRange(f.Weight, 0f, 1f);
    }
}

public class RenderedAvatarSurfaceTests
{
    private readonly ITestOutputHelper _out;
    public RenderedAvatarSurfaceTests(ITestOutputHelper output) => _out = output;

    private static string ModelPath => Path.Combine(AppContext.BaseDirectory, "Assets", "avatar", "base.glb");

    private static int CountVisiblePixels(BitmapSource bmp)
    {
        int w = bmp.PixelWidth, h = bmp.PixelHeight, stride = w * 4;
        var px = new byte[stride * h];
        var conv = new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0);
        conv.CopyPixels(px, stride, 0);
        int n = 0;
        for (int i = 3; i < px.Length; i += 4) if (px[i] > 16) n++;
        return n;
    }

    [Fact]
    public void Model_asset_is_copied_to_the_output()
        => Assert.True(File.Exists(ModelPath), "base.glb missing from output: " + ModelPath);

    [Fact]
    public void Initialises_on_warp_and_renders_a_non_blank_frame_into_the_window_bitmap()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 256);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            Assert.False(s.IsFallback);
            Assert.Equal(VAANI.Render.DeviceKind.Warp, s.Device);
            Assert.Contains("Warp", s.DeviceDescription);
            Assert.Contains("interim bone-driven", s.CapabilityLabel);
            Assert.Contains("no lip-sync", s.CaptionText);
            Assert.Contains("device: Warp", s.CaptionText);
            _out.WriteLine("device=" + s.DeviceDescription + " | label=" + s.CapabilityLabel);

            s.RenderFrame();
            Assert.True(CountVisiblePixels(s.Bitmap!) > 2000, "avatar bitmap is blank");

            // Composite inside a laid-out element, as the window does.
            var host = new Grid { Width = 256, Height = 300 };
            host.Children.Add(s);
            host.Measure(new Size(256, 300)); host.Arrange(new Rect(0, 0, 256, 300)); host.UpdateLayout();
            var rtb = new RenderTargetBitmap(256, 300, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(host);
            Assert.True(CountVisiblePixels(rtb) > 2000, "composited window bitmap is blank");
        });
    }

    [Fact]
    public void Timer_drives_frames_and_fps_is_measured()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 256);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            Assert.True(s.IsActive);
            long start = s.FramesRendered;
            var sw = Stopwatch.StartNew();
            var frame = new DispatcherFrame();
            var stop = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            stop.Tick += (_, _) => { stop.Stop(); frame.Continue = false; };
            stop.Start();
            Dispatcher.PushFrame(frame);
            double fps = (s.FramesRendered - start) / sw.Elapsed.TotalSeconds;
            _out.WriteLine($"WARP 256px dispatcher-timer fps = {fps:F1}");
            Assert.True(fps > 15, "fps " + fps);
        });
    }

    [Fact]
    public void Missing_model_falls_back_to_the_labelled_orb()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(Path.Combine(Path.GetTempPath(), "vaani-no-such-model.glb"), DevicePreference.Warp);
            s.Initialize();
            Assert.False(s.IsRendererAttached);
            Assert.True(s.IsFallback);
            Assert.False(s.IsActive);
            Assert.Contains("fallback orb", s.CaptionText);
            Assert.Contains("FileNotFound", s.InitializationError);   // AV-a: the renderer now reports a typed AvatarModelException: FileNotFound
            s.State = AvatarState.Speaking;   // must not throw on the fallback
            s.Notice = "n"; Assert.Equal("n", s.Notice);
            Assert.Contains("fallback orb", System.Windows.Automation.AutomationProperties.GetName(s));
        });
    }

    [Fact]
    public void Corrupt_model_falls_back_too()
    {
        StaTestRunner.Run(() =>
        {
            var p = Path.Combine(Path.GetTempPath(), "vaani-corrupt-" + Guid.NewGuid().ToString("N") + ".glb");
            File.WriteAllText(p, "not a glb");
            try
            {
                using var s = new RenderedAvatarSurface(p, DevicePreference.Warp);
                s.Initialize();
                Assert.True(s.IsFallback); Assert.False(s.IsRendererAttached);
            }
            finally { File.Delete(p); }
        });
    }

    [Fact]
    public void Suspend_stops_the_timer_and_resume_restarts_it()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 128);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            Assert.True(s.IsActive);
            s.SetSuspended(true);
            Assert.False(s.IsActive); Assert.True(s.IsSuspended);
            s.SetSuspended(false);
            Assert.True(s.IsActive);
        });
    }

    [Fact]
    public void Hiding_the_control_or_minimising_the_window_stops_the_timer()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 128);
            var win = new Window { Width = 300, Height = 300, ShowActivated = false, ShowInTaskbar = false, Content = s };
            try
            {
                win.Show(); StaTestRunner.Pump();
                Assert.True(s.IsRendererAttached, s.InitializationError);
                Assert.True(s.IsActive);

                s.Visibility = Visibility.Collapsed; StaTestRunner.Pump();
                Assert.False(s.IsActive);
                s.Visibility = Visibility.Visible; StaTestRunner.Pump();
                Assert.True(s.IsActive);

                win.WindowState = WindowState.Minimized; StaTestRunner.Pump();
                Assert.False(s.IsActive);
                win.WindowState = WindowState.Normal; StaTestRunner.Pump();
                Assert.True(s.IsActive);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void State_and_emotion_reach_the_renderer()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 128);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            s.State = AvatarState.Listening;
            Assert.Equal(AvatarPresenceState.Listening, s.RendererPresence);
            Assert.Equal(AvatarEmotion.Curious, s.RendererEmotion);
            s.State = AvatarState.Working;
            Assert.Equal(AvatarPresenceState.Thinking, s.RendererPresence);
        });
    }

    [Fact]
    public void Halt_then_next_utterance_restores_Speaking()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 128);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            s.State = AvatarState.Speaking;
            Assert.Equal(AvatarPresenceState.Speaking, s.RendererPresence);
            s.PushEnvelope(0.6f, 0.0);            // does not throw on a no-lip-sync asset

            s.InterruptSpeech();                  // barge-in
            Assert.Equal(AvatarPresenceState.Interrupted, s.RendererPresence);

            s.State = AvatarState.Speaking;       // same state again = next utterance: must re-assert Speaking
            Assert.Equal(AvatarPresenceState.Speaking, s.RendererPresence);

            s.State = AvatarState.Idle;           // leaving speech halts then lands on Idle
            Assert.Equal(AvatarPresenceState.Idle, s.RendererPresence);
            s.State = AvatarState.Speaking;
            Assert.Equal(AvatarPresenceState.Speaking, s.RendererPresence);
        });
    }

    [Fact]
    public void Stop_all_returns_the_presence_to_idle()
    {
        StaTestRunner.Run(() =>
        {
            using var s = new RenderedAvatarSurface(ModelPath, DevicePreference.Warp, 128);
            s.Initialize();
            Assert.True(s.IsRendererAttached, s.InitializationError);
            s.State = AvatarState.Speaking;
            s.Stopped = true;
            Assert.Equal(AvatarPresenceState.Idle, s.RendererPresence);
            s.Stopped = false;
            Assert.Equal(AvatarPresenceState.Speaking, s.RendererPresence);
        });
    }
}
