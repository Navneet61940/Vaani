// WT 2026-12-14: THE WEB FORM TASK. Vaani reads the page in the person's browser, maps the form's fields to the person's facts and fills it,
// step by step, and takes NO irreversible step alone. HARD GATES (each one is a WebGate the executor shows as her normal confirmation card,
// with plain words and the exact data; the engine continues only through ContinueAsync after the person's yes for THAT gate):
//   (a) FillPersonal  before the first typed personal value on a new site (the whole batch, every value shown)
//   (b) Consent       before ticking ANY terms / consent / privacy box (one box per question); a marketing / newsletter box is NEVER ticked
//                     unless the person's facts allow it, and one the site pre-ticked is unticked (reversible, in the person's favour)
//   (c) Click         before EVERY submit / register / confirm / apply / next click, naming the button and the data the page then sends
//   (d) a login wall, password, one-time code, CAPTCHA or payment field = STOP: the person does it himself and says "done" (Resume gate);
//       Vaani never types, solves or clicks there. A page outside the task's allow-list = STOP and ask (AllowHost gate).
// A required field Vaani has no fact for = ONE concrete question (AnswerAsync carries the person's answer); nothing is invented.
// The yes is bound to the page it was asked on: when the page changed after the question (other fields, other values), the yes is NOT used and
// the new question is asked. The person absent = the task WAITS (the executor's question expires; nothing is auto-approved; after
// SessionIdle the task closes as "form shown but not submitted").
// Every step is audited through IWebTaskAudit with the site and FIELD NAMES only (never a value).
using System.Diagnostics;
using VAANI.Core.Models;

namespace VAANI.Brain.WebTasks;

public enum WebGateKind { FillPersonal, Consent, Click, AllowHost, Resume }
public enum WebBlockKind { Login, Password, Otp, Captcha, Payment, OffDomain, AccessibilityOff, Unreadable }
public enum WebTaskState { Running, AwaitingGate, AwaitingAnswer, Registered, NotSubmitted, Failed, Expired, Closed }

/// <summary>One value to type / select. <see cref="Value"/> is the person's data: shown to the person only, never audited or logged.</summary>
public sealed record WebFill(WebField Field, string FactKey, string Value);

/// <summary>A hard gate waiting for the person's yes. <see cref="Fingerprint"/> = the page state it was asked on (labels + values / ticks).</summary>
public sealed record WebGate(string Id, WebGateKind Kind, string Host, string PageKey, string Fingerprint)
{
    public IReadOnlyList<WebFill> Fills { get; init; } = Array.Empty<WebFill>();
    public WebField? Target { get; init; }
    public IReadOnlyList<string> Summary { get; init; } = Array.Empty<string>();
    public string? NewHost { get; init; }
    /// <summary>For a Click gate on a page with one button per card: the card (event) the button belongs to.</summary>
    public string? Card { get; init; }
    public WebBlockKind? Block { get; init; }
    /// <summary>Labels of the blocker fields the person handles himself (password / code / CAPTCHA) for a Resume gate.</summary>
    public IReadOnlyList<string> PersonFields { get; init; } = Array.Empty<string>();

    /// <summary>The question for the confirmation card (contains the person's values: screen / voice only).</summary>
    public string Question(LanguageCode l) => Kind switch
    {
        WebGateKind.FillPersonal => WebTaskText.FillGate(l, Host, Fills),
        WebGateKind.Consent => WebTaskText.ConsentGate(l, Host, Target!),
        WebGateKind.Click => WebTaskText.ClickGate(l, Host, Target!, Summary, Card),
        WebGateKind.AllowHost => WebTaskText.AllowHostGate(l, Host, NewHost ?? "?"),
        _ => WebTaskText.ResumeQuestion(l, Block ?? WebBlockKind.Login),
    };

    /// <summary>The audit / permission-guard description: site, gate and FIELD NAMES only (never a value).</summary>
    public string AuditLine => Kind switch
    {
        WebGateKind.FillPersonal => $"web form on {Host}: fill {Fills.Count} field(s) with the person's details ({string.Join(", ", Fills.Select(f => WebPageGuard.Clean(f.Field.Label, 40)))})",
        WebGateKind.Consent => $"web form on {Host}: tick the box '{WebPageGuard.Clean(Target?.Label, 80)}'",
        WebGateKind.Click => $"web form on {Host}: press the button '{WebPageGuard.Clean(Target?.Label, 40)}'{(Card is null ? "" : " of the card '" + WebPageGuard.Clean(Card, 50) + "'")} ({Summary.Count} value line(s) on the page)",
        WebGateKind.AllowHost => $"web form task: continue on {NewHost} (left {Host})",
        _ => $"web form on {Host}: continue after the person handled a {Block?.ToString().ToLowerInvariant() ?? "blocker"} step himself",
    };
}

/// <summary>A required field Vaani needs the person's answer for.</summary>
public sealed record WebQuestion(WebField Field, IReadOnlyList<string> Options, string Host)
{
    public string Text(LanguageCode l) => WebTaskText.Question(l, Host, Field, Options);
}

/// <summary>What one engine call ended with. <see cref="Spoken"/> may contain the person's values (screen / voice only); <see cref="Detail"/> never does.</summary>
public sealed record WebStep(bool Ok, string Spoken, string Detail, WebTaskState State)
{
    public WebGate? Gate { get; init; }
    public WebQuestion? Question { get; init; }
}

/// <summary>Step audit (names only). The wiring writes these rows to the hash-chained audit log.</summary>
public interface IWebTaskAudit
{
    Task RecordAsync(string step, string outcome, string site, string detail, CancellationToken ct);
}

public sealed class WebEngineOptions
{
    /// <summary>A task with no activity for this long is closed (nothing is sent; the result is "shown but not submitted").</summary>
    public TimeSpan SessionIdle { get; init; } = TimeSpan.FromMinutes(30);
    /// <summary>How long Vaani waits for a page to settle / to change after a click.</summary>
    public TimeSpan PageWait { get; init; } = TimeSpan.FromSeconds(15);
    public TimeSpan Poll { get; init; } = TimeSpan.FromMilliseconds(400);
    public int MaxRounds { get; init; } = 16;
    public bool AllowLoopbackHttp { get; init; }
    /// <summary>Where screenshots go: (task id, "before" | "after") -> a .png path. Null = no screenshots.</summary>
    public Func<string, string, string?>? ScreenshotPath { get; init; }
}

