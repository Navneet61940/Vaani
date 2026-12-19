// "Why no brain answered": the reason class is derived from real state (turn error, this turn's gateway failure), carried on TurnView, logged as
// brain.unavailable (codes only), put on the turn summary and added to the brain health item. Fakes only: no network, no real provider.
using System.Text.Json.Nodes;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Diagnostics;
using VAANI.Tests.BrainGateway;
using VAANI.Tests.Diagnostics;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Tests.Wiring.Runtime;
using VAANI.Wiring;
using VAANI.Wiring.Models;
using Xunit;

namespace VAANI.Tests.Wiring.BrainReason;

public sealed class BrainReasonClassifierTests
{
    private static TurnResult Degraded(string error) =>
        new(TurnKind.Reply, LanguageCode.English, ConversationReplies.Degraded(LanguageCode.English), null, null, null, null, null, TurnOutcomeBy.Rules, true, error, null, null);

    private static BrainCallFailure Fail(GatewayErrorCode code, string? provider, int? http = null) =>
        new(1, ModelRole.Planner, code, provider, http, DateTimeOffset.UtcNow);

    [Theory]
    [InlineData(GatewayErrorCode.Http, 503, BrainFailureKind.ServerError, "brain_failed:http_5xx")]
    [InlineData(GatewayErrorCode.Http, 502, BrainFailureKind.ServerError, "brain_failed:http_5xx")]
    [InlineData(GatewayErrorCode.Http, 429, BrainFailureKind.ClientError, "brain_failed:http_4xx")]
    [InlineData(GatewayErrorCode.Http, 401, BrainFailureKind.KeyRejected, "brain_failed:key_rejected")]
    [InlineData(GatewayErrorCode.Http, 403, BrainFailureKind.KeyRejected, "brain_failed:key_rejected")]
    [InlineData(GatewayErrorCode.Transport, null, BrainFailureKind.Unreachable, "brain_failed:unreachable")]
    [InlineData(GatewayErrorCode.Timeout, null, BrainFailureKind.Timeout, "brain_failed:timeout")]
    [InlineData(GatewayErrorCode.BadResponse, null, BrainFailureKind.BadResponse, "brain_failed:bad_response")]
    [InlineData(GatewayErrorCode.MissingKey, null, BrainFailureKind.MissingKey, "brain_failed:missing_key")]
    public void A_failed_provider_call_gives_the_typed_failure(GatewayErrorCode code, int? http, BrainFailureKind kind, string expected)
    {
        var r = BrainReasonClassifier.Classify(Degraded(PlannerErrors.ModelFailed), Fail(code, "gemini", http));
        Assert.Equal(BrainReasonClass.BrainFailed, r!.Class);
        Assert.Equal(kind, r.Failure);
        Assert.Equal(http, r.HttpStatus);
        Assert.Equal("gemini", r.ProviderId);
        Assert.Equal(expected, r.Code);
    }

    [Theory]
    [InlineData(GatewayErrorCode.NoProvider)]
    [InlineData(GatewayErrorCode.ProviderDisabled)]
    [InlineData(GatewayErrorCode.PrivacyBlocked)]
    public void Nothing_set_up_or_everything_switched_off_is_no_provider(GatewayErrorCode code)
    {
        var r = BrainReasonClassifier.Classify(Degraded(PlannerErrors.ModelFailed), Fail(code, null));
        Assert.Equal(BrainReasonClass.NoProvider, r!.Class);
        Assert.Equal("no_provider", r.Code);
    }

    [Fact]
    public void When_nothing_names_a_cause_the_class_is_unknown()
    {
        Assert.Equal(BrainReasonClass.Unknown, BrainReasonClassifier.Classify(Degraded(PlannerErrors.ModelFailed), null)!.Class);
        Assert.Equal(BrainReasonClass.Unknown, BrainReasonClassifier.Classify(Degraded(ConversationErrors.EngineFault), null)!.Class);
        Assert.Equal(BrainFailureKind.Timeout, BrainReasonClassifier.Classify(Degraded(PlannerErrors.Timeout), null)!.Failure);
    }

