// Owner 2026-12-15 (Live Preview, "all of it by voice"): preview_show / preview_hide (ActionCatalog.Contextual, Level 2: a window of Vaani's own that
// changes nothing; runs at once and says what it did). preview_show opens (or enlarges: args size=large) the Live Preview window beside the person
// WITHOUT taking the focus; its target may name the project folder / page, or the project's local dev-server URL that the person started (never a
// server Vaani starts, never a non-local address). preview_hide closes it. Without a shell window (tests, headless) both say so honestly.
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.Preview;

public static class PreviewText
{
    public static string L(LanguageCode l, string en, string hi, string hing) => l switch { LanguageCode.English => en, LanguageCode.Hindi => hi, _ => hing };

    public static string Offer(LanguageCode l, string title) => L(l,
        $"I started the code work on {title}. Would you like a live preview? Say \"show preview\".",
        $"{title} पर कोड का काम शुरू हो गया। क्या लाइव प्रीव्यू देखना है? \"प्रीव्यू दिखाओ\" कहिए।",
        $"{title} par code ka kaam shuru ho gaya. Live preview dekhna hai? \"preview dikhao\" boliye.");

    public static string NoWindow(LanguageCode l) => L(l,
        "The live preview window is not available here (Vaani's window is not running in this mode).",
        "लाइव प्रीव्यू विंडो यहाँ उपलब्ध नहीं है (इस मोड में Vaani की विंडो नहीं चल रही)।",
        "Live preview window yahan available nahi hai (is mode mein Vaani ki window nahi chal rahi).");

    public static string NotOpened(LanguageCode l) => L(l,
        "The live preview window could not be opened.", "लाइव प्रीव्यू विंडो खुल नहीं पाई।", "Live preview window khul nahi paayi.");

    public static string Refused(LanguageCode l, string why) => L(l,
        $"I cannot show that in the preview: {why}.", $"यह प्रीव्यू में नहीं दिखा सकती: {why}।", $"Yeh preview mein nahi dikha sakti: {why}.");

    public static string Shown(LanguageCode l, LivePreviewState s, bool large)
    {
        var what = s.Running ? L(l, $"the code work on {s.Title} is shown live; the page reloads after every change",
                $"{s.Title} पर चल रहा कोड का काम लाइव दिख रहा है; हर बदलाव के बाद पेज अपने आप रीलोड होगा",
                $"{s.Title} par chal raha code ka kaam live dikh raha hai; har badlav ke baad page apne aap reload hoga")
            : s.Root is null ? L(l, "no code work is running right now; as soon as one starts it shows up there",
                "अभी कोई कोड का काम नहीं चल रहा; जैसे ही शुरू होगा, वहीं दिखेगा",
                "abhi koi code ka kaam nahi chal raha; jaise hi shuru hoga, wahin dikhega")
            : s.LiveKind == PreviewLiveKind.None ? L(l, $"the folder {s.Title} is shown (it has no web page; the changed files and the last test appear there)",
                $"{s.Title} फ़ोल्डर दिख रहा है (इसमें कोई वेब पेज नहीं है; बदली फ़ाइलें और आख़िरी टेस्ट वहाँ दिखेंगे)",
                $"{s.Title} folder dikh raha hai (ismein koi web page nahi hai; badli files aur aakhri test wahan dikhenge)")
            : L(l, $"{s.Title} is shown live ({Describe(s)})", $"{s.Title} लाइव दिख रहा है ({Describe(s)})", $"{s.Title} live dikh raha hai ({Describe(s)})");
        return large
            ? L(l, $"I made the live preview window large: {what}.", $"लाइव प्रीव्यू विंडो बड़ी कर दी: {what}।", $"Live preview window badi kar di: {what}.")
            : L(l, $"I opened the live preview beside you without taking your focus: {what}.",
                $"लाइव प्रीव्यू आपके साथ खोल दिया, फ़ोकस आपके पास ही है: {what}।",
                $"Live preview aapke saath khol diya, focus aapke paas hi hai: {what}.");
    }

    private static string Describe(LivePreviewState s) => s.LiveUri is { } u ? (u.IsFile ? Path.GetFileName(u.LocalPath) : u.ToString()) : "";

    public static string Hidden(LanguageCode l, bool wasShown) => wasShown
        ? L(l, "I closed the live preview.", "लाइव प्रीव्यू बंद कर दिया।", "Live preview band kar diya.")
        : L(l, "The live preview is already closed.", "लाइव प्रीव्यू पहले से बंद है।", "Live preview pehle se band hai.");
}

public sealed class PreviewShowHandler(LivePreviewHub? hub, string? dataRoot = null) : ILocalizedActionHandler
{
    public const string ActionName = "preview_show";
    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "preview";
    public LivePreviewHub? Hub => hub;

