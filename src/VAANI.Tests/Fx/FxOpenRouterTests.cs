// FX 2026-12-14, item D: OpenRouter as a real provider (OpenAI-compatible, key in the secret store, model setting live), the model picker (public list,
// 24 h cache, offline list, filters, sort, recommended), "Test this model", per-model reasoning options (+ one learned retry), the owner switch that
// puts OpenRouter into the planner route for NON-private turns only, and free-model consent. Fake keys and fake HTTP only: the owner's key is never read.
using System.Text.Json.Nodes;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Tests.BrainGateway;
using VAANI.Wiring;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using Xunit;

namespace VAANI.Tests.FxWave;

public sealed class FxOpenRouterTests : IDisposable
{
    private const string FakeKey = "sk-or-FAKE-TEST-0000";
    private readonly string _dir = Path.Combine(Path.GetTempPath(), $"vaani-fxor-{Guid.NewGuid():N}");
    public FxOpenRouterTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    private const string ModelsJson = "{\"data\":["
        + "{\"id\":\"qwen/qwen4-35b-a3b\",\"name\":\"Qwen4 35B A3B\",\"pricing\":{\"prompt\":\"0.000000024\",\"completion\":\"0.000000144\"},\"context_length\":262144,\"supported_parameters\":[\"tools\",\"response_format\"]},"
        + "{\"id\":\"meta/muse-ember-1.1:free\",\"name\":\"Muse Ember (free)\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0\"},\"context_length\":131072,\"supported_parameters\":[\"reasoning\"]},"
        + "{\"id\":\"anthropic/claude-opus\",\"name\":\"Claude Opus\",\"pricing\":{\"prompt\":\"0.000015\",\"completion\":\"0.000075\"},\"context_length\":200000,\"supported_parameters\":[\"tools\"]},"
        + "{\"id\":\"tiny/model-8k\",\"name\":\"Tiny\",\"pricing\":{\"prompt\":\"0.0000001\",\"completion\":\"0.0000002\"},\"context_length\":8192,\"supported_parameters\":[]},"
        + "{\"id\":\"bad id with spaces\",\"name\":\"x\"},"
        + "{\"id\":\"dyn/model\",\"name\":\"Dynamic\",\"pricing\":{\"prompt\":\"-1\",\"completion\":\"-1\"}}"
        + "]}";

    // ---------------------------------------------------------------- the provider definition

    [Fact]
    public void OpenRouter_is_a_real_provider_off_by_default_with_its_own_key()
    {
        var d = VaaniRuntimeFactory.DefaultDefinitions().Single(x => x.Id == "openrouter");
        Assert.Equal(BrainProviderKind.OpenAiCompatible, d.Kind);
        Assert.Equal("https://openrouter.ai/api", d.BaseUrl.ToString().TrimEnd('/'));
        Assert.Equal("openrouter_key", d.DefaultSecretName);
        Assert.Equal(OpenRouterModels.DefaultModel, d.DefaultModel);
        Assert.True(d.OpenRouterWire);
        Assert.True(d.IsExternal);
        Assert.Contains("openrouter_key", VAANI.Wiring.Secrets.SecretNames.All);
    }

    private static OpenAiCompatibleProvider Provider(ScriptedTransport t, string model = "qwen/qwen4-35b-a3b", OpenRouterModelOptions? opts = null) =>
        new(new BrainProviderConfig("openrouter", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenRouter, model)
        { SecretName = "openrouter_key", OpenRouterWire = true, ModelOptions = opts, Supports = new ProviderCapabilities(Streaming: false) }, t, new FakeSecrets().Add("openrouter_key", FakeKey));

    private static string Ok(string text, string finish = "stop") => "{\"choices\":[{\"message\":{\"content\":" + System.Text.Json.JsonSerializer.Serialize(text) + "},\"finish_reason\":\"" + finish + "\"}],\"model\":\"m\"}";

