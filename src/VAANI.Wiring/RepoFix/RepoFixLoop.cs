// RF 2026-12-14: the tool loop of repo_fix. One model call per step through Vaani's normal brain route (the delegate the factory passes: hosting first,
// then the self brain; Private privacy), one tool per step. The loop never decides "fixed": the final answer is built from the ledger (files changed AND
// read back, tests run after the last change and what they said) and says what is unfinished.
// RF3 2026-12-14 (owner: "free hands: no time limit and no step count limit like other agents do it"): there is NO step cap and NO wall clock. The
// loop stops only on (a) finish / give_up, (b) NO PROGRESS: Patience consecutive steps without new information (a new file region, a new search
// result, a new test / diff output) or a successful edit, (c) the person's stop / E-STOP / kill switch / grant end, (d) machine protection: system
// commit free below MinCommitFreeGb, or the brain unreachable / over quota after the retries: the loop PAUSES IN PLACE, says why, keeps its notebook
// and goes on by itself when the cause clears (the person's Stop still ends it). RF4 (owner, again): no fixed step or time number of any kind; the
// no-progress patience (40) only catches exact loops. Memory lives OUTSIDE the 8,192-token window: the ledger is the notebook,
// older notes are summarized into it (compaction, model first, deterministic fallback), every raw observation is kept on disk (recall_step).
using System.Diagnostics;
using System.Text;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;

namespace VAANI.Wiring.RepoFix;

public sealed record RepoFixOptions
{
    /// <summary>Exact-loop protection only: steps in a row without ANY new information and without a successful edit before the loop stops as "no
    /// progress". A long exploration that keeps finding new regions / hits / test output is never stopped.</summary>
    public int Patience { get; init; } = 40;
    /// <summary>How long a paused loop waits before it checks again whether the cause cleared (memory back, brain answering).</summary>
    public TimeSpan PauseRecheck { get; init; } = TimeSpan.FromSeconds(60);
    /// <summary>The wait of a paused loop (tests replace it). Default: <see cref="PauseRecheck"/>.</summary>
    public Func<CancellationToken, Task>? PauseWait { get; init; }
    /// <summary>Time for one model call (an HTTP guard, not a thinking limit; a timed-out call is retried).</summary>
    public TimeSpan StepTimeout { get; init; } = TimeSpan.FromMinutes(3);
    /// <summary>Waits before the retries of a failed model call; after the last one the loop PAUSES and says why.</summary>
    public IReadOnlyList<TimeSpan> BrainRetryDelays { get; init; } = new[] { TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(20), TimeSpan.FromSeconds(60) };
    /// <summary>Machine protection: below this much free system commit (GB) the loop pauses (the main brain grows per request).</summary>
    public double MinCommitFreeGb { get; init; } = 8;
    /// <summary>Reads free system commit in GB (null = unknown, never pauses). Default: GlobalMemoryStatusEx.</summary>
    public Func<double?> CommitFreeGb { get; init; } = MachineMemory.CommitFreeGb;
    /// <summary>The model's window (the main brain's plain path: 8,192 tokens).</summary>
    public int ContextTokens { get; init; } = 8192;
    public int AnswerTokens { get; init; } = 900;
    /// <summary>Kept free for the chat template, tokenizer differences and the estimate's error.</summary>
    public int SafetyTokens { get; init; } = 600;
    /// <summary>The last observations shown in full-ish (older ones are in the notebook and on disk).</summary>
    public int RecentObservations { get; init; } = 2;
    /// <summary>The grant includes running the project's own tests (owner decision; default on and said on the card).</summary>
    public bool AllowTests { get; init; } = true;
    /// <summary>Search the task's names before the first step (no step used).</summary>
    public bool AutoScout { get; init; } = true;
    /// <summary>A hypothesis nudge after every this many looks without an edit (a nudge, never a block).</summary>
    public int ExploreNudgeEvery { get; init; } = 8;
    /// <summary>A test reminder when an edit is this many steps old and untested.</summary>
    public int TestNudgeAfter { get; init; } = 6;
    /// <summary>Active (not yet summarized) notes kept before the oldest are compacted into the notebook.</summary>
    public int CompactNotesAbove { get; init; } = 10;
    /// <summary>The summary part of the notebook is compacted again above this many characters.</summary>
    public int SummaryMaxChars { get; init; } = 1600;

    /// <summary>Tokens the user message may use: window - answer - safety - system text.</summary>
    public int UserBudget(string system) => ContextTokens - AnswerTokens - SafetyTokens - RepoFixPrompt.EstimateTokens(system);
}

