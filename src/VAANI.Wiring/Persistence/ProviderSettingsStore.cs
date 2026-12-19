// Persisted provider settings (W3-A wave-4 wiring list: the gateway registry is in-memory, so the owner's per-provider switches,
// prices per 1M tokens and the monthly cap are stored in the existing settings table via SettingsService and re-applied at start-up).
// Owner decisions enforced here, BEFORE anything is written:
//   - an external provider needs a secret name (keyless remote / OpenAI-compatible is rejected);
//   - an external provider with no price cannot be switched on while a monthly cap is set, and a cap cannot be set while an
//     enabled external provider has no price (the cap could not be enforced);
//   - a switched-on provider needs a model id.
// Keys: gateway.cap.monthly ; gateway.provider.<id>.{enabled|price_in|price_out|secret|model}. No secret VALUES are stored here (names only).
using System.Globalization;
using VAANI.App.Core;
using VAANI.Brain.Gateway;

namespace VAANI.Wiring.Persistence;

/// <summary>A provider the app knows about (fixed list supplied by the composition root).</summary>
public sealed record ProviderDefinition(string Id, string DisplayName, BrainProviderKind Kind, Uri BaseUrl, string? DefaultModel,
    string? DefaultSecretName, ProviderCapabilities Supports)
{
    public bool IsExternal => Kind != BrainProviderKind.Local;

    /// <summary>Optional hook: builds the provider itself (the self brain needs its own loopback class). Return null = not set up (nothing registered).
    /// When set, the gateway hub skips the model / key-name / price rules of the settings store for this provider and asks <see cref="Route"/> instead.</summary>
    public Func<ProviderBuildContext, IBrainProvider?>? Factory { get; init; }

    /// <summary>Evaluated at every gateway reload for a provider that has a <see cref="Factory"/>: is it on, may it receive Private requests, is it ladder-only.</summary>
    public Func<ProviderRoute>? Route { get; init; }

    /// <summary>The provider is the "Custom OpenAI-compatible endpoint": its base URL is stored (gateway.provider.custom.baseurl) instead of fixed. A URL on this PC
    /// (loopback) is a local brain without a key; any other host is an outside provider with a key.</summary>
    public bool CustomBaseUrl { get; init; }

    /// <summary>OpenAI-compatible: the name of the max-token field ("max_completion_tokens" for the current OpenAI models).</summary>
    public string MaxTokensField { get; init; } = "max_tokens";

    /// <summary>FX 2026-12-14: the provider speaks OpenRouter's wire (reasoning control, larger answer budget, attribution headers).</summary>
    public bool OpenRouterWire { get; init; }

    /// <summary>FX 2026-12-14: the per-model OpenRouter options (known / learned reasoning models, learned ones kept in the profile).</summary>
    public VAANI.Brain.Gateway.Http.OpenRouterModelOptions? ModelOptions { get; init; }
}

public sealed record ProviderBuildContext(ProviderDefinition Definition, ProviderSetting Setting, IHttpTransport Transport, ISecretProvider Secrets, TimeProvider Time);

/// <summary>Per-reload routing of a factory-built provider. <see cref="PrivateAllowed"/> = the owner's explicit switch (https providers only).</summary>
public sealed record ProviderRoute(bool Enabled, bool PrivateAllowed)
{
    /// <summary>2026-12-14: registered and switched on, but NOT in the default brain route (GatewayState.CloudOrder / LocalOrder): reachable only through
    /// GatewayState.LadderOrder (the self brain: the failure ladder sends it its own short prompt, never the 8k planner prompt).</summary>
    public bool LadderOnly { get; init; }
}

/// <summary>The effective (defaults + stored overrides) setting of one provider.</summary>
public sealed record ProviderSetting(string Id, bool Enabled, ProviderPrice? Price, string? SecretName, string? Model)
{
    /// <summary>Only for a provider with <see cref="ProviderDefinition.CustomBaseUrl"/>: the stored base URL (null = none yet).</summary>
    public string? BaseUrl { get; init; }
}

