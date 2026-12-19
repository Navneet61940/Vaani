// Owner 2026-12-15 ("yeh document padh kar sunao ... aage padho / ruko / wapas / yeh samjhao / is page ka summary / page 5 par jao"): the catalogue
// action read_aloud. Level 2 like read_document: it only reads (a file the person names, or the window in front) and says what it reads; places that
// hold keys / secrets are refused by read_document's own rule (DocumentReadHandler.Refusal). What the person HEARS is the piece itself: each turn
// hands ONE natural piece to the voice (the turn's spoken text), so the voice loop is never blocked: between pieces Vaani listens, a barge-in or
// "ruko" stops her, "aage padho" gives the next piece. The place is kept (ReadAloudSessions), so short follow-ups need no file name.
//   do = start (default with a target) | restart | next | back | repeat | goto (page / part) | explain | summary | stop
//   target = a file path, or "screen" = the window in front (UIA visible text, else OCR; secrets filtered). At the end of what the window shows, "next"
//   scrolls it one page down through its own scroll pattern (no key press) and reads the lines that came into view.
//   explain / summary = the brain (local hosting first) explains / summarises the piece just read (summary: the whole current page when the file has
//   pages), answering the person's question when one is given. Nothing is written anywhere except the reading position (no text).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Storage;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.VoiceDoc;

public sealed class ReadAloudServices
{
    public required ReadAloudSessions Sessions { get; init; }
    /// <summary>The brain for explain / summary (null = those say honestly that no brain is connected).</summary>
    public Func<ModelRequest, CancellationToken, Task<string>>? Model { get; init; }
    /// <summary>The window in front (null = "screen" readings are not available).</summary>
    public IWindowView? Window { get; init; }
    /// <summary>Vaani's data root (never read aloud).</summary>
    public string? DataRoot { get; init; }
    /// <summary>The file's text in its pages (tests substitute it).</summary>
    public Func<string, CancellationToken, DocumentPaging> ReadPages { get; init; } = (p, ct) => DocumentPages.Read(p, ct);
    public int PartChars { get; init; } = ReadAloudParts.DefaultPartChars;
    /// <summary>Called with the path of a file that was read aloud (the voice-doc state remembers it as "the document").</summary>
    public Action<string>? FileUsed { get; init; }
}

public sealed class ReadAloudHandler : ILocalizedActionHandler
{
    public const string ActionName = "read_aloud";
    public const string ScreenTarget = "screen";
    public const int AnswerTokens = 700, ModelTextMax = 9000;

    private readonly ReadAloudServices _s;

    public ReadAloudHandler(ReadAloudServices services) => _s = services ?? throw new ArgumentNullException(nameof(services));

    public string Name => ActionName;
    public PermissionTier Tier => ActionCatalog.Find(Name)?.Tier ?? PermissionTier.Level2Assist;
    public string Actor => "document-reader";

    private static string Arg(ActionRequest r, string key) => r.Args is not null && r.Args.TryGetValue(key, out var v) ? (v ?? "").Trim() : "";

    public static string StepOf(ActionRequest r)
    {
        var d = Arg(r, "do").ToLowerInvariant();
        if (d.Length > 0) return d;
        return string.IsNullOrWhiteSpace(r.Target) ? "next" : "start";
    }

    public string Describe(ActionRequest request) => Normalize(request) is var r && StepOf(r) is var step ? step switch
    {
        "start" or "restart" => IsScreen(r.Target) ? "read the text the window in front shows aloud (read only)" : $"read the file '{ConversationText.Clip(r.Target, 200)}' aloud, part by part (read only)",
        "explain" or "summary" => "explain the part of the document just read (read only)",
        _ => "go on with the document being read aloud (read only)",
    } : "";

    private static bool IsScreen(string? t) => string.Equals((t ?? "").Trim(), ScreenTarget, StringComparison.OrdinalIgnoreCase)
        || string.Equals((t ?? "").Trim(), "window", StringComparison.OrdinalIgnoreCase);

    public Task<ActionHandlerResult> RunAsync(ActionRequest request, bool userApproved, CancellationToken ct) => RunAsync(request, userApproved, VaaniLanguage.Default, ct);

    /// <summary>The steps of a reading (the do argument).</summary>
    public static readonly IReadOnlySet<string> Steps = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        { "start", "restart", "next", "continue", "back", "previous", "repeat", "again", "goto", "explain", "summary", "stop", "pause" };

