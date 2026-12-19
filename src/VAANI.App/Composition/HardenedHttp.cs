// HTTP clients created by the host: no automatic redirects (a server can never bounce a request or its key to another host),
// no cookies. Callers that need a redirect follow it themselves and re-validate the new destination.
using System.Net.Http;

namespace VAANI.App.Composition;

public static class HardenedHttp
{
    public static HttpClient CreateClient() =>
        new(new SocketsHttpHandler { AllowAutoRedirect = false, UseCookies = false, PooledConnectionLifetime = TimeSpan.FromMinutes(5) });
}