public sealed record GatewaySettings(IReadOnlyList<ProviderSetting> Providers, decimal? MonthlyCap)
{
    /// <summary>The person's preferred order of the outside brains (provider ids, first = tried first). Ids not listed follow in the product order.</summary>
    public IReadOnlyList<string> CloudOrder { get; init; } = Array.Empty<string>();

    public ProviderSetting? Find(string id) => Providers.FirstOrDefault(p => string.Equals(p.Id, id, StringComparison.OrdinalIgnoreCase));
}

/// <summary>Result of a settings write. <c>Error</c> is plain words, never a secret.</summary>
public sealed record SettingsWriteResult(bool Ok, string? Error)
{
    public static SettingsWriteResult Success { get; } = new(true, null);
    public static SettingsWriteResult Refused(string why) => new(false, why);
}

public sealed class ProviderSettingsStore
{
    public const string CapKey = "gateway.cap.monthly";
    /// <summary>Comma-separated provider ids: the order the outside brains are tried in (first working one answers, the next is the fallback).</summary>
    public const string OrderKey = "gateway.cloud.order";
    private readonly SettingsService _settings;
    private readonly IReadOnlyList<ProviderDefinition> _defs;
    private readonly SemaphoreSlim _writeGate = new(1, 1);

    public ProviderSettingsStore(SettingsService settings, IReadOnlyList<ProviderDefinition> definitions)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _defs = definitions ?? throw new ArgumentNullException(nameof(definitions));
    }

    public IReadOnlyList<ProviderDefinition> Definitions => _defs;

    private static string K(string id, string field) => $"gateway.provider.{id}.{field}";

    /// <summary>Reads the stored settings over the defaults. A storage failure is reported, never swallowed.</summary>
    public async Task<(GatewaySettings? Settings, string? Error)> LoadAsync(CancellationToken ct = default)
    {
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return (null, all.Error!.Message);
        return (Build(all.Value!), null);
    }

    private GatewaySettings Build(IReadOnlyDictionary<string, string> kv)
    {
        string? Get(string key) => kv.TryGetValue(key, out var v) && !string.IsNullOrWhiteSpace(v) ? v : null;
        var list = new List<ProviderSetting>();
        foreach (var d in _defs)
        {
            var enabled = Get(K(d.Id, "enabled")) is { } e ? bool.TryParse(e, out var b) && b : !d.IsExternal;
            ProviderPrice? price = null;
            if (Dec(Get(K(d.Id, "price_in"))) is { } pi && Dec(Get(K(d.Id, "price_out"))) is { } po) price = new ProviderPrice(pi, po);
            list.Add(new ProviderSetting(d.Id, enabled, price, Get(K(d.Id, "secret")) ?? d.DefaultSecretName, Get(K(d.Id, "model")) ?? d.DefaultModel)
            { BaseUrl = d.CustomBaseUrl ? Get(K(d.Id, "baseurl")) : null });
        }
        var order = (Get(OrderKey) ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(id => _defs.Any(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase))).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        return new GatewaySettings(list, Dec(Get(CapKey))) { CloudOrder = order };
    }

    private static decimal? Dec(string? s) =>
        s is not null && decimal.TryParse(s, NumberStyles.Number, CultureInfo.InvariantCulture, out var d) && d >= 0 ? d : null;

    /// <summary>Problems that would stop the settings from being enforced. Empty = consistent. Only ENABLED providers are checked.</summary>
    public IReadOnlyList<string> Validate(GatewaySettings s)
    {
        var problems = new List<string>();
        foreach (var d in _defs)
        {
            var p = s.Find(d.Id);
            if (p is null || !p.Enabled) continue;
            if (string.IsNullOrWhiteSpace(p.Model)) problems.Add($"{d.DisplayName}: no model is chosen.");
            if (d.CustomBaseUrl && ValidateBaseUrl(p.BaseUrl) is { } badUrl) problems.Add($"{d.DisplayName}: {badUrl}");
            if (d.IsExternal)
            {
                if (string.IsNullOrWhiteSpace(p.SecretName)) problems.Add($"{d.DisplayName}: an outside provider needs a key name (a provider without a key is not allowed).");
                if (s.MonthlyCap is not null && p.Price is null) problems.Add($"{d.DisplayName}: no price is set while a monthly cap is set, so the cap could not be enforced.");
            }
        }
        return problems;
    }

    public Task<SettingsWriteResult> SetEnabledAsync(string providerId, bool enabled, CancellationToken ct = default) =>
        MutateAsync(providerId, (s, d) => With(s, d, p => p with { Enabled = enabled }), new[] { (Field: "enabled", Value: (string?)(enabled ? "true" : "false")) }, validateOnlyIf: enabled, ct);

    public Task<SettingsWriteResult> SetPriceAsync(string providerId, ProviderPrice? price, CancellationToken ct = default)
    {
        if (price is not null && (price.InputPerMillion < 0 || price.OutputPerMillion < 0))
            return Task.FromResult(SettingsWriteResult.Refused("A price cannot be negative."));
        var fields = price is null
            ? new[] { (Field: "price_in", Value: (string?)null), ("price_out", null) }
            : new[] { (Field: "price_in", Value: (string?)Inv(price.InputPerMillion)), ("price_out", Inv(price.OutputPerMillion)) };
        return MutateAsync(providerId, (s, d) => With(s, d, p => p with { Price = price }), fields, validateOnlyIf: true, ct);
    }

    public Task<SettingsWriteResult> SetSecretNameAsync(string providerId, string? secretName, CancellationToken ct = default)
    {
        var n = string.IsNullOrWhiteSpace(secretName) ? null : secretName.Trim();
        return MutateAsync(providerId, (s, d) => With(s, d, p => p with { SecretName = n ?? d.DefaultSecretName }),
            new[] { (Field: "secret", Value: n) }, validateOnlyIf: true, ct);
    }

    /// <summary>Why a custom base URL is not usable (null = fine): an absolute http(s) URL without user info, query or fragment.</summary>
    public static string? ValidateBaseUrl(string? url)
    {
        if (string.IsNullOrWhiteSpace(url)) return "no server address (base URL) is set.";
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var u) || (u.Scheme != Uri.UriSchemeHttp && u.Scheme != Uri.UriSchemeHttps)) return "the address must start with http:// or https://.";
        if (u.Scheme == Uri.UriSchemeHttp && !VAANI.Brain.Gateway.LoopbackEndpoint.IsLoopback(u)) return "an address off this PC must use https:// (a key must not travel in plain text).";
        if (!string.IsNullOrEmpty(u.UserInfo)) return "the address must not contain a user name or password (the key has its own box).";
        if (!string.IsNullOrEmpty(u.Query) || !string.IsNullOrEmpty(u.Fragment)) return "the address must not contain ? or # parts (the key goes in a header).";
        return null;
    }

    /// <summary>Stores the base URL of the custom endpoint (a trailing slash and a trailing /v1 are kept as typed; empty clears it).</summary>
    public async Task<SettingsWriteResult> SetBaseUrlAsync(string providerId, string? url, CancellationToken ct = default)
    {
        var def = _defs.FirstOrDefault(d => string.Equals(d.Id, providerId, StringComparison.OrdinalIgnoreCase));
        if (def is null) return SettingsWriteResult.Refused($"Unknown provider '{providerId}'.");
        if (!def.CustomBaseUrl) return SettingsWriteResult.Refused($"{def.DisplayName} has a fixed address.");
        var v = string.IsNullOrWhiteSpace(url) ? "" : url.Trim();
        if (v.Length > 0 && ValidateBaseUrl(v) is { } why) return SettingsWriteResult.Refused(def.DisplayName + ": " + why);
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try { return await WriteAsync(new[] { (Key: K(def.Id, "baseurl"), Value: v) }, ct).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    /// <summary>Stores the order of the outside brains (unknown ids are refused; ids left out follow in the product order).</summary>
    public async Task<SettingsWriteResult> SetCloudOrderAsync(IReadOnlyList<string> ids, CancellationToken ct = default)
    {
        var clean = new List<string>();
        foreach (var id in ids ?? Array.Empty<string>())
        {
            var d = _defs.FirstOrDefault(x => string.Equals(x.Id, id, StringComparison.OrdinalIgnoreCase));
            if (d is null) return SettingsWriteResult.Refused($"Unknown provider '{id}'.");
            if (!clean.Contains(d.Id, StringComparer.OrdinalIgnoreCase)) clean.Add(d.Id);
        }
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try { return await WriteAsync(new[] { (Key: OrderKey, Value: string.Join(",", clean)) }, ct).ConfigureAwait(false); }
        finally { _writeGate.Release(); }
    }

    public Task<SettingsWriteResult> SetModelAsync(string providerId, string? model, CancellationToken ct = default)
    {
        var m = string.IsNullOrWhiteSpace(model) ? null : model.Trim();
        return MutateAsync(providerId, (s, d) => With(s, d, p => p with { Model = m ?? d.DefaultModel }),
            new[] { (Field: "model", Value: m) }, validateOnlyIf: true, ct);
    }

    /// <summary>Sets (or clears with null) the monthly cap.</summary>
    public async Task<SettingsWriteResult> SetMonthlyCapAsync(decimal? cap, CancellationToken ct = default)
    {
        if (cap is < 0) return SettingsWriteResult.Refused("The cap cannot be negative.");
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (cur, err) = await LoadAsync(ct).ConfigureAwait(false);
            if (cur is null) return SettingsWriteResult.Refused("Settings could not be read: " + err);
            var next = cur with { MonthlyCap = cap };
            if (cap is not null && Validate(next).FirstOrDefault(x => x.Contains("cap could not be enforced", StringComparison.Ordinal)) is { } bad)
                return SettingsWriteResult.Refused(bad);
            return await WriteAsync(new[] { (Key: CapKey, Value: cap is null ? "" : Inv(cap.Value)) }, ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    private async Task<SettingsWriteResult> MutateAsync(string providerId, Func<GatewaySettings, ProviderDefinition, GatewaySettings> apply,
        (string Field, string? Value)[] fields, bool validateOnlyIf, CancellationToken ct)
    {
        var def = _defs.FirstOrDefault(d => string.Equals(d.Id, providerId, StringComparison.OrdinalIgnoreCase));
        if (def is null) return SettingsWriteResult.Refused($"Unknown provider '{providerId}'.");
        await _writeGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (cur, err) = await LoadAsync(ct).ConfigureAwait(false);
            if (cur is null) return SettingsWriteResult.Refused("Settings could not be read: " + err);
            var next = apply(cur, def);
            if (validateOnlyIf)
            {
                // only problems of the provider being changed block this write
                var mine = Validate(next).Where(p => p.StartsWith(def.DisplayName + ":", StringComparison.Ordinal)).ToList();
                if (mine.Count > 0) return SettingsWriteResult.Refused(mine[0]);
            }
            return await WriteAsync(fields.Select(f => (Key: K(def.Id, f.Field), Value: f.Value ?? "")).ToArray(), ct).ConfigureAwait(false);
        }
        finally { _writeGate.Release(); }
    }

    private async Task<SettingsWriteResult> WriteAsync((string Key, string Value)[] items, CancellationToken ct)
    {
        foreach (var (key, value) in items)
        {
            var r = await _settings.UpdateAsync(key, value, ct).ConfigureAwait(false);
            if (!r.Ok) return SettingsWriteResult.Refused("Settings could not be saved: " + r.Error!.Message);
        }
        return SettingsWriteResult.Success;
    }

    private static GatewaySettings With(GatewaySettings s, ProviderDefinition d, Func<ProviderSetting, ProviderSetting> f) =>
        s with { Providers = s.Providers.Select(p => string.Equals(p.Id, d.Id, StringComparison.OrdinalIgnoreCase) ? f(p) : p).ToList() };

    private static string Inv(decimal d) => d.ToString(CultureInfo.InvariantCulture);
}
