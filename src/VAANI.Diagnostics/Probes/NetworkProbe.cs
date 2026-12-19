// network.json: the way from this PC to the cloud brain hosts (OpenRouter, Gemini, Claude, OpenAI by default): DNS, TCP, TLS (protocol / certificate),
// and the system proxy. Nothing is sent over these connections (the TLS check only completes the handshake): no key, no header, no request body.
using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;

namespace VAANI.Diagnostics.Probes;

public sealed class NetworkProbe : ProbeBase
{
    /// <summary>The hosts of the cloud brain providers (public API endpoints).</summary>
    public static readonly string[] DefaultHosts = { "openrouter.ai", "generativelanguage.googleapis.com", "api.anthropic.com", "api.openai.com" };
    public override string Name => "network";

    private readonly Func<IReadOnlyList<string>?> _hosts;
    private readonly TimeSpan _stepTimeout;

    /// <param name="hosts">The host names to check (https, port 443); null / empty = <see cref="DefaultHosts"/>.</param>
    public NetworkProbe(Func<IReadOnlyList<string>?>? hosts = null, TimeSpan? stepTimeout = null)
    {
        _hosts = hosts ?? (() => null);
        _stepTimeout = stepTimeout ?? TimeSpan.FromSeconds(8);
    }

    protected override async Task<ProbeOutcome> CollectAsync(ProbeContext context, CancellationToken ct)
    {
        var health = new List<HealthItem>();
        var list = _hosts();
        var hosts = (list is { Count: > 0 } ? list : DefaultHosts).Where(h => !string.IsNullOrWhiteSpace(h)).Select(h => h.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var root = new JsonObject();
        var perHost = new JsonArray();
        int dnsOk = 0, tlsOk = 0, tlsWarn = 0;
        var dnsDetail = new List<string>(); var tlsDetail = new List<string>();
        foreach (var host in hosts)
        {
            ct.ThrowIfCancellationRequested();
            var o = new JsonObject { ["host"] = host };
            var dns = await DnsStep(host, o, ct).ConfigureAwait(false);
            if (dns.Ok) dnsOk++;
            dnsDetail.Add(dns.Detail);
            if (dns.Ok && await TcpStep(host, o, ct).ConfigureAwait(false))
            {
                var tls = await TlsStep(host, o, ct).ConfigureAwait(false);
                if (tls.Status == HealthStatus.Green) tlsOk++; else if (tls.Status == HealthStatus.Amber) { tlsOk++; tlsWarn++; }
                tlsDetail.Add(tls.Detail);
            }
            else tlsDetail.Add(host + ": not reached");
            perHost.Add(o);
        }
        root["hosts"] = perHost;
        health.Add(dnsOk == hosts.Count
            ? new HealthItem("dns", HealthStatus.Green, "health.dns.title", string.Join("; ", dnsDetail))
            : new HealthItem("dns", dnsOk == 0 ? HealthStatus.Red : HealthStatus.Amber, "health.dns.title", string.Join("; ", dnsDetail), "health.dns.fix"));
        health.Add(tlsOk == hosts.Count && tlsWarn == 0
            ? new HealthItem("tls", HealthStatus.Green, "health.tls.title", string.Join("; ", tlsDetail))
            : new HealthItem("tls", tlsOk == 0 ? HealthStatus.Red : HealthStatus.Amber, "health.tls.title", string.Join("; ", tlsDetail), "health.tls.fix"));
        root["proxy"] = Proxy(health, new Uri("https://" + (hosts.Count > 0 ? hosts[0] : DefaultHosts[0])));
        return new ProbeOutcome(root, health);
    }

    // ------------------------------------------------------------------ steps

    private async Task<(bool Ok, string Detail)> DnsStep(string host, JsonObject root, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var addrs = await Dns.GetHostAddressesAsync(host, ct).WaitAsync(_stepTimeout, ct).ConfigureAwait(false);
            root["dns"] = new JsonObject { ["ok"] = addrs.Length > 0, ["ms"] = sw.ElapsedMilliseconds, ["addresses"] = addrs.Length };
            return (addrs.Length > 0, addrs.Length > 0 ? $"{host} resolves in {sw.ElapsedMilliseconds} ms" : host + " has no address");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            root["dns"] = new JsonObject { ["ok"] = false, ["ms"] = sw.ElapsedMilliseconds, ["error"] = Describe(e) };
            return (false, "cannot resolve " + host + ": " + Describe(e));
        }
    }

