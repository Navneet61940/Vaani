// Composition of the 2026-12-14 Jarvis-contract pieces inside the runtime:
//   - the self brain: SelfBrainServer (VAANI.Native, lazily started llama-server) as the gateway provider "selfbrain" (Kind Local, loopback),
//     registered AFTER the cloud providers and LADDER-ONLY (never in the default brain route, so the 8k planner prompt never reaches the 2B);
//   - the self-brain call of the failure ladder (BrainLadder) through the gateway router (attempts logged like every brain call);
//   - a model delegate with the ladder's fallback for short helper calls that MUST be answered (the yes/no confirmation): the configured cloud brain first, then the
//     self brain with the same text and a JSON schema;
//   - the settings store of settings_set / settings_get (the real SettingsService);
//   - the internet rung (VAANI.Research DualBrowserResearchEngine: Wikipedia + arXiv search, then a page read of the top Wikipedia result, through
//     the SSRF-guarded client);
//   - the "selfbrain" health probe (files present, RAM, state) - a missing file is a typed health item, never a crash.
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.App.Core;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Brain.SelfBrain;
using VAANI.Diagnostics;
using VAANI.Diagnostics.Probes;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.SelfBrain;

public static class SelfBrainWiring
{
    /// <summary>The gateway definition of the self brain: Kind Local, loopback, ladder-only, on whenever the runtime has a server object.</summary>
    public static ProviderDefinition Definition(ISelfBrainEndpoint server, IHttpTransport? transport = null) =>
        new(SelfBrainNames.ProviderId, "Vaani self brain (local)", BrainProviderKind.Local, new Uri("http://127.0.0.1/"), SelfBrainNames.ModelLabel, null,
            new ProviderCapabilities(Streaming: true, MaxContextTokens: 8192))
        {
            // the self brain speaks to its own loopback server: the plain HttpClient transport of the gateway (no secrets are ever attached)
            Factory = ctx => new SelfBrainProvider(server, transport ?? ctx.Transport),
            Route = () => new ProviderRoute(Enabled: true, PrivateAllowed: false) { LadderOnly = true },
        };

    /// <summary>One self-brain call of the ladder through the gateway (order = GatewayState.LadderOrder). Throws <see cref="SelfBrainCallException"/>
    /// with a typed reason; a caller cancel is an OperationCanceledException.</summary>
    public static Func<SelfBrainRequest, CancellationToken, Task<string>> Call(Func<GatewayState?> state, ISelfBrainEndpoint server) => async (req, ct) =>
    {
        ArgumentNullException.ThrowIfNull(req);
        var pre = server.Preflight();
        if (pre is not null) throw new SelfBrainCallException(SelfBrainCallException.FromFault(pre.Kind), pre.Reason);
        var s = state();
        if (s is null || s.LadderOrder.Count == 0) throw new SelfBrainCallException(SelfBrainCallFailure.NotRunning, "the self brain is not registered in the gateway");
        var gw = new GatewayRequest
        {
            RequestId = "SelfBrain-" + Guid.NewGuid().ToString("N"),
            System = req.System ?? "",
            Messages = new[] { new GatewayMessage(GatewayRole.User, req.Prompt ?? "") },
            MaxTokens = req.MaxTokens > 0 ? req.MaxTokens : 220,
            Temperature = 0,
            Privacy = GatewayPrivacy.Private,
            Category = GatewayTaskCategory.Question,
            JsonSchema = req.JsonSchema,
        };
        GatewayResponse resp;
        using (VaaniLog.CurrentTurn?.Time(TurnStages.Planning))
            resp = await s.Router.CompleteAsync(gw, s.LadderOrder, ct).ConfigureAwait(false);
        if (resp.Success && !string.IsNullOrWhiteSpace(resp.Text)) return resp.Text;
        if (resp.Error?.Code == GatewayErrorCode.Cancelled || ct.IsCancellationRequested) throw new OperationCanceledException("cancelled", ct);
        var after = server.Preflight();
        if (after is not null) throw new SelfBrainCallException(SelfBrainCallException.FromFault(after.Kind), after.Reason);
        throw new SelfBrainCallException(resp.Error?.Code == GatewayErrorCode.Timeout ? SelfBrainCallFailure.Timeout : resp.Success ? SelfBrainCallFailure.Failed : SelfBrainCallFailure.NotRunning,
            resp.Error?.Message ?? "the self brain gave an empty answer");
    };

