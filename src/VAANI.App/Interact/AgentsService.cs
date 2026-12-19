// Native port of legacy IpcDispatcher "agents.dispatch" / "agents.orchestrate" / "agents.cancel" / "agents.runs"
// Legacy source: the earlier prototype's IpcDispatcher.cs lines 1332-1385 (read-only reference).
// No JSON envelopes or web-page events: typed requests and results only.
//
// Behaviour fixes against the legacy handler (reported to Commander):
//  * legacy returned the model's error text as a "Completed" run output, and orchestrate substituted a fake
//    "Ready (offline model fallback)" string. Here an unreachable/failed model makes the run honestly "Failed".
//  * legacy silently did nothing for an empty agent id / empty goal; here that is a typed InvalidRequest error.
//  * legacy "agents.cancel" only reached orchestrate runs (CancelActiveRuns); dispatch runs are cancelled too.
using VAANI.Agents;
using VAANI.AI;
using VAANI.Connectors;

namespace VAANI.App.Interact;

/// <summary>Typed error codes for the agents service.</summary>
public enum AgentsErrorCode
{
    None,
    InvalidRequest,
    UnknownAgent,
    Blocked,
    Cancelled,
    ModelFailed
}

public sealed record AgentDispatchRequest(string AgentId, string? Task = null, string Language = "en", bool UserConfirmed = false);

public sealed record AgentDispatchResult(bool Succeeded, AgentsErrorCode ErrorCode, string? Error, AgentRunResult? Run);

/// <param name="DeliverableMaxTokens">2026-12-14 (FW work class): the answer budget of the step that writes the deliverable (a 2-page report does not fit
/// in 384 tokens); every other step keeps 384, the policy security review 192 (its text is recorded, never shown as the result).</param>
public sealed record AgentOrchestrateRequest(string Goal, string Language = "en", int DeliverableMaxTokens = 384)
{
    /// <summary>SK 2026-12-14 (skills): the delimited, lower-authority guidance of an imported skill for this work (null = none). Added to the system text
    /// of the DELIVERABLE step only (the step that writes the result); routing and the other steps never see it.</summary>
    public string? SkillGuidance { get; init; }
}

public sealed record AgentOrchestrateResult(bool Succeeded, AgentsErrorCode ErrorCode, string? Error, MultiAgentPlanResult? Plan);

public sealed record AgentCancelResult(bool SignalSent);

public sealed record AgentRunsResult(IReadOnlyList<AgentRunResult> Runs);

public sealed class AgentsService
{
    private readonly IAgentOrchestrator _orchestrator;
    private readonly ModelRouterService _router;
    private readonly object _sync = new();
    // Wave 7 (EXD-13): every dispatch owns its cancellation source; the old single field was disposed by the next dispatch.
    private readonly HashSet<CancellationTokenSource> _dispatchRuns = [];

    public AgentsService(IAgentOrchestrator orchestrator, ModelRouterService router)
    {
        _orchestrator = orchestrator ?? throw new ArgumentNullException(nameof(orchestrator));
        _router = router ?? throw new ArgumentNullException(nameof(router));
    }

