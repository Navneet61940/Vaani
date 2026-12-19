// Owner 2026-12-15 (voice document mode, "all smoothly in voice mode"): wiring of read_aloud / screen_scroll / open_file. The planner sees them only
// as OFFERED actions of a turn (ConversationPrompt.ActionLinePrefix), never in its system text (at its budget). The gates below only decide whether
// an offer is SHOWN; the model decides whether to act. Short spoken follow-ups work through PENDING STATE, not through words alone:
//   - while a reading session is open (ReadAloudSessions.Active), EVERY turn is offered read_aloud with the session's facts (file, part n of N, page),
//     so "aage padho" / "wapas" / "yeh samjhao" / "page 5" map to it without the file name - and the model can still answer anything else;
//   - after a scroll, every turn for a few minutes is offered screen_scroll with the last direction, so "aur" / "thoda aur" / "wapas upar" work;
//   - a file named in the sentence, or the document the person opened / read in the last 30 minutes ("yeh document"), is offered to read_aloud and
//     (with an open word) to open_file.
// The stop controls (stop_speech / stop_all) reach the reading through the speech port: the reading ends there and keeps its place.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.VoiceDoc;

/// <summary>What voice document mode remembers between turns besides the reading session: the last document and the last scroll.</summary>
public sealed class VoiceDocState(TimeProvider? time = null)
{
    public static readonly TimeSpan DocumentFor = TimeSpan.FromMinutes(30), ScrollFor = TimeSpan.FromMinutes(5);
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private readonly object _sync = new();
    private (string Path, DateTimeOffset At)? _doc;
    private (ScrollMove Move, DateTimeOffset At)? _scroll;

    public void NoteDocument(string path) { lock (_sync) _doc = (path, _time.GetUtcNow()); }
    public void NoteScroll(ScrollMove move) { lock (_sync) _scroll = (move, _time.GetUtcNow()); }

    /// <summary>The document opened / read aloud / named recently (still on disk), or null.</summary>
    public string? RecentDocument
    {
        get { lock (_sync) return _doc is { } d && _time.GetUtcNow() - d.At <= DocumentFor && File.Exists(d.Path) ? d.Path : null; }
    }

    /// <summary>The last scroll and how long ago, when recent.</summary>
    public (ScrollMove Move, TimeSpan Ago)? RecentScroll
    {
        get { lock (_sync) return _scroll is { } s && _time.GetUtcNow() - s.At <= ScrollFor ? (s.Move, _time.GetUtcNow() - s.At) : null; }
    }
}