/// <summary>Free system commit (page file + RAM) in GB; null when it cannot be read.</summary>
public static class MachineMemory
{
    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        public uint Length, MemoryLoad;
        public ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx buffer);

    public static double? CommitFreeGb()
    {
        try
        {
            var m = new MemoryStatusEx { Length = (uint)System.Runtime.InteropServices.Marshal.SizeOf<MemoryStatusEx>() };
            return GlobalMemoryStatusEx(ref m) ? m.AvailPageFile / (1024.0 * 1024 * 1024) : null;
        }
        catch (Exception) { return null; }
    }
}

public enum RepoFixEnd { Finished, GaveUp, NoProgress, Stopped, Grant, Cancelled }

public sealed record RepoFixReport(RepoFixEnd End, string Spoken, IReadOnlyList<string> ChangedFiles, bool TestsPassedAfterLastChange, int Steps, TimeSpan Elapsed,
    string? ModelSummary, string Markdown)
{
    public bool AnyChange => ChangedFiles.Count > 0;
    /// <summary>The last reason the loop paused for (machine protection), or null when it never paused.</summary>
    public string? PauseReason { get; init; }
    /// <summary>How many times the loop paused and went on again.</summary>
    public int Pauses { get; init; }
}

public sealed class RepoFixLoop
{
    private readonly Func<ModelRequest, CancellationToken, Task<string>> _model;
    private readonly RepoFixTools _tools;
    private readonly RepoFixOptions _options;
    private readonly TimeProvider _time;

    /// <param name="resume">The notebook of an earlier run of the same task (resume after a stop / restart of the task): the loop goes on from it.</param>
    public RepoFixLoop(Func<ModelRequest, CancellationToken, Task<string>> model, RepoFixTools tools, RepoFixOptions? options = null, TimeProvider? time = null,
        RepoFixLedger? resume = null, int resumeAfterStep = 0)
    {
        _model = model ?? throw new ArgumentNullException(nameof(model));
        _tools = tools ?? throw new ArgumentNullException(nameof(tools));
        _options = options ?? new RepoFixOptions();
        _time = time ?? TimeProvider.System;
        Ledger = resume ?? new RepoFixLedger();
        _startStep = Math.Max(0, resumeAfterStep);
    }

    private readonly int _startStep;

    public RepoFixLedger Ledger { get; }

    /// <summary>Said to the person when the loop pauses / goes on (the runtime's chat announcement). Null = only the report says it.</summary>
    public Action<string>? Notify { get; init; }

    /// <summary>Times the loop paused.</summary>
    public int Pauses { get; private set; }

    /// <summary>The largest user message the loop sent (estimated tokens), for the window-budget tests and the report.</summary>
    public int MaxPromptTokens { get; private set; }

    /// <summary>Where every raw observation is kept (step-NNNN.md) and the notebook is saved (notebook.md). Null = in memory only (recall_step then says so).</summary>
    public string? StepsFolder { get; init; }

    /// <summary>Compactions done (model / fallback), for the report and the tests.</summary>
    public int Compactions { get; private set; }
    public int CompactionFallbacks { get; private set; }

    /// <summary>Steps in a row without progress at the end of the run (no-progress detection).</summary>
    public int StepsWithoutProgress { get; private set; }

    private readonly HashSet<string> _seenOutputs = new(StringComparer.Ordinal);
    private string? _pauseReason;

