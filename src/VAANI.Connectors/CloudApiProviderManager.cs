using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using VAANI.AI;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.Connectors;

public sealed record CloudProviderConfigDto(
    string ProviderId,     // openrouter | claude | gemini | openai
    string DisplayName,
    string Endpoint,
    string ModelId,
    bool HasApiKey,
    bool IsEnabled,
    bool IsActivePreferred);

/// <summary>
/// Manages DPAPI-encrypted cloud AI API keys &amp; model selection for OpenRouter, Claude (Anthropic),
/// Gemini (Google AI), and OpenAI (GPT), and executes real HTTP completions when configured and selected.
/// </summary>
public sealed class CloudApiProviderManager
{
    private sealed record ProviderDefaults(string Id, string DisplayName, string Endpoint, string DefaultModel);

    private static readonly ProviderDefaults[] KnownProviders =
    [
        new("openrouter", "OpenRouter", "https://openrouter.ai/api/v1", "anthropic/claude-3.7-sonnet"),
        new("claude", "Claude (Anthropic)", "https://api.anthropic.com/v1", "claude-3-7-sonnet-latest"),
        new("gemini", "Google Gemini", "https://generativelanguage.googleapis.com/v1beta", "gemini-2.5-pro"),
        new("openai", "OpenAI (GPT)", "https://api.openai.com/v1", "gpt-4o")
    ];

    private readonly HttpClient _http;
    private readonly WindowsDpapiSecretStore _dpapi;
    private readonly SettingsRepository _settings;
    private readonly AuditLogService _audit;

    public CloudApiProviderManager(
        HttpClient http,
        WindowsDpapiSecretStore dpapi,
        SettingsRepository settings,
        AuditLogService audit)
    {
        _http = http;
        _dpapi = dpapi;
        _settings = settings;
        _audit = audit;
    }

    public async Task<IReadOnlyList<CloudProviderConfigDto>> ListConfigsAsync(CancellationToken ct = default)
    {
        var allSettings = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        allSettings.TryGetValue("cloud_active_provider", out var activeId);

        var list = new List<CloudProviderConfigDto>();
        foreach (var p in KnownProviders)
        {
            var hasKey = allSettings.TryGetValue($"cloud_api_key_dpapi_{p.Id}", out var enc) && !string.IsNullOrWhiteSpace(enc);
            var model = allSettings.TryGetValue($"cloud_model_{p.Id}", out var m) && !string.IsNullOrWhiteSpace(m) ? m : p.DefaultModel;
            var enabled = allSettings.TryGetValue($"cloud_enabled_{p.Id}", out var en)
                ? string.Equals(en, "true", StringComparison.OrdinalIgnoreCase)
                : hasKey;

            list.Add(new CloudProviderConfigDto(
                p.Id, p.DisplayName, p.Endpoint, model, hasKey, enabled,
                string.Equals(activeId, p.Id, StringComparison.OrdinalIgnoreCase)));
        }
        return list;
    }

    public async Task<CloudProviderConfigDto?> ConfigureProviderAsync(
        string providerId,
        string? apiKey,
        string? modelId,
        bool? enabled,
        bool setAsActive = false,
        CancellationToken ct = default)
    {
        var norm = NormalizeProviderId(providerId);
        var def = KnownProviders.FirstOrDefault(p => p.Id == norm);
        if (def is null) return null;

        if (!string.IsNullOrWhiteSpace(apiKey))
        {
            var encrypted = _dpapi.ProtectString(apiKey.Trim());
            await _settings.SetAsync($"cloud_api_key_dpapi_{def.Id}", encrypted, ct).ConfigureAwait(false);
        }
        if (!string.IsNullOrWhiteSpace(modelId))
        {
            await _settings.SetAsync($"cloud_model_{def.Id}", modelId.Trim(), ct).ConfigureAwait(false);
        }
        if (enabled.HasValue)
        {
            await _settings.SetAsync($"cloud_enabled_{def.Id}", enabled.Value ? "true" : "false", ct).ConfigureAwait(false);
        }
        if (setAsActive)
        {
            await _settings.SetAsync("cloud_active_provider", def.Id, ct).ConfigureAwait(false);
            await _settings.SetAsync($"cloud_enabled_{def.Id}", "true", ct).ConfigureAwait(false);
        }

        await _audit.RecordAsync("user", "cloud.configure", PermissionTier.Level2Assist, "Completed",
            $"Configured cloud provider '{def.DisplayName}' (model={modelId ?? "unchanged"}, active={setAsActive}).", ct).ConfigureAwait(false);

        return (await ListConfigsAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.ProviderId == def.Id);
    }

