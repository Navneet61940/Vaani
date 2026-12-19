// Owner 2026-12-17 (docs/PLAN_LIVE_MODE_2026-12-17.md): the LIVE loop. It runs in the BACKGROUND (never inside the voice turn: turns are serialised), so a new sentence can
// reach it while a goal is running. Every new utterance pauses the goal before its next step; the model then decides with the old goal + the new words.
// One model call = one decision; the screen is read again after every step; a step that changed nothing twice ends the goal honestly.
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Wiring.LiveMode;

public sealed partial class LiveController
{
    /// <summary>Owner 2026-12-18 ("remove timeout"): no cap on the steps of one goal. A goal still ends when the screen stops changing (twice), on a refusal, on a mouse takeover, or by the person's word.</summary>
    public const int MaxStepsPerGoal = 20;   // plan 2026-12-19: a runaway guard per goal (the count restarts with every new sentence); Live Mode itself has no time limit
    public const int CursorTolerancePx = 6;

    private readonly LiveSession _session;
    private readonly IScreenContextSource _screen;
    private readonly Func<ModelRequest, CancellationToken, Task<string>> _model;
    private readonly ILiveActor _actor;
    private readonly ILiveSpeaker _speaker;
    private readonly ILiveCursor? _cursor;
    private readonly ILiveDocReader? _docReader;
    private readonly Func<IReadOnlyList<string>>? _windows;
    private IReadOnlyList<string> OpenWindows() { try { return _windows?.Invoke() ?? Array.Empty<string>(); } catch (Exception) { return Array.Empty<string>(); } }
    private readonly Action<string, object?>? _log;
    private readonly object _sync = new();
    private readonly List<(string Text, double? Conf)> _inbox = new();
    private readonly List<LiveHistoryItem> _history = new();
    private readonly List<string> _dialog = new();
    /// <summary>A goal set aside. Explicit = the person said "stop": it comes back only when they ask. Otherwise (a new order, a question, the person took the mouse) it comes back BY ITSELF when the interruption is over.</summary>
    private sealed record Paused(string Goal, List<LiveHistoryItem> History, bool Explicit = false);
    /// <summary>Seconds without any mouse movement after which a goal paused by a mouse takeover goes on by itself.</summary>
    public int IdleResumeSeconds { get; set; } = 6;
    private int _watching;
    private int _docBusy;
    private readonly Stack<Paused> _paused = new();
    private readonly Queue<LiveStep> _quick = new();
    private volatile bool _replan;
    private volatile bool _fromQuick;   // the step in hand comes from the person's own words (a plan like "11 + 1"), so repeating a key is intended
    private LiveStep? _pending;
    private (int X, int Y)? _lastCursor;
    private Task _worker = Task.CompletedTask;
    private bool _running;
    private CancellationTokenSource? _stepCts;
    private LanguageCode _lang = LanguageCode.Hinglish;
    private int _goalSteps, _noChange;
    private string? _lastSig;

    public LiveController(LiveSession session, IScreenContextSource screen, Func<ModelRequest, CancellationToken, Task<string>> model, ILiveActor actor, ILiveSpeaker speaker,
        ILiveCursor? cursor = null, Action<string, object?>? log = null, ILiveDocReader? docReader = null, Func<IReadOnlyList<string>>? windows = null)
    {
        _docReader = docReader; _windows = windows;
        _session = session; _screen = screen; _model = model; _actor = actor; _speaker = speaker; _cursor = cursor; _log = log;
        _session.Changed += (info, reason) => { if (info is null) { Reset(); try { _speaker.ShowNotes(null); } catch (Exception) { } try { _docReader?.EndSession(); } catch (Exception) { } } };   // Live Mode ended: the notes card goes too
    }

    public bool IsActive => _session.IsActive;
    public bool IsWorking { get { lock (_sync) return _running; } }
    public LiveStep? Pending { get { lock (_sync) return _pending; } }

    /// <summary>A spoken (or typed) sentence while Live Mode is on. Returns at once; the loop reacts in the background.</summary>
    public void OnUtterance(string text, LanguageCode language, double? confidence, bool typed = false)
    {
        if (string.IsNullOrWhiteSpace(text) || !_session.IsActive) return;
        // owner 2026-12-18: Live Mode has no timeout; it ends only when the person says so. "stop live mode" / "live mode band karo" ends it AT ONCE (no model call, no confidence floor:
        // ending is always safe), the notes pad goes with it.
        if (StopLivePhrase().IsMatch(text))
        {
            lock (_sync) { _stepCts?.Cancel(); _docCts?.Cancel(); _askCts?.Cancel(); }
            _log?.Invoke("live.stop_word", new { });
            _session.Stop("stopped");
            Say(LiveText.Ended(language, ""), language);
            return;
        }
        if (!typed && !PermissionManager.IsKnownConfidence(confidence)) { _speaker.Say(LiveText.Unsure(language), language); return; }
        // owner 2026-12-18: short commands ("next", "continue") measured 0.47-0.57 and a whole sentence 0.56, so "say it again" came instead of the reaction. In Live Mode the floor is lower; the
        // risky steps still ask first (LiveRisk) and a pending yes/no keeps the strict floor.
        bool strict; lock (_sync) strict = _pending is not null;
        var floor = strict ? PermissionManager.DefaultVoiceMinConfidence : LiveVoiceMinConfidence;
        if (!typed && confidence!.Value < floor) { _log?.Invoke("live.unsure", new { conf = confidence.Value, floor }); _speaker.Say(LiveText.Unsure(language), language); return; }
        lock (_sync)
        {
            if (language != LanguageCode.Auto) _lang = language;
            _inbox.Add((text.Trim(), typed ? 1.0 : confidence));
            _stepCts?.Cancel();   // a running model call is dropped: the new words are read first
            if (!_running) { _running = true; _worker = Task.Run(LoopAsync); }
        }
    }