    public async Task<RepoFixReport> RunAsync(string task, LanguageCode lang, Action<int, int>? progress, CancellationToken ct)
    {
        var started = _time.GetUtcNow();
        var sw = Stopwatch.StartNew();
        var system = RepoFixPrompt.System(lang);
        var budget = _options.UserBudget(system);
        var recent = new List<RepoFixPrompt.Observation>();
        var finishRefused = 0;
        string? lastKey = null; var sameKey = 0;
        string? warning = null;
        string? modelSummary = null; string? giveUp = null;
        var end = RepoFixEnd.Finished;
        var step = _startStep;
        var symbols = RepoFixSymbols.FromTask(task);
        _tools.Symbols = symbols;
        if (StepsFolder is { } sf) { try { Directory.CreateDirectory(sf); } catch (Exception) { } }
        // owner 2026-12-15 (Live Preview): the observer hears the start and the end; it never changes the loop
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeStarted(_tools.Observer, new VAANI.Wiring.Preview.CodeTaskStart(_tools.Grant.TaskId, _tools.Scope.Root, _tools.ObservedAs, _tools.Scope.Name, lang));
        try
        {
            if (_startStep > 0) recent.Add(new(_startStep, "resumed", $"You are CONTINUING this task after step {_startStep}: your notebook above holds what you already did. Go on from there; do not redo it."));
            else if (_options.AutoScout && symbols.Count > 0 && _tools.Blocked() is null)
            {
                var scout = await ScoutAsync(symbols, ct).ConfigureAwait(false);
                if (scout.Length > 0) { recent.Add(new(0, "automatic search for the names in the task (no step used)", scout)); Save(0, "automatic search", scout); }
            }
            while (true)
            {
                step++;
                ct.ThrowIfCancellationRequested();
                if (_tools.Blocked() is { } why) { end = why == "kill switch" ? RepoFixEnd.Stopped : RepoFixEnd.Grant; step--; break; }
                if (_options.CommitFreeGb() is { } free && free < _options.MinCommitFreeGb)
                {
                    // machine protection: pause IN PLACE until memory is back (the person's Stop / E-STOP still ends it at once)
                    _pauseReason = RepoFixText.PauseMemory(lang, free, _options.MinCommitFreeGb);
                    Ledger.StepLog.Add($"{step}: paused: commit free {free:0.0} GB < {_options.MinCommitFreeGb:0.#} GB");
                    await PauseUntilAsync(lang, () => !(_options.CommitFreeGb() is { } f && f < _options.MinCommitFreeGb), ct).ConfigureAwait(false);
                    if (_tools.Blocked() is { } why2) { end = why2 == "kill switch" ? RepoFixEnd.Stopped : RepoFixEnd.Grant; step--; break; }
                }
                progress?.Invoke(step, 0);
                await CompactAsync(ct).ConfigureAwait(false);
                var directive = Directive(step);
                if (directive is not null) warning = warning is null ? directive : warning + " " + directive;
                var user = RepoFixPrompt.BuildUser(task, _tools.Scope.Name, Ledger, recent, step, 0, TimeSpan.Zero, budget, warning, symbols);
                warning = null;
                MaxPromptTokens = Math.Max(MaxPromptTokens, RepoFixPrompt.EstimateTokens(user));
                var request = new ModelRequest(system, user, _options.AnswerTokens);
                var (answer, failure) = await AskAsync(request, ct).ConfigureAwait(false);
                while (answer is null)
                {
                    // the brain is unreachable / over quota even after the retries: pause IN PLACE, say why, try again after each wait
                    _pauseReason = RepoFixText.PauseBrain(lang, failure ?? "no answer");
                    Ledger.StepLog.Add($"{step}: paused: the brain did not answer after {_options.BrainRetryDelays.Count + 1} tries ({failure})");
                    string? retry = null; string? retryFailure = null;
                    await PauseUntilAsync(lang, null, ct, async token => { (retry, retryFailure) = await AskAsync(request, token).ConfigureAwait(false); return retry is not null; }).ConfigureAwait(false);
                    answer = retry; failure = retryFailure;
                }

                var call = RepoToolCallParser.Parse(answer, out var parseError);
                if (call is null)
                {
                    Ledger.StepLog.Add($"{step}: unusable answer ({parseError})");
                    warning = $"your last answer could not be used ({parseError}). Answer with ONE JSON object: {{\"note\":...,\"tool\":...,\"args\":{{...}}}}";
                    if (NoProgress(false)) { end = RepoFixEnd.NoProgress; break; }
                    continue;
                }
                if (call.Note.Length > 0) Ledger.Notes.Add($"[{step}] {Clip(call.Note, 200)}");
                if (call.Str("plan", "hypothesis") is { Length: > 0 } plan) Ledger.Plan = Clip(plan, 400);
                if (call.Str("open", "question") is { Length: > 0 } open) { Ledger.OpenQuestions.Add(Clip(open, 200)); while (Ledger.OpenQuestions.Count > 6) Ledger.OpenQuestions.RemoveAt(0); }

                if (call.Tool == "finish")
                {
                    if (Ledger.ChangedFiles.Count == 0 && finishRefused == 0)
                    {
                        finishRefused++;
                        Ledger.StepLog.Add($"{step}: finish refused (no change made yet)");
                        recent.Add(new(step, "finish", "finish refused: no file has been changed yet (edit_file has not reported ok). Make the change, or use give_up with the reason."));
                        Trim(recent);
                        if (NoProgress(false)) { end = RepoFixEnd.NoProgress; break; }
                        continue;
                    }
                    modelSummary = call.Str("summary", "message", "reason");
                    end = RepoFixEnd.Finished;
                    Ledger.StepLog.Add($"{step}: finish");
                    break;
                }
                if (call.Tool == "give_up")
                {
                    giveUp = call.Str("reason", "summary", "message") ?? "no reason given";
                    end = RepoFixEnd.GaveUp;
                    Ledger.StepLog.Add($"{step}: give_up");
                    break;
                }

                var key = call.Key;
                sameKey = key == lastKey ? sameKey + 1 : 0;
                lastKey = key;
                RepoFixPrompt.Observation obs;
                bool progressed;
                if (call.Tool == "recall_step")
                {
                    obs = new(step, RepoFixPrompt.CallLabel(call), Recall(call.Int("step", "n")));
                    progressed = false;   // old information: never progress
                    Ledger.StepLog.Add($"{step}: recall_step {call.Int("step", "n")}");
                }
                else if (sameKey >= 2 && call.Tool is not ("run_tests" or "git_diff"))
                {
                    obs = new(step, RepoFixPrompt.CallLabel(call), "You already made exactly this call twice with the same result. Do something different.");
                    if (IsExploration(call.Tool)) { Ledger.WastedReads++; Ledger.ExplorationSinceEdit++; }
                    progressed = false;
                    Ledger.StepLog.Add($"{step}: repeated {call.Tool}");
                }
                else
                {
                    var editsBefore = Ledger.Edits.Count;
                    var o = await _tools.ExecuteAsync(call, Ledger, step, ct).ConfigureAwait(false);
                    obs = new(step, RepoFixPrompt.CallLabel(call), o.Text);
                    progressed = IsProgress(call.Tool, o, editsBefore);
                    Ledger.StepLog.Add($"{step}: {RepoFixPrompt.CallLabel(call)} -> {(o.Ok ? "ok" : "refused/failed")}: {Clip(o.Text.Split('\n')[0], 160)}");
                }
                Save(step, obs.Call, obs.Text);
                recent.Add(obs);
                Trim(recent);
                if (NoProgress(progressed)) { end = RepoFixEnd.NoProgress; break; }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            end = RepoFixEnd.Cancelled;
        }
        sw.Stop();
        var t = _time.GetUtcNow() - started;
        if (t < sw.Elapsed) t = sw.Elapsed;
        SaveNotebook();
        var report = Build(end, lang, Math.Max(0, step), t, modelSummary, giveUp) with { PauseReason = _pauseReason, Pauses = Pauses };
        VAANI.Wiring.Preview.CodeTaskObserverExtensions.SafeFinished(_tools.Observer, new VAANI.Wiring.Preview.CodeTaskEnd(_tools.Grant.TaskId, end.ToString(), report.ChangedFiles));
        return report;
    }

    /// <summary>Pauses in place: says why (Notify), saves the notebook, waits (PauseWait / PauseRecheck) until <paramref name="cleared"/> (or the
    /// <paramref name="probe"/>) says the cause is gone, then says it goes on. Never gives up by itself: only the person's stop ends a pause.</summary>
    private async Task PauseUntilAsync(LanguageCode lang, Func<bool>? cleared, CancellationToken ct, Func<CancellationToken, Task<bool>>? probe = null)
    {
        Pauses++;
        SaveNotebook();
        try { Notify?.Invoke(RepoFixText.Pausing(lang, _pauseReason ?? "")); } catch (Exception) { }
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            if (_tools.Blocked() is not null) return;
            if (_options.PauseWait is { } wait) await wait(ct).ConfigureAwait(false);
            else await Task.Delay(_options.PauseRecheck, ct).ConfigureAwait(false);
            if (_tools.Blocked() is not null) return;
            if (cleared is not null && cleared()) break;
            if (probe is not null && await probe(ct).ConfigureAwait(false)) break;
        }
        Ledger.StepLog.Add("resumed after the pause");
        try { Notify?.Invoke(RepoFixText.Resumed(lang)); } catch (Exception) { }
    }

