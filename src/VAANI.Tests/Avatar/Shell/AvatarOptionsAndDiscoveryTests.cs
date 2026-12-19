using System;
using System.IO;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;
using Xunit;

namespace VAANI.Tests.Avatar.Shell;

public class AvatarOptionsAndDiscoveryTests
{
    [Theory]
    [InlineData("0", 0)] [InlineData("-125", -125)] [InlineData("45", 45)] [InlineData("+30", 30)]
    [InlineData("-500", -125)] [InlineData("999", 45)]            // clamped into the allowed range
    [InlineData("", 0)] [InlineData("abc", 0)] [InlineData(null, 0)] [InlineData("1.5", 0)]   // unreadable = default 0, never an exception
    public void Latency_is_parsed_and_clamped_to_minus125_plus45(string? raw, int expected) => Assert.Equal(expected, AvatarOptions.ParseLatency(raw));

    [Theory]
    [InlineData("low", AvatarQuality.Low)] [InlineData("HIGH", AvatarQuality.High)] [InlineData(" medium ", AvatarQuality.Medium)]
    [InlineData("ultra", AvatarQuality.Medium)] [InlineData("", AvatarQuality.Medium)] [InlineData(null, AvatarQuality.Medium)]
    public void Quality_words_parse_and_anything_else_is_medium(string? raw, AvatarQuality expected) => Assert.Equal(expected, AvatarOptions.ParseQuality(raw));

    [Fact]
    public void Defaults_are_empty_path_zero_latency_medium_not_reduced()
    {
        var d = AvatarOptions.Default;
        Assert.Equal("", d.ModelPath); Assert.Equal(0, d.LipSyncLatencyMs); Assert.Equal(AvatarQuality.Medium, d.Quality); Assert.False(d.ReduceMotion);
        Assert.Equal("avatar.model.path", SettingKeys.AvatarModelPath);
        Assert.Equal("avatar.hologram.quality", SettingKeys.AvatarHologramQuality);
    }

    private sealed class TempDir : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-avd-" + Guid.NewGuid().ToString("N"));
        public TempDir() => Directory.CreateDirectory(Path);
        public string Write(string name, string text = "glTF") { var p = System.IO.Path.Combine(Path, name); File.WriteAllText(p, text); return p; }
        public void Dispose() { try { Directory.Delete(Path, true); } catch (IOException) { } }
    }

    [Fact]
    public void Empty_setting_and_missing_folder_means_clay_bust_with_no_failure()
    {
        var r = AvatarModelDiscovery.Resolve("", System.IO.Path.Combine(System.IO.Path.GetTempPath(), "vaani-avd-missing-" + Guid.NewGuid().ToString("N")));
        Assert.Null(r.Path); Assert.Null(r.Failure); Assert.Equal(AvatarModelDiscovery.Source.None, r.From);
    }

    [Fact]
    public void Empty_setting_takes_the_first_vrm_of_the_folder_in_name_order_and_ignores_other_files()
    {
        using var d = new TempDir();
        d.Write("notes.txt"); d.Write("b-model.VRM"); var a = d.Write("a-model.vrm"); d.Write("c.glb");
        var r = AvatarModelDiscovery.Resolve(null, d.Path);
        Assert.Equal(a, r.Path); Assert.Equal(AvatarModelDiscovery.Source.Folder, r.From);
    }

    [Fact]
    public void A_setting_path_wins_over_the_folder()
    {
        using var d = new TempDir(); using var o = new TempDir();
        d.Write("folder.vrm"); var chosen = o.Write("mine.vrm");
        var r = AvatarModelDiscovery.Resolve("\"" + chosen + "\"", d.Path);     // pasted with quotes
        Assert.Equal(chosen, r.Path); Assert.Equal(AvatarModelDiscovery.Source.Setting, r.From);
    }

    [Fact]
    public void A_bad_setting_path_is_a_typed_failure_and_does_not_fall_back_to_the_folder_silently()
    {
        using var d = new TempDir(); d.Write("folder.vrm"); var txt = d.Write("model.txt"); var empty = d.Write("zero.vrm", "");
        var missing = AvatarModelDiscovery.Resolve(System.IO.Path.Combine(d.Path, "nope.vrm"), d.Path);
        Assert.Null(missing.Path); Assert.Equal("file not found", missing.Failure);
        Assert.Equal("not a .vrm file", AvatarModelDiscovery.Resolve(txt, d.Path).Failure);
        Assert.Equal("file is empty", AvatarModelDiscovery.Resolve(empty, d.Path).Failure);
        Assert.NotNull(AvatarModelDiscovery.Resolve("C:\\bad|name<>.vrm", d.Path).Failure);   // illegal characters: typed failure, no throw
    }
}
