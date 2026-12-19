// WT 2026-12-14: the catalogue action web_form_task (ActionCatalog.Contextual). Vaani does EVERY browser step herself (open, read, type, select,
// tick, press); the person only answers her questions. How the hard gates reach the person: the engine stops at a gate, this handler returns the
// result with a FollowUp request ("continue", gate = id); the TurnExecutor holds that request at once (mustConfirm) and shows her normal
// confirmation card with the gate's question (RiskOf below: Level 3, asked every time, the exact data in the question, FIELD NAMES only in the
// description the permission guard and the audit see). The person's yes runs the handler again with userApproved = true for THAT gate; a no
// runs nothing; no answer = the question expires and the task waits (nothing is ever auto-approved).
// Targets: an https page (or a site name) = start there; "current" = the page in the browser window in front; "continue" (+ field / value =
// the answer to her question, + gate = the step asked); "stop" = end the task. facts_from = import the person's details from a file first (asked).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.WebTasks;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.WebTasks;

public sealed class WebFormTaskHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "web_form_task";

    private readonly WebFormEngine? _engine;
    private readonly WebFactsStore? _facts;
    private readonly bool _allowLoopbackHttp;

    public WebFormTaskHandler(WebFormEngine? engine, WebFactsStore? facts, bool allowLoopbackHttp = false)
    {
        _engine = engine;
        _facts = facts;
        _allowLoopbackHttp = allowLoopbackHttp;
    }

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "web-task";
    public WebFormEngine? Engine => _engine;

    private enum Mode { Start, Current, Continue, Answer, Stop, Invalid }

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    private static Mode ModeOf(ActionRequest r)
    {
        var t = (r.Target ?? "").Trim().ToLowerInvariant();
        if (t is "stop" or "cancel" or "band karo" or "rok do" or "close") return Mode.Stop;
        if (t is "continue" or "resume" or "next" or "aage" or "aage badho" or "done" or "ho gaya")
            return Arg(r, "value").Length > 0 || Arg(r, "field").Length > 0 ? Mode.Answer : Mode.Continue;
        if (t is "current" or "this page" or "is page" or "yeh page" or "current page" or "this") return Mode.Current;
        return t.Length == 0 ? Mode.Invalid : Mode.Start;
    }

    /// <summary>The address a start request names: https (or a bare site name), or plain http on the loopback address when the host allows it.</summary>
    public Uri? StartUri(ActionRequest r, out string? why)
    {
        why = null;
        var t = (r.Target ?? "").Trim();
        if (_allowLoopbackHttp && Uri.TryCreate(t, UriKind.Absolute, out var lu) && lu.IsLoopback && lu.Scheme == Uri.UriSchemeHttp) return lu;
        var w = WebTargets.Resolve(t);
        if (!w.Ok || w.Uri is null) { why = w.Reason; return null; }
        return w.Uri;
    }

    private static BrowserChoice BrowserOf(ActionRequest r) => Arg(r, "browser").ToLowerInvariant() switch
    {
        "chrome" or "google chrome" => BrowserChoice.Chrome,
        "edge" or "microsoft edge" or "msedge" => BrowserChoice.Edge,
        "current" => BrowserChoice.Current,
        _ => BrowserChoice.Default,
    };

    public string Describe(ActionRequest r)
    {
        var import = Arg(r, "facts_from");
        var lead = import.Length > 0 ? $"import the person's details (names, contact, team) from the file {ConversationText.Clip(import, 120)} into Vaani's encrypted profile; then " : "";
        var site = _engine?.Session?.Site ?? "the site";
        return lead + ModeOf(r) switch
        {
            Mode.Start => $"{(BrowserOf(r) == BrowserChoice.Current ? "use the browser window that already shows" : "open")} {(StartUri(r, out _)?.Host ?? ConversationText.Clip(r.Target, 60))}{(Arg(r, "event") is { Length: > 0 } ev ? " for the event '" + ConversationText.Clip(ev, 60) + "'" : "")} and read its form (nothing is typed, ticked or sent without the person's yes)",
            Mode.Current => "read the form in the browser window in front (nothing is typed, ticked or sent without the person's yes)",
            Mode.Continue => _engine?.PendingGate is { } g ? g.AuditLine : $"continue the web form task on {site} (read the page again)",
            Mode.Answer => $"use the person's answer for the form field '{WebPageGuard.Clean(Arg(r, "field"), 60)}' on {site}",
            Mode.Stop => $"stop the web form task on {site}",
            _ => "a web form task without a page",
        };
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var import = Arg(r, "facts_from");
        if (import.Length > 0)
            return new ActionRisk(PermissionTier.Level3Execute, true, WebTaskText.L(lang,
                $"Shall I import your details (name, email, phone, organisation, role, GitHub / LinkedIn links, team) from {ConversationText.Clip(import, 80)}? They stay only on this PC, encrypted in your profile.",
                $"क्या मैं {ConversationText.Clip(import, 80)} से आपकी जानकारी (नाम, ईमेल, फ़ोन, संस्था, भूमिका, GitHub / LinkedIn लिंक, टीम) import कर लूँ? यह सिर्फ़ इस PC पर, आपकी प्रोफ़ाइल में encrypted रहेगी।",
                $"Kya main {ConversationText.Clip(import, 80)} se aapki details (naam, email, phone, organisation, role, GitHub / LinkedIn links, team) import kar loon? Yeh sirf is PC par, aapke profile mein encrypted rahengi."), Describe(r));
        if (ModeOf(r) == Mode.Continue && _engine?.PendingGate is { } g)
        {
            var asked = Arg(r, "gate");
            if (asked.Length == 0 || string.Equals(asked, g.Id, StringComparison.Ordinal))
                return new ActionRisk(PermissionTier.Level3Execute, true, g.Question(lang), g.AuditLine);
        }
        return new ActionRisk(Tier, false, null, Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_engine is null)
            return new(false, "web tasks are not connected", WebTaskText.L(lang, "Filling web forms is not connected in this Vaani.", "इस Vaani में वेब फ़ॉर्म भरना जुड़ा नहीं है।", "Is Vaani mein web form bharna connected nahi hai."));
        var lead = new List<string>();
        var import = Arg(r, "facts_from");
        if (import.Length > 0)
        {
            // defence in depth: reading a file and keeping its details needs the yes the executor asked for (RiskOf)
            if (!userApproved) return new(false, "importing details needs the person's yes", WebTaskText.L(lang, "Importing your details needs your yes first, so I did nothing.", "आपकी जानकारी import करने के लिए पहले आपकी हाँ चाहिए, मैंने कुछ नहीं किया।", "Aapki details import karne ke liye pehle aapki haan chahiye, maine kuch nahi kiya."));
            if (_facts is null) return new(false, "no details store", WebTaskText.L(lang, "My details store is not connected.", "मेरा जानकारी-भंडार जुड़ा नहीं है।", "Mera details store connected nahi hai."));
            var rep = _facts.ImportFrom(import);
            if (rep.Error is { } e && rep.Imported.Count == 0)
                return new(false, "import failed: " + e, WebTaskText.L(lang, $"I could not import your details: {e}.", $"मैं आपकी जानकारी import नहीं कर पाई: {e}।", $"Main aapki details import nahi kar paayi: {e}."));
            lead.Add(WebTaskText.L(lang,
                $"I imported: {string.Join(", ", rep.Imported.Select(WebFacts.LabelOf))}{(rep.Ignored.Count > 0 ? $" (left out, not details: {string.Join(", ", rep.Ignored.Take(8))})" : "")}.",
                $"मैंने import किया: {string.Join(", ", rep.Imported.Select(WebFacts.LabelOf))}{(rep.Ignored.Count > 0 ? $" (छोड़ा, ये जानकारी नहीं: {string.Join(", ", rep.Ignored.Take(8))})" : "")}।",
                $"Maine import kiya: {string.Join(", ", rep.Imported.Select(WebFacts.LabelOf))}{(rep.Ignored.Count > 0 ? $" (chhoda, yeh details nahi: {string.Join(", ", rep.Ignored.Take(8))})" : "")}."));
            if (ModeOf(r) is Mode.Invalid or Mode.Continue && _engine.Session is null) return Result(new WebStep(true, "", "imported", WebTaskState.Closed), lead, lang);
        }

        WebStep step;
        switch (ModeOf(r))
        {
            case Mode.Stop:
                step = await _engine.CloseAsync(lang, ct).ConfigureAwait(false);
                break;
            case Mode.Answer:
                step = await _engine.AnswerAsync(Arg(r, "field"), Arg(r, "value"), lang, ct).ConfigureAwait(false);
                break;
            case Mode.Continue:
                step = await _engine.ContinueAsync(Arg(r, "gate") is { Length: > 0 } gid ? gid : null, userApproved, lang, ct).ConfigureAwait(false);
                break;
            case Mode.Current:
                step = await _engine.StartAsync(null, BrowserChoice.Current, lang, ct, Arg(r, "event")).ConfigureAwait(false);
                break;
            case Mode.Start:
                var uri = StartUri(r, out var why);
                if (uri is null) return new(false, "bad address: " + why, WebTaskText.L(lang, $"I cannot use that address: {why}.", $"यह पता मैं इस्तेमाल नहीं कर सकती: {why}।", $"Yeh address main use nahi kar sakti: {why}."));
                step = await _engine.StartAsync(uri, BrowserOf(r), lang, ct, Arg(r, "event")).ConfigureAwait(false);
                break;
            default:
                return new(false, "no page given", WebTaskText.L(lang, "Which page should I fill? Tell me the web address.", "कौन सा पेज भरूँ? वेब पता बताइए।", "Kaunsa page bharun? Web address bata dein."));
        }
        return Result(step, lead, lang);
    }

    private static ActionHandlerResult Result(WebStep step, List<string> lead, LanguageCode lang)
    {
        var spoken = string.Join("\n", lead.Append(step.Spoken).Where(t => !string.IsNullOrWhiteSpace(t)));
        if (spoken.Length == 0) spoken = WebTaskText.L(lang, "Next step:", "अगला कदम:", "Agla step:");
        var follow = step.Gate is { } g
            ? new ActionRequest(ActionName, "continue", new Dictionary<string, string> { ["gate"] = g.Id })
            : null;
        return new ActionHandlerResult(step.Ok, step.Detail, spoken) { FollowUp = follow };
    }
}
