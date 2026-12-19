// VaaniRuntime: the class behind IVaaniRuntime (wave 4). It assembles
//   ConversationEngine (planner + ears + PersistentTriggerLog + reflex)  ->  TurnExecutor (W4Ab: act / work / remember / stop)  ->  voice channel (W4Ac)
// with constructor-injected parts (fakes friendly), and adds: the status ribbon (which brain answered, did anything leave the machine,
// budget used vs cap, degraded flags), the unavailable-capabilities list in words, the event streams and the E-STOP.
// Rules kept: no keyword routing here (the engine decides), a failed trigger-log write makes the engine refuse to act (TurnResult.Error
// trigger_log_failed is passed through, the executor only runs a Reply then), nothing is invented when a part is missing.
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Assembly;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Skills;

namespace VAANI.Wiring;

public sealed class VaaniRuntime : IVaaniRuntime, VAANI.App.Interact.IStoredNotesSource
{
    /// <summary>EXD-06: the saved memory notes (vaani.db) for the Memory view after a restart. Set by the factory; null = not connected.</summary>
    public VAANI.App.Interact.IStoredNotesSource? StoredNotes { get; set; }

    /// <summary>Explains a turn that no brain answered (hosting state, the brain switch, this turn's gateway failure). Set by the factory; null = no reason on TurnView.</summary>
    public BrainReasonDiagnoser? BrainReasons { get; set; }

    /// <summary>The planner budget (12 s local / brain.remote.timeoutSeconds for a remote brain). Set by the factory; null = the planner's fixed budget.</summary>
    public BrainTimeBudget? BrainBudget { get; set; }
    /// <summary>The speech-to-text engines behind the microphone (stt.engine: Whisper / voicemic); null for a host-supplied engine. Settings and diagnostics read it.</summary>
    public VAANI.Wiring.Voice.SttEngineSelector? SttEngines { get; set; }

    /// <summary>The speech output the runtime speaks typed replies with (the voice loop speaks through the same one). Null = none.</summary>
    public VAANI.App.Interact.IVoiceOutput? SpeechOutput => _speechOutput;

