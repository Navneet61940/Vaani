// Ported from the earlier prototype's IpcDispatcher.cs
//   providers.health     lines 299-302  (ModelRouterService.CheckAllHealthAsync)
//   providers.benchmark  lines 1467-1485 (ModelRegistry.BenchmarkProviderAsync on the first provider)
// Legacy kept: benchmark defaults to the first configured provider. Improvements: optional provider name,
// typed errors for no providers / unknown provider / a provider that throws, and a failed benchmark is
// reported as an error that still carries the measured BenchmarkResult.
using VAANI.AI;
using VAANI.Connectors;

namespace VAANI.App.Core;

public sealed class ProvidersService
{
    private readonly IReadOnlyList<IRuntimeProvider> _providers;
    private readonly ModelRegistry _registry;

    public ProvidersService(IEnumerable<IRuntimeProvider> providers, ModelRegistry? registry = null)
    {
        _providers = (providers ?? throw new ArgumentNullException(nameof(providers))).ToList();
        _registry = registry ?? new ModelRegistry();
    }

    public async Task<A1bOutcome<IReadOnlyList<ProviderHealthStatus>>> HealthAsync(CancellationToken ct = default)
    {
        if (_providers.Count == 0)
            return A1bOutcome<IReadOnlyList<ProviderHealthStatus>>.Fail(A1bError.NoProviders, "No AI provider is configured.");
        try
        {
            var health = await new ModelRouterService(_providers).CheckAllHealthAsync(ct).ConfigureAwait(false);
            return A1bOutcome<IReadOnlyList<ProviderHealthStatus>>.Ok(health);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return A1bOutcome<IReadOnlyList<ProviderHealthStatus>>.Fail(A1bError.ProviderFailed, "Provider health check failed: " + ex.Message);
        }
    }

    public async Task<A1bOutcome<BenchmarkResult>> BenchmarkAsync(string? providerName = null, CancellationToken ct = default)
    {
        if (_providers.Count == 0)
            return A1bOutcome<BenchmarkResult>.Fail(A1bError.NoProviders, "No AI provider is configured.");

        var provider = string.IsNullOrWhiteSpace(providerName)
            ? _providers[0]
            : _providers.FirstOrDefault(p => string.Equals(p.Name, providerName.Trim(), StringComparison.OrdinalIgnoreCase));
        if (provider is null)
            return A1bOutcome<BenchmarkResult>.Fail(A1bError.ProviderNotFound, $"No provider named '{providerName}'.");

        try
        {
            var bench = await _registry.BenchmarkProviderAsync(provider, ct).ConfigureAwait(false);
            return bench.Succeeded
                ? A1bOutcome<BenchmarkResult>.Ok(bench)
                : A1bOutcome<BenchmarkResult>.Fail(A1bError.ProviderFailed, "Benchmark failed: " + bench.Error, bench);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return A1bOutcome<BenchmarkResult>.Fail(A1bError.ProviderFailed, $"Benchmark failed on '{provider.Name}': {ex.Message}");
        }
    }
}