    /// <summary>agents.dispatch (legacy 1332-1349).</summary>
    public async Task<AgentDispatchResult> DispatchAsync(AgentDispatchRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.AgentId))
            return new(false, AgentsErrorCode.InvalidRequest, "agentId is required.", null);

        var task = string.IsNullOrWhiteSpace(request.Task) ? "Status check" : request.Task.Trim();
        var lang = NormalizeLanguage(request.Language);

        var own = new CancellationTokenSource();
        lock (_sync) _dispatchRuns.Add(own);
        var linked = CancellationTokenSource.CreateLinkedTokenSource(ct, own.Token);

        AgentRunResult run;
        try
        {
            run = await _orchestrator.DispatchAsync(request.AgentId.Trim(), task,
                (agent, token) => RunModelAsync(agent, task, lang, 512, token),
                request.UserConfirmed, linked.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested)
        {
            // AgentOrchestrator writes its audit row with the already-cancelled token and so throws instead of
            // recording a "Cancelled" run (flagged to Commander). Report the cancellation honestly, without a run record.
            return new(false, AgentsErrorCode.Cancelled, "Cancelled.", null);
        }
        finally
        {
            lock (_sync) _dispatchRuns.Remove(own);
            linked.Dispose();
            own.Dispose();
        }

        return Map(run);
    }

    /// <summary>agents.orchestrate (legacy 1351-1373).</summary>
    public async Task<AgentOrchestrateResult> OrchestrateAsync(AgentOrchestrateRequest request, CancellationToken ct = default)
    {
        if (request is null || string.IsNullOrWhiteSpace(request.Goal))
            return new(false, AgentsErrorCode.InvalidRequest, "goal is required.", null);

        var lang = NormalizeLanguage(request.Language);
        var plan = await _orchestrator.DecomposeAndRunAsync(request.Goal.Trim(),
            (agent, subTask, token) => RunModelAsync(agent, subTask, lang, BudgetFor(agent, subTask, request.DeliverableMaxTokens), token,
                subTask.StartsWith(AgentOrchestrator.DeliverablePrefix, StringComparison.Ordinal) ? request.SkillGuidance : null), ct).ConfigureAwait(false);

        // FX 2026-12-14 (acceptance run 3, report class: a Hinglish request got an English report): the deliverable follows the person's language
        // (script AND language, the ReplyScript check); a wrong one is rewritten ONCE by the same agent; a second miss is kept and logged (still true text)
        if (plan.Deliverable is { Length: > 0 } d && LanguageOf(lang) is { } setting && VAANI.Brain.Conversation.ReplyScript.LanguageViolates(d, setting))
        {
            var agent = plan.Steps.FirstOrDefault(s => s.AgentId == plan.DeliverableAgentId);
            string? rewritten = null;
            try
            {
                var def = new AgentDefinition(plan.DeliverableAgentId ?? "writer", agent?.AgentName ?? "Writer", "Writer", "Rewrites a finished text in the person's language.",
                    VAANI.Core.Models.PermissionTier.Level2Assist, "Active");
                rewritten = await RunModelAsync(def, VAANI.Brain.Conversation.ReplyScript.LanguageRewriteInstruction(setting) + "\n\n" + d, lang,
                    Math.Clamp(request.DeliverableMaxTokens, 384, 4096), ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { rewritten = null; }
            var ok = rewritten is { Length: > 0 } && !VAANI.Brain.Conversation.ReplyScript.LanguageViolates(rewritten, setting);
            VAANI.Diagnostics.VaaniLog.Info("work.deliverable_language", new { setting = setting.ToString(), repaired = ok });
            if (ok) plan = plan with { Deliverable = rewritten };
        }
        if (plan.Succeeded) return new(true, AgentsErrorCode.None, null, plan);
        var bad = plan.Steps.FirstOrDefault(s => s.Status != "Completed");
        var code = bad?.Status switch
        {
            "Blocked" => AgentsErrorCode.Blocked,
            "Cancelled" => AgentsErrorCode.Cancelled,
            _ => AgentsErrorCode.ModelFailed
        };
        return new(false, code, bad?.Output ?? "Plan produced no steps.", plan);
    }

    /// <summary>The answer budget of one orchestrated step: the deliverable step gets the request's budget (384..4096), the security review 192, others 384.</summary>
    public static int BudgetFor(AgentDefinition agent, string subTask, int deliverableMaxTokens) =>
        subTask.StartsWith(AgentOrchestrator.DeliverablePrefix, StringComparison.Ordinal) ? Math.Clamp(deliverableMaxTokens, 384, 4096)
        : agent.Id == "security" ? 192 : 384;

    /// <summary>agents.cancel (legacy 1375-1378). Cancels both dispatch and orchestrate runs.</summary>
    public AgentCancelResult Cancel()
    {
        CancellationTokenSource[] runs;
        lock (_sync) runs = _dispatchRuns.ToArray();
        foreach (var r in runs)
        {
            try { r.Cancel(); } catch (ObjectDisposedException) { }
        }
        _orchestrator.CancelActiveRuns();
        return new AgentCancelResult(true);
    }

    /// <summary>agents.runs (legacy 1380-1385).</summary>
    public AgentRunsResult Runs() => new(_orchestrator.GetRecentRuns());

    private async Task<string> RunModelAsync(AgentDefinition agent, string task, string lang, int maxTokens, CancellationToken ct, string? skillGuidance = null)
    {
        // today's real date (a report once said "2025"): the model never has to guess it
        var today = DateTime.Now.ToString("d MMMM yyyy", System.Globalization.CultureInfo.InvariantCulture);
        var system = $"You are {agent.Name} ({agent.Role}) inside VAANI. {agent.Description} Today's date is {today}; never write another date as today. {LanguageInstruction(lang)}";
        // SK 2026-12-14: an imported skill's method comes AFTER Vaani's own lines, marked as lower-authority data (it never grants a permission)
        if (!string.IsNullOrWhiteSpace(skillGuidance)) system += "\n\n" + skillGuidance;
        var r = await _router.RouteChatStreamAsync(
            new ChatCompletionRequest(task, system, lang, MaxTokens: maxTokens),
            _ => Task.CompletedTask, ct).ConfigureAwait(false);
        ct.ThrowIfCancellationRequested();
        if (!r.Succeeded || string.IsNullOrWhiteSpace(r.Content))
            throw new InvalidOperationException(r.ErrorMessage ?? "Model returned no content.");
        return r.Content;
    }

    private static AgentDispatchResult Map(AgentRunResult run)
    {
        if (run.Status == "Completed") return new(true, AgentsErrorCode.None, null, run);
        var code = run.Status switch
        {
            "Blocked" => AgentsErrorCode.Blocked,
            "Cancelled" => AgentsErrorCode.Cancelled,
            "Failed" when run.Output.StartsWith("Unknown agent", StringComparison.Ordinal) => AgentsErrorCode.UnknownAgent,
            _ => AgentsErrorCode.ModelFailed
        };
        return new(false, code, run.Output, run);
    }

    internal static string NormalizeLanguage(string? l) => (l ?? "en").Trim().ToLowerInvariant() switch
    {
        "hi" or "hindi" or "hi-in" => "hi",
        "hinglish" or "hi-latn" => "hinglish",
        _ => "en"
    };

    private static string LanguageInstruction(string lang) => lang switch
    {
        "hi" => "Reply in Hindi (Devanagari script), headings too; English only for technical terms and code.",
        "hinglish" => "Reply in Hinglish: Hindi sentences written in Roman letters (e.g. \"Solar energy ek saaf aur sasta source hai.\"), headings too; NOT plain English, never Devanagari. Code stays code.",
        _ => "Reply in English."
    };

    private static VAANI.Core.Models.LanguageCode? LanguageOf(string lang) => lang switch
    {
        "hi" => VAANI.Core.Models.LanguageCode.Hindi,
        "hinglish" => VAANI.Core.Models.LanguageCode.Hinglish,
        "en" => VAANI.Core.Models.LanguageCode.English,
        _ => null,
    };
}
