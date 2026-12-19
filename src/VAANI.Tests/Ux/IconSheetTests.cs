using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Theme;
using VAANI.Tests.Shell.Views;
using Xunit;

namespace VAANI.Tests.Ux;

/// <summary>Renders the 25 icons; each must paint pixels. With VAANI_UX_ICON_SHEET=path.png the sheet is saved so a person can look at it.</summary>
public class IconSheetTests
{
    private static readonly string[] Names =
    {
        "Talk", "Research", "Screen", "Memory", "Settings", "Mic", "MicOff", "Send", "Stop", "Lock", "Brain", "Cloud", "Wallet", "Power", "Collapse",
        "Expand", "Work", "Globe", "Menu", "Close", "Info", "Speaker", "Shield", "Sparkle", "Folder",
    };

    [Fact]
    public void Every_icon_paints_visible_pixels_and_the_sheet_can_be_saved()
    {
        StaTestRunner.Run(() =>
        {
            var d = ThemeLoader.Load();
            var grid = new UniformGrid { Columns = 5, Background = (Brush)d["Night1Brush"], Width = 560, Height = 560 };
            System.Windows.Documents.TextElement.SetForeground(grid, (Brush)d["InkBrush"]);
            foreach (var n in Names)
            {
                var cell = new StackPanel { Margin = new Thickness(8), HorizontalAlignment = HorizontalAlignment.Center };
                var big = new System.Windows.Shapes.Path { Data = (Geometry)d["Icon." + n], Style = (Style)d["IconPath24"], LayoutTransform = new ScaleTransform(2.4, 2.4), Margin = new Thickness(0, 4, 0, 4) };
                var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
                row.Children.Add(new System.Windows.Shapes.Path { Data = (Geometry)d["Icon." + n], Style = (Style)d["IconPath16"], Margin = new Thickness(4) });
                row.Children.Add(new System.Windows.Shapes.Path { Data = (Geometry)d["Icon." + n], Style = (Style)d["IconPath"], Margin = new Thickness(4) });
                row.Children.Add(new System.Windows.Shapes.Path { Data = (Geometry)d["Icon." + n], Style = (Style)d["IconPath24"], Margin = new Thickness(4) });
                cell.Children.Add(big); cell.Children.Add(row);
                cell.Children.Add(new TextBlock { Text = n, FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center, Foreground = (Brush)d["InkSoftBrush"] });
                grid.Children.Add(cell);
            }
            grid.Resources.MergedDictionaries.Add(d);
            var w = new Window { Content = grid, Width = 560, Height = 560, WindowStyle = WindowStyle.None, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
            w.Show(); ViewTestHost.Settle(w);
            var rtb = new RenderTargetBitmap(560, 560, 96, 96, PixelFormats.Pbgra32);
            rtb.Render(grid);
            var pixels = new byte[560 * 560 * 4]; rtb.CopyPixels(pixels, 560 * 4, 0);
            // Every 112 px cell must contain bright (ink) pixels over the dark Night1 fill.
            for (var i = 0; i < Names.Length; i++)
            {
                int cx = (i % 5) * 112, cy = (i / 5) * 112, bright = 0;
                for (var y = cy; y < cy + 112; y++)
                    for (var x = cx; x < cx + 112; x++)
                        if (pixels[(y * 560 + x) * 4 + 1] > 150) bright++;
                Assert.True(bright > 40, $"Icon.{Names[i]} painted only {bright} bright pixels");
            }
            if (Environment.GetEnvironmentVariable("VAANI_UX_ICON_SHEET") is { Length: > 0 } path)
            {
                var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
                using var fs = File.Create(path); enc.Save(fs);
            }
            w.Close();
        });
    }
}
