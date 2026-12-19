using System;
using System.Linq;
using VAANI.Shell.Ports;

namespace VAANI.Shell.ViewModels;

public enum TurnKind { Reply, Act, Work, Remember }

public sealed class TurnViewModel : ObservableBase
{
    private bool _canUndo;
    private readonly Action<TurnViewModel>? _undo;

    public TurnViewModel(TurnKind kind, string text, string? why, bool canUndo, DateTimeOffset at,
        bool isUser = false, string? undoToken = null, string? workJobId = null, Action<TurnViewModel>? undo = null, bool isSystemNote = false)
    {
        Kind = kind; Text = text ?? ""; Why = string.IsNullOrWhiteSpace(why) ? null : why;
        _canUndo = canUndo && undo is not null; TimeText = at.ToLocalTime().ToString("HH:mm");
        IsUser = isUser; IsSystemNote = isSystemNote; UndoToken = undoToken; WorkJobId = workJobId; _undo = undo;
        UndoCommand = new RelayCommand(() => _undo?.Invoke(this), () => _canUndo);
        CopyCommand = new RelayCommand(Copy);
    }

    // ---- FX 2026-12-14 (E5): long deliverables and markdown are shown in full, rendered, with a copy action ----

    /// <summary>Vaani's reply / work result has markdown (headings, lists, code, bold): rendered by MarkdownView instead of the plain text box.</summary>
    public bool IsMarkdown => !IsUser && !IsSystemNote && VAANI.Shell.Theme.MarkdownLite.HasMarkdown(Text);
    public bool IsPlainReply => !IsMarkdown;

    /// <summary>A work turn with a real body (a deliverable, several lines or longer than one line): shown in full below the one-line header.</summary>
    public bool IsLongBody => Kind == TurnKind.Work && (Text.Contains('\n') || Text.Length > 140);
    public bool IsShortWork => Kind == TurnKind.Work && !IsLongBody;

    /// <summary>The one-line header of a long work turn: its first non-empty line without markdown markers, at most 120 characters (whole words).</summary>
    public string Headline => VAANI.Shell.Theme.MarkdownLite.Headline(Text);

    private string _copied = "";
    public string CopiedText { get => _copied; private set => Set(ref _copied, value); }
    public RelayCommand CopyCommand { get; }

    /// <summary>Puts the whole text on the clipboard (the full deliverable, markdown as written).</summary>
    public void Copy()
    {
        try { System.Windows.Clipboard.SetText(Text); CopiedText = VAANI.Shell.Theme.UiText.Get("turn.copied"); }
        catch (Exception) { CopiedText = VAANI.Shell.Theme.UiText.Get("turn.copy.failed"); }
    }

    public TurnKind Kind { get; }
    public string Text { get; }
    public string? Why { get; }
    public bool HasWhy => Why is not null;
    public string TimeText { get; }
    /// <summary>True for what the person said or typed (rendered right-aligned by the view).</summary>
    public bool IsUser { get; }
    /// <summary>True for a note the app itself adds (for example a voice problem): neither the person's words nor an answer; render it neutral, centred or muted.</summary>
    public bool IsSystemNote { get; }
    public string? UndoToken { get; }
    public string? WorkJobId { get; }
    public bool CanUndo { get => _canUndo; internal set { if (Set(ref _canUndo, value)) UndoCommand.RaiseCanExecuteChanged(); } }
    public RelayCommand UndoCommand { get; }

    // ---- buttons of a system note (the "why no brain answered" note, the brain question): empty for every other turn ----
    private string _noteStatus = "";
    /// <summary>The buttons of this note (for example [Turn on] [Not now]). Cleared when the note is answered.</summary>
    public System.Collections.ObjectModel.ObservableCollection<NoteActionViewModel> NoteActions { get; } = new();
    public bool HasNoteActions => NoteActions.Count > 0;
    /// <summary>What happened after a button was pressed ("Turned on.", the connection check summary ...). Empty until then.</summary>
    public string NoteStatus { get => _noteStatus; set => Set(ref _noteStatus, value ?? ""); }
    /// <summary>The reason code this note explains ("hosting_brain_off" ...); null for other turns. Metadata only.</summary>
    public string? NoteReasonCode { get; init; }

    private TurnViewModel? _attachedNote;
    /// <summary>The "why no brain answered" note shown directly under THIS (degraded) line, in the system-note style. It belongs to the turn, so the
    /// turn list, the last shown line and the stage subtitle stay the degraded line itself. Null for every other turn.</summary>
    public TurnViewModel? AttachedNote { get => _attachedNote; set { if (Set(ref _attachedNote, value)) Raise(nameof(HasAttachedNote)); } }
    public bool HasAttachedNote => _attachedNote is not null;

    /// <summary>Replaces the note's buttons (an empty list hides them).</summary>
    public void SetNoteActions(params NoteActionViewModel[] actions)
    {
        NoteActions.Clear();
        foreach (var a in actions) NoteActions.Add(a);
        Raise(nameof(HasNoteActions));
    }

    internal static TurnKind Map(PortTurnKind k) => k switch
    {
        PortTurnKind.Act => TurnKind.Act,
        PortTurnKind.Work => TurnKind.Work,
        PortTurnKind.Remember => TurnKind.Remember,
        _ => TurnKind.Reply,
    };
}
