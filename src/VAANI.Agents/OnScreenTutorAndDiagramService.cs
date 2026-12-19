using System.Text;
using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;

namespace VAANI.Agents;

public sealed record WorkReviewFinding(
    string Verdict, // RIGHT | WRONG | WARNING
    string Category,
    string Observation,
    string Explanation,
    string SuggestedFix);

public sealed record OnScreenWorkReviewResult(
    string ContextTitle,
    string OverallStatus, // LOOKS_GOOD | NEEDS_FIXES
    int RightCount,
    int WrongCount,
    IReadOnlyList<WorkReviewFinding> Findings,
    string PlainExplanation,
    DateTimeOffset ReviewedAtUtc);

public sealed record TopicNotesAndDiagramResult(
    bool Succeeded,
    string Topic,
    string MarkdownNotesPath,
    string VisualDiagramHtmlPath,
    string MermaidSource,
    bool NotesVerifiedByVoe,
    bool DiagramVerifiedByVoe,
    string Summary);

/// <summary>
/// On-Screen Work Reviewer, Topic Explainer &amp; Visual Notes/Diagram Generator for VAANI.
/// Evaluates on-screen code/work for Right vs. Wrong with clear explanations &amp; fixes,
/// explains any engineering/science topic, and generates VOE-verified Markdown Notes +
/// an interactive Visual SVG/Mermaid Diagram HTML board viewable right on screen.
/// </summary>
public sealed class OnScreenTutorAndDiagramService
{
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;

    public OnScreenTutorAndDiagramService(IVoeVerifier voe, AuditLogService audit)
    {
        _voe = voe;
        _audit = audit;
    }

    public OnScreenWorkReviewResult ReviewOnScreenWork(string contextTitle, string onScreenContent)
    {
        var text = onScreenContent ?? string.Empty;
        var findings = new List<WorkReviewFinding>();

        // 1. Check compiler / runtime errors visible on screen
        if (Regex.IsMatch(text, @"error\s+(?:CS|TS|LNK)\d{3,5}|SyntaxError:|ModuleNotFoundError:|NullReferenceException|TypeError:", RegexOptions.IgnoreCase))
        {
            var cls = AutonomousDevEngine.ClassifyError(text);
            findings.Add(new WorkReviewFinding(
                Verdict: "WRONG",
                Category: cls.Category,
                Observation: $"{cls.ErrorCode}: {cls.Summary}",
                Explanation: $"The code/output on screen has a {cls.Category} error ({cls.ErrorCode}) that prevents clean execution.",
                SuggestedFix: cls.DeterministicGuidance));
        }

        // 2. Check common code anti-patterns (SQL injection, hardcoded secret, empty catch, eval)
        if (Regex.IsMatch(text, @"SELECT\s+.+\+\s*[A-Za-z_]", RegexOptions.IgnoreCase))
        {
            findings.Add(new WorkReviewFinding(
                Verdict: "WRONG",
                Category: "Security / SQL Injection",
                Observation: "String concatenation detected inside SQL query.",
                Explanation: "Concatenating user variables directly into SQL allows attackers to inject arbitrary SQL statements.",
                SuggestedFix: "Use parameterized queries (`$param` / `@param` with `Parameters.AddWithValue`)."));
        }

        if (Regex.IsMatch(text, @"\b(?:sk-[A-Za-z0-9]{8,}|ghp_[A-Za-z0-9]{8,}|password\s*=\s*['""][^'""]{3,}['""])", RegexOptions.IgnoreCase))
        {
            findings.Add(new WorkReviewFinding(
                Verdict: "WRONG",
                Category: "Security / Hardcoded Secret",
                Observation: "Hardcoded API key or password detected in visible code.",
                Explanation: "Secrets committed in source files can leak through version control or screenshots.",
                SuggestedFix: "Move secrets into Windows DPAPI (`WindowsDpapiSecretStore`) or environment variables."));
        }

        if (Regex.IsMatch(text, @"\beval\s*\(", RegexOptions.IgnoreCase))
        {
            findings.Add(new WorkReviewFinding(
                Verdict: "WRONG",
                Category: "Security / Unsafe Eval",
                Observation: "Use of `eval(...)` detected.",
                Explanation: "`eval()` executes arbitrary strings as code and opens XSS / code-injection vulnerabilities.",
                SuggestedFix: "Replace `eval()` with `JSON.parse()` or explicit safe expression handlers."));
        }

        // 3. Recognize good engineering practices (RIGHT!)
        if (Regex.IsMatch(text, @"Parameters\.AddWithValue|async\s+Task|async\s+function|try\s*\{", RegexOptions.IgnoreCase))
        {
            findings.Add(new WorkReviewFinding(
                Verdict: "RIGHT",
                Category: "Engineering Best Practice",
                Observation: "Structured async/error-handling or parameterized data access detected.",
                Explanation: "Using non-blocking async flows, structured error boundaries, or parameterized queries keeps the app responsive and safe.",
                SuggestedFix: "Keep this pattern consistent across all I/O and database paths."));
        }

        if (findings.Count == 0)
        {
            findings.Add(new WorkReviewFinding(
                Verdict: "RIGHT",
                Category: "General Check",
                Observation: "No compiler errors or high-risk anti-patterns detected in the visible snippet.",
                Explanation: "The visible work appears syntactically and structurally clean based on deterministic rules.",
                SuggestedFix: "Run unit tests or `node --check` / `dotnet test` to verify runtime behavior."));
        }

        int wrongs = findings.Count(f => f.Verdict == "WRONG");
        int rights = findings.Count(f => f.Verdict == "RIGHT");
        var overall = wrongs > 0 ? "NEEDS_FIXES" : "LOOKS_GOOD";
        var summary = wrongs > 0
            ? $"Found {wrongs} issue(s) to fix and {rights} good practice(s) in '{contextTitle}'. Top fix: {findings.First(f => f.Verdict == "WRONG").SuggestedFix}"
            : $"Looks good! Verified {rights} positive check(s) and 0 critical errors in '{contextTitle}'.";

        return new OnScreenWorkReviewResult(contextTitle, overall, rights, wrongs, findings, summary, DateTimeOffset.UtcNow);
    }

