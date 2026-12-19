using System;
using System.IO;
using System.Windows.Media.Imaging;
using VAANI.Shell.Assets;
using Xunit;

namespace VAANI.Tests.Shell.Assets;

public class IcoGeneratorTests
{
    private static string AssetsDir()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        while (d is not null && !File.Exists(Path.Combine(d.FullName, "Vaani.sln"))) d = d.Parent;
        Assert.NotNull(d);
        return Path.Combine(d!.FullName, "src", "VAANI.Shell", "Assets");
    }

    private static void AssertValidIco(byte[] ico, int[] sizes)
    {
        Assert.Equal(0, BitConverter.ToUInt16(ico, 0));
        Assert.Equal(1, BitConverter.ToUInt16(ico, 2));
        Assert.Equal(sizes.Length, BitConverter.ToUInt16(ico, 4));
        var pngSig = new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A };
        for (var i = 0; i < sizes.Length; i++)
        {
            var e = 6 + 16 * i;
            var wb = ico[e]; var hb = ico[e + 1];
            Assert.Equal(sizes[i] >= 256 ? 0 : sizes[i], wb);
            Assert.Equal(sizes[i] >= 256 ? 0 : sizes[i], hb);
            Assert.Equal(1, BitConverter.ToUInt16(ico, e + 4));
            Assert.Equal(32, BitConverter.ToUInt16(ico, e + 6));
            var len = (int)BitConverter.ToUInt32(ico, e + 8); var off = (int)BitConverter.ToUInt32(ico, e + 12);
            Assert.True(len > 100 && off + len <= ico.Length);
            Assert.Equal(pngSig, ico.AsSpan(off, 8).ToArray());
            var png = BitmapFrame.Create(new MemoryStream(ico, off, len), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Assert.Equal(sizes[i], png.PixelWidth);
            Assert.Equal(sizes[i], png.PixelHeight);
        }
    }

    [Fact]
    public void Generated_ico_has_header_directory_and_all_seven_sizes()
    {
        StaTestRunner.Run(() =>
        {
            var ico = IcoGenerator.Build();
            AssertValidIco(ico, new[] { 16, 24, 32, 48, 64, 128, 256 });
        });
    }

    [Fact]
    public void Writes_or_verifies_the_committed_icon()
    {
        StaTestRunner.Run(() =>
        {
            var path = Path.Combine(AssetsDir(), "vaani.ico");
            if (!File.Exists(path) || Environment.GetEnvironmentVariable("VAANI_REGEN_ICO") == "1")
                File.WriteAllBytes(path, IcoGenerator.Build());
            var ico = File.ReadAllBytes(path);
            AssertValidIco(ico, IcoGenerator.DefaultSizes);
            Assert.True(ico.Length > 5000);
        });
    }

    [Fact]
    public void Small_size_is_not_blank_and_out_of_range_sizes_are_rejected()
    {
        StaTestRunner.Run(() =>
        {
            var png = IcoGenerator.RenderPng(16);
            var f = BitmapFrame.Create(new MemoryStream(png), BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            var px = new byte[16 * 16 * 4]; new FormatConvertedBitmap(f, System.Windows.Media.PixelFormats.Bgra32, null, 0).CopyPixels(px, 16 * 4, 0);
            var distinct = new System.Collections.Generic.HashSet<int>();
            for (var i = 0; i < px.Length; i += 4) distinct.Add(px[i] | px[i + 1] << 8 | px[i + 2] << 16);
            Assert.True(distinct.Count > 3);        // plate + the mark, not one flat colour
            Assert.Throws<ArgumentOutOfRangeException>(() => IcoGenerator.RenderPng(512));
        });
    }
}
