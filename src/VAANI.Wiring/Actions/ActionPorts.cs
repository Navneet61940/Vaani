// Ports of the action layer (W4Ab). Small interfaces so the executor never touches the OS in tests; adapters over the existing guarded
// App services are in AppPortAdapters.cs. Nothing here decides from the user's words: handlers are selected by the planner's closed action name.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Wiring.Actions;

/// <summary>One executable action (window, screen click/type, document, sandbox ...). <see cref="Name"/> is the snake_case action name the planner emits.</summary>
public interface IActionHandler
{
    string Name { get; }
    /// <summary>Permission tier of this action (Level1Read .. Level4Sensitive). Decided by the action, never by the user's words.</summary>
    PermissionTier Tier { get; }
    /// <summary>Actor name used for the PermissionManager / Level-3 grant (e.g. "screen-agent").</summary>
    string Actor { get; }
    /// <summary>Plain English description of what would happen (also what the permission guard inspects and what the confirm request shows).</summary>
    string Describe(ActionRequest request);
    /// <summary><paramref name="userApproved"/> is true only after the user explicitly confirmed this very action.</summary>
    Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct);

    /// <summary>True when this action needs the person's own yes EVERY time, even under a Level-3 standing grant (EXB-21 / EXB-22: screen
    /// input and a provider switch are Level-4 style; without this the grant ran them unapproved and the guarded service refused them,
    /// a dead end that never asked). Default false.</summary>
    bool AsksEachTime => false;
}

/// <summary>Where a turn came from and how sure the speech-to-text engine was (EXC-07 / EXB-20). Typed = no confidence needed.</summary>
public sealed record TurnInput(bool IsVoice, double? AsrConfidence)
{
    public static TurnInput Typed { get; } = new(false, null);
    public static TurnInput Voice(double? asrConfidence) => new(true, asrConfidence);

    /// <summary>A short audit label: "typed" or "spoken (speech-to-text confidence 0.92)" / "spoken (confidence unknown)".</summary>
    public string Label => !IsVoice ? "typed"
        : PermissionManager.IsKnownConfidence(AsrConfidence)
            ? "spoken (speech-to-text confidence " + AsrConfidence!.Value.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) + ")"
            : "spoken (speech-to-text confidence unknown)";
}

/// <summary><paramref name="Spoken"/> = the sentence the person hears for this outcome, already in their language (device handlers: "Downloads folder
/// khol rahi hoon", "Mujhe Fotoshop nahi mila. Kya aapka matlab Photos tha?"). Null = the executor's generic "Done." / "I could not do that: ..." line.</summary>
public sealed record ActionHandlerResult(bool Succeeded, string Detail, string? Spoken = null)
{
    /// <summary>WT 2026-12-14 (web_form_task): a multi-step action that reached its NEXT hard gate. The executor holds this request at once as a
    /// normal confirmation (always asked, never covered by a standing grant: TurnExecutor passes mustConfirm), so each gate is her usual card with
    /// its own audit rows, TTL and voice-confidence rules. Null = nothing follows.</summary>
    public ActionRequest? FollowUp { get; init; }

    /// <summary>RF 2026-12-14 (repo_fix): long work the action starts AFTER it ran (the person's yes): the executor starts it as a normal work item
    /// (work card, progress, per-item stop, E-STOP cancels it, work record), audited as "work.start". Only honoured for a succeeded result.</summary>
    public HandlerWork? Work { get; init; }
}

/// <summary>RF 2026-12-14: background work an action hands to the executor's work list. <see cref="RunAsync"/> must honour its token.</summary>
public sealed record HandlerWork(string Title, Func<LanguageCode, Action<WorkProgress>, CancellationToken, Task<WorkRunResult>> RunAsync);

/// <summary>An <see cref="IWorkRunner"/> over one <see cref="HandlerWork"/> delegate.</summary>
public sealed class HandlerWorkRunner(HandlerWork work) : IWorkRunner
{
    public bool Supports(WorkCategory category) => true;
    public Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct) => work.RunAsync(language, report, ct);
}