    /// <summary>Ends Live Mode now (stop word, kill switch, Esc twice, takeover).</summary>
    public void Stop(string reason)
    {
        lock (_sync) { _stepCts?.Cancel(); _docCts?.Cancel(); _askCts?.Cancel(); _inbox.Clear(); }
        _session.Stop(reason);
    }

    public async Task WhenIdleAsync()
    {
        Task t; lock (_sync) t = _worker;
        await t.ConfigureAwait(false);
        lock (_sync) t = _worker;
        await t.ConfigureAwait(false);
    }

    private void Reset()
    {
        lock (_sync) { _inbox.Clear(); _history.Clear(); _dialog.Clear(); _paused.Clear(); _pending = null; _lastCursor = null; _goalSteps = 0; _noChange = 0; _lastSig = null; _verifyCtx = null; _stepCts?.Cancel(); _docCts?.Cancel(); _askCts?.Cancel(); }
    }

    private async Task LoopAsync()
    {
        try
        {
            while (_session.IsActive)
            {
                List<(string Text, double? Conf)> heard;
                LanguageCode lang;
                lock (_sync)
                {
                    if (_inbox.Count == 0 && _dialog.Count == 0) { _running = false; return; }
                    heard = _inbox.ToList(); _inbox.Clear(); lang = _lang;
                    foreach (var h in heard) { _dialog.Add(h.Text); _goalSteps = 0; _noChange = 0; }
                    if (heard.Count == 0 && _pending is not null) { _running = false; return; }   // waiting for the yes: nothing to do until they answer
                }
                var decided = await DecideAndActAsync(heard, lang).ConfigureAwait(false);
                if (!decided)
                {
                    // owner 2026-12-18: the interruption is over and nothing new was said: the older goal comes back by itself (not after an explicit "stop", not while a document is being read out)
                    bool back; lock (_sync) back = _inbox.Count == 0 && _pending is null && _docBusy == 0 && _paused.Count > 0 && !_paused.Peek().Explicit;
                    if (back && ResumePaused(lang)) { _log?.Invoke("live.auto_resume", new { }); continue; }
                    lock (_sync) { if (_inbox.Count == 0) { _running = false; return; } }
                }
            }
        }
        catch (Exception e)
        {
            _log?.Invoke("live.fault", new { e.GetType().Name });
            try { _speaker.Say(LiveText.StepFailed(_lang, "internal error"), _lang); } catch (Exception) { }
        }
        finally { lock (_sync) _running = false; }
    }