    public string Describe(ActionRequest r) => "open Vaani's own Live Preview window (no focus change) for the code work"
        + (string.IsNullOrWhiteSpace(r.Target) ? "" : " or '" + ConversationText.Clip(r.Target, 120) + "'");

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    /// <summary>"large" / "big" / "bada" / "full" / "max..." in args.size (or the target) = the large window.</summary>
    public static bool WantsLarge(ActionRequest r)
    {
        var size = r.Args is not null && r.Args.TryGetValue("size", out var v) ? v ?? "" : "";
        return System.Text.RegularExpressions.Regex.IsMatch(size, @"(?i)\b(large|big|bigger|bada|badi|bara|full|max\w*)\b|बड़ा|बड़ी");
    }

    /// <summary>What the target names: a local URL, a path, or nothing usable (placeholders like "current" / "preview" / "this page").</summary>
    public static (Uri? Url, string? Path) ParseTarget(string? target)
    {
        var t = (target ?? "").Trim().Trim('"', '\'');
        if (t.Length == 0) return (null, null);
        if (t.StartsWith("localhost", StringComparison.OrdinalIgnoreCase) || t.StartsWith("127.0.0.1", StringComparison.Ordinal)) t = "http://" + t;
        if (t.Contains("://", StringComparison.Ordinal)) return (LivePreviewHub.IsLocalUrl(t, out var u) ? u : null, t.StartsWith("file://", StringComparison.OrdinalIgnoreCase) ? new Uri(t).LocalPath : null);
        if (System.Text.RegularExpressions.Regex.IsMatch(t, @"^[A-Za-z]:[\\/]") || t.StartsWith(@"\\", StringComparison.Ordinal)) return (null, t);
        return (null, null);
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (hub is null || !hub.Window.Attached) return Task.FromResult(new ActionHandlerResult(false, "no preview window in this mode", PreviewText.NoWindow(lang)));
        var raw = (r.Target ?? "").Trim();
        var (url, path) = ParseTarget(raw);
        if (url is null && raw.Contains("://", StringComparison.Ordinal) && path is null)
            return Task.FromResult(new ActionHandlerResult(false, "not a local dev-server address", PreviewText.Refused(lang,
                PreviewText.L(lang, "only a local dev-server address on this PC (http://localhost:PORT) can be shown",
                    "सिर्फ़ इसी PC का लोकल dev-server पता (http://localhost:PORT) दिखा सकती हूँ", "sirf isi PC ka local dev-server address (http://localhost:PORT) dikha sakti hoon"))));
        if (url is not null && hub.UseDevServer(url.ToString(), out var whyUrl) is null)
            return Task.FromResult(new ActionHandlerResult(false, "refused: " + whyUrl, PreviewText.Refused(lang, whyUrl)));
        if (path is not null && hub.Watch(path, dataRoot, out var whyPath) is null)
            return Task.FromResult(new ActionHandlerResult(false, "refused: " + whyPath, PreviewText.Refused(lang, whyPath)));
        // a "large" the person did not ask for is not done (live 2026-12-15: the planner added size large to a plain "preview dikhao")
        var large = WantsLarge(r) && (hub.LastAsk is not { } ask || PreviewWiring.AsksLarge(ask));
        if (!hub.Window.Send(large ? PreviewWindowCommand.ShowLarge : PreviewWindowCommand.Show))
            return Task.FromResult(new ActionHandlerResult(false, "the preview window did not open", PreviewText.NotOpened(lang)));
        var s = hub.Current;
        VAANI.Diagnostics.VaaniLog.Info("preview.show", new { large, live = s.LiveKind.ToString(), running = s.Running });
        return Task.FromResult(new ActionHandlerResult(true, "live preview shown" + (large ? " (large)" : "") + (s.Root is null ? "" : " for " + s.Root), PreviewText.Shown(lang, s, large)));
    }
}

public sealed class PreviewHideHandler(LivePreviewHub? hub) : ILocalizedActionHandler
{
    public const string ActionName = "preview_hide";
    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "preview";
    public string Describe(ActionRequest r) => "close Vaani's own Live Preview window";
    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (hub is null || !hub.Window.Attached) return Task.FromResult(new ActionHandlerResult(false, "no preview window in this mode", PreviewText.NoWindow(lang)));
        var was = hub.Window.Shown;
        if (was && !hub.Window.Send(PreviewWindowCommand.Hide))
            return Task.FromResult(new ActionHandlerResult(false, "the preview window did not close", PreviewText.L(lang, "The live preview window did not close.", "लाइव प्रीव्यू विंडो बंद नहीं हुई।", "Live preview window band nahi hui.")));
        return Task.FromResult(new ActionHandlerResult(true, was ? "live preview closed" : "live preview was not open", PreviewText.Hidden(lang, was)));
    }
}