    [Fact]
    public void An_unusable_answer_is_a_bad_response_of_the_brain_that_answered()
    {
        var r = BrainReasonClassifier.Classify(Degraded(PlannerErrors.Invalid), null, lastBrain: "claude");
        Assert.Equal("brain_failed:bad_response", r!.Code);
        Assert.Equal("claude", r.ProviderId);
    }

    [Fact]
    public void Answered_cancelled_and_non_brain_turns_have_no_reason()
    {
        var ok = new TurnResult(TurnKind.Reply, LanguageCode.English, "hi", null, null, null, null, null, TurnOutcomeBy.Model, false, null, null, null);
        Assert.Null(BrainReasonClassifier.Classify(ok, null));
        Assert.Null(BrainReasonClassifier.Classify(Degraded(PlannerErrors.Cancelled), null));
        Assert.Null(BrainReasonClassifier.Classify(Degraded(ConversationErrors.TriggerLogFailed), null));
    }

    [Fact]
    public void Outcomes_since_a_mark_prefer_the_planner_and_ignore_older_calls()
    {
        var o = new BrainCallOutcomes();
        o.RecordFailure(ModelRole.Planner, GatewayErrorCode.Timeout, "old", null);
        var mark = o.Mark();
        Assert.Null(o.Since(mark));
        o.RecordFailure(ModelRole.Planner, GatewayErrorCode.Transport, "local-test", null);
        o.RecordFailure(ModelRole.Ears, GatewayErrorCode.Timeout, "local-test", null);
        var f = o.Since(mark)!;
        Assert.Equal(ModelRole.Planner, f.Role);
        Assert.Equal(GatewayErrorCode.Transport, f.Code);
    }
}

public sealed class BrainReasonModelDelegatesTests
{
    private const string Secret = "eyJhbGciOiJSUzI1NiJ9.SENTINEL-brain-reason.sig";

    internal static GatewayState State(params (FakeProvider P, bool PrivateAllowed)[] providers)
    {
        var reg = new ProviderRegistry();
        foreach (var (p, priv) in providers)
        {
            Assert.Null(reg.Register(p));
            reg.SetEnabled(p.Id, true);
            if (priv) Assert.Null(reg.SetPrivateAllowed(p.Id, true));
        }
        var ledger = new CostLedger(new Dictionary<string, ProviderPrice>(), null);
        return new GatewayState(reg, ledger, new GatewayRouter(reg, new ListSink(), ledger), new VAANI.Wiring.Persistence.GatewaySettings(Array.Empty<VAANI.Wiring.Persistence.ProviderSetting>(), null),
            providers.Select(p => p.P.Id).ToList(), Array.Empty<string>());
    }

    internal static FakeProvider Cloud503() => new("openrouter", BrainProviderKind.OpenAiCompatible, "https://openrouter.example.com", _ =>
        new GatewayResponse { Success = false, ProviderId = "openrouter", Error = new GatewayError(GatewayErrorCode.Http, "HTTP 503 " + Secret, "openrouter", 503) });

    [Fact]
    public async Task A_failed_provider_call_is_recorded_with_its_code_and_http_status()
    {
        var outcomes = new BrainCallOutcomes();
        var d = new ModelDelegates(() => State((Cloud503(), true))) { Outcomes = outcomes };
        var mark = outcomes.Mark();
        await Assert.ThrowsAsync<ModelUnavailableException>(() => d.For(ModelRole.Planner)(new ModelRequest("s", "hi", 16), CancellationToken.None));
        var f = outcomes.Since(mark)!;
        Assert.Equal(GatewayErrorCode.Http, f.Code);
        Assert.Equal(503, f.HttpStatus);
        Assert.Equal("openrouter", f.ProviderId);
    }