    /// <summary>One call of the generic small model (triage) straight to its own server, outside the gateway (the gateway routes the ONE screen-brain server). Typed failures like <see cref="Call"/>.</summary>
    public static Func<SelfBrainRequest, CancellationToken, Task<string>> TriageCall(ISelfBrainEndpoint server, IHttpTransport transport) => async (req, ct) =>
    {
        ArgumentNullException.ThrowIfNull(req);
        var pre = server.Preflight();
        if (pre is not null) throw new SelfBrainCallException(SelfBrainCallException.FromFault(pre.Kind), pre.Reason);
        var provider = new SelfBrainProvider(server, transport, TimeSpan.FromSeconds(20));
        var gw = new GatewayRequest
        {
            RequestId = "Triage-" + Guid.NewGuid().ToString("N"),
            System = req.System ?? "",
            Messages = new[] { new GatewayMessage(GatewayRole.User, req.Prompt ?? "") },
            MaxTokens = req.MaxTokens > 0 ? req.MaxTokens : 140,
            Temperature = 0,
            Privacy = GatewayPrivacy.Private,
            Category = GatewayTaskCategory.Question,
            JsonSchema = req.JsonSchema,
        };
        var resp = await provider.CompleteAsync(gw, ct).ConfigureAwait(false);
        if (resp.Success && !string.IsNullOrWhiteSpace(resp.Text)) return resp.Text;
        if (ct.IsCancellationRequested) throw new OperationCanceledException("cancelled", ct);
        throw new SelfBrainCallException(SelfBrainCallFailure.Failed, resp.Error?.Message ?? "the triage model gave an empty answer");
    };

    /// <summary>The JSON schema of the yes/no confirmation packet (ConfirmationResolver's contract), so the small brain answers it with the grammar.</summary>
    public const string ConfirmSchema = "{\"type\":\"object\",\"properties\":{\"answer\":{\"enum\":[\"confirm\",\"deny\",\"unrelated\"]},\"confidence\":{\"type\":\"number\"}},\"required\":[\"answer\",\"confidence\"],\"additionalProperties\":false}";

