// Property-style tests for the Brain-Ears validator and policy (A4a): seeded random inputs (fixed seeds, reproducible) must never throw,
// and every result must keep the contract invariants. Ports the safety intent of the original voice-understand design.
using System.Text;
using System.Text.Json;
using VAANI.Brain.Ears;
using Xunit;

namespace VAANI.Tests.BrainEars;

public sealed class A4aEarsPropertyTests
{
    private static readonly RunningTask[] Running = [new("msn_a1", "top 5 news"), new("msn_b2", "HR website"), new("काम_3", "हिंदी रिपोर्ट")];
    private static readonly string[] Words =
        ["stop_all", "cancel_one", "task", "unclear", "yes", "no", "unsure", "msn_a1", "msn_b2", "काम_3", "सब रोक दो", "sab kaam band karo",
         "STOP_ALL", "Yes", " no", "null", "{", "}", "[", "]", ":", ",", "\"", "\\", "<think>", "</think>", "```json", "```", "\u0000", "\uD800", "😀", "\n"];

    private static EarsContext Ctx(Random r) => EarsContext.Build(new EarsInput
    {
        Text = "x",
        Running = r.Next(3) == 0 ? [] : Running,
        Pending = r.Next(2) == 0 ? null : "Which folder?",
        Via = (EarsVia)r.Next(4),
        Explicit = r.Next(2) == 0,
        Speaking = r.Next(2) == 0,
    });

    private static void AssertInvariants(EarsPacket? p, EarsContext ctx)
    {
        if (p is null) return;
        Assert.True(Enum.IsDefined(p.Act));
        Assert.True(Enum.IsDefined(p.Addressed));
        Assert.True(p.Confidence is >= 0 and <= 1, $"confidence {p.Confidence}");
        Assert.Equal("model", p.By);
        Assert.NotNull(p.Reason);
        Assert.True(p.Reason.Length <= EarsPacketValidator.ReasonMax);
        if (p.Target is not null)
        {
            Assert.Equal(EarsAct.CancelOne, p.Act);
            Assert.Contains(ctx.Running, t => t.Id == p.Target);
        }
        if (p.Act == EarsAct.CancelOne) Assert.NotNull(p.Target);
        if (p.Act == EarsAct.AnswerPending) Assert.False(string.IsNullOrEmpty(ctx.Pending));
        if (p.InvalidTarget) Assert.Equal(EarsAct.Unclear, p.Act);
        var d = EarsPolicy.Decide(p, ctx);
        AssertDecision(p, d);
    }

    private static void AssertDecision(EarsPacket? p, EarsDecision d)
    {
        Assert.True(Enum.IsDefined(d.Do));
        Assert.NotNull(d.Reason);
        var control = d.Do is EarsDecisionKind.ControlStopAll or EarsDecisionKind.ControlStopSpeech or EarsDecisionKind.ControlCancelOne;
        if (p is null) { Assert.Equal(EarsDecisionKind.Pass, d.Do); return; }
        if (p.Addressed == EarsAddressed.No)
        {
            Assert.False(control, "addressed:no must never yield a control decision");
            Assert.NotEqual(EarsDecisionKind.ScreenExplain, d.Do);
            Assert.NotEqual(EarsDecisionKind.OverlayClear, d.Do);
        }
        if (d.Do == EarsDecisionKind.ControlCancelOne) Assert.False(string.IsNullOrEmpty(d.Target));
        if (control) Assert.True(EarsWire.IsControl(p.Act));
        if (d.Do is EarsDecisionKind.ScreenExplain or EarsDecisionKind.OverlayClear) Assert.True(EarsWire.IsScreen(p.Act));
    }

