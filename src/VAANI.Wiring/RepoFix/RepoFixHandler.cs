// RF 2026-12-14: the catalogue action repo_fix (ActionCatalog.Contextual). Flow:
//   1. the planner picks repo_fix(target = the folder) because the turn's note offered it (RepoFixWiring.Hint);
//   2. RiskOf: a usable folder -> Level 3, asked EVERY time (mustConfirm-like: a standing Level-3 grant never covers it), the question = the grant card
//      (RepoFixText.Card) naming the folder, the task and every limit; an unusable folder -> no card, the run explains why (nothing is done);
//   3. the person's yes (the executor's normal confirmation path: audit "held_for_yes" -> "authorized ... the person said yes", TTL, kill switch,
//      voice confidence) runs this handler with userApproved = true: it creates the RepoFolderGrant for exactly that folder and hands the loop to the
//      executor as WORK (work card, per-item stop, E-STOP); a no runs nothing;
//   4. the loop ends, the grant is revoked, the honest report is the work result and <work>\repo-fix\<task>\report.md.
// The task text is the person's FULL sentence of that turn (captured by the note, bound to THIS request object at hold time), not something the
// planner retyped (it clips the sentence at 2,000 characters; issue texts are longer).
using System.Runtime.CompilerServices;
using VAANI.Agents;
using VAANI.Agents.RepoFix;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.RepoFix;

/// <summary>Everything the repo-fix handler needs. Null <see cref="Model"/> = "not connected" (honest).</summary>
public sealed class RepoFixServices
{
    public required PermissionManager Permissions { get; init; }
    public required CodingAssistantService Coding { get; init; }
    public Func<ModelRequest, CancellationToken, Task<string>>? Model { get; init; }
    /// <summary>Vaani's work folder (&lt;data&gt;\work): backups, scratch and reports go to &lt;work&gt;\repo-fix\&lt;task&gt;.</summary>
    public required string WorkRoot { get; init; }
    /// <summary>Vaani's data root (never grantable).</summary>
    public string? DataRoot { get; init; }
    public IRepoProcessRunner Processes { get; init; } = new SystemRepoProcessRunner();
    public Func<string, string?, string?>? ToolLocator { get; init; }
    public Func<IActionAudit?> Audit { get; init; } = () => null;
    public RepoFixOptions Options { get; init; } = new();
    public TimeSpan? TestTimeout { get; init; }
    public TimeProvider Time { get; init; } = TimeProvider.System;
    public RepoFixSentences Sentences { get; init; } = new();
    /// <summary>RF4: said to the person in the chat (a pause and its end). Null = only the report says it.</summary>
    public Action<string, LanguageCode>? Notify { get; init; }
    /// <summary>Owner 2026-12-15 (Live Preview): hears the task's file changes / tests / end. Null = nobody listens.</summary>
    public VAANI.Wiring.Preview.ICodeTaskObserver? Preview { get; init; }
}

/// <summary>RF4: an unfinished run (stopped / no progress / grant ended) that the next repo_fix for the same folder goes on from.</summary>
public sealed record RepoFixResume(string Task, RepoFixLedger Ledger, int Steps, string TaskDir, RepoFixEnd End);

/// <summary>RF5: what <c>&lt;task&gt;\resume.json</c> holds (an unfinished run survives a restart of Vaani).</summary>
public sealed record RepoFixResumeFile(int Version, string Folder, string Task, int Steps, string End, DateTimeOffset SavedAt, RepoLedgerState Ledger)
{
    public const string FileName = "resume.json";
    public const int CurrentVersion = 1;
}

public sealed class RepoFixHandler : ILocalizedActionHandler, IRequestRiskHandler
{
    public const string ActionName = "repo_fix";

    private readonly RepoFixServices? _s;
    private readonly ConditionalWeakTable<ActionRequest, string> _taskOf = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, RepoFixResume> _resume = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConditionalWeakTable<ActionRequest, RepoFixResume> _resumeOf = new();

