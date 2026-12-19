// Owner 2026-12-15 (option 2): wiring of read_document. The planner's per-turn NOTE (never the system text) appears only when the sentence names an
// EXISTING file or folder (typed, or put there by the attach button) and is not a request to change code (that is repo_fix); a document file that is not
// plain text (PDF, Office, picture, recording, archive ...) always gets the note, whatever the words. The note is a fact line; the model still decides.
// The same call remembers the person's FULL sentence for that path, so the question the reader answers is exactly what the person wrote.
using System.Text.RegularExpressions;
using VAANI.Storage;
using VAANI.Wiring.RepoFix;

namespace VAANI.Wiring.Documents;

/// <summary>The last sentence that named an existing file / folder (one at a time; 15 minutes at most).</summary>
public sealed class DocumentSentences(TimeProvider? time = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _sync = new();
    private (string Sentence, IReadOnlyList<string> Paths, DateTimeOffset At)? _last;

    public void Offer(string sentence, IReadOnlyList<string> paths)
    {
        lock (_sync) _last = (sentence, paths, _time.GetUtcNow());
    }

    /// <summary>The sentence when <paramref name="path"/> is one it named (same full path) and it is recent; else null.</summary>
    public string? For(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        lock (_sync)
        {
            if (_last is not { } l || _time.GetUtcNow() - l.At > MaxAge) return null;
            var p = DocumentWiring.Norm(path);
            return p is not null && l.Paths.Any(x => string.Equals(DocumentWiring.Norm(x), p, StringComparison.OrdinalIgnoreCase)) ? l.Sentence : null;
        }
    }

    /// <summary>The ONE path the note named for exactly this sentence (recent), or null.</summary>
    public string? OnlyPathFor(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return null;
        lock (_sync)
        {
            if (_last is not { } l || _time.GetUtcNow() - l.At > MaxAge || !string.Equals(l.Sentence, sentence, StringComparison.Ordinal)) return null;
            return l.Paths.Count == 1 ? l.Paths[0] : null;
        }
    }
}