/// <summary>A handler that answers in the person's language: the executor calls this overload (with the turn's language) instead of
/// <see cref="IActionHandler.RunAsync"/>.</summary>
public interface ILocalizedActionHandler : IActionHandler
{
    Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct);
}

/// <summary>The risk of ONE request when it differs from the handler's base tier: a folder outside the person's profile, a website that is not a
/// common site, an app name that only looks like an installed app. <see cref="ConfirmLine"/> = the question to ask (null = the catalogue line).</summary>
public sealed record ActionRisk(PermissionTier Tier, bool AsksEachTime, string? ConfirmLine = null, string? Description = null)
{
    /// <summary>OA decision A: set by os_do for a command whose argv is fixed by the atlas (the guard checks the free-text values on their own and a
    /// guard hit on the fixed command becomes "ask first with the exact command"; see VAANI.Security.AtlasCommandScope).</summary>
    public VAANI.Security.AtlasCommandScope? GuardScope { get; init; }
}

/// <summary>A handler whose tier depends on the request (see <see cref="ActionRisk"/>). The executor uses this risk for the permission check,
/// the confirmation question and the audit rows of that request. Must never throw and never act.</summary>
public interface IRequestRiskHandler : IActionHandler
{
    ActionRisk RiskOf(ActionRequest request, LanguageCode language);
}

/// <summary>Owner 2026-12-15 (mail): a handler that must look things up BEFORE it can ask (resolve a name in the address book, read attachment sizes,
/// check that the mail program is set up) so its card shows the exact request. The executor calls this first; a non-null answer is the honest sentence
/// why the request cannot be done as asked (nothing is held, nothing runs). Must never act.</summary>
public interface IRequestPreparingHandler : IActionHandler
{
    Task<string?> PrepareAsync(ActionRequest request, LanguageCode language, CancellationToken ct);
}

/// <summary>Owner 2026-12-15 ("screenshot lo aur email kar do"): a handler whose result may hand a FOLLOW-UP to one of these OTHER actions. The follow-up
/// is never run by the chain: it goes through the normal act path with mustConfirm (its own permission check, card and yes).</summary>
public interface IChainingHandler : IActionHandler
{
    IReadOnlyCollection<string> ChainsTo { get; }
}

/// <summary>Speech side (this machine). Each call must be idempotent and must not throw for "nothing to stop".</summary>
public interface ISpeechControl
{
    void StopSpeech();
    void StopLipSync();
    void StopListening();
}

/// <summary>Progress of a running work item. Total 0 = unknown.</summary>
public sealed record WorkProgress(int Done, int Total);

public sealed record WorkRunResult(bool Succeeded, string? Text, string? Failure);

/// <summary>Runs a work brief (research, agents, task queue ...). Must honour <c>ct</c>: cancelling it must stop the work.</summary>
public interface IWorkRunner
{
    bool Supports(WorkCategory category);
    Task<WorkRunResult> RunAsync(WorkBrief brief, LanguageCode language, Action<WorkProgress> report, CancellationToken ct);
}

/// <summary>Writes one memory. Adapter over MemoryFacade; the name clash MemoryItem (Conversation vs Core.Models) stays inside the adapter.</summary>
public interface IMemoryPort
{
    Task<ActionHandlerResult> SaveAsync(string topic, string text, CancellationToken ct);
}

/// <summary>Everything the executor needs from the outside. Null members mean "not available" and fail honestly.</summary>
public sealed record ActionPorts(
    IReadOnlyList<IActionHandler> Handlers,
    ISpeechControl? Speech,
    IServerStop? Server,
    IWorkRunner? Work,
    IMemoryPort? Memory)
{
    public static ActionPorts None { get; } = new(Array.Empty<IActionHandler>(), null, null, null, null);
}
