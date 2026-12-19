// Wave 7 (EXD-19 / EXD-20 / EXD-10..12, AJSES-06/07): connects the web research engine (DualBrowserResearchEngine: Wikipedia + arXiv) to the runtime research
// path. It is OFF by default behind the setting "research.web.enabled" ("on" / "true" / "1" / "yes"); while it is off the research report says in words that
// nothing was searched on the internet. When on, every request goes through the SSRF-guarded client (SsrfGuard.CreateSafeClient: no redirects followed
// blindly, private / loopback / link-local addresses refused at connect time) with a size cap and per-source time limits.
using VAANI.App.Composition;
using VAANI.Research;
using VAANI.Storage;

namespace VAANI.Wiring;

public static class ResearchWebWiring
{
    /// <summary>The settings key (default: not set = off).</summary>
    public const string SettingKey = "research.web.enabled";

    /// <summary>A web search over the internet may take a little longer than the engine's default 3 s per source; each source still has its own limit.</summary>
    public static readonly TimeSpan SourceTimeout = TimeSpan.FromSeconds(10);

    public static bool IsOn(string? value) =>
        value is not null && (value.Trim().Equals("on", StringComparison.OrdinalIgnoreCase) || value.Trim().Equals("true", StringComparison.OrdinalIgnoreCase)
            || value.Trim() == "1" || value.Trim().Equals("yes", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Attaches the web source to <c>graph.Research</c>. <paramref name="clientFactory"/> is a test seam (a fake HttpClient); the default is the
    /// SSRF-guarded client. Nothing is created and nothing is sent until the setting is on.
    /// </summary>
    public static void Attach(ServiceGraph graph, Func<HttpClient>? clientFactory = null)
    {
        ArgumentNullException.ThrowIfNull(graph);
        graph.Research.AttachWeb(
            () => new WebResearchSource(
                new DualBrowserResearchEngine((clientFactory ?? (() => VAANI.Research.SsrfGuard.CreateSafeClient()))(), graph.Permissions, graph.Voe, graph.Audit, null, null, SourceTimeout),
                new KnowledgeLibraryService(graph.Database)),
            async ct =>
            {
                var all = await graph.Settings.GetAllAsync(ct).ConfigureAwait(false);
                return all.Ok && all.Value!.TryGetValue(SettingKey, out var v) && IsOn(v);
            });
    }
}