    // ---- RF6 2026-12-14: what counts as NEW information (examiner full30_v2: one instance cycled read -> edit -> git_diff for 584 steps, every
    // edit made the re-read look "new"). No fixed number anywhere; only the definition of progress is strict:
    //  - read_file: new only if it shows a line CONTENT of that file never seen before (line numbers ignored: a re-read after an edit elsewhere is not
    //    new; a region the edit changed is new);
    //  - search_text: new only if it finds a hit (file + text, line number ignored) never seen before;
    //  - list_dir: new only if the listing was never seen;
    //  - git_diff: never progress (it only shows her own edits);
    //  - run_tests: new only if the output (timings removed) was never seen;
    //  - edit_file: progress only if the file reaches a content it never had (A -> B -> A is no progress) AND the edit touches a NEW hunk
    //    (another file, or more than 5 lines away from every earlier edit of that file); a re-edit of the same hunk counts once a test result changes.

    private readonly Dictionary<string, HashSet<string>> _seenLines = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenHits = new(StringComparer.Ordinal);
    private readonly Dictionary<string, HashSet<string>> _fileStates = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, List<int>> _editLines = new(StringComparer.OrdinalIgnoreCase);

    private static readonly System.Text.RegularExpressions.Regex ReadHeader = new(@"^File (.+?), lines \d+-\d+ of \d+:", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex NumberedLine = new(@"^\d+\| ?(.*)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex HitLine = new(@"^(.+?):\d+: (.*)$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    private static readonly System.Text.RegularExpressions.Regex Timing = new(@"\b\d+(\.\d+)?\s*(s|ms|sec|seconds)\b|\d{1,2}:\d{2}(:\d{2})?|Duration: [^,\n]+", System.Text.RegularExpressions.RegexOptions.CultureInvariant);

    private bool IsProgress(string tool, VAANI.Agents.RepoFix.RepoToolOutput o, int editsBefore)
    {
        if (!o.Ok) return false;
        switch (tool)
        {
            case "read_file":
            {
                if (o.Text.StartsWith("ALREADY READ", StringComparison.Ordinal)) return false;
                var lines = o.Text.Split('\n');
                var h = ReadHeader.Match(lines[0]);
                if (!h.Success) return _seenOutputs.Add(Hash("outline", o.Text));   // an outline: new the first time
                if (!_seenLines.TryGetValue(h.Groups[1].Value, out var seen)) _seenLines[h.Groups[1].Value] = seen = new(StringComparer.Ordinal);
                var any = false;
                foreach (var l in lines.Skip(1))
                {
                    var m = NumberedLine.Match(l.TrimEnd('\r'));
                    if (!m.Success || m.Groups[1].Value.Trim().Length == 0) continue;
                    if (seen.Add(m.Groups[1].Value.TrimEnd())) any = true;
                }
                return any;
            }
            case "search_text":
            {
                var any = false;
                foreach (var l in o.Text.Split('\n').Skip(1))
                {
                    var m = HitLine.Match(l.TrimEnd('\r'));
                    if (m.Success && _seenHits.Add(m.Groups[1].Value + "\u0001" + m.Groups[2].Value)) any = true;
                }
                return any;
            }
            case "list_dir":
                return _seenOutputs.Add(Hash(tool, o.Text));
            case "run_tests":
                return _seenOutputs.Add(Hash(tool, Timing.Replace(o.Text, "#")));
            case "edit_file":
            {
                if (Ledger.Edits.Count <= editsBefore || !Ledger.Edits[^1].Ok) return false;
                var e = Ledger.Edits[^1];
                var states = _fileStates.TryGetValue(e.Path, out var st) ? st : _fileStates[e.Path] = new(StringComparer.Ordinal);
                if (states.Count == 0 && e.Backup is { } bk) { try { states.Add(HashBytes(File.ReadAllBytes(bk))); } catch (Exception) { } }
                string now;
                try { now = HashBytes(File.ReadAllBytes(Path.Combine(_tools.Scope.Root, e.Path.Replace('/', Path.DirectorySeparatorChar)))); }
                catch (Exception) { return false; }
                var newState = states.Add(now);   // false: the file is back to a content it had before (A -> B -> A)
                var lines = _editLines.TryGetValue(e.Path, out var el) ? el : _editLines[e.Path] = new();
                var newHunk = lines.All(x => Math.Abs(x - e.Line) > 5);
                lines.Add(e.Line);
                if (!newState) Ledger.StepLog.Add($"edit of {e.Path} brought back an earlier content (oscillation): not progress");
                return newState && newHunk;
            }
            default:
                return false;   // git_diff and anything else: never progress
        }
    }

    private static string HashBytes(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(b), 0, 16);

    /// <summary>Counts steps without progress; true when the patience is used up.</summary>
    private bool NoProgress(bool progressed)
    {
        StepsWithoutProgress = progressed ? 0 : StepsWithoutProgress + 1;
        return StepsWithoutProgress >= Math.Max(1, _options.Patience);
    }

    private static string Hash(string tool, string text) =>
        tool + ":" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(text ?? "")), 0, 12);

