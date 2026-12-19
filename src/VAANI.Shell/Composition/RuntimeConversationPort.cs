using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Brain.Conversation;
using BrainTurnKind = VAANI.Brain.Conversation.TurnKind;
using VAANI.Core.Models;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// IConversationPort over IVaaniRuntime. A typed request returns the turns of its answer; a turn the runtime finishes on its own (a spoken
/// sentence run by the voice loop) and a work item that finishes arrive through <see cref="TurnArrived"/> on the UI thread.
/// Text is shown unchanged; the four kinds (reply / act / work / remember), the trigger-based "why" and the language come from the runtime's TurnResult.
/// </summary>
public sealed class RuntimeConversationPort : RuntimePortBase, IConversationPort, ILanguageSettingSource
{
    /// <summary>The runtime changed the person's language (Vaani's settings_set, Settings): raised on the UI thread.</summary>
    public event Action<UserLanguage>? LanguageSettingChanged;

    private void OnRuntimeLanguage(LanguageCode l)
    {
        var u = UserLanguages.FromCode(l);
        Ui.Post(() => LanguageSettingChanged?.Invoke(u));
    }

    private readonly object _sync = new();
    private readonly List<TurnView> _deferred = new();
    private readonly HashSet<string> _finishedWork = new(StringComparer.Ordinal);
    private readonly WorkLanguageBook _book;
    private int _submitting;

    public RuntimeConversationPort(RuntimeHost host, IUiDispatcher ui, WorkLanguageBook? book = null) : base(host, ui) { _book = book ?? new WorkLanguageBook(); Start(); }

    /// <summary>The language each work item was asked for in; share it with the work list so rows and notices speak the same language.</summary>
    public WorkLanguageBook WorkLanguages => _book;

    public event Action<ConversationTurn>? TurnArrived;

    protected override void Subscribe(IVaaniRuntime rt)
    {
        rt.TurnCompleted += OnTurnCompleted; rt.WorkChanged += OnWorkChanged;
        if (rt is VaaniRuntime k) k.LanguageSettingChanged += OnRuntimeLanguage;
    }
    protected override void Unsubscribe(IVaaniRuntime rt)
    {
        rt.TurnCompleted -= OnTurnCompleted; rt.WorkChanged -= OnWorkChanged;
        if (rt is VaaniRuntime k) k.LanguageSettingChanged -= OnRuntimeLanguage;
    }

    public async Task<PortResult<IReadOnlyList<ConversationTurn>>> SendAsync(SendRequest request, CancellationToken ct)
    {
        if (NotReady<IReadOnlyList<ConversationTurn>>() is { } nr) return nr;
        var rt = Host.Runtime!;
        lock (_sync) _submitting++;
        TurnView? view = null;
        try
        {
            view = await rt.SubmitTextAsync(request.Text, ct, ToOverride(request.LanguageOverride)).ConfigureAwait(false);
            NoteWork(view);
            return PortResult<IReadOnlyList<ConversationTurn>>.Ok(MapTurns(view));
        }
        catch (OperationCanceledException)
        {
            return new PortResult<IReadOnlyList<ConversationTurn>>(false, "Stopped before an answer.", default);
        }
        catch (Exception ex)
        {
            return new PortResult<IReadOnlyList<ConversationTurn>>(false, "Vaani could not run this request - " + RuntimeText.Describe(ex), default);
        }
        finally
        {
            List<TurnView> flush = new();
            lock (_sync)
            {
                _submitting--;
                if (view is not null) _deferred.RemoveAll(v => v.TurnId == view.TurnId);
                if (_submitting == 0) { flush.AddRange(_deferred); _deferred.Clear(); }
            }
            foreach (var v in flush) Emit(MapTurns(v));
        }
    }

    public Task<PortResult> UndoAsync(string undoToken, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("undo is not kept by the engine yet, so nothing can be taken back from here"));

    private void NoteWork(TurnView view) { if (view.Result.Work is { } w) _book.Note(w.Goal, view.Result.Language); }