public static partial class VoiceDocWiring
{
    // gates for SHOWING an offer only (the model decides); English / Hinglish Roman / Hindi
    [GeneratedRegex(@"\b(padh\w*|parh\w*|sun[ao]\w*|suna\w*|read\w*|aloud|bol\s*kar|bolkar)\b|पढ़|पढ|सुना|सुनाओ", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ReadWords();

    [GeneratedRegex(@"\b(scroll\w*|neeche|niche|nichey|neechay|upar|uppar|oopar|page\s*(up|down)|pageup|pagedown|top|bottom|aakhir\w*|aakhri)\b|नीचे|ऊपर|स्क्रॉल", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ScrollWords();

    [GeneratedRegex(@"\b(khol\w*|open\w*|launch|dikhao)\b|खोल", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OpenWords();

    private static string Q(string s) => "\"" + s.Replace("\"", "'") + "\"";

    /// <summary>The offered lines of this turn (null = none). Session line first (it must never be cut by the shared budget).</summary>
    public static (string? First, string? Last) Hint(string? sentence, ReadAloudSessions sessions, VoiceDocState state, bool screenAvailable = true)
    {
        var s = sentence ?? "";
        string? first = null;
        var last = new List<string>();
        var session = sessions.Active;
        if (session is not null)
        {
            var where = session.Current is { } c ? $"part {c.Index + 1} of {session.Parts.Count}" + (c.Page is { } pg ? $", {session.Unit ?? "page"} {pg} of {session.PageNumbers.Count}" : "") : $"{session.Parts.Count} parts, none read yet";
            var src = session.Source == ReadSource.Screen ? "the window " + Q(session.Name) : Q(session.Name);
            // live 2026-12-15: "pichhla hissa phir se padho" became repeat (the words "phir se" were listed without their meaning): each do says what it reads
            first = ConversationPrompt.ActionLinePrefix + $"read_aloud args do (question?): a READING SESSION is open: {src}, {where}{(session.Ended ? ", stopped" : "")}. "
                + "do=next (aage padho / continue), back = the part BEFORE the one just read (pichhla hissa / wapas), repeat = the same part again (dobara), "
                + "goto + page=N or part=N, explain / summary (yeh samjhao / is page ka summary), stop. Target stays EMPTY, e.g. args {\"do\":\"goto\",\"page\":\"3\"}; act at once.";
        }
        var paths = DocumentWiring.Paths(s).Where(File.Exists).ToList();
        var reading = ReadWords().IsMatch(s);
        if (session is null || paths.Count > 0 || reading)
        {
            var file = paths.FirstOrDefault() ?? (reading ? state.RecentDocument : null);
            if (file is not null)
                last.Add(ConversationPrompt.ActionLinePrefix + $"read_aloud target {Q(file)} (args do=start|restart): I read that document ALOUD, part by part, for 'padh kar sunao' / 'read it to me'"
                    + (paths.Count == 0 ? " (the document the person just used)" : "") + "; a question about it is read_document.");
            if (reading && screenAvailable && session?.Source != ReadSource.Screen)
                last.Add(ConversationPrompt.ActionLinePrefix + "read_aloud target \"screen\": I read ALOUD what the window in front shows ('jo screen par hai woh padh kar sunao').");
        }
        if (paths.Count > 0 && OpenWords().IsMatch(s))
            last.Add(ConversationPrompt.ActionLinePrefix + $"open_file target {Q(paths[0])}: I open that document in its own app (open_folder is for folders).");
        var scroll = state.RecentScroll;
        if (screenAvailable && (ScrollWords().IsMatch(s) || scroll is not null || session?.Source == ReadSource.Screen))
            last.Add(ConversationPrompt.ActionLinePrefix + "screen_scroll target down|up|page_down|page_up|top|bottom (times? 1-20): I scroll the window in front (not mine), "
                + "no typing, act at once" + (scroll is { } sc ? $"; last scroll: {Dir(sc.Move)} {(int)sc.Ago.TotalSeconds} s ago ('aur' = same way)" : "") + ".");
        return (first, last.Count == 0 ? null : string.Join("\n", last));
    }

    private static string Dir(ScrollMove m) => m switch
    {
        ScrollMove.Down => "down", ScrollMove.Up => "up", ScrollMove.PageDown => "page_down", ScrollMove.PageUp => "page_up", ScrollMove.Top => "top", _ => "bottom",
    };

    /// <summary>Joins these offers with the other per-turn notes: the reading-session line in FRONT, the others after.</summary>
    public static Func<string, string?> WithHint(Func<string, string?>? other, ReadAloudSessions sessions, VoiceDocState state, bool screenAvailable = true) => text =>
    {
        (string? First, string? Last) mine = (null, null);
        string? theirs = null;
        try { mine = Hint(text, sessions, state, screenAvailable); } catch (Exception) { }
        try { theirs = other?.Invoke(text); } catch (Exception) { }
        var all = string.Join("\n", new[] { mine.First, theirs, mine.Last }.Where(x => !string.IsNullOrWhiteSpace(x)));
        return all.Length == 0 ? null : all;
    };

    /// <summary>The speech port with the reading told about every stop (stop_speech / stop_all end the reading aloud, the place is kept).</summary>
    public static ISpeechControl? HookSpeech(ISpeechControl? inner, ReadAloudSessions sessions) => inner is null ? null : new StopHook(inner, sessions);

    private sealed class StopHook(ISpeechControl? inner, ReadAloudSessions sessions) : ISpeechControl
    {
        public void StopSpeech() { try { sessions.NoteStopped(); } catch (Exception) { } inner?.StopSpeech(); }
        public void StopLipSync() => inner?.StopLipSync();
        public void StopListening() => inner?.StopListening();
    }
}
