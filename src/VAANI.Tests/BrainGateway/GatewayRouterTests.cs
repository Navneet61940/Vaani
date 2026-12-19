// Router: order, fallback, logging, budget stop, no fallback after streamed output, cancellation (PLAN section 9, G8, G9).
using VAANI.Brain.Gateway;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class GatewayRouterTests
{
    private static (ProviderRegistry reg, ListSink sink) Setup(params FakeProvider[] providers)
    {
        var reg = new ProviderRegistry();
        foreach (var p in providers)
        {
            Assert.Null(reg.Register(p));
            reg.SetEnabled(p.Id, true);
        }
        return (reg, new ListSink());
    }

    [Theory]
    [InlineData(GatewayErrorCode.Transport)]
    [InlineData(GatewayErrorCode.Http)]
    [InlineData(GatewayErrorCode.Timeout)]
    [InlineData(GatewayErrorCode.BadResponse)]
    [InlineData(GatewayErrorCode.MissingKey)]
    public async Task Falls_back_to_next_provider_on_provider_failure(GatewayErrorCode code)
    {
        var a = new FakeProvider("a", BrainProviderKind.OpenAiCompatible, "https://a.example", r => FakeProvider.Err("a", code));
        var b = new FakeProvider("b", BrainProviderKind.Anthropic, "https://b.example", r => FakeProvider.Ok("b", "from b"));
        var (reg, sink) = Setup(a, b);
        var router = new GatewayRouter(reg, sink);

        var r = await router.CompleteAsync(Req.Make(), new[] { "a", "b" });

        Assert.True(r.Success);
        Assert.Equal("b", r.ProviderId);
        Assert.Equal("from b", r.Text);
        Assert.Equal(1, a.Calls);
        Assert.Equal(1, b.Calls);
        Assert.Equal(2, sink.Attempts.Count);
        Assert.Equal(code, sink.Attempts[0].ErrorCode);
        Assert.True(sink.Attempts[0].Called);
        Assert.True(sink.Attempts[1].Success);
        Assert.Equal(10, sink.Attempts[1].TokensIn);
        Assert.Equal(20, sink.Attempts[1].TokensOut);
        Assert.Equal(sink.Attempts, r.Attempts);
    }

    [Theory]
    [InlineData(GatewayErrorCode.PrivacyBlocked)]
    [InlineData(GatewayErrorCode.BudgetExceeded)]
    [InlineData(GatewayErrorCode.Cancelled)]
    public async Task Does_not_fall_back_on_policy_errors(GatewayErrorCode code)
    {
        var a = new FakeProvider("a", BrainProviderKind.OpenAiCompatible, "https://a.example", r => FakeProvider.Err("a", code));
        var b = new FakeProvider("b", BrainProviderKind.Anthropic, "https://b.example");
        var (reg, sink) = Setup(a, b);

        var r = await new GatewayRouter(reg, sink).CompleteAsync(Req.Make(), new[] { "a", "b" });

        Assert.False(r.Success);
        Assert.Equal(code, r.Error!.Code);
        Assert.Equal(0, b.Calls);
    }

    [Fact]
    public async Task No_fallback_after_tokens_were_streamed()
    {
        var a = new FakeProvider("a", BrainProviderKind.OpenAiCompatible, "https://a.example", r => FakeProvider.Err("a", GatewayErrorCode.Transport, partial: true));
        var b = new FakeProvider("b", BrainProviderKind.Anthropic, "https://b.example");
        var (reg, sink) = Setup(a, b);

        var r = await new GatewayRouter(reg, sink).CompleteAsync(Req.Make(stream: true, onToken: _ => Task.CompletedTask), new[] { "a", "b" });

        Assert.False(r.Success);
        Assert.True(r.PartialOutputEmitted);
        Assert.Equal(0, b.Calls);
    }

    [Fact]
    public async Task Skips_disabled_and_unknown_providers_and_logs_them_uncalled()
    {
        var reg = new ProviderRegistry();
        var off = new FakeProvider("off", BrainProviderKind.Gemini, "https://g.example");
        var on = new FakeProvider("on", BrainProviderKind.Local, "http://127.0.0.1:8780");
        reg.Register(off); // external: stays off
        reg.Register(on);
        var sink = new ListSink();

        var r = await new GatewayRouter(reg, sink).CompleteAsync(Req.Make(), new[] { "ghost", "off", "on" });

        Assert.True(r.Success);
        Assert.Equal("on", r.ProviderId);
        Assert.Equal(0, off.Calls);
        Assert.Equal(GatewayErrorCode.NoProvider, sink.Attempts[0].ErrorCode);
        Assert.Equal(GatewayErrorCode.ProviderDisabled, sink.Attempts[1].ErrorCode);
        Assert.False(sink.Attempts[0].Called);
        Assert.False(sink.Attempts[1].Called);
    }

    [Fact]
    public async Task All_off_gives_ProviderDisabled_and_empty_order_gives_NoProvider()
    {
        var reg = new ProviderRegistry();
        reg.Register(new FakeProvider("x", BrainProviderKind.OpenAiCompatible, "https://x.example"));
        var router = new GatewayRouter(reg, new ListSink());

        Assert.Equal(GatewayErrorCode.ProviderDisabled, (await router.CompleteAsync(Req.Make(), new[] { "x" })).Error!.Code);
        Assert.Equal(GatewayErrorCode.NoProvider, (await router.CompleteAsync(Req.Make(), Array.Empty<string>())).Error!.Code);
    }

    [Fact]
    public async Task Budget_cap_refuses_before_the_call_and_stops_the_chain()
    {
        var paid = new FakeProvider("paid", BrainProviderKind.OpenAiCompatible, "https://p.example");
        var other = new FakeProvider("other", BrainProviderKind.Anthropic, "https://o.example");
        var (reg, sink) = Setup(paid, other);
        var time = new MutableTime(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice>
        {
            ["paid"] = new(1000m, 1000m),   // 1 per 1k tokens
            ["other"] = new(1000m, 1000m)
        }, monthlyCap: 0.5m, time);

        var r = await new GatewayRouter(reg, sink, ledger, time).CompleteAsync(Req.Make(maxTokens: 1000), new[] { "paid", "other" });

        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.BudgetExceeded, r.Error!.Code);
        Assert.Equal(0, paid.Calls);
        Assert.Equal(0, other.Calls);
        Assert.Empty(ledger.Entries());
        Assert.False(sink.Attempts.Single().Called);
    }

    [Fact]
    public async Task Successful_call_is_booked_with_cost_in_attempt_and_response()
    {
        var p = new FakeProvider("paid", BrainProviderKind.OpenAiCompatible, "https://p.example", r => FakeProvider.Ok("paid", "x", tin: 1000, tout: 2000));
        var (reg, sink) = Setup(p);
        var time = new MutableTime(new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.Zero));
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice> { ["paid"] = new(3m, 15m) }, 100m, time);

        var r = await new GatewayRouter(reg, sink, ledger, time).CompleteAsync(Req.Make(), new[] { "paid" });

        var expected = (1000 * 3m + 2000 * 15m) / 1_000_000m;
        Assert.True(r.Success);
        Assert.Equal(expected, r.Cost);
        Assert.Equal(expected, sink.Attempts.Single().Cost);
        Assert.Equal(expected, ledger.SpentInMonth(2026, 12));
    }

    [Fact]
    public async Task Failed_call_releases_reservation_and_books_nothing()
    {
        var p = new FakeProvider("paid", BrainProviderKind.OpenAiCompatible, "https://p.example", r => FakeProvider.Err("paid", GatewayErrorCode.Http));
        var (reg, sink) = Setup(p);
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice> { ["paid"] = new(1000m, 1000m) }, 1m);
        var router = new GatewayRouter(reg, sink, ledger);

        for (var i = 0; i < 5; i++) await router.CompleteAsync(Req.Make(maxTokens: 500), new[] { "paid" });

        Assert.Equal(5, p.Calls); // reservations released, so the cap never blocks
        Assert.Empty(ledger.Entries());
    }

    [Fact]
    public async Task Cancelled_token_returns_Cancelled_without_calls()
    {
        var p = new FakeProvider("a", BrainProviderKind.Local, "http://127.0.0.1:1");
        var (reg, sink) = Setup(p);
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        var r = await new GatewayRouter(reg, sink).CompleteAsync(Req.Make(), new[] { "a" }, cts.Token);

        Assert.Equal(GatewayErrorCode.Cancelled, r.Error!.Code);
        Assert.Equal(0, p.Calls);
    }

    [Fact]
    public async Task Throwing_provider_becomes_Transport_and_falls_back_throwing_sink_is_ignored()
    {
        var bad = new FakeProvider("bad", BrainProviderKind.Local, "http://127.0.0.1:1", r => throw new InvalidOperationException("boom"));
        var good = new FakeProvider("good", BrainProviderKind.Local, "http://127.0.0.1:2");
        var reg = new ProviderRegistry();
        reg.Register(bad);
        reg.Register(good);

        var r = await new GatewayRouter(reg, new ThrowingSink()).CompleteAsync(Req.Make(), new[] { "bad", "good" });

        Assert.True(r.Success);
        Assert.Equal("good", r.ProviderId);
        Assert.Equal(GatewayErrorCode.Transport, r.Attempts[0].ErrorCode);
    }

    [Fact]
    public async Task Duplicate_ids_in_order_are_tried_once()
    {
        var a = new FakeProvider("a", BrainProviderKind.Local, "http://127.0.0.1:1", r => FakeProvider.Err("a", GatewayErrorCode.Http));
        var (reg, sink) = Setup(a);
        await new GatewayRouter(reg, sink).CompleteAsync(Req.Make(), new[] { "a", "A", "a" });
        Assert.Equal(1, a.Calls);
    }
}