    [Fact]
    public async Task The_wire_goes_to_openrouter_with_the_key_header_only_and_attribution_headers()
    {
        var t = ScriptedTransport.Respond(200, Ok("{}"));
        var r = await Provider(t).CompleteAsync(Req.Make(GatewayPrivacy.Normal, maxTokens: 640));
        Assert.True(r.Success);
        var req = Assert.Single(t.Requests);
        Assert.Equal("https://openrouter.ai/api/v1/chat/completions", req.Url.ToString());
        Assert.Contains(req.Headers, h => h.Key == "HTTP-Referer");
        Assert.Contains(req.Headers, h => h.Key == "X-Title" && h.Value == "Vaani");
        Assert.DoesNotContain(FakeKey, req.JsonBody);
        Assert.DoesNotContain(FakeKey, req.ToString());
        Assert.Equal("Authorization", Assert.Single(req.SecretHeaders).Name);
        var body = JsonNode.Parse(req.JsonBody!)!;
        Assert.True(body["max_tokens"]!.GetValue<int>() >= BrainProviderConfig.OpenRouterMinMaxTokens);
        Assert.Null(body["reasoning"]);                    // an unknown model gets nothing extra
    }

    [Theory]
    [InlineData("meta/muse-ember-1.1:free")]
    [InlineData("deepseek/deepseek-v4-flash")]
    [InlineData("openai/o3-mini")]
    public async Task A_known_reasoning_model_gets_minimal_reasoning_never_none(string model)
    {
        var t = ScriptedTransport.Respond(200, Ok("{}"));
        await Provider(t, model).CompleteAsync(Req.Make(GatewayPrivacy.Normal));
        var body = JsonNode.Parse(t.Requests[0].JsonBody!)!;
        Assert.Equal("minimal", body["reasoning"]!["effort"]!.GetValue<string>());
        Assert.True(body["reasoning"]!["exclude"]!.GetValue<bool>());
        Assert.DoesNotContain("\"none\"", t.Requests[0].JsonBody);
    }

    [Fact]
    public async Task An_empty_answer_at_finish_length_is_retried_once_with_minimal_reasoning_and_learned()
    {
        var file = Path.Combine(_dir, "learned.json");
        var opts = new OpenRouterModelOptions(file);
        var t = new ScriptedTransport();
        var n = 0;
        t.OnSend = (_, _) => Task.FromResult(new HttpTransportResponse(200, ++n == 1 ? Ok("", "length") : Ok("{\"kind\":\"reply\"}")));
        var r = await Provider(t, "newvendor/thinker-1", opts).CompleteAsync(Req.Make(GatewayPrivacy.Normal));
        Assert.True(r.Success);
        Assert.Equal("{\"kind\":\"reply\"}", r.Text);
        Assert.Equal(2, t.Requests.Count);
        Assert.Null(JsonNode.Parse(t.Requests[0].JsonBody!)!["reasoning"]);
        Assert.Equal("minimal", JsonNode.Parse(t.Requests[1].JsonBody!)!["reasoning"]!["effort"]!.GetValue<string>());
        Assert.True(opts.IsLearned("newvendor/thinker-1"));
        Assert.True(new OpenRouterModelOptions(file).NeedsMinimalReasoning("newvendor/thinker-1"));   // kept in the profile
    }

    [Fact]
    public async Task A_second_empty_answer_is_not_retried_again()
    {
        var t = ScriptedTransport.Respond(200, Ok("", "length"));
        var r = await Provider(t, "meta/muse-ember-1.1:free").CompleteAsync(Req.Make(GatewayPrivacy.Normal));
        Assert.Equal(2, t.Requests.Count);   // the first request, then ONE typed retry with a capped reasoning budget; never a third
        Assert.Equal("", r.Text);
    }

    [Fact]
    public async Task A_private_request_never_reaches_openrouter()
    {
        var t = ScriptedTransport.Respond(200, Ok("x"));
        var r = await Provider(t).CompleteAsync(Req.Make(GatewayPrivacy.Private));
        Assert.False(r.Success);
        Assert.Equal(GatewayErrorCode.PrivacyBlocked, r.Error!.Code);
        Assert.Empty(t.Requests);
    }

