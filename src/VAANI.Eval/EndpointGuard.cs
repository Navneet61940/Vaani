// vaani-eval: endpoint rules (pure). Reuses VAANI.Brain.Gateway.LoopbackEndpoint for the loopback test.
using VAANI.Brain.Gateway;

namespace VAANI.Eval;

/// <summary>The result of checking an endpoint: Url is the chat-completions URL to call, Host is the only part that goes into a report.</summary>
public sealed record EndpointDecision(bool Allowed, Uri? ChatUrl, string Host, bool External, string? Refusal);

public static class EndpointGuard
{
    public const string ChatPath = "/v1/chat/completions";

    /// <summary>
    /// Refuses a non-loopback endpoint unless <paramref name="allowExternal"/>. Accepts a base URL (http://127.0.0.1:8080), a /v1 URL, or a
    /// full chat-completions URL. A URL with user info is always refused (it could carry a secret). Never throws; the refusal text has no URL path or query.
    /// </summary>
    public static EndpointDecision Check(string? endpoint, bool allowExternal)
    {
        if (string.IsNullOrWhiteSpace(endpoint) || !Uri.TryCreate(endpoint.Trim(), UriKind.Absolute, out var uri))
            return new EndpointDecision(false, null, "", false, "the endpoint is not an absolute URL");
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return new EndpointDecision(false, null, uri.Host, false, $"scheme '{uri.Scheme}' is not http/https");
        if (!string.IsNullOrEmpty(uri.UserInfo))
            return new EndpointDecision(false, null, uri.Host, false, "the endpoint carries user info (credentials in a URL are refused)");
        var loopback = LoopbackEndpoint.Check(uri) is null;
        if (!loopback && !allowExternal)
            return new EndpointDecision(false, null, uri.Host, true,
                $"host '{uri.Host}' is not loopback; the model would receive the sealed sentences from outside this machine. Pass --allow-external to do that on purpose");
        return new EndpointDecision(true, BuildChatUrl(uri), uri.Host, !loopback, null);
    }

    /// <summary>base / "/v1" / full path -> the chat-completions URL (query and fragment dropped).</summary>
    public static Uri BuildChatUrl(Uri uri)
    {
        var path = uri.AbsolutePath.TrimEnd('/');
        if (path.EndsWith("/chat/completions", StringComparison.OrdinalIgnoreCase)) { }
        else if (path.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) path += "/chat/completions";
        else path += ChatPath;
        return new UriBuilder(uri) { Path = path, Query = "", Fragment = "" }.Uri;
    }
}
