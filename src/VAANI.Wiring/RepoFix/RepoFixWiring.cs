// RF 2026-12-14: wiring of repo_fix. The planner's per-turn NOTE (never the system text: its 9,000-character budget does not grow) appears only when the
// sentence names a folder path AND asks for a change; it is a fact line ("this folder exists; repo_fix works IN it after the person's yes"), the model
// still decides. The same call remembers the person's FULL sentence for that folder (RepoFixSentences), so the task the loop works on is exactly what
// the person wrote (the planner sees at most 2,000 characters of it).
using System.Text.RegularExpressions;
using VAANI.Agents;
using VAANI.App.Composition;
using VAANI.Brain.Conversation;
using VAANI.Wiring.Persistence;

namespace VAANI.Wiring.RepoFix;

/// <summary>The last sentence that named a folder and asked for a change (one at a time; 15 minutes at most).</summary>
public sealed class RepoFixSentences(TimeProvider? time = null)
{
    public static readonly TimeSpan MaxAge = TimeSpan.FromMinutes(15);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _sync = new();
    private (string Sentence, IReadOnlyList<string> Folders, DateTimeOffset At)? _last;

    public void Offer(string sentence, IReadOnlyList<string> folders)
    {
        lock (_sync) _last = (sentence, folders, _time.GetUtcNow());
    }

    /// <summary>The sentence when <paramref name="folder"/> is one of the folders it named (same full path) and it is recent; else null.</summary>
    public string? For(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        lock (_sync)
        {
            if (_last is not { } l || _time.GetUtcNow() - l.At > MaxAge) return null;
            var f = Norm(folder);
            return f is not null && l.Folders.Any(x => string.Equals(Norm(x), f, StringComparison.OrdinalIgnoreCase)) ? l.Sentence : null;
        }
    }

    /// <summary>RF2: the ONE existing folder the note named for exactly this sentence (recent), or null (none, several, or another sentence).</summary>
    public string? OnlyFolderFor(string? sentence)
    {
        if (string.IsNullOrWhiteSpace(sentence)) return null;
        lock (_sync)
        {
            if (_last is not { } l || _time.GetUtcNow() - l.At > MaxAge || !string.Equals(l.Sentence, sentence, StringComparison.Ordinal)) return null;
            var existing = l.Folders.Where(Directory.Exists).ToList();
            return existing.Count == 1 ? existing[0] : null;
        }
    }

    private static string? Norm(string p)
    {
        try { return Path.GetFullPath(p.Trim().Trim('"', '\'')).TrimEnd('\\', '/'); } catch (Exception) { return null; }
    }
}

public static partial class RepoFixWiring
{
    // a Windows folder path: drive letter, colon, a separator, then anything up to a space / quote / bracket (spaces are handled by extending word by word)
    [GeneratedRegex(@"(?<![A-Za-z0-9])[A-Za-z]:[\\/][^\s""'<>|*?`]*", RegexOptions.CultureInvariant)]
    private static partial Regex PathStart();