    public async Task ClearProviderKeyAsync(string providerId, CancellationToken ct = default)
    {
        var norm = NormalizeProviderId(providerId);
        await _settings.SetAsync($"cloud_api_key_dpapi_{norm}", "", ct).ConfigureAwait(false);
        await _settings.SetAsync($"cloud_enabled_{norm}", "false", ct).ConfigureAwait(false);
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (all.TryGetValue("cloud_active_provider", out var active) && string.Equals(active, norm, StringComparison.OrdinalIgnoreCase))
        {
            await _settings.SetAsync("cloud_active_provider", "", ct).ConfigureAwait(false);
        }
    }

    public async Task SetActiveProviderAsync(string providerId, CancellationToken ct = default)
    {
        var norm = string.IsNullOrWhiteSpace(providerId) ? "" : NormalizeProviderId(providerId);
        await _settings.SetAsync("cloud_active_provider", norm, ct).ConfigureAwait(false);
    }

    // SEC-08: the keyword switch DetectRequestedCloudProvider (Contains("use gpt")) was removed. Provider intent is understood by
    // VAANI.Agents.Routing.CloudProviderIntentResolver (model packet, closed enum, validated); switching stays an explicit SetActiveProviderAsync call.

    public async Task<ChatCompletionResponse?> TryGenerateWithActiveCloudAsync(ChatCompletionRequest request, CancellationToken ct = default)
    {
        var configs = await ListConfigsAsync(ct).ConfigureAwait(false);
        var active = configs.FirstOrDefault(c => c.IsActivePreferred && c.IsEnabled && c.HasApiKey);
        if (active is null) return null;

        var allSettings = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!allSettings.TryGetValue($"cloud_api_key_dpapi_{active.ProviderId}", out var encKey) || string.IsNullOrWhiteSpace(encKey))
            return null;
        var apiKey = _dpapi.UnprotectString(encKey);
        if (string.IsNullOrWhiteSpace(apiKey)) return null;

