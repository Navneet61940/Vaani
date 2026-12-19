using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Shell.Startup;
using VAANI.Tests.Shell;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public class AvatarSequenceSelfTestTests
{
    [Fact]
    public void The_sequence_lists_every_required_state_in_order()
    {
        Assert.Equal(new[] { "idle", "listening", "thinking", "speak_aa", "speak_ih", "speak_ou", "speak_ee", "speak_oh", "happy", "concerned", "apologetic", "surprised", "estop" },
            AvatarSequenceSelfTest.Steps.Select(s => s.Name));
    }

    [Theory] [InlineData("aa", 2)] [InlineData("ih", 6)] [InlineData("ou", 7)] [InlineData("ee", 4)] [InlineData("oh", 8)]
    public void Each_mouth_shape_uses_the_sapi_viseme_that_shows_it_most(string vowel, int id)
    {
        Assert.Equal(id, AvatarSequenceSelfTest.SapiVisemeFor(vowel));
        // the engine's own table agrees: that viseme drives that vowel channel the strongest
        var channel = Array.IndexOf(new[] { "aa", "ih", "ou", "ee", "oh" }, vowel);
        var w = Enumerable.Range(0, 5).Select(c => VAANI.Render.Face.FaceVisemes.Weight(id, c, 0f)).ToArray();
        Assert.Equal(w.Max(), w[channel]);
    }

    [Fact]
    public void Missing_dev_models_are_skipped_with_an_honest_message_not_faked()
    {
        var empty = Path.Combine(Path.GetTempPath(), "vaani-avd-dev-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
        try
        {
            var m = AvatarSequenceSelfTest.ResolveModels(Array.Empty<string>(), empty);
            var dev = m.Where(x => x.Label.StartsWith("Seed-san") || x.Label.StartsWith("VRoid")).ToList();
            Assert.Equal(2, dev.Count);
            Assert.All(dev, d => { Assert.Null(d.Path); Assert.Contains("dev model absent", d.SkipReason); Assert.Contains("never bundled", d.SkipReason); });
        }
        finally { Directory.Delete(empty, true); }
    }

    [Fact]
    public void Present_dev_models_are_picked_up_and_explicit_models_are_validated()
    {
        var root = Path.Combine(Path.GetTempPath(), "vaani-avd-dev-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "Seed-san")); Directory.CreateDirectory(Path.Combine(root, "VRoid-pixiv"));
        File.WriteAllText(Path.Combine(root, "Seed-san", "Seed-san.vrm"), "x"); File.WriteAllText(Path.Combine(root, "VRoid-pixiv", "2818922592115760586.vrm"), "x");
        try
        {
            var m = AvatarSequenceSelfTest.ResolveModels(Array.Empty<string>(), root);
            Assert.Equal(2, m.Count); Assert.All(m, x => { Assert.NotNull(x.Path); Assert.Null(x.SkipReason); });
            var bad = AvatarSequenceSelfTest.ResolveModels(new[] { Path.Combine(root, "nope.vrm") }, root);
            Assert.Null(Assert.Single(bad).Path); Assert.Contains("file not found", bad[0].SkipReason);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Contact_sheet_is_drawn_from_the_frames_and_is_not_blank()
    {
        StaTestRunner.Run(() =>
        {
            var dir = Path.Combine(Path.GetTempPath(), "vaani-avd-sheet-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir);
            try
            {
                string Frame(string name, int w, int h, byte r)
                {
                    var px = new byte[w * h * 4];
                    for (var i = 0; i < px.Length; i += 4) { px[i] = 40; px[i + 1] = 90; px[i + 2] = r; px[i + 3] = 255; }
                    var p = Path.Combine(dir, name);
                    var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgra32, null, px, w * 4)));
                    using var fs = File.Create(p); enc.Save(fs); return p;
                }
                var shots = new List<AvatarSequenceSelfTest.Shot>();
                for (var i = 0; i < 3; i++) shots.Add(new AvatarSequenceSelfTest.Shot("step " + i, Frame("f" + i + ".png", 360, 640, (byte)(80 + i * 60)), Frame("b" + i + ".png", 640, 640, 200)));
                var sheet = Path.Combine(dir, "sheet.png");
                AvatarSequenceSelfTest.WriteContactSheet("title", shots, sheet);
                var bmp = new BitmapImage(); bmp.BeginInit(); bmp.CacheOption = BitmapCacheOption.OnLoad; bmp.UriSource = new Uri(sheet); bmp.EndInit();
                var buf = new byte[bmp.PixelWidth * bmp.PixelHeight * 4];
                new FormatConvertedBitmap(bmp, PixelFormats.Bgra32, null, 0).CopyPixels(buf, bmp.PixelWidth * 4, 0);
                var opaque = 0; for (var i = 3; i < buf.Length; i += 4) if (buf[i] == 255) opaque++;
                Assert.True(opaque > buf.Length / 4 * 0.9, "contact sheet is blank/transparent: " + opaque);
            }
            finally { Directory.Delete(dir, true); }
        });
    }
}
