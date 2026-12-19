// Owner 2026-12-16: the fine-tuned screen brain (v5) is the shipping self brain when installed, and SCREEN FIRST follows it.
using VAANI.Brain.SelfBrain;
using VAANI.Native.SelfBrain;
using VAANI.Wiring.Assembly;
using Xunit;

namespace VAANI.Tests.WindowDesk;

public sealed class ScreenBrainShippingTests
{
    [Theory]
    [InlineData("1", false, true)]
    [InlineData("1", true, true)]
    [InlineData("0", true, false)]
    [InlineData(null, true, true)]
    [InlineData(null, false, false)]
    [InlineData("", false, false)]
    public void Screen_first_is_on_by_default_only_with_the_screen_brain_and_the_variable_always_wins(string? env, bool installed, bool expected) =>
        Assert.Equal(expected, VaaniRuntimeOptions.ScreenFirstDefault(env, () => installed));

    [Fact]
    public void A_failing_probe_never_switches_it_on() =>
        Assert.False(VaaniRuntimeOptions.ScreenFirstDefault(null, () => throw new IOException("disk")));

    [Fact]
    public void The_model_path_is_the_screen_brain_when_installed_else_the_generic_2b()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-sbmodel-" + Guid.NewGuid().ToString("N")[..6]);
        Directory.CreateDirectory(Path.Combine(dir, "selfbrain"));
        try
        {
            Assert.EndsWith(SelfBrainNames.ModelFileName, SelfBrainPaths.ModelPath(dir));
            Assert.False(SelfBrainPaths.HasScreenBrain(dir));
            File.WriteAllBytes(Path.Combine(dir, "selfbrain", SelfBrainNames.ScreenBrainModelFileName), new byte[] { 1 });
            Assert.EndsWith(SelfBrainNames.ScreenBrainModelFileName, SelfBrainPaths.ModelPath(dir));
            Assert.True(SelfBrainPaths.HasScreenBrain(dir));
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
