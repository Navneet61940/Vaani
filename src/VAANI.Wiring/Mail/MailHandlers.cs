// Owner 2026-12-15 (mail): compose_email (Level 3: an Outlook DRAFT shown to the person, nothing sent) and send_email (Level 4: ALWAYS asked with the exact
// mail; sent through Outlook's default account). Flow through the normal TurnExecutor:
//   1. PrepareAsync (IRequestPreparingHandler) builds the EXACT mail BEFORE anything is asked: Outlook usable (registry first, then the default account),
//      every name resolved through Outlook's address book (the address chosen is shown), every attachment checked (exists, a file, not a secret place:
//      DocumentReadHandler.Refusal; Vaani's own screenshots are allowed) with its size. Anything missing = one honest sentence, nothing held.
//   2. RiskOf shows that exact mail on the card (from, to, cc, subject, attachment names + sizes, text).
//   3. After the yes, RunAsync builds the mail AGAIN and sends only when it is the same mail the card showed (fingerprint); else nothing is sent.
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.Mail;

/// <summary>Screenshots Vaani saved in this session (the newest one is what "attach the screenshot" means).</summary>
public sealed class ScreenshotLog
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(30);
    private readonly object _sync = new();
    private (string File, DateTimeOffset At)? _last;

    public void Add(string file, DateTimeOffset at) { lock (_sync) _last = (file, at); }

    /// <summary>The newest screenshot when it is recent and still on disk; else null.</summary>
    public string? Latest(DateTimeOffset now)
    {
        lock (_sync) return _last is { } l && now - l.At <= MaxAge && File.Exists(l.File) ? l.File : null;
    }
}

public sealed class MailServices
{
    public required IMailPort Port { get; init; }
    public IScreenshotSource? Screens { get; init; }
    /// <summary>Vaani's data root: screenshots go to &lt;data&gt;\work\screenshots; other files of the data root are never attached.</summary>
    public required string DataRoot { get; init; }
    public ScreenshotLog Shots { get; init; } = new();
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public string ScreenshotFolder => Path.Combine(DataRoot, "work", "screenshots");
}

public sealed record MailRecipient(string Said, string Address, string? Name);
public sealed record MailAttachment(string Path, long Bytes, long WrittenTicks);

/// <summary>The exact mail a card shows and a yes sends.</summary>
public sealed record MailPlan(IReadOnlyList<MailRecipient> To, IReadOnlyList<MailRecipient> Cc, string Subject, string Body, IReadOnlyList<MailAttachment> Attachments,
    MailAccountInfo? From, bool HasScreenshot)
{
    public MailMessage ToMessage() => new(To.Select(r => r.Address).ToList(), Cc.Select(r => r.Address).ToList(), Subject, Body, Attachments.Select(a => a.Path).ToList());

    public string Fingerprint
    {
        get
        {
            var sb = new StringBuilder();
            sb.Append("from=").Append(From?.Address).Append('\n');
            foreach (var r in To) sb.Append("to=").Append(r.Address).Append('\n');
            foreach (var r in Cc) sb.Append("cc=").Append(r.Address).Append('\n');
            sb.Append("subject=").Append(Subject).Append('\n').Append("body=").Append(Body).Append('\n');
            foreach (var a in Attachments) sb.Append("att=").Append(a.Path).Append('|').Append(a.Bytes).Append('|').Append(a.WrittenTicks).Append('\n');
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString())));
        }
    }
}

