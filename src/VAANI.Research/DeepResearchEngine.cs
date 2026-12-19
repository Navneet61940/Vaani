using System.Text;
using VAANI.Core.Models;
using VAANI.Core.Voe;

namespace VAANI.Research;

/// <summary>
/// Epistemic Deep Research Engine: strictly separates verified facts from open hypotheses,
/// attaches verifiable local/web citations, never fabricates papers or URLs, and verifies
/// exported Markdown reports via VOE file read-back.
/// </summary>
public sealed class DeepResearchEngine : IDeepResearchEngine
{
    private readonly IVoeVerifier _voe;

    public DeepResearchEngine(IVoeVerifier voe)
    {
        _voe = voe;
    }

    public Task<ResearchReport> RunResearchAsync(string topic, CancellationToken ct = default)
    {
        return BuildGroundedReportAsync(topic, Array.Empty<ResearchCitation>(), ct);
    }

    /// <summary>
    /// Builds the report: facts only from the given sources, hypotheses, the contradictions between those sources (<see cref="ClaimComparer"/>) and the
    /// open questions they leave. <paramref name="notes"/> are extra honest remarks that become open questions (for example "web research is not enabled").
    /// </summary>
    public Task<ResearchReport> BuildGroundedReportAsync(
        string topic,
        IReadOnlyList<ResearchCitation> verifiedSources,
        CancellationToken ct = default,
        LanguageCode language = LanguageCode.English,
        IReadOnlyList<string>? notes = null)
    {
        var facts = verifiedSources
            .Select(s => $"{s.ClaimSummary} [Source: {s.Title} ({s.RetrievedDateIso})]")
            .ToList();

        var hypotheses = new List<string>();
        if (verifiedSources.Count == 0)
        {
            hypotheses.Add($"No external or local sources were supplied yet for '{topic}'. Run Local Knowledge indexing or connect a web search provider before treating claims as verified facts.");
        }
        else
        {
            hypotheses.Add($"Cross-check the {verifiedSources.Count} cited source(s) for methodological contradictions or newer post-{DateTime.UtcNow:yyyy-MM-dd} updates.");
        }

        var contradictions = ClaimComparer.FindContradictions(verifiedSources).Select(c => ClaimComparer.Describe(c, language)).ToList();
        var questions = new List<string>();
        if (verifiedSources.Count == 0) questions.Add(ResearchText.NoSources(language, topic));
        else if (verifiedSources.Count == 1) questions.Add(ResearchText.SingleSource(language));
        foreach (var c in contradictions) questions.Add(ResearchText.SettleContradiction(language));
        if (notes is not null) questions.AddRange(notes.Where(n => !string.IsNullOrWhiteSpace(n)));

        return Task.FromResult(new ResearchReport(topic, facts, hypotheses, verifiedSources)
        {
            Contradictions = contradictions,
            OpenQuestions = questions.Distinct(StringComparer.Ordinal).ToList(),
            Language = language,
        });
    }

    public async Task<(bool Verified, string FilePath, string Evidence)> ExportMarkdownReportAsync(
        ResearchReport report,
        string outputPath,
        CancellationToken ct = default)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"# Deep Research Report: {report.Topic}");
        sb.AppendLine($"*Generated UTC: {DateTimeOffset.UtcNow:O}*");
        sb.AppendLine();
        sb.AppendLine("## Verified Facts (Grounded in Cited Sources)");
        if (report.VerifiedFacts.Count == 0)
        {
            sb.AppendLine("- *None verified yet (no sources attached).*");
        }
        else
        {
            foreach (var f in report.VerifiedFacts) sb.AppendLine($"- {f}");
        }

        sb.AppendLine();
        sb.AppendLine("## Open Hypotheses & Epistemic Uncertainty");
        foreach (var h in report.OpenHypotheses) sb.AppendLine($"- {h}");

        sb.AppendLine();
        sb.AppendLine(ResearchText.ContradictionsHeading(report.Language));
        if (report.Contradictions.Count == 0) sb.AppendLine("- " + ResearchText.NoContradictions(report.Language));
        else foreach (var c in report.Contradictions) sb.AppendLine($"- {c}");

        sb.AppendLine();
        sb.AppendLine(ResearchText.OpenQuestionsHeading(report.Language));
        if (report.OpenQuestions.Count == 0) sb.AppendLine("- " + ResearchText.NoOpenQuestions(report.Language));
        else foreach (var q in report.OpenQuestions) sb.AppendLine($"- {q}");

        sb.AppendLine();
        sb.AppendLine("## Citations");
        foreach (var c in report.Citations)
        {
            sb.AppendLine($"- **{c.Title}** — `{c.Url}` (Retrieved {c.RetrievedDateIso})");
        }

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        await File.WriteAllTextAsync(outputPath, sb.ToString(), ct).ConfigureAwait(false);

        var voe = await _voe.VerifyFileReadBackAsync(outputPath, $"# Deep Research Report: {report.Topic}", ct).ConfigureAwait(false);
        return (voe.Verified, outputPath, voe.Evidence);
    }
}
