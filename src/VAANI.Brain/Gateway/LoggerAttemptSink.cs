// Attempt sink over Microsoft.Extensions.Logging: provider, tokens, cost, latency, outcome. No prompt text, no secrets
// (GatewayAttempt carries neither; error messages are redacted before they reach an attempt).
using Microsoft.Extensions.Logging;

namespace VAANI.Brain.Gateway;

public sealed class LoggerAttemptSink : IGatewayAttemptSink
{
    private readonly ILogger _logger;

    public LoggerAttemptSink(ILogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public void Record(GatewayAttempt a)
    {
        _logger.LogInformation(
            "gateway attempt {RequestId}#{Index} provider={ProviderId} kind={Kind} external={External} called={Called} success={Success} error={ErrorCode} tokensIn={TokensIn} tokensOut={TokensOut} estimated={Estimated} cost={Cost} latencyMs={LatencyMs} privacy={Privacy} category={Category} detail={Detail}",
            a.RequestId, a.Index, a.ProviderId, a.Kind, a.IsExternal, a.Called, a.Success, a.ErrorCode, a.TokensIn, a.TokensOut,
            a.UsageEstimated, a.Cost, a.LatencyMs, a.Privacy, a.Category, a.ErrorMessage);
    }
}
