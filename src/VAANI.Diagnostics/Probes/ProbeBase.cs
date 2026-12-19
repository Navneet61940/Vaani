// Shared plumbing for probes: stopwatch, timeout, "a probe never throws" (a failure becomes an Error + a health item).
using System.Diagnostics;
using System.Text.Json.Nodes;

namespace VAANI.Diagnostics.Probes;

/// <summary>Optional: a probe that knows its zip entry names before it runs (the export dialog lists them).</summary>
public interface IDiagnosticProbeInfo
{
    IReadOnlyList<string> EntryNames { get; }
}

public abstract class ProbeBase : IDiagnosticProbe, IDiagnosticProbeInfo
{
    public abstract string Name { get; }
    /// <summary>Zip entry of the probe data, for example "system.json".</summary>
    public virtual string EntryName => Name + ".json";
    public virtual IReadOnlyList<string> EntryNames => new[] { EntryName };

    /// <summary>Collects the data. Blocking work is fine: the base runs it on the thread pool and honours the timeout.</summary>
    protected abstract Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct);

    public async Task<ProbeResult> RunAsync(ProbeContext context, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var timeout = context.Timeout > TimeSpan.Zero ? context.Timeout : TimeSpan.FromSeconds(20);
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(timeout);
            var outcome = await Task.Run(() => CollectAsync(context, cts.Token), cts.Token).WaitAsync(timeout, ct).ConfigureAwait(false);
            return new ProbeResult(EntryName, outcome.Data, outcome.Health, sw.ElapsedMilliseconds, outcome.Error);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return Failed(sw, "cancelled", "the probe was cancelled");
        }
        catch (TimeoutException)
        {
            return Failed(sw, "timeout", "the probe did not finish in " + (int)context.Timeout.TotalSeconds + " s");
        }
        catch (OperationCanceledException)
        {
            return Failed(sw, "timeout", "the probe did not finish in " + (int)context.Timeout.TotalSeconds + " s");
        }
        catch (Exception e)
        {
            return Failed(sw, e.GetType().Name, e.GetType().Name + ": " + LogRedaction.Apply(e.Message));
        }
    }

    private ProbeResult Failed(Stopwatch sw, string code, string message) =>
        new(EntryName, new JsonObject { ["probe"] = Name, ["error"] = code, ["message"] = message }, new[]
        {
            new HealthItem("probe_error", HealthStatus.Amber, "health.probe_error.title", "probe '" + Name + "': " + message, "health.probe_error.fix"),
        }, sw.ElapsedMilliseconds, message);
}

/// <summary>What a probe collected: the JSON for the zip, the health items, an optional error text.</summary>
public sealed record ProbeOutcome(JsonNode Data, IReadOnlyList<HealthItem> Health, string? Error = null);

internal static class Json
{
    public static JsonNode? Num(double v) => double.IsFinite(v) ? JsonValue.Create(Math.Round(v, 4)) : null;
    public static JsonObject Obj(params (string Key, object? Value)[] items)
    {
        var o = new JsonObject();
        foreach (var (k, v) in items) o[k] = v switch { null => null, JsonNode n => n, double d => Num(d), _ => System.Text.Json.JsonSerializer.SerializeToNode(v) };
        return o;
    }
}
