// switch_provider: the person asked to change which model provider answers (OpenAI / Claude / Gemini / the local model).
// The sentence is understood by CloudProviderIntentResolver (a model packet over a closed enum with a confidence floor; no keywords).
// The result is only a PROPOSAL: it is shown in the confirmation question and the switch happens through the explicit
// CloudApiProviderManager.SetActiveProviderAsync ONLY after the person said yes (Level 3, userApproved). No silent switch, ever.
using System.Text.Json;
using VAANI.Agents.Routing;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

/// <summary>An action whose confirmation question needs an async step (a model call) before it can be worded.</summary>
public interface IAsyncDescribingHandler : IActionHandler
{
    Task<string> DescribeAsync(ActionRequest request, CancellationToken ct);
}

public sealed class SwitchProviderHandler : IAsyncDescribingHandler
{
    private readonly CloudProviderIntentResolver _resolver;
    private readonly Func<string, CancellationToken, Task> _setActive;
    private readonly object _sync = new();
    private (string Text, CloudProviderIntent Intent)? _last;

    /// <param name="setActive">The explicit switch (CloudApiProviderManager.SetActiveProviderAsync); "" = the local model.</param>
    public SwitchProviderHandler(CloudProviderIntentResolver resolver, Func<string, CancellationToken, Task> setActive)
    {
        _resolver = resolver ?? throw new ArgumentNullException(nameof(resolver));
        _setActive = setActive ?? throw new ArgumentNullException(nameof(setActive));
    }

    public string Name => "switch_provider";
    public PermissionTier Tier => PermissionTier.Level3Execute;
    public string Actor => "provider-agent";
    public bool AsksEachTime => true;   // EXB-22: a provider switch is never covered by a Level-3 standing grant: ask for the yes every time

    private static string TextOf(ActionRequest r) => Args.Get(r, "text") is { Length: > 0 } t ? t : r.Target;

    public string Describe(ActionRequest r) => "change which model provider answers you";

    public async Task<string> DescribeAsync(ActionRequest r, CancellationToken ct)
    {
        var intent = await ResolveAsync(TextOf(r), ct).ConfigureAwait(false);
        return intent.ConnectorProviderId is null
            ? "change which model provider answers you (I could not tell which one you mean, so nothing would change)"
            : $"switch the model provider that answers you to {Label(intent.Provider)}";
    }

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, CancellationToken ct)
    {
        if (!userApproved) return new(false, "switching the model provider needs your explicit yes first; nothing was changed");
        var intent = await ResolveAsync(TextOf(r), ct).ConfigureAwait(false);
        if (intent.ConnectorProviderId is not { } id)
            return new(false, intent.Failure?.Message ?? "I could not tell which provider you want; nothing was changed");
        await _setActive(id, ct).ConfigureAwait(false);
        return new(true, $"the active provider is now {Label(intent.Provider)}");
    }

    private async Task<CloudProviderIntent> ResolveAsync(string text, CancellationToken ct)
    {
        lock (_sync) { if (_last is { } l && l.Text == text) return l.Intent; }   // the same sentence is never re-asked between the question and the yes
        var intent = await _resolver.ResolveAsync(text, ct).ConfigureAwait(false);
        lock (_sync) _last = (text, intent);
        return intent;
    }

    private static string Label(CloudProviderChoice c) => c switch
    {
        CloudProviderChoice.OpenAi => "OpenAI",
        CloudProviderChoice.Anthropic => "Claude",
        CloudProviderChoice.Gemini => "Gemini",
        CloudProviderChoice.Local => "the local model",
        _ => "no provider"
    };
}

/// <summary>Builds the resolver's model call over a model delegate (private class: the sentence stays on this machine unless the local model is absent).</summary>
public static class CloudProviderIntentModels
{
    public static CloudProviderIntentModel FromDelegate(Func<ModelRequest, CancellationToken, Task<string>> model)
    {
        ArgumentNullException.ThrowIfNull(model);
        return async (text, ct) =>
        {
            var system = "Decide whether the person asks to change which model provider answers them. Providers: openai, anthropic, gemini, local (the local model), none. " +
                         "A question, a story or reported speech is NOT a request (none). Reply with JSON only: {\"provider\":\"openai|anthropic|gemini|local|none\",\"confidence\":0.0-1.0,\"reason\":\"short\"}.";
            var raw = await model(new ModelRequest(system, text, 120), ct).ConfigureAwait(false);
            return Parse(raw);
        };
    }

    public static CloudProviderPacket? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var a = raw.IndexOf('{'); var b = raw.LastIndexOf('}');
        if (a < 0 || b <= a) return null;
        try
        {
            using var d = JsonDocument.Parse(raw[a..(b + 1)]);
            var root = d.RootElement;
            string? provider = root.TryGetProperty("provider", out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;
            double conf = root.TryGetProperty("confidence", out var c) && c.ValueKind == JsonValueKind.Number ? c.GetDouble() : double.NaN;
            string? reason = root.TryGetProperty("reason", out var rs) && rs.ValueKind == JsonValueKind.String ? rs.GetString() : null;
            return new CloudProviderPacket(provider, conf, reason);
        }
        catch (JsonException) { return null; }
    }
}
