// Native port of legacy handler "research.run" (+ markdown export).
// Legacy: the earlier prototype's IpcDispatcher.cs lines ~1433-1467
//   topic -> local knowledge search (top 5) -> ResearchCitation list -> BuildGroundedReportAsync
//   -> export to %LOCALAPPDATA%\Vaani\Reports\<slug>-<utc>.md -> VOE read-back verify.
// Native differences: typed result, injectable reports dir/clock; the slug keeps Unicode letters,
// digits AND combining marks (legacy dropped Devanagari matras, mangling Hindi topics) and is
// capped at 60 chars. A failed knowledge search is a typed failure, not a silent empty report.
using System.Globalization;
using System.Text;
using VAANI.Core.Models;
using VAANI.Research;

namespace VAANI.App.Interact;

/// <summary>A research request. <paramref name="Language"/> is the language of the report's own sentences (contradictions, open questions, notes).</summary>
public sealed record ResearchRequest(string Topic, int MaxSources = 5, LanguageCode Language = LanguageCode.English);

/// <summary>What happened to the web part of a research run (Wave 7, EXD-19 / EXD-20: the report must say honestly whether the internet was searched).</summary>
public enum WebResearchStatus
{
    /// <summary>No web source is attached to this service.</summary>
    NotConfigured,
    /// <summary>A web source exists but the setting research.web.enabled is off (the default): nothing was searched.</summary>
    Disabled,
    /// <summary>The web was searched and gave at least one citation.</summary>
    Used,
    /// <summary>The web was searched and gave nothing.</summary>
    NoResults,
    /// <summary>The web search was started and failed.</summary>
    Failed
}

public enum ResearchStatus
{
    /// <summary>Report built, exported and VOE-verified.</summary>
    Ok,
    EmptyTopic,
    /// <summary>Report exported but the VOE read-back did not verify it.</summary>
    ExportUnverified,
    /// <summary>Knowledge search or export threw.</summary>
    Failed,
    Cancelled
}

public sealed record ResearchRunResult(
    ResearchStatus Status,
    ResearchReport? Report,
    string? FilePath,
    string? Evidence,
    int LocalCitationCount,
    string? ErrorMessage)
{
    public bool Succeeded => Status == ResearchStatus.Ok;
    public WebResearchStatus Web { get; init; } = WebResearchStatus.NotConfigured;
}

public sealed class ResearchService
{
    private readonly DeepResearchEngine _engine;
    private readonly IKnowledgeSearch? _knowledge;
    private readonly string _reportsDir;
    private readonly Func<DateTime> _utcNow;
    private Func<IWebResearchSource>? _webFactory;
    private Func<CancellationToken, Task<bool>>? _webEnabled;
    private IWebResearchSource? _web;

    /// <summary>
    /// Wave 7: attaches the web research source. It is created only when the setting research.web.enabled is on (default off), so an unused source costs nothing
    /// and nothing leaves the machine until the person switches it on. <paramref name="isEnabled"/> is read at every run.
    /// </summary>
    public void AttachWeb(Func<IWebResearchSource> sourceFactory, Func<CancellationToken, Task<bool>> isEnabled)
    {
        _webFactory = sourceFactory ?? throw new ArgumentNullException(nameof(sourceFactory));
        _webEnabled = isEnabled ?? throw new ArgumentNullException(nameof(isEnabled));
    }

