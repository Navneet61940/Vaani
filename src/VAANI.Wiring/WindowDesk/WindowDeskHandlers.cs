// Owner 2026-12-15 (Window Desk + Work Trail): the five catalogue actions window_list, window_arrange, work_back, work_forward, work_trail.
// THE TIER, argued: arranging windows only changes WHERE they sit. It sends nothing to another app, closes nothing, changes nothing in any document, and
// work_back undoes it exactly (same Level-2 argument as screen_scroll in ScreenScrollHandler.cs). So Level 2 (runs at once and says what it did); the
// listings are Level 1. Sensitive windows and Vaani's own windows are never listed or moved (WindowDeskService.IsHidden). Selected only by the
// planner's closed action name; the arguments are data.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.WindowDesk;

public abstract class WindowDeskHandlerBase : ILocalizedActionHandler
{
    protected readonly WindowDeskService Svc;
    protected WindowDeskHandlerBase(WindowDeskService svc) => Svc = svc;

    public abstract string Name { get; }
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "window-desk";
    public abstract string Describe(ActionRequest r);

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);
    public abstract Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct);

    protected static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";
    protected static int? IntArg(ActionRequest r, string key) => int.TryParse(Arg(r, key), out var n) ? n : null;
    protected static int Times(ActionRequest r) => Math.Clamp(IntArg(r, "times") ?? 1, 1, 10);
}

public sealed class WindowListHandler(WindowDeskService svc) : WindowDeskHandlerBase(svc)
{
    public override string Name => "window_list";
    private static bool Popups(ActionRequest r) => r.Target?.Trim().ToLowerInvariant() is "popups" or "popup" or "dialogs" or "dialog";
    public override string Describe(ActionRequest r) => Popups(r) ? "list the open pop-ups and dialogs (read only)" : "list the open windows (read only)";

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var popups = Popups(r);
        var list = await Task.Run(() => Svc.List(popups), ct).ConfigureAwait(false);
        return new(true, $"{list.Count} window(s)" + (popups ? " (pop-ups)" : ""), WindowDeskText.Listed(lang, list, popups));
    }
}

public sealed class WindowArrangeHandler(WindowDeskService svc) : WindowDeskHandlerBase(svc)
{
    public override string Name => "window_arrange";
    public override string Describe(ActionRequest r) => $"place windows on the screen ({ConversationText.Clip(r.Target, 20)}); undone by work_back, nothing is closed or typed";

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var monitorArg = Arg(r, "monitor");
        int? monitor = null;
        if (monitorArg.Length > 0)
        {
            if (!int.TryParse(monitorArg, out var m) || m < 1) return new(false, "bad monitor '" + ConversationText.Clip(monitorArg, 20) + "'", WindowDeskText.ArrangeFailed(lang, new ArrangeOutcome(false, DeskError.BadMonitor, "", Array.Empty<WindowLine>(), false, "1, 2 ...")));
            monitor = m;
        }
        var o = await Task.Run(() => Svc.Arrange(r.Target, Arg(r, "windows"), IntArg(r, "count"), monitor), ct).ConfigureAwait(false);
        return o.Ok
            ? new(true, $"{o.Layout}: {o.Lines.Count(l => l.Outcome != TrailOutcome.Failed)} window(s)", WindowDeskText.Arranged(lang, o))
            : new(false, $"{o.Error}", WindowDeskText.ArrangeFailed(lang, o));
    }
}

public sealed class WorkBackHandler(WindowDeskService svc) : WindowDeskHandlerBase(svc)
{
    public override string Name => "work_back";
    public override string Describe(ActionRequest r) => "undo my last window changes (go back in the work trail); apps I opened stay open";

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var m = await Task.Run(() => Svc.Trail.Back(Times(r)), ct).ConfigureAwait(false);
        return new(m.Ok, m.Ok ? $"went back {m.Moved} step(s)" : m.Detail, WindowDeskText.Moved(lang, true, m));
    }
}

public sealed class WorkForwardHandler(WindowDeskService svc) : WindowDeskHandlerBase(svc)
{
    public override string Name => "work_forward";
    public override string Describe(ActionRequest r) => "redo what I just undid (go forward in the work trail)";

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var m = await Task.Run(() => Svc.Trail.Forward(Times(r)), ct).ConfigureAwait(false);
        return new(m.Ok, m.Ok ? $"went forward {m.Moved} step(s)" : m.Detail, WindowDeskText.Moved(lang, false, m));
    }
}

public sealed class WorkTrailHandler(WindowDeskService svc) : WindowDeskHandlerBase(svc)
{
    public override string Name => "work_trail";
    public override string Describe(ActionRequest r) => "tell what I did with the windows and where I am in it (read only)";

    public override Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var v = Svc.Trail.View();
        return Task.FromResult(new ActionHandlerResult(true, $"{v.Total} step(s), at {v.Cursor}", WindowDeskText.Trail(lang, v)));
    }
}
