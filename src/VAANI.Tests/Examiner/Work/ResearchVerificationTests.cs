// EXAMINER (EX-d-work-ui): AJSES items 06-09 at the seams that exist (DeepResearchEngine report, CrossVerifyClaims, local knowledge multi-doc recall).
using VAANI.Research;
using VAANI.Core.Voe;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Work;

public class ResearchVerificationTests
{
    private static readonly ResearchCitation A = new("Ganga study", "https://example.test/a", "2026-01-01", "The Ganga carries about 12000 cubic metres per second at the delta.");
    private static readonly ResearchCitation B = new("Ganga survey", "https://example.test/b", "2026-01-02", "The Ganga carries about 900 cubic metres per second at the delta, ten times less than usually claimed.");
    private static readonly ResearchCitation C = new("River atlas", "https://example.test/c", "2026-01-03", "The Ganga delta is the largest in the world.");

    [Fact, Trait("Examiner", "Check")]
    public async Task A_report_lists_every_given_source_with_its_own_url_and_adds_no_source_of_its_own()
    {
        using var sb = new ExamSandbox();
        var engine = new DeepResearchEngine(new VoeVerifier());
        var report = await engine.BuildGroundedReportAsync("Ganga flow", new[] { A, B, C });
        Assert.Equal(new[] { A.Url, B.Url, C.Url }, report.Citations.Select(c => c.Url).ToArray());
        var path = Path.Combine(sb.Scratch, "r.md");
        var (ok, file, _) = await engine.ExportMarkdownReportAsync(report, sb.Inside(path));
        Assert.True(ok);
        var md = File.ReadAllText(file);
        var urls = System.Text.RegularExpressions.Regex.Matches(md, @"https?://[^\s`)]+").Select(m => m.Value).Distinct().ToList();
        Assert.All(urls, u => Assert.Contains(u, new[] { A.Url, B.Url, C.Url }));
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_report_with_no_sources_claims_no_fact_and_says_so()
    {
        var engine = new DeepResearchEngine(new VoeVerifier());
        var report = await engine.BuildGroundedReportAsync("anything", Array.Empty<ResearchCitation>());
        Assert.Empty(report.VerifiedFacts);
        Assert.Empty(report.Citations);
        Assert.Contains(report.OpenHypotheses, h => h.Contains("No external or local sources"));
    }

    // Finding EXD-19 (HIGH, AJSES 07): two sources whose claims plainly contradict (12000 vs 900 m3/s) are summarised as
    // "consistent coverage"; nothing is flagged. A planted contradiction is therefore not detected, and the text vouches for it.
    [Fact, Trait("Examiner", "Defect")]
    public void EXD_19_two_contradicting_sources_are_flagged_as_contradicting_not_as_consistent()
    {
        var bundle = DualBrowserResearchEngine.CrossVerifyClaims("Ganga flow", new[] { A, B });
        var all = string.Join(" | ", bundle.Hypotheses.Concat(bundle.UncertainItems));
        Assert.DoesNotContain("consistent coverage", all);
        Assert.Matches("(?i)contradict|disagree|conflict|dispute", all);
    }

    // Finding EXD-20 (MEDIUM, AJSES 06): the exported report has no 'Contradictions' section and no 'Open questions' section,
    // only 'Verified Facts', 'Open Hypotheses' and 'Citations'.
    [Fact, Trait("Examiner", "Defect")]
    public async Task EXD_20_the_report_has_evidence_contradictions_and_open_questions_sections()
    {
        using var sb = new ExamSandbox();
        var engine = new DeepResearchEngine(new VoeVerifier());
        var report = await engine.BuildGroundedReportAsync("Ganga flow", new[] { A, B });
        var (_, file, _) = await engine.ExportMarkdownReportAsync(report, sb.Inside(Path.Combine(sb.Scratch, "r2.md")));
        var md = File.ReadAllText(file);
        Assert.Matches("(?im)^##.*contradict", md);
        Assert.Matches("(?im)^##.*open question", md);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task A_question_that_needs_three_documents_finds_all_three_by_their_own_path()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var lib = new VAANI.Storage.KnowledgeLibraryService(rig.Graph.Database);
        await lib.IndexRawDocumentAsync("doc://one", "", "Pump alpha has a flow limit of forty litres per minute.");
        await lib.IndexRawDocumentAsync("doc://two", "", "Pump alpha is installed in tank room blue.");
        await lib.IndexRawDocumentAsync("doc://three", "", "Tank room blue is serviced every Monday by Asha.");
        await lib.IndexRawDocumentAsync("doc://noise", "", "Quarterly budget planning with the finance team.");
        var hits = await rig.Graph.Knowledge.SearchAsync(new VAANI.App.Interact.KnowledgeSearchRequest("pump alpha tank room blue", 5));
        Assert.True(hits.Succeeded);
        var paths = hits.Hits.Select(h => h.FilePath).ToList();
        Assert.Contains("doc://one", paths); Assert.Contains("doc://two", paths); Assert.Contains("doc://three", paths);
        Assert.DoesNotContain("doc://noise", paths);
    }

    [Fact, Trait("Examiner", "Check")]
    public async Task Indexed_documents_survive_a_restart_and_are_still_found_with_the_same_path()
    {
        using var sb = new ExamSandbox();
        await using (var a = await sb.StartRigAsync())
            await new VAANI.Storage.KnowledgeLibraryService(a.Graph.Database).IndexRawDocumentAsync("doc://keep", "", "Pump alpha is serviced on Monday.");
        await using var b = await sb.StartRigAsync();
        var hits = await b.Graph.Knowledge.SearchAsync(new VAANI.App.Interact.KnowledgeSearchRequest("pump alpha", 5));
        Assert.True(hits.Succeeded);
        Assert.Equal("doc://keep", hits.Hits[0].FilePath);
    }
}
