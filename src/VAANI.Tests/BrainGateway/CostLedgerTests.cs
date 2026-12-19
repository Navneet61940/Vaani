// Cost ledger: price math, month bucketing (injected TimeProvider), cap refused BEFORE the call, reservations (G8).
using VAANI.Brain.Gateway;
using Xunit;

namespace VAANI.Tests.BrainGateway;

public sealed class CostLedgerTests
{
    private static readonly Dictionary<string, ProviderPrice> Prices = new()
    {
        ["openai"] = new(2.5m, 10m),
        ["openai/gpt-mini"] = new(0.15m, 0.6m),
        ["claude"] = new(3m, 15m)
    };

    [Fact]
    public void Cost_uses_per_million_prices_and_model_specific_entry_first()
    {
        var ledger = new CostLedger(Prices, null);
        Assert.Equal((1_000_000 * 2.5m + 500_000 * 10m) / 1_000_000m, ledger.Cost("openai", BrainProviderKind.OpenAiCompatible, "gpt-x", 1_000_000, 500_000, out var p1));
        Assert.True(p1);
        Assert.Equal((2000 * 0.15m + 1000 * 0.6m) / 1_000_000m, ledger.Cost("openai", BrainProviderKind.OpenAiCompatible, "gpt-mini", 2000, 1000, out _));
    }

    [Fact]
    public void Local_providers_cost_zero_unless_priced()
    {
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice> { ["lmstudio"] = new(0.01m, 0.01m) }, 1m);
        Assert.Equal(0m, ledger.Cost("local", BrainProviderKind.Local, null, 10_000, 10_000, out var priced));
        Assert.True(priced);
        Assert.True(ledger.Cost("lmstudio", BrainProviderKind.Local, null, 1_000_000, 0, out _) > 0m);
    }

    [Fact]
    public void Month_bucketing_follows_the_injected_clock()
    {
        var time = new MutableTime(new DateTimeOffset(2026, 11, 30, 23, 0, 0, TimeSpan.Zero));
        var ledger = new CostLedger(Prices, null, time);
        ledger.Record("r1", "claude", BrainProviderKind.Anthropic, "c", 1_000_000, 0, false);   // 3.00 in Nov
        time.Now = new DateTimeOffset(2026, 12, 1, 0, 30, 0, TimeSpan.Zero);
        ledger.Record("r2", "claude", BrainProviderKind.Anthropic, "c", 0, 100_000, false);     // 1.50 in Dec

        Assert.Equal(3m, ledger.SpentInMonth(2026, 11));
        Assert.Equal(1.5m, ledger.SpentInMonth(2026, 12));
        Assert.Equal(1.5m, ledger.SpentThisMonth());
        Assert.Equal("2026-11", ledger.Entries()[0].Month);
        Assert.Equal(1.5m, ledger.TotalsByProvider(2026, 12)["claude"]);
    }

    [Fact]
    public void Cap_reached_refuses_before_the_call()
    {
        var time = new MutableTime(new DateTimeOffset(2026, 12, 5, 0, 0, 0, TimeSpan.Zero));
        var ledger = new CostLedger(Prices, monthlyCap: 3m, time);
        ledger.Record("r1", "claude", BrainProviderKind.Anthropic, "c", 1_000_000, 0, false); // exactly 3.00 = cap reached

        var err = ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 10, 10, out var res);
        Assert.Equal(GatewayErrorCode.BudgetExceeded, err!.Code);
        Assert.Null(res);

        // New month: allowed again.
        time.Now = new DateTimeOffset(2027, 1, 1, 0, 0, 1, TimeSpan.Zero);
        Assert.Null(ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 10, 10, out _));
    }

    [Fact]
    public void Pre_estimate_that_would_exceed_cap_is_refused()
    {
        var ledger = new CostLedger(Prices, monthlyCap: 1m);
        ledger.Record("r1", "claude", BrainProviderKind.Anthropic, "c", 300_000, 0, false); // 0.90
        // up to 10,000 output tokens = 0.15 -> 1.05 > 1.00
        Assert.Equal(GatewayErrorCode.BudgetExceeded, ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 0, 10_000, out _)!.Code);
        // 5,000 output tokens = 0.075 -> 0.975 <= 1.00
        Assert.Null(ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 0, 5_000, out _));
    }

    [Fact]
    public void Reservations_stop_parallel_requests_from_jointly_overrunning_and_release_frees()
    {
        var ledger = new CostLedger(Prices, monthlyCap: 1m);
        Assert.Null(ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 0, 40_000, out var a)); // 0.60 pending
        Assert.NotNull(ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 0, 40_000, out _));   // would be 1.20
        ledger.Release(a!);
        Assert.Null(ledger.TryReserve("claude", BrainProviderKind.Anthropic, "c", 0, 40_000, out var b));
        var entry = ledger.Commit(b!, "req", 100, 200, usageEstimated: false);
        Assert.Equal((100 * 3m + 200 * 15m) / 1_000_000m, entry.Cost);
        Assert.True(entry.Priced);
        ledger.Release(b!); // double close is a no-op
        Assert.Single(ledger.Entries());
    }

    [Fact]
    public void Free_local_calls_are_never_refused_even_when_cap_reached()
    {
        var ledger = new CostLedger(Prices, monthlyCap: 1m);
        ledger.Record("r", "claude", BrainProviderKind.Anthropic, "c", 1_000_000, 0, false); // 3.00 > cap
        Assert.Null(ledger.TryReserve("local", BrainProviderKind.Local, null, 5000, 5000, out _));
    }

    [Fact]
    public void Unpriced_external_provider_is_refused_when_a_cap_is_set_and_marked_unpriced_otherwise()
    {
        var capped = new CostLedger(Prices, monthlyCap: 10m);
        var err = capped.TryReserve("gemini", BrainProviderKind.Gemini, "g", 10, 10, out _);
        Assert.Equal(GatewayErrorCode.BudgetExceeded, err!.Code);

        var uncapped = new CostLedger(Prices, monthlyCap: null);
        Assert.Null(uncapped.TryReserve("gemini", BrainProviderKind.Gemini, "g", 10, 10, out var r));
        var e = uncapped.Commit(r!, "req", 10, 10, false);
        Assert.False(e.Priced);
        Assert.Equal(0m, e.Cost);
    }
}
