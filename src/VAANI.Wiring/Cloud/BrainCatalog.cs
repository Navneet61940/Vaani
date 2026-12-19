// The "Brains" page: what each outside brain card offers (name, wire, suggested models, key hint) and the one-call "Test" that goes through the SAME provider
// code the conversation uses (BrainProviderFactory -> OpenAiCompatibleProvider / GeminiProvider / AnthropicProvider). The key is read from the DPAPI store
// at the wire only; nothing here shows, returns or logs it.
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring;

/// <summary>One card of the Brains page. <see cref="SuggestedModels"/> are model ids copied from the provider's public model list page (see <see cref="ListedOn"/>);
/// the box also accepts any other id, and "Test" says at once if the provider does not know it.</summary>
public sealed record BrainCardSpec(string Id, string DisplayName, string DefaultModel, IReadOnlyList<string> SuggestedModels, string KeyHint, string ListedOn,
    bool IsCustom = false);

public static class BrainCatalog
{
    /// <summary>Fast non-reasoning free models measured on this PC at 0.8-1.8 s (2026-12-19). Free models can answer 429 (busy).</summary>
    public const string FastFreeModel = "nvidia/nemotron-3.5-lightning:free", FastFreeModel2 = "google/gemma-4-31b-it:free";

    /// <summary>Model ids read from the providers' public documentation on 2026-12-19: Claude from platform.claude.com/docs/en/models/overview (Haiku 5.5, Sonnet 5.5,
    /// Opus 5.5), Gemini from aistudio.google.com/docs/models (stable flash / flash-lite), OpenAI from developers.openai.com/api/docs/models. Providers retire ids over
    /// time: when "Test" says "model not found", pick one from the provider's current list.</summary>
    public static readonly IReadOnlyList<BrainCardSpec> Cards = new[]
    {
        new BrainCardSpec("openrouter", "OpenRouter", OpenRouterModels.DefaultModel, OpenRouterModels.RecommendedIds.Concat(new[] { FastFreeModel, FastFreeModel2 }).Distinct(StringComparer.OrdinalIgnoreCase).ToList(), "sk-or-...", "openrouter.ai/models"),
        new BrainCardSpec("gemini", "Google Gemini", "gemini-3.6-flash", new[] { "gemini-3.6-flash", "gemini-3.8-flash", "gemini-3.5-flash-lite", "gemini-3.1-flash-lite" }, "AIza...", "aistudio.google.com/docs/models"),
        new BrainCardSpec("claude", "Anthropic Claude", "claude-haiku-5-5", new[] { "claude-haiku-5-5", "claude-sonnet-5-5", "claude-opus-5-5" }, "sk-ant-...", "platform.claude.com/docs/en/models/overview"),
        new BrainCardSpec("openai", "OpenAI (GPT)", "gpt-6-luna", new[] { "gpt-6-luna", "gpt-6.1-terra", "gpt-6.2-sol" }, "sk-...", "developers.openai.com/api/docs/models"),
        new BrainCardSpec("custom", "Custom OpenAI-compatible endpoint", "", new[] { "(the model name your server shows, e.g. the one loaded in LM Studio / Ollama)" }, "(optional on this PC)", "", IsCustom: true),
    };

    public static BrainCardSpec? Find(string? id) => Cards.FirstOrDefault(c => string.Equals(c.Id, id, StringComparison.OrdinalIgnoreCase));

    /// <summary>Example base URLs for the custom card (shown as a hint, never used unless the person picks one).</summary>
    public static readonly IReadOnlyList<(string Name, string Url)> CustomExamples = new[]
    {
        ("LM Studio (this PC)", "http://127.0.0.1:1234"),
        ("Ollama (this PC)", "http://127.0.0.1:11434"),
        ("vLLM / llama.cpp (this PC)", "http://127.0.0.1:8000"),
        ("Groq", "https://api.groq.com/openai"),
        ("Together", "https://api.together.xyz"),
        ("Mistral", "https://api.mistral.ai"),
        ("DeepSeek", "https://api.deepseek.com"),
    };

    /// <summary>A test slower than this is called slow in the Brains page (a turn makes more than one call).</summary>
    public const long SlowTestMs = 8000;

    /// <summary>True when the model id says it is a reasoning ("thinking") model: slow for chat, it may spend its answer budget on hidden thinking.</summary>
    public static bool LooksLikeReasoning(string? model)
    {
        var m = (model ?? "").ToLowerInvariant();
        if (m.Length == 0) return false;
        if (OpenRouterModelOptions.IsKnownReasoning(m)) return true;
        foreach (var w in new[] { "reasoning", "thinking", "-r1", "/r1", "deepseek-reasoner", "o1", "o3", "o4-mini", "qwq" })
            if (m.Contains(w, StringComparison.Ordinal) && (w.Length > 3 || m.Split('/', '-', ':').Contains(w.Trim('-', '/')))) return true;
        return false;
    }
}

public enum BrainTestKind { Ok, MissingKey, BadKey, Busy, Network, ModelNotFound, Timeout, BadAddress, NoModel, Refused, EmptyAnswer, Other }

/// <summary>The result of the Test button. <see cref="Detail"/> is secret-free (the provider's own short error text, redacted by the gateway).</summary>
public sealed record BrainTestResult(bool Ok, BrainTestKind Kind, long LatencyMs, string Model, int? HttpStatus = null, string? Detail = null)
{
    public bool Slow => Ok && LatencyMs > BrainCatalog.SlowTestMs;
}