    [Fact]
    public async Task No_gateway_and_an_empty_route_are_recorded_as_no_provider()
    {
        var outcomes = new BrainCallOutcomes();
        await Assert.ThrowsAsync<ModelUnavailableException>(() => new ModelDelegates(() => null) { Outcomes = outcomes }.For(ModelRole.Planner)(new ModelRequest("s", "hi", 16), CancellationToken.None));
        Assert.Equal(GatewayErrorCode.NoProvider, outcomes.Since(0)!.Code);
        var m = outcomes.Mark();
        await Assert.ThrowsAsync<ModelUnavailableException>(() => new ModelDelegates(() => State()) { Outcomes = outcomes }.For(ModelRole.Planner)(new ModelRequest("s", "hi", 16), CancellationToken.None));
        Assert.Equal(GatewayErrorCode.NoProvider, outcomes.Since(m)!.Code);
    }

    [Fact]
    public async Task A_successful_call_records_nothing()
    {
        var outcomes = new BrainCallOutcomes();
        var ok = new FakeProvider("local-test", BrainProviderKind.Local, "http://127.0.0.1:9000");
        var text = await new ModelDelegates(() => State((ok, false))) { Outcomes = outcomes }.For(ModelRole.Planner)(new ModelRequest("s", "hi", 16), CancellationToken.None);
        Assert.Equal("ok", text);
        Assert.Null(outcomes.Since(0));
    }

    [Fact]
    public async Task The_runtime_carries_the_reason_logs_codes_only_and_marks_the_turn_summary()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        var outcomes = new BrainCallOutcomes();
        var delegates = new ModelDelegates(() => State((Cloud503(), true))) { Outcomes = outcomes };
        fx.PlannerOverride = delegates.For(ModelRole.Planner);
        await fx.OpenAsync(t);
        fx.Runtime.BrainReasons = new BrainReasonDiagnoser(outcomes, fx.Activity);

        var log = new RecordingLog();
        TurnView view;
        RecordingLog.RecScope scope;
        using (VaaniLog.Capture(log))
        {
            view = await fx.Runtime.SubmitTextAsync("Vaani, which reports are due this week?", default, LanguageCode.English);   // English setting (owner 2026-12-13: Hinglish by default, no auto-detect)
            scope = log.Turns.Single();
        }

        Assert.True(view.Result.Degraded);
        Assert.Equal(ConversationReplies.Degraded(LanguageCode.English), view.Result.ReplyText);
        Assert.Equal("brain_failed:http_5xx", view.BrainUnavailable!.Code);
        Assert.Equal(503, view.BrainUnavailable.HttpStatus);
        var entry = Assert.Single(log.Named("brain.unavailable"));
        var fields = entry.Fields!.ToJsonString();
        Assert.Contains("brain_failed", fields);
        Assert.Contains("http_5xx", fields);
        Assert.DoesNotContain("SENTINEL", fields);
        Assert.DoesNotContain("reports", fields, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("brain_failed:http_5xx", scope.Extra["brain_unavailable"]);
        Assert.Equal(view.BrainUnavailable, fx.Runtime.BrainReasons.Last!.Value.Reason);
    }

    [Fact]
    public async Task A_voice_turn_carries_its_own_reason_and_speaks_only_the_short_degraded_line()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        var outcomes = new BrainCallOutcomes();
        var local = new FakeProvider("local-test", BrainProviderKind.Local, "http://127.0.0.1:9000", _ => FakeProvider.Err("local-test", GatewayErrorCode.Transport));
        fx.PlannerOverride = new ModelDelegates(() => State((local, false))) { Outcomes = outcomes }.For(ModelRole.Planner);
        await fx.OpenAsync(t);
        fx.Runtime.BrainReasons = new BrainReasonDiagnoser(outcomes);

        var heard = await fx.Runtime.HandleVoiceTurnAsync("Vaani, which reports are due this week?", LanguageCode.English, CancellationToken.None);

