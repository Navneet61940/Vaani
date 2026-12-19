// Owner 2026-12-15 (CCTV people detection + who it is): the three licensed ONNX models on REAL pictures, on the CPU of this PC:
// YOLOX-Nano finds the person, YuNet the face, SFace says two different photos of the same man are the same person and another man is not.
// Fixtures: public-domain official portraits of US presidents (works of the US federal government, Wikimedia Commons; see docs\MODELS.md).
// The model files are NOT in git (docs\MODELS.md: source, license, SHA-256; tools\vision-models\Get-VisionModels.ps1 fetches + verifies them):
// without them these tests are SKIPPED with the reason, never faked.
using System.Diagnostics;
using VAANI.Native.Camera;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Cctv;

internal static class VisionPaths
{
    public static string? Models => VisionModels.FindFolder(new[]
    {
        Environment.GetEnvironmentVariable("VAANI_VISION_MODELS"), @"%LOCALAPPDATA%\Vaani\models\vision",
    });

    public static string Faces => Path.Combine(AppContext.BaseDirectory, "Cctv", "Fixtures");
}

public sealed class VisionFactAttribute : FactAttribute
{
    public VisionFactAttribute()
    {
        if (VisionPaths.Models is null) Skip = @"the vision models are not on this PC (docs\MODELS.md; set VAANI_VISION_MODELS or run tools\vision-models\Get-VisionModels.ps1)";
    }
}

public sealed class VisionModelTests(ITestOutputHelper output)
{
    private static readonly Lazy<VisionModels> Models = new(() => VisionModels.TryLoad(VisionPaths.Models, out var why) ?? throw new InvalidOperationException(why));

    private static async Task<BgraPicture> Load(string name) => await ImageCodec.DecodeBgraAsync(await File.ReadAllBytesAsync(Path.Combine(VisionPaths.Faces, name)));

    [VisionFact]
    public async Task The_person_detector_finds_the_man_in_a_portrait_and_nobody_in_an_empty_scene()
    {
        var m = Models.Value;
        foreach (var f in new[] { "obama_a.jpg", "obama_b.jpg", "biden_a.jpg" })
        {
            var p = m.Persons(await Load(f));
            Assert.True(p.Count >= 1, f);
            output.WriteLine($"{f}: {p.Count} person(s), best {p.Max(x => x.Score):0.00}");
        }
        await using var sb = HikvisionSandbox.Start();
        var empty = await ImageCodec.DecodeBgraAsync(await sb["cam1"].FrameAsync(DateTimeOffset.UtcNow));
        Assert.Empty(m.Persons(empty));
    }

    [VisionFact]
    public async Task Faces_of_the_same_man_match_and_another_man_does_not()
    {
        var m = Models.Value;
        async Task<float[]> F(string name)
        {
            var img = await Load(name);
            var faces = m.Faces(img);
            Assert.Single(faces);
            return m.Feature(img, faces[0]);
        }
        var a1 = await F("obama_a.jpg");
        var a2 = await F("obama_b.jpg");
        var b = await F("biden_a.jpg");
        var same = VisionModels.Cosine(a1, a2);
        var other1 = VisionModels.Cosine(a1, b);
        var other2 = VisionModels.Cosine(a2, b);
        output.WriteLine($"same man {same:0.000}; other man {other1:0.000} / {other2:0.000} (threshold {VisionModels.SameFaceCosine})");
        Assert.True(same >= VisionModels.SameFaceCosine, $"same {same}");
        Assert.True(other1 < VisionModels.SameFaceCosine && other2 < VisionModels.SameFaceCosine, $"other {other1} {other2}");
    }

    [VisionFact]
    public void A_changed_model_file_is_refused()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-vis-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            foreach (var f in VisionModels.Pinned.Keys) File.Copy(Path.Combine(VisionPaths.Models!, f), Path.Combine(dir, f));
            using (var s = File.OpenWrite(Path.Combine(dir, VisionModels.PersonFile))) { s.Seek(100, SeekOrigin.Begin); s.WriteByte(0x42); }
            Assert.Null(VisionModels.TryLoad(dir, out var why));
            Assert.Contains("not the recorded file", why);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }

    [VisionFact]
    public async Task Milliseconds_per_frame_on_this_PC_CPU()
    {
        var m = Models.Value;
        await using var sb = HikvisionSandbox.Start();
        var frame = await ImageCodec.DecodeBgraAsync(await sb["cam1"].FrameAsync(DateTimeOffset.UtcNow));
        var portrait = await Load("obama_a.jpg");
        m.Persons(frame); m.Faces(portrait);   // warm up
        var faces = m.Faces(portrait);
        m.Feature(portrait, faces[0]);
        double Time(Action a, int n = 10) { var sw = Stopwatch.StartNew(); for (int i = 0; i < n; i++) a(); return sw.Elapsed.TotalMilliseconds / n; }
        var person = Time(() => m.Persons(frame));
        var face = Time(() => m.Faces(frame));
        var feat = Time(() => m.Feature(portrait, faces[0]));
        output.WriteLine($"CPU {Environment.ProcessorCount} logical cores: person {person:0.0} ms / 640x360 frame, faces {face:0.0} ms / frame, feature {feat:0.0} ms / face");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "vaani-vision-timing.txt"), $"person={person:0.0} face={face:0.0} feature={feat:0.0} cores={Environment.ProcessorCount}");
        Assert.True(person < 1000 && face < 1000 && feat < 1000);
    }
}