    /// <summary>The unfinished run of a folder that a new request continues, or null.</summary>
    public RepoFixResume? ResumableFor(string? folder)
    {
        LoadSavedOnce();
        try { return folder is null ? null : _resume.TryGetValue(Path.GetFullPath(folder.Trim().Trim('"')).TrimEnd('\\', '/'), out var r) ? r : null; }
        catch (Exception) { return null; }
    }

    private int _loaded;

    /// <summary>RF5: at first use, the unfinished runs saved by an earlier Vaani (&lt;work&gt;\repo-fix\*\resume.json; the newest per folder wins).</summary>
    private void LoadSavedOnce()
    {
        if (_s is null || Interlocked.Exchange(ref _loaded, 1) == 1) return;
        try
        {
            var root = Path.Combine(_s.WorkRoot, "repo-fix");
            if (!Directory.Exists(root)) return;
            foreach (var f in Directory.EnumerateFiles(root, RepoFixResumeFile.FileName, SearchOption.AllDirectories).OrderBy(File.GetLastWriteTimeUtc))
            {
                try
                {
                    var d = System.Text.Json.JsonSerializer.Deserialize<RepoFixResumeFile>(File.ReadAllText(f));
                    if (d is null || d.Version != RepoFixResumeFile.CurrentVersion || string.IsNullOrWhiteSpace(d.Folder) || string.IsNullOrWhiteSpace(d.Task)) continue;
                    var end = Enum.TryParse<RepoFixEnd>(d.End, out var e) ? e : RepoFixEnd.Stopped;
                    _resume[d.Folder] = new RepoFixResume(d.Task, RepoFixLedger.FromState(d.Ledger), d.Steps, Path.GetDirectoryName(f)!, end);
                }
                catch (Exception) { /* a damaged file is skipped: that run starts fresh */ }
            }
        }
        catch (Exception) { }
    }

    private void SaveResume(string folder, RepoFixResume r)
    {
        try
        {
            var data = new RepoFixResumeFile(RepoFixResumeFile.CurrentVersion, folder, r.Task, r.Steps, r.End.ToString(), _s!.Time.GetUtcNow(), r.Ledger.ToState());
            File.WriteAllText(Path.Combine(r.TaskDir, RepoFixResumeFile.FileName), System.Text.Json.JsonSerializer.Serialize(data));
        }
        catch (Exception) { /* resume after a restart is then not possible; in this session it still is */ }
    }

    private static void DeleteResume(string taskDir)
    {
        try { File.Delete(Path.Combine(taskDir, RepoFixResumeFile.FileName)); } catch (Exception) { }
    }

    /// <summary>RF4: the planner's note while an unfinished run waits (so "continue" / "aage badho" can name repo_fix and its folder). Null = none.</summary>
    public string? ResumeHint()
    {
        LoadSavedOnce();
        var r = _resume.FirstOrDefault();
        if (r.Value is null) return null;
        return $"A code task in the folder \"{r.Key}\" ended unfinished at step {r.Value.Steps} ({r.Value.End}); if the person wants it continued, act repo_fix target \"{r.Key}\" (it goes on from my notes after his yes).";
    }

    public RepoFixHandler(RepoFixServices? services) => _s = services;

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level3Execute;
    public string Actor => "repo-agent";
    public RepoFixServices? Services => _s;

