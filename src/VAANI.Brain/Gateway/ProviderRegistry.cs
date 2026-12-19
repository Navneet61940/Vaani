// Provider registry with the per-provider switch (PLAN_2026-12-12 section 9 rule 1: data goes to an external provider only
// when the owner switched that provider ON; default OFF). Local providers are ON by default but must be loopback.
// Legacy contrast: src/VAANI.Connectors/CloudApiProviderManager.cs lines 66-68 defaulted "enabled" to "has a key"; here a
// key alone never enables an external provider.
namespace VAANI.Brain.Gateway;

public sealed record ProviderStatus(string Id, BrainProviderKind Kind, Uri BaseUrl, bool Enabled, ProviderCapabilities Supports)
{
    public bool IsExternal => Kind != BrainProviderKind.Local;
}

public sealed class ProviderRegistry
{
    private sealed class Entry
    {
        public required IBrainProvider Provider { get; init; }
        public bool Enabled { get; set; }
        public bool PrivateAllowed { get; set; }
    }

    private readonly object _gate = new();
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<string> _order = new();

    /// <summary>Registers a provider. External providers start DISABLED (call <see cref="SetEnabled"/> after the owner
    /// switches them on); local providers start enabled. A local provider whose endpoint is not loopback is refused
    /// with <see cref="GatewayErrorCode.NotLoopback"/> and is not registered. Returns null on success.</summary>
    public GatewayError? Register(IBrainProvider provider)
    {
        ArgumentNullException.ThrowIfNull(provider);
        if (string.IsNullOrWhiteSpace(provider.Id)) throw new ArgumentException("Provider id is required.", nameof(provider));

        if (provider.Kind == BrainProviderKind.Local)
        {
            var reason = LoopbackEndpoint.Check(provider.BaseUrl);
            if (reason is not null)
                return new GatewayError(GatewayErrorCode.NotLoopback,
                    $"Local provider '{provider.Id}' refused: {reason}.", provider.Id);
        }

        lock (_gate)
        {
            if (_entries.ContainsKey(provider.Id))
                throw new InvalidOperationException($"Provider '{provider.Id}' is already registered.");
            _entries[provider.Id] = new Entry { Provider = provider, Enabled = provider.Kind == BrainProviderKind.Local };
            _order.Add(provider.Id);
        }
        return null;
    }

    /// <summary>Owner switch. Returns <see cref="GatewayErrorCode.NoProvider"/> for an unknown id, else null.</summary>
    public GatewayError? SetEnabled(string providerId, bool enabled)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(providerId, out var e))
                return new GatewayError(GatewayErrorCode.NoProvider, $"Provider '{providerId}' is not registered.", providerId);
            e.Enabled = enabled;
            return null;
        }
    }

    /// <summary>Lets a Private request reach this NON-local provider (the owner's explicit switch, e.g. "use cloud brain as Vaani's brain").
    /// Only an https provider can be allowed (a plain http outside host is refused); a local provider needs no switch. Default for every provider: not allowed.</summary>
    public GatewayError? SetPrivateAllowed(string providerId, bool allowed)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(providerId, out var e))
                return new GatewayError(GatewayErrorCode.NoProvider, $"Provider '{providerId}' is not registered.", providerId);
            if (allowed && e.Provider.Kind != BrainProviderKind.Local && !string.Equals(e.Provider.BaseUrl.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
                return new GatewayError(GatewayErrorCode.PrivacyBlocked, $"Provider '{providerId}' is not https; Private requests stay off it.", providerId);
            e.PrivateAllowed = allowed;
            return null;
        }
    }

    public bool IsPrivateAllowed(string providerId)
    {
        lock (_gate) return _entries.TryGetValue(providerId, out var e) && e.PrivateAllowed;
    }

    public bool IsRegistered(string providerId)
    {
        lock (_gate) return _entries.ContainsKey(providerId);
    }

    public bool IsEnabled(string providerId)
    {
        lock (_gate) return _entries.TryGetValue(providerId, out var e) && e.Enabled;
    }

    public bool TryGet(string providerId, out IBrainProvider? provider, out bool enabled)
    {
        lock (_gate)
        {
            if (_entries.TryGetValue(providerId, out var e))
            {
                provider = e.Provider;
                enabled = e.Enabled;
                return true;
            }
        }
        provider = null;
        enabled = false;
        return false;
    }

    public IReadOnlyList<ProviderStatus> List()
    {
        lock (_gate)
        {
            return _order.Select(id => _entries[id])
                .Select(e => new ProviderStatus(e.Provider.Id, e.Provider.Kind, e.Provider.BaseUrl, e.Enabled, e.Provider.Supports))
                .ToList();
        }
    }
}