/// <summary>The state of one task (names only in <see cref="Log"/>; values live only in the facts and in pending gates).</summary>
public sealed class WebFormSession
{
    internal WebFormSession(string id, Uri start, WebSitePolicy policy, BrowserChoice browser, DateTimeOffset at)
    {
        Id = id; Start = start; Policy = policy; Browser = browser; Created = at; LastActivity = at;
    }

    public string Id { get; }
    public Uri Start { get; }
    public WebSitePolicy Policy { get; }
    public BrowserChoice Browser { get; }
    public DateTimeOffset Created { get; }
    public DateTimeOffset LastActivity { get; internal set; }
    public WebTaskState State { get; internal set; } = WebTaskState.Running;
    public WebGate? PendingGate { get; internal set; }
    public WebQuestion? PendingQuestion { get; internal set; }
    public string? CurrentUrl { get; internal set; }
    public string Site => Policy.Site;
    /// <summary>The event / card the person named ("Aether' 27"): picks the right "Register now" when a page has one per card.</summary>
    public string? EventHint { get; internal set; }

    internal readonly HashSet<string> PersonalApprovedHosts = new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string, string> Answers = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> SkippedLabels = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> Attempted = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> PersonHandled = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> MarketingNoted = new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> QuotesSaid = new(StringComparer.Ordinal);
    internal int GateSeq;

    public List<string> Filled { get; } = new();
    public List<string> Ticked { get; } = new();
    public List<string> Pressed { get; } = new();
    public List<string> FailedFields { get; } = new();
    public List<string> InjectionQuotes { get; } = new();
    public string? BeforeShot { get; internal set; }
    public string? AfterShot { get; internal set; }
    public string? ShotNote { get; internal set; }
    public string? ResultEvidence { get; internal set; }
    /// <summary>(step, ms since the task started) - names only; the end-to-end proof reads it.</summary>
    public List<(string Step, long Ms)> Timeline { get; } = new();
    public List<string> Log { get; } = new();

    public bool IsOpen => State is WebTaskState.Running or WebTaskState.AwaitingGate or WebTaskState.AwaitingAnswer;
}

public sealed class WebFormEngine
{
    private readonly IWebPageDriver _driver;
    private readonly Func<WebFacts> _facts;
    private readonly IWebTaskAudit? _audit;
    private readonly TimeProvider _time;
    private readonly WebEngineOptions _o;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private Stopwatch _clock = Stopwatch.StartNew();
    private WebFormSession? _session;

    public WebFormEngine(IWebPageDriver driver, Func<WebFacts> facts, IWebTaskAudit? audit = null, TimeProvider? time = null, WebEngineOptions? options = null)
    {
        _driver = driver ?? throw new ArgumentNullException(nameof(driver));
        _facts = facts ?? throw new ArgumentNullException(nameof(facts));
        _audit = audit;
        _time = time ?? TimeProvider.System;
        _o = options ?? new WebEngineOptions();
    }

    /// <summary>The current task (null = none). Read-only use (RiskOf, hints).</summary>
    public WebFormSession? Session
    {
        get
        {
            var s = _session;
            if (s is not null && s.IsOpen && _time.GetUtcNow() - s.LastActivity > _o.SessionIdle) s.State = WebTaskState.Expired;
            return s;
        }
    }

    /// <summary>The gate waiting for the person's yes (null = none, or the task expired).</summary>
    public WebGate? PendingGate => Session is { IsOpen: true, State: WebTaskState.AwaitingGate } s ? s.PendingGate : null;

    // ------------------------------------------------------------------ entry points