    /// <summary>One model call with the retries; (null, reason) when it never answered. Caller cancel is rethrown.</summary>
    private async Task<(string? Answer, string? Failure)> AskAsync(ModelRequest req, CancellationToken ct)
    {
        string? failure = null;
        for (var attempt = 0; attempt <= _options.BrainRetryDelays.Count; attempt++)
        {
            if (attempt > 0)
            {
                var d = _options.BrainRetryDelays[attempt - 1];
                if (d > TimeSpan.Zero) await Task.Delay(d, ct).ConfigureAwait(false);
            }
            try
            {
                using var stepCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                stepCts.CancelAfter(_options.StepTimeout);
                return (await _model(req, stepCts.Token).ConfigureAwait(false), null);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex)
            {
                failure = Describe(ex);
                Ledger.StepLog.Add($"model call failed ({failure}); attempt {attempt + 1} of {_options.BrainRetryDelays.Count + 1}");
            }
        }
        return (null, failure);
    }

    /// <summary>A short, secret-free reason: quota / unreachable / timeout / other.</summary>
    public static string Describe(Exception ex)
    {
        var m = ex.Message ?? "";
        if (m.Contains("429", StringComparison.Ordinal) || m.Contains("quota", StringComparison.OrdinalIgnoreCase) || m.Contains("rate limit", StringComparison.OrdinalIgnoreCase))
            return "the main brain refused more requests (HTTP 429: quota or rate limit)";
        if (ex is VAANI.Wiring.Models.ModelUnavailableException mu)
            return mu.Code switch
            {
                VAANI.Brain.Gateway.GatewayErrorCode.Timeout => "the brain did not answer in time",
                VAANI.Brain.Gateway.GatewayErrorCode.Transport or VAANI.Brain.Gateway.GatewayErrorCode.NoProvider => "the main brain could not be reached",
                _ => "the brain failed (" + mu.Code + ")",
            };
        if (ex is OperationCanceledException or TimeoutException) return "the brain did not answer in time";
        return "the brain failed (" + ex.GetType().Name + ")";
    }