        var sw = Stopwatch.StartNew();
        try
        {
            return active.ProviderId switch
            {
                "openrouter" => await CallOpenAiStyleAsync(active.DisplayName, $"{active.Endpoint}/chat/completions", apiKey, active.ModelId, request, sw, isOpenRouter: true, ct).ConfigureAwait(false),
                "openai" => await CallOpenAiStyleAsync(active.DisplayName, $"{active.Endpoint}/chat/completions", apiKey, active.ModelId, request, sw, isOpenRouter: false, ct).ConfigureAwait(false),
                "claude" => await CallAnthropicAsync(active.DisplayName, $"{active.Endpoint}/messages", apiKey, active.ModelId, request, sw, ct).ConfigureAwait(false),
                "gemini" => await CallGeminiAsync(active.DisplayName, $"{active.Endpoint}/models/{Uri.EscapeDataString(active.ModelId)}:generateContent", apiKey, active.ModelId, request, sw, ct).ConfigureAwait(false),
                _ => null
            };
        }
        catch (Exception ex)
        {
            sw.Stop();
            // SEC-02: ex.Message can carry the request URL or provider text; return only a typed, secret-free message.
            return new ChatCompletionResponse(false, active.DisplayName, active.ModelId, string.Empty,
                $"{active.DisplayName} request failed ({ex.GetType().Name}).", "CLOUD_TRANSPORT_ERROR");
        }
    }

    private async Task<ChatCompletionResponse> CallOpenAiStyleAsync(
        string displayName, string url, string apiKey, string modelId, ChatCompletionRequest request, Stopwatch sw, bool isOpenRouter, CancellationToken ct)
    {
        var messages = new List<object>();
        if (!string.IsNullOrWhiteSpace(request.SystemPrompt))
            messages.Add(new { role = "system", content = request.SystemPrompt });
        if (request.History is not null)
        {
            foreach (var h in request.History)
                messages.Add(new { role = h.Role, content = h.Content });
        }
        messages.Add(new { role = "user", content = request.Prompt });

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey);
        if (isOpenRouter)
        {
            req.Headers.Add("HTTP-Referer", "https://vaani.local");
            req.Headers.Add("X-Title", "Vaani");
        }
        req.Content = JsonContent.Create(new
        {
            model = modelId,
            messages,
            max_tokens = request.MaxTokens,
            temperature = request.Temperature
        });

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        sw.Stop();
        if (!resp.IsSuccessStatusCode)
            return new ChatCompletionResponse(false, displayName, modelId, string.Empty, $"{displayName} request failed (HTTP {(int)resp.StatusCode}).", $"HTTP_{(int)resp.StatusCode}");

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content").GetString() ?? "";
        return new ChatCompletionResponse(true, displayName, modelId, text, null, null,
            new InferenceMetrics(sw.ElapsedMilliseconds, sw.ElapsedMilliseconds, 0, 0, 0, 0, "stop", "MEASURED"));
    }

    private async Task<ChatCompletionResponse> CallAnthropicAsync(
        string displayName, string url, string apiKey, string modelId, ChatCompletionRequest request, Stopwatch sw, CancellationToken ct)
    {
        var messages = new List<object>();
        if (request.History is not null)
        {
            foreach (var h in request.History)
                messages.Add(new { role = h.Role == "assistant" ? "assistant" : "user", content = h.Content });
        }
        messages.Add(new { role = "user", content = request.Prompt });

        using var req = new HttpRequestMessage(HttpMethod.Post, url);
        req.Headers.Add("x-api-key", apiKey);
        req.Headers.Add("anthropic-version", "2023-06-01");
        req.Content = JsonContent.Create(new
        {
            model = modelId,
            max_tokens = Math.Clamp(request.MaxTokens, 64, 4096),
            system = request.SystemPrompt ?? "You are VAANI, a helpful assistant.",
            messages
        });

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        sw.Stop();
        if (!resp.IsSuccessStatusCode)
            return new ChatCompletionResponse(false, displayName, modelId, string.Empty, $"{displayName} request failed (HTTP {(int)resp.StatusCode}).", $"HTTP_{(int)resp.StatusCode}");

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("content")[0].GetProperty("text").GetString() ?? "";
        return new ChatCompletionResponse(true, displayName, modelId, text, null, null,
            new InferenceMetrics(sw.ElapsedMilliseconds, sw.ElapsedMilliseconds, 0, 0, 0, 0, "end_turn", "MEASURED"));
    }

    private async Task<ChatCompletionResponse> CallGeminiAsync(
        string displayName, string url, string apiKey, string modelId, ChatCompletionRequest request, Stopwatch sw, CancellationToken ct)
    {
        var promptText = string.IsNullOrWhiteSpace(request.SystemPrompt)
            ? request.Prompt
            : $"{request.SystemPrompt}\n\nUser: {request.Prompt}";

        using var req = new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = JsonContent.Create(new
            {
                contents = new[] { new { parts = new[] { new { text = promptText } } } }
            })
        };
        // SEC-02: the key travels in a header, never in the URL (URLs land in logs and exception text).
        req.Headers.Add("x-goog-api-key", apiKey);

        using var resp = await _http.SendAsync(req, ct).ConfigureAwait(false);
        var raw = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        sw.Stop();
        if (!resp.IsSuccessStatusCode)
            return new ChatCompletionResponse(false, displayName, modelId, string.Empty, $"{displayName} request failed (HTTP {(int)resp.StatusCode}).", $"HTTP_{(int)resp.StatusCode}");

        using var doc = JsonDocument.Parse(raw);
        var text = doc.RootElement.GetProperty("candidates")[0].GetProperty("content").GetProperty("parts")[0].GetProperty("text").GetString() ?? "";
        return new ChatCompletionResponse(true, displayName, modelId, text, null, null,
            new InferenceMetrics(sw.ElapsedMilliseconds, sw.ElapsedMilliseconds, 0, 0, 0, 0, "STOP", "MEASURED"));
    }

    private static string NormalizeProviderId(string id) => (id ?? "").Trim().ToLowerInvariant() switch
    {
        "anthropic" or "claude" => "claude",
        "google" or "gemini" => "gemini",
        "gpt" or "openai" or "chatgpt" => "openai",
        "openrouter" => "openrouter",
        var other => other
    };
}
