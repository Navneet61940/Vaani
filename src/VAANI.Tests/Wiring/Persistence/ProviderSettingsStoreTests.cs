// W4Aa: persisted provider settings + the registry / ledger built from them (owner decisions: no price under a cap, secret name required, no keyless remote).
using VAANI.Brain.Gateway;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Secrets;
using Xunit;

namespace VAANI.Tests.Wiring.Persistence;

public class ProviderSettingsStoreTests
{
    [Fact]
    public async Task Defaults_local_on_external_off()
    {
        using var t = new W4aTemp();
        var g = await W4aGateway.OpenAsync(t);
        var (s, err) = await g.Store.LoadAsync();
        Assert.Null(err);
        Assert.True(s!.Find("local-test")!.Enabled);
        Assert.False(s.Find("openai")!.Enabled);
        Assert.Null(s.MonthlyCap);
        Assert.False(g.Hub.State!.Registry.IsEnabled("openai"));
        Assert.True(g.Hub.State.Registry.IsEnabled("local-test"));
    }

    [Fact]
    public async Task Switches_prices_and_cap_survive_a_restart_and_reach_registry_and_ledger()
    {
        using var t = new W4aTemp();
        var g = await W4aGateway.OpenAsync(t);
        Assert.True((await g.Store.SetPriceAsync("openai", new ProviderPrice(2.5m, 10m))).Ok);
        Assert.True((await g.Store.SetMonthlyCapAsync(20m)).Ok);
        Assert.True((await g.Store.SetEnabledAsync("openai", true)).Ok);
        Assert.True((await g.Store.SetEnabledAsync("local-test", false)).Ok);
        Assert.True((await g.Store.SetModelAsync("openai", "gpt-custom")).Ok);

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var g2 = await W4aGateway.OpenAsync(t); // restart
        var s = g2.Hub.State!;
        Assert.Equal(20m, s.Settings.MonthlyCap);
        Assert.Equal(new ProviderPrice(2.5m, 10m), s.Settings.Find("openai")!.Price);
        Assert.Equal("gpt-custom", s.Settings.Find("openai")!.Model);
        Assert.True(s.Registry.IsEnabled("openai"));
        Assert.False(s.Registry.IsEnabled("local-test"));
        Assert.Equal(20m, s.Ledger.MonthlyCap);
        Assert.True(s.Ledger.TryGetPrice("openai", null, out var p));
        Assert.Equal(10m, p!.OutputPerMillion);
        Assert.Equal(20m, g2.Hub.MonthlyCap);
        // clearing the cap persists too
        Assert.True((await g2.Store.SetMonthlyCapAsync(null)).Ok);
        Assert.Null((await g2.Store.LoadAsync()).Settings!.MonthlyCap);
    }

    [Fact]
    public async Task External_provider_without_price_is_refused_while_a_cap_is_set()
    {
        using var t = new W4aTemp();
        var g = await W4aGateway.OpenAsync(t);
        Assert.True((await g.Store.SetMonthlyCapAsync(5m)).Ok);
        var r = await g.Store.SetEnabledAsync("openai", true);
        Assert.False(r.Ok);
        Assert.Contains("no price", r.Error);
        Assert.False((await g.Store.LoadAsync()).Settings!.Find("openai")!.Enabled);

        Assert.True((await g.Store.SetPriceAsync("openai", new ProviderPrice(1m, 2m))).Ok);
        Assert.True((await g.Store.SetEnabledAsync("openai", true)).Ok);
        // removing the price or adding a cap under an unpriced enabled provider is refused as well
        Assert.False((await g.Store.SetPriceAsync("openai", null)).Ok);
        Assert.True((await g.Store.SetMonthlyCapAsync(null)).Ok);
        Assert.True((await g.Store.SetPriceAsync("openai", null)).Ok);
        Assert.False((await g.Store.SetMonthlyCapAsync(3m)).Ok);
        Assert.Null((await g.Store.LoadAsync()).Settings!.MonthlyCap);
    }