    /// <summary>The voice engine said, once, that it could not use its preferred voice (code only, e.g. "piper:unreachable:windows"): the status ribbon
    /// shows it in plain words until the next turn finishes. Never throws.</summary>
    private void OnVoiceEngineNotice(string code)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(code)) return;
            var flag = "voice_engine:" + code;
            lock (_sync) { _turnFlags.RemoveAll(f => f.StartsWith("voice_engine:", StringComparison.Ordinal)); _turnFlags.Add(flag); }
            PublishStatus();
        }
        catch (Exception) { /* a status line never stops speech */ }
    }

    /// <summary>Status flag while a turn waits for a remote / cloud brain for more than 2 s (cleared when the turn finishes).</summary>
    public const string BrainWaitingFlag = "brain_waiting";

    /// <summary>Status flag while no outside (cloud) brain is switched on: the ribbon says so and points to the Brains page.</summary>
    public const string NoCloudBrainFlag = "no_cloud_brain";

    /// <summary>Called by the planner's slow notice: the turn is still waiting for a remote brain. The status ribbon gets <see cref="BrainWaitingFlag"/>
    /// (the avatar already shows Thinking), and <c>brain.waiting</c> is logged with the provider id only. Never throws.</summary>
    public void NoteBrainWaiting(string? providerId)
    {
        try
        {
            VAANI.Diagnostics.VaaniLog.Info("brain.waiting", new { provider = providerId, after_ms = (long)ModelConversationPlanner.SlowNoticeAfter.TotalMilliseconds });
            lock (_sync) { if (!_turnFlags.Contains(BrainWaitingFlag)) _turnFlags.Add(BrainWaitingFlag); }
            PublishStatus();
        }
        catch (Exception) { /* a status line never breaks the turn */ }
    }

    /// <summary>The failure ladder moved to a rung ("brain:unreachable", "selfbrain:thinking", ...): the status ribbon gets "ladder:&lt;step&gt;" until the
    /// turn finishes (the spoken step line comes with the turn's answer). Never throws.</summary>
    public void NoteLadderStep(string step)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(step)) return;
            lock (_sync) { _turnFlags.RemoveAll(f => f.StartsWith("ladder:", StringComparison.Ordinal)); _turnFlags.Add("ladder:" + step); }
            PublishStatus();
        }
        catch (Exception) { /* a status line never breaks the turn */ }
    }

    /// <summary>Vaani says something on her own, outside a turn (2026-12-14: the result of a re-check she promised, e.g. "the microphone works now"):
    /// raised as a completed reply turn (TurnCompleted, the chat shows it) and spoken like a typed reply when typed replies are spoken. Never throws.</summary>
    public void Announce(string text, LanguageCode language)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(text) || _disposed) return;
            var lang = VAANI.Core.Language.VaaniLanguage.OrDefault(language);
            var r = new TurnResult(TurnKind.Reply, lang, text, null, null, null, null, "Vaani re-checked something she said she would", TurnOutcomeBy.Rules, false, null, null, null);
            var view = new TurnView("n" + Interlocked.Increment(ref _turnSeq).ToString("D6"), r, text, false, null, null, _time.GetUtcNow());
            lock (_sync) AddRecent("vaani", text);
            RaiseSafe(TurnCompleted, view);
            StartTypedSpeech(view);
        }
        catch (Exception) { /* a notice never breaks the runtime */ }
    }

    /// <summary>Owner 2026-12-15 (CCTV): the voice an ALERT is spoken with even when typed replies are not spoken (set by the factory; null = only
    /// the usual typed-reply speech).</summary>
    public VAANI.App.Interact.IVoiceOutput? AlertVoice { get; set; }

    /// <summary>Live Mode (docs/PLAN_LIVE_MODE_2026-12-17.md): (text, language, speech confidence) -> true when the live loop took the sentence.</summary>
    public Func<string, LanguageCode, double?, bool>? LiveInterceptor { get; set; }
    /// <summary>Where the shell draws the easy-notes card of Live Mode (null = take it away); set by the shell, null in tests / headless.</summary>
    public Action<VAANI.Wiring.LiveMode.LiveNotes?>? LiveNotesSurface { get; set; }

    /// <summary>True once something (the window) listens to finished turns: a notice made at start waits for it, so it is not lost.</summary>
    public bool HasTurnListeners => TurnCompleted is not null;

    /// <summary>Owner 2026-12-15 (CCTV auto-start): announces once the window listens (checked every 200 ms; without a window after 30 s it is
    /// announced anyway: the runtime is used headless then).</summary>
    public async Task AnnounceWhenListenedAsync(string text, LanguageCode language)
    {
        for (int i = 0; i < 150 && !HasTurnListeners && !_disposed; i++) await Task.Delay(200).ConfigureAwait(false);
        Announce(text, language);
    }

    /// <summary>Owner 2026-12-15 (CCTV "someone is coming"): a line in the chat (<paramref name="screen"/>, may hold a file path) that is ALWAYS spoken
    /// (<paramref name="spoken"/>, short, no path) through <see cref="AlertVoice"/>; without it, like <see cref="Announce"/>.</summary>
    public void Alert(string screen, string spoken, LanguageCode language)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(screen) || _disposed) return;
            var lang = VAANI.Core.Language.VaaniLanguage.OrDefault(language);
            var r = new TurnResult(TurnKind.Reply, lang, screen, null, null, null, null, "an alert from a watch the person started", TurnOutcomeBy.Rules, false, null, null, null)
            { SpokenText = string.IsNullOrWhiteSpace(spoken) ? null : spoken };
            var view = new TurnView("n" + Interlocked.Increment(ref _turnSeq).ToString("D6"), r, screen, false, null, null, _time.GetUtcNow());
            lock (_sync) AddRecent("vaani", screen);
            RaiseSafe(TurnCompleted, view);
            if (AlertVoice is { } v && !string.IsNullOrWhiteSpace(spoken))
                _ = Task.Run(async () =>
                {
                    try { await v.SpeakAsync(spoken, new VAANI.App.Interact.VoiceSpeakOptions(Language: lang)).ConfigureAwait(false); }
                    catch (Exception) { /* an alert that cannot be spoken is still in the chat */ }
                });
            else StartTypedSpeech(view);
        }
        catch (Exception) { /* a notice never breaks the runtime */ }
    }

    public Task<IReadOnlyList<VAANI.App.Interact.StoredNote>> ListStoredNotesAsync(CancellationToken ct = default) =>
        StoredNotes is { } s ? s.ListStoredNotesAsync(ct) : throw new InvalidOperationException("The memory store is not connected to this runtime.");

    public Task<bool> UpdateStoredNoteAsync(string id, string text, CancellationToken ct = default) =>
        StoredNotes is { } s ? s.UpdateStoredNoteAsync(id, text, ct) : throw new InvalidOperationException("The memory store is not connected to this runtime.");

    public Task<bool> DeleteStoredNoteAsync(string id, CancellationToken ct = default) =>
        StoredNotes is { } s ? s.DeleteStoredNoteAsync(id, ct) : throw new InvalidOperationException("The memory store is not connected to this runtime.");

    public const int MaxRecentLines = 12;
    private readonly ConversationEngine _engine;
    private readonly TurnExecutor _executor;
    private readonly ITurnScopeSource _turnScope;
    private readonly IVoiceChannel? _voice;
    private readonly BrainActivity _activity;
    private readonly IBudgetView? _budget;
    private readonly IReadOnlyList<UnavailableCapability> _baseUnavailable;
    private readonly Func<IReadOnlyList<UnavailableCapability>>? _liveUnavailable;
    private readonly Func<IReadOnlyList<string>>? _extraFlags;
    private readonly Func<ValueTask>? _onDispose;
    private readonly TimeProvider _time;
    private readonly object _sync = new();
    private readonly List<RecentTurn> _recent = new();
    private readonly HashSet<CancellationTokenSource> _inflight = new();
    private PresenceState _presence = PresenceState.Idle;
    private LanguageCode _lastLanguage = VAANI.Core.Language.VaaniLanguage.Default;
    private LanguageCode _languageSetting = VAANI.Core.Language.VaaniLanguage.Default;   // the person's language (Settings); Hinglish until told otherwise
    private string? _pendingQuestion;
    private string _lastBrainName = "none";
    private bool _lastLeft;
    private readonly List<string> _turnFlags = new();
    private BrainStatus _status;
    private int _turnSeq;
    private bool _disposed;
    private readonly EmergencyStop _estop;
    private readonly ModelDelegates? _models;
    private readonly TypedReplySpeaker? _typedSpeaker;
    private readonly VAANI.App.Interact.IVoiceOutput? _speechOutput;
    private volatile bool _typedSpeaking;
    private Task _typedSpeech = Task.CompletedTask;

    public VaaniRuntime(ConversationEngine engine, TurnExecutor executor, ITurnScopeSource turnScope, BrainActivity activity,
        IVoiceChannel? voice = null, IBudgetView? budget = null, IReadOnlyList<UnavailableCapability>? baseUnavailable = null,
        Func<IReadOnlyList<UnavailableCapability>>? liveUnavailable = null, Func<IReadOnlyList<string>>? extraFlags = null,
        Func<ValueTask>? onDispose = null, TimeProvider? time = null, ModelDelegates? models = null, EmergencyStop? emergencyStop = null,
        TypedReplySpeaker? typedSpeaker = null, VAANI.App.Interact.IVoiceOutput? speechOutput = null)
    {
        _engine = engine ?? throw new ArgumentNullException(nameof(engine));
        _executor = executor ?? throw new ArgumentNullException(nameof(executor));
        _turnScope = turnScope ?? throw new ArgumentNullException(nameof(turnScope));
        _activity = activity ?? throw new ArgumentNullException(nameof(activity));
        _voice = voice;
        _budget = budget;
        _baseUnavailable = baseUnavailable ?? Array.Empty<UnavailableCapability>();
        _liveUnavailable = liveUnavailable;
        _extraFlags = extraFlags;
        _onDispose = onDispose;
        _time = time ?? TimeProvider.System;
        _models = models;
        _typedSpeaker = typedSpeaker;
        _speechOutput = speechOutput;
        if (speechOutput is VAANI.Wiring.Voice.IVoiceOutputWithVisemes env) { env.Envelope += OnTypedEnvelope; env.Viseme += OnTypedViseme; env.UtteranceStarting += OnTypedUtteranceStarting; }
        if (speechOutput is VAANI.App.Interact.IVoiceEngineNotices notices) notices.EngineNotice += OnVoiceEngineNotice;
        // the ONE E-STOP: the same service the shell button / hotkey / tray / stop order use. Default = over the executor's own kill switch + server stop.
        _estop = emergencyStop ?? new EmergencyStop(_executor.Permissions, _executor.ServerStop);
        _executor.StopOrder = async ct => (await EngageAsync("a stop order in the conversation (typed or spoken)", ct).ConfigureAwait(false)).Server;
        _status = BuildStatus();

        _executor.WorkChanged += OnWorkChanged;
        _executor.ConfirmRequested += OnConfirmRequested;
        _activity.Changed += OnActivityChanged;
        _engine.LateControl += OnLateControl;
        if (_voice is not null)
        {
            _voice.Transcript += OnVoiceTranscript;
            _voice.Avatar += OnVoiceAvatar;
        }
    }

    public event Action<TranscriptEvent>? Transcript;
    public event Action<TurnView>? TurnCompleted;
    public event Action<WorkItemView>? WorkChanged;
    public event Action<AvatarEvent>? Avatar;
    public event Action<BrainStatus>? Status;
    public event Action<ConfirmRequest>? ConfirmRequested;

    event Action<TranscriptEvent> IVaaniRuntime.Transcript { add => Transcript += value; remove => Transcript -= value; }
    event Action<TurnView> IVaaniRuntime.TurnCompleted { add => TurnCompleted += value; remove => TurnCompleted -= value; }
    event Action<WorkItemView> IVaaniRuntime.WorkChanged { add => WorkChanged += value; remove => WorkChanged -= value; }
    event Action<AvatarEvent> IVaaniRuntime.Avatar { add => Avatar += value; remove => Avatar -= value; }
    event Action<BrainStatus> IVaaniRuntime.Status { add => Status += value; remove => Status -= value; }
    event Action<ConfirmRequest> IVaaniRuntime.ConfirmRequested { add => ConfirmRequested += value; remove => ConfirmRequested -= value; }

    public PresenceState Presence { get { lock (_sync) return _presence; } }
    public BrainStatus CurrentStatus { get { lock (_sync) return _status; } }
    public IReadOnlyList<WorkItemView> WorkItems => _executor.WorkItems;

    /// <summary>Forwards to the voice channel when it reports honest status (VX-a); null otherwise.</summary>
    public VAANI.Wiring.Voice.IVoiceStatusSource? VoiceStatus => _voice as VAANI.Wiring.Voice.IVoiceStatusSource;

    public bool TypedOnly => _voice is null || !_voice.CanListen || !_voice.CanSpeak;

    public IReadOnlyList<UnavailableCapability> Unavailable
    {
        get
        {
            var list = new List<UnavailableCapability>(_baseUnavailable);
            if (_voice is null)
            {
                list.Add(new UnavailableCapability("microphone", "microphone is not available (no voice engine is connected)"));
                list.Add(new UnavailableCapability("speech_to_text", "speech-to-text engine is not installed"));
                list.Add(new UnavailableCapability("text_to_speech", "the speaking voice is not available"));
            }
            else list.AddRange(_voice.Unavailable);
            if (_liveUnavailable is not null) list.AddRange(SafeCall(_liveUnavailable) ?? Array.Empty<UnavailableCapability>());
            return list.GroupBy(u => u.Id, StringComparer.Ordinal).Select(g => g.First()).ToList();
        }
    }

    // ------------------------------------------------------------------ turns

    public ModelDelegates? Models => _models;

    /// <summary>The E-STOP service this runtime uses (shared with the shell so there is exactly one).</summary>
    public EmergencyStop EmergencyStop => _estop;

    /// <summary>A typed turn. <paramref name="languageOverride"/> = the language the shell sends with the request (its chip / setting);
    /// none = the person's language setting (<see cref="LanguageSetting"/>). The reply language is never guessed from the text.</summary>
    public Task<TurnView> SubmitTextAsync(string text, CancellationToken ct = default, LanguageCode? languageOverride = null)
    {
        // owner 2026-12-17 LIVE MODE: typed words reach the live loop too (typed = the person's own words, no speech-to-text doubt, confidence 1.0)
        var lang = languageOverride is { } o ? VAANI.Core.Language.VaaniLanguage.OrDefault(o) : LanguageSetting;
        if (!string.IsNullOrWhiteSpace(text) && LiveInterceptor?.Invoke(text, lang, 1.0) == true)
        {
            var ack = new TurnResult(TurnKind.Reply, lang, null, null, null, null, null, "live mode took this sentence", default, false, null, null, null);
            return Task.FromResult(new TurnView("live-" + Guid.NewGuid().ToString("N")[..8], ack, null, false, null, null, DateTimeOffset.UtcNow));
        }
        return RunTurnAsync(text ?? "", "typed", lang, ct, TurnInput.Typed);
    }

    /// <summary>The person's language setting (Hinglish / Hindi / English; default Hinglish). Drives typed and spoken replies and the speech-to-text language.</summary>
    public LanguageCode LanguageSetting { get { lock (_sync) return _languageSetting; } }

    /// <summary>Applies the language setting now (Auto / unknown = Hinglish): typed turns use it, and the voice loop (when it accepts it) listens
    /// and replies in it from its next utterance.</summary>
    public void SetLanguageSetting(LanguageCode language)
    {
        var l = VAANI.Core.Language.VaaniLanguage.OrDefault(language);
        bool changed;
        lock (_sync) { changed = _languageSetting != l; _languageSetting = l; _lastLanguage = l; }
        try { (_voice as VAANI.Wiring.Voice.ILanguageSettingSink)?.SetLanguageSetting(l); } catch (Exception) { /* the voice side picks it up at its next start */ }
        // FX 2026-12-14 (acceptance run 3, language class): settings_set saved and applied the language here, but the shell's language chip (which is sent
        // with every typed turn) never heard of it, so the next reply was still Hinglish. The shell listens to this and moves the chip.
        if (changed)
        {
            var handlers = LanguageSettingChanged;
            if (handlers is not null)
                foreach (var d in handlers.GetInvocationList().Cast<Action<LanguageCode>>())
                {
                    try { d(l); } catch (Exception) { /* a listener never breaks the switch */ }
                }
        }
    }

    /// <summary>FX 2026-12-14 (E2): where open_settings_page shows Vaani's own Settings pages; the shell attaches its Settings hub to it.</summary>
    public VAANI.Wiring.Actions.VaaniSettingsBridge? VaaniSettings { get; set; }

    /// <summary>Owner 2026-12-15 (Live Preview): the hub a running code task reports to; the shell attaches its preview window to its bridge.</summary>
    public VAANI.Wiring.Preview.LivePreviewHub? Preview { get; set; }

    /// <summary>Raised after the person's language setting changed in the runtime (Vaani herself, Settings, the chip). Argument = the new language.</summary>
    public event Action<LanguageCode>? LanguageSettingChanged;

    public Task<bool> StopWorkAsync(string workId, CancellationToken ct = default)
    {
        ThrowIfDisposed();
        if (string.IsNullOrWhiteSpace(workId)) return Task.FromResult(false);
        return Task.FromResult(_executor.CancelWork(workId));
    }

    /// <summary>The TurnHandler of W4Ac's voice loop: runs one spoken turn and hands the reply back so the LOOP speaks it (the runtime does not).</summary>
    public async Task<VAANI.Wiring.Voice.TurnHandlerResult> HandleVoiceTurnAsync(string text, LanguageCode language, CancellationToken ct)
    {
        // EXC-07: the speech-to-text confidence of this utterance (set by the voice loop for the handler call); none = unknown = low for acts
        var heard = VAANI.Wiring.Voice.VoiceTurnContext.Current;
        // owner 2026-12-17 LIVE MODE: while it is on, the sentence goes to the live loop (it runs in the background and speaks for itself), not to a normal turn
        if (LiveInterceptor?.Invoke(text ?? "", language, heard?.SttConfidence) == true)
            return new VAANI.Wiring.Voice.TurnHandlerResult(null, language);
        var view = await RunTurnAsync(text ?? "", "voice", language, ct, TurnInput.Voice(heard?.SttConfidence)).ConfigureAwait(false);
        var action = view.Result.Action?.Action;
        var lang = view.Result.Language != LanguageCode.Auto ? view.Result.Language : language;
        return new VAANI.Wiring.Voice.TurnHandlerResult(VoiceText(view), lang,
            StopSpeech: action == "stop_speech", StopAll: action == "stop_all", Error: view.ActFailure);
    }

    /// <summary>What the voice says for a turn: the reflex's spoken form (the time in words) when the screen line is exactly the reply text,
    /// otherwise the screen line itself.</summary>
    private static string? VoiceText(TurnView view)
    {
        var screen = view.SpokenReply ?? view.Result.ReplyText;
        return view.Result.SpokenText is { Length: > 0 } spoken && string.Equals(screen, view.Result.ReplyText, StringComparison.Ordinal) ? spoken : screen;
    }

    private async Task<TurnView> RunTurnAsync(string text, string source, LanguageCode languageHint, CancellationToken ct, TurnInput input)
    {
        ThrowIfDisposed();
        var turnId = "t" + Interlocked.Increment(ref _turnSeq).ToString("D6") + "-" + Guid.NewGuid().ToString("N")[..8];
        using var diagTurn = VAANI.Diagnostics.VaaniLog.CurrentTurn is null ? VAANI.Diagnostics.VaaniLog.BeginTurn(source) : null;   // diagnostics: typed turns get their own turn.summary (voice turns arrive inside the loop's scope)
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        lock (_sync) _inflight.Add(cts);
        using var estopReg = _estop.Register(cts);
        try
        {
            var token = cts.Token;
            // QA TC-TXT-04 (owner 2026-12-17): a sentence the person TYPED in Devanagari is answered in Devanagari for that turn, whatever the chip says; the chip still decides for Roman
            // text, and spoken turns keep the setting (a speech-to-text language guess is not proof of the language, a typed script is)
            if (source == "typed" && VAANI.Core.Language.VaaniLanguageDetector.Detect(text) == LanguageCode.Hindi) languageHint = LanguageCode.Hindi;
            if (languageHint != LanguageCode.Auto) lock (_sync) _lastLanguage = languageHint;
            // a spoken turn was already shown as a caption by the voice channel; a typed one is echoed here
            if (source == "typed") RaiseSafe(Transcript, new TranscriptEvent(text, true, LastLanguage(), source, _time.GetUtcNow()));
            SetPresence(PresenceState.Thinking);

            // a pending yes/no question is answered first (W4Ab contract); an unrelated answer plans normally
            PendingResolution pending = PendingResolution.NotHandled;
            try { pending = await _executor.TryResolvePendingAsync(text, input, token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
            catch (Exception) { /* an unreadable pending answer is treated as "no pending": the turn is planned normally */ }
            if (pending.Handled && pending.Outcome is { } handled)
            {
                lock (_sync) AddRecent("person", text);
                return Finish(turnId, ConfirmationResult(handled), handled, null);
            }
            var notice = pending.ExpiredNotice;

            TurnResult result;
            var brainReasons = BrainReasons;
            var brainMark = brainReasons?.Mark() ?? 0;
            // SK 2026-12-14: a confident skill hit adds a SHORT shortlist to this turn's situation (no model call; nothing when no skill fits)
            var context = WithSkillShortlist(BuildContext() with { InputIsVoice = input.IsVoice, InputConfidence = input.IsVoice ? input.AsrConfidence : null }, text);
            using (_turnScope.BeginTurn(turnId))
                result = await _engine.TurnAsync(text, context, token).ConfigureAwait(false);
            lock (_sync) AddRecent("person", text);
            var noBrain = DiagnoseBrain(brainReasons, result, brainMark, source);

            ExecutionOutcome outcome;
            SkillUseScope.Holder skillUse;
            try
            {
                using (SkillUseScope.Begin(out skillUse))
                using (VAANI.Diagnostics.VaaniLog.CurrentTurn?.Time(VAANI.Diagnostics.TurnStages.Tool)) outcome = await _executor.ExecuteAsync(result, turnId, input, token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                outcome = new ExecutionOutcome(turnId, null, false, null, null, Array.Empty<WorkItemView>());
                skillUse = new SkillUseScope.Holder();
            }
            catch (Exception ex)
            {
                outcome = new ExecutionOutcome(turnId, null, false, null, $"The action layer failed ({ex.GetType().Name}).", Array.Empty<WorkItemView>());
                skillUse = new SkillUseScope.Holder();
            }
            // the planner chose use_skill and the skill was loaded (the act really ran): the SAME sentence is planned once more with the skill's guidance
            if (skillUse.Loaded is { } guidance && result.Kind == TurnKind.Act && outcome.ActFailure is null)
                (result, outcome) = await RunSkillPassAsync(text, context, guidance, turnId, input, token).ConfigureAwait(false);
            // FW class 4 (owner acceptance run2): a dropped earlier question is said as its OWN short line AFTER this turn's answer, never glued in front of
            // an unrelated answer ("Mujhe saaf jawab nahi mila ..." was prefixed to an inflation explanation)
            var done = Finish(turnId, result, outcome, null, noBrain);
            if (!string.IsNullOrWhiteSpace(notice)) Announce(notice, done.Result.Language != LanguageCode.Auto ? done.Result.Language : LastLanguage());
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Outcome(result.Error is { Length: > 0 } ? "error:" + result.Error : result.Kind.ToString());
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("turn_kind", result.Kind.ToString());
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("by", result.By.ToString());
            if (source == "typed") StartTypedSpeech(done);
            return done;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested || cts.IsCancellationRequested)
        {
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Outcome("cancelled");
            var cancelled = new TurnResult(TurnKind.Reply, LastLanguage(), null, null, null, null, null, null, TurnOutcomeBy.Rules, true, PlannerErrors.Cancelled, null, null);
            var view = new TurnView(turnId, cancelled, null, false, null, null, _time.GetUtcNow());
            SetPresence(IdlePresence());
            RaiseSafe(TurnCompleted, view);
            return view;
        }
        finally
        {
            lock (_sync) _inflight.Remove(cts);
        }
    }

    /// <summary>Why no brain answered (null for an answered / cancelled turn, or when no diagnoser is set). Logs <c>brain.unavailable</c> with the reason
    /// class only (no text) and puts the reason code on the turn summary. Never throws.</summary>
    private static BrainUnavailable? DiagnoseBrain(BrainReasonDiagnoser? d, TurnResult result, long mark, string source)
    {
        if (d is null) return null;
        BrainUnavailable? why;
        try { why = d.Diagnose(result, mark); }
        catch (Exception) { return null; }
        if (why is null) return null;
        VAANI.Diagnostics.VaaniLog.Info("brain.unavailable", new { reason = why.ClassCode, failure = why.FailureCode, http = why.HttpStatus, provider = why.ProviderId, error = result.Error, shape = why.Shape, source });
        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("brain_unavailable", why.Code);
        if (why.Shape is { Length: > 0 } shape) VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("brain_unusable", shape);
        return why;
    }

    private TurnView Finish(string turnId, TurnResult result, ExecutionOutcome outcome, string? notice, BrainUnavailable? noBrain = null)
    {
        var spoken = outcome.SpokenReply;
        // the failure ladder's short step line ("Apne main dimaag tak nahi pahunch paayi, isliye apne dimaag se dekh rahi hoon.") is said in front of whatever the turn says
        if (!string.IsNullOrWhiteSpace(result.LeadIn))
        {
            var body = spoken ?? result.ReplyText;
            spoken = string.IsNullOrWhiteSpace(body) ? result.LeadIn : result.LeadIn + " " + body;
        }
        if (!string.IsNullOrWhiteSpace(notice)) spoken = string.IsNullOrWhiteSpace(spoken) ? notice : notice + " " + spoken;
        var view = new TurnView(turnId, result, spoken, outcome.NeedsConfirmation, outcome.Confirm, outcome.ActFailure, _time.GetUtcNow()) { BrainUnavailable = noBrain };

        lock (_sync)
        {
            if (result.Language != LanguageCode.Auto) _lastLanguage = result.Language;
        }
        UpdateTurnStatus(result, view);
        var line = view.SpokenReply ?? result.ReplyText;
        if (!string.IsNullOrWhiteSpace(line))
            lock (_sync) AddRecent("vaani", line);

        // the face shows the emotion BEFORE the words are spoken (anticipation): announced at turn completion, constrained by EmotionPolicy
        var face = view.FaceEmotion;
        RaiseSafe(Avatar, new AvatarEvent(Presence, null, 0f) { Emotion = face.Emotion, EmotionIntensity = face.Intensity });
        SetPresence(IdlePresence());
        RaiseSafe(TurnCompleted, view);
        return view;
    }

    private TurnResult ConfirmationResult(ExecutionOutcome o) =>
        new(TurnKind.Reply, LastLanguage(), o.SpokenReply, null, null, null, null, null, TurnOutcomeBy.Model, false, null, null, null);

    /// <summary>The saved notes as short lines for the models (newest first). Read every turn from the local store (a few ms); a store failure gives none, never a wrong fact.</summary>
    private IReadOnlyList<string> ReadMemories()
    {
        try
        {
            if (StoredNotes is not { } s) return [];
            var t = s.ListStoredNotesAsync(CancellationToken.None);
            if (!t.Wait(1500)) return [];
            return t.Result.Take(12).Select(n => string.IsNullOrWhiteSpace(n.Topic) ? n.Text : $"{n.Topic}: {n.Text}").ToList();
        }
        catch (Exception) { return []; }
    }

    private ConversationContext BuildContext()
    {
        var memories = ReadMemories();
        lock (_sync)
        {
            var running = _executor.WorkItems.Where(w => w.State is WorkItemState.Queued or WorkItemState.Running)
                .Select(w => new RunningWork(w.Id, w.Title)).ToList();
            var pendingQ = _executor.HasPending ? _pendingQuestion : null;
            // a fresh turn tag (FW speed class): the main brain's prompt-state snapshot point is then the same every turn (right after the system prompt)
            return new ConversationContext(_recent.ToList(), pendingQ, running, Array.Empty<StandingInstruction>(), _lastLanguage,
                _presence == PresenceState.Speaking) { TurnTag = ConversationPrompt.NewTurnTag(), Memories = memories };
        }
    }

    // ------------------------------------------------------------------ skills (SK 2026-12-14)

    /// <summary>The imported skills (VAANI.Skills). Set by the factory; null = no skill library (the prompt never mentions skills).</summary>
    public VAANI.Core.Skills.ISkillSelectorPort? Skills { get; set; }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string, string> _skillWork = new(StringComparer.Ordinal);

    /// <summary>Adds the shortlist of skills that may fit when the retrieval has a confident hit (no model call). Never throws.</summary>
    private ConversationContext WithSkillShortlist(ConversationContext context, string text)
    {
        if (Skills is not { } skills || string.IsNullOrWhiteSpace(text)) return context;
        try
        {
            var started = System.Diagnostics.Stopwatch.GetTimestamp();
            var shortlist = skills.ShortlistFor(text);
            var ms = System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalMilliseconds;
            if (shortlist is null) return context;
            VAANI.Diagnostics.VaaniLog.Info("skills.shortlist", new { chars = shortlist.Length, ms = Math.Round(ms, 2) });
            VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("skill_shortlist", true);
            return context with { SkillShortlist = shortlist };
        }
        catch (Exception) { return context; }
    }

    /// <summary>The second planning of the SAME sentence with the chosen skill's guidance (lower authority). Every act planned in it is held for the
    /// person's yes (a skill's text can never cause an unasked act); work carries the guidance to the agents; the skill's counters learn from the result.</summary>
    private async Task<(TurnResult, ExecutionOutcome)> RunSkillPassAsync(string text, ConversationContext first, VAANI.Core.Skills.SkillGuidance guidance, string turnId,
        TurnInput input, CancellationToken token)
    {
        VAANI.Diagnostics.VaaniLog.CurrentTurn?.Set("skill", guidance.SkillId);
        var ctx = first with { SkillShortlist = null, SkillGuidance = guidance, TurnTag = ConversationPrompt.NewTurnTag() };
        TurnResult r;
        using (_turnScope.BeginTurn(turnId))
            r = await _engine.TurnAsync(text, ctx, token).ConfigureAwait(false);
        if (r.Kind == TurnKind.Act) r = r with { MustConfirm = true };
        if (r.Kind == TurnKind.Work && r.Work is { } w && Skills is { } skills)
        {
            VAANI.Core.Skills.SkillGuidance? forWork = null;
            try { forWork = skills.LoadGuidance(guidance.SkillId, VAANI.Wiring.Skills.UseSkillHandler.WorkGuidanceChars); } catch (Exception) { }
            r = r with { Work = w with { SkillGuidance = ConversationPrompt.SkillGuidanceBlock(forWork ?? guidance) } };
        }
        ExecutionOutcome o;
        try { o = await _executor.ExecuteAsync(r, turnId, input, token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return (r, new ExecutionOutcome(turnId, null, false, null, null, Array.Empty<WorkItemView>())); }
        catch (Exception ex) { o = new ExecutionOutcome(turnId, null, false, null, $"The action layer failed ({ex.GetType().Name}).", Array.Empty<WorkItemView>()); }
        // light learning: a reply / act that ran = helped, a failure / degraded answer = did not; work is judged when it ends (OnWorkChanged)
        if (o.WorkStarted.Count > 0) foreach (var wv in o.WorkStarted) _skillWork[wv.Id] = guidance.SkillId;
        else if (!o.NeedsConfirmation) SafeOutcome(guidance.SkillId, o.ActFailure is null && !r.Degraded);
        return (r, o);
    }

    private void SafeOutcome(string skillId, bool helped)
    {
        try { Skills?.RecordOutcome(skillId, helped); } catch (Exception) { /* learning never breaks a turn */ }
    }

    private void AddRecent(string who, string text)
    {
        _recent.Add(new RecentTurn(who, text));
        while (_recent.Count > MaxRecentLines) _recent.RemoveAt(0);
    }

    private LanguageCode LastLanguage() { lock (_sync) return _lastLanguage; }

    // ------------------------------------------------------------------ typed replies spoken (setting speak.typedReplies, default off)

    /// <summary>Completes when a typed reply that is being spoken has finished (or immediately when none is).</summary>
    public Task WhenTypedSpeechIdleAsync() { lock (_sync) return _typedSpeech; }

    private void StartTypedSpeech(TurnView view)
    {
        if (_typedSpeaker is null || view.NeedsConfirmation && string.IsNullOrWhiteSpace(view.SpokenReply)) return;
        var text = VoiceText(view);
        var lang = view.Result.Language != LanguageCode.Auto ? view.Result.Language : LastLanguage();
        Task t = Task.Run(async () =>
        {
            try
            {
                _typedSpeaking = true;
                var r = await _typedSpeaker.SpeakAsync(text, lang).ConfigureAwait(false);
                if (r.Status == TypedSpeakStatus.Failed) { lock (_sync) { if (!_turnFlags.Contains("typed_speech_failed")) _turnFlags.Add("typed_speech_failed"); } PublishStatus(); }
            }
            catch (Exception) { /* cancelled by a stop order or the engine failed: the status flag above names real failures */ }
            finally { _typedSpeaking = false; EndSpeakingPresence(); }
        });
        lock (_sync) _typedSpeech = t;
    }

    // Speech that is not a voice-loop reply moves the mouth too: a typed reply, the Settings "test voice" button and a spoken alert all speak
    // through the same output. Only the voice loop (which forwards its own frames, see OnVoiceAvatar) is excluded, so no frame is raised twice.
    private volatile bool _loopSpeaking;
    private Timer? _adHocIdle;
    private const int AdHocIdleMs = 900;

    private bool AdHocSpeech()
    {
        if (_loopSpeaking) return false;
        if (!_typedSpeaking)
        {
            // these utterances have no end signal: presence is released when the frames stop (envelope frames come every 40 ms while audio plays)
            lock (_sync) { _adHocIdle?.Dispose(); _adHocIdle = new Timer(_ => { if (!_typedSpeaking && !_loopSpeaking) EndSpeakingPresence(); }, null, AdHocIdleMs, Timeout.Infinite); }
        }
        return true;
    }

    private void OnTypedViseme(VisemeFrame f)
    {
        if (!AdHocSpeech()) return;
        SetPresence(PresenceState.Speaking);
        RaiseSafe(Avatar, new AvatarEvent(PresenceState.Speaking, f, 0f));
    }

    private void OnTypedUtteranceStarting(bool hasVisemeData)
    {
        if (!AdHocSpeech()) return;
        SetPresence(PresenceState.Speaking);
        RaiseSafe(Avatar, new AvatarEvent(PresenceState.Speaking, null, 0f) { VisemeData = hasVisemeData });
    }

    private void OnTypedEnvelope(float e)
    {
        if (!AdHocSpeech()) return;
        SetPresence(PresenceState.Speaking);
        RaiseSafe(Avatar, new AvatarEvent(PresenceState.Speaking, null, e) { EnvelopeFrame = true });
    }

    private void EndSpeakingPresence()
    {
        PresenceState next;
        lock (_sync)
        {
            if (_presence != PresenceState.Speaking) return;
            next = _executor.WorkItems.Any(w => w.State is WorkItemState.Queued or WorkItemState.Running) ? PresenceState.Working : PresenceState.Idle;
            _presence = next;
        }
        RaiseSafe(Avatar, new AvatarEvent(next, null, 0f));
    }

    // ------------------------------------------------------------------ voice

    public bool StartListening()
    {
        ThrowIfDisposed();
        if (_voice is null || !_voice.CanListen) return false;
        bool ok;
        try { ok = _voice.StartListening(); }
        catch (Exception) { ok = false; }
        if (ok) SetPresence(PresenceState.Listening);
        return ok;
    }

    public void StopListening()
    {
        try { _voice?.StopListening(); } catch (Exception) { /* idempotent stop; the failure shows in the E-STOP path */ }
        SetPresence(IdlePresence());
    }

    public void StopSpeech()
    {
        try { _voice?.StopSpeech(); _speechOutput?.Stop(); } catch (Exception) { }
        SetPresence(IdlePresence());
    }

    /// <summary>Skydive S5: what the person is still saying (a partial caption) and the context a turn would get now. Set by the factory only when streaming start is on.
    /// It may only READ (plan) ahead; it never acts. A final sentence resets it.</summary>
    public Action<string, ConversationContext>? PartialObserver { get; set; }
    public Action? FinalObserver { get; set; }
    /// <summary>The context a turn would get right now (for reading ahead). Null when it cannot be built.</summary>
    public ConversationContext? PrefetchContext() { try { return BuildContext(); } catch (Exception) { return null; } }

    private void OnVoiceTranscript(TranscriptEvent e)
    {
        RaiseSafe(Transcript, e);
        try
        {
            if (!e.IsFinal && PartialObserver is { } po && !string.IsNullOrWhiteSpace(e.Text)) po(e.Text, BuildContext());
            else if (e.IsFinal) FinalObserver?.Invoke();
        }
        catch (Exception) { /* reading ahead must never disturb listening */ }
    }

    private void OnVoiceAvatar(AvatarEvent e)
    {
        _loopSpeaking = e.Presence == PresenceState.Speaking;
        lock (_sync) _presence = e.Presence; // the loop owns Listening / Speaking; mirror it so IdlePresence() does not stomp a running utterance
        RaiseSafe(Avatar, e);
    }

    // ------------------------------------------------------------------ E-STOP

    public void StopAll() => Task.Run(StopAllAsync).GetAwaiter().GetResult();

    /// <summary>E-STOP through VAANI.Security.EmergencyStop: the kill switch goes ON first, then in-flight turns are cancelled and this
    /// machine is stopped (voice speech + listening, then the executor: work, speech ports, lip-sync, pending question), and only THEN the
    /// server-side stop runs. A step that fails is reported through Status (degraded flag) and never skips a later step.</summary>
    public Task<EmergencyStopResult> StopAllAsync() => StopAllAsync("the E-STOP control (stop button / hotkey / tray)");

    /// <summary>E-STOP with the control that asked for it (written into the hash-chained audit row, EXC-08).</summary>
    public async Task<EmergencyStopResult> StopAllAsync(string trigger)
    {
        var result = await EngageAsync(trigger, CancellationToken.None).ConfigureAwait(false);
        SetPresence(PresenceState.Idle);
        PublishStatus();
        return result;
    }

    private async Task<EmergencyStopResult> EngageAsync(string trigger, CancellationToken ct)
    {
        using var local = _estop.Register(LocalStop);          // a fresh machine-side step every time (the service consumes callbacks)
        var result = await _estop.EngageAsync(trigger, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Warn("safety.estop", new { source = trigger, client_failures = result.ClientOperationFailures, server_state = result.Server.State.ToString() });
        string? problem = null;
        if (result.ClientOperationFailures > 0) problem = "stop_client_failed";
        else if (result.Server.State == ServerStopState.Failed) problem = "stop_server_failed";
        if (problem is not null) lock (_sync) { if (!_turnFlags.Contains(problem)) _turnFlags.Add(problem); }
        return result;
    }

    /// <summary>The machine-side half (registered with the E-STOP): voice first, then the executor. Never skips the second on a failure of the first.</summary>
    private void LocalStop()
    {
        string? problem = null;
        try { _voice?.StopSpeech(); _voice?.StopListening(); _speechOutput?.Stop(); }
        catch (Exception) { problem = "stop_voice_failed"; }
        try { if (_executor.StopLocal() is not null) problem ??= "stop_all_failed"; }
        catch (Exception ex) { problem ??= $"stop_all_failed:{ex.GetType().Name}"; }
        if (problem is not null) lock (_sync) { if (!_turnFlags.Contains(problem)) _turnFlags.Add(problem); }
    }

    // ------------------------------------------------------------------ late stop orders (EXC-03)

    /// <summary>The ears confirmed a stop-class order AFTER its turn had already answered (slow ears, fast planner reply): it still runs.
    /// Stopping needs no permission and no confidence; the executor audits it with its trigger.</summary>
    private void OnLateControl(TurnResult control)
    {
        if (_disposed || control?.Action is null) return;
        var turnId = "t" + Interlocked.Increment(ref _turnSeq).ToString("D6") + "-late";
        Track(Task.Run(async () =>
        {
            try
            {
                var outcome = await _executor.ExecuteAsync(control, turnId, TurnInput.Typed, CancellationToken.None).ConfigureAwait(false);
                Finish(turnId, control, outcome, null);
            }
            catch (Exception) { lock (_sync) { if (!_turnFlags.Contains("stop_late_failed")) _turnFlags.Add("stop_late_failed"); } PublishStatus(); }
        }));
    }

    private readonly List<Task> _background = new();

    /// <summary>Keeps a fire-and-forget task observed (EXL-01): its exception is read, so it never surfaces as an unobserved task exception.</summary>
    private void Track(Task t)
    {
        lock (_sync) { _background.RemoveAll(x => x.IsCompleted); _background.Add(t); }
        _ = t.ContinueWith(static x => _ = x.Exception, CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    // ------------------------------------------------------------------ status

    private void UpdateTurnStatus(TurnResult r, TurnView v)
    {
        lock (_sync)
        {
            _turnFlags.RemoveAll(f => !f.StartsWith("stop_", StringComparison.Ordinal));
            if (r.Degraded) _turnFlags.Add("degraded:" + (r.Error ?? "unknown"));
            if (r.Error == ConversationErrors.TriggerLogFailed) _turnFlags.Add("trigger_log_failed");
            if (v.ActFailure is not null) _turnFlags.Add("act_failed");
            _lastBrainName = r.By switch
            {
                TurnOutcomeBy.Reflex => "reflex",
                TurnOutcomeBy.Rules => r.Error is PlannerErrors.NoModel or PlannerErrors.ModelFailed or PlannerErrors.Timeout or PlannerErrors.Invalid ? "none" : "rules",
                _ => _activity.LastBrain ?? "none"
            };
            _lastLeft = r.By is TurnOutcomeBy.Model or TurnOutcomeBy.Ears && _activity.LastLeftMachine;
        }
        PublishStatus();
    }

    private void OnActivityChanged() => PublishStatus();

    private BrainStatus BuildStatus()
    {
        var flags = new List<string>();
        lock (_sync) flags.AddRange(_turnFlags);
        if (TypedOnly) flags.Add("typed_only");
        if (_extraFlags is not null) flags.AddRange(SafeCall(_extraFlags) ?? Array.Empty<string>());
        if (_activity.LastFailure is not null) flags.Add("model_failed:" + _activity.LastFailure);
        string brain;
        bool left;
        lock (_sync) { brain = _lastBrainName; left = _lastLeft; }   // QA 2026-12-17: the chip says "THIS request left your machine"; it followed the whole session (EverLeftMachine) and stayed red after local turns
        return new BrainStatus(brain, left, _budget?.BudgetUsed ?? 0m, _budget?.MonthlyCap, flags.Distinct(StringComparer.Ordinal).ToList());
    }

    private void PublishStatus()
    {
        BrainStatus s;
        lock (_sync) { s = BuildStatus(); _status = s; }
        RaiseSafe(Status, s);
    }

    // ------------------------------------------------------------------ events from the executor

    private void OnWorkChanged(WorkItemView w)
    {
        if (w.State is WorkItemState.Done or WorkItemState.Failed && _skillWork.TryRemove(w.Id, out var skillId)) SafeOutcome(skillId, w.State == WorkItemState.Done);
        else if (w.State == WorkItemState.Cancelled) _skillWork.TryRemove(w.Id, out _);
        RaiseSafe(WorkChanged, w);
        if (Presence is PresenceState.Idle or PresenceState.Working) SetPresence(IdlePresence());
    }

    private void OnConfirmRequested(ConfirmRequest c)
    {
        lock (_sync) _pendingQuestion = c.PlainQuestion;
        RaiseSafe(ConfirmRequested, c);
    }

    // ------------------------------------------------------------------ presence

    private PresenceState IdlePresence()
    {
        if (_voice is not null && Presence == PresenceState.Speaking) return PresenceState.Speaking;
        if (_executor.WorkItems.Any(w => w.State is WorkItemState.Queued or WorkItemState.Running)) return PresenceState.Working;
        return PresenceState.Idle;
    }

    private void SetPresence(PresenceState next)
    {
        lock (_sync)
        {
            if (_presence == next) return;
            _presence = next;
        }
        RaiseSafe(Avatar, new AvatarEvent(next, null, 0f));
    }

    // ------------------------------------------------------------------ misc

    private static void RaiseSafe<T>(Action<T>? handler, T arg)
    {
        if (handler is null) return;
        foreach (var d in handler.GetInvocationList().Cast<Action<T>>())
        {
            try { d(arg); } catch (Exception) { /* a UI listener must never break the conversation */ }
        }
    }

    private static T? SafeCall<T>(Func<T> f) where T : class
    {
        try { return f(); } catch (Exception) { return null; }
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public async ValueTask DisposeAsync()
    {
        if (_disposed) return;
        _disposed = true;
        _executor.BeginShutdown();   // EXD-05: work still running now is recorded as Interrupted, never resumed silently
        // shutdown: this machine stops, in-flight turns end, the server is asked to stop too. Shutdown does NOT engage the kill switch; an
        // engaged switch is persisted by the factory's KillSwitchPersistence and stays engaged after a restart (EXC-01).
        List<CancellationTokenSource> turns;
        lock (_sync) turns = _inflight.ToList();
        foreach (var c in turns) { try { c.Cancel(); } catch (ObjectDisposedException) { } }
        try { LocalStop(); await _executor.StopAllAsync().ConfigureAwait(false); } catch (Exception) { }
        _engine.LateControl -= OnLateControl;
        Task[] background;
        lock (_sync) background = _background.ToArray();
        try { await Task.WhenAll(background).WaitAsync(TimeSpan.FromSeconds(5)).ConfigureAwait(false); } catch (Exception) { }
        _executor.WorkChanged -= OnWorkChanged;
        _executor.ConfirmRequested -= OnConfirmRequested;
        _activity.Changed -= OnActivityChanged;
        if (_speechOutput is VAANI.Wiring.Voice.IVoiceOutputWithVisemes env) { env.Envelope -= OnTypedEnvelope; env.Viseme -= OnTypedViseme; env.UtteranceStarting -= OnTypedUtteranceStarting; }
        if (_voice is not null)
        {
            _voice.Transcript -= OnVoiceTranscript;
            _voice.Avatar -= OnVoiceAvatar;
            await _voice.DisposeAsync().ConfigureAwait(false);
        }
        await _executor.DisposeAsync().ConfigureAwait(false);
        if (_onDispose is not null) await _onDispose().ConfigureAwait(false);
    }
}
