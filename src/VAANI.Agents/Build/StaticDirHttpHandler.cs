using System.Net;

namespace VAANI.Agents.Build;

/// <summary>
/// SEC-06: serves a generated site's directory to an <see cref="HttpClient"/> entirely in-process. No socket is
/// opened, so no other process can connect during the self test. Confined to the root directory (traversal = 404),
/// GET/HEAD only. Replaces the former hand-rolled loopback TcpListener server.
/// </summary>
public sealed class StaticDirHttpHandler : HttpMessageHandler
{
    private readonly string _root;

    public StaticDirHttpHandler(string rootDirectory)
    {
        _root = Path.GetFullPath(rootDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (request.Method != HttpMethod.Get && request.Method != HttpMethod.Head)
            return new HttpResponseMessage(HttpStatusCode.MethodNotAllowed) { RequestMessage = request };

        var rel = Uri.UnescapeDataString(request.RequestUri?.AbsolutePath ?? "/").TrimStart('/');
        if (string.IsNullOrWhiteSpace(rel)) rel = "index.html";

        string target;
        try { target = Path.GetFullPath(Path.Combine(_root, rel)); }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        { return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request }; }

        if (!target.StartsWith(_root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !File.Exists(target))
            return new HttpResponseMessage(HttpStatusCode.NotFound) { RequestMessage = request };

        var bytes = await File.ReadAllBytesAsync(target, cancellationToken).ConfigureAwait(false);
        var contentType = Path.GetExtension(target).ToLowerInvariant() switch
        {
            ".html" => "text/html",
            ".css" => "text/css",
            ".js" or ".mjs" => "application/javascript",
            ".json" => "application/json",
            _ => "application/octet-stream"
        };
        var resp = new HttpResponseMessage(HttpStatusCode.OK) { RequestMessage = request };
        resp.Content = request.Method == HttpMethod.Head ? new ByteArrayContent(Array.Empty<byte>()) : new ByteArrayContent(bytes);
        resp.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType) { CharSet = contentType.StartsWith("text/") || contentType.EndsWith("javascript") || contentType.EndsWith("json") ? "utf-8" : null };
        return resp;
    }
}
