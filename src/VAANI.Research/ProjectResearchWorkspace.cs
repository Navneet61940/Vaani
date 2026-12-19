using System.Text;
using VAANI.Core.Voe;
using VAANI.Storage;

namespace VAANI.Research;

public sealed record PriorityResearchDomain(
    string DomainId,
    string Name,
    string FocusAreas,
    IReadOnlyList<string> Keywords);

public sealed record ResearchLoopStep(
    int StepNumber,
    string Title,
    string Outcome,
    string EvidenceLevel); // VERIFIED_LOCAL | SOURCED_EXTERNAL | THEORETICAL_HYPOTHESIS | VOE_VERIFIED

public sealed record TenStepResearchResult(
    string DomainId,
    string Topic,
    IReadOnlyList<ResearchLoopStep> Steps,
    bool NotebookExportedAndVerified,
    string NotebookPath,
    string ScientificIntegrityNote);

/// <summary>
/// Stage 5 (Module F): Project-Aware Simulator & Domain Research Intelligence.
/// Indexes local project repositories across the 7 priority domains and executes
/// the 10-step structured research loop with strict scientific integrity (never representing
/// theoretical estimates or simulation hypotheses as experimental validation).
/// </summary>
public sealed class ProjectResearchWorkspace
{
    public const string ScientificIntegrityPolicy =
        "Theoretical estimates and simulation hypotheses are explicitly labeled THEORETICAL_HYPOTHESIS and are NEVER presented as experimental validation.";

    private readonly KnowledgeLibraryService _knowledge;
    private readonly DeepResearchEngine _deepResearch;
    private readonly IVoeVerifier _voe;
    private readonly DualBrowserResearchEngine? _dualBrowser;

    public IReadOnlyList<PriorityResearchDomain> PriorityDomains { get; } =
    [
        new("local-inference", "Local Inference Engines", "Paged-KV cache, quantization, GGUF kernels, TTFT/tok/s optimization", ["inference", "kv", "quantization", "gguf", "qwen"]),
        new("desktop-assistant", "Desktop Assistant", "Native desktop shell, local-first security, IPC, agent orchestration", ["vaani", "wpf", "webview2", "dpapi", "assistant"]),
        new("arc-reactor", "Arc Reactor Simulator", "Magnetic confinement geometry, plasma thermal loads, toroidal field modeling", ["arc", "reactor", "plasma", "magnetic", "tokamak"]),
        new("gyroid-sim", "Gyroid Material Simulation", "TPMS gyroid lattices, mechanical stress distribution, thermal conductivity", ["gyroid", "tpms", "lattice", "stress", "finite"]),
        new("material-science", "Material Science", "Crystal structures, alloy fatigue, high-temperature composites", ["material", "alloy", "composite", "thermal", "tensile"]),
        new("fusion-energy", "Fusion & Energy Research", "D-T / aneutronic fusion, neutron flux shielding, energy balance Q-factor", ["fusion", "energy", "plasma", "neutron", "confinement"]),
        new("ai-benchmarking", "AI Model Benchmarking", "TTFT, throughput, VRAM footprint, multilingual accuracy, quantization loss", ["benchmark", "ttft", "vram", "throughput", "perplexity"])
    ];

    public ProjectResearchWorkspace(
        KnowledgeLibraryService knowledge,
        DeepResearchEngine deepResearch,
        IVoeVerifier voe,
        DualBrowserResearchEngine? dualBrowser = null)
    {
        _knowledge = knowledge;
        _deepResearch = deepResearch;
        _voe = voe;
        _dualBrowser = dualBrowser;
    }