    [Theory]
    [InlineData("meta/muse-ember-1.1:free", true)] [InlineData("meta/muse-anything", true)] [InlineData("deepseek/deepseek-r1:free", true)]
    [InlineData("qwen/qwen4-35b-a3b", false)] [InlineData("openai/gpt-4o-mini", false)] [InlineData(null, false)]
    public void Known_reasoning_models(string? id, bool known) => Assert.Equal(known, OpenRouterModelOptions.IsKnownReasoning(id));

    [Fact]
    public void A_broken_learned_file_means_nothing_learned()
    {
        var f = Path.Combine(_dir, "broken.json");
        File.WriteAllText(f, "not json");
        Assert.False(new OpenRouterModelOptions(f).IsLearned("x/y"));
    }

    // ---------------------------------------------------------------- the model list

    [Fact]
    public void The_public_list_is_parsed_with_prices_per_million_and_capabilities()
    {
        var m = OpenRouterModels.Parse(ModelsJson);
        Assert.Equal(5, m.Count);                          // the id with spaces is skipped
        var q = m.Single(x => x.Id == "qwen/qwen4-35b-a3b");
        Assert.Equal(0.024m, q.PromptPerMillion);
        Assert.Equal(0.144m, q.CompletionPerMillion);
        Assert.Equal(262144, q.ContextLength);
        Assert.True(q.SupportsJson && q.SupportsTools && q.Recommended && q.IsCheap && q.IsLongContext);
        var muse = m.Single(x => x.Id == OpenRouterModels.FreeModel);
        Assert.True(muse.IsFree && muse.Recommended && muse.IsThinking);
        Assert.Null(m.Single(x => x.Id == "dyn/model").PromptPerMillion);
    }

    [Theory]
    [InlineData("0.000000024", 0.024)] [InlineData("0", 0.0)] [InlineData("0.000015", 15.0)] [InlineData("-1", null)] [InlineData("abc", null)] [InlineData(null, null)]
    public void Prices_per_token_become_prices_per_million(string? perToken, double? perMillion) =>
        Assert.Equal(perMillion is null ? null : (decimal?)Convert.ToDecimal(perMillion), OpenRouterModels.PerMillion(perToken));

    [Theory]
    [InlineData("", false, false, false, false, false, 5)]
    [InlineData("qwen", false, false, false, false, false, 1)]
    [InlineData("claude opus", false, false, false, false, false, 1)]
    [InlineData("", true, false, false, false, false, 1)]
    [InlineData("", false, true, false, false, false, 3)]
    [InlineData("", false, false, true, false, false, 3)]
    [InlineData("", false, false, false, true, false, 1)]
    [InlineData("", false, false, false, false, true, 2)]
    [InlineData("nothing-like-this", false, false, false, false, false, 0)]
    public void Search_and_filters(string search, bool free, bool cheap, bool longCtx, bool json, bool tools, int count) =>
        Assert.Equal(count, OpenRouterModels.Filter(OpenRouterModels.Parse(ModelsJson), new OpenRouterFilter(search, free, cheap, longCtx, json, tools)).Count);

    [Fact]
    public void Sorting_by_recommended_price_and_name()
    {
        var m = OpenRouterModels.Parse(ModelsJson);
        Assert.Equal(OpenRouterModels.DefaultModel, OpenRouterModels.Filter(m, new OpenRouterFilter()).First().Id);
        Assert.Equal(OpenRouterModels.FreeModel, OpenRouterModels.Filter(m, new OpenRouterFilter()).ElementAt(1).Id);
        Assert.Equal(OpenRouterModels.FreeModel, OpenRouterModels.Filter(m, new OpenRouterFilter(Sort: OpenRouterSort.PriceLowFirst)).First().Id);
        Assert.Equal("dyn/model", OpenRouterModels.Filter(m, new OpenRouterFilter(Sort: OpenRouterSort.PriceLowFirst)).Last().Id);   // unknown price last
        Assert.Equal("Claude Opus", OpenRouterModels.Filter(m, new OpenRouterFilter(Sort: OpenRouterSort.Name)).First().Name);
    }