    private static string Garbage(Random r)
    {
        var len = r.Next(0, 200);
        var sb = new StringBuilder(len);
        for (var i = 0; i < len; i++)
        {
            sb.Append(r.Next(6) switch
            {
                0 => Words[r.Next(Words.Length)],
                1 => ((char)r.Next(0x20, 0x7F)).ToString(),
                2 => ((char)r.Next(0x0900, 0x097F)).ToString(),   // Devanagari
                3 => ((char)r.Next(0, 0xFFFF)).ToString(),        // anything, lone surrogates included
                4 => "{\"",
                _ => " ",
            });
        }
        return sb.ToString();
    }

    private static object? RandomValue(Random r, int depth)
    {
        switch (r.Next(depth > 3 ? 7 : 9))
        {
            case 0: return null;
            case 1: return r.Next(2) == 0;
            case 2: return r.NextDouble() * 4 - 2;
            case 3: return r.Next(int.MinValue, int.MaxValue);
            case 4: return Words[r.Next(Words.Length)];
            case 5: return EarsWire.Act(EarsWire.AllActs[r.Next(EarsWire.AllActs.Count)]);
            case 6: return new[] { "yes", "no", "unsure" }[r.Next(3)];
            case 7: return Enumerable.Range(0, r.Next(4)).Select(_ => RandomValue(r, depth + 1)).ToList();
            default:
                var o = new Dictionary<string, object?>();
                for (var i = r.Next(4); i > 0; i--) o["k" + r.Next(5)] = RandomValue(r, depth + 1);
                return o;
        }
    }

    private static string RandomPacketJson(Random r)
    {
        var o = new Dictionary<string, object?>();
        string[] keys = ["addressed", "act", "target", "confidence", "reason", "extra"];
        foreach (var k in keys)
        {
            if (r.Next(5) == 0) continue;
            o[k] = k switch
            {
                "addressed" when r.Next(3) > 0 => new[] { "yes", "no", "unsure" }[r.Next(3)],
                "act" when r.Next(3) > 0 => EarsWire.Act(EarsWire.AllActs[r.Next(EarsWire.AllActs.Count)]),
                "target" when r.Next(2) > 0 => new[] { "msn_a1", "msn_b2", "काम_3", "msn_zzz", "" }[r.Next(5)],
                "confidence" when r.Next(3) > 0 => r.Next(4) switch { 0 => (object)(r.NextDouble() * 3 - 1), 1 => (r.NextDouble() * 2 - 0.5).ToString(System.Globalization.CultureInfo.InvariantCulture), 2 => "NaN", _ => r.NextDouble() },
                _ => RandomValue(r, 0),
            };
        }
        return JsonSerializer.Serialize(o);
    }

    [Theory]
    [InlineData(11)]
    [InlineData(2024)]
    [InlineData(90210)]
    public void Validate_NeverThrows_OnGarbage(int seed)
    {
        var r = new Random(seed);
        for (var i = 0; i < 2000; i++)
        {
            var ctx = Ctx(r);
            var raw = Garbage(r);
            var p = EarsPacketValidator.Validate(raw, ctx);
            AssertInvariants(p, ctx);
        }
    }

    [Theory]
    [InlineData(7)]
    [InlineData(4242)]
    public void Validate_RandomJsonObjects_KeepInvariants(int seed)
    {
        var r = new Random(seed);
        var accepted = 0;
        for (var i = 0; i < 2000; i++)
        {
            var ctx = Ctx(r);
            var json = RandomPacketJson(r);
            var variant = r.Next(6) switch
            {
                0 => json,
                1 => json[..r.Next(json.Length + 1)],                       // truncated
                2 => "<think>" + Garbage(r) + "</think>" + json,              // reasoning first
                3 => "```json\n" + json + "\n```",                           // fenced
                4 => Garbage(r) + json + Garbage(r),                          // prose around
                _ => json.Replace("\"", r.Next(2) == 0 ? "'" : "\"\""),     // broken quoting
            };
            var p = EarsPacketValidator.Validate(variant, ctx);
            if (p is not null) accepted++;
            AssertInvariants(p, ctx);
        }
        Assert.True(accepted > 100, $"the generator must also produce valid packets (accepted {accepted})");
    }

