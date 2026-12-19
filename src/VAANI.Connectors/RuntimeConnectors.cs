using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using VAANI.AI;

namespace VAANI.Connectors;

public sealed class OpenAiCompatibleRuntimeProvider : IRuntimeProvider
{
    private readonly HttpClient _http;
    private readonly string _healthPath;
    private readonly string _defaultModel;

    public string Name { get; }
    public string ProviderKind { get; }
    public string Endpoint { get; }

    public OpenAiCompatibleRuntimeProvider(
        HttpClient http,
        string name,
        string providerKind,
        string endpoint,
        string healthPath = "/v1/models",
        string defaultModel = "default")
    {
        _http = http;
        Name = name;
        ProviderKind = providerKind;
        Endpoint = endpoint.TrimEnd('/');
        _healthPath = healthPath;
        _defaultModel = defaultModel;
    }

    public async Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromMilliseconds(900));

            using var resp = await _http.GetAsync($"{Endpoint}{_healthPath}", timeout.Token).ConfigureAwait(false);
            sw.Stop();
            if (resp.IsSuccessStatusCode)
            {
                return new ProviderHealthStatus(Name, ProviderKind, Endpoint, true, sw.ElapsedMilliseconds,
                    $"HTTP {(int)resp.StatusCode} OK", _defaultModel);
            }

            return new ProviderHealthStatus(Name, ProviderKind, Endpoint, false, sw.ElapsedMilliseconds,
                $"Endpoint responded with HTTP {(int)resp.StatusCode}");
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or OperationCanceledException)
        {
            sw.Stop();
            return new ProviderHealthStatus(Name, ProviderKind, Endpoint, false, -1,
                "Service not running on loopback endpoint.");
        }
    }

    public async Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var msgs = new List<object> { new { role = "system", content = request.SystemPrompt } };
            if (request.History is not null)
            {
                foreach (var h in request.History) msgs.Add(new { role = h.Role, content = h.Content });
            }
            msgs.Add(new { role = "user", content = request.Prompt });

            var body = new
            {
                model = _defaultModel,
                messages = msgs,
                max_tokens = request.MaxTokens,
                temperature = request.Temperature,
                stream = false
            };

            using var resp = await _http.PostAsJsonAsync($"{Endpoint}/v1/chat/completions", body, ct).ConfigureAwait(false);
            sw.Stop();
            if (!resp.IsSuccessStatusCode)
            {
                return new ChatCompletionResponse(false, Name, _defaultModel, string.Empty,
                    $"Provider '{Name}' returned HTTP {(int)resp.StatusCode}.");
            }

            using var doc = await JsonDocument.ParseAsync(await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false), cancellationToken: ct).ConfigureAwait(false);
            var content = doc.RootElement
                .GetProperty("choices")[0]
                .GetProperty("message")
                .GetProperty("content")
                .GetString() ?? string.Empty;

            return new ChatCompletionResponse(true, Name, _defaultModel, content, null);
        }
        catch (Exception ex)
        {
            sw.Stop();
            return new ChatCompletionResponse(false, Name, _defaultModel, string.Empty, ex.Message);
        }
    }

    public async Task<ChatCompletionResponse> GenerateStreamAsync(
        ChatCompletionRequest request,
        Func<string, Task> onToken,
        CancellationToken ct = default)
    {
        var result = await GenerateAsync(request, ct).ConfigureAwait(false);
        if (result.Succeeded && !string.IsNullOrEmpty(result.Content))
        {
            await onToken(result.Content).ConfigureAwait(false);
        }
        return result;
    }
}

public sealed class ModelRouterService
{
    private readonly IReadOnlyList<IRuntimeProvider> _providers;

    public ModelRouterService(IEnumerable<IRuntimeProvider> providers)
    {
        _providers = providers.ToList();
    }

    public async Task<IReadOnlyList<ProviderHealthStatus>> CheckAllHealthAsync(CancellationToken ct = default)
    {
        var tasks = _providers.Select(p => p.CheckHealthAsync(ct));
        return await Task.WhenAll(tasks).ConfigureAwait(false);
    }

    public async Task<ChatCompletionResponse> RouteChatStreamAsync(
        ChatCompletionRequest request,
        Func<string, Task> onToken,
        CancellationToken ct = default)
    {
        string? lastError = null;
        foreach (var provider in _providers)
        {
            var health = await provider.CheckHealthAsync(ct).ConfigureAwait(false);
            if (!health.IsReachable) continue;

            var result = await provider.GenerateStreamAsync(request, onToken, ct).ConfigureAwait(false);
            if (result.Succeeded) return result;
            lastError = $"{provider.Name}: {result.ErrorMessage}";
        }

        return new ChatCompletionResponse(
            Succeeded: false,
            ProviderName: "None",
            ModelId: "offline",
            Content: string.Empty,
            ErrorMessage: lastError ?? "No local or cloud AI runtime is currently reachable (checked the configured local model server).");
    }
}