    private async Task<bool> TcpStep(string host, JsonObject root, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var c = new TcpClient();
            await c.ConnectAsync(host, 443, ct).AsTask().WaitAsync(_stepTimeout, ct).ConfigureAwait(false);
            root["tcp"] = new JsonObject { ["ok"] = true, ["port"] = 443, ["ms"] = sw.ElapsedMilliseconds };
            return true;
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            root["tcp"] = new JsonObject { ["ok"] = false, ["port"] = 443, ["ms"] = sw.ElapsedMilliseconds, ["error"] = Describe(e) };
            return false;
        }
    }

    private async Task<(HealthStatus Status, string Detail)> TlsStep(string host, JsonObject root, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var c = new TcpClient();
            await c.ConnectAsync(host, 443, ct).AsTask().WaitAsync(_stepTimeout, ct).ConfigureAwait(false);
            X509Certificate2? cert = null; SslPolicyErrors errors = SslPolicyErrors.None;
            await using var ssl = new SslStream(c.GetStream(), false, (_, certificate, _, e) =>
            {
                if (certificate is not null) cert = new X509Certificate2(certificate);
                errors = e; return true;   // measurement only: nothing is sent on this connection
            });
            await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions { TargetHost = host }, ct).WaitAsync(_stepTimeout, ct).ConfigureAwait(false);
            var daysLeft = cert is null ? (double?)null : (cert.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
            root["tls"] = new JsonObject
            {
                ["ok"] = errors == SslPolicyErrors.None, ["ms"] = sw.ElapsedMilliseconds, ["protocol"] = ssl.SslProtocol.ToString(),
                ["policy_errors"] = errors.ToString(),
                ["cert_issuer"] = cert?.Issuer,
                ["cert_not_after_utc"] = cert?.NotAfter.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'"),
                ["cert_days_left"] = daysLeft is null ? null : Math.Round(daysLeft.Value, 1),
            };
            cert?.Dispose();
            if (errors != SslPolicyErrors.None) return (HealthStatus.Red, $"{host}: certificate problem ({errors})");
            if (daysLeft is < 7) return (HealthStatus.Amber, $"{host}: certificate expires soon");
            return (HealthStatus.Green, $"{host}: {ssl.SslProtocol}");
        }
        catch (Exception e) when (e is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            root["tls"] = new JsonObject { ["ok"] = false, ["ms"] = sw.ElapsedMilliseconds, ["error"] = Describe(e) };
            return (HealthStatus.Red, host + ": TLS handshake failed: " + Describe(e));
        }
    }

    private static JsonObject Proxy(List<HealthItem> health, Uri? target)
    {
        var o = new JsonObject();
        try
        {
            var env = new JsonArray();
            foreach (var n in new[] { "HTTP_PROXY", "HTTPS_PROXY", "ALL_PROXY", "NO_PROXY" })
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable(n))) env.Add(n);
            o["env_variables_set"] = env;     // names only, never the values
            var proxy = WebRequest.GetSystemWebProxy();
            var probe = target ?? new Uri("https://" + DefaultHosts[0]);
            var used = !proxy.IsBypassed(probe) ? proxy.GetProxy(probe) : null;
            if (used is not null && used != probe)
            {
                o["system_proxy"] = used.Host + ":" + used.Port;     // host and port only: never user info
                health.Add(new HealthItem("proxy", HealthStatus.Amber, "health.proxy.title", "traffic to the cloud brain hosts goes through the proxy " + used.Host + ":" + used.Port, "health.proxy.fix"));
            }
            else
            {
                o["system_proxy"] = null;
                health.Add(new HealthItem("proxy", HealthStatus.Green, "health.proxy.title", "no proxy for the cloud brain hosts" + (env.Count > 0 ? " (proxy environment variables are set: " + string.Join(", ", env.Select(x => x!.ToString())) + ")" : "")));
            }
        }
        catch (Exception e)
        {
            o["error"] = e.GetType().Name;
            health.Add(new HealthItem("proxy", HealthStatus.Amber, "health.proxy.title", "the proxy settings could not be read (" + e.GetType().Name + ")", "health.proxy.fix"));
        }
        return o;
    }

    private static string Describe(Exception e)
    {
        var inner = e is AggregateException a && a.InnerException is not null ? a.InnerException : e;
        var sock = inner as SocketException ?? inner.InnerException as SocketException;
        var s = inner.GetType().Name + (sock is null ? "" : " (" + sock.SocketErrorCode + ")") + ": " + LogRedaction.Apply(inner.Message);
        return s.Length > 300 ? s[..300] : s;
    }
}