    [Fact]
    public void Validate_DeepAndHugeInput_NeverThrows()
    {
        var ctx = EarsContext.Build(new EarsInput { Running = Running });
        string[] cases =
        [
            "{\"addressed\":\"yes\",\"act\":\"task\",\"x\":" + new string('[', 100_000) + new string(']', 100_000) + "}",
            "{\"addressed\":\"yes\",\"act\":\"task\",\"x\":" + string.Concat(Enumerable.Repeat("{\"a\":", 5_000)) + "1" + new string('}', 5_000) + "}",
            "{\"addressed\":\"yes\",\"act\":\"task\",\"reason\":\"" + new string('क', 2_000_000) + "\"}",
            new string('{', 500_000),
            string.Concat(Enumerable.Repeat("<think>", 200_000)) + "{\"addressed\":\"yes\",\"act\":\"chat\"}",
            string.Concat(Enumerable.Repeat("</think>", 200_000)),
            string.Concat(Enumerable.Repeat("```", 200_000)),
            "{\"addressed\":\"yes\",\"act\":\"task\",\"confidence\":" + new string('9', 100_000) + "}",
            "{\"addressed\":\"yes\",\"act\":\"stop_all\",\"confidence\":0.9,\"reason\":\"\\uD800\\uDC00\\uDFFF\"}",
        ];
        foreach (var c in cases)
        {
            var p = EarsPacketValidator.Validate(c, ctx);
            AssertInvariants(p, ctx);
        }
        Assert.Null(EarsPacketValidator.Validate(cases[0], ctx));   // beyond the depth limit: no packet
        Assert.Equal(100, EarsPacketValidator.Validate(cases[2], ctx)!.Reason.Length);
        Assert.Equal(EarsAct.Chat, EarsPacketValidator.Validate(cases[4], ctx)!.Act);   // unclosed think: the object after it counts
        Assert.Equal(0.5, EarsPacketValidator.Validate(cases[7], ctx)!.Confidence);     // 1e100000-ish overflow -> 0.5
    }