    /// <summary>One decision. True = the goal continues (call again), false = the loop waits for the person.</summary>
    private async Task<bool> DecideAndActAsync(List<(string Text, double? Conf)> heard, LanguageCode lang)
    {
        using var busy = LiveCompanionHub.BeginBusy();   // owner 2026-12-18: "Vaani is thinking" shows on the screen while a step is decided and done
        CancellationTokenSource cts;
        lock (_sync) { _stepCts = cts = new CancellationTokenSource(); }
        try
        {
            // owner 2026-12-17 (open list item 2, plan gate L8): per-step timings (observe / model / act ms) go to the log so a run on the owner's PC gives numbers
            var observeStart = System.Diagnostics.Stopwatch.GetTimestamp();
            ScreenContext? ctx; lock (_sync) { ctx = _verifyCtx is { Ok: true } && System.Diagnostics.Stopwatch.GetElapsedTime(_verifyAt).TotalMilliseconds < 1200 ? _verifyCtx : null; _verifyCtx = null; }
            ctx ??= await ReadScreenAsync(cts.Token).ConfigureAwait(false);
            var observeMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(observeStart).TotalMilliseconds;
            long modelMs = 0;
            if (ctx is { Ok: false } && _goalSteps == 0) { _speaker.Say(LiveText.ScreenUnreadable(lang), lang); ClearGoal(); return false; }
            // owner 2026-12-18: a bare "next / aage" while a reading is open goes straight on (no 12 s model call to decide what one word means)
            // owner 2026-12-19: "go back" / "previous page" / "explain again" on a part already taught is answered from the temporary memory at once (no screen read, no model call)
            if (heard.Count > 0 && _docReader is { } rp && _pending is null && rp.ReplayKind(heard[^1].Text) is { } replayKind)
            {
                _log?.Invoke("live.fast", new { @do = "doc_replay", kind = replayKind, observe_ms = observeMs });
                return await ExplainDocumentAsync(new LiveStep("explain_document", Text: replayKind), ctx, lang, cts.Token).ConfigureAwait(false);
            }
            if (heard.Count > 0 && _docReader is { } dr && _pending is null && dr.IsContinue(heard[^1].Text))
            {
                _log?.Invoke("live.fast", new { @do = "explain_document", observe_ms = observeMs });
                return await ExplainDocumentAsync(new LiveStep("explain_document", Text: "next"), ctx, lang, cts.Token).ConfigureAwait(false);
            }
            // owner 2026-12-18: a plain order is planned WITHOUT the 8-13 s model call (LiveQuick); the rest of its steps wait in _quick, one per loop turn, each verified like any step
            LiveStep? quick = null; bool lastOfPlan = false;
            lock (_sync)
            {
                if (heard.Count > 0) { _quick.Clear(); _replan = false; }   // new words always replace what was still queued
                if (_quick.Count > 0) { quick = _quick.Dequeue(); lastOfPlan = _quick.Count == 0; }
            }
            if (quick is null && heard.Count > 0 && _pending is null && LiveQuick.TryPlan(heard[^1].Text, ctx) is { Steps.Count: > 0 } plan)
            {
                quick = plan.Steps[0]; lastOfPlan = plan.Steps.Count == 1 && !plan.More; _replan = plan.More;
                lock (_sync) foreach (var more in plan.Steps.Skip(1)) _quick.Enqueue(more);
            }
            // plan 2026-12-19: an order that needed a window first ("calculate 3 plus 4": open the calculator) is planned again from the SAME words once that window is in front: the clicks need no model
            if (quick is null && heard.Count == 0 && _replan && _pending is null && PersonWords().LastOrDefault() is { Length: > 0 } goalWords)
            {
                _replan = false;
                for (var tries = 0; tries < 4; tries++)
                {
                    var p2 = LiveQuick.TryPlan(goalWords, ctx);
                    // the window opened but is not in front (measured 2026-12-19: Chrome stayed on top): bring it forward once, then plan the clicks
                    if (p2 is { More: true } && tries == 1 && p2.Steps[0].App is { Length: > 0 } wantApp) { quick = new LiveStep("focus_window", App: wantApp); lastOfPlan = false; _replan = true; break; }
                    if (p2 is { Steps.Count: > 0 } && !p2.More && p2.Steps.All(x => x.Do is "click_named" or "type"))
                    { quick = p2.Steps[0]; lastOfPlan = p2.Steps.Count == 1; lock (_sync) foreach (var more in p2.Steps.Skip(1)) _quick.Enqueue(more); break; }
                    await Task.Delay(700, cts.Token).ConfigureAwait(false);
                    ctx = await ReadScreenAsync(cts.Token).ConfigureAwait(false);
                }
            }
            if (quick is not null)
            {
                _log?.Invoke("live.quick", new { @do = quick.Do, queued = _quick.Count, observe_ms = observeMs });
                _fromQuick = true;
                bool goOn; try { goOn = await ApplyAsync(quick, ctx, heard, lang, cts.Token).ConfigureAwait(false); } finally { _fromQuick = false; }
                bool ok; lock (_sync) ok = _history.Count > 0 && _history[^1].Result.StartsWith("ok", StringComparison.OrdinalIgnoreCase);
                if (!ok) { lock (_sync) _quick.Clear(); return goOn; }   // a step failed or was held: the model takes over with the history
                if (lastOfPlan) { Say(LiveText.QuickDone(lang), lang); ClearGoal(); return ResumePaused(lang); }
                return true;
            }
            string answer;
            try
            {
                List<string> person; LiveStep? pending; List<LiveHistoryItem> hist; List<string> paused;
                lock (_sync) { person = _dialog.TakeLast(6).ToList(); pending = _pending; hist = _history.ToList(); paused = _paused.Select(x => x.Goal).ToList(); }
                var modelStart = System.Diagnostics.Stopwatch.GetTimestamp();
                answer = await _model(new ModelRequest(LivePrompt.System(lang), LivePrompt.User(lang, ctx, hist, pending, person, paused, OpenWindows(), _docReader?.Status()), LivePrompt.MaxTokens), cts.Token).ConfigureAwait(false);
                modelMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(modelStart).TotalMilliseconds;
            }
            catch (OperationCanceledException) { return true; }   // a new sentence arrived: read it first
            catch (Exception e) { _log?.Invoke("live.model_fail", new { e = e.GetType().Name, msg = e.Message.Length > 120 ? e.Message[..120] : e.Message }); _speaker.Say(LiveText.NoModel(lang), lang); ClearGoal(); return false; }
            var step = LivePrompt.Parse(answer);
            if (step is null)
            {
                // the model sometimes answers in prose (measured 2026-12-17: 874 chars of prose after a typing step): ONE more try that insists on the JSON object
                var retryStart = System.Diagnostics.Stopwatch.GetTimestamp();
                try { answer = await _model(new ModelRequest(LivePrompt.System(lang) + "\nYour last answer was not the JSON object. Answer with ONLY the JSON object, no other text.", LivePrompt.User(lang, ctx, _history.ToList(), _pending, _dialog.TakeLast(6).ToList(), null, OpenWindows(), _docReader?.Status()), LivePrompt.MaxTokens), cts.Token).ConfigureAwait(false); }
                catch (OperationCanceledException) { return true; }
                catch (Exception) { /* falls to the unsure line below */ }
                modelMs += (long)System.Diagnostics.Stopwatch.GetElapsedTime(retryStart).TotalMilliseconds;
                step = LivePrompt.Parse(answer);
            }
            _clockObserveMs = observeMs; _clockModelMs = modelMs; _clockDecidedAt = System.Diagnostics.Stopwatch.GetTimestamp();
            _log?.Invoke("live.decide", new { @do = step?.Do, say_chars = step?.Say?.Length ?? 0, app = ctx?.Window?.App, items = ctx?.Items.Count, observe_ms = observeMs, model_ms = modelMs, raw_chars = step is null ? answer?.Length ?? 0 : 0 });
            if (step is null) { _log?.Invoke("live.unparsed", new { len = answer?.Length ?? 0 }); _speaker.Say(LiveText.Unsure(lang), lang); ClearGoal(); return false; }
            return await ApplyAsync(step, ctx, heard, lang, cts.Token).ConfigureAwait(false);
        }
        finally { lock (_sync) { if (ReferenceEquals(_stepCts, cts)) _stepCts = null; } cts.Dispose(); }
    }