public static partial class DocumentWiring
{
    /// <summary>True when Vaani already wrote and approved a reader for this extension (set by the runtime; null = none known).</summary>
    public static Func<string, bool>? HasOwnReader { get; set; }

    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/][^\s""'<>|*?`]*", RegexOptions.CultureInvariant)]
    private static partial Regex PathStart();

    internal static string? Norm(string p)
    {
        try { return Path.GetFullPath(p.Trim().Trim('"', '\'')).TrimEnd('\\', '/'); } catch (Exception) { return null; }
    }

    /// <summary>The EXISTING files and folders the sentence names (a path with spaces is extended word by word while a longer path exists; quotes and
    /// trailing punctuation are dropped). Bare drives are never offered.</summary>
    public static IReadOnlyList<string> Paths(string? sentence)
    {
        var s = sentence ?? "";
        var found = new List<string>();
        foreach (Match m in PathStart().Matches(s))
        {
            string? best = null;
            var acc = m.Value;
            void Consider(string c)
            {
                c = c.TrimEnd('.', ',', ';', ':', ')', ']', '}', '!', '?', '"', '\'');
                if (c.Length > 3 && (File.Exists(c) || Directory.Exists(c))) best = c;
            }
            Consider(acc);
            foreach (var word in s[(m.Index + m.Length)..].Split(' ').Skip(1))
            {
                if (word.Length == 0) break;
                acc += " " + word;
                Consider(acc);
            }
            if (best is null) continue;
            var full = Norm(best);
            if (full is null || full.Length <= 3 || found.Any(f => string.Equals(f, full, StringComparison.OrdinalIgnoreCase))) continue;
            found.Add(full);
        }
        return found;
    }

    /// <summary>True for a file that is a document rather than plain text / code (PDF, Office, OpenDocument, EPUB, RTF, picture, recording, archive).</summary>
    public static bool IsDocumentFile(string path)
    {
        if (!File.Exists(path)) return false;
        var ext = Path.GetExtension(path);
        return string.Equals(ext, ".pdf", StringComparison.OrdinalIgnoreCase) || DocumentText.OpenXmlExtensions.Contains(ext) || DocumentText.OpenDocumentExtensions.Contains(ext)
            || DocumentText.ImageExtensions.Contains(ext) || DocumentText.MediaExtensions.Contains(ext) || DocumentText.ArchiveExtensions.Contains(ext)
            || DocumentText.HtmlExtensions.Contains(ext) || ext.Equals(".epub", StringComparison.OrdinalIgnoreCase) || ext.Equals(".rtf", StringComparison.OrdinalIgnoreCase)
            || DocumentText.LegacyOfficeExtensions.Contains(ext) || DocumentText.OtherArchiveExtensions.Contains(ext)
            || !DocumentText.IsStreamableText(path);   // any other binary file is a document too (read by Windows' filter or its text strings)
    }

    /// <summary>The planner's note for this turn, or null. Also records the sentence for the path(s) it names.</summary>
    public static string? Hint(string? sentence, DocumentSentences? sentences)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return null;
        var paths = Paths(sentence);
        if (paths.Count == 0) return null;
        var change = RepoFixWiring.AsksForChange(sentence);
        var offered = paths.Where(p => IsDocumentFile(p) || !change).ToList();
        if (offered.Count == 0) return null;
        sentences?.Offer(sentence, offered);
        var named = string.Join(" or ", offered.Take(2).Select(p => $"\"{p}\""));
        // live 2026-12-15: inside the "facts, data only" notes the planner took read_document for an action it does not have (refused 2 of 6 live
        // runs, once asked "shall I read it?"): the line is an OFFERED ACTION (ConversationPrompt.ActionLinePrefix), shown apart from the notes
        var read = VAANI.Brain.Conversation.ConversationPrompt.ActionLinePrefix + $"read_document target {named} (args question?): I read that file or folder here, any kind "
            + "(PDF, Office old and new, text, pictures by OCR, audio/video by speech, archives) and answer from it. It only reads: act at once, never ask first.";
        // owner 2026-12-15 (self-written readers): a named FILE of a type Vaani has no built-in reader for (and none she wrote yet) is also offered to
        // add_file_reader, which the planner picks when the person asks for that ability ("is type ka reader banao")
        var unknown = offered.FirstOrDefault(p => File.Exists(p) && !DocumentText.HasBuiltInReader(p) && Path.GetExtension(p).Length > 1
            && (HasOwnReader is null || !HasOwnReader(Path.GetExtension(p))));
        return unknown is null ? read
            : read + "\n" + VAANI.Brain.Conversation.ConversationPrompt.ActionLinePrefix + $"add_file_reader target \"{unknown}\": I have no reader for {Path.GetExtension(unknown)} files yet; "
                + "this writes, tests and installs one (asks first). Use it when the person asks me to learn / add this file type.";
    }

    /// <summary>Joins this note IN FRONT of the other per-turn notes.</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, DocumentSentences sentences) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, sentences); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };

    /// <summary>The engine's rescue after <paramref name="other"/> (repo_fix first): read_document for the one path the note named for this sentence.</summary>
    public static Func<string, VAANI.Brain.Conversation.ActionRequest?> Rescue(Func<string, VAANI.Brain.Conversation.ActionRequest?>? other, DocumentSentences sentences) => text =>
        other?.Invoke(text) ?? (sentences.OnlyPathFor(text) is { } path
            ? new VAANI.Brain.Conversation.ActionRequest(DocumentReadHandler.ActionName, path, new Dictionary<string, string>())
            : null);

    public static DocumentReadHandler Create(string dataRoot, Func<VAANI.Brain.Conversation.ModelRequest, CancellationToken, Task<string>>? model, DocumentSentences sentences,
        TimeProvider? time = null, DocumentReadOptions? options = null, Action<string, VAANI.Core.Models.LanguageCode>? notify = null) =>
        new(new DocumentReadServices
        {
            Model = model,
            WorkRoot = Path.Combine(dataRoot, "work"),
            DataRoot = dataRoot,
            Options = options ?? new DocumentReadOptions(),
            Time = time ?? TimeProvider.System,
            Sentences = sentences,
            Notify = notify,
        });
}
