// Owner 2026-12-15 (mail + screenshot): wiring. The planner sees screenshot_save / send_email / compose_email only as OFFERED actions for a turn whose
// sentence is about a screenshot or a mail (ConversationPrompt.ActionLinePrefix lines, never the system text, which is at its budget). The gate only
// decides whether the offer is shown; the model decides what to do. Typed and spoken turns use the same engine, so this works by voice too.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Native.Screen;

namespace VAANI.Wiring.Mail;

public static partial class MailWiring
{
    [GeneratedRegex(@"\b(screen\s*-?\s*shots?|screenshots?|snapshot|screen\s*grab|print\s*screen|screen\s*capture|screen\s+(?:ki|ka|ke|of\s+the)?\s*(?:photo|tasveer|tasvir|picture|pic|image))\b|स्क्रीनशॉट|स्क्रीन\s*शॉट|स्क्रीन\s+की\s+(?:फोटो|फ़ोटो|तस्वीर)",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ShotWords();

    [GeneratedRegex(@"\b(e-?mails?|mails?|outlook|inbox|drafts?)\b|ईमेल|ई-मेल|मेल(?!ा)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MailWords();

    public const string ShotLine = "screenshot_save target screen|window|<a window's title or program> (args then?: send_email|compose_email; to?; subject?; body?): "
        + "I save a PNG screenshot in my work folder and say its path (\"iska / this\" = window). With then, it goes into that mail, which is asked first. Act at once.";

    public const string SendLine = "send_email target <addresses or contact names, comma-separated> (args subject?; body? = the mail text you write from the person's words; "
        + "cc?; attach? = full file paths split by ; or \"screenshot\" = my last one): sends via Outlook; ALWAYS shows the exact mail and asks first.";

    public const string ComposeLine = "compose_email (target and args as send_email): makes an Outlook draft and opens it for the person; sends nothing.";

    /// <summary>The offered-action lines for this sentence, or null.</summary>
    public static string? Hint(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return null;
        var shot = ShotWords().IsMatch(sentence);
        var mail = MailWords().IsMatch(sentence);
        if (!shot && !mail) return null;
        var lines = new List<string>();
        if (shot) lines.Add(ConversationPrompt.ActionLinePrefix + ShotLine);
        if (mail)
        {
            lines.Add(ConversationPrompt.ActionLinePrefix + SendLine);
            lines.Add(ConversationPrompt.ActionLinePrefix + ComposeLine);
            lines.Add(MailStyle.Guide);
        }
        return string.Join("\n", lines);
    }

    /// <summary>Joins this offer IN FRONT of the other per-turn notes (the offered actions share one budget; a mail sentence needs these first).</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };

    /// <summary>The three handlers over one set of services (the real Outlook port and the Windows screenshot source by default).</summary>
    public static (ScreenshotSaveHandler Shot, ComposeEmailHandler Compose, SendEmailHandler Send, MailServices Services) Create(string dataRoot,
        IMailPort? port = null, IScreenshotSource? screens = null, TimeProvider? time = null)
    {
        var s = new MailServices
        {
            Port = port ?? new OutlookMailPort(),
            Screens = screens ?? new WindowsScreenshotSource(),
            DataRoot = dataRoot,
            Time = time ?? TimeProvider.System,
        };
        return (new ScreenshotSaveHandler(s), new ComposeEmailHandler(s), new SendEmailHandler(s), s);
    }
}
