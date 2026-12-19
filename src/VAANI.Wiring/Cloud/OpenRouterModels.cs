// FX 2026-12-14 (owner: "test with OpenRouter key ... able to select model too"). The OpenRouter MODEL PICKER behind Settings > Brain & internet:
//   - the public model list https://openrouter.ai/api/v1/models (no key needed) read asynchronously, cached in the person's profile for 24 h;
//     offline = the last cache, else a short built-in list of recommended ids (marked "offline list", prices unknown - never invented);
//   - search, filters (free / cheap / long context / JSON output / tools), sort by price or name, a "Recommended for Vaani" badge;
//   - the model id check used by Settings and by Vaani's own settings_set (an id from the cached list, or the id pattern vendor/model[:tag]);
//   - "Test this model": ONE tiny request through the app's own provider code (OpenAiCompatibleProvider with the OpenRouter wire), latency + OK or a
//     plain error; the key comes from the DPAPI secret store at the wire and is never read, shown or logged here.
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;

namespace VAANI.Wiring;

/// <summary>One model of the OpenRouter list. Prices are US dollars per 1 million tokens (null = unknown, e.g. the offline list).</summary>
public sealed record OpenRouterModel(string Id, string Name, decimal? PromptPerMillion, decimal? CompletionPerMillion, int? ContextLength,
    bool SupportsJson, bool SupportsTools, bool Recommended)
{
    public bool IsFree => Id.EndsWith(":free", StringComparison.OrdinalIgnoreCase) || (PromptPerMillion == 0m && CompletionPerMillion == 0m);
    /// <summary>Cheap = input at most $0.50 and output at most $1.50 per 1M tokens (free counts as cheap).</summary>
    public bool IsCheap => IsFree || (PromptPerMillion is { } p && CompletionPerMillion is { } c && p <= 0.5m && c <= 1.5m);
    public bool IsLongContext => ContextLength is >= 128_000;
    /// <summary>A reasoning ("thinking") model: the provider sends minimal reasoning for it (VAANI.Brain.Gateway.Http.OpenRouterModelOptions).</summary>
    public bool IsThinking => VAANI.Brain.Gateway.Http.OpenRouterModelOptions.IsKnownReasoning(Id);
}

public enum OpenRouterSort { Recommended, PriceLowFirst, Name }

/// <summary>Filters of the picker (all off = every model).</summary>
public sealed record OpenRouterFilter(string? Search = null, bool FreeOnly = false, bool CheapOnly = false, bool LongContext = false, bool Json = false, bool Tools = false,
    OpenRouterSort Sort = OpenRouterSort.Recommended);

/// <summary>Where the list came from.</summary>
public enum OpenRouterListSource { Live, Cache, Offline }

public sealed record OpenRouterModelList(IReadOnlyList<OpenRouterModel> Models, OpenRouterListSource Source, DateTimeOffset? FetchedAt, string? Problem = null);

/// <summary>The result of "Test this model": OK + latency, or a plain error (never the key, never the prompt).</summary>
public sealed record OpenRouterTestResult(bool Ok, long LatencyMs, string? Error, string Model);

public sealed class OpenRouterModels
{
    public const string ModelsUrl = "https://openrouter.ai/api/v1/models";
    public const string CacheFileName = "openrouter-models.json";
    public static readonly TimeSpan CacheLife = TimeSpan.FromHours(24);

    /// <summary>The default and first recommendation: measured by the tester (OR, 2026-12-14) on the real planner path through OpenRouter: 20 of 20 valid
    /// answers, median 2.3 s, $0.024 / $0.144 per 1M tokens.</summary>
    public const string DefaultModel = "qwen/qwen4-35b-a3b";

    /// <summary>The free model the owner asked for, measured by the tester through the planner path with minimal reasoning: 20/20 valid, median 1.8-1.9 s, $0.
    /// Free models carry an extra privacy note and need the person's explicit consent (CloudBrainRoute.FreeConsentKey).</summary>
    public const string FreeModel = "meta/muse-ember-1.1:free";