    [Fact]
    public void Decide_AllCombinations_NeverThrow_NeverControlWhenNotAddressed()
    {
        double[] confidences = [0, 0.1, 0.49, 0.5, 0.54, 0.55, 0.59, 0.6, 0.69, 0.7, 0.71, 0.95, 1, -1, 2, double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        string?[] targets = [null, "", "msn_a1", "msn_zzz"];
        var count = 0;
        foreach (var act in EarsWire.AllActs)
        foreach (var addressed in Enum.GetValues<EarsAddressed>())
        foreach (var c in confidences)
        foreach (var target in targets)
        foreach (var via in Enum.GetValues<EarsVia>())
        foreach (var isExplicit in new[] { false, true })
        foreach (var speaking in new[] { false, true })
        foreach (var running in new[] { false, true })
        {
            var ctx = EarsContext.Build(new EarsInput { Via = via, Explicit = isExplicit, Speaking = speaking, Running = running ? Running : [], Pending = running ? "q" : null });
            var p = new EarsPacket(addressed, act, target, c, target ?? "r", "model");
            var d = EarsPolicy.Decide(p, ctx);
            AssertDecision(p, d);
            if (d.Do == EarsDecisionKind.ControlCancelOne) Assert.Equal(target, d.Target);
            if (d.Do is EarsDecisionKind.ControlStopAll or EarsDecisionKind.ControlStopSpeech or EarsDecisionKind.ControlCancelOne)
            {
                var need = isExplicit || speaking || via == EarsVia.Button ? EarsPolicy.ExplicitThreshold : EarsPolicy.ControlThreshold;
                Assert.True(double.IsFinite(c) && c >= need, $"control at confidence {c} below {need}");
            }
            // only a not-for-her STOP order is dropped when she was called (reported speech); everything else answers the caller
            if (d.Do == EarsDecisionKind.Drop && !(EarsWire.IsControl(act) && addressed == EarsAddressed.No))
                Assert.False(isExplicit || via == EarsVia.Button, "she is never silent to someone who called her");
            count++;
        }
        Assert.Equal(11 * 3 * 18 * 4 * 4 * 2 * 2 * 2, count);
        // null packet and null context too
        Assert.Equal(EarsDecisionKind.Pass, EarsPolicy.Decide(null, null!).Do);
    }

    [Theory]
    [InlineData(3)]
    [InlineData(31337)]
    public void Decide_RandomHandBuiltPackets_NeverThrow(int seed)
    {
        var r = new Random(seed);
        for (var i = 0; i < 2000; i++)
        {
            var p = r.Next(10) == 0 ? null : new EarsPacket((EarsAddressed)r.Next(-1, 4), (EarsAct)r.Next(-1, 12),
                r.Next(3) == 0 ? null : Garbage(r), r.NextDouble() * 3 - 1, r.Next(4) == 0 ? null! : Garbage(r), "model", r.Next(2) == 0);
            var ctx = r.Next(10) == 0 ? null! : Ctx(r);
            var d = EarsPolicy.Decide(p, ctx);
            Assert.True(Enum.IsDefined(d.Do));
            if (p is not null && p.Addressed == EarsAddressed.No)
                Assert.DoesNotContain(d.Do, new[] { EarsDecisionKind.ControlStopAll, EarsDecisionKind.ControlStopSpeech, EarsDecisionKind.ControlCancelOne });
            if (d.Do == EarsDecisionKind.ControlCancelOne) Assert.False(string.IsNullOrEmpty(d.Target));
            // an act outside the closed set is never carried out (it may still be judged as pass / drop / unclear)
            if (p is not null && !Enum.IsDefined(p.Act))
                Assert.Contains(d.Do, new[] { EarsDecisionKind.Pass, EarsDecisionKind.Drop, EarsDecisionKind.Unclear });
        }
    }

    [Theory]
    [InlineData(5)]
    [InlineData(777)]
    public void Build_RandomInput_NeverThrows_AndBounds(int seed)
    {
        var r = new Random(seed);
        for (var i = 0; i < 2000; i++)
        {
            var input = new EarsInput
            {
                Text = Garbage(r),
                Via = (EarsVia)r.Next(-2, 6),
                Running = Enumerable.Range(0, r.Next(12)).Select(_ => r.Next(8) == 0 ? null! : new RunningTask(r.Next(5) == 0 ? null! : Garbage(r), Garbage(r))).ToList(),
                Pending = r.Next(3) == 0 ? null : Garbage(r),
                Recent = Enumerable.Range(0, r.Next(10)).Select(_ => r.Next(8) == 0 ? null! : new RecentLine(Words[r.Next(Words.Length)], Garbage(r))).ToList(),
                AsrConfidence = r.Next(4) switch { 0 => null, 1 => double.NaN, 2 => r.NextDouble() * 2 - 0.5, _ => double.PositiveInfinity },
            };
            var ctx = EarsContext.Build(input);
            Assert.True(ctx.Sentence.Length <= 400);
            Assert.True(ctx.Running.Count <= 6);
            Assert.All(ctx.Running, t => Assert.True(t.Id.Length is > 0 and <= 40 && t.Title.Length <= 80));
            Assert.True(ctx.Pending is null || ctx.Pending.Length is > 0 and <= 200);
            Assert.True(ctx.Recent.Count <= 4);
            Assert.All(ctx.Recent, x => Assert.True((x.Who is "person" or "assistant") && x.Text.Length <= 120));
            // a tiny positive value (< 0.005) rounds to 0.00, as Math.round(x*100)/100 in the source
            Assert.True(ctx.AsrConfidence is null || (double.IsFinite(ctx.AsrConfidence.Value) && ctx.AsrConfidence >= 0));
            if (input.AsrConfidence is not double a || !double.IsFinite(a) || a <= 0) Assert.Null(ctx.AsrConfidence);
            Assert.True(Enum.IsDefined(ctx.Via));
        }
    }
}
