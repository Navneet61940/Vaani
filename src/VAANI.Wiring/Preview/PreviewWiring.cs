// Owner 2026-12-15 (Live Preview by voice): the planner sees preview_show / preview_hide only as OFFERED actions of a turn
// (ConversationPrompt.ActionLinePrefix): when the sentence is about the preview / live view, or - while the preview window is open - asks to make
// "this page / window" bigger or to close it ("is page ko bada karo", "isko band karo"). The gate only decides whether the offer is shown; the model
// decides. Voice turns use the same engine, so the same lines reach a spoken "preview dikhao".
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;

namespace VAANI.Wiring.Preview;

public static partial class PreviewWiring
{
    [GeneratedRegex(@"\b(preview|previews|live\s*(view|ui|page)|prevew|priview|privew)\b|प्रीव्यू|प्रिव्यू|पूर्वावलोकन", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PreviewWords();

    [GeneratedRegex(@"\b(bada|badi|bade|bara|bari|enlarge|bigger|larger|maximi[sz]e|full\s*screen|zoom)\b|बड़ा|बड़ी|बड़े", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LargeWords();

    [GeneratedRegex(@"\b(band|bandh|close|hide|hata\w*|chhupa\w*|chupa\w*)\b|बंद|हटा|छुपा", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CloseWords();

    [GeneratedRegex(@"\b(page|window|is\w*|ise|isko|usko|ye|yeh|this|it|view|screen)\b|पेज|विंडो|इस", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ThisWords();

    public const string ShowLine = "preview_show (target?: project folder / page or local dev-server URL the person named; args size?: large): opens my Live Preview "
        + "window beside the person without taking the focus (the edited file + the page, reloaded after each edit). Act at once. Give size large ONLY when the person "
        + "asks to make it bigger (\"bada karo\").";

    /// <summary>True when the sentence asks for a bigger window ("bada karo", "enlarge", "full screen").</summary>
    public static bool AsksLarge(string? sentence) => !string.IsNullOrEmpty(sentence) && LargeWords().IsMatch(sentence);

    public const string HideLine = "preview_hide: closes my Live Preview window. Act at once.";

    /// <summary>The offered lines for this sentence, or null.</summary>
    public static string? Hint(string? sentence, LivePreviewHub? hub)
    {
        if (string.IsNullOrWhiteSpace(sentence) || hub is null || !hub.Window.Attached) return null;
        var about = PreviewWords().IsMatch(sentence);
        var open = hub.Window.Shown;
        var lines = new List<string>();
        var close = CloseWords().IsMatch(sentence);
        if (about || (open && LargeWords().IsMatch(sentence) && ThisWords().IsMatch(sentence)))
            lines.Add(ConversationPrompt.ActionLinePrefix + ShowLine);
        if ((about && close) || (open && close && ThisWords().IsMatch(sentence)))
            lines.Add(ConversationPrompt.ActionLinePrefix + HideLine);
        if (lines.Count == 0) return null;
        hub.LastAsk = sentence;   // the handler checks the person's own words before it enlarges (live: a plain "preview dikhao" came with size large)
        if (hub.Current is { Running: true } s) lines.Add($"A code task on \"{s.Title}\" is running now; the preview follows it.");
        return string.Join("\n", lines);
    }

    /// <summary>Joins these lines IN FRONT of the other per-turn notes.</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, LivePreviewHub hub) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, hub); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };
}
