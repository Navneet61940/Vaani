// Gateway router (PLAN_2026-12-12 section 9: pick a provider, on failure the next one (fallback), log cost + latency;
// gate G9: private work -> 0 external calls, proven from the attempt log).
// Fallback loop idea from src/VAANI.Connectors/RuntimeConnectors.cs lines 549-571 (ModelRouterService.RouteChatStreamAsync),
// rewritten: no health probe per call, typed errors, privacy + enable + budget checks before any call, no fallback after
// streamed output, every step logged.
namespace VAANI.Brain.Gateway;

public sealed class GatewayRouter
{
    private readonly ProviderRegistry _registry;
    private readonly IGatewayAttemptSink _sink;
    private readonly CostLedger? _ledger;
    private readonly TimeProvider _time;

    public GatewayRouter(ProviderRegistry registry, IGatewayAttemptSink sink, CostLedger? ledger = null, TimeProvider? time = null)
    {
        _registry = registry ?? throw new ArgumentNullException(nameof(registry));
        _sink = sink ?? throw new ArgumentNullException(nameof(sink));
        _ledger = ledger;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Tries providers in <paramref name="preferredOrder"/>. A provider is skipped (never called) when it is unknown,
    /// switched off, external while the request is Private, or a local provider off loopback. BudgetExceeded stops the
    /// chain (no silent move to another paid provider). Transport / Http / Timeout / BadResponse / MissingKey / NotLoopback
    /// failures fall back to the next provider, unless tokens were already streamed. Never throws.</summary>
    public async Task<GatewayResponse> CompleteAsync(GatewayRequest request, IReadOnlyList<string> preferredOrder, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var attempts = new List<GatewayAttempt>();
        preferredOrder ??= Array.Empty<string>();

        GatewayResponse? lastFailure = null;
        bool anyPrivacySkip = false, anyDisabledSkip = false;
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var id in preferredOrder)
        {
            if (id is null || !seen.Add(id)) continue;

            if (ct.IsCancellationRequested)
                return Finish(GatewayResponse.Fail("none", new GatewayError(GatewayErrorCode.Cancelled, "Request cancelled before a provider was called.")), attempts);

            if (!_registry.TryGet(id, out var provider, out var enabled) || provider is null)
            {
                Log(attempts, request, id, null, null, skip: new GatewayError(GatewayErrorCode.NoProvider, $"Provider '{id}' is not registered.", id));
                continue;
            }

            if (!enabled)
            {
                anyDisabledSkip = true;
                Log(attempts, request, id, provider.Kind, null, skip: new GatewayError(GatewayErrorCode.ProviderDisabled, $"Provider '{id}' is switched off.", id));
                continue;
            }

            // HARD RULE: Private work never reaches a non-local provider.
            // (exception: a provider the registry marks PrivateAllowed, i.e. the owner's explicit "use my cloud brain as the brain" switch)
            if (request.Privacy == GatewayPrivacy.Private && provider.Kind != BrainProviderKind.Local && !_registry.IsPrivateAllowed(id))
            {
                anyPrivacySkip = true;
                Log(attempts, request, id, provider.Kind, null, skip: new GatewayError(GatewayErrorCode.PrivacyBlocked,
                    $"Private request not sent to external provider '{id}'.", id));
                continue;
            }

            if (provider.Kind == BrainProviderKind.Local && LoopbackEndpoint.Check(provider.BaseUrl) is { } notLoop)
            {
                var err = new GatewayError(GatewayErrorCode.NotLoopback, $"Local provider '{id}' refused: {notLoop}.", id);
                Log(attempts, request, id, provider.Kind, null, skip: err);
                lastFailure = GatewayResponse.Fail(id, err);
                continue;
            }

            // a provider that already knows it has no key is not called only to answer MissingKey: skipped (Called = false), the error is kept so a
            // route where nothing else answers still ends with the same typed MissingKey failure as before
            bool keyMissing;
            try { keyMissing = provider is IProviderKeyState { KeyMissing: true }; } catch (Exception) { keyMissing = false; }
            if (keyMissing)
            {
                var err = new GatewayError(GatewayErrorCode.MissingKey, $"No API key configured for provider '{id}'; skipped without a call.", id);
                Log(attempts, request, id, provider.Kind, null, skip: err);
                lastFailure = GatewayResponse.Fail(id, err);
                continue;
            }

            LedgerReservation? reservation = null;
            if (_ledger is not null)
            {
                var budget = _ledger.TryReserve(id, provider.Kind, request.Model, TokenEstimator.EstimatePrompt(request),
                    Math.Max(0, request.MaxTokens), out reservation);
                if (budget is not null)
                {
                    Log(attempts, request, id, provider.Kind, request.Model, skip: budget);
                    return Finish(GatewayResponse.Fail(id, budget, request.Model ?? string.Empty), attempts);
                }
            }

            var started = _time.GetTimestamp();
            GatewayResponse result;
            try
            {
                result = await provider.CompleteAsync(request, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                result = GatewayResponse.Fail(id, new GatewayError(GatewayErrorCode.Cancelled, "Request cancelled.", id));
            }
            catch (Exception ex)
            {
                // IBrainProvider must not throw; a foreign implementation that does is treated as a transport failure.
                // The exception text is not copied (it could carry a secret); only its type is.
                result = GatewayResponse.Fail(id, new GatewayError(GatewayErrorCode.Transport,
                    $"Provider '{id}' threw {ex.GetType().Name}.", id));
            }
            var latency = (long)_time.GetElapsedTime(started).TotalMilliseconds;

            decimal? cost = null;
            if (_ledger is not null && reservation is not null)
            {
                if (result.Success)
                {
                    var entry = _ledger.Commit(reservation, request.RequestId, result.TokensIn, result.TokensOut, result.UsageEstimated);
                    cost = entry.Priced ? entry.Cost : null;
                }
                else
                {
                    _ledger.Release(reservation);
                }
            }

            var error = result.Success ? null : result.Error ?? new GatewayError(GatewayErrorCode.BadResponse, $"Provider '{id}' failed without an error.", id);
            attempts.Add(Emit(new GatewayAttempt(request.RequestId, attempts.Count, id, provider.Kind, result.Model,
                Called: true, Success: result.Success, ErrorCode: error?.Code, ErrorMessage: error?.Message,
                TokensIn: result.TokensIn, TokensOut: result.TokensOut, UsageEstimated: result.UsageEstimated,
                Cost: cost, LatencyMs: latency, request.Privacy, request.Category, _time.GetUtcNow())));

            if (result.Success)
                return Finish(result with { LatencyMs = result.LatencyMs > 0 ? result.LatencyMs : latency, Cost = cost }, attempts);

            var failed = result with { Error = error };
            if (error!.Code == GatewayErrorCode.Cancelled || ct.IsCancellationRequested)
                return Finish(failed with { Error = error.Code == GatewayErrorCode.Cancelled ? error : new GatewayError(GatewayErrorCode.Cancelled, "Request cancelled.", id) }, attempts);
            if (result.PartialOutputEmitted || !error.AllowsFallback)
                return Finish(failed, attempts);

            lastFailure = failed;
        }

        if (lastFailure is not null) return Finish(lastFailure, attempts);

        var code = anyPrivacySkip ? GatewayErrorCode.PrivacyBlocked
            : anyDisabledSkip ? GatewayErrorCode.ProviderDisabled
            : GatewayErrorCode.NoProvider;
        var message = code switch
        {
            GatewayErrorCode.PrivacyBlocked => "Private request: no enabled local provider in the preferred order; nothing was sent outside.",
            GatewayErrorCode.ProviderDisabled => "Every provider in the preferred order is switched off.",
            _ => "No registered provider in the preferred order."
        };
        return Finish(GatewayResponse.Fail("none", new GatewayError(code, message)), attempts);
    }

    private GatewayResponse Finish(GatewayResponse response, List<GatewayAttempt> attempts) =>
        response with { Attempts = attempts.ToArray() };

    private void Log(List<GatewayAttempt> attempts, GatewayRequest request, string id, BrainProviderKind? kind, string? model, GatewayError skip)
    {
        attempts.Add(Emit(new GatewayAttempt(request.RequestId, attempts.Count, id, kind, model, Called: false, Success: false,
            ErrorCode: skip.Code, ErrorMessage: skip.Message, TokensIn: 0, TokensOut: 0, UsageEstimated: false, Cost: null,
            LatencyMs: 0, request.Privacy, request.Category, _time.GetUtcNow())));
    }

    private GatewayAttempt Emit(GatewayAttempt attempt)
    {
        try { _sink.Record(attempt); }
        catch { /* a failing log sink must not break the conversation; the attempt is still returned in Attempts */ }
        return attempt;
    }
}
