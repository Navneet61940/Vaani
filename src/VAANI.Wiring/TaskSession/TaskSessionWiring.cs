// Owner 2026-12-16 (Skydive S1): the per-turn offer of session_start / session_stop (contextual catalogue entries). The words only decide whether an offer is SHOWN.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Wiring.Actions;

namespace VAANI.Wiring.TaskSessions;

public static partial class TaskSessionWiring
{
    [GeneratedRegex(@"\b(session|task\s*mode|without\s*asking|don'?t\s*ask|stop\s*asking|stop\s*the\s*session|for\s*the\s*next\s*\d+\s*min\w*|next\s*\d+\s*min\w*|bina\s*pooch\w*|bina\s*puch\w*|mat\s*pooch\w*|mat\s*puch\w*|baar\s*baar|har\s*baar|band\s*karo)\b|सेशन|बिना\s*पूछे|मत\s*पूछो|बार\s*बार|अगले\s*\d+\s*मिनट", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SessionWords();

    public static string? Hint(string? sentence, TaskSession session)
    {
        if (!SessionWords().IsMatch(sentence ?? "")) return null;
        var cur = session.Current();
        var lines = new List<string>
        {
            ConversationPrompt.ActionLinePrefix + "session_start (minutes? 1-60, default 10): the person allows me to do window and screen work (arrange, list, undo, scroll) for a while without asking each step; "
                + "I still ask for everything else. Only when they ask for exactly that.",
        };
        if (cur is not null)
            lines.Add(ConversationPrompt.ActionLinePrefix + $"session_stop: ends the running session (it runs until {cur.EndsAt:HH:mm}, {cur.ActsUsed} of {cur.MaxActs} steps used).");
        return string.Join("\n", lines);
    }

    public static Func<string, string?> WithHint(Func<string, string?>? other, TaskSession session) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, session); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var all = string.Join("\n", new[] { theirs, mine }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return all.Length == 0 ? null : all;
    };
}