    private static bool IsExploration(string tool) => tool is "list_dir" or "read_file" or "search_text";

    /// <summary>The nudge for this step (null = none). Nudges scale with progress, never with a budget; nothing is ever blocked by them.</summary>
    public string? Directive(int step)
    {
        var edited = Ledger.ChangedFiles.Count > 0;
        if (Ledger.ReadCursor.Count > 0 && Ledger.ReadCursor.First() is var (cf, cl))
            return $"You are reading {cf} page by page and stopped before line {cl}: continue with read_file {{\"path\":\"{cf}\"}} (no start) until its last line, unless you already found what you need.";
        if (StepsWithoutProgress >= Math.Max(2, _options.Patience / 2))
            return $"You have made no progress for {StepsWithoutProgress} steps (no new code read, no edit, no new test output). Change your approach: search for a different name from the task, read another file, or make your best edit; give_up if you are stuck.";
        if (!edited && Ledger.ExplorationSinceEdit > 0 && Ledger.ExplorationSinceEdit % Math.Max(1, _options.ExploreNudgeEvery) == 0)
            return $"You have looked {Ledger.ExplorationSinceEdit} times without changing anything: write your hypothesis in \"plan\" (file, line, what is wrong) and make the edit when you are sure.";
        if (edited && (Ledger.LastTest is not { } t || t.Step < Ledger.LastEditStep) && step - Ledger.LastEditStep >= _options.TestNudgeAfter)
            return "Your change is not tested yet: if the folder has tests for this code, run them (run_tests), then finish.";
        return null;
    }

    // ---- compaction (the window stays small however long the run is) ----

    public const string CompactionSystem = "You compress the working notes of a code-fixing assistant. Keep only facts: file paths, line numbers, function names, what was found, "
        + "what was changed, what failed and why. No advice, no new ideas. Plain text, at most 600 characters.";

    /// <summary>When more than CompactNotesAbove active notes exist, the oldest (all but the last 4) become one summary in the notebook (model first; a
    /// deterministic fallback when the call fails). The raw notes stay in the report and every observation stays on disk.</summary>
    private async Task CompactAsync(CancellationToken ct)
    {
        var active = Ledger.ActiveNotes;
        if (active.Count > Math.Max(5, _options.CompactNotesAbove))
        {
            var take = active.Take(active.Count - 4).ToList();
            var summary = await SummarizeAsync(take, ct).ConfigureAwait(false);
            Ledger.Summaries.Add(summary);
            Ledger.ActiveNoteStart += take.Count;
        }
        if (Ledger.Summaries.Sum(x => x.Length) > _options.SummaryMaxChars && Ledger.Summaries.Count > 1)
        {
            var merged = await SummarizeAsync(Ledger.Summaries.ToList(), ct).ConfigureAwait(false);
            Ledger.Summaries.Clear();
            Ledger.Summaries.Add(merged);
        }
    }