    /// <summary>The last report (tests / diagnostics).</summary>
    public RepoFixReport? LastReport { get; private set; }

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    /// <summary>The folder of a request as a scope, or null + the reason (missing, not a folder, a system / secret folder, Vaani's own data).</summary>
    public RepoScope? FolderOf(ActionRequest r, out string why)
    {
        // QA 2026-12-18 HARD-02: the person (or the planner) named a FILE ("fix D:\x\buggy_calc.py"): the grant is the file's folder, the same
        // folder the grant card names (this method serves both the card and the run), instead of "the folder ...\buggy_calc.py does not exist".
        var target = r.Target;
        try
        {
            var t = (target ?? "").Trim().Trim('"');
            if (t.Length > 0 && Path.IsPathFullyQualified(t) && File.Exists(t) && Path.GetDirectoryName(Path.GetFullPath(t)) is { Length: > 3 } parent) target = parent;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { /* TryCreate says why */ }
        var scope = RepoScope.TryCreate(target, out why);
        if (scope is null) return null;
        if (RepoFolderPolicy.Refusal(scope.Root, _s?.DataRoot) is { } refusal) { why = refusal; return null; }
        if (RepoFolderPolicy.Refusal(scope.RealRoot, _s?.DataRoot) is { } realRefusal) { why = realRefusal + " (the folder is a link to it)"; return null; }
        if (_s is not null && (SafePathPolicy.IsInside(scope.Root, Path.GetFullPath(_s.WorkRoot)) || string.Equals(scope.Root, Path.GetFullPath(_s.WorkRoot).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)))
        { why = "Vaani's own work folder cannot be granted"; return null; }
        return scope;
    }

    /// <summary>The task text for a request: the captured sentence bound to it, else the planner's one-line task, else the sentence of the turn.</summary>
    public string TaskOf(ActionRequest r)
    {
        if (_taskOf.TryGetValue(r, out var bound)) return bound;
        var captured = _s?.Sentences.For(r.Target);
        if (captured is { Length: > 0 }) return captured;
        if (Arg(r, "task") is { Length: > 0 } t) return t;
        return ResumableFor(r.Target)?.Task ?? "";
    }

    /// <summary>The unfinished run this request continues: same folder, and no NEW task text (a different task starts fresh).</summary>
    private RepoFixResume? ResumeFor(ActionRequest r, string task)
    {
        var prev = ResumableFor(r.Target);
        if (prev is null) return null;
        var captured = _s?.Sentences.For(r.Target);
        var fresh = captured is { Length: > 0 } && !string.Equals(captured, prev.Task, StringComparison.Ordinal) && !LooksLikeContinue(captured);
        return fresh ? null : prev;
    }

    private static bool LooksLikeContinue(string s) =>
        System.Text.RegularExpressions.Regex.IsMatch(s, @"\b(continue|resume|go on|carry on|aage|jari|jaari|phir se shuru)\b|जारी|आगे", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    public string Describe(ActionRequest r) =>
        $"grant read and edit access to the folder '{ConversationText.Clip(r.Target, 200)}' for one code task (backups outside the folder, no deletes, no network, no installs, no git commit / push; the project's own tests may run in a child process)";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var lang = VaaniLanguage.OrDefault(language);
        var scope = FolderOf(r, out _);
        if (scope is null || _s?.Model is null) return new ActionRisk(Tier, false, null, Describe(r));   // nothing can run: the run says why, no card
        var task = TaskOf(r);
        if (string.IsNullOrWhiteSpace(task)) return new ActionRisk(Tier, false, null, Describe(r));
        var resume = ResumeFor(r, task);
        if (resume is not null) task = resume.Task;   // "continue" goes on with the ORIGINAL task
        _taskOf.AddOrUpdate(r, task);   // the card's task stays bound to THIS request, whatever the person types next
        var card = RepoFixText.Card(lang, scope.Root, task, _s.Options.AllowTests);
        if (resume is not null)
        {
            _resumeOf.AddOrUpdate(r, resume);
            var at = card.LastIndexOf('\n');
            card = card[..at] + "\n" + RepoFixText.ResumeCard(lang, resume.Steps) + card[at..];
        }
        return new ActionRisk(PermissionTier.Level3Execute, true, card, Describe(r));
    }

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        if (_s?.Model is null) return new(false, "repo fix is not connected", RepoFixText.NotConnected(lang));
        var scope = FolderOf(r, out var why);
        if (scope is null) return new(false, "unusable folder: " + why, RepoFixText.BadFolder(lang, why));
        var task = TaskOf(r);
        if (string.IsNullOrWhiteSpace(task)) return new(false, "no task", RepoFixText.NoTask(lang));
        // defence in depth: nothing in the folder is read or changed without the person's yes to the card (RiskOf asks every time)
        if (!userApproved) return new(false, "needs the person's yes to the folder grant", RepoFixText.NeedsYes(lang));
        if (_s.Permissions.IsKillSwitchEngaged) return new(false, "kill switch", RepoFixText.Unfinished(lang, RepoFixText.WhyStopped(lang)));

        var now = _s.Time.GetUtcNow();
        var taskId = "rf-" + now.ToLocalTime().ToString("yyyyMMdd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + "-" + Guid.NewGuid().ToString("N")[..4];
        // RF4 (owner): no fixed time: the grant lasts until the task ends (revoked then) or the person stops it
        var grant = new RepoFolderGrant(scope.Root, taskId, now, DateTimeOffset.MaxValue, _s.Options.AllowTests);
        _resumeOf.TryGetValue(r, out var resume);
        var audit = new RepoFixAudit(_s.Audit, taskId);
        await audit.RecordAsync("grant", PermissionTier.Level3Execute, "granted", $"folder={scope.Root}; tests={(grant.AllowsTests ? "allowed" : "not allowed")}; expires={grant.ExpiresAt:o}", ct).ConfigureAwait(false);
        var title = RepoFixText.Title(lang, scope.Name);
        var work = new HandlerWork(title, (wl, report, wct) => RunTaskAsync(grant, scope, task, wl, audit, report, wct, resume));
        return new ActionHandlerResult(true, "folder grant given for " + scope.Root, RepoFixText.Starting(lang, scope.Root)) { Work = work };
    }

    private async Task<WorkRunResult> RunTaskAsync(RepoFolderGrant grant, RepoScope scope, string task, LanguageCode lang, RepoFixAudit audit, Action<WorkProgress> report, CancellationToken ct,
        RepoFixResume? resume = null)
    {
        var s = _s!;
        // a resumed run keeps its folder: the same notebook, step files and backups (the originals stay the first backups)
        var taskDir = resume?.TaskDir ?? Path.Combine(s.WorkRoot, "repo-fix", grant.TaskId);
        var backupRoot = Path.Combine(taskDir, "backups");
        Directory.CreateDirectory(backupRoot);
        RepoFixReport? rep = null;
        try
        {
            var run = new RepoRunTools(scope, s.Processes, Path.Combine(taskDir, "scratch"), s.ToolLocator) { TestTimeout = s.TestTimeout ?? RepoRunTools.DefaultTestTimeout };
            var tools = new RepoFixTools(grant, scope, s.Coding, run, s.Permissions, backupRoot, audit, s.Time) { Observer = s.Preview };
            var loop = new RepoFixLoop(s.Model!, tools, s.Options, s.Time, resume?.Ledger, resume?.Steps ?? 0)
            {
                StepsFolder = Path.Combine(taskDir, "steps"),
                Notify = s.Notify is { } n ? text => n(text, lang) : null,
            };
            if (resume is not null) await audit.RecordAsync("resume", PermissionTier.Level3Execute, "resumed", $"after step {resume.Steps} ({resume.End})", ct).ConfigureAwait(false);
            rep = await loop.RunAsync(task, lang, (done, total) => report(new WorkProgress(done, total)), ct).ConfigureAwait(false);
            // an unfinished run can be continued from its notebook by the next request for this folder; a finished one cannot
            if (rep.End is RepoFixEnd.Finished or RepoFixEnd.GaveUp) { _resume.TryRemove(scope.Root, out _); DeleteResume(taskDir); }
            else
            {
                var state = new RepoFixResume(task, loop.Ledger, rep.Steps, taskDir, rep.End);
                _resume[scope.Root] = state;
                SaveResume(scope.Root, state);   // RF5: survives a restart of Vaani
            }
            LastReport = rep;
            try { await File.WriteAllTextAsync(Path.Combine(taskDir, "report.md"), rep.Markdown, CancellationToken.None).ConfigureAwait(false); } catch (Exception) { }
            await audit.RecordAsync("end", PermissionTier.Level3Execute, rep.End.ToString().ToLowerInvariant(),
                $"changed={rep.ChangedFiles.Count}; steps={rep.Steps}; tests_passed_after_change={rep.TestsPassedAfterLastChange}", CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            grant.Revoke();   // the grant ends with the task, whatever happened
        }
        if (rep.End == RepoFixEnd.Cancelled) throw new OperationCanceledException("the repo fix was stopped");
        return rep.AnyChange ? new WorkRunResult(true, rep.Spoken, null) : new WorkRunResult(false, null, rep.Spoken);
    }
}
