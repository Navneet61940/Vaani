using System.IO;
using VAANI.Render.Device;
using VAANI.Render.Portrait;
using VAANI.Shell.Presence;
using Xunit;

namespace VAANI.Tests.Avatar;

/// <summary>
/// The portrait pass on a real pack. The pack is the owner's own file and is never in the repo: set VAANI_PORTRAIT_PACK to its folder (or install it
/// under %LOCALAPPDATA%\Vaani\models\avatar) and these run; otherwise they are skipped with that message. Set VAANI_AVATAR_PNG_DIR to keep the PNGs.
/// </summary>
public sealed class PortraitFactAttribute : FactAttribute
{
    public PortraitFactAttribute()
    {
        if (PortraitPack.Locate(Environment.GetEnvironmentVariable("VAANI_PORTRAIT_PACK")) is null && PortraitPack.Locate() is null)
            Skip = "no portrait pack installed (set VAANI_PORTRAIT_PACK); the owner's pack is never part of the repo, test skipped.";
    }
}

public sealed class PortraitRenderTests
{
    private static string? Pack() => PortraitPack.Locate(Environment.GetEnvironmentVariable("VAANI_PORTRAIT_PACK")) ?? PortraitPack.Locate();

    [Fact]
    public void Folder_lookup_honours_VAANI_MODELS_DIR_and_says_nothing_found_for_an_empty_folder()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-portrait-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            Assert.Null(PortraitPack.Locate(dir));
            Directory.CreateDirectory(Path.Combine(dir, "MHHighPack"));
            File.WriteAllText(Path.Combine(dir, "MHHighPack", "model.obj"), "v 0 0 0\n");
            Assert.EndsWith("MHHighPack", PortraitPack.Locate(dir));
            Assert.Throws<PortraitPackException>(() => PortraitPack.Load(Path.Combine(dir, "MHHighPack"), PortraitImageDecoder.Decode));   // no diffuse map: a typed reason, no crash
        }
        finally { Directory.Delete(dir, true); }
    }

    [PortraitFact]
    public void Real_pack_renders_idle_blink_and_the_five_mouth_shapes()
    {
        var folder = Pack();
        Assert.NotNull(folder);
        var outDir = Environment.GetEnvironmentVariable("VAANI_AVATAR_PNG_DIR") ?? Path.Combine(Path.GetTempPath(), "vaani-portrait");
        Directory.CreateDirectory(outDir);
        var pack = PortraitPack.Load(folder!, PortraitImageDecoder.Decode);
        Assert.True(pack.Vertices.Length > 20000);
        Assert.True(pack.HasExpression, pack.Note);
        using var r = new PortraitRenderer(pack, DevicePreference.Auto, 640, 720);
        void Shot(string name)
        {
            r.Render();
            var bgra = r.ReadbackBgra();
            Assert.Contains(bgra.Where((_, i) => i % 4 == 3), a => a > 200);   // something opaque was drawn
            SavePng(Path.Combine(outDir, "portrait_" + name + ".png"), bgra, r.Width, r.Height);
        }
        r.Update(0.5); Shot("idle");
        r.Face.Presence = PortraitPresence.Speaking;
        foreach (var (name, v) in new[] { ("aa", "2"), ("ee", "4"), ("ou", "7"), ("oh", "8"), ("closed", "21") })
        {
            r.PushViseme(v, 1f); for (int i = 0; i < 12; i++) r.Update(0.04); Shot("mouth_" + name);
        }
        r.HaltLipSync();
    }

    private static void SavePng(string path, byte[] bgra, int w, int h)
    {
        var bmp = System.Windows.Media.Imaging.BitmapSource.Create(w, h, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, bgra, w * 4);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var fs = File.Create(path); enc.Save(fs);
    }
}

