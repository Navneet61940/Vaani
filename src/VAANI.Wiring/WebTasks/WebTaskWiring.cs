// WT 2026-12-14: wiring of the web form task. Builds the engine over a page driver (the real one: VAANI.Native.Web.ChromeUiaPageDriver over the
// person's browser; tests: a fake or the temp-profile Chrome of the end-to-end proof), the DPAPI facts store and the hash-chained audit (step rows
// with the site and FIELD NAMES only), and writes the planner's per-turn note: the action exists (only when the sentence is about a form /
// registration / a web address, or a task is paused) and what a paused task waits for. The system text of the planner does not grow.
using System.Text.RegularExpressions;
using VAANI.Brain.WebTasks;
using VAANI.Core.Models;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.WebTasks;

/// <summary>Writes each web-task step as an audit row (actor "web-task", action "web_form_task.&lt;step&gt;"). The detail is redacted again by the audit writer.</summary>
public sealed class ActionAuditWebTaskAudit : IWebTaskAudit
{
    private readonly Func<IActionAudit?> _audit;
    public ActionAuditWebTaskAudit(Func<IActionAudit?> audit) => _audit = audit ?? throw new ArgumentNullException(nameof(audit));

    public async Task RecordAsync(string step, string outcome, string site, string detail, CancellationToken ct)
    {
        VAANI.Diagnostics.VaaniLog.Info("webtask.step", new { step, outcome, site });   // diagnostics: names only (no field values, no labels)
        if (_audit() is not { } a) return;
        await a.RecordAsync(new ActionAuditRecord("web-task", "web_form_task." + step, PermissionTier.Level2Assist, outcome, "site=" + site,
            "web form task step", detail), ct).ConfigureAwait(false);
    }
}

/// <summary>What the runtime factory needs to connect web tasks (VaaniRuntimeOptions.WebTasks). Null driver = the action answers "not connected".</summary>
public sealed class WebTaskOptions
{
    /// <summary>The page driver. Null = the app's default (the real UI Automation driver over the person's browser), created by the app launcher.</summary>
    public IWebPageDriver? Driver { get; set; }
    /// <summary>Plain http on 127.0.0.1 is accepted (the local mock site of the end-to-end proof only; never in the app).</summary>
    public bool AllowLoopbackHttp { get; set; }
    public TimeSpan? PageWait { get; set; }
    public TimeSpan? SessionIdle { get; set; }
    /// <summary>Take before / after screenshots into &lt;profile&gt;\webtasks\&lt;task&gt;\ (default on).</summary>
    public bool Screenshots { get; set; } = true;
}

public static partial class WebTaskWiring
{
    public const string ShotsFolder = "webtasks";

    /// <summary>The handler over a driver + the profile's facts store + the audit. The engine never acts without the handler's gates.</summary>
    public static WebFormTaskHandler Create(string profileRoot, Secrets.ISecretProtector protector, WebTaskOptions? options, Func<IActionAudit?> audit, TimeProvider? time = null)
    {
        var facts = new WebFactsStore(profileRoot, protector);
        if (options?.Driver is not { } driver) return new WebFormTaskHandler(null, facts);
        var engine = new WebFormEngine(driver, facts.Load, new ActionAuditWebTaskAudit(audit), time, new WebEngineOptions
        {
            AllowLoopbackHttp = options.AllowLoopbackHttp,
            PageWait = options.PageWait ?? TimeSpan.FromSeconds(15),
            SessionIdle = options.SessionIdle ?? TimeSpan.FromMinutes(30),
            ScreenshotPath = options.Screenshots ? (id, which) => ShotPath(profileRoot, id, which) : null,
        });
        return new WebFormTaskHandler(engine, facts, options.AllowLoopbackHttp);
    }

    public static string? ShotPath(string profileRoot, string taskId, string which)
    {
        try
        {
            var dir = Path.Combine(profileRoot, ShotsFolder, taskId);
            Directory.CreateDirectory(dir);
            return Path.Combine(dir, which + ".png");
        }
        catch (Exception) { return null; }
    }

    [GeneratedRegex(@"\b(register|registration|regist\w*|sign\s*-?\s*up|signup|enrol+|apply|application|form|forms|fill|bhar\w*|hackathon|hack\w*|rsvp|join\s+the|participate|form\s+bhar|https?://|www\.|\w+\.(?:com|org|in|io|dev|net|co)\b)|फ़ॉर्म|फॉर्म|पंजीकरण|रजिस्टर|भरो|भर\s*दो", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FormWords();

    /// <summary>The planner's note for this turn (null = none): the action's one-line signature when the sentence is about a form / a web address,
    /// and the paused task's state (always, while a task is open). Facts only, never an order; kept short (the notes share 500 characters).</summary>
    public static string? Hint(WebFormEngine? engine, string? sentence)
    {
        var lines = new List<string>();
        var s = engine?.Session;
        if (s is { IsOpen: true })
        {
            if (s.State == WebTaskState.AwaitingAnswer && s.PendingQuestion is { } q)
                lines.Add($"A web form task on {s.Site} waits for the person's answer to the field \"{WebPageGuard.Quote(q.Field.Label, 50)}\"{(q.Options.Count > 0 ? " (options: " + string.Join(", ", q.Options.Take(6).Select(o => WebPageGuard.Clean(o, 20))) + ")" : "")}: if the sentence answers it, act web_form_task target \"continue\" args {{\"field\":\"{WebPageGuard.Clean(q.Field.Label, 50)}\",\"value\":<the answer>}}.");
            else if (s.PendingGate is { Kind: WebGateKind.Resume } r)
                lines.Add($"A web form task on {s.Site} is paused until the person finishes a {r.Block?.ToString().ToLowerInvariant()} step himself; when he says done / ho gaya, act web_form_task target \"continue\".");
            else if (s.PendingGate is { } g)
                lines.Add($"A web form task on {s.Site} waits for a yes to: {WebPageGuard.Clean(g.AuditLine, 120)}; to go on act web_form_task target \"continue\" (it asks again).");
        }
        if (lines.Count > 0 || FormWords().IsMatch(sentence ?? ""))
            lines.Add("web_form_task(target: https page | \"current\" | \"continue\" | \"stop\"; browser?: chrome|edge|default|current = the window already on that site; event?: the event name on a list page; facts_from?: details file) - I fill a web form myself; I ask before personal data, ticks and every submit.");
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>Joins this note IN FRONT of other per-turn notes (so it is not the one cut by the 500-character cap).</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, Func<WebFormEngine?> engine) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(engine(), text); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };
}
