using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Wiring.LiveMode;

/// <summary>ONE step the live model proposes. Do = click_named | click_item | type | hotkey | scroll | open_app | say | done | need_help | stop | end_live | confirm_yes | confirm_no.</summary>
public sealed record LiveStep(string Do, string? Name = null, string? Item = null, string? Text = null, string? Chord = null, string? App = null, string? Say = null, string? Direction = null)
{
    public static readonly IReadOnlySet<string> ActDos = new HashSet<string>(StringComparer.Ordinal) { "click_named", "click_item", "type", "hotkey", "scroll", "open_app", "open_url", "focus_window" };
    public bool IsAct => ActDos.Contains(Do);
    public string Label => Do switch
    {
        "click_named" => $"click \"{Name}\"", "click_item" => $"click {Item}", "type" => $"type \"{Cut(Text)}\"", "hotkey" => $"press {Chord}",
        "scroll" => $"scroll {Direction}", "open_app" => $"open {App}", "open_url" => $"open {Cut(Text)}", "focus_window" => $"go to {App}", _ => Do,
    };
    private static string Cut(string? s) => (s ?? "").Length <= 30 ? s ?? "" : s![..30] + "...";
}

public sealed record LiveActResult(bool Ok, string Detail, bool Fatal = false);

/// <summary>Runs ONE step on the real screen (production: ScreenActionService with the live consent; tests: a fake).</summary>
public interface ILiveActor
{
    Task<LiveActResult> ActAsync(LiveStep step, ScreenContext? seen, CancellationToken ct);
}

/// <summary>Says one short line out loud / on the caption (production: the voice output; tests: a list).</summary>
public interface ILiveSpeaker
{
    void Say(string text, LanguageCode language);

    /// <summary>A LONG answer (a whole document explained): shown in the chat (and spoken like a typed reply when that setting is on). The default just says it.</summary>
    void Post(string text, LanguageCode language) => Say(text, language);

    /// <summary>The notes card for the part being explained, drawn on the screen as an overlay (null = take it away). The default shows nothing.</summary>
    void ShowNotes(LiveNotes? notes) { }

    /// <summary>Quiet at once: what is being said stops (a new explanation, "stop", "go back"). The default does nothing.</summary>
    void Stop() { }
}

/// <summary>Owner QA 2026-12-18 ("explain more easily, like notes, draw on the screen like Skydive"): the easy notes of the part she explains.</summary>
public sealed record LiveNotes(string Title, IReadOnlyList<string> Points, string Easy, string Pages, LiveDiagram? Diagram = null);

/// <summary>The teacher's blackboard drawing: the steps / parts of a process in the order they follow each other (3 to 6 boxes joined by arrows) and ONE concrete example that goes through them. Only drawn when the pages describe a flow or parts. TotalNodes = how many boxes the finished drawing has (the board keeps that size while the boxes are drawn one by one).</summary>
public sealed record LiveDiagram(string Title, IReadOnlyList<string> Nodes, string Example = "", int TotalNodes = 0);

/// <summary>Where the mouse pointer is now (to see that the PERSON moved it between two steps).</summary>
public interface ILiveCursor
{
    (int X, int Y)? Position();
}
