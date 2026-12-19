// QA 2026-12-17 TC-TXT-03: worked arithmetic only when steps are asked for; exact; negatives stay NoMatch (go to the planner).
using VAANI.Brain.Reflex;
using VAANI.Core.Models;
using Xunit;

namespace VAANI.Tests.BrainReflex;

public sealed class ArithmeticReflexTests
{
    private static readonly ArithmeticReflex A = new();

    [Theory]
    [InlineData("247 * 38 step by step", "9386")]
    [InlineData("What is 247 x 38? Show the steps", "9386")]
    [InlineData("calculate 247 × 38 step by step", "9386")]
    [InlineData("step by step: 247 + 38", "285")]
    [InlineData("1000 - 258 with steps", "742")]
    [InlineData("9386 / 38 step by step", "247")]
    [InlineData("247 * 38 samjhao", "9386")]
    public void Worked_answer_is_exact(string ask, string result)
    {
        var r = A.TryAnswer(ask);
        Assert.True(r.Matched);
        Assert.Equal(ReflexKind.Arithmetic, r.Kind);
        Assert.Contains("Step 1", r.Reply);
        Assert.Contains(result, r.Reply);
    }

    [Fact]
    public void Multiplication_shows_each_place_value()
    {
        var r = A.TryAnswer("247 * 38 step by step");
        Assert.Contains("247 × 30 = 7410", r.Reply);
        Assert.Contains("247 × 8 = 1976", r.Reply);
        Assert.Contains("7410 + 1976 = 9386", r.Reply);
    }

    [Fact]
    public void Division_with_remainder_and_by_zero()
    {
        Assert.Contains("= 3 remainder 1", A.TryAnswer("100 / 33 step by step").Reply);
        Assert.Contains("undefined", A.TryAnswer("5 / 0 step by step").Reply);
    }

    [Theory]
    [InlineData("247 * 38")]                                   // no steps asked: not taken
    [InlineData("what is 25 * 4")]
    [InlineData("explain step by step how to build an app")]  // no expression
    [InlineData("247 * 38 and then open chrome step by step")] // not the whole utterance
    [InlineData("call 98765 - 43210 step by step please open")]
    [InlineData("")]
    public void Everything_else_is_NoMatch(string ask) => Assert.False(A.TryAnswer(ask).Matched);

    [Fact]
    public void Lane_routes_it_before_the_planner() =>
        Assert.True(new ReflexLane().Try("247 * 38 step by step", LanguageCode.English).Matched);
}

