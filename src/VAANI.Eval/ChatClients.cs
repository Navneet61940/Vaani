// vaani-eval: model access. IChatClient is the one seam: the real client (OpenAI-compatible HTTP, temperature 0, NO retries) and the
// scripted dry-run client. Tests inject their own IChatClient through Program.RunAsync.
using System.Text;
using System.Text.Json;

namespace VAANI.Eval;

/// <summary>One chat completion. Implementations may throw; the evaluators score a throw as a model error of that item.</summary>
public interface IChatClient
{
    /// <summary>The model name for the report.</summary>
    string ModelName { get; }
    Task<string> CompleteAsync(string system, string user, int maxTokens, CancellationToken ct);
}

/// <summary>
/// OpenAI-compatible /v1/chat/completions, non-streaming, temperature 0, ONE attempt per call (no retry, no fallback: failures are
/// measured, not hidden). The key is only ever put into the Authorization header and is redacted from any error text.
/// </summary>
public sealed class OpenAiChatClient : IChatClient, IDisposable
{
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private readonly Uri _url;
    private readonly string? _key;
    private readonly int? _maxTokensCap;

    public OpenAiChatClient(Uri chatUrl, string model, string? key, int? maxTokensCap = null, HttpMessageHandler? handler = null)
    {
        _url = chatUrl ?? throw new ArgumentNullException(nameof(chatUrl));
        ModelName = string.IsNullOrWhiteSpace(model) ? throw new ArgumentException("model is required", nameof(model)) : model;
        _key = string.IsNullOrEmpty(key) ? null : key;
        _maxTokensCap = maxTokensCap;
        _http = handler is null ? new HttpClient { Timeout = Timeout.InfiniteTimeSpan } : new HttpClient(handler, disposeHandler: false) { Timeout = Timeout.InfiniteTimeSpan };
        _ownsHttp = true;
    }

    public string ModelName { get; }

    public async Task<string> CompleteAsync(string system, string user, int maxTokens, CancellationToken ct)
    {
        var cap = _maxTokensCap is int c ? Math.Min(c, maxTokens) : maxTokens;
        var body = JsonSerializer.Serialize(new
        {
            model = ModelName,
            messages = new object[] { new { role = "system", content = system ?? "" }, new { role = "user", content = user ?? "" } },
            max_tokens = cap,
            temperature = 0,
            stream = false,
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, _url) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        if (_key is not null) req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + _key);
        try
        {
            using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseContentRead, ct).ConfigureAwait(false);
            var text = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) throw new InvalidOperationException($"HTTP {(int)resp.StatusCode}: {Redact(Clip(text))}");
            return ParseContent(text);
        }
        catch (HttpRequestException e)
        {
            throw new InvalidOperationException("request failed: " + Redact(e.Message));
        }
    }

    /// <summary>choices[0].message.content of a chat-completions body. Throws InvalidOperationException when absent.</summary>
    public static string ParseContent(string body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body);
            var c = doc.RootElement.GetProperty("choices")[0].GetProperty("message").GetProperty("content");
            return c.ValueKind == JsonValueKind.String ? c.GetString() ?? "" : throw new InvalidOperationException("message.content is not a string");
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or IndexOutOfRangeException or ArgumentOutOfRangeException)
        {
            throw new InvalidOperationException("the response is not a chat completion: " + e.Message);
        }
    }

    private string Redact(string s) => _key is null ? s : s.Replace(_key, "***", StringComparison.Ordinal);
    private static string Clip(string s) => s.Length <= 200 ? s : s[..200] + "...";

    public void Dispose() { if (_ownsHttp) _http.Dispose(); }
}

/// <summary>A client driven by a function; used by the dry run and by tests.</summary>
public sealed class ScriptedChatClient(string modelName, Func<string, string, CancellationToken, Task<string>> script) : IChatClient
{
    public string ModelName { get; } = modelName;
    public Task<string> CompleteAsync(string system, string user, int maxTokens, CancellationToken ct) => script(system, user, ct);
}
