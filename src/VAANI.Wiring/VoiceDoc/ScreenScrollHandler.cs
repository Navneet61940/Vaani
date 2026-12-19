// Owner 2026-12-15 ("neeche scroll karo", "aur neeche", "upar jao"): the catalogue action screen_scroll for the window IN FRONT (the one screen_explain
// reads; Vaani's own window, terminals and tool windows are skipped, password managers / credential prompts refused).
//
// THE TIER, argued (it is decided here per request, IRequestRiskHandler):
//   1. Direct scroll = Level 2 (runs at once, says what it did). It goes through the window's OWN UI Automation ScrollPattern: no key is pressed, no
//      mouse moves, the focus and the foreground do not change and nothing in the document or the app changes - only WHICH PART is shown. It is
//      fully reversible (scrolling back shows exactly the same) and lasts nothing, like volume_up. That is the Level-2 definition of the catalogue
//      ("reversible, changes nothing lasting"), so asking "shall I scroll?" before each "aur neeche" would only make voice reading unusable.
//   2. Key fallback = Level 3, asked EVERY time (as screen_hotkey, and for the same reason): a window without a scroll pattern can only be moved by
//      INPUT, and a key goes to whatever control has the keyboard focus. In a document PageDown / the arrows only move the view or the caret, but in a
//      list, a slider, a spin box or a game they CHANGE a value, and Vaani cannot know for sure what that app does with the key. So the person hears the
//      exact keys and says yes; the keys then pass the same guards as screen_hotkey (ScreenActionService: permission + non-destructive guard; the
//      SendInput backend: interactive desktop, sensitive window, password focus, focus inside the foreground window). Vaani never presses keys into
//      her own window: the key path is offered only when the document window has the keyboard, and checked again right before the press.
using VAANI.App.Work;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.VoiceDoc;