    private async Task<bool> ApplyAsync(LiveStep step, ScreenContext? ctx, List<(string Text, double? Conf)> heard, LanguageCode lang, CancellationToken ct)
    {
        switch (step.Do)
        {
            case "say": Say(step.Say, lang); ClearGoal(); return false;
            case "need_help": Say(step.Say, lang); ClearGoal(); return false;
            case "explain_document": return await ExplainDocumentAsync(step, ctx, lang, ct).ConfigureAwait(false);
            case "doc_ask": return await AskDocumentAsync(step, ctx, lang, ct).ConfigureAwait(false);
            case "done":
                Say(step.Say, lang); ClearGoal();
                return ResumePaused(lang);                       // the interrupting task is finished: go back to the goal that was stopped for it, by myself
            case "stop":
                lock (_sync) _docCts?.Cancel(); _askCts?.Cancel(); PauseCurrent(explicitStop: true); try { _speaker.Stop(); } catch (Exception) { } Say(step.Say ?? LiveText.Stopped(lang), lang); ClearGoal(); return false;   // stopped: remembered, resumed only when the person asks (or after the next task)
            case "new_task":
            {
                PauseCurrent(keepLastUtterance: true);
                Say(step.Say, lang);
                lock (_sync) { _history.Clear(); _goalSteps = 0; _noChange = 0; }
                return true;                                     // the new order is decided and done next
            }
            case "resume":
                if (!ResumePaused(lang)) Say(LiveText.NothingPaused(lang), lang);
                return IsResumed();
            case "end_live": lock (_sync) _docCts?.Cancel(); _askCts?.Cancel(); _session.Stop("stopped"); return false;
            case "confirm_no": lock (_sync) _pending = null; Say(LiveText.Cancelled(lang), lang); ClearGoal(); return false;
            case "confirm_yes":
            {
                LiveStep? p; lock (_sync) p = _pending;
                if (p is null) return false;
                var conf = heard.Count == 0 ? 1.0 : heard[^1].Conf;   // typed = 1.0
                if (!PermissionManager.IsKnownConfidence(conf) || conf!.Value < PermissionManager.VoiceSensitiveConfidence) { Say(LiveText.ConfirmUnclear(lang), lang); return false; }
                lock (_sync) _pending = null;
                return await RunStepAsync(p, ctx, lang, ct, approvedByYes: true).ConfigureAwait(false);
            }
        }
        // a step the loop does not know is never dropped in silence (that gap hid "open_url" once): it is logged and said
        if (!step.IsAct) { _log?.Invoke("live.unhandled_step", new { @do = step.Do }); Say(LiveText.Unsure(lang), lang); ClearGoal(); return false; }
        // heard words below the sensitive confidence still start a goal (>= 0.60 is checked on arrival); the always-ask list below needs its own clear yes
        return await RunStepAsync(step, ctx, lang, ct, approvedByYes: false).ConfigureAwait(false);
    }

