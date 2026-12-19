// Decorator over any IHttpTransport that writes ONE diagnostics line per request: gateway.http with the HOST only (no path, no query), the method,
// the status, time to first byte, total time and the error class. Never a body, never a header, never a secret. Exceptions are rethrown untouched.
using System.Diagnostics;
using VAANI.Diagnostics;

namespace VAANI.Brain.Gateway.Http;

public sealed class LoggingHttpTransport : IHttpTransport
{
    private readonly IHttpTransport _inner;

    public LoggingHttpTransport(IHttpTransport inner) => _inner = inner ?? throw new ArgumentNullException(nameof(inner));

    public async Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var r = await _inner.SendAsync(request, ct).ConfigureAwait(false);
            var ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
            Log(request, "send", r.StatusCode, ms, ms, null, r.Body?.Length ?? 0);
            return r;
        }
        catch (Exception e)
        {
            Log(request, "send", null, null, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, ErrorClass(e, ct), 0);
            throw;
        }
    }

    public async Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct)
    {
        var start = Stopwatch.GetTimestamp();
        try
        {
            var s = await _inner.OpenStreamAsync(request, ct).ConfigureAwait(false);
            var ms = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;   // headers received = time to first byte
            Log(request, "stream", s.StatusCode, ms, ms, null, s.ErrorBody?.Length ?? 0);
            return s;
        }
        catch (Exception e)
        {
            Log(request, "stream", null, null, (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds, ErrorClass(e, ct), 0);
            throw;
        }
    }

    private static void Log(HttpTransportRequest r, string kind, int? status, long? ttfbMs, long totalMs, string? errorClass, int bodyChars)
    {
        try
        {
            VaaniLog.Info("gateway.http", new
            {
                host = r.Url.Host, port = r.Url.Port, method = r.Method.Method, mode = kind, status, ttfb_ms = ttfbMs, total_ms = totalMs,
                error_class = errorClass, request_chars = r.JsonBody?.Length ?? 0, response_chars = bodyChars,
            });
        }
        catch (Exception) { /* logging never throws */ }
    }

    private static string ErrorClass(Exception e, CancellationToken ct) => e switch
    {
        OperationCanceledException when ct.IsCancellationRequested => "cancelled",
        OperationCanceledException => "timeout",
        TimeoutException => "timeout",
        HttpRequestException h when h.InnerException is System.Net.Sockets.SocketException s => "socket_" + s.SocketErrorCode,
        HttpRequestException => "http_request",
        System.Security.Authentication.AuthenticationException => "tls",
        _ => e.GetType().Name,
    };
}