    /// <summary>live 2026-12-15 (hosting Qwen4): "ruko" / "page 3 par jao" came as target "stop" / "goto" instead of args do: a target that is a step
    /// word (not a rooted path) IS the step. A relative file name is the running reading's file when it has that name.</summary>
    public ActionRequest Normalize(ActionRequest r)
    {
        var t = (r.Target ?? "").Trim().Trim('"', '\'');
        if (t.Length == 0 || IsScreen(t) || Path.IsPathRooted(t)) return r;
        if (Steps.Contains(t))
        {
            var args = new Dictionary<string, string>(r.Args ?? new Dictionary<string, string>());
            if (!args.TryGetValue("do", out var d) || string.IsNullOrWhiteSpace(d)) args["do"] = t.ToLowerInvariant();
            return r with { Target = "", Args = args };
        }
        if (_s.Sessions.Active is { Source: ReadSource.File } s && string.Equals(Path.GetFileName(s.Key), t, StringComparison.OrdinalIgnoreCase)) return r with { Target = s.Key };
        return r;
    }

    public async Task<ActionHandlerResult> RunAsync(ActionRequest r, bool userApproved, LanguageCode language, CancellationToken ct)
    {
        var lang = VaaniLanguage.OrDefault(language);
        r = Normalize(r);
        if (!string.IsNullOrWhiteSpace(r.Target) && !IsScreen(r.Target) && !Path.IsPathRooted(r.Target.Trim().Trim('"', '\'')))
        {
            var why = lang == LanguageCode.English ? "say the file with its full path (like D:\\notes\\file.pdf)" : "file ka poora path boliye (jaise D:\\notes\\file.pdf)";
            return new(false, "not a full path: " + ConversationText.Clip(r.Target, 80), VoiceDocText.Refused(lang, why));
        }
        var step = StepOf(r);
        var hasTarget = !string.IsNullOrWhiteSpace(r.Target);
        if (step is "start" or "restart" && hasTarget)
            return IsScreen(r.Target) ? await StartScreenAsync(lang, ct).ConfigureAwait(false) : await StartFileAsync(r.Target!, step == "restart", lang, ct).ConfigureAwait(false);

        var s = _s.Sessions.Active;
        // a target that names ANOTHER file than the running reading starts that file (the person moved on)
        if (hasTarget && !IsScreen(r.Target) && (s is null || s.Source != ReadSource.File || !SamePath(s.Key, r.Target!)))
            return await StartFileAsync(r.Target!, step == "restart", lang, ct).ConfigureAwait(false);
        if (hasTarget && IsScreen(r.Target) && (s is null || s.Source != ReadSource.Screen)) return await StartScreenAsync(lang, ct).ConfigureAwait(false);
        if (s is null) return new(false, "no reading session is open", VoiceDocText.NoSession(lang));
        switch (step)
        {
            case "start": case "next": case "continue": return await NextAsync(s, lang, ct).ConfigureAwait(false);
            case "restart": return Hand(s, 0, lang, "");
            case "back": case "previous":
                return s.Index <= 0 ? Hand(s, 0, lang, VoiceDocText.FirstPart(lang)) : Hand(s, s.Index - 1, lang, "");
            case "repeat": case "again": return Hand(s, Math.Max(0, s.Index), lang, "");
            case "goto": return Goto(s, r, lang);
            case "explain": case "summary": return await ExplainAsync(s, step == "summary", Arg(r, "question"), lang, ct).ConfigureAwait(false);
            case "stop": case "pause":
                _s.Sessions.End(s);
                return new(true, "reading stopped at part " + (s.Index + 1), VoiceDocText.Stopped(lang, Math.Max(1, s.Index + 1), s.Parts.Count));
            default: return await NextAsync(s, lang, ct).ConfigureAwait(false);
        }
    }