    private async Task<bool> RunStepAsync(LiveStep step, ScreenContext? ctx, LanguageCode lang, CancellationToken ct, bool approvedByYes)
    {
        if (!approvedByYes)
        {
            var itemText = step.Do == "click_item" ? ctx?.Items.FirstOrDefault(i => i.Id == step.Item)?.Text : null;
            var risk = LiveRisk.Check(step, itemText, PersonWords(), ctx?.Items.FirstOrDefault(i => i.Kind.Equals("password", StringComparison.OrdinalIgnoreCase))?.Kind);
            if (risk is not null)
            {
                lock (_sync) _pending = step with { Name = step.Name ?? itemText };
                _log?.Invoke("live.hold", new { reason = risk });
                Say(LiveText.NeedsConfirm(lang, risk), lang);
                return false;
            }
        }
        // owner 2026-12-18: the same step three times in a row (measured: "click u8" x4 = 45 s) is a loop, not progress: say so and stop instead of repeating it
        bool looping; lock (_sync) looping = !_fromQuick && _history.Count >= 2 && _history[^1].Step == step.Label && _history[^2].Step == step.Label;
        if (looping) { _log?.Invoke("live.loop", new { step = step.Do }); Say(LiveText.Stuck(lang), lang); ClearGoal(); return false; }
        if (_goalSteps >= MaxStepsPerGoal) { Say(LiveText.TooManySteps(lang), lang); ClearGoal(); return false; }
        // the person moved the mouse since my last step: pause, never fight them for it
        var here = _cursor?.Position();
        if (here is { } h && _lastCursor is { } l && (Math.Abs(h.X - l.X) > CursorTolerancePx || Math.Abs(h.Y - l.Y) > CursorTolerancePx))
        { _lastCursor = null; PauseCurrent(force: true); Say(LiveText.Takeover(lang), lang); ClearGoal(); StartIdleWatch(lang); return false; }   // the goal is kept: it goes on when the mouse is left alone
        if (!_session.TryUseStep(out var sid)) return false;   // the session ended (time / budget): its Changed handler already reset us
        var before = Signature(ctx);
        // the companion flies there first, and the click waits until she has landed: measured 2026-12-19, her window sweeping over the Calculator made WinUI drop every second click (345 + 222 gave 345,222).
        // A quick plan (several clicks a second) does not fly at all: nobody can follow it and the window would cover the next button.
        if (!_fromQuick && TargetCentre(step, ctx) is { } centre)
        {
            LiveCompanionHub.Announce(centre.X, centre.Y);
            if (LiveCompanionHub.HasCompanion) await Task.Delay(LiveCompanionHub.FlightMs).ConfigureAwait(false);
        }
        LiveActResult res;
        var actStart = System.Diagnostics.Stopwatch.GetTimestamp();
        try { res = await _actor.ActAsync(step, ctx, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception e) { res = new LiveActResult(false, e.GetType().Name); }
        var actMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(actStart).TotalMilliseconds;
        _goalSteps++;
        _lastCursor = _cursor?.Position();
        _log?.Invoke("live.step", new { session = sid, step = step.Do, ok = res.Ok, act_ms = actMs, failed = !res.Ok, why = res.Ok || (res.Detail ?? "").Contains("http", StringComparison.OrdinalIgnoreCase) ? null : (res.Detail ?? "").Length > 120 ? res.Detail![..120] : res.Detail });
        lock (_sync) _history.Add(new LiveHistoryItem(step.Label, res.Ok ? "ok" : "failed: " + res.Detail));
        if (!res.Ok)
        {
            Say(LiveText.StepFailed(lang, res.Detail), lang);
            if (res.Fatal) { ClearGoal(); return false; }
            return _goalSteps < MaxStepsPerGoal;   // the model sees the failure in history and may choose another way
        }
        // verify: the screen must show a change after a step that should change it
        var verifyStart = System.Diagnostics.Stopwatch.GetTimestamp();
        await Task.Delay(250, CancellationToken.None).ConfigureAwait(false);
        var afterCtx = await ReadScreenAsync(CancellationToken.None).ConfigureAwait(false);
        lock (_sync) { _verifyCtx = afterCtx; _verifyAt = System.Diagnostics.Stopwatch.GetTimestamp(); }   // plan 2026-12-19: the next step starts from THIS read (one screen read per step, not two)
        var after = Signature(afterCtx);
        var verifyMs = (long)System.Diagnostics.Stopwatch.GetElapsedTime(verifyStart).TotalMilliseconds;
        // Freefall-style clocks (plan F1): where every millisecond of one step went; observe + model + act + verify = the step, so the slow part is named, not guessed
        _log?.Invoke("live.clocks", new { session = sid, step = step.Do, observe_ms = _clockObserveMs, model_ms = _clockModelMs, act_ms = actMs, verify_ms = verifyMs, total_ms = _clockObserveMs + _clockModelMs + actMs + verifyMs });
        if (before is not null && after is not null && before == after && step.Do != "scroll")
        {
            if (++_noChange >= 2) { Say(LiveText.NoChange(lang), lang); ClearGoal(); return false; }
            lock (_sync) _history[^1] = _history[^1] with { Result = "ok but the screen did not change" };
        }
        else _noChange = 0;
        return true;
    }

    /// <summary>The centre (physical pixels) of the control a click step will hit; null for steps without a target (type, hotkey, scroll, open_app).</summary>
    public static (int X, int Y)? TargetCentre(LiveStep step, ScreenContext? ctx)
    {
        if (ctx is null) return null;
        VAANI.Brain.Screen.ScreenItem? it = step.Do switch
        {
            "click_item" => ctx.Items.FirstOrDefault(i => i.Id == step.Item),
            "click_named" when !string.IsNullOrWhiteSpace(step.Name) => ctx.Items.FirstOrDefault(i => i.Text.Equals(step.Name, StringComparison.OrdinalIgnoreCase))
                ?? ctx.Items.FirstOrDefault(i => i.Text.Contains(step.Name!, StringComparison.OrdinalIgnoreCase)),
            _ => null,
        };
        return it is null || it.Rect.W <= 0 || it.Rect.H <= 0 ? null : ((int)(it.Rect.X + it.Rect.W / 2), (int)(it.Rect.Y + it.Rect.H / 2));
    }

    /// <summary>explain_document (owner QA 2026-12-18): ONE part of the file behind the window (a few pages inside one chapter, or the chapters / pages the person named) is explained aloud
    /// and in the chat, then Vaani asks whether to go on. It runs apart from the live loop, so a question or "ruko" in between is handled at once.</summary>
    private async Task<bool> ExplainDocumentAsync(LiveStep step, ScreenContext? ctx, LanguageCode lang, CancellationToken ct)
    {
        if (_docReader is null) { Say(LiveText.DocNotConnected(lang), lang); ClearGoal(); return false; }
        // the model's filler ("ok, reading on") is not spoken: the real explanation follows and cut it off, so it only repeated
        var spec =string.IsNullOrWhiteSpace(step.Text) ? string.Join(" ", PersonWords().TakeLast(2)) : step.Text!;
        try { _speaker.Stop(); } catch (Exception) { }   // a new part (next / back / again) replaces what was being said: quiet first
        var cts = NewDocCts(); var reader = _docReader;
        Interlocked.Increment(ref _docBusy);
        _ = Task.Run(async () =>
        {
            DocStep r;
            try { r = await reader.ReadStepAsync(ctx, spec, lang, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { _log?.Invoke("live.doc", new { cancelled = true }); return; }
            catch (Exception e) { _log?.Invoke("live.doc_fail", new { e = e.GetType().Name }); r = new DocStep(null, "reading the file failed"); }
            if (cts.IsCancellationRequested || !_session.IsActive) { _log?.Invoke("live.doc", new { dropped = true }); return; }
            _log?.Invoke("live.doc", new { ok = r.Spoken is not null, why = r.Why, from = r.From, to = r.To, finished = r.Finished, chars = r.Spoken?.Length ?? 0 });
            if (r.Spoken is null && r.Why is null && r.Finished) { Say(LiveText.DocDone(lang), lang); return; }
            if (r.Spoken is null) { Say(LiveText.DocFailed(lang, r.Why ?? ""), lang); return; }
            // owner QA 2026-12-18: she SCROLLS the document to the part she explains (the viewer's own page box), draws nothing
            if (r.Unit == "page" && r.From > 0) await GoToPageAsync(r.From, ctx, cts.Token).ConfigureAwait(false);
            // the card opens with its title; its points are added as she speaks (RevealAsync)
            try { _speaker.ShowNotes(r.Notes is null ? null : r.Notes with { Points = Array.Empty<string>(), Easy = "", Diagram = null }); } catch (Exception) { }
            _log?.Invoke("live.doc_notes", new { card = r.Notes is not null, points = r.Notes?.Points.Count ?? 0 });
            var firstTime = Interlocked.Increment(ref _followCount) == 1;
            var follow = r.Finished ? LiveText.DocDone(lang) : firstTime ? LiveText.DocNext(lang, r.Unit, r.NextFrom, r.NextTo) : LiveText.DocNextShort(lang, r.Unit, r.NextFrom, r.NextTo);
            try { _speaker.Post(NotesText(r.Notes, r.Spoken) + "\n\n" + follow, lang); } catch (Exception) { }   // the chat shows the notes + what she says
            Say(r.Spoken + " " + follow, lang, force: r.Replayed);   // a replay says the same words again: never skipped as "just said"
            await RevealAsync(r, ctx, cts.Token).ConfigureAwait(false);
        }).ContinueWith(_ => DocWorkEnded(lang));
        ClearGoal();
        await Task.CompletedTask.ConfigureAwait(false);
        return false;
    }

    /// <summary>Types the page number into the viewer's "Page number" box (Chrome / Edge PDF viewer) so the screen shows what she explains. Logged; a viewer without that box is said in the log, not hidden.</summary>
    private async Task GoToPageAsync(int page, ScreenContext? ctx, CancellationToken ct)
    {
        try
        {
            // the document window first (the person may have typed in Vaani's own window since): its title is on the screen she read
            var title = ctx?.Window.Title;
            if (!string.IsNullOrWhiteSpace(title))
            {
                var f = await _actor.ActAsync(new LiveStep("focus_window", App: title!.Length > 60 ? title[..60] : title), ctx, ct).ConfigureAwait(false);
                if (!f.Ok) _log?.Invoke("live.doc_nav", new { page, ok = false, step = "focus_window", why = f.Detail });
            }
            var steps = new[] { new LiveStep("click_named", Name: "Page number"), new LiveStep("hotkey", Chord: "ctrl+a"), new LiveStep("type", Text: page.ToString(System.Globalization.CultureInfo.InvariantCulture)), new LiveStep("hotkey", Chord: "enter") };
            foreach (var s in steps)
            {
                var res = await _actor.ActAsync(s, ctx, ct).ConfigureAwait(false);
                if (!res.Ok) { _log?.Invoke("live.doc_nav", new { page, ok = false, step = s.Do, why = res.Detail }); return; }
            }
            lock (_sync) _lastCursor = _cursor?.Position();   // her own click is not the person taking over the mouse
            _log?.Invoke("live.doc_nav", new { page, ok = true });
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e) { _log?.Invoke("live.doc_nav", new { page, ok = false, why = e.GetType().Name }); }
    }

    /// <summary>doc_ask: a question about the document, answered from its real pages (what was just read + a keyword search of the file).</summary>
    private async Task<bool> AskDocumentAsync(LiveStep step, ScreenContext? ctx, LanguageCode lang, CancellationToken ct)
    {
        if (_docReader is null) { Say(LiveText.DocNotConnected(lang), lang); ClearGoal(); return false; }
        if (!string.IsNullOrWhiteSpace(step.Say)) Say(step.Say!, lang);
        var question = string.IsNullOrWhiteSpace(step.Text) ? string.Join(" ", PersonWords().TakeLast(2)) : step.Text!;
        var cts = NewDocCts(ask: true); var reader = _docReader;
        Interlocked.Increment(ref _docBusy);
        _ = Task.Run(async () =>
        {
            (string? Answer, string? Why) r;
            try { r = await reader.AskAsync(ctx, question, lang, cts.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) { _log?.Invoke("live.doc_ask", new { cancelled = true }); return; }
            catch (Exception e) { _log?.Invoke("live.doc_fail", new { e = e.GetType().Name }); r = (null, "looking it up failed"); }
            if (cts.IsCancellationRequested || !_session.IsActive) return;
            _log?.Invoke("live.doc_ask", new { ok = r.Answer is not null, why = r.Why, chars = r.Answer?.Length ?? 0 });
            if (r.Answer is null) { Say(LiveText.DocFailed(lang, r.Why ?? ""), lang); return; }
            try { _speaker.Post(r.Answer, lang); } catch (Exception) { }
            Say(r.Answer, lang);
        }).ContinueWith(_ => DocWorkEnded(lang));
        ClearGoal();
        await Task.CompletedTask.ConfigureAwait(false);
        return false;
    }

    // a question being answered is NOT cancelled by "next" (and the other way round): each kind has its own token; Stop / Live off cancel both
    /// <summary>Real-time teaching (owner QA 2026-12-18): while the explanation is spoken the notes card grows point by point and the viewer scrolls through the part's pages in step with it.
    /// The timing is an estimate from the length of the speech (about 17 characters a second), not word-exact; it stops at once when she is stopped or a new part starts.</summary>
    private async Task RevealAsync(DocStep r, ScreenContext? ctx, CancellationToken ct)
    {
        try
        {
            var n = r.Notes;
            var parts = n?.Points.Count ?? 0;
            var diag = n?.Diagram?.Nodes.Count ?? 0; var easy = n is { Easy.Length: > 0 } ? 1 : 0;
            var units = parts + diag + easy;                       // what appears one after the other: the points, then the blackboard drawn box by box, then the easy example
            var total = TimeSpan.FromSeconds(Math.Clamp((r.Spoken?.Length ?? 0) / 17.0, 4, 90));
            var pagesInPart = r.Unit == "page" ? Math.Max(1, r.To - r.From + 1) : 1;
            var steps = Math.Max(units, pagesInPart);
            if (n is null && pagesInPart <= 1) return;
            var shownPage = r.From;
            for (var i = 1; i <= steps; i++)
            {
                await Task.Delay(total / (steps + 1), ct).ConfigureAwait(false);
                if (!_session.IsActive) return;
                if (n is not null)
                {
                    var p = (int)Math.Ceiling(i * (double)units / steps);   // units revealed by now
                    _speaker.ShowNotes(n with { Points = n.Points.Take(Math.Min(parts, p)).ToList(), Diagram = diag > 0 && p > parts ? n.Diagram! with { Nodes = n.Diagram!.Nodes.Take(Math.Min(diag, p - parts)).ToList(), TotalNodes = diag } : null, Easy = p >= units ? n.Easy : "" });
                }
                if (r.Unit == "page" && pagesInPart > 1)
                {
                    var page = Math.Min(r.To, r.From + (int)((i - 1) * (double)pagesInPart / steps));
                    if (page != shownPage) { shownPage = page; await GoToPageAsync(page, ctx, ct).ConfigureAwait(false); }
                }
            }
        }        catch (OperationCanceledException) { /* stopped or a new part started */ }
        catch (Exception e) { _log?.Invoke("live.doc_fail", new { e = e.GetType().Name, at = "reveal" }); }
    }

    private static string NotesText(LiveNotes? n, string spoken)
    {
        if (n is null) return spoken;
        var sb = new System.Text.StringBuilder();
        if (n.Title.Length > 0) sb.Append("**").Append(n.Title).Append("** (").Append(n.Pages).Append(")\n");
        foreach (var p in n.Points) sb.Append("- ").Append(p).Append('\n');
        if (n.Diagram is { } d) sb.Append("\n").Append(d.Title.Length > 0 ? d.Title + ": " : "Flow: ").Append(string.Join(" -> ", d.Nodes)).Append(d.Example.Length > 0 ? "  (e.g. " + d.Example + ")" : "").Append('\n');
        if (n.Easy.Length > 0) sb.Append("\nEasy: ").Append(n.Easy).Append('\n');
        return sb.Append("\n").Append(spoken).ToString().Trim();
    }

    private CancellationTokenSource? _askCts;
    private CancellationTokenSource NewDocCts(bool ask = false)
    {
        CancellationTokenSource cts;
        lock (_sync)
        {
            if (ask) { _askCts?.Cancel(); _askCts = cts = new CancellationTokenSource(); }
            else { _docCts?.Cancel(); _docCts = cts = new CancellationTokenSource(); }
        }
        return cts;
    }
    private CancellationTokenSource? _docCts;

    private IReadOnlyList<string> PersonWords() { lock (_sync) return _dialog.TakeLast(6).ToList(); }

    private async Task<ScreenContext?> ReadScreenAsync(CancellationToken ct)
    {
        try { return await _screen.ReadAsync(ct).ConfigureAwait(false); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return null; }
    }

    private static string? Signature(ScreenContext? c)
    {
        if (c is not { Ok: true }) return null;
        var sb = new System.Text.StringBuilder(c.Window.Title).Append('|');
        foreach (var d in c.DocText) sb.Append(d.Text).Append('|');
        foreach (var i in c.Items.OrderBy(i => i.Id, StringComparer.Ordinal)) sb.Append(i.Text).Append('@').Append((int)i.Rect.X).Append(',').Append((int)i.Rect.Y).Append('|');
        return sb.ToString();
    }

    private void Say(string? text, LanguageCode lang, bool force = false)
    {
        if (string.IsNullOrWhiteSpace(text)) return;
        lock (_sync)
        {
            var key = text!.Trim(); var now = Environment.TickCount64;
            if (!force && key == _lastSaid && now - _lastSaidAt < 60_000) { _log?.Invoke("live.say_skipped", new { reason = "same words just said" }); return; }   // owner 2026-12-18: never the same sentence again and again
            _lastSaid = key; _lastSaidAt = now;
        }
        try { _speaker.Say(text!, lang); } catch (Exception) { /* speaking must never break the loop */ }
    }

    /// <summary>Speech-to-text confidence floor while Live Mode listens (the normal floor is 0.60).</summary>
    public const double LiveVoiceMinConfidence = 0.45;
    [System.Text.RegularExpressions.GeneratedRegex(@"(?:(?:stop|end|exit|quit|off|close|band|khatam|bandh|ruk|rok|बंद|खत्म|रोक|स्टॉप|स्टोप)\W+(?:\w+\W+){0,3}?(?:live|लाइव)|(?:live|लाइव)\W+(?:\w+\W+){0,3}?(?:stop|end|exit|quit|off|close|band|khatam|bandh|बंद|खत्म|रोक|ruk|rok|स्टॉप|स्टोप))", System.Text.RegularExpressions.RegexOptions.IgnoreCase | System.Text.RegularExpressions.RegexOptions.CultureInvariant)]
    private static partial System.Text.RegularExpressions.Regex StopLivePhrase();
    /// <summary>"stop live mode" / "live mode band karo" (also written in Devanagari): the voice loop never drops this as echo noise.</summary>
    public static bool IsStopLivePhrase(string text) => !string.IsNullOrWhiteSpace(text) && StopLivePhrase().IsMatch(text);
    private int _followCount;
    private string _lastSaid = ""; private long _lastSaidAt;
    private ScreenContext? _verifyCtx; private long _verifyAt;
    private long _clockObserveMs, _clockModelMs; private long _clockDecidedAt;
    private bool _resumed;
    private bool IsResumed() { lock (_sync) { var r = _resumed; _resumed = false; return r; } }

    /// <summary>Remembers the goal in progress (the earlier sentences of the dialog + what was done). keepLastUtterance = the newest sentence is the NEW order and stays as the dialog.</summary>
    private void PauseCurrent(bool keepLastUtterance = false, bool explicitStop = false, bool force = false)
    {
        lock (_sync)
        {
            if (!force && _dialog.Count < 2 && _history.Count == 0) { if (!keepLastUtterance) _dialog.Clear(); return; }   // no goal had been started
            if (force && _dialog.Count == 0) return;
            var last = _dialog.Count > 0 ? _dialog[^1] : "";
            // force = the goal in progress is ALL of the dialog (a mouse takeover: no new sentence was said)
            var goalLines = force ? _dialog.ToList() : _dialog.Take(Math.Max(0, _dialog.Count - 1)).ToList();
            var goal = string.Join(" | ", goalLines.Count > 0 ? goalLines : new List<string> { last });
            if (goal.Length > 300) goal = goal[..300];
            _paused.Push(new Paused(goal, _history.ToList(), explicitStop));
            _dialog.Clear(); if (keepLastUtterance && last.Length > 0) _dialog.Add(last);
            _history.Clear();
        }
    }

    /// <summary>Brings back the newest remembered goal. True = a goal was restored and the loop continues with it.</summary>
    private bool ResumePaused(LanguageCode lang)
    {
        Paused? p;
        lock (_sync) { p = _paused.Count > 0 ? _paused.Pop() : null; if (p is not null) { _dialog.Clear(); _dialog.Add(p.Goal); _history.Clear(); _history.AddRange(p.History); _goalSteps = 0; _noChange = 0; _resumed = true; } }
        if (p is null) return false;
        Say(LiveText.Resuming(lang, p.Goal), lang);
        return true;
    }


    /// <summary>A document explanation / answer ended: the goal set aside for it (not an explicit stop) comes back by itself.</summary>
    private void DocWorkEnded(LanguageCode lang)
    {
        if (Interlocked.Decrement(ref _docBusy) > 0) return;
        bool back; lock (_sync) back = _session.IsActive && !_running && _inbox.Count == 0 && _pending is null && _paused.Count > 0 && !_paused.Peek().Explicit;
        if (back && ResumePaused(lang)) { _log?.Invoke("live.auto_resume", new { after = "document" }); KickLoop(); }
    }

    private void KickLoop() { lock (_sync) { if (!_running && _session.IsActive) { _running = true; _worker = Task.Run(LoopAsync); } } }

    /// <summary>The person took the mouse and the goal was set aside: when the mouse has not moved for <see cref="IdleResumeSeconds"/> seconds, the goal goes on from where it was.</summary>
    private void StartIdleWatch(LanguageCode lang)
    {
        if (_cursor is null || Interlocked.Exchange(ref _watching, 1) == 1) return;
        _ = Task.Run(async () =>
        {
            try
            {
                var last = _cursor.Position(); var still = 0;
                while (_session.IsActive)
                {
                    await Task.Delay(1000).ConfigureAwait(false);
                    bool stop; lock (_sync) stop = _paused.Count == 0 || _paused.Peek().Explicit || _inbox.Count > 0 || _running || _docBusy > 0;
                    if (stop) return;   // they spoke (the loop brings the goal back at its end), or it was stopped / used up
                    var now = _cursor.Position();
                    still = now is { } n && last is { } l && Math.Abs(n.X - l.X) <= CursorTolerancePx && Math.Abs(n.Y - l.Y) <= CursorTolerancePx ? still + 1 : 0;
                    last = now;
                    if (still >= IdleResumeSeconds) break;
                }
                if (!_session.IsActive) return;
                if (ResumePaused(lang)) { _log?.Invoke("live.auto_resume", new { after = "mouse idle" }); lock (_sync) _lastCursor = _cursor.Position(); KickLoop(); }
            }
            catch (Exception e) { _log?.Invoke("live.fault", new { e = e.GetType().Name }); }
            finally { Interlocked.Exchange(ref _watching, 0); }
        });
    }
    private void ClearGoal() { lock (_sync) { _dialog.Clear(); _history.Clear(); _quick.Clear(); _goalSteps = 0; _noChange = 0; } }
}
