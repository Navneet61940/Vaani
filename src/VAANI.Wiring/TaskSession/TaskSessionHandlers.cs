// Owner 2026-12-16 (Skydive S1): session_start / session_stop. See Actions/TaskSession.cs for what a session can and cannot cover.
// session_start is Level 3 AND asks every time (a standing Level-3 grant never covers it): it hands out autonomy, so the person says yes to exactly this scope and
// time, typed when spoken below 0.80 confidence. session_stop is Level 1: ending autonomy needs no ceremony.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.TaskSessions;

public sealed class SessionStartHandler(TaskSession session) : ILocalizedActionHandler
{
    public string Name => "session_start";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "task-session";
    public bool AsksEachTime => true;
    public string Describe(ActionRequest r) =>
        $"let me do window and screen work (arrange, list, undo, scroll) for the next {Minutes(r)} minute(s) without asking each step; anything else, and every other app action, still asks first";

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        // only after the person's own yes (the executor holds an ask-each-time action until then); a call without it is refused, never run
        if (!userApproved) return Task.FromResult(new ActionHandlerResult(false, "needs the person's yes", TaskSessionText.NeedsYes(lang)));
        var info = session.Start(Minutes(r));
        return Task.FromResult(new ActionHandlerResult(true, $"session {info.Id} for {Minutes(r)} min, max {info.MaxActs} acts", TaskSessionText.Started(lang, Minutes(r), info.MaxActs)));
    }

    private static int Minutes(ActionRequest r) =>
        r.Args is not null && r.Args.TryGetValue("minutes", out var v) && int.TryParse(v, out var n) ? Math.Clamp(n, 1, TaskSession.MaxMinutes) : TaskSession.DefaultMinutes;
}

public sealed class SessionStopHandler(TaskSession session) : ILocalizedActionHandler
{
    public string Name => "session_stop";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level1Read;
    public string Actor => "task-session";
    public string Describe(ActionRequest r) => "end the task session: from now on I ask before every act again";

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var was = session.Stop("stopped");
        return Task.FromResult(was is null
            ? new ActionHandlerResult(true, "no session was running", TaskSessionText.NoneRunning(lang))
            : new ActionHandlerResult(true, $"session {was.Id} ended after {was.ActsUsed} act(s)", TaskSessionText.Stopped(lang, was.ActsUsed)));
    }
}
