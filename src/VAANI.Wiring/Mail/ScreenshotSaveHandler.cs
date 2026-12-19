// Owner 2026-12-15 ("take a screenshot of it and attach it in an email"): screenshot_save = save a PNG of the whole screen, the window in front or a named
// window in Vaani's work folder (<data>\work\screenshots) and say the path. Level 2: it changes nothing lasting and says what it did. Secrets follow the
// screen reader's rules (VAANI.Native.Screen.WindowsScreenshotSource); the reply says plainly that the picture holds whatever was on the screen.
// With then = send_email / compose_email it hands the picture to that mail as a FOLLOW-UP (IChainingHandler): the executor holds it with mustConfirm,
// so the mail card (exact recipients, subject, attachment names / sizes) is always asked; "iska screenshot lo aur rahul ko email kar do" = ONE turn.
using System.Globalization;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.Mail;

public sealed class ScreenshotSaveHandler : ILocalizedActionHandler, IChainingHandler
{
    public const string ActionName = "screenshot_save";
    private static readonly string[] Chains = { SendEmailHandler.ActionName, ComposeEmailHandler.ActionName };
    private readonly MailServices? _s;

    public ScreenshotSaveHandler(MailServices? services) => _s = services;

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "screenshot";
    public IReadOnlyCollection<string> ChainsTo => Chains;
    public ScreenshotResult? LastResult { get; private set; }

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    public string Describe(ActionRequest r) => $"save a screenshot of {ScopeOf(r.Target).Describe} as a PNG file in Vaani's work folder";

    /// <summary>What the target asks for: empty / "screen" = the whole screen; "window" / "this" / "iska" = the window in front; else a named window.</summary>
    public static (ScreenshotRequest Request, string Describe) ScopeOf(string? target)
    {
        var t = (target ?? "").Trim().Trim('"', '\'').ToLowerInvariant();
        if (t.Length == 0 || t is "screen" or "whole screen" or "full screen" or "entire screen" or "desktop" or "all" or "poori screen" or "puri screen" or "pura screen" or "पूरी स्क्रीन" or "स्क्रीन")
            return (new ScreenshotRequest(ScreenshotScope.Screen), "the whole screen");
        if (t is "window" or "front window" or "this window" or "current window" or "active window" or "this" or "it" or "iska" or "iski" or "isko" or "yeh" or "ye" or "current"
            or "front" or "app" or "this app" or "इसका" or "इसकी" or "विंडो")
            return (new ScreenshotRequest(ScreenshotScope.FrontWindow), "the window in front");
        return (new ScreenshotRequest(ScreenshotScope.NamedWindow, target!.Trim().Trim('"', '\'')), $"the window \"{ConversationText.Clip(target, 60)}\"");
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_s?.Screens is null) return new(false, "no screen capture is connected", MailText.ShotNotConnected(lang));
        var (req, _) = ScopeOf(r.Target);
        var now = _s.Time.GetLocalNow();
        var file = Path.Combine(_s.ScreenshotFolder, "screenshot-" + now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4] + ".png");
        var shot = await _s.Screens.SaveAsync(req, file, ct).ConfigureAwait(false);
        LastResult = shot;
        if (!shot.Ok || shot.File is null) return new(false, "screenshot failed: " + shot.Error + " " + shot.Detail, MailText.ShotFailed(lang, shot));
        _s.Shots.Add(shot.File, _s.Time.GetUtcNow());
        var detail = $"saved {shot.File} ({shot.Width}x{shot.Height}, {shot.Bytes} bytes; masked {shot.MaskedPasswordFields} password field(s), {shot.MaskedSecretWords} secret word(s))"
            + (shot.Notes.Count > 0 ? "; notes: " + string.Join("; ", shot.Notes) : "");
        var result = new ActionHandlerResult(true, detail, MailText.ShotSaved(lang, shot));
        var then = Arg(r, "then").ToLowerInvariant();
        if (!Chains.Contains(then)) return result;
        // the mail that should carry it: HELD by the executor for its own card + yes (never sent from here)
        var args = new Dictionary<string, string> { ["attach"] = shot.File };
        foreach (var k in new[] { "subject", "body" }) if (Arg(r, k) is { Length: > 0 } v) args[k] = v;
        return result with { FollowUp = new ActionRequest(then, Arg(r, "to"), args) };
    }
}
