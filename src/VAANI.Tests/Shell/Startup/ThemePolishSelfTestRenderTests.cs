using System;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using VAANI.Shell.Startup;
using VAANI.Shell.Views;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.Startup;

/// <summary>The selftest path end to end on one STA thread: sample data -> real MainWindow -> PNG of the requested size. No GPU window, no network.</summary>
public class ThemePolishSelfTestRenderTests
{
    [Theory]
    [InlineData(1280, 800)]
    [InlineData(1920, 1080)]
    public void Sample_window_renders_a_PNG_of_exactly_the_requested_size_and_not_blank(int w, int h)
    {
        StaTestRunner.Run(() =>
        {
            var vm = SelfTestSampleData.Create(null, a => a(), DateTimeOffset.Now, "SAMPLE DATA");
            var win = new MainWindow
            {
                DataContext = vm, WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, MinWidth = 0, MinHeight = 0,
                Width = w, Height = h, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false,
            };
            win.Show(); ViewTestHost.Settle(win);
            vm.InitializeAsync().GetAwaiter().GetResult(); ViewTestHost.Settle(win);
            var root = (FrameworkElement)win.Content;
            Assert.Equal(w, (int)Math.Round(root.ActualWidth)); Assert.Equal(h, (int)Math.Round(root.ActualHeight));
            var path = Path.Combine(Path.GetTempPath(), "vaani_polish_" + Guid.NewGuid().ToString("N") + ".png");
            try
            {
                var r = SelfTestRenderer.WritePng(root, w, h, path);
                Assert.Equal(0, r.ExitCode);
                var dec = BitmapDecoder.Create(new Uri(path), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
                Assert.Equal(w, dec.Frames[0].PixelWidth); Assert.Equal(h, dec.Frames[0].PixelHeight);
                var px = new byte[w * h * 4]; new FormatConvertedBitmap(dec.Frames[0], System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, w * 4, 0);
                int lit = 0; for (var i = 0; i < px.Length; i += 4 * 7) if (ThemePolishViewTests.Lum(px[i + 2], px[i + 1], px[i]) > 0.3) lit++;
                Assert.True(lit > 500, "PNG looks blank, lit samples: " + lit);
                // every ribbon word is live (sample status), the badge is visible
                Assert.Equal("brain: self", vm.Ribbon.BrainText);
                Assert.Equal(Visibility.Visible, ((UIElement)ViewTestHost.FindAny(win, "SampleBadgeBox")!).Visibility);
            }
            finally { if (File.Exists(path)) File.Delete(path); }
            win.Close();
        });
    }
}
