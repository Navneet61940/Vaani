using VAANI.Storage;

namespace VAANI.Research;

/// <summary>The web research source over <see cref="DualBrowserResearchEngine"/> (Wikipedia + arXiv through the SSRF-guarded client). Results are also indexed into the local knowledge library when one is given.</summary>
public sealed class WebResearchSource(DualBrowserResearchEngine engine, KnowledgeLibraryService? knowledge = null) : IWebResearchSource
{
    public Task<CrossVerifiedResearchBundle> SearchAsync(string topic, int maxResults, CancellationToken ct) =>
        engine.SearchAndResearchWebAsync(topic, knowledge, Math.Clamp(maxResults, 2, 10), ct);
}