    [Fact]
    public void The_recommendations_start_with_the_measured_default_and_the_free_muse_model()
    {
        Assert.Equal("qwen/qwen4-35b-a3b", OpenRouterModels.RecommendedIds[0]);
        Assert.Equal("meta/muse-ember-1.1:free", OpenRouterModels.RecommendedIds[1]);
        Assert.All(OpenRouterModels.OfflineList(), m => { Assert.True(m.Recommended); Assert.Null(m.PromptPerMillion); });
    }

    [Theory]
    [InlineData("qwen/qwen4-35b-a3b", true)] [InlineData("meta/muse-ember-1.1:free", true)] [InlineData("openai/gpt-4o-mini", true)]
    [InlineData("gpt-4o", false)] [InlineData("a/b c", false)] [InlineData("../x/y", false)] [InlineData("https://x/y", false)] [InlineData("", false)] [InlineData(null, false)]
    [InlineData("A/B", false)]
    public void Model_id_shape(string? id, bool ok) => Assert.Equal(ok, OpenRouterModels.LooksLikeModelId(id));

    [Theory]
    [InlineData(" Qwen/Qwen4-35B-A3B ", "qwen/qwen4-35b-a3b")]
    [InlineData("nope", null)]
    public void Ids_are_normalised(string id, string? expected) => Assert.Equal(expected, OpenRouterModels.NormalizeId(id));

    [Fact]
    public async Task The_list_is_fetched_once_cached_for_24_hours_and_used_offline()
    {
        var clock = new MutableTime(new DateTimeOffset(2026, 12, 14, 6, 0, 0, TimeSpan.Zero));
        var http = new FakeHttp { Answer = _ => new HttpTransportResponse(200, ModelsJson) };
        var svc = new OpenRouterModels(http, _dir, clock);
        var a = await svc.LoadAsync(false, CancellationToken.None);
        Assert.Equal(OpenRouterListSource.Live, a.Source);
        Assert.Equal("https://openrouter.ai/api/v1/models", Assert.Single(http.Urls));
        var b = await svc.LoadAsync(false, CancellationToken.None);
        Assert.Equal(OpenRouterListSource.Cache, b.Source);
        Assert.Single(http.Urls);                          // the cache answered
        clock.Now = clock.Now.AddHours(25);
        http.Answer = _ => throw new HttpRequestException("offline");
        var c = await svc.LoadAsync(false, CancellationToken.None);
        Assert.Equal(OpenRouterListSource.Cache, c.Source);  // stale cache beats nothing
        Assert.Contains("could not be reached", c.Problem);
        Assert.Equal(5, c.Models.Count);
    }

    [Fact]
    public async Task With_no_network_and_no_cache_the_built_in_list_is_shown()
    {
        var svc = new OpenRouterModels(new FakeHttp { Answer = _ => throw new HttpRequestException("offline") }, Path.Combine(_dir, "none"));
        var l = await svc.LoadAsync(false, CancellationToken.None);
        Assert.Equal(OpenRouterListSource.Offline, l.Source);
        Assert.Equal(OpenRouterModels.RecommendedIds.Count, l.Models.Count);
    }

    [Fact]
    public async Task Validate_prefers_the_listed_spelling_and_accepts_a_good_shape()
    {
        var svc = new OpenRouterModels(new FakeHttp { Answer = _ => new HttpTransportResponse(200, ModelsJson) }, _dir);
        await svc.LoadAsync(true, CancellationToken.None);
        Assert.Equal("qwen/qwen4-35b-a3b", svc.Validate("QWEN/QWEN4-35B-A3B"));
        Assert.Equal("new/model", svc.Validate("new/model"));
        Assert.Null(svc.Validate("not a model"));
        Assert.Null(svc.Validate("a/b\u0000"));
    }