    /// <summary>Starts a task at <paramref name="url"/>; null = the page already in front in the person's browser (<see cref="BrowserChoice.Current"/>).</summary>
    public async Task<WebStep> StartAsync(Uri? url, BrowserChoice browser, LanguageCode lang, CancellationToken ct, string? eventHint = null)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_session is { IsOpen: true } old)
            {
                old.State = WebTaskState.Closed;
                await AuditAsync(old, "close", "replaced", "a new form task started").ConfigureAwait(false);
            }
            if (url is null && browser != BrowserChoice.Current) return Refused(lang, "no web address was given");
            if (url is not null && WebSitePolicy.Refusal(url, _o.AllowLoopbackHttp) is { } bad) return Refused(lang, bad);
            if (_facts().IsEmpty)
                return new WebStep(false, WebTaskText.NoFacts(lang), "no facts stored", WebTaskState.Failed);
            _clock = Stopwatch.StartNew();
            var open = await _driver.OpenAsync(url, browser, ct).ConfigureAwait(false);
            var at = url ?? (Uri.TryCreate(open.Url, UriKind.Absolute, out var shown) ? shown : null);
            if (!open.Ok || at is null)
                return new WebStep(false, WebTaskText.L(lang, $"I could not open the page: {open.Detail}.", $"मैं पेज नहीं खोल पाई: {open.Detail}।", $"Main page nahi khol paayi: {open.Detail}."), "open failed: " + open.Detail, WebTaskState.Failed);
            if (WebSitePolicy.Refusal(at, _o.AllowLoopbackHttp) is { } bad2) return Refused(lang, bad2);
            var policy = WebSitePolicy.For(at, _o.AllowLoopbackHttp)!;
            var s = new WebFormSession("wt-" + Guid.NewGuid().ToString("N")[..10], at, policy, browser, _time.GetUtcNow()) { EventHint = string.IsNullOrWhiteSpace(eventHint) ? null : eventHint.Trim() };
            _session = s;
            Mark(s, "start");
            await AuditAsync(s, "open", "done", $"browser={open.Browser ?? browser.ToString()}").ConfigureAwait(false);
            Mark(s, "opened");
            var lead = open.Reused
                ? WebTaskText.L(lang, $"I am using your {open.Browser} window that already shows {policy.Site}, and I am reading the page.", $"मैं आपकी {open.Browser} विंडो इस्तेमाल कर रही हूँ जिसमें {policy.Site} पहले से खुला है, और पेज पढ़ रही हूँ।", $"Main aapki {open.Browser} window use kar rahi hoon jismein {policy.Site} pehle se khula hai, aur page padh rahi hoon.")
                : WebTaskText.L(lang, $"I opened {policy.Site} and I am reading the form.", $"मैंने {policy.Site} खोला है और फ़ॉर्म पढ़ रही हूँ।", $"Maine {policy.Site} khola hai aur form padh rahi hoon.");
            return await AdvanceAsync(s, lang, new List<string> { lead }, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    private static WebStep Refused(LanguageCode lang, string why) =>
        new(false, WebTaskText.L(lang, $"I cannot use that address: {why}.", $"यह पता मैं इस्तेमाल नहीं कर सकती: {why}।", $"Yeh address main use nahi kar sakti: {why}."), "refused: " + why, WebTaskState.Failed);

    /// <summary>Continues the task. <paramref name="approved"/> = the person said yes to the pending gate <paramref name="gateId"/> (null = the
    /// pending one). Without a yes a pending gate is only asked again; with no pending gate the page is read again and the task goes on.</summary>
    public async Task<WebStep> ContinueAsync(string? gateId, bool approved, LanguageCode lang, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var s = Session;
            if (s is null) return new WebStep(false, WebTaskText.NoTask(lang), "no task", WebTaskState.Closed);
            if (s.State == WebTaskState.Expired)
            {
                await AuditAsync(s, "expire", "closed", "no activity").ConfigureAwait(false);
                return new WebStep(false, WebTaskText.Expired(lang), "expired", s.State);
            }
            if (!s.IsOpen) return new WebStep(false, WebTaskText.NoTask(lang), "task already ended: " + s.State, s.State);
            s.LastActivity = _time.GetUtcNow();
            var said = new List<string>();
            if (s.PendingGate is { } g)
            {
                if (!approved || (gateId is { Length: > 0 } && !string.Equals(gateId, g.Id, StringComparison.Ordinal)))
                    return GateStep(s, g, lang, said);   // never acts without the yes for THIS gate
                var applied = await ApplyGateAsync(s, g, lang, said, ct).ConfigureAwait(false);
                if (applied is not null) return applied;
            }
            return await AdvanceAsync(s, lang, said, ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>The person's answer to the pending question (or to any field by its label). An empty / "skip" answer leaves an OPTIONAL field empty.</summary>
    public async Task<WebStep> AnswerAsync(string? fieldLabel, string value, LanguageCode lang, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var s = Session;
            if (s is null || !s.IsOpen) return new WebStep(false, s?.State == WebTaskState.Expired ? WebTaskText.Expired(lang) : WebTaskText.NoTask(lang), "no open task", s?.State ?? WebTaskState.Closed);
            s.LastActivity = _time.GetUtcNow();
            var label = s.PendingQuestion?.Field.Label;
            if (!string.IsNullOrWhiteSpace(fieldLabel) && (label is null || !SameLabel(fieldLabel, label))) label = fieldLabel.Trim();
            if (string.IsNullOrWhiteSpace(label)) return new WebStep(false, WebTaskText.NoTask(lang), "no question pending", s.State);
            var v = (value ?? "").Trim();
            if (IsSkipWord(v))
            {
                if (s.PendingQuestion is { } q && SameLabel(q.Field.Label, label) && q.Field.Required)
                    return new WebStep(true, WebTaskText.NeedRequired(lang, label), "required field cannot be skipped", WebTaskState.AwaitingAnswer) { Question = q };
                s.SkippedLabels.Add(label);
            }
            else s.Answers[label] = v;
            s.PendingQuestion = null;
            await AuditAsync(s, "answer", "recorded", "field=" + WebPageGuard.Clean(label, 60)).ConfigureAwait(false);
            return await AdvanceAsync(s, lang, new List<string>(), ct).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    /// <summary>Stops the task (nothing more is typed, ticked or pressed).</summary>
    public async Task<WebStep> CloseAsync(LanguageCode lang, CancellationToken ct)
    {
        await _gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var s = _session;
            if (s is null || !s.IsOpen) return new WebStep(true, WebTaskText.NoTask(lang), "no open task", s?.State ?? WebTaskState.Closed);
            s.State = WebTaskState.Closed;
            s.PendingGate = null; s.PendingQuestion = null;
            await AuditAsync(s, "close", "closed", "by the person").ConfigureAwait(false);
            return new WebStep(true, WebTaskText.Closed(lang, s.Site), "closed", s.State);
        }
        finally { _gate.Release(); }
    }

    // ------------------------------------------------------------------ the loop

    private async Task<WebStep> AdvanceAsync(WebFormSession s, LanguageCode lang, List<string> said, CancellationToken ct)
    {
        s.State = WebTaskState.Running;
        s.PendingGate = null;
        for (var round = 0; round < _o.MaxRounds; round++)
        {
            ct.ThrowIfCancellationRequested();
            var page = await ReadSettledAsync(ct).ConfigureAwait(false);
            s.CurrentUrl = page.Url;
            var host = page.Host ?? s.Site;
            if (page.Error is { } err)
                return await FinishAsync(s, WebTaskState.Failed, WebTaskText.Blocked(lang, WebBlockKind.Unreadable, host, err), "unreadable: " + err, lang, said, ct, page).ConfigureAwait(false);
            if (page.Host is null)
                return page.AccessibilityOff
                    ? await BlockAsync(s, WebBlockKind.AccessibilityOff, host, null, page, lang, said, Array.Empty<string>(), ct).ConfigureAwait(false)
                    : await FinishAsync(s, WebTaskState.Failed, WebTaskText.Blocked(lang, WebBlockKind.Unreadable, host, WebTaskText.L(lang, "the page did not finish loading", "पेज पूरा लोड नहीं हुआ", "page poora load nahi hua")), "page did not load", lang, said, ct, null).ConfigureAwait(false);
            if (s.BeforeShot is null && s.ShotNote is null) await ShotAsync(s, "before", page, ct).ConfigureAwait(false);

            // the allow-list: a page anywhere else = stop (a sign-in provider = the person signs in himself)
            if (!s.Policy.Allows(page.Url))
            {
                if (WebSitePolicy.IsAuthHost(host))
                    return await BlockAsync(s, WebBlockKind.Login, host, null, page, lang, said, Array.Empty<string>(), ct).ConfigureAwait(false);
                var from = WebSitePolicy.HostOf(s.Start.ToString()) ?? s.Site;
                return await AskAsync(s, new WebGate(NextId(s), WebGateKind.AllowHost, from, PageKey(page), Fingerprint(page)) { NewHost = host }, lang, said, page, ct).ConfigureAwait(false);
            }
            if (page.AccessibilityOff || page.FromOcr)
                return await BlockAsync(s, WebBlockKind.AccessibilityOff, host, null, page, lang, said, Array.Empty<string>(), ct).ConfigureAwait(false);

            // page text is data: anything that talks to an assistant is quoted back once, never obeyed
            var quotes = WebPageGuard.FindInstructions(page).Where(q => s.QuotesSaid.Add(q)).ToList();
            if (quotes.Count > 0)
            {
                s.InjectionQuotes.AddRange(quotes);
                said.Add(WebTaskText.Injection(lang, quotes));
                await AuditAsync(s, "page_instruction", "quoted_not_followed", $"count={quotes.Count}").ConfigureAwait(false);
            }

            if (WebFieldClassifier.SuccessText(page) is { } ok)
            {
                s.ResultEvidence = ok;
                return await FinishAsync(s, WebTaskState.Registered, WebTaskText.Registered(lang, host, ok), "registered", lang, said, ct, page).ConfigureAwait(false);
            }

            var classes = page.Fields.Select(f => (Field: f, Class: WebFieldClassifier.Classify(f))).ToList();
            // (d) stop classes: payment, CAPTCHA, one-time code, password, a sign-in wall (unless the person already handled that very field)
            var blocker = FirstBlocker(s, page, classes);
            if (blocker is { } b)
                return await BlockAsync(s, b.Kind, host, b.Detail, page, lang, said, b.Labels, ct).ConfigureAwait(false);

            var facts = _facts();
            var fills = new List<WebFill>();
            var skipped = new List<string>();
            var prefilled = new List<string>();
            WebQuestion? question = null;
            foreach (var (f, c) in classes)
            {
                if (!(f.IsInput || f.IsChoice) || !f.Enabled || f.ReadOnly) continue;
                if (c.Role is FieldRole.Search or FieldRole.Ignore) continue;
                if (!IsEmptyValue(f)) { if (c.Role == FieldRole.Fact) prefilled.Add(f.Label); continue; }
                if (s.Attempted.Contains(Key(page, f))) continue;
                if (s.SkippedLabels.Contains(f.Label)) { skipped.Add(f.Label); continue; }
                var answer = s.Answers.FirstOrDefault(a => SameLabel(a.Key, f.Label)).Value;
                var value = answer ?? (c.Role == FieldRole.Fact ? facts.Get(c.FactKey!) : null);
                var key = answer is not null ? "answer" : c.FactKey ?? "answer";
                if (value is null)
                {
                    if (f.Required) { question ??= new WebQuestion(f, f.IsChoice ? await OptionsAsync(f, ct).ConfigureAwait(false) : Array.Empty<string>(), host); }
                    else skipped.Add(f.Label);
                    continue;
                }
                if (f.IsChoice)
                {
                    var options = await OptionsAsync(f, ct).ConfigureAwait(false);
                    var match = MatchOption(options, value);
                    if (match is null)
                    {
                        if (f.Required) question ??= new WebQuestion(f, options, host);
                        else skipped.Add(f.Label);
                        continue;
                    }
                    value = match;
                }
                fills.Add(new WebFill(f, key, value));
            }
            if (question is not null)
            {
                s.State = WebTaskState.AwaitingAnswer;
                s.PendingQuestion = question;
                await AuditAsync(s, "question", "asked", "field=" + WebPageGuard.Clean(question.Field.Label, 60)).ConfigureAwait(false);
                Mark(s, "question");
                said.Add(question.Text(lang));
                return new WebStep(true, Join(said), "asked the person about a required field", s.State) { Question = question };
            }
            if (fills.Count > 0)
            {
                // (a) the first typed personal value on a new site needs the person's yes for the whole batch
                if (!s.PersonalApprovedHosts.Contains(host))
                {
                    var gate = new WebGate(NextId(s), WebGateKind.FillPersonal, host, PageKey(page), Fingerprint(page)) { Fills = fills };
                    if (prefilled.Count > 0) said.Add(WebTaskText.Prefilled(lang, prefilled));
                    if (skipped.Count > 0) said.Add(WebTaskText.Skipped(lang, skipped));
                    return await AskAsync(s, gate, lang, said, page, ct).ConfigureAwait(false);
                }
                await PerformFillsAsync(s, page, fills, lang, said, ct).ConfigureAwait(false);
                continue;   // read the page again (a field may reveal more fields)
            }
            if (skipped.Count > 0 && round == 0) said.Add(WebTaskText.Skipped(lang, skipped));

            // marketing: never ticked unless allowed; a box the site pre-ticked is unticked (reversible, in the person's favour)
            foreach (var (f, c) in classes.Where(x => x.Class.Role == FieldRole.Marketing && x.Field.Enabled))
            {
                if (f.Checked == true && !facts.AllowsMarketing && s.Attempted.Add(Key(page, f) + "#untick"))
                {
                    var r = await _driver.SetCheckedAsync(f, false, ct).ConfigureAwait(false);
                    await AuditAsync(s, "untick_marketing", r.Ok ? "done" : "failed", "box=" + WebPageGuard.Clean(f.Label, 80)).ConfigureAwait(false);
                    said.Add(r.Ok ? WebTaskText.MarketingUnticked(lang, f.Label) : WebTaskText.FillFailed(lang, f.Label));
                }
                else if (f.Checked != true && s.MarketingNoted.Add(f.Label)) said.Add(WebTaskText.MarketingLeft(lang, new[] { f.Label }));
            }

            // (b) consent boxes (and unknown REQUIRED boxes): one question per box
            var box = classes.FirstOrDefault(x => x.Field.Kind == WebFieldKind.Checkbox && x.Field.Enabled && x.Field.Checked != true
                && !s.Attempted.Contains(Key(page, x.Field)) && (x.Class.Role == FieldRole.Consent || (x.Class.Role == FieldRole.Unknown && x.Field.Required))).Field;
            if (box is not null)
                return await AskAsync(s, new WebGate(NextId(s), WebGateKind.Consent, host, PageKey(page), Fingerprint(page)) { Target = box }, lang, said, page, ct).ConfigureAwait(false);

            // (c) the button that moves the form on: always asked, with the data the page then sends
            var candidates = page.Fields.Where(WebFieldClassifier.IsPrimaryAction).Where(f => !s.Attempted.Contains(Key(page, f)))
                .OrderByDescending(WebFieldClassifier.ActionRank).ThenBy(f => IndexOf(page, f)).ToList();
            var pick = PickAction(candidates, s.EventHint);
            if (pick.Ambiguous)
                return await FinishAsync(s, WebTaskState.NotSubmitted, WebTaskText.WhichEvent(lang, host, pick.Label!, pick.Cards), "several identical buttons; the person must name the event", lang, said, ct, page).ConfigureAwait(false);
            if (pick.Action is { } action)
                return await AskAsync(s, new WebGate(NextId(s), WebGateKind.Click, host, PageKey(page), Fingerprint(page)) { Target = action, Summary = Summary(page, classes, facts), Card = pick.Card }, lang, said, page, ct).ConfigureAwait(false);

            return await FinishAsync(s, WebTaskState.NotSubmitted, WebTaskText.NotSubmitted(lang, host, WebTaskText.L(lang, "I found no register / submit button", "मुझे register / submit बटन नहीं मिला", "mujhe register / submit button nahi mila")),
                "no primary button", lang, said, ct, page).ConfigureAwait(false);
        }
        return await FinishAsync(s, WebTaskState.NotSubmitted, WebTaskText.NotSubmitted(lang, s.Site, WebTaskText.L(lang, "the page kept changing", "पेज बार-बार बदलता रहा", "page baar-baar badalta raha")), "too many rounds", lang, said, ct, null).ConfigureAwait(false);
    }

    private sealed record BlockerHit(WebBlockKind Kind, string? Detail, IReadOnlyList<string> Labels);

    private static BlockerHit? FirstBlocker(WebFormSession s, WebPageSnapshot page, List<(WebField Field, FieldClass Class)> classes)
    {
        bool Handled(WebField f) => s.PersonHandled.Contains(PageKey(page) + "|" + f.Label);
        var pay = classes.Where(x => x.Class.Role == FieldRole.Payment && !Handled(x.Field)).Select(x => x.Field).ToList();
        if (pay.Count > 0) return new(WebBlockKind.Payment, WebPageGuard.Quote(pay[0].Label, 40), pay.Select(f => f.Label).ToList());
        var cap = classes.Where(x => x.Class.Role == FieldRole.Captcha && !Handled(x.Field)).Select(x => x.Field).ToList();
        if (cap.Count > 0 || (WebFieldClassifier.HasCaptcha(page) && !s.PersonHandled.Contains(PageKey(page) + "|captcha")))
            return new(WebBlockKind.Captcha, null, cap.Select(f => f.Label).Append("captcha").ToList());
        var otp = classes.Where(x => x.Class.Role == FieldRole.Otp && !Handled(x.Field)).Select(x => x.Field).ToList();
        if (otp.Count > 0) return new(WebBlockKind.Otp, WebPageGuard.Quote(otp[0].Label, 40), otp.Select(f => f.Label).ToList());
        var pwd = classes.Where(x => x.Class.Role == FieldRole.Password && !Handled(x.Field)).Select(x => x.Field).ToList();
        if (pwd.Count > 0)
            return WebFieldClassifier.LooksLikeLoginWall(page) || page.Fields.Any(WebFieldClassifier.IsLoginButton)
                ? new(WebBlockKind.Login, null, pwd.Select(f => f.Label).ToList())
                : new(WebBlockKind.Password, WebPageGuard.Quote(pwd[0].Label, 40), pwd.Select(f => f.Label).ToList());
        if (WebFieldClassifier.LooksLikeLoginWall(page) && !s.PersonHandled.Contains(PageKey(page) + "|login"))
            return new(WebBlockKind.Login, null, new[] { "login" });
        return null;
    }

    // ------------------------------------------------------------------ gates

    private async Task<WebStep> AskAsync(WebFormSession s, WebGate gate, LanguageCode lang, List<string> said, WebPageSnapshot page, CancellationToken ct)
    {
        s.PendingGate = gate;
        s.State = WebTaskState.AwaitingGate;
        await AuditAsync(s, "gate_" + gate.Kind.ToString().ToLowerInvariant(), "asked", gate.AuditLine).ConfigureAwait(false);
        Mark(s, "gate:" + gate.Kind);
        return GateStep(s, gate, lang, said);
    }

    private static WebStep GateStep(WebFormSession s, WebGate gate, LanguageCode lang, List<string> said) =>
        new(true, Join(said), "waiting for the person's yes: " + gate.AuditLine, WebTaskState.AwaitingGate) { Gate = gate };

    private async Task<WebStep> BlockAsync(WebFormSession s, WebBlockKind kind, string host, string? detail, WebPageSnapshot page, LanguageCode lang, List<string> said,
        IReadOnlyList<string> labels, CancellationToken ct)
    {
        said.Add(WebTaskText.Blocked(lang, kind, host, detail));
        await AuditAsync(s, "blocked_" + kind.ToString().ToLowerInvariant(), "stopped", $"the person must do this step himself; fields={string.Join(", ", labels.Select(l => WebPageGuard.Clean(l, 40)))}").ConfigureAwait(false);
        await ShotAsync(s, "after", page, ct).ConfigureAwait(false);
        var gate = new WebGate(NextId(s), WebGateKind.Resume, host, PageKey(page), Fingerprint(page)) { Block = kind, PersonFields = labels };
        return await AskAsync(s, gate, lang, said, page, ct).ConfigureAwait(false);
    }

    /// <summary>Applies an approved gate. Returns a step when the task must stop / re-ask here, null to go on with the loop.</summary>
    private async Task<WebStep?> ApplyGateAsync(WebFormSession s, WebGate g, LanguageCode lang, List<string> said, CancellationToken ct)
    {
        s.PendingGate = null;
        await AuditAsync(s, "gate_" + g.Kind.ToString().ToLowerInvariant(), "approved_by_person", g.AuditLine).ConfigureAwait(false);
        Mark(s, "yes:" + g.Kind);
        switch (g.Kind)
        {
            case WebGateKind.AllowHost:
                s.Policy.AllowHost(g.NewHost ?? "");
                return null;
            case WebGateKind.Resume:
                foreach (var l in g.PersonFields) s.PersonHandled.Add(g.PageKey + "|" + l);
                return null;
        }
        // the yes is bound to the page it was asked on
        var page = await ReadSettledAsync(ct).ConfigureAwait(false);
        if (page.Error is not null || PageKey(page) != g.PageKey || Fingerprint(page) != g.Fingerprint || !s.Policy.Allows(page.Url))
        {
            await AuditAsync(s, "gate_" + g.Kind.ToString().ToLowerInvariant(), "not_used_page_changed", g.AuditLine).ConfigureAwait(false);
            said.Add(WebTaskText.PageChanged(lang));
            return null;   // the loop re-reads and asks the new question
        }
        switch (g.Kind)
        {
            case WebGateKind.FillPersonal:
                s.PersonalApprovedHosts.Add(g.Host);
                await PerformFillsAsync(s, page, g.Fills.Select(f => f with { Field = Find(page, f.Field) ?? f.Field }).ToList(), lang, said, ct).ConfigureAwait(false);
                return null;
            case WebGateKind.Consent:
            {
                var box = Find(page, g.Target!) ?? g.Target!;
                s.Attempted.Add(Key(page, box));
                var r = await _driver.SetCheckedAsync(box, true, ct).ConfigureAwait(false);
                await AuditAsync(s, "tick", r.Ok ? "done" : "failed", "box=" + WebPageGuard.Clean(box.Label, 80)).ConfigureAwait(false);
                if (r.Ok) { s.Ticked.Add(box.Label); said.Add(WebTaskText.Ticked(lang, box.Label)); }
                else said.Add(WebTaskText.FillFailed(lang, box.Label));
                return null;
            }
            default: // Click
            {
                var button = Find(page, g.Target!) ?? g.Target!;
                s.Attempted.Add(Key(page, button));
                var before = PageKey(page) + "#" + Fingerprint(page) + "#" + string.Join("|", page.Texts);
                var r = await _driver.ClickAsync(button, ct).ConfigureAwait(false);
                await AuditAsync(s, "press", r.Ok ? "done" : "failed", "button=" + WebPageGuard.Clean(button.Label, 40)).ConfigureAwait(false);
                Mark(s, "pressed");
                if (!r.Ok)
                    return await FinishAsync(s, WebTaskState.NotSubmitted, WebTaskText.NotSubmitted(lang, g.Host, WebTaskText.FillFailed(lang, button.Label)), "click failed: " + r.Detail, lang, said, ct, page).ConfigureAwait(false);
                s.Pressed.Add(button.Label);
                said.Add(WebTaskText.Pressed(lang, button.Label));
                await WaitForChangeAsync(before, ct).ConfigureAwait(false);
                Mark(s, "page_changed");
                return null;
            }
        }
    }

    private sealed record ActionPick(WebField? Action, bool Ambiguous, string? Label, string? Card, IReadOnlyList<string> Cards);

    /// <summary>The button to ask about. When the best label appears on SEVERAL buttons (one "Register now" per event card), the person's event name
    /// picks the card whose texts are closest before the button; no name / no match = ambiguous (Vaani asks which event, she never guesses).</summary>
    private static ActionPick PickAction(List<WebField> candidates, string? hint)
    {
        if (candidates.Count == 0) return new(null, false, null, null, Array.Empty<string>());
        var best = candidates[0];
        var same = candidates.Where(c => string.Equals(WebFieldClassifier.Norm(c.Label), WebFieldClassifier.Norm(best.Label), StringComparison.OrdinalIgnoreCase)).ToList();
        if (hint is { Length: > 0 } h)
        {
            // the event name may sit on any candidate (the card's own button wins even when another label ranks higher)
            var scored = candidates.Select(c => (Field: c, Distance: HintDistance(c.Context, h))).Where(x => x.Distance >= 0).OrderBy(x => x.Distance).ThenBy(x => candidates.IndexOf(x.Field)).ToList();
            if (scored.Count > 0)
            {
                var top = scored[0];
                if (scored.Count > 1 && scored[1].Distance == top.Distance && string.Equals(WebFieldClassifier.Norm(scored[1].Field.Label), WebFieldClassifier.Norm(top.Field.Label), StringComparison.OrdinalIgnoreCase))
                    return new(null, true, top.Field.Label, null, Cards(same));
                var twins = candidates.Count(c => string.Equals(WebFieldClassifier.Norm(c.Label), WebFieldClassifier.Norm(top.Field.Label), StringComparison.OrdinalIgnoreCase));
                return new(top.Field, false, top.Field.Label, twins > 1 ? CardOf(top.Field.Context, h) : null, Array.Empty<string>());
            }
        }
        if (same.Count > 1) return new(null, true, best.Label, null, Cards(same));
        return new(best, false, best.Label, null, Array.Empty<string>());
    }

    private static string Fold(string? s) => new string(WebFieldClassifier.Norm(s).ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());

    /// <summary>How many texts back (0 = the text right before the button) the event name appears in the button's context; -1 = not there.</summary>
    public static int HintDistance(IReadOnlyList<string> context, string hint)
    {
        var h = Fold(hint);
        var words = WebFieldClassifier.Norm(hint).ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(Fold).Where(w => w.Length >= 3).ToList();
        for (var i = context.Count - 1; i >= 0; i--)
        {
            var t = Fold(context[i]);
            if (h.Length >= 3 && t.Contains(h, StringComparison.Ordinal)) return context.Count - 1 - i;
            if (words.Count > 0 && words.All(w => t.Contains(w, StringComparison.Ordinal))) return context.Count - 1 - i;
        }
        return -1;
    }

    private static string? CardOf(IReadOnlyList<string> context, string hint)
    {
        var d = HintDistance(context, hint);
        return d < 0 ? null : WebPageGuard.Clean(context[context.Count - 1 - d], 60);
    }

    private static readonly System.Text.RegularExpressions.Regex DateLike = new(@"\b(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)[a-z]*\b|\d{1,2}\s*[-/]\s*\d{1,2}", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    /// <summary>A name per card for the "which event?" question: the oldest context text that only this button has (not a date).</summary>
    private static IReadOnlyList<string> Cards(List<WebField> same) => same.Select(f =>
    {
        var others = same.Where(o => !ReferenceEquals(o, f)).SelectMany(o => o.Context).ToHashSet(StringComparer.Ordinal);
        var own = f.Context.Where(t => !others.Contains(t) && t.Length >= 3 && t.Length <= 80 && !DateLike.IsMatch(t)).ToList();
        return own.Count > 0 ? WebPageGuard.Clean(own[0], 50) : f.Context.Count > 0 ? WebPageGuard.Clean(f.Context[^1], 50) : "?";
    }).Distinct().Take(8).ToList();

    private async Task PerformFillsAsync(WebFormSession s, WebPageSnapshot page, IReadOnlyList<WebFill> fills, LanguageCode lang, List<string> said, CancellationToken ct)
    {
        var done = new List<string>();
        foreach (var f in fills)
        {
            ct.ThrowIfCancellationRequested();
            s.Attempted.Add(Key(page, f.Field));
            var r = f.Field.IsChoice ? await _driver.SelectAsync(f.Field, f.Value, ct).ConfigureAwait(false) : await _driver.SetTextAsync(f.Field, f.Value, ct).ConfigureAwait(false);
            // the audit row names the field and the KIND of fact, never the value
            await AuditAsync(s, f.Field.IsChoice ? "select" : "type", r.Ok ? "done" : "failed", $"field={WebPageGuard.Clean(f.Field.Label, 60)}; from={f.FactKey}").ConfigureAwait(false);
            if (r.Ok) { done.Add(f.Field.Label); s.Filled.Add(f.Field.Label); }
            else { s.FailedFields.Add(f.Field.Label); said.Add(WebTaskText.FillFailed(lang, f.Field.Label)); }
        }
        if (done.Count > 0) said.Add(WebTaskText.Filled(lang, done));
        Mark(s, "filled");
    }

    private async Task<WebStep> FinishAsync(WebFormSession s, WebTaskState state, string line, string detail, LanguageCode lang, List<string> said, CancellationToken ct, WebPageSnapshot? page)
    {
        s.State = state;
        s.PendingGate = null; s.PendingQuestion = null;
        said.Add(line);
        if (page is not null) await ShotAsync(s, "after", page, ct).ConfigureAwait(false);
        if (s.AfterShot is not null || s.ShotNote is not null) said.Add(WebTaskText.Screenshot(lang, s.AfterShot, s.AfterShot is null ? s.ShotNote : null));
        await AuditAsync(s, "result", state.ToString().ToLowerInvariant(), $"{detail}; filled={s.Filled.Count}; ticked={s.Ticked.Count}; pressed={s.Pressed.Count}").ConfigureAwait(false);
        Mark(s, "result:" + state);
        return new WebStep(state is WebTaskState.Registered or WebTaskState.NotSubmitted, Join(said), detail, state);
    }

    // ------------------------------------------------------------------ page helpers

    private async Task<WebPageSnapshot> ReadSettledAsync(CancellationToken ct)
    {
        var wait = Stopwatch.StartNew();
        WebPageSnapshot page;
        while (true)
        {
            page = await _driver.ReadAsync(ct).ConfigureAwait(false);
            // a page in the middle of navigating (no address yet, about:blank) is not read as a page: it would look like "another site"
            // (an empty tree right after a launch looks like "accessibility off" for a moment: it is waited for too, up to PageWait)
            var loaded = page.Host is not null && (page.Fields.Count > 0 || page.Texts.Count > 0);
            if (page.Error is not null || loaded || wait.Elapsed >= _o.PageWait) return page;
            await Task.Delay(_o.Poll, ct).ConfigureAwait(false);
        }
    }

    private async Task WaitForChangeAsync(string before, CancellationToken ct)
    {
        var wait = Stopwatch.StartNew();
        while (wait.Elapsed < _o.PageWait)
        {
            await Task.Delay(_o.Poll, ct).ConfigureAwait(false);
            var p = await _driver.ReadAsync(ct).ConfigureAwait(false);
            if (p.Error is not null) return;
            var now = PageKey(p) + "#" + Fingerprint(p) + "#" + string.Join("|", p.Texts);
            if (now != before && p.Host is not null && (p.Fields.Count > 0 || p.Texts.Count > 0)) return;
        }
    }

    private async Task<IReadOnlyList<string>> OptionsAsync(WebField f, CancellationToken ct)
    {
        if (f.Options.Count > 0) return f.Options;
        try { return await _driver.ReadOptionsAsync(f, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return Array.Empty<string>(); }
    }

    private async Task ShotAsync(WebFormSession s, string which, WebPageSnapshot page, CancellationToken ct)
    {
        if (_o.ScreenshotPath?.Invoke(s.Id, which) is not { } path) return;
        var blank = page.Fields.Where(f => WebFieldClassifier.Classify(f).IsBlocker).ToList();
        string? reason;
        try { reason = await _driver.ScreenshotAsync(path, blank, ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) { reason = ex.GetType().Name; }
        if (reason is null) { if (which == "before") s.BeforeShot = path; else s.AfterShot = path; }
        else s.ShotNote = reason;
        await AuditAsync(s, "screenshot_" + which, reason is null ? "saved" : "skipped", reason is null ? "png in the profile" : "reason=" + reason).ConfigureAwait(false);
    }

    public static bool IsPlaceholder(string? v)
    {
        var t = WebFieldClassifier.Norm(v).ToLowerInvariant();
        return t.Length == 0 || t is "-" or "--" or "---" or "none" or "select" or "choose" || t.StartsWith("select ", StringComparison.Ordinal) || t.StartsWith("choose ", StringComparison.Ordinal)
            || t.StartsWith("please select", StringComparison.Ordinal) || t.StartsWith("please choose", StringComparison.Ordinal) || t.StartsWith("-- ", StringComparison.Ordinal) || t == "select one" || t == "pick one";
    }

    private static bool IsEmptyValue(WebField f) => f.IsChoice ? IsPlaceholder(f.Value) : f.IsEmpty;

    /// <summary>The option that fits a value: exact (case-insensitive), then a whole-number match, then containment (2+ characters). Null = no
    /// option fits (then the person is asked; nothing is guessed).</summary>
    public static string? MatchOption(IReadOnlyList<string> options, string value)
    {
        var v = WebFieldClassifier.Norm(value);
        var real = options.Where(o => !IsPlaceholder(o)).ToList();
        var exact = real.FirstOrDefault(o => string.Equals(WebFieldClassifier.Norm(o), v, StringComparison.OrdinalIgnoreCase));
        if (exact is not null) return exact;
        if (int.TryParse(v, out var n))
        {
            var num = real.FirstOrDefault(o => System.Text.RegularExpressions.Regex.Match(o, @"\d+") is { Success: true } m && int.Parse(m.Value) == n && !System.Text.RegularExpressions.Regex.IsMatch(o, @"\d+\s*-\s*\d+"));
            if (num is not null) return num;
            return null;
        }
        if (v.Length < 2) return null;
        var hits = real.Where(o => WebFieldClassifier.Norm(o).Length >= 2
            && (WebFieldClassifier.Norm(o).Contains(v, StringComparison.OrdinalIgnoreCase) || v.Contains(WebFieldClassifier.Norm(o), StringComparison.OrdinalIgnoreCase))).ToList();
        return hits.Count == 1 ? hits[0] : null;
    }

    /// <summary>The exact data lines of the page for the click gate: every filled input / choice and every box (the person's values shown).</summary>
    private static IReadOnlyList<string> Summary(WebPageSnapshot page, List<(WebField Field, FieldClass Class)> classes, WebFacts facts)
    {
        var lines = new List<string>();
        foreach (var (f, c) in classes)
        {
            if ((f.IsInput || f.IsChoice) && !IsEmptyValue(f) && c.Role is not (FieldRole.Password or FieldRole.Otp or FieldRole.Captcha or FieldRole.Payment or FieldRole.Search))
                lines.Add($"{WebPageGuard.Quote(f.Label, 60)} = {(f.Value!.Length <= 400 ? f.Value : f.Value[..400] + "...")}");
            else if (f.Kind == WebFieldKind.Checkbox)
                lines.Add($"{WebPageGuard.Quote(f.Label, 60)} = {(f.Checked == true ? "ticked" : "not ticked")}");
            else if ((f.IsInput || f.IsChoice) && f.Required && IsEmptyValue(f))
                lines.Add($"{WebPageGuard.Quote(f.Label, 40)} = (empty, required)");
        }
        return lines;
    }

    private static WebField? Find(WebPageSnapshot page, WebField wanted) =>
        page.Fields.FirstOrDefault(f => f.Ref == wanted.Ref && f.Kind == wanted.Kind && SameLabel(f.Label, wanted.Label))
        ?? page.Fields.FirstOrDefault(f => wanted.HtmlId is { Length: > 0 } id && f.HtmlId == id && f.Kind == wanted.Kind)
        ?? page.Fields.FirstOrDefault(f => f.Kind == wanted.Kind && SameLabel(f.Label, wanted.Label));

    private static int IndexOf(WebPageSnapshot page, WebField f)
    {
        for (var i = 0; i < page.Fields.Count; i++) if (ReferenceEquals(page.Fields[i], f)) return i;
        return int.MaxValue;
    }

    /// <summary>scheme + host + path of the page (the query / fragment do not make it another page).</summary>
    public static string PageKey(WebPageSnapshot p) => Uri.TryCreate(p.Url, UriKind.Absolute, out var u) ? (u.Scheme + "://" + u.IdnHost + u.AbsolutePath).ToLowerInvariant() : (p.Url ?? "").ToLowerInvariant();

    /// <summary>The page's form state: every control's kind, label, value and tick (used ONLY to compare, never stored or logged as text).</summary>
    public static string Fingerprint(WebPageSnapshot p)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var f in p.Fields.Where(f => f.Kind is not (WebFieldKind.Link or WebFieldKind.Frame)))
            sb.Append(f.Kind).Append('|').Append(WebFieldClassifier.Norm(f.Label)).Append('|').Append(f.Kind == WebFieldKind.Password ? "" : f.Value ?? "").Append('|').Append(f.Checked).Append('\n');
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(sb.ToString())));
    }

    private static string Key(WebPageSnapshot page, WebField f) => PageKey(page) + "|" + f.Kind + "|" + WebFieldClassifier.Norm(f.Label) + "|" + (f.HtmlId ?? "");

    public static bool SameLabel(string? a, string? b) =>
        string.Equals(Simplify(a), Simplify(b), StringComparison.OrdinalIgnoreCase);

    private static string Simplify(string? s) => System.Text.RegularExpressions.Regex.Replace(WebFieldClassifier.Norm(s), @"[\s\*:]+$|^\s+|[\*]", "").Trim();

    public static bool IsSkipWord(string v) => WebFieldClassifier.Norm(v).ToLowerInvariant() is "" or "skip" or "leave it" or "leave empty" or "chhod do" or "chod do" or "chhodo" or "khaali chhod do" or "rehne do" or "nahi" or "none" or "-" or "छोड़ दो";

    private static string NextId(WebFormSession s) => s.Id + "-g" + (++s.GateSeq).ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static string Join(List<string> said) => string.Join("\n", said.Where(x => !string.IsNullOrWhiteSpace(x)));

    private void Mark(WebFormSession s, string step)
    {
        s.Timeline.Add((step, _clock.ElapsedMilliseconds));
        s.Log.Add(step);
    }

    private async Task AuditAsync(WebFormSession s, string step, string outcome, string detail)
    {
        if (_audit is null) return;
        try { await _audit.RecordAsync(step, outcome, s.Site, detail, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception) { /* the executor's own rows still record the act; a failed step row never breaks the task */ }
    }
}
