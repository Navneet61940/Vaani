// Owner 2026-12-17 (docs/PLAN_LIVE_MODE_2026-12-17.md): the production parts of Live Mode: the actor that runs a step on the REAL screen through ScreenActionService
// (NonDestructiveGuard + Level 4 + the backend's own password / sensitive-window refusals all still run), live_start / live_stop, the per-turn offer, the speaker.
using System.Text.RegularExpressions;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Security;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.LiveMode;

/// <summary>Runs one live step on the real screen. The person's one yes at live_start covers these steps; the always-ask list was already held by the loop.</summary>
public sealed class LiveScreenActor(ScreenActionService screen, PermissionManager permissions, Func<string, CancellationToken, Task<LiveActResult>> openApp, Func<string, CancellationToken, Task<LiveActResult>>? focusWindow = null) : ILiveActor
{
    public async Task<LiveActResult> ActAsync(LiveStep step, ScreenContext? seen, CancellationToken ct)
    {
        if (permissions.IsKillSwitchEngaged) return new LiveActResult(false, "the kill switch is on", Fatal: true);
        if (step.Do == "open_url" || (step.Do == "open_app" && LiveSites.TryUrl(step.App, out _)))
        {
            var siteUrl = step.Do == "open_url" ? (step.Text ?? "").Trim() : (LiveSites.TryUrl(step.App, out var known) ? known : "");
            if (!LiveSites.IsWebAddress(siteUrl)) return new LiveActResult(false, "that is not a web address");
            // a named website opens in the person's own browser by its address (owner 2026-12-18)
            try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(siteUrl) { UseShellExecute = true }); return new LiveActResult(true, "opened " + siteUrl); }
            catch (Exception e) { return new LiveActResult(false, "could not open " + siteUrl + ": " + e.Message); }
        }
        if (step.Do == "open_app") return await openApp(step.App ?? "", ct).ConfigureAwait(false);
        if (step.Do == "focus_window") return focusWindow is null ? new LiveActResult(false, "I cannot switch windows here") : await focusWindow(step.App ?? "", ct).ConfigureAwait(false);
        ScreenActionRequest? req = step.Do switch
        {
            "click_named" => new ScreenActionRequest(ScreenActionKind.ClickNamed, ControlName: step.Name, ExplicitUserApproved: true),
            "type" => new ScreenActionRequest(ScreenActionKind.Type, Text: step.Text, ExplicitUserApproved: true),
            "hotkey" => new ScreenActionRequest(ScreenActionKind.Hotkey, Chord: step.Chord, ExplicitUserApproved: true),
            "scroll" => new ScreenActionRequest(ScreenActionKind.Hotkey, Chord: step.Direction == "up" ? "pageup" : "pagedown", ExplicitUserApproved: true),
            "click_item" => ItemClick(step, seen),
            _ => null,
        };
        if (req is null) return new LiveActResult(false, step.Do == "click_item" ? "that item is not on the screen" : "unknown step", Fatal: false);
        var r = await screen.ExecuteAsync(req, ct).ConfigureAwait(false);
        // owner 2026-12-18 (measured: Notepad opened but "No window has the keyboard focus; nothing was typed"; Calculator "No control named Two" although the button exists: the lookup runs in the window IN FRONT, which was not the one she had just read): the window she read gets the focus first, then the step is tried once more
        if (!r.Succeeded && focusWindow is not null && r.Detail is { } d0 && (d0.Contains("keyboard focus", StringComparison.OrdinalIgnoreCase) || d0.Contains("no window to look in", StringComparison.OrdinalIgnoreCase) || d0.Contains("No control named", StringComparison.OrdinalIgnoreCase) || d0.Contains("not visible", StringComparison.OrdinalIgnoreCase)) && seen?.Window.Title is { Length: > 0 } title)
        {
            var f = await focusWindow(title.Length > 60 ? title[..60] : title, ct).ConfigureAwait(false);
            if (f.Ok) { await Task.Delay(350, ct).ConfigureAwait(false); r = await screen.ExecuteAsync(req, ct).ConfigureAwait(false); }
            else return new LiveActResult(false, $"{r.Detail} (switching to '{title}' did not work either: {f.Detail})", false);
        }
        // measured 2026-12-19: quick clicks in a row sometimes meet a moment where Windows has no front window or a window passes over the pointer ("nothing was clicked"). Nothing was pressed, so trying again a moment later is safe (up to 3 times)
        for (var again = 0; again < 3 && !r.Succeeded && r.Detail is { } d1 && (d1.Contains("changed before the click", StringComparison.OrdinalIgnoreCase) || d1.Contains("no window to look in", StringComparison.OrdinalIgnoreCase)); again++)
        { await Task.Delay(250, ct).ConfigureAwait(false); r = await screen.ExecuteAsync(req, ct).ConfigureAwait(false); }
        if (r.Succeeded) return new LiveActResult(true, r.Detail);
        // a guard refusal (destructive, password field, sensitive window) ends the goal; a missed control lets the model try another way
        var fatal = r.Refusal is GuardedRefusalKind.DestructiveRequest or GuardedRefusalKind.PermissionDenied or GuardedRefusalKind.NotConfigured;
        return new LiveActResult(false, r.Detail, fatal);
    }

    private static ScreenActionRequest? ItemClick(LiveStep step, ScreenContext? seen)
    {
        var it = seen?.Items.FirstOrDefault(i => i.Id == step.Item);
        if (it is null) return null;
        if (it.IsUia && !string.IsNullOrWhiteSpace(it.Text)) return new ScreenActionRequest(ScreenActionKind.ClickNamed, ControlName: it.Text, ControlType: it.Kind, ExplicitUserApproved: true);
        return new ScreenActionRequest(ScreenActionKind.Click, X: (int)(it.Rect.X + it.Rect.W / 2), Y: (int)(it.Rect.Y + it.Rect.H / 2), ExplicitUserApproved: true);
    }
}