    [Fact]
    public async Task Keyless_remote_provider_cannot_be_switched_on()
    {
        using var t = new W4aTemp();
        var g = await W4aGateway.OpenAsync(t);
        var r = await g.Store.SetEnabledAsync("remote-nokey", true);
        Assert.False(r.Ok);
        Assert.Contains("key", r.Error);
        Assert.Contains(g.Hub.State!.Problems, p => p.Contains("Remote") && p.Contains("no key name"));
        Assert.False(g.Hub.State.Registry.IsRegistered("remote-nokey"));
        // giving it a secret name is the way out
        Assert.True((await g.Store.SetSecretNameAsync("remote-nokey", SecretNames.OpenAiKey)).Ok);
        Assert.True((await g.Store.SetEnabledAsync("remote-nokey", true)).Ok);
    }

    [Fact]
    public async Task Bad_input_is_refused_and_a_stored_invalid_combination_is_never_switched_on()
    {
        using var t = new W4aTemp();
        var g = await W4aGateway.OpenAsync(t);
        Assert.False((await g.Store.SetPriceAsync("openai", new ProviderPrice(-1m, 1m))).Ok);
        Assert.False((await g.Store.SetMonthlyCapAsync(-1m)).Ok);
        Assert.False((await g.Store.SetEnabledAsync("nope", true)).Ok);
        // someone edits the settings table directly: enabled + cap + no price
        await g.Settings.UpdateAsync("gateway.provider.openai.enabled", "true");
        await g.Settings.UpdateAsync(ProviderSettingsStore.CapKey, "5");
        Assert.Null(await g.Hub.ReloadAsync());
        Assert.False(g.Hub.State!.Registry.IsEnabled("openai"));
        Assert.Contains(g.Hub.State.Problems, p => p.Contains("OpenAI") && p.Contains("cap"));
    }

    [Fact]
    public async Task Monthly_spend_survives_a_restart_so_the_cap_still_holds()
    {
        using var t = new W4aTemp();
        var tr = new W4aTransport { Respond = _ => new VAANI.Brain.Gateway.HttpTransportResponse(200, W4aTransport.OpenAiBody("hello", 60, 30)) };
        var g = await W4aGateway.OpenAsync(t, tr);
        Assert.True(g.Secrets.Set(SecretNames.OpenAiKey, W4aKit.Sentinel).Ok);
        await g.Store.SetPriceAsync("openai", new ProviderPrice(1_000_000m, 1_000_000m)); // 1 per token
        await g.Store.SetMonthlyCapAsync(100m);
        await g.Store.SetEnabledAsync("openai", true);
        await g.Hub.ReloadAsync();

        var d = new ModelDelegates(g.Hub);
        var normal = d.For(ModelRole.Scaffold, VAANI.Brain.Conversation.PrivacyClass.Normal, new[] { "openai" });
        Assert.Equal("hello", await normal(new VAANI.Brain.Conversation.ModelRequest("s", "p", 10), default));
        Assert.Equal(90m, g.Hub.BudgetUsed);
        Assert.Equal(1, tr.CallsTo("api.openai.com"));

        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        var g2 = await W4aGateway.OpenAsync(t, tr);
        Assert.Equal(90m, g2.Hub.BudgetUsed);           // replayed from the spend log
        var ex = await Assert.ThrowsAsync<ModelUnavailableException>(() => new ModelDelegates(g2.Hub)
            .For(ModelRole.Scaffold, VAANI.Brain.Conversation.PrivacyClass.Normal, new[] { "openai" })(new VAANI.Brain.Conversation.ModelRequest("s", "p", 10), default));
        Assert.Equal(GatewayErrorCode.BudgetExceeded, ex.Code);
        Assert.Equal(1, tr.CallsTo("api.openai.com"));  // the second call never went out
    }
}
