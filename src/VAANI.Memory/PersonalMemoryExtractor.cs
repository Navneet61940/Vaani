using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Memory;

public sealed record ExtractedMemoryCandidate(
    string Key,
    string Content,
    string Layer,
    MemorySource Source,
    double ImportanceScore,
    double ConfidenceScore,
    DateTimeOffset ExtractedAtUtc);

/// <summary>
/// Stage 3 (Module D): Automatic Personal Memory Intelligence Extractor.
/// Captures personal preferences, project architectures, development decisions,
/// technical findings, research discoveries, unfinished tasks, troubleshooting fixes,
/// and user corrections with provenance, timestamp, importance, and confidence scores.
/// </summary>
public sealed partial class PersonalMemoryExtractor
{
    private readonly MemoryService _memory;

    [GeneratedRegex(@"(?:\b(?:i prefer|my preference is|always use|respond in|remember that)\b|याद रखो)", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex PreferenceRegex();

    [GeneratedRegex(@"\b(?:architecture|we decided|decision:|using\s+(?:wpf|sqlite|webview2|dpapi|playwright))\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ArchitectureDecisionRegex();

    [GeneratedRegex(@"\b(?:fixed by|root cause|resolved by|workaround|troubleshooting|fix was)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex TroubleshootingRegex();

    [GeneratedRegex(@"\b(?:todo|unfinished|pending|next step|still need to|will finish)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex UnfinishedTaskRegex();

    [GeneratedRegex(@"\b(?:actually,|correction:|no,\s+use|not\s+\w+,\s+use|instead use)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex CorrectionRegex();

    [GeneratedRegex(@"\b(?:benchmark|measured|discovered|paper shows|finding:|research shows)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled)]
    private static partial Regex ResearchFindingRegex();

    public PersonalMemoryExtractor(MemoryService memory) => _memory = memory;

    public IReadOnlyList<ExtractedMemoryCandidate> ExtractCandidates(string text, bool isDirectUserStatement = true)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Trim().Length < 8)
            return Array.Empty<ExtractedMemoryCandidate>();

        var now = DateTimeOffset.UtcNow;
        var clean = text.Trim();
        var results = new List<ExtractedMemoryCandidate>();
        var src = isDirectUserStatement ? MemorySource.UserExplicit : MemorySource.AiInferred;

        if (CorrectionRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("user_correction", clean, "user_preference", MemorySource.UserExplicit, 0.95, 0.92, now));
        }
        else if (PreferenceRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("personal_preference", clean, "user_preference", src, 0.90, 0.90, now));
        }

        if (ArchitectureDecisionRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("architecture_decision", clean, "project_memory", src, 0.88, 0.86, now));
        }

        if (TroubleshootingRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("troubleshooting_fix", clean, "learned_fact", src, 0.85, 0.85, now));
        }

        if (UnfinishedTaskRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("unfinished_task", clean, "project_memory", src, 0.80, 0.82, now));
        }

        if (ResearchFindingRegex().IsMatch(clean))
        {
            results.Add(new ExtractedMemoryCandidate("research_discovery", clean, "research_memory", isDirectUserStatement ? MemorySource.DocumentExtracted : MemorySource.AiInferred, 0.84, 0.80, now));
        }

        return results;
    }

    public async Task<IReadOnlyList<MemoryItem>> ExtractAndPersistAsync(string text, bool isDirectUserStatement = true, CancellationToken ct = default)
    {
        var candidates = ExtractCandidates(text, isDirectUserStatement);
        var saved = new List<MemoryItem>();
        if (candidates.Count == 0) return saved;

        var existing = await _memory.ListAsync(null, ct).ConfigureAwait(false);
        foreach (var c in candidates)
        {
            var taggedContent = $"{c.Content} [importance={c.ImportanceScore:F2}, confidence={c.ConfidenceScore:F2}]";
            if (existing.Any(e => string.Equals(e.Content, taggedContent, StringComparison.OrdinalIgnoreCase))) continue;
            var item = await _memory.AddAsync(c.Key, taggedContent, c.Layer, c.Source, ct).ConfigureAwait(false);
            saved.Add(item);
        }

        return saved;
    }
}