public sealed class LiveCursor(ICursorReader reader) : ILiveCursor
{
    public (int X, int Y)? Position() => reader.TryGet(out var x, out var y) ? (x, y) : null;
}

/// <summary>Says a short live line through the voice output (late-bound: the runtime is built after the handlers).</summary>
public sealed class LiveVoiceSpeaker(Func<IVoiceOutput?> output, Action<string, LanguageCode>? post = null, Action<LiveNotes?>? showNotes = null) : ILiveSpeaker
{
    public void ShowNotes(LiveNotes? notes)
    {
        try { showNotes?.Invoke(notes); } catch (Exception) { /* a missing overlay never breaks the loop */ }
    }

    public void Post(string text, LanguageCode language)
    {
        if (post is null) { Say(text, language); return; }
        try { post(text, language); } catch (Exception) { /* a notice never breaks the loop */ }
    }

    public void Stop()
    {
        try { output()?.Stop(); } catch (Exception) { /* nothing to stop */ }
    }

    public void Say(string text, LanguageCode language)
    {
        var o = output();
        if (o is null || string.IsNullOrWhiteSpace(text)) return;
        VAANI.Wiring.Voice.SpeechEcho.Note(text);   // the voice loop must know she is talking: her echo is not the person
        _ = Task.Run(async () => { try { await o.SpeakAsync(text, new VoiceSpeakOptions(Language: language)).ConfigureAwait(false); } catch (Exception) { } });
    }
}

public sealed class LiveStartHandler(LiveSession session, PermissionManager permissions, LiveController? controller = null) : ILocalizedActionHandler
{
    public string Name => "live_start";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "live-mode";
    public bool AsksEachTime => false;
    public string Describe(ActionRequest r) =>
        $"look at your screen and click / type / press keys / open apps by your voice until you say stop; I still ask you first before anything risky";

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        // a PIN guards Level 4 screen control: Live Mode never runs around it
        if (permissions.IsSecondaryPinRequired) return Task.FromResult(new ActionHandlerResult(false, "a screen-control PIN is set", LiveText.PinSet(lang)));
        var minutes = Minutes(r);   // 0 = until the person stops it (the default)
        var info = session.Start(minutes);   /* the order that came with "go live" is the first goal: Live Mode starts WITH it (typed = true: already understood, no confidence floor) */ if (controller is not null && r.Args is not null && r.Args.TryGetValue("goal", out var goal) && !string.IsNullOrWhiteSpace(goal)) controller.OnUtterance(goal.Trim(), lang, null, typed: true);
        return Task.FromResult(new ActionHandlerResult(true, minutes == 0 ? $"live {info.Id} until you stop it" : $"live {info.Id} for {minutes} min", minutes == 0 ? LiveText.StartedOpen(lang) : LiveText.Started(lang, minutes, info.MaxSteps)));
    }

    private static int Minutes(ActionRequest r) =>
        r.Args is not null && r.Args.TryGetValue("minutes", out var v) && int.TryParse(v, out var n) && n > 0 ? Math.Clamp(n, 1, LiveSession.MaxMinutes) : 0;
}

public sealed class LiveStopHandler(LiveSession session, LiveController controller) : ILocalizedActionHandler
{
    public string Name => "live_stop";
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level1Read;
    public string Actor => "live-mode";
    public string Describe(ActionRequest r) => "switch Live Mode off";
    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var was = session.Current();
        controller.Stop("stopped");
        return Task.FromResult(new ActionHandlerResult(true, was is null ? "live mode was not on" : $"live {was.Id} ended after {was.StepsUsed} step(s)", LiveText.Ended(lang, "")));
    }
}

public static partial class LiveWiring
{
    [GeneratedRegex(@"\b(live\s*mode|go\s*live|live\s*screen|follow\s*my\s*voice|follow\s*me|on\s*the\s*live|screen\s*(par|pe|per)\s*(kaam|live)|meri\s*(awaaz|awaz|aawaz)|jo\s*(main|mai)\s*bol\w*)\b|लाइव|मेरी\s*आवाज़?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LiveWords();

    /// <summary>The per-turn OFFER of live_start / live_stop. The words only decide whether the offer is SHOWN; the model decides what the person wants.</summary>
    public static string? Hint(string? sentence, LiveSession session)
    {
        if (!LiveWords().IsMatch(sentence ?? "")) return null;
        var cur = session.Current();
        var line = ConversationPrompt.ActionLinePrefix + "live_start (minutes? 1-30, default 10): the person wants me to watch their screen and do things on it by their voice, step by step, until they say stop. Only when they ask for exactly that.";
        return cur is null ? line : line + "\n" + ConversationPrompt.ActionLinePrefix + $"live_stop: switch Live Mode off (it runs until {cur.EndsAt:HH:mm}, {cur.StepsUsed} of {cur.MaxSteps} steps used).";
    }

    public static Func<string, string?> WithHint(Func<string, string?>? other, LiveSession session) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, session); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var all = string.Join("\n", new[] { theirs, mine }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return all.Length == 0 ? null : all;
    };
}
