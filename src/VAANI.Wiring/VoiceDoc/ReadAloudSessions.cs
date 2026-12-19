// Owner 2026-12-15 (voice document mode): the READING SESSION and its cursor.
//   - Parts: the text is cut into natural pieces to be spoken one at a time: paragraphs (blank-line or line separated) are joined while the piece stays
//     within PartChars; a paragraph longer than that is cut at sentence ends (. ? ! । ॥), else at a space. Pages are never mixed in one piece, so
//     "page 5" is exact. EVERY word of the text is in exactly one piece (nothing is dropped); PartChars only sets how much is spoken before the person
//     can steer ("aage padho", "ruko", "yeh samjhao"). Default 700 characters = about 50 s of speech at the Windows / Piper voices' ~14 characters/s.
//   - Session: one reading at a time (the file or the window in front), kept between turns; short follow-ups ("aage padho", "wapas", "page 5") need no
//     file name. A stop (stop_speech / stop_all) ends the reading aloud but keeps the place: when it came while a piece was still being spoken, the next
//     "aage padho" starts that piece again ("jahan ruki thi").
//   - Cursor per file: <data>\reading\cursors.json (the part last read, the file's size + time stamp and the piece size), so the same file opened later
//     goes on from there; a changed file starts from the beginning. Only positions are stored, never the text.
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VAANI.Storage;

namespace VAANI.Wiring.VoiceDoc;

/// <summary>One piece to speak. <see cref="Page"/> = its page / slide / sheet number (null = the file has no pages).</summary>
public sealed record ReadPart(int Index, int? Page, string Text, string? PageLabel = null);

public static partial class ReadAloudParts
{
    public const int DefaultPartChars = 700;

    [GeneratedRegex(@"(?<=[.?!।॥])\s+", RegexOptions.CultureInvariant)]
    private static partial Regex SentenceEnd();

    /// <summary>The pieces of a paged text. A page with no text gives no piece (the reader says so when asked for it).</summary>
    public static List<ReadPart> Build(DocumentPaging paging, int partChars = DefaultPartChars)
    {
        partChars = Math.Max(200, partChars);
        var parts = new List<ReadPart>();
        foreach (var page in paging.Pages)
            foreach (var piece in Pieces(page.Text, partChars))
                parts.Add(new ReadPart(parts.Count, paging.HasPages ? page.Number : null, piece, page.Label));
        return parts;
    }

