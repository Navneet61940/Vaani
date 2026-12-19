using System.Text;
using System.Text.Json;

namespace VAANI.Agents.Routing;

/// <summary>
/// Model-first agent router. Asks a language model (injected delegate; no network in tests) for a JSON packet
/// <c>{"agents":[...],"confidence":0..1,"reason":"..."}</c>, then validates it against a CLOSED set of agent ids.
/// Never falls back by itself: Unavailable / Invalid / LowConfidence are returned as typed failures.
/// </summary>
public sealed class ModelAgentRouter : IAgentRouter
{
    public const double DefaultMinConfidence = 0.5;

    private readonly Func<string, CancellationToken, Task<string?>>? _model;
    private readonly IReadOnlyList<AgentDefinition> _agents;
    private readonly double _minConfidence;

    public ModelAgentRouter(
        Func<string, CancellationToken, Task<string?>>? model,
        IReadOnlyList<AgentDefinition> agents,
        double minConfidence = DefaultMinConfidence)
    {
        _model = model;
        _agents = agents;
        _minConfidence = minConfidence;
    }

    public string By => "model";

    public async Task<AgentRouteResult> RouteAsync(string taskText, CancellationToken ct = default)
    {
        if (_model is null)
            return AgentRouteResult.Fail(By, RouteFailureKind.Unavailable, "No model is configured for routing.");

        string? raw;
        try
        {
            raw = await _model(BuildPrompt(taskText), ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return AgentRouteResult.Fail(By, RouteFailureKind.Unavailable, $"Model call failed: {ex.GetType().Name}.");
        }

        if (string.IsNullOrWhiteSpace(raw))
            return AgentRouteResult.Fail(By, RouteFailureKind.Unavailable, "Model returned no answer.");

        return Validate(raw);
    }

    private string BuildPrompt(string taskText)
    {
        var sb = new StringBuilder();
        sb.AppendLine("You route a user's request (English, Hindi or Hinglish) to specialist agents.");
        sb.AppendLine("Understand the meaning of the whole sentence; words inside reported speech or questions do not trigger an agent by themselves.");
        sb.AppendLine("Allowed agent ids (use only these):");
        foreach (var a in _agents) sb.AppendLine($"- {a.Id}: {a.Description}");
        sb.AppendLine("Answer with ONLY JSON: {\"agents\":[\"id\",...],\"confidence\":0.0-1.0,\"reason\":\"short\"}");
        sb.AppendLine("Request:");
        sb.AppendLine(taskText ?? string.Empty);
        return sb.ToString();
    }

    private AgentRouteResult Validate(string raw)
    {
        var start = raw.IndexOf('{');
        var end = raw.LastIndexOf('}');
        if (start < 0 || end <= start)
            return Invalid("Model answer has no JSON object.");

        try
        {
            using var doc = JsonDocument.Parse(raw.AsSpan(start, end - start + 1).ToString());
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return Invalid("Packet is not a JSON object.");

            if (!root.TryGetProperty("agents", out var agentsEl) || agentsEl.ValueKind != JsonValueKind.Array)
                return Invalid("Packet has no 'agents' array.");
            if (!root.TryGetProperty("confidence", out var confEl) || confEl.ValueKind != JsonValueKind.Number
                || !confEl.TryGetDouble(out var confidence))
                return Invalid("Packet has no numeric 'confidence'.");
            if (double.IsNaN(confidence) || confidence < 0 || confidence > 1)
                return Invalid($"Confidence {confidence} is outside 0..1.");

            var reason = root.TryGetProperty("reason", out var rEl) && rEl.ValueKind == JsonValueKind.String
                ? rEl.GetString() ?? string.Empty
                : string.Empty;

            var chosen = new List<string>();
            foreach (var el in agentsEl.EnumerateArray())
            {
                if (el.ValueKind != JsonValueKind.String) return Invalid("Agent entry is not a string.");
                var id = (el.GetString() ?? string.Empty).Trim();
                var known = _agents.FirstOrDefault(a => string.Equals(a.Id, id, StringComparison.OrdinalIgnoreCase));
                if (known is null) return Invalid($"Unknown agent id '{id}'.");
                if (!chosen.Contains(known.Id)) chosen.Add(known.Id);
            }
            if (chosen.Count == 0) return Invalid("Packet names no agent.");

            if (confidence < _minConfidence)
                return new AgentRouteResult(By, chosen, confidence, reason,
                    new RouteFailure(RouteFailureKind.LowConfidence,
                        $"Confidence {confidence:0.00} is below the threshold {_minConfidence:0.00}."));

            return new AgentRouteResult(By, chosen, confidence, reason);
        }
        catch (JsonException)
        {
            return Invalid("Model answer is not valid JSON.");
        }
    }

    private AgentRouteResult Invalid(string message) =>
        AgentRouteResult.Fail(By, RouteFailureKind.Invalid, message);
}
