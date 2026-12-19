// "news is a small task, why does she go to the cloud brain; only large work (app, long research) goes there, the self mind does the rest".
// The self brain gets the sentence FIRST (a BrainLadder whose hosting rung is skipped); only when it cannot give a usable plan does the sentence go on to the
// normal ladder (hosting first). No lead-in line is spoken when the self brain answers: nothing failed.
namespace VAANI.Brain.SelfBrain;

using VAANI.Brain.Conversation;

public sealed class SelfFirstPlanner : IConversationPlanner
{
    private static readonly HashSet<string> Usable = new(StringComparer.Ordinal)
    {
        "selfbrain:reply", "selfbrain:ask", "selfbrain:search", "selfbrain:act", "selfbrain:claim_repaired", "selfbrain:claimed_search",
        "selfbrain:serious_refused", "selfbrain:volume_without_cue", "selfbrain:act_rejected", "web:search", "web:offered",
    };

    private readonly IConversationPlanner _selfOnly, _full;
    public Action<string>? OnStep { get; init; }

    /// <param name="selfOnly">A ladder whose first rung always misses (so it runs the self brain at once).</param>
    /// <param name="full">The normal ladder (hosting first, then the self brain).</param>
    public SelfFirstPlanner(IConversationPlanner selfOnly, IConversationPlanner full) { _selfOnly = selfOnly; _full = full; }

    /// <summary>The terminal step of a ladder run is a real answer of the self brain (not a failure, a final question or "nothing").</summary>
    public static bool Answered(PlannerResult r) => r.Plan is not null && r.LadderSteps.Count > 0 && Usable.Contains(r.LadderSteps[^1]);

    public async Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct)
    {
        var r = await _selfOnly.PlanAsync(userText, context, ct).ConfigureAwait(false);
        if (r.Error == PlannerErrors.Cancelled || ct.IsCancellationRequested) return r;
        if (Answered(r)) { OnStep?.Invoke("selffirst.answered"); return r with { LeadIn = null }; }
        OnStep?.Invoke("selffirst.to_full_ladder");
        return await _full.PlanAsync(userText, context, ct).ConfigureAwait(false);
    }
}

/// <summary>A planner that never answers: the first rung of a self-first ladder.</summary>
public sealed class SkippedPlanner : IConversationPlanner
{
    public Task<PlannerResult> PlanAsync(string userText, ConversationContext context, CancellationToken ct) => Task.FromResult(new PlannerResult(null, PlannerErrors.NoModel));
}