    [Theory]
    [InlineData(200, "{\"choices\":[{\"message\":{\"content\":\"OK\"},\"finish_reason\":\"stop\"}]}", true, null)]
    [InlineData(429, "{\"error\":{\"message\":\"rate limited\"}}", false, "429")]
    [InlineData(401, "{\"error\":{\"message\":\"bad key\"}}", false, "not accepted")]
    [InlineData(404, "{\"error\":{\"message\":\"no such model\"}}", false, "model not found")]
    [InlineData(200, "{\"choices\":[{\"message\":{\"content\":\"\"},\"finish_reason\":\"stop\"}]}", false, "empty")]
    public async Task Test_this_model_reports_ok_or_a_plain_error_and_never_the_key(int status, string body, bool ok, string? error)
    {
        var t = ScriptedTransport.Respond(status, body);
        var r = await OpenRouterModels.TestAsync("qwen/qwen4-35b-a3b", t, new FakeSecrets().Add("openrouter_key", FakeKey), "openrouter_key", CancellationToken.None);
        Assert.Equal(ok, r.Ok);
        if (error is not null) Assert.Contains(error, r.Error);
        Assert.DoesNotContain(FakeKey, r.Error ?? "");
        Assert.True(r.LatencyMs >= 0);
        var sent = JsonNode.Parse(t.Requests[0].JsonBody!)!;
        Assert.Equal("Test", sent["messages"]![1]!["content"]!.GetValue<string>());   // only the fixed word is sent
    }

    [Fact]
    public async Task Test_without_a_key_says_so_and_sends_nothing()
    {
        var t = ScriptedTransport.Respond(200, Ok("OK"));
        var r = await OpenRouterModels.TestAsync("qwen/qwen4-35b-a3b", t, new FakeSecrets(), "openrouter_key", CancellationToken.None);
        Assert.False(r.Ok);
        Assert.Contains("no OpenRouter key", r.Error);
        Assert.Empty(t.Requests);
    }

    // ---------------------------------------------------------------- the planner route (owner switch, privacy gate)

    [Theory]
    [InlineData(@"open C:\Users\asha\secret.txt", true)]
    [InlineData("mail asha@example.com", true)]
    [InlineData("mera number 9876543210 hai", true)]
    [InlineData("my password is hunter2", true)]
    [InlineData("मेरा पासवर्ड बताओ", true)]
    [InlineData("aadhaar 1234 5678 9012", true)]
    [InlineData("sk-abcdefghijklmnop1234 what is this", true)]
    [InlineData("what is the capital of india", false)]
    [InlineData("मेरी मेडिकल रिपोर्ट का सारांश बनाओ", true)]
    [InlineData("मेरा पासवर्ड क्या है", true)]
    [InlineData("जापान की राजधानी क्या है", false)]
    [InlineData("ek chhota sa joke sunao", false)]
    [InlineData("Solar energy par report likh do", false)]
    [InlineData("aaj 14 december hai", false)]
    public void Private_looking_turns_are_recognised(string text, bool priv) => Assert.Equal(priv, CloudTurnPrivacy.IsPrivate(text));

