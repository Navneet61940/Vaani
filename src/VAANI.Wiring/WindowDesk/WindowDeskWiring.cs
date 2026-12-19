// Owner 2026-12-15 (Window Desk + Work Trail): the per-turn offer of the five actions (they are CONTEXTUAL catalogue entries, so the planner's system text does
// not grow). The words below only decide whether an offer is SHOWN; the model decides whether to act, and the handlers refuse what is not valid. The offers
// include the trail's real state, so "undo that" with nothing to undo is answered honestly instead of acted on.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;

namespace VAANI.Wiring.WindowDesk;

public static partial class WindowDeskWiring
{
    // gates for SHOWING an offer only: English / Hinglish Roman / Hindi
    [GeneratedRegex(@"\b(windows?|screens?|monitors?|side\s*by\s*side|grid|tile|tiled|arrange|align\w*|maximi[sz]e|minimi[sz]e|snap|pop\s*-?ups?|dialogs?|cascade|baju|bagal|agal|khidki|khidkiyan|laga\s*do|rakho)\b|विंडो|स्क्रीन|मॉनिटर|अगल|बगल|खिड़की", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex WindowWords();

    [GeneratedRegex(@"\b(undo|redo|go\s*back|back\s*track|backtrack|forward|go\s*forward|revert|pehle\s*jais\w*|wapas|vapas|phir\s*se|dobara|aage|peeche|pichhe|pichla|pichhla)\b|वापस|पीछे|आगे|दोबारा|पहले\s*जैसा", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TrailWords();

    private static string Q(string s) => "\"" + s.Replace("\"", "'") + "\"";

    /// <summary>The offered lines of this turn (null = none).</summary>
    public static string? Hint(string? sentence, WorkTrail trail)
    {
        var s = sentence ?? "";
        var view = trail.View(1);
        var lines = new List<string>();
        var windows = WindowWords().IsMatch(s);
        var trailWords = TrailWords().IsMatch(s);
        if (windows || trailWords)
        {
            lines.Add(ConversationPrompt.ActionLinePrefix + "window_arrange target left_right|top_bottom|grid|cascade|left|right|top|bottom|center|maximize|minimize|restore|focus "
                + "(windows? the app or title words the person named, comma separated; count? monitor?): I place the person's windows on the screen, nothing is closed or typed, work_back undoes it.");
            lines.Add(ConversationPrompt.ActionLinePrefix + "window_list (target? popups): I list the open windows or pop-ups; work_trail: I tell what I did with the windows.");
        }
        if (trailWords || (windows && view.Total > 0))
            lines.Add(ConversationPrompt.ActionLinePrefix + $"work_back / work_forward (times? 1-10): I undo / redo my last window changes. Work trail now: {view.Total} step(s), can_back {Q(view.CanBack ? "yes" : "no")}, can_forward {Q(view.CanForward ? "yes" : "no")}"
                + (view.CanBack || view.CanForward ? "." : "; with nothing to go back / forward to, tell the person so instead of acting."));
        return lines.Count == 0 ? null : string.Join("\n", lines);
    }

    /// <summary>Joins this offer with the other per-turn notes.</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, WorkTrail trail) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, trail); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var all = string.Join("\n", new[] { theirs, mine }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return all.Length == 0 ? null : all;
    };

    /// <summary>The marker step for an app Vaani opened: kept in the story, never undone (Vaani does not close apps: unsaved work).</summary>
    public static TrailStep AppOpenedStep(WorkTrail trail, string appName) =>
        new(trail.NewId(), trail.Now, "open_app", "opened " + (appName.Length > 60 ? appName[..60] : appName), Array.Empty<TrailWindow>(), Reversible: false);
}
