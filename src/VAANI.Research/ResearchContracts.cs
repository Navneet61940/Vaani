using VAANI.Core.Models;

namespace VAANI.Research;

public sealed record ResearchCitation(string Title, string Url, string RetrievedDateIso, string ClaimSummary);

public sealed record ResearchReport(
    string Topic,
    IReadOnlyList<string> VerifiedFacts,
    IReadOnlyList<string> OpenHypotheses,
    IReadOnlyList<ResearchCitation> Citations)
{
    /// <summary>Wave 7 (EXD-20): where the sources disagree (see <see cref="ClaimComparer"/>); empty = none found by that limited check.</summary>
    public IReadOnlyList<string> Contradictions { get; init; } = Array.Empty<string>();
    /// <summary>Wave 7 (EXD-20): what the sources leave unanswered (single source, no sources, web search off or failed, a contradiction to settle).</summary>
    public IReadOnlyList<string> OpenQuestions { get; init; } = Array.Empty<string>();
    /// <summary>The language of the report's own sentences (headings of the new sections, contradiction and question texts).</summary>
    public LanguageCode Language { get; init; } = LanguageCode.English;
}

public interface IDeepResearchEngine
{
    Task<ResearchReport> RunResearchAsync(string topic, CancellationToken ct = default);
}

/// <summary>A source of web research results (Wikipedia + arXiv through the SSRF-guarded client). Null/absent = web research is not available.</summary>
public interface IWebResearchSource
{
    Task<CrossVerifiedResearchBundle> SearchAsync(string topic, int maxResults, CancellationToken ct);
}