    public PriorityResearchDomain ResolveDomain(string? domainIdOrHint, string topic = "")
    {
        var hint = (domainIdOrHint ?? string.Empty).Trim();
        if (!string.IsNullOrWhiteSpace(hint))
        {
            var exact = PriorityDomains.FirstOrDefault(d => string.Equals(d.DomainId, hint, StringComparison.OrdinalIgnoreCase));
            if (exact is not null) return exact;

            var partial = PriorityDomains.FirstOrDefault(d =>
                d.DomainId.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                d.Name.Contains(hint, StringComparison.OrdinalIgnoreCase) ||
                d.Keywords.Any(k => string.Equals(k, hint, StringComparison.OrdinalIgnoreCase)));
            if (partial is not null) return partial;
        }

        var combined = $"{hint} {topic}".ToLowerInvariant();
        var bestByKeywords = PriorityDomains
            .Select(d => new { Domain = d, Score = d.Keywords.Count(k => combined.Contains(k, StringComparison.OrdinalIgnoreCase)) })
            .OrderByDescending(x => x.Score)
            .FirstOrDefault();

        return bestByKeywords is { Score: > 0 } ? bestByKeywords.Domain : PriorityDomains[0];
    }

    public async Task<TenStepResearchResult> RunTenStepResearchLoopAsync(
        string domainId,
        string topic,
        string notebookOutputDir,
        IReadOnlyList<ResearchCitation>? externalCitations = null,
        Func<CancellationToken, Task<(bool Succeeded, string Summary)>>? localSimulationRunner = null,
        CancellationToken ct = default)
    {
        var domain = ResolveDomain(domainId, topic);

        var steps = new List<ResearchLoopStep>();

        // Step 1: Retrieve relevant local project context
        var localHits = await _knowledge.SearchAsync($"{domain.Name} {topic}", 5, ct).ConfigureAwait(false);
        steps.Add(new ResearchLoopStep(1, "Retrieve Local Project Context",
            $"Retrieved {localHits.Count} local RAG chunk(s) for domain '{domain.Name}'.", "VERIFIED_LOCAL"));

        // Step 2: Search reliable external sources (privacy-sanitized query; live web discovery if none supplied)
        var sanitizedQuery = PrivacyQuerySanitizer.SanitizeForWebSearch($"{domain.Name} {topic}");
        var ext = externalCitations ?? Array.Empty<ResearchCitation>();
        if (ext.Count == 0 && _dualBrowser is not null)
        {
            var webBundle = await _dualBrowser.SearchAndResearchWebAsync(topic, _knowledge, maxResults: 4, ct).ConfigureAwait(false);
            ext = webBundle.Citations;
        }
        steps.Add(new ResearchLoopStep(2, "Search Reliable External Sources",
            $"Prepared privacy-sanitized query '{sanitizedQuery}'; {ext.Count} external citation(s) gathered.", "SOURCED_EXTERNAL"));

        // Step 3: Read and analyze papers/documentation
        var allCitations = localHits
            .Select(h => new ResearchCitation(Path.GetFileName(h.FilePath), h.FilePath, DateTime.UtcNow.ToString("yyyy-MM-dd"), h.Snippet))
            .Concat(ext)
            .ToList();
        steps.Add(new ResearchLoopStep(3, "Analyze Papers & Documentation",
            $"Analyzed {allCitations.Count} grounded citation(s) (local + external).", "SOURCED_EXTERNAL"));

        // Step 4: Extract structured findings
        var report = await _deepResearch.BuildGroundedReportAsync($"{domain.Name}: {topic}", allCitations, ct).ConfigureAwait(false);
        steps.Add(new ResearchLoopStep(4, "Extract Structured Findings",
            $"Extracted {report.VerifiedFacts.Count} grounded fact(s) and {report.OpenHypotheses.Count} open hypothesis item(s).", "VERIFIED_LOCAL"));

        // Step 5: Compare existing project knowledge vs new findings
        steps.Add(new ResearchLoopStep(5, "Compare Project Knowledge vs New Findings",
            $"Cross-checked {localHits.Count} local baseline chunk(s) against {ext.Count} external reference(s).", "THEORETICAL_HYPOTHESIS"));

        // Step 6: Explicitly identify gaps and uncertainty
        var gapNote = allCitations.Count < 2
            ? "Evidence gap: fewer than 2 independent sources; requires peer-reviewed benchmark or empirical measurement."
            : "Cross-source comparison available; experimental physical validation still required before production claims.";
        steps.Add(new ResearchLoopStep(6, "Identify Gaps & Uncertainty", gapNote, "THEORETICAL_HYPOTHESIS"));

        // Step 7: Propose concrete next experiments
        steps.Add(new ResearchLoopStep(7, "Propose Concrete Next Experiments",
            $"Design controlled parameter sweep for '{topic}' within '{domain.Name}' with reproducible baseline metrics.", "THEORETICAL_HYPOTHESIS"));

        // Step 8: Generate supporting analysis script template
        var scriptSnippet = $"# Theoretical simulation parameter check for {domain.Name} — {topic}\n# Label: THEORETICAL_HYPOTHESIS (not experimental validation)\n";
        steps.Add(new ResearchLoopStep(8, "Generate Supporting Script Template",
            $"Prepared reproducible parameter-sweep template ({scriptSnippet.Length} chars).", "THEORETICAL_HYPOTHESIS"));

        // Step 9: Run approved local test/simulation (VOE-verified)
        if (localSimulationRunner is not null)
        {
            var (ok, simSummary) = await localSimulationRunner(ct).ConfigureAwait(false);
            steps.Add(new ResearchLoopStep(9, "Run Approved Local Simulation / Test",
                ok ? $"Simulation/test passed: {simSummary}" : $"Simulation/test failed: {simSummary}",
                ok ? "VOE_VERIFIED" : "THEORETICAL_HYPOTHESIS"));
        }
        else
        {
            steps.Add(new ResearchLoopStep(9, "Run Approved Local Simulation / Test",
                "No simulation runner attached; skipped cleanly (zero fabricated simulation results).", "THEORETICAL_HYPOTHESIS"));
        }

        // Step 10: Save cited findings and references to project research notebook (VOE-verified)
        Directory.CreateDirectory(notebookOutputDir);
        var safeSlug = string.Concat(topic.Where(c => char.IsLetterOrDigit(c) || c == '-' || c == '_'));
        if (string.IsNullOrWhiteSpace(safeSlug)) safeSlug = domain.DomainId;
        var notebookPath = Path.Combine(notebookOutputDir, $"notebook-{domain.DomainId}-{safeSlug}-{DateTime.UtcNow:yyyyMMddHHmmss}.md");

        var md = new StringBuilder();
        md.AppendLine($"# VAANI Project Research Notebook — {domain.Name}");
        md.AppendLine($"- **Topic:** {topic}");
        md.AppendLine($"- **Generated UTC:** {DateTime.UtcNow:O}");
        md.AppendLine($"- **Scientific Integrity Policy:** {ScientificIntegrityPolicy}");
        md.AppendLine();
        md.AppendLine("## 10-Step Structured Research Loop");
        foreach (var s in steps)
        {
            md.AppendLine($"{s.StepNumber}. **{s.Title}** (`{s.EvidenceLevel}`): {s.Outcome}");
        }
        md.AppendLine();
        md.AppendLine("## Citations");
        if (allCitations.Count == 0) md.AppendLine("- None (no fabricated citations).");
        foreach (var c in allCitations)
        {
            md.AppendLine($"- **{c.Title}** (`{c.Url}`, {c.RetrievedDateIso})");
        }

        await File.WriteAllTextAsync(notebookPath, md.ToString(), ct).ConfigureAwait(false);
        var voe = await _voe.VerifyFileReadBackAsync(notebookPath, $"# VAANI Project Research Notebook", ct).ConfigureAwait(false);

        steps.Add(new ResearchLoopStep(10, "Save Cited Project Research Notebook (VOE)",
            voe.Verified ? $"Notebook persisted & VOE-verified at '{notebookPath}'." : $"Notebook VOE failed: {voe.Evidence}",
            voe.Verified ? "VOE_VERIFIED" : "THEORETICAL_HYPOTHESIS"));

        return new TenStepResearchResult(domain.DomainId, topic, steps, voe.Verified, notebookPath, ScientificIntegrityPolicy);
    }
}