public sealed class ScreenScrollHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "screen_scroll";
    public const string KeysWay = "keys";

    private readonly IWindowView? _view;
    private readonly ScreenActionService? _keys;
    private readonly VoiceDocState? _state;

    public ScreenScrollHandler(IWindowView? view, ScreenActionService? keys, VoiceDocState? state = null)
    {
        _view = view; _keys = keys; _state = state;
    }

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "screen-reader";

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    /// <summary>The move a target names ("down", "page_down", "pagedown", "top", "bottom" ...); null = not a move.</summary>
    public static ScrollMove? MoveOf(string? target) => (target ?? "").Trim().ToLowerInvariant().Replace("-", "_").Replace(" ", "_") switch
    {
        "down" or "neeche" or "niche" => ScrollMove.Down,
        "up" or "upar" or "uppar" => ScrollMove.Up,
        "page_down" or "pagedown" or "next_page" => ScrollMove.PageDown,
        "page_up" or "pageup" or "previous_page" => ScrollMove.PageUp,
        "top" or "start" or "begin" or "beginning" => ScrollMove.Top,
        "bottom" or "end" => ScrollMove.Bottom,
        _ => null,
    };

    public static int TimesOf(ActionRequest r) => int.TryParse(Arg(r, "times"), out var n) ? Math.Clamp(n, 1, 20) : 1;

    /// <summary>The key chord and how many presses the key path uses for a move.</summary>
    public static (string Chord, int Presses) KeysFor(ScrollMove m, int times) => m switch
    {
        ScrollMove.Down => ("down", times * 3),
        ScrollMove.Up => ("up", times * 3),
        ScrollMove.PageDown => ("pagedown", times),
        ScrollMove.PageUp => ("pageup", times),
        ScrollMove.Top => ("ctrl+home", 1),
        _ => ("ctrl+end", 1),
    };

    private static string KeysText((string Chord, int Presses) k) => k.Presses > 1 ? $"{k.Chord} x{k.Presses}" : k.Chord;

    public string Describe(ActionRequest r)
    {
        var m = MoveOf(r.Target) ?? ScrollMove.Down;
        return Arg(r, "way") == KeysWay
            ? $"press {KeysText(KeysFor(m, TimesOf(r)))} in the window in front to move its view ({m})"
            : $"scroll the window in front {m} through its own scroll control (no key press, nothing changed)";
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        if (Arg(r, "way") != KeysWay) return new ActionRisk(Tier, false, null, Describe(r));
        var m = MoveOf(r.Target) ?? ScrollMove.Down;
        return new ActionRisk(PermissionTier.Level3Execute, true, VoiceDocText.KeyConfirm(VaaniLanguage.OrDefault(language), KeysText(KeysFor(m, TimesOf(r)))), Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (MoveOf(r.Target) is not { } move) return new(false, "unknown direction '" + ConversationText.Clip(r.Target, 30) + "'", VoiceDocText.ScrollRefused(lang, lang == LanguageCode.English ? "say up, down, page down, top or bottom" : "upar, neeche, page down, sabse upar ya sabse neeche boliye"));
        var times = TimesOf(r);
        if (_view is null) return new(false, "no screen access is connected", VoiceDocText.NotConnected(lang));
        if (Arg(r, "way") == KeysWay) return await KeysAsync(r, move, times, userApproved, lang, ct).ConfigureAwait(false);

        var res = await _view.ScrollAsync(move, times, ct).ConfigureAwait(false);
        var title = ConversationText.Clip(res.Title, 60);
        if (res.Ok)
        {
            _state?.NoteScroll(move);
            return res.Moved
                ? new(true, $"scrolled '{title}' {move} ({res.Before?.ToString("0.#") ?? "?"}% -> {res.After?.ToString("0.#") ?? "?"}%)", VoiceDocText.Scrolled(lang, move, title, res.Before, res.After))
                : new(true, $"'{title}' already at that end", VoiceDocText.AtEnd(lang, move, title));
        }
        switch (res.Failure)
        {
            case ScrollFailure.NotScrollable: return new(true, $"'{title}' has nothing to scroll", VoiceDocText.NothingToScroll(lang, title));
            case ScrollFailure.NoScrollPattern when _keys is not null:
                if (!res.Foreground) return new(false, "no scroll pattern and the window does not have the keyboard", VoiceDocText.NoDirectScrollNotInFront(lang, title));
                // the key path is a separate request held for the person's yes (Level 3, asked every time; see the header)
                var args = new Dictionary<string, string>(r.Args ?? new Dictionary<string, string>()) { ["way"] = KeysWay };
                return new(true, $"'{title}' has no scroll pattern; asking before pressing keys", VoiceDocText.NoDirectScroll(lang, title)) { FollowUp = r with { Args = args } };
            case ScrollFailure.NoScrollPattern: return new(false, "no scroll pattern", VoiceDocText.NoDirectScroll(lang, title));
            default: return new(false, res.Error ?? "the scroll failed", VoiceDocText.ScrollRefused(lang, res.Error ?? "?"));
        }
    }

    private async Task<ActionHandlerResult> KeysAsync(ActionRequest r, ScrollMove move, int times, bool userApproved, LanguageCode lang, CancellationToken ct)
    {
        if (_keys is null) return new(false, "no key input is available", VoiceDocText.NotConnected(lang));
        var keys = KeysFor(move, times);
        if (!userApproved) return new(false, "pressing keys needs the person's yes", VoiceDocText.ScrollRefused(lang, lang == LanguageCode.English ? "pressing keys needs your yes" : "keys dabane ke liye aapki haan chahiye"));
        // checked again right before the press: the document window must still have the keyboard (never Vaani's own window)
        if (!await _view!.HasKeyboardAsync(ct).ConfigureAwait(false))
            return new(false, "the document window no longer has the keyboard", VoiceDocText.NoDirectScrollNotInFront(lang, lang == LanguageCode.English ? "the window" : "woh window"));
        string title = "";
        for (var i = 0; i < keys.Presses; i++)
        {
            ct.ThrowIfCancellationRequested();
            var o = await _keys.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Hotkey, 0, 0, null, true, Chord: keys.Chord), ct).ConfigureAwait(false);
            if (!o.Succeeded) return new(false, $"{o.Refusal}: {o.Detail}", VoiceDocText.ScrollRefused(lang, o.Detail));
            title = o.ActiveWindowTitle;
        }
        _state?.NoteScroll(move);
        return new(true, $"pressed {KeysText(keys)} in '{title}'", VoiceDocText.KeysPressed(lang, KeysText(keys), ConversationText.Clip(title, 60)));
    }
}