    /// <summary>A model delegate that must not dead-end: the primary (cloud route) first; when it cannot answer (not a caller cancel), the SAME request
    /// goes to the self brain with <paramref name="schema"/>. A failure of both throws the primary's error.</summary>
    public static Func<ModelRequest, CancellationToken, Task<string>> WithFallback(Func<ModelRequest, CancellationToken, Task<string>> primary,
        Func<SelfBrainRequest, CancellationToken, Task<string>>? selfBrain, string? schema) => async (req, ct) =>
    {
        try { return await primary(req, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception first) when (selfBrain is not null)
        {
            VaaniLog.Info("ladder.helper", new { step = "selfbrain", reason = first.GetType().Name });
            try { return await selfBrain(new SelfBrainRequest(req.System, req.Prompt, req.MaxTokens > 0 ? req.MaxTokens : 80, schema), ct).ConfigureAwait(false); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { throw first; }
        }
    };

    /// <summary>The web_search answer writer: asks a brain to answer ONLY from the sources (plain text), in the person's language, female first person.
    /// Null / a failure = the handler says the source's own text.</summary>
    public static Func<string, IReadOnlyList<WebSource>, VAANI.Core.Models.LanguageCode, CancellationToken, Task<string?>> Answerer(
        Func<ModelRequest, CancellationToken, Task<string>> model) => async (query, sources, lang, ct) =>
    {
        var sb = new System.Text.StringBuilder();
        foreach (var s in sources.Take(3)) sb.Append("Source: ").Append(ConversationText.Clip(s.Title, 80)).Append('\n').Append(ConversationText.Clip(s.Text, 700)).Append("\n\n");
        var langRule = lang switch
        {
            VAANI.Core.Models.LanguageCode.English => "English",
            VAANI.Core.Models.LanguageCode.Hindi => "Hindi in Devanagari",
            _ => "Hinglish (Hindi in Roman letters, never Devanagari)",
        };
        var system = "You are Vaani, a woman AI companion; speak about yourself in the female first person. Answer the question in 1-3 short sentences in "
            + langRule + ", using ONLY the sources below. If they do not answer it, say that the sources do not say it. Never add facts. Plain text only, no JSON.";
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(45));
        var text = await model(new ModelRequest(system, "Question: " + JsonSerializer.Serialize(ConversationText.Clip(query, 200)) + "\n\n" + sb, 200), cts.Token).ConfigureAwait(false);
        text = (text ?? "").Trim();
        return text.Length == 0 || text.StartsWith('{') ? null : text;
    };
}

/// <summary>Vaani's own settings over the real SettingsService. Support mode is switched in the process (SupportMode.Set) and stored as its
/// expiry; <paramref name="applied"/> runs after every write (the runtime applies the language now and refreshes its settings snapshots).</summary>
public sealed class SelfSettingsStore(SettingsService settings, Action<string, string>? applied = null, TimeProvider? time = null)
    : ISelfSettingsStore, ISelfSettingsLiveCheck
{
    /// <summary>FX 2026-12-14: tells whether a written value is in effect in the running app (null = no check: written = live).</summary>
    public Func<string, string, string?>? LiveCheck { get; init; }

    public string? NotLiveReason(string key, string stored) => LiveCheck?.Invoke(key, stored);

    public async Task<string?> ReadAsync(string key, CancellationToken ct)
    {
        var all = await settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return null;
        return all.Value!.TryGetValue(key, out var v) ? v ?? "" : "";
    }

    public async Task<string?> WriteAsync(string key, string value, CancellationToken ct)
    {
        string? error = null;
        if (key == SupportMode.SettingKey)
        {
            var now = (time ?? TimeProvider.System).GetUtcNow();
            DateTimeOffset? until = SelfSettings.OnOff(value) switch
            {
                true => now + SupportMode.MaxDuration,
                false => null,
                _ => DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out var d) ? d : null,
            };
            var effective = SupportMode.Set(until);
            var r = await settings.UpdateAsync(key, effective?.ToString("o", System.Globalization.CultureInfo.InvariantCulture) ?? "", ct).ConfigureAwait(false);
            if (!r.Ok) error = "the setting could not be saved";
        }
        else
        {
            var r = await settings.UpdateAsync(key, value, ct).ConfigureAwait(false);
            if (!r.Ok) error = "the setting could not be saved";
        }
        if (error is null)
        {
            try { applied?.Invoke(key, value); } catch (Exception) { /* applying is best effort; the value is saved */ }
        }
        return error;
    }
}

