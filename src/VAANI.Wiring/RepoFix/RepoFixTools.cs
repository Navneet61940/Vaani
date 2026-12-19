// RF 2026-12-14: the grant + the tool dispatcher of the repo-fix loop. The GRANT is the person's yes to the one confirmation card: exactly one folder,
// one task id, an expiry, revoked when the task ends. Before EVERY tool call: the grant must still be valid and the kill switch off. Edits go through
// CodingAssistantService.ApplyExactReplaceAsync (confinement, Level-3 authorisation with the grant's yes, backup outside the folder, read-back);
// test runs go through PermissionManager.Authorize with the EXACT command (the Non-Destructive Guard still vetoes), then the sandboxed child.
// Every tool call writes an audit row (tool, path or command, outcome: never file contents). The ledger is what the final answer is built from.
using System.Text.Json;
using VAANI.Agents;
using VAANI.Agents.RepoFix;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.RepoFix;

/// <summary>The person's grant for one folder and one task. Thread-safe; <see cref="Revoke"/> is final.</summary>
public sealed class RepoFolderGrant(string root, string taskId, DateTimeOffset issuedAt, DateTimeOffset expiresAt, bool allowsTests)
{
    private volatile bool _revoked;

    public string Root { get; } = root;
    public string TaskId { get; } = taskId;
    public DateTimeOffset IssuedAt { get; } = issuedAt;
    public DateTimeOffset ExpiresAt { get; } = expiresAt;
    public bool AllowsTests { get; } = allowsTests;
    public bool Revoked => _revoked;

    public void Revoke() => _revoked = true;

    public bool IsValid(DateTimeOffset now) => !_revoked && now < ExpiresAt;