    // a request to CHANGE something (English, Hinglish, Hindi). Only gates the planner's note; the model decides.
    [GeneratedRegex(@"\b(fix\w*|bug\w*|chang\w*|modif\w*|edit\w*|updat\w*|add|adding|implement\w*|refactor\w*|patch\w*|correct\w*|resolv\w*|repair\w*|improv\w*|rewrite|rename|remov\w*|replac\w*|broken|crash\w*|error|failing|fails|theek|thik|sudhaa?r\w*|badal\w*|badlo|jod\w*|banao|bana\s+do|issue)\b|ठीक|सुधार|बदल|जोड़|बग|गड़बड़", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChangeWords();

    /// <summary>The existing folders (or, when none exists, the named paths) in the sentence, at most 3. A path with spaces is extended word by word
    /// while the longer path exists.</summary>
    public static IReadOnlyList<(string Path, bool Exists)> Folders(string? sentence)
    {
        var s = sentence ?? "";
        var found = new List<(string, bool)>();
        foreach (Match m in PathStart().Matches(s))
        {
            var candidate = m.Value.TrimEnd('.', ',', ';', ':', ')', ']', '}', '!');
            var best = Directory.Exists(candidate) ? candidate : null;
            // "D:\My Projects\app": extend over the following words while a longer folder exists
            var rest = s[(m.Index + m.Length)..];
            var acc = m.Value;
            foreach (var word in rest.Split(' ').Skip(1).Take(5))
            {
                if (word.Length == 0) break;
                acc += " " + word;
                var c = acc.TrimEnd('.', ',', ';', ':', ')', ']', '}', '!');
                if (Directory.Exists(c)) best = c;
            }
            var path = (best ?? candidate).TrimEnd('\\', '/');
            if (path.Length <= 3) continue;   // a bare drive is never offered
            if (File.Exists(path) && Path.GetDirectoryName(path) is { } dir) path = dir;   // a file named: its folder
            if (found.Any(f => string.Equals(f.Item1, path, StringComparison.OrdinalIgnoreCase))) continue;
            found.Add((path, Directory.Exists(path)));
            if (found.Count >= 3) break;
        }
        return found;
    }

    /// <summary>True when the sentence asks for a change (only gates the note).</summary>
    public static bool AsksForChange(string? sentence) => ChangeWords().IsMatch(sentence ?? "");

    /// <summary>The planner's note for this turn, or null. Also records the sentence for the folder(s) it names.</summary>
    public static string? Hint(string? sentence, RepoFixSentences? sentences)
    {
        if (string.IsNullOrWhiteSpace(sentence) || !AsksForChange(sentence)) return null;
        var folders = Folders(sentence);
        if (folders.Count == 0) return null;
        sentences?.Offer(sentence, folders.Select(f => f.Path).ToList());
        var named = string.Join(" and ", folders.Take(2).Select(f => $"\"{f.Path}\"{(f.Exists ? "" : " (not found on this PC)")}"));
        return $"The sentence names the folder {named} and asks for a change. To change code IN a named folder act repo_fix target <that folder's full path> "
            + "(args task?: one line): I read, edit (backups kept) and test inside it myself after the person's yes. Use it instead of work for such a request.";
    }

    /// <summary>RF4: puts the handler's resume note (an unfinished run that can be continued) in front of the other notes.</summary>
    public static Func<string, string?> WithResumeHint(Func<string, string?>? other, Func<string?> resume) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = resume(); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { theirs is not null && theirs.StartsWith("The sentence names the folder", StringComparison.Ordinal) ? theirs : null, mine,
            theirs is not null && !theirs.StartsWith("The sentence names the folder", StringComparison.Ordinal) ? theirs : null }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };

    /// <summary>Joins this note IN FRONT of the other per-turn notes (the notes share 500 characters; the first ones are kept).</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, RepoFixSentences sentences) => text =>
    {
        string? mine = null, theirs = null;
        try { mine = Hint(text, sentences); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var both = string.Join("\n", new[] { mine, theirs }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return both.Length == 0 ? null : both;
    };

    /// <summary>RF2: the engine's rescue (ConversationEngine.RejectedActRescue): repo_fix for the one folder the note named for this sentence.</summary>
    public static Func<string, VAANI.Brain.Conversation.ActionRequest?> Rescue(RepoFixSentences sentences) => text =>
        sentences.OnlyFolderFor(text) is { } folder ? new VAANI.Brain.Conversation.ActionRequest(RepoFixHandler.ActionName, folder, new Dictionary<string, string>()) : null;

    /// <summary>The handler over the graph's permission manager, VOE and audit (a NEW CodingAssistantService over the same services), Vaani's work folder
    /// and the brain route the factory passes. Null <paramref name="model"/> = honest "not connected".</summary>
    public static RepoFixHandler Create(ServiceGraph graph, Func<ModelRequest, CancellationToken, Task<string>>? model, Func<IActionAudit?> audit,
        RepoFixSentences sentences, TimeProvider? time = null, RepoFixOptions? options = null, Action<string, VAANI.Core.Models.LanguageCode>? notify = null,
        VAANI.Wiring.Preview.ICodeTaskObserver? preview = null) =>
        new(new RepoFixServices
        {
            Permissions = graph.Permissions,
            Coding = new CodingAssistantService(graph.Permissions, graph.Voe, graph.Audit),
            Model = model,
            WorkRoot = Path.Combine(graph.Paths.Root, "work"),
            DataRoot = graph.Paths.Root,
            Audit = audit,
            Time = time ?? TimeProvider.System,
            Sentences = sentences,
            Options = options ?? new RepoFixOptions(),
            Notify = notify,
            Preview = preview,
        });
}