/// <summary>The internet rung over VAANI.Research: Wikipedia + arXiv search (DualBrowserResearchEngine.SearchAndResearchWebAsync), then a page read
/// of the top Wikipedia result (its summary page through FetchHeadlessAndIndexAsync, SSRF-guarded). Never throws except for cancellation.</summary>
public sealed class ResearchWebLookup(VAANI.Research.DualBrowserResearchEngine engine) : IWebLookup
{
    public async Task<WebLookupResult> LookupAsync(string query, CancellationToken ct)
    {
        try
        {
            var bundle = await engine.SearchAndResearchWebAsync(query, null, 4, ct).ConfigureAwait(false);
            if (bundle.Citations.Count == 0)
            {
                var unreachable = bundle.UncertainItems.Any(u => u.Contains("could not be reached", StringComparison.Ordinal) || u.Contains("no answer within", StringComparison.Ordinal)
                    || u.Contains("answered HTTP", StringComparison.Ordinal));
                return new WebLookupResult(unreachable ? WebLookupStatus.Failed : WebLookupStatus.NoResults, Array.Empty<WebSource>(), unreachable ? "sources unreachable" : "no results");
            }
            var sources = bundle.Citations.Select(c => new WebSource(c.Title, c.Url, c.ClaimSummary)).ToList();
            // page read: the top Wikipedia result's summary (plain text extract), when it can be read; otherwise the search snippet stays
            var wiki = sources.FindIndex(s => s.Url.StartsWith("https://en.wikipedia.org/wiki/", StringComparison.Ordinal));
            if (wiki >= 0)
            {
                var slug = sources[wiki].Url["https://en.wikipedia.org/wiki/".Length..];
                var page = await engine.FetchHeadlessAndIndexAsync("https://en.wikipedia.org/api/rest_v1/page/summary/" + slug, null, ct).ConfigureAwait(false);
                if (page.Succeeded && Extract(page.ExtractedText) is { Length: > 40 } extract)
                    sources[wiki] = sources[wiki] with { Text = extract };
                if (wiki > 0) { var top = sources[wiki]; sources.RemoveAt(wiki); sources.Insert(0, top); }
            }
            return new WebLookupResult(WebLookupStatus.Found, sources);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) { return new WebLookupResult(WebLookupStatus.Failed, Array.Empty<WebSource>(), e.GetType().Name); }
    }

    /// <summary>The "extract" of a Wikipedia summary JSON (the fetcher strips tags, so this reads the text it kept), or null.</summary>
    public static string? Extract(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        try
        {
            var a = text.IndexOf('{'); var b = text.LastIndexOf('}');
            if (a < 0 || b <= a) return null;
            var node = JsonNode.Parse(text[a..(b + 1)]);
            return node?["extract"]?.GetValue<string>()?.Trim();
        }
        catch (Exception) { return null; }
    }
}

/// <summary>Health item "selfbrain": are llama-server.exe and the model in place, is there RAM for it, what state is it in. Never starts it.</summary>
public sealed class SelfBrainHealthProbe(VAANI.Native.SelfBrain.SelfBrainServer server) : ProbeBase
{
    public override string Name => "selfbrain";

    protected override Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var pre = server.Preflight();
        var data = new JsonObject
        {
            ["state"] = server.State.ToString(),
            ["server_present"] = server.HasServerFile,
            ["model_present"] = server.HasModelFile,
            ["threads"] = server.Options.Threads,
            ["context"] = server.Options.ContextSize,
            ["crashes"] = server.Crashes,
            ["starts"] = server.Starts,
            ["fault"] = pre?.Kind.ToString(),
            ["load_ms"] = server.Endpoint?.LoadMs,
        };
        HealthItem item = pre switch
        {
            null => new("selfbrain", HealthStatus.Green, "health.selfbrain.title", "self brain ready to start (llama-server + " + SelfBrainNames.ModelFileName + "); state " + server.State),
            { Kind: SelfBrainFaultKind.FilesMissing } => new("selfbrain", HealthStatus.Amber, "health.selfbrain.title", pre.Reason, "health.selfbrain.fix_files"),
            { Kind: SelfBrainFaultKind.NotEnoughMemory } => new("selfbrain", HealthStatus.Amber, "health.selfbrain.title", pre.Reason, "health.selfbrain.fix_memory"),
            _ => new("selfbrain", HealthStatus.Amber, "health.selfbrain.title", pre.Kind + ": " + pre.Reason, "health.selfbrain.fix_restart"),
        };
        return Task.FromResult(new ProbeOutcome(data, new[] { item }));
    }
}