    /// <summary>The pieces of one text (see the file header). Never returns an empty piece.</summary>
    public static IEnumerable<string> Pieces(string? text, int partChars = DefaultPartChars)
    {
        var t = (text ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        if (t.Length == 0) yield break;
        // paragraphs: blank lines when the text has them, else single lines
        var paras = (t.Contains("\n\n", StringComparison.Ordinal) ? Regex.Split(t, @"\n\s*\n") : t.Split('\n'))
            .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
        var cur = new StringBuilder();
        foreach (var p in paras.SelectMany(p => p.Length <= partChars ? (IEnumerable<string>)new[] { p } : Long(p, partChars)))
        {
            if (cur.Length > 0 && cur.Length + 1 + p.Length > partChars) { yield return cur.ToString(); cur.Clear(); }
            if (cur.Length > 0) cur.Append('\n');
            cur.Append(p);
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    /// <summary>A paragraph longer than a piece: whole sentences while they fit, a sentence longer than a piece at its last space.</summary>
    private static IEnumerable<string> Long(string p, int partChars)
    {
        var cur = new StringBuilder();
        foreach (var s0 in SentenceEnd().Split(p).Where(s => s.Length > 0))
        {
            var s = s0;
            while (s.Length > partChars)
            {
                if (cur.Length > 0) { yield return cur.ToString(); cur.Clear(); }
                var cut = s.LastIndexOf(' ', partChars);
                if (cut < partChars / 2) cut = partChars;
                yield return s[..cut].Trim();
                s = s[cut..].Trim();
            }
            if (s.Length == 0) continue;
            if (cur.Length > 0 && cur.Length + 1 + s.Length > partChars) { yield return cur.ToString(); cur.Clear(); }
            if (cur.Length > 0) cur.Append(' ');
            cur.Append(s);
        }
        if (cur.Length > 0) yield return cur.ToString();
    }

    /// <summary>The lines of <paramref name="now"/> that were not already in <paramref name="before"/> at its end: after a page-down the window
    /// usually still shows the last lines of the previous screen; those are not read twice.</summary>
    public static string NewLines(string? before, string? now)
    {
        var a = Lines(before);
        var b = Lines(now);
        if (a.Count == 0) return string.Join("\n", b);
        // the longest tail of the earlier screen that is the head of the new one
        for (var k = Math.Min(a.Count, b.Count); k > 0; k--)
            if (a.Skip(a.Count - k).SequenceEqual(b.Take(k), StringComparer.Ordinal)) return string.Join("\n", b.Skip(k));
        return string.Join("\n", b);
    }

    private static List<string> Lines(string? s) => (s ?? "").Replace("\r\n", "\n").Split('\n').Select(x => x.Trim()).Where(x => x.Length > 0).ToList();
}

public enum ReadSource { File, Screen }

/// <summary>One reading. <see cref="Index"/> = the piece last handed out to be spoken (-1 = none yet).</summary>
public sealed class ReadingSession
{
    public required ReadSource Source { get; init; }
    /// <summary>The full path (file) or the window title (screen).</summary>
    public required string Key { get; init; }
    public required string Name { get; init; }
    public List<ReadPart> Parts { get; init; } = new();
    public string? Unit { get; init; }
    /// <summary>Every page number of the file (also the ones with no text), in order; empty = no pages.</summary>
    public IReadOnlyList<int> PageNumbers { get; init; } = Array.Empty<int>();
    public int Index { get; set; } = -1;
    public DateTimeOffset LastUsed { get; set; }
    public DateTimeOffset? HandedOutAt { get; set; }
    public bool Interrupted { get; set; }
    public bool Ended { get; set; }
    /// <summary>Screen: the text the window showed last (for the next page-down).</summary>
    public string? LastScreenText { get; set; }
    public long FileSize { get; init; }
    public long FileTicks { get; init; }
    public ReadPart? Current => Index >= 0 && Index < Parts.Count ? Parts[Index] : null;
}

/// <summary>The reading session (one at a time) and the per-file cursors. Thread-safe.</summary>
public sealed class ReadAloudSessions
{
    /// <summary>How long an untouched reading still takes short follow-ups ("aage padho") without the file name.</summary>
    public static readonly TimeSpan ActiveFor = TimeSpan.FromMinutes(30);
    /// <summary>Speech rate used to tell whether a stop came while a piece was still being spoken (generous: slow voices, pauses).</summary>
    public const double CharsPerSecond = 10;

    private readonly object _sync = new();
    private readonly TimeProvider _time;
    private readonly string? _cursorFile;
    private ReadingSession? _current;

    public ReadAloudSessions(string? dataRoot, TimeProvider? time = null)
    {
        _time = time ?? TimeProvider.System;
        _cursorFile = string.IsNullOrWhiteSpace(dataRoot) ? null : Path.Combine(dataRoot, "reading", "cursors.json");
    }

    public DateTimeOffset Now => _time.GetUtcNow();

    /// <summary>The reading that short follow-ups belong to: recent, or stopped but resumable. Null = none.</summary>
    public ReadingSession? Active
    {
        get { lock (_sync) return _current is { } c && Now - c.LastUsed <= ActiveFor ? c : null; }
    }

    public void Begin(ReadingSession s)
    {
        lock (_sync) { s.LastUsed = Now; _current = s; }
    }

    /// <summary>Marks the piece at <paramref name="index"/> as the one being spoken now, and saves the file cursor.</summary>
    public void HandOut(ReadingSession s, int index)
    {
        lock (_sync)
        {
            s.Index = index; s.HandedOutAt = Now; s.LastUsed = Now; s.Interrupted = false; s.Ended = false;
        }
        if (s.Source == ReadSource.File) SaveCursor(s);
    }

    public void Touch(ReadingSession s) { lock (_sync) s.LastUsed = Now; }

    /// <summary>stop_speech / stop_all: the reading aloud ends; the place is kept. A stop while the piece was still being spoken marks it to be read again.</summary>
    public void NoteStopped()
    {
        lock (_sync)
        {
            if (_current is not { } c || c.Ended) return;
            if (c.Current is { } part && c.HandedOutAt is { } at && (Now - at).TotalSeconds <= part.Text.Length / CharsPerSecond + 5) c.Interrupted = true;
            c.Ended = true;
            c.LastUsed = Now;
        }
    }

    public void End(ReadingSession s) { lock (_sync) { s.Ended = true; s.LastUsed = Now; } }

    // ------------------------------------------------------------------------------------------------------------------------ cursors

    private sealed record Cursor(int Index, int Parts, long Size, long Ticks, int PartChars, DateTimeOffset At);

    /// <summary>The piece last read in this exact file (same size, time stamp and piece count), or null.</summary>
    public int? SavedIndex(string path, long size, long ticks, int parts)
    {
        var all = LoadCursors();
        return all.TryGetValue(path.ToLowerInvariant(), out var c) && c.Size == size && c.Ticks == ticks && c.Parts == parts && c.Index >= 0 && c.Index < parts ? c.Index : null;
    }

    private void SaveCursor(ReadingSession s)
    {
        if (_cursorFile is null) return;
        try
        {
            lock (_sync)
            {
                var all = LoadCursors();
                all[s.Key.ToLowerInvariant()] = new Cursor(s.Index, s.Parts.Count, s.FileSize, s.FileTicks, ReadAloudParts.DefaultPartChars, Now);
                // the 200 most recent files are remembered
                var keep = all.OrderByDescending(kv => kv.Value.At).Take(200).ToDictionary(kv => kv.Key, kv => kv.Value);
                Directory.CreateDirectory(Path.GetDirectoryName(_cursorFile)!);
                var tmp = _cursorFile + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(keep));
                File.Move(tmp, _cursorFile, overwrite: true);
            }
        }
        catch (Exception ex) { VAANI.Diagnostics.VaaniLog.Warn("read_aloud.cursor_not_saved", new { error = ex.GetType().Name }); }
    }

    private Dictionary<string, Cursor> LoadCursors()
    {
        try
        {
            if (_cursorFile is not null && File.Exists(_cursorFile))
                return JsonSerializer.Deserialize<Dictionary<string, Cursor>>(File.ReadAllText(_cursorFile)) ?? new();
        }
        catch (Exception) { /* an unreadable cursor file only loses the places */ }
        return new();
    }
}