    private void OnTurnCompleted(TurnView view)
    {
        NoteWork(view);
        lock (_sync)
        {
            // a typed request in flight owns its own answer (returned by SendAsync); anything else is shown as it arrives
            if (_submitting > 0) { _deferred.Add(view); return; }
        }
        Emit(MapTurns(view));
    }

    private void OnWorkChanged(WorkItemView w)
    {
        if (w.State is not (WorkItemState.Done or WorkItemState.Failed or WorkItemState.Cancelled)) return;
        lock (_sync) { if (!_finishedWork.Add(w.Id)) return; }
        // EXD-01 / EXD-03: the ending is said in the language the work was asked for in (engine reasons stay as detail after the sentence)
        var lang = _book.Resolve(w);
        var text = w.State switch
        {
            WorkItemState.Done => string.IsNullOrWhiteSpace(w.Result) ? WorkSentences.Finished(lang, w.Title) : w.Result!,
            WorkItemState.Failed => WorkSentences.Failed(lang, w.Title, w.Result),
            _ => WorkSentences.Stopped(lang, w.Title),
        };
        Emit(new[] { new ConversationTurn(PortTurnKind.Work, text, null, false, null, w.Id, DateTimeOffset.Now) });
    }

    private void Emit(IReadOnlyList<ConversationTurn> turns)
    {
        foreach (var t in turns) { var turn = t; Ui.Post(() => TurnArrived?.Invoke(turn)); }
    }

    /// <summary>One runtime turn as shell turns (public for tests). An empty answer with no error yields no turn.</summary>
    public static IReadOnlyList<ConversationTurn> MapTurns(TurnView view)
    {
        var r = view.Result;
        var text = view.SpokenReply;
        if (string.IsNullOrWhiteSpace(text)) text = r.ReplyText;
        if (view.NeedsConfirmation && view.Confirm is { } c && !string.IsNullOrWhiteSpace(c.PlainQuestion)
            && (text is null || !text.Contains(c.PlainQuestion, StringComparison.Ordinal)))
            text = Join(text, c.PlainQuestion);
        if (!string.IsNullOrWhiteSpace(view.ActFailure))
        {
            // ExecutionOutcome.Fail sets spoken reply and failure to the same sentence: show it once
            var f = view.ActFailure.Trim();
            var t = text?.Trim() ?? "";
            if (t.Contains(f, StringComparison.Ordinal)) { /* already said */ }
            else if (f.Contains(t, StringComparison.Ordinal) && t.Length > 0) text = f;
            else text = Join(text, f);
        }
        if (string.IsNullOrWhiteSpace(text)) text = RuntimeText.PlannerError(r.Error);
        if (string.IsNullOrWhiteSpace(text)) return Array.Empty<ConversationTurn>();
        var kind = r.Kind switch
        {
            BrainTurnKind.Act => PortTurnKind.Act,
            BrainTurnKind.Work => PortTurnKind.Work,
            BrainTurnKind.Remember => PortTurnKind.Remember,
            _ => PortTurnKind.Reply,
        };
        return new[]
        {
            new ConversationTurn(kind, text!, r.Why, false, null, null, view.At) { Language = MapLanguage(r.Language), BrainUnavailable = view.BrainUnavailable },
        };
    }

    /// <summary>The person's language (chip = setting) as the runtime's turn language. Always concrete: there is no "Auto" any more
    /// (owner decision 2026-12-13), so the runtime never guesses the reply language from the text.</summary>
    public static LanguageCode? ToOverride(UserLanguage l) => UserLanguages.ToCode(l);

    public static UserLanguage? MapLanguage(LanguageCode l) => l switch
    {
        LanguageCode.English => UserLanguage.English,
        LanguageCode.Hindi => UserLanguage.Hindi,
        LanguageCode.Hinglish => UserLanguage.Hinglish,
        _ => null,
    };

    private static string Join(string? a, string? b) =>
        string.IsNullOrWhiteSpace(a) ? (b ?? "") : string.IsNullOrWhiteSpace(b) ? a! : a!.TrimEnd() + " " + b.Trim();
}