    /// <summary>True when <paramref name="folder"/> is exactly the granted folder (a grant never covers another folder, a parent or a child).</summary>
    public bool Covers(string folder)
    {
        try { return string.Equals(Path.GetFullPath(folder).TrimEnd('\\', '/'), Root, StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }
}

public sealed record RepoEditRecord(string Path, bool Ok, int Line, bool Created, string? Backup, int Step, string Detail);

/// <summary>What the loop did, step by step: the final answer and the report are built ONLY from this.</summary>
public sealed class RepoFixLedger
{
    public List<string> Listed { get; } = new();
    public List<string> Reads { get; } = new();
    public List<string> Searches { get; } = new();
    public List<RepoEditRecord> Edits { get; } = new();
    public List<(int Step, RepoTestRun Run)> Tests { get; } = new();
    public List<string> Notes { get; } = new();
    public List<string> StepLog { get; } = new();
    public int Refusals { get; set; }

    // ---- RF2 2026-12-14: loop control (what was read where, wasted steps, the code in focus) ----

    /// <summary>Every read range per file (display path): a range read again is answered from memory, not re-read.</summary>
    public Dictionary<string, List<(int Start, int End, int Step)>> ReadRanges { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Steps spent re-reading what was already read, or exploring after exploration was closed.</summary>
    public int WastedReads { get; set; }
    /// <summary>list_dir / read_file / search_text calls since the last successful edit (or the start).</summary>
    public int ExplorationSinceEdit { get; set; }
    /// <summary>The last code region read (or the region around the last edit): kept in the prompt as "code in focus".</summary>
    public RepoFocus? Focus { get; set; }
    /// <summary>Vaani's own syntax checks after edits (Python files).</summary>
    public List<RepoSyntaxCheck> SyntaxChecks { get; } = new();

    /// <summary>The step that already read every line of <paramref name="start"/>..<paramref name="end"/> of <paramref name="path"/>, or null.</summary>
    public int? CoveredBy(string path, int start, int end)
    {
        if (!ReadRanges.TryGetValue(path, out var list) || list.Count == 0) return null;
        var step = 0;
        for (var line = start; line <= end; line++)
        {
            var hit = list.FirstOrDefault(r => r.Start <= line && line <= r.End);
            if (hit.End == 0) return null;
            step = Math.Max(step, hit.Step);
        }
        return step;
    }

    public void RecordRead(string path, int start, int end, int step)
    {
        if (!ReadRanges.TryGetValue(path, out var list)) ReadRanges[path] = list = new();
        list.Add((start, end, step));
    }

    /// <summary>RF5: the whole ledger as plain data.</summary>
    public RepoLedgerState ToState() => new(Listed.ToList(), Reads.ToList(), Searches.ToList(), Edits.ToList(), Tests.Select(t => new RepoTestStep(t.Step, t.Run)).ToList(),
        Notes.ToList(), StepLog.ToList(), Refusals, ReadRanges.ToDictionary(kv => kv.Key, kv => kv.Value.Select(r => new[] { r.Start, r.End, r.Step }).ToList(), StringComparer.OrdinalIgnoreCase),
        WastedReads, ExplorationSinceEdit, Focus, SyntaxChecks.ToList(), Plan, OpenQuestions.ToList(),
        FileGists.ToDictionary(kv => kv.Key, kv => kv.Value.ToList(), StringComparer.OrdinalIgnoreCase), Summaries.ToList(), ActiveNoteStart, LastTestKeyLines.ToList());

    /// <summary>RF5: a ledger from plain data (missing parts are empty, never an exception).</summary>
    public static RepoFixLedger FromState(RepoLedgerState? s)
    {
        var l = new RepoFixLedger();
        if (s is null) return l;
        l.Listed.AddRange(s.Listed ?? new()); l.Reads.AddRange(s.Reads ?? new()); l.Searches.AddRange(s.Searches ?? new()); l.Edits.AddRange(s.Edits ?? new());
        foreach (var t in s.Tests ?? new()) if (t?.Run is not null) l.Tests.Add((t.Step, t.Run));
        l.Notes.AddRange(s.Notes ?? new()); l.StepLog.AddRange(s.StepLog ?? new()); l.Refusals = s.Refusals;
        foreach (var (k, v) in s.ReadRanges ?? new()) foreach (var r in v ?? new()) if (r is { Length: 3 }) l.RecordRead(k, r[0], r[1], r[2]);
        l.WastedReads = s.WastedReads; l.ExplorationSinceEdit = s.ExplorationSinceEdit; l.Focus = s.Focus; l.SyntaxChecks.AddRange(s.SyntaxChecks ?? new());
        l.Plan = s.Plan; l.OpenQuestions.AddRange(s.OpenQuestions ?? new());
        foreach (var (k, v) in s.FileGists ?? new()) l.FileGists[k] = (v ?? new()).ToList();
        l.Summaries.AddRange(s.Summaries ?? new()); l.ActiveNoteStart = Math.Min(s.ActiveNoteStart, l.Notes.Count); l.LastTestKeyLines.AddRange(s.LastTestKeyLines ?? new());
        return l;
    }

    /// <summary>owner 2026-12-15: per file, the line the next page starts at (read_file without a start goes on from here until the end).</summary>
    public Dictionary<string, int> ReadCursor { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Forget the read ranges of a file after it changed (its line numbers moved).</summary>
    public void Changed(string path) => ReadRanges.Remove(path);

    public IReadOnlyList<string> ChangedFiles => Edits.Where(e => e.Ok).Select(e => e.Path).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    public int LastEditStep => Edits.Where(e => e.Ok).Select(e => e.Step).DefaultIfEmpty(0).Max();
    public (int Step, RepoTestRun Run)? LastTest => Tests.Count == 0 ? null : Tests[^1];

    /// <summary>The running summary for the prompt (what was already looked at and changed), newest notes last, bounded.</summary>
    // ---- RF3 2026-12-14: the NOTEBOOK (owner: no step / time limits; the 8,192-token window is the only limit, so memory lives OUTSIDE the prompt).
    // Structured facts kept by the loop and re-rendered compactly each step: plan / hypothesis, files read (merged ranges + a gist of what is there),
    // edits (read-back status), tests (command, result, key lines), open questions, a summary of the older steps (compaction), recent notes.

    /// <summary>The model's current plan / hypothesis (its "plan" field, else its latest note).</summary>
    public string? Plan { get; set; }
    /// <summary>Open questions the model listed (its "open" field), newest last, at most 6.</summary>
    public List<string> OpenQuestions { get; } = new();
    /// <summary>Per file: the names defined in the parts that were read (a 1-line gist), in first-seen order.</summary>
    public Dictionary<string, List<string>> FileGists { get; } = new(StringComparer.OrdinalIgnoreCase);
    /// <summary>Summaries of older steps (compaction), oldest first.</summary>
    public List<string> Summaries { get; } = new();
    /// <summary>Notes before this index are already in <see cref="Summaries"/>.</summary>
    public int ActiveNoteStart { get; set; }
    /// <summary>Key lines of the last test output (failing test names / errors), at most 4.</summary>
    public List<string> LastTestKeyLines { get; } = new();

    private static readonly System.Text.RegularExpressions.Regex DefName = new(@"^\s*(?:\d+\|\s?)?\s*(?:async\s+)?(?:def|class|function|func|fn)\s+([A-Za-z_]\w*)",
        System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Adds the names defined in a read text to the file's gist.</summary>
    public void NoteGist(string path, string text)
    {
        if (!FileGists.TryGetValue(path, out var g)) FileGists[path] = g = new();
        foreach (System.Text.RegularExpressions.Match m in DefName.Matches(text ?? ""))
            if (!g.Contains(m.Groups[1].Value, StringComparer.Ordinal) && g.Count < 40) g.Add(m.Groups[1].Value);
    }

    /// <summary>Merged read ranges of a file ("1-150, 300-340").</summary>
    public string RangesOf(string path)
    {
        if (!ReadRanges.TryGetValue(path, out var list) || list.Count == 0) return "";
        var merged = new List<(int S, int E)>();
        foreach (var r in list.OrderBy(r => r.Start))
        {
            if (merged.Count > 0 && r.Start <= merged[^1].E + 1) merged[^1] = (merged[^1].S, Math.Max(merged[^1].E, r.End));
            else merged.Add((r.Start, r.End));
        }
        return string.Join(", ", merged.Select(m => m.S + "-" + m.E));
    }

    /// <summary>The active (not yet summarized) notes.</summary>
    public IReadOnlyList<string> ActiveNotes => Notes.Skip(Math.Min(ActiveNoteStart, Notes.Count)).ToList();

    /// <summary>The notebook as the prompt shows it, at most <paramref name="maxChars"/> characters. Every section is kept (each clipped), the
    /// facts the final answer is built from (edits, tests) first.</summary>
    public string Compact(int maxChars)
    {
        var sections = new List<(string Text, int Max)>();
        sections.Add((Plan is { Length: > 0 } p ? "- plan / hypothesis: " + Clip(OneLine(p), 300) + "\n" : "", 320));
        var edits = Edits.Count == 0 ? "- edits: none yet (no file has been changed yet)\n"
            : "- edits: " + string.Join("; ", Edits.Skip(Math.Max(0, Edits.Count - 8)).Select(e => $"step {e.Step} {e.Path} {(e.Ok ? (e.Created ? "created" : "changed at line " + e.Line) + " (ok, read back)" : "NOT applied: " + Clip(e.Detail, 70))}"))
              + (Edits.Count(e => e.Ok) == 0 ? " (no file has been changed yet)" : "") + "\n";
        sections.Add((edits, 900));
        if (Tests.Count > 0)
            sections.Add(("- tests: " + string.Join("; ", Tests.Skip(Math.Max(0, Tests.Count - 3)).Select(t => $"step {t.Step}: {t.Run.Command} -> {Clip(t.Run.Summary, 80)}"))
                + (LastTestKeyLines.Count > 0 ? " | key lines of the last run: " + string.Join(" / ", LastTestKeyLines.Select(l => Clip(l, 120))) : "") + "\n", 700));
        if (SyntaxChecks.Count > 0)
            sections.Add(("- syntax checks: " + string.Join("; ", SyntaxChecks.Skip(Math.Max(0, SyntaxChecks.Count - 3)).Select(c => $"{c.Path}: {(c.Ok ? "ok" : "ERROR " + Clip(c.Detail, 80))}")) + "\n", 300));
        var files = FileGists.Keys.Union(ReadRanges.Keys, StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count > 0)
            sections.Add(("- files read: " + string.Join("; ", files.Skip(Math.Max(0, files.Count - 12)).Select(f =>
            {
                var ranges = RangesOf(f);
                var gist = FileGists.TryGetValue(f, out var g) && g.Count > 0 ? " defines " + string.Join(", ", g.Take(8)) + (g.Count > 8 ? ", ..." : "") : "";
                return f + (ranges.Length > 0 ? " lines " + ranges : " (outline)") + gist;
            })) + (files.Count > 12 ? $" ({files.Count - 12} earlier files)" : "") + "\n", 1100));
        if (Searches.Count > 0) sections.Add(("- searched: " + string.Join("; ", Searches.Skip(Math.Max(0, Searches.Count - 6))) + (Searches.Count > 6 ? $" ({Searches.Count - 6} earlier)" : "") + "\n", 500));
        if (OpenQuestions.Count > 0) sections.Add(("- open questions: " + string.Join("; ", OpenQuestions.Select(q => Clip(OneLine(q), 120))) + "\n", 400));
        if (WastedReads > 0) sections.Add(($"- wasted steps (repeated reads / repeated calls): {WastedReads}\n", 100));
        if (Summaries.Count > 0) sections.Add(("- earlier steps (summary): " + string.Join(" ", Summaries) + "\n", 1200));
        var active = ActiveNotes;
        if (active.Count > 0) sections.Add(("- your recent notes: " + string.Join("; ", active.Skip(Math.Max(0, active.Count - 4))) + "\n", 900));
        // fit: shrink every section proportionally until the whole fits
        var scale = 1.0;
        for (var i = 0; i < 12; i++)
        {
            var text = string.Concat(sections.Select(x => Fit(x.Text, (int)(x.Max * scale))));
            if (text.Length <= maxChars) return text;
            scale *= 0.8;
        }
        var all = string.Concat(sections.Select(x => Fit(x.Text, Math.Max(60, (int)(x.Max * scale)))));
        return all.Length <= maxChars ? all : all[..maxChars];
    }

    private static string Fit(string s, int max)
    {
        if (s.Length <= max) return s;
        if (max < 20) return "";
        return s[..(max - 4)] + "...\n";
    }

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Trim();

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "...";
}

/// <summary>RF5: the ledger as plain data (resume.json), so an unfinished run can be continued after Vaani restarts.</summary>
public sealed record RepoLedgerState(
    List<string> Listed, List<string> Reads, List<string> Searches, List<RepoEditRecord> Edits, List<RepoTestStep> Tests, List<string> Notes, List<string> StepLog,
    int Refusals, Dictionary<string, List<int[]>> ReadRanges, int WastedReads, int ExplorationSinceEdit, RepoFocus? Focus, List<RepoSyntaxCheck> SyntaxChecks,
    string? Plan, List<string> OpenQuestions, Dictionary<string, List<string>> FileGists, List<string> Summaries, int ActiveNoteStart, List<string> LastTestKeyLines);

public sealed record RepoTestStep(int Step, RepoTestRun Run);

/// <summary>The code region the loop keeps in view (<see cref="Text"/> already has the "N| " line numbers).</summary>
public sealed record RepoFocus(string Path, int Start, int End, int Step, string Text);

/// <summary>One tool call from the model.</summary>
public sealed record RepoToolCall(string Tool, IReadOnlyDictionary<string, JsonElement> Args, string Note)
{
    public string? Str(params string[] names)
    {
        foreach (var n in names)
            if (Args.TryGetValue(n, out var v))
                return v.ValueKind switch
                {
                    JsonValueKind.String => v.GetString(),
                    JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False => v.GetRawText(),
                    JsonValueKind.Null => null,
                    _ => v.GetRawText(),
                };
        return null;
    }

    public int? Int(params string[] names)
    {
        foreach (var n in names)
            if (Args.TryGetValue(n, out var v))
            {
                if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i)) return i;
                if (v.ValueKind == JsonValueKind.String && int.TryParse(v.GetString(), out var j)) return j;
            }
        return null;
    }

    public bool Bool(string name) => Args.TryGetValue(name, out var v) && (v.ValueKind == JsonValueKind.True || (v.ValueKind == JsonValueKind.String && string.Equals(v.GetString(), "true", StringComparison.OrdinalIgnoreCase)));

    /// <summary>A stable key of the call (for "you already did exactly this").</summary>
    public string Key => Tool + " " + string.Join(",", Args.OrderBy(a => a.Key, StringComparer.Ordinal).Select(a => a.Key + "=" + a.Value.GetRawText()));
}

/// <summary>Audit sink of the loop (actor "repo-agent", action "repo_fix.&lt;tool&gt;"); the detail never holds file contents.</summary>
public sealed class RepoFixAudit(Func<IActionAudit?> audit, string taskId)
{
    public async Task RecordAsync(string tool, PermissionTier tier, string outcome, string detail, CancellationToken ct = default)
    {
        VAANI.Diagnostics.VaaniLog.Info("repofix.tool", new { task = taskId, tool, outcome });
        if (audit() is not { } a) return;
        try
        {
            await a.RecordAsync(new ActionAuditRecord("repo-agent", "repo_fix." + tool, tier, outcome, "repo-fix task " + taskId,
                "the person's yes to the folder grant", detail), ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested) { }
    }
}

public sealed class RepoFixTools
{
    private readonly RepoFolderGrant _grant;
    private readonly RepoScope _scope;
    private readonly RepoFileTools _files;
    private readonly RepoRunTools _run;
    private readonly CodingAssistantService _coding;
    private readonly PermissionManager _permissions;
    private readonly string _backupRoot;
    private readonly RepoFixAudit _audit;
    private readonly TimeProvider _time;

    public RepoFixTools(RepoFolderGrant grant, RepoScope scope, CodingAssistantService coding, RepoRunTools run, PermissionManager permissions,
        string backupRoot, RepoFixAudit audit, TimeProvider? time = null)
    {
        _grant = grant ?? throw new ArgumentNullException(nameof(grant));
        _scope = scope ?? throw new ArgumentNullException(nameof(scope));
        if (!grant.Covers(scope.Root)) throw new ArgumentException("the grant does not cover this folder", nameof(scope));
        _files = new RepoFileTools(scope);
        _coding = coding ?? throw new ArgumentNullException(nameof(coding));
        _run = run ?? throw new ArgumentNullException(nameof(run));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
        _backupRoot = backupRoot ?? throw new ArgumentNullException(nameof(backupRoot));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _time = time ?? TimeProvider.System;
    }

    public RepoScope Scope => _scope;
    public RepoFolderGrant Grant => _grant;
    public string BackupRoot => _backupRoot;

    /// <summary>Owner 2026-12-15 (Live Preview): hears every file change (after its read-back) and test run of this task. Null = nobody listens.
    /// The tools behave the same with or without it.</summary>
    public VAANI.Wiring.Preview.ICodeTaskObserver? Observer { get; init; }
    /// <summary>What kind of code task this is, for the observer.</summary>
    public VAANI.Wiring.Preview.CodeTaskKind ObservedAs { get; init; } = VAANI.Wiring.Preview.CodeTaskKind.RepoFix;

    public static readonly IReadOnlyList<string> ToolNames = new[] { "list_dir", "read_file", "search_text", "edit_file", "run_tests", "git_diff", "finish", "give_up" };

    /// <summary>Null when the loop may still act; otherwise why not (grant ended / revoked, kill switch).</summary>
    public string? Blocked()
    {
        if (_permissions.IsKillSwitchEngaged) return "kill switch";
        if (!_grant.IsValid(_time.GetUtcNow())) return "grant ended";
        return null;
    }

    /// <summary>Runs one tool (not finish / give_up) and records it in the ledger. Never throws except for cancellation.</summary>
    public async Task<RepoToolOutput> ExecuteAsync(RepoToolCall call, RepoFixLedger ledger, int step, CancellationToken ct)
    {
        if (Blocked() is { } why)
        {
            await _audit.RecordAsync(call.Tool, PermissionTier.Level1Read, "refused", why, ct).ConfigureAwait(false);
            return new(false, $"{call.Tool}: stopped ({why}); nothing more may be done");
        }
        try
        {
            switch (call.Tool)
            {
                case "list_dir":
                {
                    ledger.ExplorationSinceEdit++;
                    var o = _files.ListDir(call.Str("path", "dir", "folder"));
                    if (o.Ok) ledger.Listed.Add(_scope.Resolve(call.Str("path", "dir", "folder"), directory: true).Relative);
                    await _audit.RecordAsync("list_dir", PermissionTier.Level1Read, o.Ok ? "done" : "refused", "path=" + (call.Str("path", "dir", "folder") ?? "."), ct).ConfigureAwait(false);
                    return Count(o, ledger);
                }
                case "read_file":
                {
                    var path = call.Str("path", "file");
                    var o = ReadFile(path, call.Int("start", "start_line", "from"), call.Int("end", "end_line", "to"), ledger, step, call.Bool("outline"));
                    await _audit.RecordAsync("read_file", PermissionTier.Level1Read, o.Ok ? "done" : "refused", "path=" + path, ct).ConfigureAwait(false);
                    return Count(o, ledger);
                }
                case "search_text":
                {
                    ledger.ExplorationSinceEdit++;
                    var pattern = call.Str("pattern", "query", "text");
                    var o = _files.Search(pattern, call.Str("path", "dir"), call.Str("glob", "file_pattern"), call.Bool("regex"), call.Bool("ignore_case"));
                    if (o.Ok) ledger.Searches.Add($"\"{Clip(pattern ?? "", 40)}\"{(call.Str("path", "dir") is { Length: > 0 } sp ? " in " + sp : "")} -> {FirstLineCount(o.Text)}");
                    await _audit.RecordAsync("search_text", PermissionTier.Level1Read, o.Ok ? "done" : "refused", "path=" + (call.Str("path", "dir") ?? "."), ct).ConfigureAwait(false);
                    return Count(o, ledger);
                }
                case "edit_file":
                    return await EditAsync(call, ledger, step, ct).ConfigureAwait(false);
                case "run_tests":
                    return await TestsAsync(call, ledger, step, ct).ConfigureAwait(false);
                case "git_diff":
                {
                    var o = await _run.GitDiffAsync(ct).ConfigureAwait(false);
                    await _audit.RecordAsync("git_diff", PermissionTier.Level1Read, o.Ok ? "done" : "failed", "read-only git diff", ct).ConfigureAwait(false);
                    return o;
                }
                default:
                    ledger.Refusals++;
                    return new(false, $"'{Clip(call.Tool, 40)}' is not a tool. Tools: {string.Join(", ", ToolNames)}");
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            await _audit.RecordAsync(call.Tool, PermissionTier.Level1Read, "failed", ex.GetType().Name, ct).ConfigureAwait(false);
            return new(false, $"{call.Tool} failed ({ex.GetType().Name})");
        }
    }

    private static RepoToolOutput Count(RepoToolOutput o, RepoFixLedger ledger)
    {
        if (!o.Ok) ledger.Refusals++;
        return o;
    }

    /// <summary>RF2: names from the task (RepoFixSymbols): a repeated read shows the lines around them.</summary>
    public IReadOnlyList<string> Symbols { get; set; } = Array.Empty<string>();

    /// <summary>Lines shown again when a range is read a second time.</summary>
    public const int RepeatExcerptLines = 40;

    /// <summary>read_file with memory: a long file without a start answers with its OUTLINE; a range that was already read is NOT read again (a wasted
    /// step: the answer is the key lines of it plus "now edit or search elsewhere"); a new range is read, remembered and becomes the code in focus.</summary>
    private RepoToolOutput ReadFile(string? path, int? start, int? end, RepoFixLedger ledger, int step, bool wantOutline = false)
    {
        ledger.ExplorationSinceEdit++;
        var p = _scope.Resolve(path);
        if (!p.Ok) return _files.ReadFile(path, start, end);
        var total = _files.LineCount(path);
        if (total is null) return _files.ReadFile(path, start, end);
        if (wantOutline)
        {
            var outline = _files.Outline(path);
            if (outline.Ok) { ledger.Reads.Add($"{p.Relative} outline ({total} lines)"); ledger.NoteGist(p.Relative, outline.Text); }
            return outline;
        }
        // owner 2026-12-15: a file is read COMPLETELY, page by page (500 lines a page, fewer when long lines would not fit the window): read_file
        // without a start goes on from where the last page ended, until the last line
        var paging = start is null && end is null;
        if (paging && ledger.ReadCursor.TryGetValue(p.Relative, out var cursor)) start = cursor;
        var s = Math.Max(1, start ?? 1);
        var e = Math.Min(total.Value, end is { } en && en >= s ? en : s + RepoFileTools.MaxReadLines - 1);
        if (s <= total && ledger.CoveredBy(p.Relative, s, e) is { } earlier)
        {
            ledger.WastedReads++;
            var excerpt = RepeatExcerpt(p, s, e);
            return new(true, $"ALREADY READ: you read {p.Relative} lines {s}-{e} at step {earlier}; reading it again is a wasted step ({ledger.WastedReads} so far). "
                + "The key lines again (do NOT read them again):\n" + excerpt
                + "\nNext: make your edit with edit_file (copy the exact lines above, without the 'N| ' prefixes), or search somewhere else.");
        }
        var o = _files.ReadFile(path, start, end);
        if (!o.Ok) return o;
        var m = System.Text.RegularExpressions.Regex.Match(o.Text.Split('\n')[0], @"lines (\d+)-(\d+) of");
        if (m.Success)
        {
            var a = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
            var b = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            ledger.RecordRead(p.Relative, a, b, step);
            ledger.Focus = new RepoFocus(p.Relative, a, b, step, o.Text);
        }
        ledger.NoteGist(p.Relative, o.Text);
        ledger.Reads.Add(ReadLabel(o.Text, path));
        // the page cursor: where the next read_file without a start goes on; removed at the last line
        if (m.Success)
        {
            var last = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            if (last < total) { ledger.ReadCursor[p.Relative] = last + 1; return new(true, o.Text + $"\n(page done: lines {s}-{last} of {total}; read_file {{\"path\":\"{p.Relative}\"}} again WITHOUT start continues at line {last + 1}, until the end)"); }
            ledger.ReadCursor.Remove(p.Relative);
        }
        return o;
    }

    /// <summary>At most 40 numbered lines of an already-read range: around the task's names when they occur there, else its first lines.</summary>
    private string RepeatExcerpt(RepoPath p, int s, int e)
    {
        List<string> lines;
        try { lines = RepoFileTools.SplitLines(RepoFileTools.ReadText(p.Full)); } catch (Exception) { return "(the file could not be read again)"; }
        e = Math.Min(e, lines.Count);
        var keep = new SortedSet<int>();
        var terms = Symbols.Select(RepoFixSymbols.SearchTerm).Where(t => t.Length >= 3).Distinct().ToList();
        for (var i = s; i <= e && keep.Count < RepeatExcerptLines; i++)
        {
            if (!terms.Any(t => lines[i - 1].Contains(t, StringComparison.Ordinal))) continue;
            for (var j = Math.Max(s, i - 6); j <= Math.Min(e, i + 6) && keep.Count < RepeatExcerptLines; j++) keep.Add(j);
        }
        if (keep.Count == 0) for (var i = s; i <= Math.Min(e, s + RepeatExcerptLines - 1); i++) keep.Add(i);
        var sb = new System.Text.StringBuilder();
        var prev = -1;
        foreach (var i in keep)
        {
            if (prev > 0 && i != prev + 1) sb.Append("...\n");
            var l = lines[i - 1];
            if (l.Length > RepoFileTools.MaxLineChars) l = l[..RepoFileTools.MaxLineChars] + " [line cut]";
            sb.Append(i).Append("| ").Append(l).Append('\n');
            prev = i;
        }
        return sb.ToString().TrimEnd();
    }

    private async Task<RepoToolOutput> EditAsync(RepoToolCall call, RepoFixLedger ledger, int step, CancellationToken ct)
    {
        var path = call.Str("path", "file");
        var oldText = call.Str("old", "old_text", "search", "find") ?? "";
        var newText = call.Str("new", "new_text", "replace", "replacement") ?? "";
        var p = _scope.Resolve(path, mustExist: false);
        if (!p.Ok)
        {
            ledger.Edits.Add(new RepoEditRecord(p.Relative, false, 0, false, null, step, p.Reason));
            ledger.Refusals++;
            await _audit.RecordAsync("edit_file", PermissionTier.Level3Execute, "refused", $"path={path}; reason={p.Reason}", ct).ConfigureAwait(false);
            return new(false, $"edit_file {p.Relative}: {p.Reason}");
        }
        var rel = p.Relative;
        var r = await _coding.ApplyExactReplaceAsync(_scope.Root, rel, oldText, newText, _backupRoot, explicitUserApproved: true, ct).ConfigureAwait(false);
        var hint = "";
        if (r.Code == ExactEditCode.NotFound && StripLineNumbers(oldText) is { } stripped)
        {
            // a common slip: the "N| " prefixes of read_file were copied. Retried ONCE without them, and the observation says so.
            var r2 = await _coding.ApplyExactReplaceAsync(_scope.Root, rel, stripped, StripLineNumbers(newText) ?? newText, _backupRoot, explicitUserApproved: true, ct).ConfigureAwait(false);
            if (r2.Succeeded || r2.Code != ExactEditCode.NotFound) { r = r2; hint = " (the 'N| ' line-number prefixes you copied were removed first)"; }
        }
        ledger.Edits.Add(new RepoEditRecord(rel, r.Succeeded, r.Line, r.Created, r.BackupPath, step, r.Detail));
        if (!r.Succeeded) ledger.Refusals++;
        await _audit.RecordAsync("edit_file", PermissionTier.Level3Execute, r.Succeeded ? "done" : "not_applied",
            $"path={rel}; code={r.Code}; line={r.Line}; backup={(r.BackupPath is null ? "none" : "kept")}", ct).ConfigureAwait(false);
        if (!r.Succeeded) return new(false, $"edit_file {rel}: NOT applied: {r.Detail}");
        ledger.ExplorationSinceEdit = 0;
        ledger.Changed(rel);
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeFileChanged(Observer, new VAANI.Wiring.Preview.CodeFileChange(_grant.TaskId, _scope.Root, rel, r.BackupPath, r.Created, r.Line, step));
        // show the changed region so the model can check it (a real read-back of the file on disk); it becomes the code in focus
        var a = Math.Max(1, r.Line - 3);
        var b = r.Line + Math.Max(4, CompatLineCount(newText) + 3);
        var after = _files.ReadFile(rel, a, b);
        if (after.Ok)
        {
            var m = System.Text.RegularExpressions.Regex.Match(after.Text.Split('\n')[0], @"lines (\d+)-(\d+) of");
            if (m.Success)
            {
                a = int.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
                b = int.Parse(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
                ledger.RecordRead(rel, a, b, step);
            }
            ledger.Focus = new RepoFocus(rel, a, b, step, after.Text);
        }
        // RF2: Vaani's own syntax check of a changed Python file (parses only; only when the grant includes running the project's tools)
        var check = "";
        if (_grant.AllowsTests && await _run.PythonSyntaxCheckAsync(rel, ct).ConfigureAwait(false) is { } sc)
        {
            ledger.SyntaxChecks.Add(sc);
            check = sc.Ok ? "\nSyntax check (python parses the file): ok." : "\nSyntax check FAILED (fix this first):\n" + sc.Detail;
            await _audit.RecordAsync("syntax_check", PermissionTier.Level3Execute, sc.Ok ? "passed" : "failed", "path=" + rel, ct).ConfigureAwait(false);
        }
        return new(true, $"edit_file {rel}: ok, {r.Detail}{hint}.\nThe file now reads:\n{after.Text}{check}\nNext: if the folder has tests for this code, run them once (run_tests), then git_diff and finish.");
    }

    private static int CompatLineCount(string s) => s.Split('\n').Length;

    /// <summary>The text without "N| " prefixes when EVERY non-empty line has one; null otherwise.</summary>
    public static string? StripLineNumbers(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var lines = text.Replace("\r\n", "\n").Split('\n');
        var rx = new System.Text.RegularExpressions.Regex(@"^\s*\d+\| ?");
        if (!lines.Where(l => l.Length > 0).All(l => rx.IsMatch(l))) return null;
        return string.Join("\n", lines.Select(l => l.Length == 0 ? l : rx.Replace(l, "", 1)));
    }

    private async Task<RepoToolOutput> TestsAsync(RepoToolCall call, RepoFixLedger ledger, int step, CancellationToken ct)
    {
        var raw = call.Str("command", "cmd");
        if (!_grant.AllowsTests)
        {
            ledger.Refusals++;
            await _audit.RecordAsync("run_tests", PermissionTier.Level3Execute, "refused", "the grant does not include running tests", ct).ConfigureAwait(false);
            return new(false, "run_tests: the person's grant for this task does not include running tests");
        }
        var parsed = RepoTestCommands.Parse(raw, _scope);
        if (!parsed.Ok)
        {
            ledger.Refusals++;
            await _audit.RecordAsync("run_tests", PermissionTier.Level3Execute, "refused", "not an allowed test command", ct).ConfigureAwait(false);
            return new(false, "run_tests refused: " + parsed.Refusal);
        }
        var cmd = parsed.Command!;
        // the guard + kill switch see the EXACT command, every time (the grant's yes does not skip the guard)
        var decision = _permissions.Authorize("repo-agent", $"Run the project's own tests in the folder {_scope.Root}: {cmd.Display}", PermissionTier.Level3Execute,
            explicitUserConfirmed: true, isVoiceInput: false, asrConfidence: null);
        if (!decision.Allowed)
        {
            ledger.Refusals++;
            await _audit.RecordAsync("run_tests", PermissionTier.Level3Execute, "refused", "command=" + cmd.Display + "; reason=" + decision.Reason, ct).ConfigureAwait(false);
            return new(false, "run_tests refused: " + decision.Reason);
        }
        await _audit.RecordAsync("run_tests", PermissionTier.Level3Execute, "authorized", "command=" + cmd.Display, ct).ConfigureAwait(false);
        var run = await _run.RunTestsAsync(cmd, ct).ConfigureAwait(false);
        ledger.Tests.Add((step, run));
        ledger.LastTestKeyLines.Clear();
        ledger.LastTestKeyLines.AddRange(KeyLines(run.Output));
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeTestRan(Observer, new VAANI.Wiring.Preview.CodeTestResult(_grant.TaskId, cmd.Display, run.Started, run.Passed, run.Summary, step));
        await _audit.RecordAsync("run_tests", PermissionTier.Level3Execute, run.Passed ? "passed" : run.Started ? "failed" : "not_started",
            $"command={cmd.Display}; summary={run.Summary}; ms={run.ElapsedMs}", ct).ConfigureAwait(false);
        return new(run.Started, $"run_tests `{cmd.Display}`: {run.Summary}\n{run.Output}".TrimEnd());
    }

    private static readonly System.Text.RegularExpressions.Regex KeyLine = new(@"(FAILED|ERROR|Error|error:|Exception|assert|Traceback|failed)",
        System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    /// <summary>Up to 4 lines of a test output that name failures / errors (the notebook keeps them after the output scrolls out).</summary>
    public static IReadOnlyList<string> KeyLines(string? output) =>
        (output ?? "").Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0 && KeyLine.IsMatch(l)).Distinct().TakeLast(4).ToList();

    private static string ReadLabel(string text, string? path)
    {
        // "File a/b.py, lines 1-120 of 300:" -> "a/b.py 1-120"
        var first = text.Split('\n')[0];
        var m = System.Text.RegularExpressions.Regex.Match(first, @"^File (.+), lines (\d+)-(\d+) of (\d+):");
        return m.Success ? $"{m.Groups[1].Value} {m.Groups[2].Value}-{m.Groups[3].Value}/{m.Groups[4].Value}" : (path ?? "?");
    }

    private static string FirstLineCount(string text)
    {
        var m = System.Text.RegularExpressions.Regex.Match(text, @": (\d+) matching lines in (\d+) files");
        return m.Success ? $"{m.Groups[1].Value} hits in {m.Groups[2].Value} files" : "done";
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "...";
}