        Assert.Equal(ConversationReplies.Degraded(LanguageCode.English), heard.ReplyText);   // the fix text is never spoken
        var view = fx.Turns.Last();
        Assert.Equal("brain_failed:unreachable", view.BrainUnavailable!.Code);
    }

    [Fact]
    public async Task An_answered_turn_has_no_reason_and_clears_the_last_one()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        var outcomes = new BrainCallOutcomes();
        var fail = true;
        var local = new FakeProvider("local-test", BrainProviderKind.Local, "http://127.0.0.1:9000",
            _ => fail ? FakeProvider.Err("local-test", GatewayErrorCode.Transport) : FakeProvider.Ok("local-test", VAANI.Tests.BrainConversation.Kit.Reply("english", "I am fine.")));
        fx.PlannerOverride = new ModelDelegates(() => State((local, false))) { Outcomes = outcomes }.For(ModelRole.Planner);
        await fx.OpenAsync(t);
        fx.Runtime.BrainReasons = new BrainReasonDiagnoser(outcomes, fx.Activity);

        var bad = await fx.Runtime.SubmitTextAsync("which reports are due this week?");
        Assert.NotNull(bad.BrainUnavailable);
        Assert.NotNull(fx.Runtime.BrainReasons.Last);
        fail = false;
        var good = await fx.Runtime.SubmitTextAsync("which invoices are due this week?");
        Assert.False(good.Result.Degraded);
        Assert.Null(good.BrainUnavailable);
        Assert.Null(fx.Runtime.BrainReasons.Last);
    }

    [Fact]
    public async Task Without_a_diagnoser_the_turn_view_has_no_reason()
    {
        using var t = new W4aTemp();
        await using var fx = new RtFx();
        fx.PlannerOverride = new ModelDelegates(() => null).For(ModelRole.Planner);
        await fx.OpenAsync(t);
        var view = await fx.Runtime.SubmitTextAsync("which reports are due this week?");
        Assert.True(view.Result.Degraded);
        Assert.Null(view.BrainUnavailable);
    }
}

public sealed class BrainReasonHealthProbeTests
{
    private static TurnResult Degraded() =>
        new(TurnKind.Reply, LanguageCode.English, ConversationReplies.Degraded(LanguageCode.English), null, null, null, null, null, TurnOutcomeBy.Rules, true, PlannerErrors.ModelFailed, null, null);

    [Fact]
    public async Task Is_green_until_a_turn_got_no_brain()
    {
        var d = new BrainReasonDiagnoser(new BrainCallOutcomes());
        var probe = new BrainReasonHealthProbe(d);
        Assert.Equal("brain", probe.Name);
        var r = await probe.RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), true), CancellationToken.None);
        Assert.Equal(HealthStatus.Green, r.Health.Single(h => h.Id == "brain").Status);
        Assert.Null(((JsonObject)r.Data)["brain_unavailable"]);
    }

    [Fact]
    public async Task The_brain_item_shows_the_last_reason_and_its_fix()
    {
        var outcomes = new BrainCallOutcomes();
        var d = new BrainReasonDiagnoser(outcomes);
        var mark = d.Mark();
        outcomes.RecordFailure(ModelRole.Planner, GatewayErrorCode.Http, "gemini", 401);
        d.Diagnose(Degraded(), mark);
        var r = await new BrainReasonHealthProbe(d).RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), true), CancellationToken.None);
        var item = r.Health.Single(h => h.Id == "brain");
        Assert.Equal(HealthStatus.Amber, item.Status);
        Assert.Contains("brain_failed:key_rejected", item.Detail);
        Assert.Equal("health.brain.fix", item.FixKey);
        Assert.Equal("brain_failed:key_rejected", ((JsonObject)r.Data)["brain_unavailable"]!["reason"]!.GetValue<string>());
    }

    [Fact]
    public async Task No_provider_has_its_own_fix()
    {
        var d = new BrainReasonDiagnoser(new BrainCallOutcomes());
        d.Diagnose(Degraded(), 0);   // no failed call named: unknown
        var unknown = await new BrainReasonHealthProbe(d).RunAsync(new ProbeContext(TimeSpan.FromSeconds(5), true), CancellationToken.None);
        Assert.Equal("health.brain.fix", unknown.Health.Single().FixKey);
        Assert.Equal("health.brain.fix.none", BrainReasonHealthProbe.FixKey(new BrainUnavailable(BrainReasonClass.NoProvider)));
    }
}
