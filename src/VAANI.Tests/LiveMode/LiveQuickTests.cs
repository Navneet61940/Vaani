using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.LiveMode;

// Owner 2026-12-18: every Live step was an 8-13 s model call. A plain order is now planned without the model (LiveQuick); anything unclear still goes to the model.
public sealed class LiveQuickTests
{
    private static ScreenContext Ctx(string title, params string[] buttons) =>
        new(new ScreenWindow(title, "app", new ScreenRect(0, 0, 800, 600)),
            buttons.Select((b, i) => new ScreenItem("i" + i, b, new ScreenRect(10 + i * 50, 10, 40, 20), "Button", ScreenItem.SrcUia)).ToList());
    private static ScreenContext Calc() => Ctx("Calculator", "Zero", "One", "Two", "Three", "Four", "Five", "Six", "Seven", "Eight", "Nine", "Plus", "Minus", "Multiply by", "Divide by", "Equals", "Decimal separator");

    [Theory]
    [InlineData("Open Notepad", "open_app", "Notepad")]
    [InlineData("please open the calculator", "open_app", "calculator")]
    [InlineData("notepad kholo", "open_app", "notepad")]
    [InlineData("Vaani, open Chrome", "open_app", "Chrome")]
    [InlineData("नोटपैड खोलो", "open_app", "नोटपैड")]
    public void A_plain_open_order_needs_no_model(string said, string kind, string app)
    {
        var p = LiveQuick.TryPlan(said, null); Assert.NotNull(p);
        Assert.Single(p!.Steps); Assert.Equal(kind, p.Steps[0].Do); Assert.Equal(app, p.Steps[0].App);
    }

    [Theory]
    [InlineData("Open Notepad")]
    [InlineData("open calculator")]
    public void A_program_is_still_opened_as_a_program(string said) => Assert.Equal("open_app", LiveQuick.TryPlan(said, null)!.Steps[0].Do);

    [Theory]
    [InlineData("YouTube. Open YouTube.")]
    [InlineData("Open Notepad. Open Notepad")]
    public void A_sentence_said_twice_is_planned_from_its_last_sentence_only(string said)
    {
        var p = LiveQuick.TryPlan(said, null); Assert.NotNull(p);
        Assert.Single(p!.Steps); Assert.Equal("open_app", p.Steps[0].Do); Assert.DoesNotContain(".", p.Steps[0].App);
    }

    [Fact]
    public void Two_different_things_in_a_row_are_left_to_the_model() => Assert.Null(LiveQuick.TryPlan("I am tired. Maybe open something later", null));

    [Theory]
    [InlineData("Type hello world", "hello world")]
    [InlineData("type hello from Vaani", "hello from Vaani")]
    [InlineData("likho namaste duniya", "namaste duniya")]
    public void A_plain_type_order_types_the_words_as_said(string said, string text)
    {
        var p = LiveQuick.TryPlan(said, null); Assert.NotNull(p);
        Assert.Equal("type", p!.Steps[0].Do); Assert.Equal(text, p.Steps[0].Text);
    }

    [Theory]
    [InlineData("scroll down", "down")] [InlineData("Scroll up", "up")] [InlineData("neeche scroll karo", "down")] [InlineData("upar scroll karo", "up")]
    public void Scroll_orders_need_no_model(string said, string dir) => Assert.Equal(dir, LiveQuick.TryPlan(said, null)!.Steps[0].Direction);

    [Fact]
    public void Click_resolves_only_to_exactly_one_visible_control_by_its_own_name()
    {
        var c = Calc();
        Assert.Equal("Five", LiveQuick.TryPlan("click number 5", c)!.Steps[0].Name);
        Assert.Equal("Equals", LiveQuick.TryPlan("press equals", c)!.Steps[0].Name);
        Assert.Equal("Plus", LiveQuick.TryPlan("plus dabao", c)!.Steps[0].Name);
        Assert.Null(LiveQuick.TryPlan("click the banana", c));                 // no such control: the model decides
        Assert.Null(LiveQuick.TryPlan("click five", null));                    // nothing on screen read
    }

    [Fact]
    public void A_sum_starts_with_Clear_when_the_Calculator_has_that_button()
    {
        var c = Ctx("Calculator", "Zero", "One", "Two", "Three", "Plus", "Equals", "Clear");
        Assert.Equal(new[] { "Clear", "One", "Plus", "Two", "Equals" }, LiveQuick.TryPlan("1 plus 2", c)!.Steps.Select(s => s.Name));
    }

    [Fact]
    public void A_calculation_on_the_Calculator_becomes_the_key_presses_in_order()
    {
        var p = LiveQuick.TryPlan("calculate 2 plus 3", Calc())!;
        Assert.Equal(new[] { "Two", "Plus", "Three", "Equals" }, p.Steps.Select(s => s.Name));
        Assert.Equal(new[] { "One", "Two", "Multiply by", "Four", "Equals" }, LiveQuick.TryPlan("12 times 4", Calc())!.Steps.Select(s => s.Name));
        Assert.Equal(new[] { "One", "Decimal separator", "Five", "Divide by", "Three", "Equals" }, LiveQuick.TryPlan("what is 1.5 divided by 3", Calc())!.Steps.Select(s => s.Name));
        var first = LiveQuick.TryPlan("calculate 2 plus 3", Ctx("Notepad", "Equals"))!;   // not the Calculator yet: open it first, plan the clicks again once it is in front
        Assert.True(first.More); Assert.Equal("open_app", first.Steps[0].Do); Assert.Equal("Calculator", first.Steps[0].App);
    }

    [Theory]
    [InlineData("write a letter to my boss")] [InlineData("open the pdf file in downloads")] [InlineData("type a long story about a river")]
    [InlineData("open something useful")] [InlineData("ye kya hai")] [InlineData("what is the capital of France")] [InlineData("stop")] [InlineData("open notepad and type hello")]
    public void Anything_that_is_not_a_plain_complete_order_goes_to_the_model(string said) => Assert.Null(LiveQuick.TryPlan(said, Calc()));
}