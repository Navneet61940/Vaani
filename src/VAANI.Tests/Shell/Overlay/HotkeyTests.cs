using VAANI.Shell.Overlay;
using Xunit;

namespace VAANI.Tests.Shell.Overlay;

public class HotkeyTests
{
    [Fact]
    public void Ctrl_Alt_O_parses()
    {
        var r = HotkeyParser.Parse("Ctrl+Alt+O");
        Assert.True(r.Ok);
        Assert.Equal((uint)'O', r.Spec!.VirtualKey);
        Assert.Equal(HotkeyModifiers.Control | HotkeyModifiers.Alt | HotkeyModifiers.NoRepeat, r.Spec.Modifiers);
        Assert.Equal(0x2u | 0x1u | 0x4000u, (uint)r.Spec.Modifiers);
    }

    [Fact]
    public void Ctrl_period_parses_to_oem_period()
    {
        var r = HotkeyParser.Parse("ctrl+.");
        Assert.True(r.Ok);
        Assert.Equal(0xBEu, r.Spec!.VirtualKey);
    }

    [Theory]
    [InlineData("Ctrl+Shift+F5", 0x74u)]
    [InlineData("Win+Alt+Space", 0x20u)]
    [InlineData("Ctrl+7", (uint)'7')]
    public void Other_keys_parse(string text, uint vk)
        => Assert.Equal(vk, HotkeyParser.Parse(text).Spec!.VirtualKey);

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("Ctrl+")]
    [InlineData("Ctrl+Alt")]
    [InlineData("O")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Ctrl+A+B")]
    [InlineData("Ctrl+F25")]
    public void Bad_text_is_a_typed_error_not_a_guess(string text)
    {
        var r = HotkeyParser.Parse(text);
        Assert.False(r.Ok);
        Assert.False(string.IsNullOrEmpty(r.Error));
    }

    [Fact]
    public void Null_is_an_error()
        => Assert.False(HotkeyParser.Parse(null).Ok);

    [Fact]
    public void Default_hotkey_texts_both_parse()
    {
        Assert.True(HotkeyParser.Parse(HotkeyService.ToggleScreenLensText).Ok);
        Assert.True(HotkeyParser.Parse(HotkeyService.StopAllText).Ok);
    }

    [Fact]
    public void Dispatch_calls_the_mapped_handler_only_without_registering_anything()
    {
        int lens = 0, stop = 0;
        using var s = new HotkeyService(() => lens++, () => stop++);
        s.MapForTest(1, HotkeyAction.ToggleScreenLens);
        s.MapForTest(2, HotkeyAction.StopAll);
        Assert.True(s.Dispatch(2)); Assert.True(s.Dispatch(1)); Assert.True(s.Dispatch(1));
        Assert.False(s.Dispatch(99));
        Assert.Equal((2, 1), (lens, stop));
    }
}