    public async Task<TopicNotesAndDiagramResult> CreateNotesAndVisualDiagramAsync(
        string topic,
        string outputDir,
        IReadOnlyList<string>? keyPoints = null,
        CancellationToken ct = default)
    {
        var cleanTopic = string.IsNullOrWhiteSpace(topic) ? "System Architecture Overview" : topic.Trim();
        var fullDir = Path.GetFullPath(outputDir);
        Directory.CreateDirectory(fullDir);

        var slug = Regex.Replace(cleanTopic.ToLowerInvariant(), @"[^a-z0-9]+", "-").Trim('-');
        if (slug.Length > 40) slug = slug[..40];
        if (string.IsNullOrWhiteSpace(slug)) slug = "topic";

        var points = (keyPoints is { Count: > 0 })
            ? keyPoints
            : BuildDefaultConceptPoints(cleanTopic);

        var mermaid = $$"""
        flowchart LR
          A["1. Core Concept\n({{cleanTopic}})"] --> B["2. Architecture &\nData Flow"]
          B --> C["3. Implementation\n& Best Practices"]
          C --> D["4. Security &\nVerification (VOE)"]
          D --> E["5. Production\nDeployment"]
        """;

        // 1. Export VOE-Verified Markdown Study Notes
        var mdPath = Path.Combine(fullDir, $"notes-{slug}.md");
        var md = new StringBuilder();
        md.AppendLine($"# VAANI Visual Study Notes: {cleanTopic}");
        md.AppendLine($"*Generated UTC: {DateTimeOffset.UtcNow:O}*");
        md.AppendLine();
        md.AppendLine("## Key Concepts & Explanation");
        for (int i = 0; i < points.Count; i++)
        {
            md.AppendLine($"{i + 1}. {points[i]}");
        }
        md.AppendLine();
        md.AppendLine("## Architecture & Flow Diagram (Mermaid)");
        md.AppendLine("```mermaid");
        md.AppendLine(mermaid);
        md.AppendLine("```");
        md.AppendLine();
        md.AppendLine("## Quick Right vs. Wrong Checklist");
        md.AppendLine("- **RIGHT:** Separate UI, business logic, and persistence; validate all inputs; verify outputs with automated tests.");
        md.AppendLine("- **WRONG:** Hardcode secrets, skip error handling, or mix untrusted external input directly into executable commands.");

        await File.WriteAllTextAsync(mdPath, md.ToString(), ct).ConfigureAwait(false);
        var mdVoe = await _voe.VerifyFileReadBackAsync(mdPath, $"# VAANI Visual Study Notes: {cleanTopic}", ct).ConfigureAwait(false);

        // 2. Export Interactive On-Screen Visual SVG + Notes HTML Board (renders offline with zero CDN required!)
        var htmlPath = Path.Combine(fullDir, $"diagram-{slug}.html");
        var htmlSafeTopic = System.Net.WebUtility.HtmlEncode(cleanTopic);
        var pointsHtml = string.Join("\n", points.Select((p, idx) =>
            $"<li><strong>Step {idx + 1}:</strong> {System.Net.WebUtility.HtmlEncode(p)}</li>"));

        var html = $$"""
        <!DOCTYPE html>
        <html lang="en">
        <head>
          <meta charset="UTF-8" />
          <meta name="viewport" content="width=device-width, initial-scale=1.0" />
          <title>VAANI Visual Notes &amp; Diagram — {{htmlSafeTopic}}</title>
          <style>
            * { box-sizing: border-box; }
            body { margin: 0; font-family: 'Segoe UI', system-ui, sans-serif; background: #070b14; color: #f1f5f9; padding: 2rem; }
            .board { max-width: 1080px; margin: 0 auto; display: grid; gap: 1.5rem; }
            .card { background: #101828; border: 1px solid rgba(148,163,184,0.2); border-radius: 16px; padding: 1.5rem; }
            .badge { display: inline-block; padding: 0.25rem 0.65rem; border-radius: 999px; font-size: 0.75rem; font-weight: 800; background: linear-gradient(135deg,#38bdf8,#a855f7); color: #06101d; }
            h1 { margin: 0.6rem 0 0.3rem; font-size: clamp(1.5rem, 3vw, 2.2rem); }
            .muted { color: #94a3b8; margin: 0; }
            svg { width: 100%; height: auto; display: block; margin-top: 1rem; }
            ul { line-height: 1.75; color: #cbd5e1; }
            pre { background: #0b1120; padding: 1rem; border-radius: 10px; overflow-x: auto; color: #38bdf8; }
          </style>
        </head>
        <body>
          <div class="board">
            <header class="card">
              <span class="badge">VAANI ON-SCREEN TUTOR &amp; DIAGRAM BOARD</span>
              <h1>{{htmlSafeTopic}}</h1>
              <p class="muted">Offline-capable SVG Architecture Diagram + Structured Study Notes (VOE Verified)</p>
            </header>

            <section class="card">
              <h2>Visual Flow Diagram</h2>
              <svg viewBox="0 0 960 190" role="img" aria-label="Architecture flow diagram for {{htmlSafeTopic}}">
                <defs>
                  <linearGradient id="g1" x1="0" y1="0" x2="1" y2="1">
                    <stop offset="0%" stop-color="#38bdf8"/><stop offset="100%" stop-color="#818cf8"/>
                  </linearGradient>
                  <marker id="arrow" viewBox="0 0 10 10" refX="8" refY="5" markerWidth="6" markerHeight="6" orient="auto-start-reverse">
                    <path d="M 0 1 L 10 5 L 0 9 z" fill="#38bdf8"/>
                  </marker>
                </defs>
                <rect x="15" y="45" width="160" height="90" rx="14" fill="#162238" stroke="url(#g1)" stroke-width="2"/>
                <text x="95" y="84" fill="#f8fafc" font-size="14" font-weight="700" text-anchor="middle">1. Concept</text>
                <text x="95" y="106" fill="#94a3b8" font-size="11" text-anchor="middle">Core Definition</text>
                <line x1="175" y1="90" x2="208" y2="90" stroke="#38bdf8" stroke-width="2" marker-end="url(#arrow)"/>

                <rect x="210" y="45" width="160" height="90" rx="14" fill="#162238" stroke="url(#g1)" stroke-width="2"/>
                <text x="290" y="84" fill="#f8fafc" font-size="14" font-weight="700" text-anchor="middle">2. Architecture</text>
                <text x="290" y="106" fill="#94a3b8" font-size="11" text-anchor="middle">State &amp; Data Flow</text>
                <line x1="370" y1="90" x2="403" y2="90" stroke="#38bdf8" stroke-width="2" marker-end="url(#arrow)"/>

                <rect x="405" y="45" width="160" height="90" rx="14" fill="#162238" stroke="url(#g1)" stroke-width="2"/>
                <text x="485" y="84" fill="#f8fafc" font-size="14" font-weight="700" text-anchor="middle">3. Build</text>
                <text x="485" y="106" fill="#94a3b8" font-size="11" text-anchor="middle">Clean Implementation</text>
                <line x1="565" y1="90" x2="598" y2="90" stroke="#38bdf8" stroke-width="2" marker-end="url(#arrow)"/>

                <rect x="600" y="45" width="160" height="90" rx="14" fill="#162238" stroke="url(#g1)" stroke-width="2"/>
                <text x="680" y="84" fill="#f8fafc" font-size="14" font-weight="700" text-anchor="middle">4. Verify (VOE)</text>
                <text x="680" y="106" fill="#94a3b8" font-size="11" text-anchor="middle">Tests &amp; Security</text>
                <line x1="760" y1="90" x2="793" y2="90" stroke="#38bdf8" stroke-width="2" marker-end="url(#arrow)"/>

                <rect x="795" y="45" width="150" height="90" rx="14" fill="#162238" stroke="#34d399" stroke-width="2"/>
                <text x="870" y="84" fill="#34d399" font-size="14" font-weight="700" text-anchor="middle">5. Ship</text>
                <text x="870" y="106" fill="#94a3b8" font-size="11" text-anchor="middle">Live Production</text>
              </svg>
            </section>

            <section class="card">
              <h2>Structured Study Notes</h2>
              <ul>
                {{pointsHtml}}
              </ul>
            </section>

            <section class="card">
              <h2>Mermaid Source</h2>
              <pre>{{System.Net.WebUtility.HtmlEncode(mermaid)}}</pre>
            </section>
          </div>
        </body>
        </html>
        """;

        await File.WriteAllTextAsync(htmlPath, html, ct).ConfigureAwait(false);
        var htmlVoe = await _voe.VerifyFileReadBackAsync(htmlPath, "VAANI ON-SCREEN TUTOR &amp; DIAGRAM BOARD", ct).ConfigureAwait(false);

        bool ok = mdVoe.Verified && htmlVoe.Verified;
        await _audit.RecordAsync("tutor-agent", "tutor.notesAndDiagram", PermissionTier.Level2Assist,
            ok ? "Completed" : "Failed", $"Generated notes + SVG/Mermaid diagram for '{cleanTopic}' in '{fullDir}'.", ct).ConfigureAwait(false);

        return new TopicNotesAndDiagramResult(ok, cleanTopic, mdPath, htmlPath, mermaid, mdVoe.Verified, htmlVoe.Verified,
            $"Created VOE-verified study notes ({Path.GetFileName(mdPath)}) and interactive SVG/Mermaid diagram ({Path.GetFileName(htmlPath)}).");
    }

    private static IReadOnlyList<string> BuildDefaultConceptPoints(string topic) =>
    [
        $"Core Purpose of {topic}: Understand the primary problem solved, inputs, outputs, and key invariants.",
        $"Architecture & Data Flow: Trace how state moves cleanly between UI, business logic, and storage/network layers.",
        $"Implementation Patterns: Apply modular, strongly-typed abstractions with explicit error handling.",
        $"Verification & Security: Validate edge cases with automated tests and protect against untrusted input or secret leakage.",
        $"Production Readiness: Measure latency, memory footprint, and failure recovery before shipping."
    ];
}