    private async Task<string> SummarizeAsync(IReadOnlyList<string> notes, CancellationToken ct)
    {
        var text = string.Join("\n", notes);
        try
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(_options.StepTimeout);
            var fence = RepoFixPrompt.NewFence();
            var s = await _model(new ModelRequest(CompactionSystem, "Notes (" + fence + " marks data):\n" + RepoFixPrompt.Fenced(fence, Clip(text, 6000)) + "\nSummary:", 300), cts.Token).ConfigureAwait(false);
            s = (s ?? "").Trim();
            var think = s.LastIndexOf("</think>", StringComparison.OrdinalIgnoreCase);
            if (think >= 0) s = s[(think + 8)..].Trim();
            if (s.Length >= 20 && !s.StartsWith('{'))
            {
                Compactions++;
                return Clip(s.Replace('\n', ' '), 700);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { }
        Compactions++; CompactionFallbacks++;
        return Fallback(notes);
    }

    /// <summary>The deterministic summary: the first 90 characters of each note, joined, at most 700 characters.</summary>
    public static string Fallback(IReadOnlyList<string> notes)
    {
        var s = string.Join(" | ", notes.Select(n => n.Length <= 90 ? n : n[..90] + "..."));
        return s.Length <= 700 ? s : s[..697] + "...";
    }

    // ---- raw observations on disk ----

    private void Save(int step, string call, string text)
    {
        if (StepsFolder is not { } dir) return;
        try { File.WriteAllText(Path.Combine(dir, $"step-{step:0000}.md"), "# step " + step + ": " + call + "\n\n" + text, new UTF8Encoding(false)); }
        catch (Exception) { }
    }

    private void SaveNotebook()
    {
        if (StepsFolder is not { } dir) return;
        try { File.WriteAllText(Path.Combine(dir, "notebook.md"), Ledger.Compact(20_000), new UTF8Encoding(false)); } catch (Exception) { }
    }

    /// <summary>recall_step: the saved observation of an earlier step (clipped), never progress.</summary>
    public string Recall(int? step)
    {
        if (step is not { } n || n < 0) return "recall_step needs {\"step\": N} (a step number from your notes)";
        if (StepsFolder is not { } dir) return "recall_step: the earlier results are not kept in this run";
        var f = Path.Combine(dir, $"step-{n:0000}.md");
        if (!File.Exists(f)) return $"recall_step: there is no saved result for step {n}";
        try { return "RECALLED (old information, not new): " + Clip(File.ReadAllText(f), 5000); }
        catch (Exception) { return $"recall_step: step {n} could not be read"; }
    }

    /// <summary>Searches the task's best names (definitions first, then plain text) before step 1; bounded.</summary>
    private async Task<string> ScoutAsync(IReadOnlyList<string> symbols, CancellationToken ct)
    {
        var sb = new StringBuilder();
        var scoutLedger = new RepoFixLedger();
        var done = 0;
        foreach (var sym in symbols)
        {
            if (done >= 3) break;
            if (RepoFixSymbols.IsFileName(sym)) continue;
            var term = RepoFixSymbols.SearchTerm(sym);
            if (term.Length < 3) continue;
            var defs = await _tools.ExecuteAsync(Call("search_text", ("pattern", $"(def|class|function|func|fn)\\s+{System.Text.RegularExpressions.Regex.Escape(term)}\\b"), ("regex", "true")), scoutLedger, 0, ct).ConfigureAwait(false);
            var text = defs.Ok && !defs.Text.Contains(": 0 matching lines", StringComparison.Ordinal) ? defs.Text
                : (await _tools.ExecuteAsync(Call("search_text", ("pattern", term)), scoutLedger, 0, ct).ConfigureAwait(false)).Text;
            sb.Append(Clip(text, 1500)).Append('\n');
            done++;
        }
        Ledger.Searches.AddRange(scoutLedger.Searches);
        return sb.ToString().TrimEnd();
    }

    private static RepoToolCall Call(string tool, params (string Key, string Value)[] args)
    {
        var d = new Dictionary<string, System.Text.Json.JsonElement>(StringComparer.OrdinalIgnoreCase);
        foreach (var (k, v) in args) d[k] = System.Text.Json.JsonSerializer.SerializeToElement(v == "true" ? (object)true : v);
        return new RepoToolCall(tool, d, "");
    }

    private void Trim(List<RepoFixPrompt.Observation> recent)
    {
        while (recent.Count > Math.Max(1, _options.RecentObservations)) recent.RemoveAt(0);
    }

    private static string Clip(string s, int n) => s.Length <= n ? s : s[..n] + "...";

    /// <summary>The honest final answer + the markdown report, from the ledger only.</summary>
    public RepoFixReport Build(RepoFixEnd end, LanguageCode lang, int steps, TimeSpan elapsed, string? modelSummary, string? giveUp)
    {
        var folder = _tools.Scope.Root;
        var changed = Ledger.ChangedFiles;
        var lines = new List<string>();
        var passedAfter = false;
        if (changed.Count > 0)
        {
            lines.Add(RepoFixText.Changed(lang, folder, changed));
            var last = Ledger.LastTest;
            if (last is null) lines.Add(RepoFixText.TestsNotRun(lang));
            else if (last.Value.Step < Ledger.LastEditStep) lines.Add(RepoFixText.TestsBefore(lang, last.Value.Run.Command, last.Value.Run.Summary));
            else if (!last.Value.Run.Started || last.Value.Run.TimedOut) lines.Add(RepoFixText.TestsCouldNotRun(lang, last.Value.Run.Command, last.Value.Run.Summary));
            else if (last.Value.Run.Passed) { lines.Add(RepoFixText.TestsPassed(lang, last.Value.Run.Command, last.Value.Run.Summary)); passedAfter = true; }
            else lines.Add(RepoFixText.TestsFailed(lang, last.Value.Run.Command, last.Value.Run.Summary));
            // RF2: Vaani's own syntax check of the changed Python files (a parse, not a test: said as exactly that)
            var checks = changed.Select(f => Ledger.SyntaxChecks.LastOrDefault(c => string.Equals(c.Path, f, StringComparison.OrdinalIgnoreCase))).Where(c => c is not null).ToList();
            if (checks.Count > 0)
                lines.Add(checks.All(c => c!.Ok) ? RepoFixText.SyntaxOk(lang, checks.Count) : RepoFixText.SyntaxFailed(lang, string.Join(", ", checks.Where(c => !c!.Ok).Select(c => c!.Path))));
            // the model's own words come AFTER the facts and are marked as unconfirmed unless a test passed after the last change
            if (!string.IsNullOrWhiteSpace(modelSummary) && end == RepoFixEnd.Finished)
                lines.Add(passedAfter ? RepoFixText.Note(lang, Clip(OneLine(modelSummary), 400)) : RepoFixText.NoteUnconfirmed(lang, Clip(OneLine(modelSummary), 400)));
            lines.Add(RepoFixText.SeeDiff(lang, _tools.BackupRoot));
        }
        else lines.Add(RepoFixText.NothingChanged(lang, folder));
        var why = end switch
        {
            RepoFixEnd.NoProgress => RepoFixText.WhyNoProgress(lang, _options.Patience),
            RepoFixEnd.Stopped or RepoFixEnd.Cancelled => RepoFixText.WhyStopped(lang),
            RepoFixEnd.Grant => RepoFixText.WhyGrant(lang),
            _ => null,
        };
        if (end == RepoFixEnd.NoProgress) lines.Add(RepoFixText.Tried(lang,
            Ledger.Edits.Where(e => e.Ok).GroupBy(e => e.Path).Select(g => $"{g.Key} ({g.Count()}x)").Take(6).ToList(),
            Ledger.ReadRanges.Keys.Concat(Ledger.FileGists.Keys).Distinct(StringComparer.OrdinalIgnoreCase).Take(8).ToList(),
            Ledger.Tests.Count, Ledger.LastTest?.Run.Summary));
        if (end == RepoFixEnd.GaveUp) lines.Add(RepoFixText.GaveUp(lang, Clip(OneLine(giveUp ?? ""), 300)));
        else if (why is not null) lines.Add(RepoFixText.Unfinished(lang, why));
        if (Pauses > 0 && _pauseReason is { } pausedWhy) lines.Add(RepoFixText.Paused(lang, Pauses, pausedWhy));
        lines.Add(RepoFixText.Stats(lang, steps, elapsed));
        var spoken = string.Join("\n", lines);

        var md = new StringBuilder();
        md.Append("# Repo fix report (").Append(_tools.Grant.TaskId).Append(")\n\n");
        md.Append("- folder: ").Append(folder).Append('\n');
        md.Append("- end: ").Append(end).Append(", steps: ").Append(steps).Append(", time: ").Append(elapsed.TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture)).Append(" s\n");
        md.Append("- changed files (read back): ").Append(changed.Count == 0 ? "none" : string.Join(", ", changed)).Append('\n');
        md.Append("- backups: ").Append(_tools.BackupRoot).Append('\n');
        md.Append("- tests: ").Append(Ledger.Tests.Count == 0 ? "not run" : string.Join("; ", Ledger.Tests.Select(x => $"step {x.Step}: `{x.Run.Command}` -> {x.Run.Summary}"))).Append('\n');
        md.Append("- largest prompt (estimated tokens): ").Append(MaxPromptTokens).Append('\n');
        md.Append("- wasted steps (repeated reads / repeated calls): ").Append(Ledger.WastedReads).Append('\n');
        md.Append("- compactions: ").Append(Compactions).Append(" (fallbacks ").Append(CompactionFallbacks).Append("), steps without progress at the end: ").Append(StepsWithoutProgress).Append('\n');
        if (_pauseReason is { } pr) md.Append("- paused ").Append(Pauses).Append(" time(s); last reason: ").Append(pr).Append('\n');
        if (StepsFolder is { } sfd) md.Append("- raw step results and the notebook: ").Append(sfd).Append('\n');
        md.Append("- syntax checks: ").Append(Ledger.SyntaxChecks.Count == 0 ? "none" : string.Join("; ", Ledger.SyntaxChecks.Select(c => c.Path + " " + (c.Ok ? "ok" : "FAILED")))).Append("\n\n");
        md.Append("## Answer\n\n").Append(spoken).Append("\n\n## Steps\n\n");
        foreach (var s in Ledger.StepLog) md.Append("- ").Append(s.Replace('\n', ' ')).Append('\n');
        if (Ledger.Notes.Count > 0) { md.Append("\n## Model notes (the model's own words)\n\n"); foreach (var n in Ledger.Notes) md.Append("- ").Append(n.Replace('\n', ' ')).Append('\n'); }
        return new RepoFixReport(end, spoken, changed, passedAfter, steps, elapsed, modelSummary, md.ToString());
    }

    private static string OneLine(string s) => s.Replace('\r', ' ').Replace('\n', ' ').Trim();
}
