// QA 2026-12-17 TC-TXT-08: list_folder is a CONTEXTUAL catalogue action (kept out of the planner's 9,000-char system text). This ONE offered-action line is added to the turn
// notes of every turn; the planner (a model) decides whether the sentence is about the files in a folder. No word list picks the action.
using VAANI.Brain.Conversation;

namespace VAANI.Wiring.Actions;

public static class ListFolderHint
{
    public const string Line = "list_folder target desktop|downloads|documents|pictures|music|videos (or a path inside them): I read out the NAMES of the files there, read only, act at once; "
        + "use it when the person asks what files / folders are in one of their folders (open_folder is only for opening the window).";

    public static Func<string, string?> With(Func<string, string?>? other) => text =>
    {
        string? theirs = null;
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var mine = ConversationPrompt.ActionLinePrefix + Line;
        return string.IsNullOrWhiteSpace(theirs) ? mine : theirs + "\n" + mine;
    };
}