public static class BrainTester
{
    /// <summary>ONE tiny request through the app's own provider code. Privacy Normal; only the fixed word "Test" is sent. Never throws except for cancellation.</summary>
    public static async Task<BrainTestResult> TestAsync(ProviderDefinition def, ProviderSetting setting, string model, string? baseUrl, IHttpTransport transport,
        ISecretProvider secrets, CancellationToken ct, TimeProvider? time = null)
    {
        var clock = time ?? TimeProvider.System;
        var started = clock.GetTimestamp();
        long Ms() => (long)clock.GetElapsedTime(started).TotalMilliseconds;
        model = (model ?? "").Trim();
        if (model.Length == 0) return new BrainTestResult(false, BrainTestKind.NoModel, 0, model);
        try
        {
            var uri = def.BaseUrl;
            var kind = def.Kind;
            var secretName = setting.SecretName ?? def.DefaultSecretName;
            if (def.CustomBaseUrl)
            {
                if (ProviderSettingsStore.ValidateBaseUrl(baseUrl) is { } why) return new BrainTestResult(false, BrainTestKind.BadAddress, 0, model, null, why);
                uri = new Uri(baseUrl!.Trim(), UriKind.Absolute);
                if (LoopbackEndpoint.IsLoopback(uri))
                {
                    kind = BrainProviderKind.Local;
                    if (secretName is not null && !(secrets.TryGetSecret(secretName, out var saved) && saved is not null && !saved.IsEmpty)) secretName = null;
                }
                else kind = BrainProviderKind.OpenAiCompatible;
            }
            var cfg = new BrainProviderConfig(def.Id, kind, uri, model)
            {
                SecretName = secretName, Supports = new ProviderCapabilities(Streaming: false), OpenRouterWire = def.OpenRouterWire,
                ModelOptions = def.ModelOptions, MaxTokensField = def.MaxTokensField, Timeout = TimeSpan.FromSeconds(45),
            };
            var provider = BrainProviderFactory.Create(cfg, transport, secrets, time);
            var r = await provider.CompleteAsync(new GatewayRequest
            {
                RequestId = "brain-test-" + Guid.NewGuid().ToString("N"),
                System = "Reply with the single word OK.",
                Messages = new[] { new GatewayMessage(GatewayRole.User, "Test") },
                MaxTokens = 64,
                Privacy = GatewayPrivacy.Normal,
                Category = GatewayTaskCategory.Question,
            }, ct).ConfigureAwait(false);
            var ms = Ms();
            var served = string.IsNullOrEmpty(r.Model) ? model : r.Model;
            if (r.Success) return string.IsNullOrWhiteSpace(r.Text)
                ? new BrainTestResult(true, BrainTestKind.EmptyAnswer, ms, served)   // key and model were accepted; a thinking model can spend the tiny budget before it answers
                : new BrainTestResult(true, BrainTestKind.Ok, ms, served);
            return Classify(r.Error, ms, model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new BrainTestResult(false, BrainTestKind.Other, Ms(), model, null, ex.GetType().Name); }
    }

    /// <summary>Maps a typed gateway error to what the person needs to know (401 = bad key, 429 = busy, 404 = model not found, network ...).</summary>
    public static BrainTestResult Classify(GatewayError? e, long ms, string model)
    {
        if (e is null) return new BrainTestResult(false, BrainTestKind.Other, ms, model);
        var detail = e.Message.Length > 240 ? e.Message[..240] + "..." : e.Message;
        var st = e.HttpStatus;
        switch (e.Code)
        {
            case GatewayErrorCode.MissingKey: return new BrainTestResult(false, BrainTestKind.MissingKey, ms, model);
            case GatewayErrorCode.Timeout: return new BrainTestResult(false, BrainTestKind.Timeout, ms, model);
            case GatewayErrorCode.Transport: return new BrainTestResult(false, BrainTestKind.Network, ms, model, null, detail);
            case GatewayErrorCode.NotLoopback: case GatewayErrorCode.PrivacyBlocked: return new BrainTestResult(false, BrainTestKind.Refused, ms, model, null, detail);
            case GatewayErrorCode.Http:
                var keyWords = e.Message.Contains("api key", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("API_KEY_INVALID", StringComparison.OrdinalIgnoreCase)
                    || e.Message.Contains("invalid x-api-key", StringComparison.OrdinalIgnoreCase) || e.Message.Contains("authentication", StringComparison.OrdinalIgnoreCase);
                var kind = st is 401 or 403 ? BrainTestKind.BadKey
                    : st == 429 ? BrainTestKind.Busy
                    : st == 404 ? BrainTestKind.ModelNotFound
                    : st == 400 && keyWords ? BrainTestKind.BadKey          // Gemini answers a wrong key with HTTP 400 "API key not valid"
                    : st == 400 && e.Message.Contains("model", StringComparison.OrdinalIgnoreCase) && e.Message.Contains("not", StringComparison.OrdinalIgnoreCase) ? BrainTestKind.ModelNotFound
                    : BrainTestKind.Other;
                return new BrainTestResult(false, kind, ms, model, st, detail);
            default: return new BrainTestResult(false, BrainTestKind.Other, ms, model, st, detail);
        }
    }
}