    private static (GatewayState State, FakeProvider Cloud, FakeProvider Local) State(string model = "qwen/qwen4-35b-a3b", bool cloudEnabled = true)
    {
        var reg = new ProviderRegistry();
        var cloud = new FakeProvider("openrouter", BrainProviderKind.OpenAiCompatible, "https://openrouter.ai/api", r => FakeProvider.Ok("openrouter", "{\"kind\":\"reply\"}"));
        var local = new FakeProvider("local-test", BrainProviderKind.Local, "http://127.0.0.1:8780", r => FakeProvider.Ok("local-test", "{\"kind\":\"reply\"}"));
        Assert.Null(reg.Register(cloud)); reg.SetEnabled("openrouter", cloudEnabled);
        Assert.Null(reg.Register(local)); reg.SetEnabled("local-test", true);
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice>(), null);
        var settings = new GatewaySettings(new[] { new ProviderSetting("openrouter", cloudEnabled, null, "openrouter_key", model) }, null);
        return (new GatewayState(reg, ledger, new GatewayRouter(reg, new ListSink(), ledger), settings, new[] { "local-test" }, Array.Empty<string>()) { CloudOrder = cloudEnabled ? new[] { "openrouter" } : Array.Empty<string>() }, cloud, local);
    }

    private static Task<string> Plan(GatewayState s, string prompt, bool freeConsent = false) =>
        CloudBrainRoute.Planner(new ModelDelegates(() => s), () => s, "openrouter", () => freeConsent)(new ModelRequest("sys", prompt, 640), CancellationToken.None);

    [Fact]
    public async Task With_the_provider_off_the_planner_stays_local()
    {
        var (s, cloud, local) = State(cloudEnabled: false);
        await Plan(s, "what is the capital of india");
        Assert.Equal(0, cloud.Calls);
        Assert.Equal(1, local.Calls);
    }

    [Fact]
    public async Task With_the_provider_on_a_normal_turn_goes_to_openrouter_first()
    {
        var (s, cloud, local) = State();
        await Plan(s, "what is the capital of india");
        Assert.Equal(1, cloud.Calls);
        Assert.Equal(0, local.Calls);
    }

    [Theory]
    [InlineData(@"open C:\Users\asha\secret.txt")]
    [InlineData("my password is hunter2")]
    [InlineData("call 9876543210")]
    public async Task A_private_turn_never_leaves_the_computer_even_with_the_provider_on(string prompt)
    {
        var (s, cloud, local) = State();
        await Plan(s, prompt);
        Assert.Equal(0, cloud.Calls);
        Assert.Equal(1, local.Calls);
    }

    [Fact]
    public async Task When_openrouter_fails_the_call_ends_as_a_typed_failure_and_the_ladder_lets_the_self_brain_answer()
    {
        var (s, cloud, local) = State();
        cloud.Behave = _ => FakeProvider.Err("openrouter", GatewayErrorCode.Http);
        var ex = await Assert.ThrowsAsync<ModelUnavailableException>(() => Plan(s, "what is the capital of india"));
        Assert.Equal(GatewayErrorCode.Http, ex.Code);
        Assert.Equal(1, cloud.Calls);
        Assert.Equal(0, local.Calls);      // the planner route is cloud-only; the failure ladder (BrainLadder) is what asks the self brain next
    }

    [Fact]
    public async Task A_switched_off_provider_is_never_used()
    {
        var (s, cloud, local) = State(cloudEnabled: false);
        await Plan(s, "what is the capital of india");
        Assert.Equal(0, cloud.Calls);
        Assert.Equal(1, local.Calls);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task A_free_model_needs_the_extra_consent(bool consent, int cloudCalls)
    {
        var (s, cloud, _) = State("meta/muse-ember-1.1:free");
        await Plan(s, "what is the capital of india", consent);
        Assert.Equal(cloudCalls, cloud.Calls);
    }

    [Theory]
    [InlineData("on", true)] [InlineData("true", true)] [InlineData("1", true)] [InlineData("off", false)] [InlineData("", false)] [InlineData(null, false)]
    public void The_on_value(string? v, bool on) => Assert.Equal(on, CloudBrainRoute.IsOn(v));

    [Theory]
    [InlineData("meta/muse-ember-1.1:free", true)] [InlineData("qwen/qwen4-35b-a3b", false)] [InlineData(null, false)]
    public void Free_models(string? id, bool free) => Assert.Equal(free, CloudBrainRoute.IsFreeModel(id));

    /// <summary>LIVE (only with VAANI_LIVE_PUBLIC=1): the PUBLIC model list (no key is used or read) through the app's own code, timing written out.</summary>
    [Fact]
    public async Task Live_public_model_list()
    {
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_PUBLIC") != "1") return;
        var transport = new HttpClientTransport(HttpClientTransport.CreateDefaultClient());
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var l = await new OpenRouterModels(transport, _dir).LoadAsync(true, CancellationToken.None);
        sw.Stop();
        var rec = l.Models.Where(m => m.Recommended).Select(m => $"{m.Id} {m.PromptPerMillion}/{m.CompletionPerMillion} ctx {m.ContextLength}");
        if (Environment.GetEnvironmentVariable("VAANI_LIVE_OUT") is { Length: > 0 } f)
            File.WriteAllText(f + ".openrouter.txt", $"source {l.Source}, {l.Models.Count} models, {sw.ElapsedMilliseconds} ms\n" + string.Join("\n", rec));
        Assert.Equal(OpenRouterListSource.Live, l.Source);
        Assert.True(l.Models.Count > 50);
    }
}