public static partial class MailPlanner
{
    [GeneratedRegex(@"^(?:the\s+|my\s+|last\s+|latest\s+|new\s+|wo\s+|woh\s+|yeh\s+|ye\s+)*(?:screen\s*shot|screenshot|स्क्रीनशॉट)(?:\s+(?:just\s+taken|abhi\s+wala))?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScreenshotWord();

    public static bool IsScreenshotWord(string s) => ScreenshotWord().IsMatch(s.Trim().Trim('"', '\''));

    public static IReadOnlyList<string> SplitList(string? s, params char[] seps) =>
        (s ?? "").Split(seps, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(x => x.Length > 0).ToList();

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    private static async Task<(List<MailRecipient>? List, string? Cannot)> RecipientsAsync(MailServices s, IReadOnlyList<string> said, LanguageCode lang, CancellationToken ct)
    {
        var list = new List<MailRecipient>();
        foreach (var x in said)
        {
            if (MailAddress.Extract(x) is { } addr) { list.Add(new MailRecipient(x, addr, null)); continue; }
            var res = await s.Port.ResolveAsync(x, ct).ConfigureAwait(false);
            if (!res.Ok) return (null, MailText.Unresolved(lang, res));
            list.Add(new MailRecipient(x, res.Address!, res.Name));
        }
        return (list.DistinctBy(r => r.Address, StringComparer.OrdinalIgnoreCase).ToList(), null);
    }

    /// <summary>Why one attachment may not be sent (null = it may): Vaani's own screenshots are fine; anything else follows read_document's secret rules.</summary>
    public static string? AttachmentRefusal(string full, MailServices s)
    {
        if (full.StartsWith(@"\\", StringComparison.Ordinal)) return "network and device paths are not attached";
        if (Directory.Exists(full)) return "it is a folder; name the files (or a zip of them)";
        if (!File.Exists(full)) return "the file does not exist on this PC";
        var shots = Path.GetFullPath(s.ScreenshotFolder).TrimEnd('\\', '/');
        var dir = Path.GetDirectoryName(full) ?? "";
        if (string.Equals(dir.TrimEnd('\\', '/'), shots, StringComparison.OrdinalIgnoreCase)) return null;
        return DocumentReadHandler.Refusal(full, s.DataRoot);
    }

    /// <summary>The exact mail for a compose_email / send_email request, or the honest sentence why it cannot be made. Never sends or saves anything.</summary>
    public static async Task<(MailPlan? Plan, string? Cannot)> BuildAsync(MailServices s, ActionRequest r, LanguageCode lang, bool needsRecipient, CancellationToken ct)
    {
        var quick = s.Port.QuickStatus();
        if (!quick.Usable) return (null, MailText.NotUsable(lang, quick));
        // recipients: the target and / or the "to" argument (models use either)
        var toSaid = SplitList(r.Target, ',', ';').Concat(SplitList(Arg(r, "to"), ',', ';')).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (needsRecipient && toSaid.Count == 0) return (null, MailText.NoRecipient(lang));

        // attachments first: they need no Outlook, and a missing file is the most common honest stop
        var atts = new List<MailAttachment>();
        var hasShot = false;
        foreach (var item in SplitList(Arg(r, "attach"), ';', '|', '\n'))
        {
            string full;
            if (IsScreenshotWord(item))
            {
                var latest = s.Shots.Latest(s.Time.GetUtcNow());
                if (latest is null) return (null, MailText.NoScreenshot(lang));
                full = latest;
            }
            else
            {
                var p = item.Trim('"', '\'');
                if (!Path.IsPathRooted(p)) return (null, MailText.BadAttachment(lang, item, "give its full path (like D:\\Reports\\file.pdf)"));
                try { full = Path.GetFullPath(p); } catch (Exception) { return (null, MailText.BadAttachment(lang, item, "not a valid path")); }
            }
            if (AttachmentRefusal(full, s) is { } why) return (null, MailText.BadAttachment(lang, item, why));
            var fi = new FileInfo(full);
            if (string.Equals(Path.GetDirectoryName(full)?.TrimEnd('\\'), Path.GetFullPath(s.ScreenshotFolder).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) hasShot = true;
            if (!atts.Any(a => string.Equals(a.Path, full, StringComparison.OrdinalIgnoreCase))) atts.Add(new MailAttachment(full, fi.Length, fi.LastWriteTimeUtc.Ticks));
        }

        var status = await s.Port.StatusAsync(ct).ConfigureAwait(false);
        if (!status.Usable) return (null, MailText.NotUsable(lang, status));
        var (to, cannotTo) = await RecipientsAsync(s, toSaid, lang, ct).ConfigureAwait(false);
        if (to is null) return (null, cannotTo);
        var (cc, cannotCc) = await RecipientsAsync(s, SplitList(Arg(r, "cc"), ',', ';'), lang, ct).ConfigureAwait(false);
        if (cc is null) return (null, cannotCc);

        var subject = Arg(r, "subject");
        var body = Arg(r, "body");
        if (hasShot && subject.Length == 0) subject = MailText.DefaultShotSubject(lang, s.Time.GetLocalNow());
        if (hasShot && body.Length == 0) body = MailText.DefaultShotBody(lang);
        if (needsRecipient && subject.Length == 0 && body.Length == 0 && atts.Count == 0) return (null, MailText.EmptyMail(lang));
        // the professional-mail skill: structure only (greeting, attachment line, closing, signature, subject); the card shows the exact result
        if (!hasShot || Arg(r, "body").Length > 0)
            (subject, body) = MailStyle.Polish(subject, body, lang, to.Count == 1 ? to[0].Name : null, status.Account?.DisplayName, atts.Select(a => Path.GetFileName(a.Path)).ToList());
        return (new MailPlan(to, cc, subject, body, atts, status.Account, hasShot), null);
    }
}

/// <summary>Shared by both mail handlers: the plan each request showed on its card.</summary>
public abstract class MailHandlerBase : ILocalizedActionHandler, IRequestRiskHandler, IRequestPreparingHandler
{
    protected readonly MailServices? S;
    private readonly ConditionalWeakTable<ActionRequest, MailPlan> _shown = new();

    protected MailHandlerBase(MailServices? services) => S = services;

    public abstract string Name { get; }
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level4Sensitive;
    public string Actor => "mail";
    public virtual bool AsksEachTime => false;
    protected abstract bool NeedsRecipient { get; }
    protected abstract string Card(LanguageCode lang, MailPlan plan);

    /// <summary>The plan the card showed for this request (null = not prepared).</summary>
    public MailPlan? ShownPlan(ActionRequest r) => _shown.TryGetValue(r, out var p) ? p : null;

    public string Describe(ActionRequest r) => $"{Name.Replace('_', ' ')} to '{ConversationText.Clip(r.Target, 120)}' through Outlook";

    public async Task<string?> PrepareAsync(ActionRequest r, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (S is null) return MailText.NotUsable(lang, new MailStatus(MailProblem.NotInstalled, "mail is not connected in this build"));
        var (plan, cannot) = await MailPlanner.BuildAsync(S, r, lang, NeedsRecipient, ct).ConfigureAwait(false);
        if (plan is null) return cannot;
        _shown.AddOrUpdate(r, plan);
        return null;
    }

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (ShownPlan(r) is not { } plan) return new ActionRisk(Tier, AsksEachTime, null, Describe(r));
        return new ActionRisk(Tier, AsksEachTime, Card(lang, plan), DescribePlan(plan));
    }

    /// <summary>The audit / guard description of the exact mail (addresses, subject, attachment names and sizes).</summary>
    protected string DescribePlan(MailPlan p) =>
        $"{Name.Replace('_', ' ')} through Outlook: to {string.Join(", ", p.To.Select(x => x.Address))}"
        + (p.Cc.Count > 0 ? "; cc " + string.Join(", ", p.Cc.Select(x => x.Address)) : "")
        + $"; subject \"{ConversationText.Clip(p.Subject, 120)}\"; attachments: "
        + (p.Attachments.Count == 0 ? "none" : string.Join(", ", p.Attachments.Select(a => $"{Path.GetFileName(a.Path)} ({MailText.Size(a.Bytes)})")));

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public abstract Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, LanguageCode language, CancellationToken ct);

    /// <summary>The mail built again now, checked against the card. (plan, null) = the same mail; (null, sentence) = do nothing and say why.</summary>
    protected async Task<(MailPlan? Plan, string? Why)> SameAsShownAsync(ActionRequest r, LanguageCode lang, CancellationToken ct)
    {
        if (S is null) return (null, MailText.NotUsable(lang, new MailStatus(MailProblem.NotInstalled, "mail is not connected in this build")));
        var shown = ShownPlan(r);
        var (now, cannot) = await MailPlanner.BuildAsync(S, r, lang, NeedsRecipient, ct).ConfigureAwait(false);
        if (now is null) return (null, cannot);
        if (shown is null || !string.Equals(shown.Fingerprint, now.Fingerprint, StringComparison.Ordinal)) return (null, MailText.Changed(lang, now));
        return (now, null);
    }
}

public sealed class SendEmailHandler(MailServices? services) : MailHandlerBase(services)
{
    public const string ActionName = "send_email";
    public override string Name => ActionName;
    public override bool AsksEachTime => true;
    protected override bool NeedsRecipient => true;
    protected override string Card(LanguageCode lang, MailPlan plan) => MailText.SendCard(lang, plan);

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (!userApproved) return new(false, "needs the person's yes to this exact mail", MailText.NeedYes(lang));
        var (plan, why) = await SameAsShownAsync(r, lang, ct).ConfigureAwait(false);
        if (plan is null) return new(false, "not sent: " + why, why);
        var res = await S!.Port.SendAsync(plan.ToMessage(), ct).ConfigureAwait(false);
        if (!res.Ok) return new(false, "send failed: " + res.Error, MailText.SendFailed(lang, res.Error ?? "Outlook gave no reason"));
        return new(true, "sent: " + DescribePlan(plan), MailText.Sent(lang, plan, res.From));
    }
}

public sealed class ComposeEmailHandler(MailServices? services) : MailHandlerBase(services)
{
    public const string ActionName = "compose_email";
    public override string Name => ActionName;
    protected override bool NeedsRecipient => false;
    protected override string Card(LanguageCode lang, MailPlan plan) => MailText.DraftCard(lang, plan);

    public override async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var (plan, why) = await SameAsShownAsync(r, lang, ct).ConfigureAwait(false);
        if (plan is null) return new(false, "no draft: " + why, why);
        var res = await S!.Port.CreateDraftAsync(plan.ToMessage(), show: true, ct).ConfigureAwait(false);
        if (!res.Ok) return new(false, "draft failed: " + res.Error, MailText.DraftFailed(lang, res.Error ?? "Outlook gave no reason"));
        return new(true, "draft made and shown: " + DescribePlan(plan), MailText.Drafted(lang, plan));
    }
}