    private static bool SamePath(string a, string b)
    {
        try { return string.Equals(Path.GetFullPath(a.Trim().Trim('"')).TrimEnd('\\'), Path.GetFullPath(b.Trim().Trim('"')).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch (Exception) { return false; }
    }

    // ------------------------------------------------------------------------------------------------------------------------ start

    private Task<ActionHandlerResult> StartFileAsync(string target, bool restart, LanguageCode lang, CancellationToken ct)
    {
        if (DocumentReadHandler.Refusal(target, _s.DataRoot) is { } why) return Task.FromResult(new ActionHandlerResult(false, "refused: " + why, VoiceDocText.Refused(lang, why)));
        var full = Path.GetFullPath(target.Trim().Trim('"', '\'')).TrimEnd('\\', '/');
        if (!File.Exists(full)) return Task.FromResult(new ActionHandlerResult(false, "a folder is not read aloud", VoiceDocText.Refused(lang, LangWhy(lang))));
        var name = Path.GetFileName(full);
        return Task.Run(() =>
        {
            var info = new FileInfo(full);
            var paging = _s.ReadPages(full, ct);
            var parts = ReadAloudParts.Build(paging, _s.PartChars);
            if (parts.Count == 0) return new ActionHandlerResult(false, "no text: " + (paging.Why ?? "empty"), VoiceDocText.NoText(lang, name, paging.Why ?? "the file holds no text"));
            var s = new ReadingSession
            {
                Source = ReadSource.File, Key = full, Name = name, Parts = parts, Unit = paging.Unit,
                PageNumbers = paging.HasPages ? paging.Pages.Select(p => p.Number).ToList() : Array.Empty<int>(),
                FileSize = info.Length, FileTicks = info.LastWriteTimeUtc.Ticks,
            };
            _s.Sessions.Begin(s);
            _s.FileUsed?.Invoke(full);
            var saved = restart ? null : _s.Sessions.SavedIndex(full, s.FileSize, s.FileTicks, parts.Count);
            if (saved is { } i && i + 1 < parts.Count) return Hand(s, i + 1, lang, VoiceDocText.Resume(lang, name, i + 1, parts.Count));
            return Hand(s, 0, lang, VoiceDocText.Intro(lang, name, parts.Count, s.PageNumbers.Count, s.Unit));
        }, ct);
    }

    private static string LangWhy(LanguageCode l) => l switch
    {
        LanguageCode.English => "that is a folder; name one file in it",
        LanguageCode.Hindi => "यह एक फ़ोल्डर है; उसमें की एक फ़ाइल बताइए",
        _ => "yeh ek folder hai; usmein ki ek file bataiye",
    };

    private async Task<ActionHandlerResult> StartScreenAsync(LanguageCode lang, CancellationToken ct)
    {
        if (_s.Window is null) return new(false, "no screen access is connected", VoiceDocText.NotConnected(lang));
        var v = await _s.Window.VisibleTextAsync(ct).ConfigureAwait(false);
        if (!v.Ok) return new(false, v.Error ?? "the screen could not be read", VoiceDocText.ScreenUnreadable(lang, v.Error ?? "?"));
        var title = ConversationText.Clip(v.Title, 80);
        var parts = ReadAloudParts.Pieces(v.Text, _s.PartChars).Select((t, i) => new ReadPart(i, null, t)).ToList();
        if (parts.Count == 0) return new(false, "the window shows no readable text", VoiceDocText.ScreenEmpty(lang, title));
        var s = new ReadingSession { Source = ReadSource.Screen, Key = v.Title, Name = title, Parts = parts, LastScreenText = v.Text };
        _s.Sessions.Begin(s);
        return Hand(s, 0, lang, VoiceDocText.ScreenIntro(lang, title));
    }

    // ------------------------------------------------------------------------------------------------------------------------ moving

    /// <summary>Hands piece <paramref name="index"/> to the voice: the turn's spoken text is the piece (with a page mark when the page changes).</summary>
    private ActionHandlerResult Hand(ReadingSession s, int index, LanguageCode lang, string lead)
    {
        index = Math.Clamp(index, 0, s.Parts.Count - 1);
        var prev = s.Current;
        var part = s.Parts[index];
        var mark = part.Page is { } pg && (prev is null || prev.Page != pg || index == 0 || lead.Length > 0) ? VoiceDocText.PageMark(lang, s.Unit, pg, part.PageLabel) : "";
        _s.Sessions.HandOut(s, index);
        var where = $"part {index + 1}/{s.Parts.Count}" + (part.Page is { } p ? $", {s.Unit ?? "page"} {p}" : "") + " of " + s.Name;
        return new ActionHandlerResult(true, "reading aloud " + where, lead + mark + part.Text);
    }

    private async Task<ActionHandlerResult> NextAsync(ReadingSession s, LanguageCode lang, CancellationToken ct)
    {
        if (s.Interrupted && s.Current is not null) return Hand(s, s.Index, lang, VoiceDocText.Interrupted(lang));
        if (s.Index + 1 < s.Parts.Count) return Hand(s, s.Index + 1, lang, "");
        if (s.Source == ReadSource.File)
        {
            _s.Sessions.End(s);
            return new(true, "end of " + s.Name, VoiceDocText.Finished(lang, s.Name, s.Parts.Count));
        }
        // the window: one page down through its own scroll pattern, then the lines that came into view
        if (_s.Window is null) return new(true, "end of the screen text", VoiceDocText.ScreenFinished(lang, s.Name));
        var moved = await _s.Window.ScrollAsync(ScrollMove.PageDown, 1, ct).ConfigureAwait(false);
        if (!moved.Ok || !moved.Moved) { _s.Sessions.End(s); return new(true, "end of the screen text", VoiceDocText.ScreenFinished(lang, s.Name)); }
        var v = await _s.Window.VisibleTextAsync(ct).ConfigureAwait(false);
        var fresh = v.Ok ? ReadAloudParts.NewLines(s.LastScreenText, v.Text) : "";
        if (fresh.Trim().Length == 0) { _s.Sessions.End(s); return new(true, "end of the screen text", VoiceDocText.ScreenFinished(lang, s.Name)); }
        s.LastScreenText = v.Text;
        var start = s.Parts.Count;
        foreach (var t in ReadAloudParts.Pieces(fresh, _s.PartChars)) s.Parts.Add(new ReadPart(s.Parts.Count, null, t));
        return Hand(s, start, lang, VoiceDocText.ScrolledOn(lang));
    }

    private ActionHandlerResult Goto(ReadingSession s, ActionRequest r, LanguageCode lang)
    {
        var pageArg = Arg(r, "page");
        var partArg = Arg(r, "part");
        if (int.TryParse(pageArg, out var page))
        {
            if (s.PageNumbers.Count == 0)
            {
                // no pages in this kind of file: the person's number is taken as the part number, and said so
                if (page < 1 || page > s.Parts.Count) return new(false, "no part " + page, VoiceDocText.NoSuchPart(lang, page, s.Parts.Count));
                return Hand(s, page - 1, lang, VoiceDocText.NoPages(lang, page, s.Parts.Count));
            }
            if (!s.PageNumbers.Contains(page)) return new(false, "no page " + page, VoiceDocText.NoSuchPage(lang, s.Unit, page, s.PageNumbers.Count));
            var first = s.Parts.FirstOrDefault(p => p.Page == page);
            if (first is null) return new(false, "page " + page + " has no text", VoiceDocText.EmptyPage(lang, s.Unit, page));
            return Hand(s, first.Index, lang, "");
        }
        if (int.TryParse(partArg, out var part))
        {
            if (part < 1 || part > s.Parts.Count) return new(false, "no part " + part, VoiceDocText.NoSuchPart(lang, part, s.Parts.Count));
            return Hand(s, part - 1, lang, "");
        }
        return Hand(s, Math.Max(0, s.Index), lang, "");
    }

    // ------------------------------------------------------------------------------------------------------------------------ explain

    private async Task<ActionHandlerResult> ExplainAsync(ReadingSession s, bool summary, string question, LanguageCode lang, CancellationToken ct)
    {
        if (_s.Model is null) return new(false, "no brain is connected", VoiceDocText.NoBrain(lang));
        var lead = "";
        var index = s.Index;
        if (index < 0) { index = 0; lead = VoiceDocText.NothingReadYet(lang); }
        var part = s.Parts[index];
        // a summary of a paged file covers the whole current page; otherwise the piece just read
        var text = summary && part.Page is { } pg ? string.Join("\n", s.Parts.Where(p => p.Page == pg).Select(p => p.Text)) : part.Text;
        // a page too long for one brain call (the main brain window) is never cut silently: the piece just read is summarised, and that is said
        if (text.Length > ModelTextMax) { text = part.Text; lead += VoiceDocText.PageTooLong(lang); }
        var where = part.Page is { } n ? $"{s.Unit ?? "page"} {n} of " : "";
        var prompt = (question.Length > 0 ? "The person asks: " + ConversationText.Clip(question, 300) + "\n" : "")
            + $"Document: {s.Name} ({where}part {index + 1} of {s.Parts.Count})\nText:\n{text}\n" + (summary ? "Summary:" : "Explanation:");
        string answer;
        try { answer = await _s.Model(new ModelRequest(VoiceDocText.ExplainSystem(lang, summary), prompt, AnswerTokens), ct).ConfigureAwait(false) ?? ""; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception) { return new(false, "the brain did not answer", VoiceDocText.NoBrain(lang)); }
        var close = answer.LastIndexOf("</think>", StringComparison.Ordinal);
        if (close >= 0) answer = answer[(close + 8)..];
        answer = answer.Trim();
        if (answer.Length == 0) return new(false, "the brain gave an empty answer", VoiceDocText.NoBrain(lang));
        _s.Sessions.Touch(s);
        return new(true, (summary ? "summarised " : "explained ") + $"part {index + 1} of {s.Name}", lead + FeminineVoiceGuard.ApplyAndLog(answer));
    }
}
