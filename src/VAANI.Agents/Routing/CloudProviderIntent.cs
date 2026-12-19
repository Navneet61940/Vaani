namespace VAANI.Agents.Routing;

/// <summary>Closed set of cloud-provider intents. <see cref="None"/> = the sentence does not ask to change provider.</summary>
public enum CloudProviderChoice { None, OpenAi, Anthropic, Gemini, Local }

/// <summary>Raw model packet: <c>provider</c> in {openai, anthropic, gemini, local, none} + confidence 0..1.</summary>
public sealed record CloudProviderPacket(string? Provider, double Confidence, string? Reason);

/// <summary>Injected language-model call (throws or returns null when unavailable). No network in tests.</summary>
public delegate Task<CloudProviderPacket?> CloudProviderIntentModel(string userText, CancellationToken ct);

public enum CloudProviderFailureKind { Unavailable, Invalid, LowConfidence }

public sealed record CloudProviderFailure(CloudProviderFailureKind Kind, string Message);

/// <summary>
/// Understood provider intent. <c>By</c> is "model" or "rules" (degraded fallback that never picks a provider).
/// A non-<see cref="CloudProviderChoice.None"/> result is only a proposal: switching the provider remains an
/// explicit, confirmed settings action.
/// </summary>
public sealed record CloudProviderIntent(string By, CloudProviderChoice Provider, double Confidence, string Reason, CloudProviderFailure? Failure = null)
{
    /// <summary>Id understood by CloudApiProviderManager.SetActiveProviderAsync: openai | claude | gemini | "" (the local model) | null (no change).</summary>
    public string? ConnectorProviderId => Provider switch
    {
        CloudProviderChoice.OpenAi => "openai",
        CloudProviderChoice.Anthropic => "claude",
        CloudProviderChoice.Gemini => "gemini",
        CloudProviderChoice.Local => "",
        _ => null
    };
}

/// <summary>
/// SEC-08: replaces the old <c>Contains("use gpt")</c> keyword switch. A language model reads the whole sentence
/// (English / Hindi / Hinglish; questions and reported speech are not requests) and returns a packet that is
/// validated against the closed enum and a confidence floor. Unknown enum / low confidence resolve to None.
/// If the model is missing or fails, the labelled "rules" fallback returns None: it never chooses a provider from a sentence.
/// </summary>
public sealed class CloudProviderIntentResolver
{
    public const double DefaultMinConfidence = 0.6;

    private readonly CloudProviderIntentModel? _model;
    private readonly double _minConfidence;

    public CloudProviderIntentResolver(CloudProviderIntentModel? model, double minConfidence = DefaultMinConfidence)
    {
        _model = model;
        _minConfidence = minConfidence;
    }

    public async Task<CloudProviderIntent> ResolveAsync(string userText, CancellationToken ct = default)
    {
        if (_model is null)
            return Rules("No model is configured; provider is never chosen from a sentence by rules.");

        CloudProviderPacket? packet;
        try { packet = await _model(userText ?? string.Empty, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return Rules($"Model call failed: {ex.GetType().Name}; no provider chosen."); }

        if (packet is null)
            return Fail(CloudProviderFailureKind.Unavailable, "Model returned no answer.");

        var wire = (packet.Provider ?? string.Empty).Trim().ToLowerInvariant();
        CloudProviderChoice choice;
        switch (wire)
        {
            case "openai": choice = CloudProviderChoice.OpenAi; break;
            case "anthropic": choice = CloudProviderChoice.Anthropic; break;
            case "gemini": choice = CloudProviderChoice.Gemini; break;
            case "local": choice = CloudProviderChoice.Local; break;
            case "none": choice = CloudProviderChoice.None; break;
            default: return Fail(CloudProviderFailureKind.Invalid, "Model returned an unknown provider value.");
        }

        var c = packet.Confidence;
        if (double.IsNaN(c) || c < 0 || c > 1)
            return Fail(CloudProviderFailureKind.Invalid, "Model returned an invalid confidence.");
        if (c < _minConfidence)
            return Fail(CloudProviderFailureKind.LowConfidence, $"Confidence {c:0.00} is below {_minConfidence:0.00}.");

        return new CloudProviderIntent("model", choice, c, packet.Reason ?? string.Empty);
    }

    private static CloudProviderIntent Rules(string reason) =>
        new("rules", CloudProviderChoice.None, 0, reason, new CloudProviderFailure(CloudProviderFailureKind.Unavailable, reason));

    private static CloudProviderIntent Fail(CloudProviderFailureKind kind, string message) =>
        new("model", CloudProviderChoice.None, 0, message, new CloudProviderFailure(kind, message));
}