    /// <summary>The "Recommended for Vaani" shortlist (first = default). Measured ones first; the rest are well-known, inexpensive instruction models.
    /// Other free-tier models are NOT recommended (the tester got HTTP 429 on them).</summary>
    public static readonly IReadOnlyList<string> RecommendedIds = new[]
    {
        DefaultModel, FreeModel, "qwen/qwen3-30b-a3b-instruct-2507", "openai/gpt-4o-mini", "google/gemini-2.0-flash-001", "anthropic/claude-3.5-haiku",
        "meta-llama/llama-3.3-70b-instruct", "deepseek/deepseek-chat",
    };

    /// <summary>vendor/model with an optional :tag (letters, digits, . _ - only). The check for an id that is not (yet) in the cached list.</summary>
    private static readonly Regex IdPattern = new(@"^[a-z0-9][a-z0-9._-]{0,63}/[a-z0-9][a-z0-9._-]{0,127}(:[a-z0-9._-]{1,32})?$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static bool LooksLikeModelId(string? id) => id is { Length: > 2 and <= 200 } && IdPattern.IsMatch(id.Trim());

    /// <summary>The canonical (trimmed, lower-case) id when it has the model-id shape, else null.</summary>
    public static string? NormalizeId(string? id)
    {
        var v = (id ?? "").Trim().Trim('"', '\'').Trim().ToLowerInvariant();
        return LooksLikeModelId(v) ? v : null;
    }

    private readonly IHttpTransport _transport;
    private readonly string? _cacheDir;
    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private OpenRouterModelList? _last;

    /// <param name="cacheDir">The profile folder for the 24 h cache (null = no cache file).</param>
    public OpenRouterModels(IHttpTransport transport, string? cacheDir, TimeProvider? time = null)
    {
        _transport = transport ?? throw new ArgumentNullException(nameof(transport));
        _cacheDir = cacheDir;
        _time = time ?? TimeProvider.System;
    }

    /// <summary>The list the last load produced (null = not loaded yet).</summary>
    public OpenRouterModelList? Current { get { lock (_gate) return _last; } }

    private string? CachePath => string.IsNullOrWhiteSpace(_cacheDir) ? null : Path.Combine(_cacheDir, CacheFileName);

    /// <summary>The model list: the cache when it is younger than 24 h (unless <paramref name="refresh"/>), else the live list (then cached), else the last
    /// cache however old, else the built-in recommended list. Never throws except for cancellation.</summary>
    public async Task<OpenRouterModelList> LoadAsync(bool refresh, CancellationToken ct)
    {
        var cached = ReadCache();
        if (!refresh && cached is { FetchedAt: { } at } && _time.GetUtcNow() - at < CacheLife) return Remember(cached);
        string? problem;
        try
        {
            var resp = await _transport.SendAsync(new HttpTransportRequest(HttpMethod.Get, new Uri(ModelsUrl), null) { Timeout = TimeSpan.FromSeconds(20) }, ct).ConfigureAwait(false);
            if (resp.IsSuccess && Parse(resp.Body) is { Count: > 0 } models)
            {
                var live = new OpenRouterModelList(models, OpenRouterListSource.Live, _time.GetUtcNow());
                WriteCache(resp.Body, live.FetchedAt!.Value);
                return Remember(live);
            }
            problem = resp.IsSuccess ? "the model list could not be read" : "openrouter.ai answered HTTP " + resp.StatusCode;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { problem = "openrouter.ai could not be reached (" + ex.GetType().Name + ")"; }
        if (cached is not null) return Remember(cached with { Problem = problem });
        return Remember(new OpenRouterModelList(OfflineList(), OpenRouterListSource.Offline, null, problem));
    }

    private OpenRouterModelList Remember(OpenRouterModelList l) { lock (_gate) _last = l; return l; }

    /// <summary>The built-in recommended ids (prices and context unknown: shown as such).</summary>
    public static IReadOnlyList<OpenRouterModel> OfflineList() =>
        RecommendedIds.Select(id => new OpenRouterModel(id, id, null, null, null, false, false, true)).ToList();

    private OpenRouterModelList? ReadCache()
    {
        try
        {
            if (CachePath is not { } p || !File.Exists(p)) return null;
            using var doc = JsonDocument.Parse(File.ReadAllText(p));
            var at = DateTimeOffset.Parse(doc.RootElement.GetProperty("fetched_at").GetString()!, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
            var models = Parse(doc.RootElement.GetProperty("body").GetString() ?? "");
            return models.Count == 0 ? null : new OpenRouterModelList(models, OpenRouterListSource.Cache, at);
        }
        catch (Exception) { return null; }   // a broken cache is ignored (the live list or the built-in list is used)
    }

    private void WriteCache(string body, DateTimeOffset at)
    {
        try
        {
            if (CachePath is not { } p) return;
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            var json = JsonSerializer.Serialize(new Dictionary<string, string> { ["fetched_at"] = at.ToString("o", CultureInfo.InvariantCulture), ["body"] = body });
            var tmp = p + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, p, overwrite: true);
        }
        catch (Exception) { /* the cache is a convenience only */ }
    }

    /// <summary>Reads the public list: data[] {id, name, pricing.prompt / completion (USD per token, strings), context_length, supported_parameters[]}.
    /// Entries without a plausible id are skipped. Never throws.</summary>
    public static IReadOnlyList<OpenRouterModel> Parse(string? body)
    {
        var list = new List<OpenRouterModel>();
        if (string.IsNullOrWhiteSpace(body)) return list;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return list;
            foreach (var m in data.EnumerateArray())
            {
                if (m.ValueKind != JsonValueKind.Object) continue;
                var id = Str(m, "id")?.Trim();
                if (id is null || !LooksLikeModelId(id)) continue;
                var name = Str(m, "name") ?? id;
                decimal? pin = null, pout = null;
                if (m.TryGetProperty("pricing", out var pr) && pr.ValueKind == JsonValueKind.Object)
                {
                    pin = PerMillion(Str(pr, "prompt"));
                    pout = PerMillion(Str(pr, "completion"));
                }
                int? ctx = m.TryGetProperty("context_length", out var cl) && cl.ValueKind == JsonValueKind.Number && cl.TryGetInt32(out var c) ? c : null;
                var parms = m.TryGetProperty("supported_parameters", out var sp) && sp.ValueKind == JsonValueKind.Array
                    ? sp.EnumerateArray().Where(e => e.ValueKind == JsonValueKind.String).Select(e => e.GetString() ?? "").ToHashSet(StringComparer.OrdinalIgnoreCase)
                    : new HashSet<string>();
                list.Add(new OpenRouterModel(id, name.Length > 120 ? name[..120] : name, pin, pout, ctx,
                    parms.Contains("response_format") || parms.Contains("structured_outputs"), parms.Contains("tools"),
                    RecommendedIds.Contains(id, StringComparer.OrdinalIgnoreCase)));
            }
        }
        catch (JsonException) { }
        return list;
    }

    /// <summary>"0.000000024" USD per token -> 0.024 per 1M tokens (null when it is not a number or negative, e.g. "-1" for dynamic pricing).</summary>
    public static decimal? PerMillion(string? perToken) =>
        decimal.TryParse(perToken, NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && d >= 0 ? Math.Round(d * 1_000_000m, 4) : null;

    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;

    /// <summary>The picker's rows for a filter: search over id and name (every word must match), the filters, then the sort.</summary>
    public static IReadOnlyList<OpenRouterModel> Filter(IEnumerable<OpenRouterModel> models, OpenRouterFilter f)
    {
        var words = (f.Search ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var q = models.Where(m => words.All(w => m.Id.Contains(w, StringComparison.OrdinalIgnoreCase) || m.Name.Contains(w, StringComparison.OrdinalIgnoreCase)));
        if (f.FreeOnly) q = q.Where(m => m.IsFree);
        if (f.CheapOnly) q = q.Where(m => m.IsCheap);
        if (f.LongContext) q = q.Where(m => m.IsLongContext);
        if (f.Json) q = q.Where(m => m.SupportsJson);
        if (f.Tools) q = q.Where(m => m.SupportsTools);
        q = f.Sort switch
        {
            OpenRouterSort.PriceLowFirst => q.OrderBy(m => m.PromptPerMillion is null ? 1 : 0).ThenBy(m => (m.PromptPerMillion ?? 0) + (m.CompletionPerMillion ?? 0)).ThenBy(m => m.Id, StringComparer.OrdinalIgnoreCase),
            OpenRouterSort.Name => q.OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
            _ => q.OrderBy(m => m.Recommended ? RecommendedRank(m.Id) : int.MaxValue).ThenBy(m => m.Name, StringComparer.OrdinalIgnoreCase),
        };
        return q.ToList();
    }

    private static int RecommendedRank(string id)
    {
        for (var i = 0; i < RecommendedIds.Count; i++) if (string.Equals(RecommendedIds[i], id, StringComparison.OrdinalIgnoreCase)) return i;
        return int.MaxValue;
    }

    /// <summary>The model-id check of Settings and of settings_set: an id of the cached list (case as listed), else an id of the right shape, else null.</summary>
    public string? Validate(string? id)
    {
        var v = (id ?? "").Trim().Trim('"', '\'').Trim();
        if (v.Length == 0 || v.Any(char.IsControl)) return null;
        var known = Current?.Models.FirstOrDefault(m => string.Equals(m.Id, v, StringComparison.OrdinalIgnoreCase));
        if (known is not null) return known.Id;
        return LooksLikeModelId(v.ToLowerInvariant()) ? v.ToLowerInvariant() : null;
    }

    /// <summary>"Test this model": ONE tiny request through the app's own OpenRouter provider (OpenAiCompatibleProvider, OpenRouter wire, key from
    /// <paramref name="secrets"/> at the wire). Privacy Normal: only the fixed word below is sent. Never throws except for cancellation.</summary>
    public static async Task<OpenRouterTestResult> TestAsync(string model, IHttpTransport transport, ISecretProvider secrets, string secretName, CancellationToken ct,
        TimeProvider? time = null)
    {
        var started = (time ?? TimeProvider.System).GetTimestamp();
        try
        {
            var cfg = new BrainProviderConfig("openrouter", BrainProviderKind.OpenAiCompatible, ProviderDefaults.OpenRouter, model)
            {
                SecretName = secretName, OpenRouterWire = true, Timeout = TimeSpan.FromSeconds(45), Supports = new ProviderCapabilities(Streaming: false),
            };
            var p = BrainProviderFactory.Create(cfg, transport, secrets, time);
            var r = await p.CompleteAsync(new GatewayRequest
            {
                RequestId = "openrouter-test-" + Guid.NewGuid().ToString("N"),
                System = "Reply with the single word OK.",
                Messages = new[] { new GatewayMessage(GatewayRole.User, "Test") },
                MaxTokens = 16,
                Privacy = GatewayPrivacy.Normal,
                Category = GatewayTaskCategory.Question,
            }, ct).ConfigureAwait(false);
            var ms = (long)(time ?? TimeProvider.System).GetElapsedTime(started).TotalMilliseconds;
            if (r.Success && !string.IsNullOrWhiteSpace(r.Text)) return new OpenRouterTestResult(true, ms, null, string.IsNullOrEmpty(r.Model) ? model : r.Model);
            if (r.Success) return new OpenRouterTestResult(false, ms, "the model answered with empty text", model);
            var why = r.Error?.Code switch
            {
                GatewayErrorCode.MissingKey => "no OpenRouter key is saved",
                GatewayErrorCode.Timeout => "no answer within 45 s",
                GatewayErrorCode.Http => "HTTP " + r.Error.HttpStatus + (r.Error.HttpStatus == 429 ? " (too many requests: free models are often busy)" : r.Error.HttpStatus is 401 or 403 ? " (the key was not accepted)" : r.Error.HttpStatus == 404 ? " (model not found)" : ""),
                GatewayErrorCode.Transport => "openrouter.ai could not be reached",
                _ => r.Error?.Code.ToString() ?? "failed",
            };
            return new OpenRouterTestResult(false, ms, why, model);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { return new OpenRouterTestResult(false, (long)(time ?? TimeProvider.System).GetElapsedTime(started).TotalMilliseconds, ex.GetType().Name, model); }
    }
}