    public ResearchService(DeepResearchEngine engine, IKnowledgeSearch? knowledge, string? reportsDir = null, Func<DateTime>? utcNow = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _knowledge = knowledge;
        _reportsDir = string.IsNullOrWhiteSpace(reportsDir)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Vaani", "Reports")
            : reportsDir;
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public async Task<ResearchRunResult> RunAsync(ResearchRequest request, CancellationToken ct = default)
    {
        var topic = request?.Topic?.Trim();
        if (string.IsNullOrWhiteSpace(topic))
            return new ResearchRunResult(ResearchStatus.EmptyTopic, null, null, null, 0, "No research topic was given.");
        if (ct.IsCancellationRequested)
            return new ResearchRunResult(ResearchStatus.Cancelled, null, null, null, 0, "Cancelled before start.");

        try
        {
            var citations = new List<ResearchCitation>();
            if (_knowledge is not null)
            {
                var found = await _knowledge.SearchAsync(new KnowledgeSearchRequest(topic, Math.Max(1, request!.MaxSources)), ct).ConfigureAwait(false);
                if (found.Status == KnowledgeStatus.Cancelled)
                    return new ResearchRunResult(ResearchStatus.Cancelled, null, null, null, 0, found.ErrorMessage);
                if (found.Status is KnowledgeStatus.Failed)
                    return new ResearchRunResult(ResearchStatus.Failed, null, null, null, 0, found.ErrorMessage);

                var today = _utcNow().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                citations.AddRange(found.Hits.Select(h => new ResearchCitation(Path.GetFileName(h.FilePath), h.FilePath, today, h.Snippet)));
            }

            // web part (default OFF): the report always says whether the internet was searched
            var notes = new List<string>();
            var web = WebResearchStatus.NotConfigured;
            var lang = request!.Language;
            if (_webFactory is null || _webEnabled is null)
            {
                notes.Add(ResearchText.WebNotEnabled(lang));
            }
            else if (!await _webEnabled(ct).ConfigureAwait(false))
            {
                web = WebResearchStatus.Disabled;
                notes.Add(ResearchText.WebNotEnabled(lang));
            }
            else
            {
                try
                {
                    _web ??= _webFactory();
                    var bundle = await _web.SearchAsync(topic, request.MaxSources, ct).ConfigureAwait(false);
                    citations.AddRange(bundle.Citations);
                    web = bundle.Citations.Count > 0 ? WebResearchStatus.Used : WebResearchStatus.NoResults;
                    if (bundle.Citations.Count == 0) notes.Add(ResearchText.WebNoResults(lang));
                    // the engine's own remarks (a source that timed out, a result left out); contradictions are found again over ALL citations below
                    notes.AddRange(bundle.UncertainItems.Where(u => !u.StartsWith("Contradiction:", StringComparison.Ordinal) && !u.StartsWith("No verified sources", StringComparison.Ordinal)
                        && !u.StartsWith("Single-source", StringComparison.Ordinal)));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    web = WebResearchStatus.Failed;
                    notes.Add(ResearchText.WebFailed(lang, ex.GetType().Name));
                }
            }

            var report = await _engine.BuildGroundedReportAsync(topic, citations, ct, lang, notes).ConfigureAwait(false);
            var outFile = Path.Combine(_reportsDir, $"{Slug(topic)}-{_utcNow():yyyyMMddHHmmss}.md");
            var (verified, filePath, evidence) = await _engine.ExportMarkdownReportAsync(report, outFile, ct).ConfigureAwait(false);

            return new ResearchRunResult(
                verified ? ResearchStatus.Ok : ResearchStatus.ExportUnverified,
                report, filePath, evidence, citations.Count,
                verified ? null : "Research report export failed VOE verification.") { Web = web };
        }
        catch (OperationCanceledException)
        {
            return new ResearchRunResult(ResearchStatus.Cancelled, null, null, null, 0, "Research cancelled.");
        }
        catch (Exception ex)
        {
            return new ResearchRunResult(ResearchStatus.Failed, null, null, null, 0, $"Research failed: {ex.Message}");
        }
    }

    public static string Slug(string topic)
    {
        var sb = new StringBuilder();
        foreach (var rune in topic.EnumerateRunes())
        {
            var cat = Rune.GetUnicodeCategory(rune);
            var keep = Rune.IsLetterOrDigit(rune) || rune.Value is '-' or '_'
                       || cat is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark;
            if (keep) sb.Append(rune.ToString());
            if (sb.Length >= 60) break;
        }
        var s = sb.ToString();
        return string.IsNullOrWhiteSpace(s) ? "research" : s;
    }
}
