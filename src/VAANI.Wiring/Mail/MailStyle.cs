// Owner 2026-12-16 ("give skill to Vaani, professional way to write the mail"): the built-in mail-writing skill.
//  1. Guide  = the writing rules the planner model sees on every mail sentence (MailWiring.Hint), so the body it writes is professional.
//  2. Polish = a deterministic finish over the model's body BEFORE the card is built: it only adds STRUCTURE (greeting, closing, signature, subject,
//     one attachment line, tidy blank lines). It never rewrites, adds facts, dates, numbers or promises. The person always sees the exact result on the card.
using System.Text.RegularExpressions;
using VAANI.Core.Models;

namespace VAANI.Wiring.Mail;

public static partial class MailStyle
{
    /// <summary>Added to the mail offer so the model writes the mail body like a careful professional.</summary>
    public const string Guide =
        "Mail writing: subject 4-8 words naming the purpose. Body: greeting with first name (\"Hello Rahul,\"; formal \"Dear Mr. Sharma,\"), one line of purpose, 1-3 short paragraphs, "
        + "the ask, close \"Regards,\" + name. Sender TO reader (\"tumhara\" = your); no filler. Person's language and tone. Say ONLY what the person said: no added reasons, promises, "
        + "follow-ups or dates; mention an attachment only if attached.";

    [GeneratedRegex(@"^\s*(dear|hello|hi|hey|namaste|namaskar|good\s+(morning|afternoon|evening)|respected|नमस्ते|प्रिय|आदरणीय)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Greeting();

    [GeneratedRegex(@"(regards|thanks|thank you|sincerely|best wishes|warm regards|best|cheers|dhanyavad|dhanyawad|shukriya|सादर|धन्यवाद|शुक्रिया)\W*\s*(\r?\n[^\r\n]{0,60}){0,2}\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Closing();

    [GeneratedRegex(@"attach|enclos|screenshot|sath mein|saath mein|साथ में|संलग्न|अटैच", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex MentionsAttachment();

    [GeneratedRegex(@"(\r?\n){3,}")]
    private static partial Regex ManyBlankLines();

    /// <summary>Subject + body finished for sending. Empty body stays empty (a deliberate subject-only mail is not padded).</summary>
    public static (string Subject, string Body) Polish(string subject, string body, LanguageCode lang, string? recipientName, string? senderName, IReadOnlyList<string> attachmentNames)
    {
        subject = Regex.Replace(subject ?? "", @"\s+", " ").Trim();
        body = (body ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (body.Length == 0) return (subject, body);

        body = ManyBlankLines().Replace(body, "\n\n").Replace("\n", "\r\n");
        var hi = lang == LanguageCode.Hindi;

        if (!Greeting().IsMatch(body))
        {
            var first = FirstName(recipientName);
            body = (first is null ? (hi ? "नमस्ते," : "Hello,") : (hi ? $"नमस्ते {first}," : $"Hello {first},")) + "\r\n\r\n" + body;
        }

        if (attachmentNames.Count > 0 && !MentionsAttachment().IsMatch(body) && !Closing().IsMatch(body))
        {
            var names = string.Join(", ", attachmentNames);
            body += "\r\n\r\n" + (hi ? $"संलग्न: {names}।" : lang == LanguageCode.English ? $"Please find attached: {names}." : $"Attached: {names}.");
        }

        if (!Closing().IsMatch(body))
        {
            var name = SignatureName(senderName);
            var word = hi ? "सादर," : "Regards,";
            var lines = body.Split("\r\n");
            if (name is not null && lines.Length > 2 && string.Equals(lines[^1].Trim().TrimEnd(',', '.'), name, StringComparison.OrdinalIgnoreCase))
                body = string.Join("\r\n", lines[..^1]).TrimEnd() + "\r\n\r\n" + word + "\r\n" + name;   // the model signed with the name only: add the closing word above it
            else body += "\r\n\r\n" + word + (name is null ? "" : "\r\n" + name);
        }

        if (subject.Length == 0) subject = SubjectFrom(body);
        else subject = TidySubject(subject);
        return (subject, body);
    }

    /// <summary>First name of a resolved contact ("Rahul Sharma" -> "Rahul"); null for an address or nothing.</summary>
    public static string? FirstName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Contains('@')) return null;
        var w = Regex.Replace(name, @"\(.*?\)", "").Trim().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return w.Length == 0 ? null : w[0];
    }

    /// <summary>The sender's name for the signature: the Outlook display name without "(Work)" notes; null when it is only an address.</summary>
    public static string? SignatureName(string? displayName)
    {
        if (string.IsNullOrWhiteSpace(displayName) || displayName.Contains('@')) return null;
        var n = Regex.Replace(displayName, @"\(.*?\)", "").Trim();
        return n.Length == 0 ? null : n;
    }

    private static string TidySubject(string s)
    {
        s = s.TrimEnd('.', ' ');
        // all-caps shouting -> sentence case (only when there are letters and no lowercase at all)
        if (s.Any(char.IsLetter) && !s.Any(char.IsLower) && s.Length > 3) s = char.ToUpperInvariant(s[0]) + s[1..].ToLowerInvariant();
        return s;
    }

    /// <summary>A purpose line from the body's first real sentence (after the greeting), at most 8 words.</summary>
    public static string SubjectFrom(string body)
    {
        foreach (var raw in body.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length < 8 || Greeting().IsMatch(line) && line.Length < 40 && line.EndsWith(',')) continue;
            var sentence = Regex.Split(line, @"(?<=[.!?।])\s")[0].Trim().TrimEnd('.', '!', '?', '।', ',');
            var words = sentence.Split(' ', StringSplitOptions.RemoveEmptyEntries).Take(8).ToArray();
            if (words.Length == 0) continue;
            var s = string.Join(' ', words);
            return char.ToUpperInvariant(s[0]) + s[1..];
        }
        return "Message";
    }
}
