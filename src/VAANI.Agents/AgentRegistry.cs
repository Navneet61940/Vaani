using VAANI.Core.Models;

namespace VAANI.Agents;

public sealed record AgentDefinition(
    string Id,
    string Name,
    string Role,
    string Description,
    PermissionTier MaxPermissionTier,
    string Status);

/// <summary>
/// Registry of VAANI's 10 specialized agents. All agent invocations route strictly
/// through VAANI.Security.PermissionManager.
/// </summary>
public sealed class AgentRegistry
{
    public IReadOnlyList<AgentDefinition> Agents { get; } =
    [
        new("research",     "Atlas",   "Research Agent",     "Multi-step web/paper research with strict epistemic citations.", PermissionTier.Level2Assist, "Active"),
        new("coding",       "Vela",    "Coding Agent",       "Repository analysis, refactoring, tests, and approved builds.",  PermissionTier.Level3Execute, "Active"),
        new("windows",      "Kavach",  "Windows Agent",      "Safe Windows UI Automation, Win32 & PowerShell with VOE.",       PermissionTier.Level3Execute, "Active"),
        new("vision",       "Drishti", "Vision Agent",       "Permitted screen capture, UIA tree, OCR & Vision explanation.",  PermissionTier.Level1Read,   "Active"),
        new("knowledge",    "Smriti",  "Knowledge Agent",    "Local RAG indexing over approved folders & document Q&A.",       PermissionTier.Level1Read,   "Active"),
        new("productivity", "Sankalp", "Productivity Agent", "Focus planning, briefs, schedules, and structured summaries.",   PermissionTier.Level2Assist, "Active"),
        new("data",         "Orion",   "Data Agent",         "CSV/XLSX/SQL inspection, table extraction & structured analysis.",PermissionTier.Level2Assist, "Active"),
        new("learning",     "Guru",    "Learning Agent",     "Interactive EN/HI/Hinglish tutoring, quizzes & mastery tracking.",PermissionTier.Level2Assist, "Active"),
        new("automation",   "Sutra",   "Automation Agent",   "Multi-step workflows with retries, cancellation & VOE checks.",  PermissionTier.Level3Execute, "Active"),
        new("security",     "Rakshak", "Security Agent",     "4-tier permission enforcement, injection screening & auditing.", PermissionTier.Level1Read,   "Active")
    ];
}
