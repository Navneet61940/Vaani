// Owner QA 2026-12-18 ("she must read page by page: notes, explain, ask for the next page, one by one in voice; a person who wants two chapters must not wait for the whole book;
// the person can ask questions in between"): the GUIDED reading of the document behind the window in front.
//   ReadStepAsync = ONE part (a few pages, never across a chapter start) is explained, then the caller asks "next?"; the person can name the part ("chapter 3 aur 4", "page 10 se 20"),
//                   which also becomes the limit: Vaani stops at its end and does not read on.
//   AskAsync      = a question about the content, answered ONLY from the pages found in the real file (keyword search + the part just read), with the page numbers.
// Nothing is guessed: no file / no text / no such chapter / no model = an honest line.
using System.Text.RegularExpressions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Storage;
using VAANI.Wiring.Documents;

namespace VAANI.Wiring.LiveMode;

/// <summary>One guided step: what to say (null + Why = could not), the part it covered, and what comes next.</summary>
public sealed record DocStep(string? Spoken, string? Why, int From = 0, int To = 0, bool Finished = false, int NextFrom = 0, int NextTo = 0, int Total = 0, string Unit = "page", LiveNotes? Notes = null, bool Replayed = false);

public sealed partial class LiveDocumentReader
{
    private const int StepChars = 5500, StepPages = 4, PageCut = 9000, AskChars = 7000;

    private sealed class Reading
    {
        public string File = "";
        public DocumentPaging Paging = null!;
        public int Cursor, End, LastFrom = -1, LastTo = -1;
        public string Summary = "";
        /// <summary>Everything explained so far, one line per part (kept for the whole session: questions are answered from it AND from the real pages).</summary>
        public readonly List<string> Covered = new();
        /// <summary>Every part explained so far, in order, with what was said (the temporary memory: replay needs no model). View = the part now presented.</summary>
        public readonly List<LiveDocMemory.PartDto> Parts = new();
        public int View = -1;
    }

    private static readonly HashSet<string> Filler = new(StringComparer.OrdinalIgnoreCase) { "kya", "hota", "hoti", "hain", "hai", "kaise", "kyun", "kaun", "kaunsa", "batao", "bataiye", "samjhao", "chapter", "pichhle", "isme", "iska", "ismein", "what", "does", "this", "that", "about", "explain", "mean", "means", "tell", "with", "from" };
    private readonly object _guideLock = new();
    private Reading? _reading;

    [GeneratedRegex(@"(?:pages?|pg|slides?|sheets?|पेज)\s*(?:no\.?|number|num)?\s*(\d{1,4})(?:\s*(?:to|se|tak|-|–|तक|से)\s*(?:pages?\s*)?(\d{1,4}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageRange();
    [GeneratedRegex(@"(\d{1,4})\s*(?:to|se|-|–|से)\s*(\d{1,4})\s*(?:pages?|pg|पेज)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PageRangeAfter();
    [GeneratedRegex(@"(?:first|pehle|pahle|shuru\s*ke)\s*(\d+|one|ek|two|do|three|teen|four|char|chaar|five|paanch)\s*(?:chapters?|adhyay|अध्याय)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex FirstChapters();
    [GeneratedRegex(@"(?:chapters?|adhyay|अध्याय)\s*(?:no\.?|number)?\s*(\d{1,3})(?:\s*(?:to|se|tak|-|–|and|aur|&|तक|से|और)\s*(?:chapters?\s*)?(\d{1,3}))?", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ChapterRange();
    [GeneratedRegex(@"(?:^|\W)(next|agla|agle|aage|aagey|continue|go\s*on|proceed|haan|ha|yes|ok|okay|jari|जारी|आगे|अगला|अगले|हाँ|हां)(?:\W|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex NextWords();
    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"(?:^|\W)(next|agla|agle|aage|aagey|continue|go\s*on|proceed|आगे|अगला|अग्ला|अगली|अगले|नेक्स्ट|कंटिन्यू|कन्टिन्यू|गो\s*ऑन|जारी|बढ़ो|बढ़ें)(?:\W|$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex ContinueWords();

    public bool IsContinue(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Contains('?') || t.Any(char.IsDigit) || t.Split(' ', StringSplitOptions.RemoveEmptyEntries).Length > 6) return false;
        lock (_guideLock) return _reading is { } r && (r.Cursor < r.Paging.Pages.Count || r.View < r.Parts.Count - 1) && ContinueWords().IsMatch(t);
    }

    /// <summary>"go back" / "previous page" / "rewind" -> "back"; "again" / "explain again" / "repeat that" -> "again"; otherwise null. A WHOLE short sentence only (so "go back to chrome" is not it), and only
    /// while a part has been taught (the replay comes from the memory: no model call).</summary>
    public string? ReplayKind(string text)
    {
        var t = (text ?? "").Trim();
        if (t.Length == 0 || t.Length > 80 || t.Contains('?')) return null;
        lock (_guideLock) { if (_reading is not { Parts.Count: > 0 }) return null; }
        if (BackSentence().IsMatch(t)) return "back";
        if (AgainSentence().IsMatch(t)) return "again";
        return null;
    }

    [GeneratedRegex(@"^\W*(?:(?:ok(?:ay)?|please|vaani|vani|vaanee|वाणी|वानी|theek\s*hai|ठीक\s*है|accha|अच्छा|haan|हाँ|ji|जी)\W+)*(?:go\s+(?:to\s+)?(?:the\s+)?)?(?:go\s*back|back|previous|prev|rewind|pichh?l[ae]|peeche|piche|vapas|wapas|bichh?e|beechi|पिछला|पीछे|वापस)(?:\s*(?:jao|jaao|jiao|जाओ|जाइए))?(?:\s+(?:one|a|the|to\s+the)?\s*(?:page|part|section|slide|chapter|one|step|पेज|पन्ना|भाग|हिस्सा))?(?:\W+(?:and\W+)?(?:explain|say|tell|teach|read)(?:\W+(?:it|that|this))?(?:\W+again)?)?\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BackSentence();
    [GeneratedRegex(@"^\W*(?:(?:ok(?:ay)?|please|vaani|vani|vaanee|वाणी|वानी|theek\s*hai|ठीक\s*है|accha|अच्छा|haan|हाँ|ji|जी)\W+)*(?:(?:explain|say|tell|teach|read|repeat)(?:\W+(?:it|that|this|the\s+(?:page|part)))?\W+(?:again|once\s+more)|repeat(?:\W+(?:it|that|this))?|again|once\s+more|replay|(?:dobara|phir\s*se|दोबारा|फिर\s*से)(?:\s*(?:samjh?ao|batao|bolo|padho|explain\s*karo|सम[झच]ाओ|सम[झच]ाइए|समझा\s*दो|बताओ|बोलो|पढ़ो|एक्सप्लेन\s*करो))?)\W*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex AgainSentence();

    /// <summary>A part already taught, from the memory: "back" = the one before the part now presented, "again" = the same part, plain "next" = the one after it when it was taught before. Null = not a replay.</summary>
    private DocStep? TryReplay(string request, Reading r)
    {
        var q = (request ?? "").Trim().ToLowerInvariant();
        lock (_guideLock)
        {
            if (r.Parts.Count == 0 || r.View < 0) return null;
            int idx;
            if (q == "back" || BackSentence().IsMatch(q)) { idx = r.View - 1; if (idx < 0) return new DocStep(null, "this is the first part, there is nothing before it"); }
            else if (q == "again" || AgainSentence().IsMatch(q)) idx = r.View;
            else if (r.View < r.Parts.Count - 1 && !q.Any(char.IsDigit) && NextWords().IsMatch(q) && !PageRange().IsMatch(q) && !ChapterRange().IsMatch(q)) idx = r.View + 1;
            else return null;
            var part = r.Parts[idx]; r.View = idx; r.LastFrom = part.FromIdx; r.LastTo = part.ToIdx;
            return part.Step with { Replayed = true };
        }
    }

    /// <summary>The Live session ended: the temporary memory is erased (unless "keep" is on) and the open reading is forgotten.</summary>
    public void EndSession()
    {
        lock (_guideLock) { _reading = null; }
        Memory.Cleanup();
    }

    private LiveDocMemory? _memory;
    /// <summary>Set by the runtime: reads the setting live.docs.keep (default off).</summary>
    public Func<bool>? KeepMemory { get; set; }
    private LiveDocMemory Memory => _memory ??= new LiveDocMemory(Path.Combine(_dataRoot, "live-docs"), KeepMemory);

    private void SaveMemory(Reading r)
    {
        LiveDocMemory.DocDto dto;
        lock (_guideLock) dto = new(r.File, r.Paging.Unit ?? "part", r.Paging.Pages.Count, r.Summary, DateTimeOffset.Now.ToString("O"), r.Parts.ToList());
        Memory.Save(dto);
    }

    /// <summary>What Vaani is doing with a document now (for the live model's input), or null.</summary>
    public string? Status()
    {
        lock (_guideLock)
        {
            if (_reading is not { } r) return null;
            var pages = r.Paging.Pages; var unit = r.Paging.Unit ?? "part";
            var name = Path.GetFileName(r.File);
            if (r.LastFrom < 0) return $"{name}: {pages.Count} {unit}(s), nothing read yet";
            var read = $"{unit}s {pages[r.LastFrom].Number}-{pages[r.LastTo].Number} of {pages[^1].Number}";
            return r.Cursor > r.End ? $"{name}: finished the asked part ({read}); if the person says next / aage it goes on with {unit} {(r.Cursor < pages.Count ? pages[r.Cursor].Number : pages[^1].Number)}" : $"{name}: just explained {read}; next is {unit} {pages[r.Cursor].Number}; waiting for next / a question / stop";
        }
    }

    public async Task<DocStep> ReadStepAsync(ScreenContext? ctx, string request, LanguageCode lang, CancellationToken ct)
    {
        var (r, why) = await EnsureReadingAsync(ctx, ct).ConfigureAwait(false);
        if (r is null) return new DocStep(null, why);
        if (TryReplay(request ?? "", r) is { } cached) return cached;   // a part taught before: from the memory, at once
        var pages = r.Paging.Pages; var unit = r.Paging.Unit ?? "part";
        int from, last;
        lock (_guideLock)
        {
            var (start, end, rangeWhy, isNext) = Resolve(request ?? "", r);
            if (rangeWhy is not null) return new DocStep(null, rangeWhy);
            if (start is { } s) { r.Cursor = s; r.End = end ?? pages.Count - 1; r.Summary = ""; }
            else if (!isNext && r.LastFrom < 0) { r.Cursor = 0; r.End = pages.Count - 1; }
            else if (isNext && r.Cursor > r.End && r.Cursor < pages.Count) r.End = pages.Count - 1;   // owner 2026-12-18: "next" after the asked part means go on (it was answered "finished" and nothing was read)
            if (r.Cursor > r.End || r.Cursor >= pages.Count) return new DocStep(null, null, r.LastFrom < 0 ? 0 : pages[r.LastFrom].Number, r.LastTo < 0 ? 0 : pages[r.LastTo].Number, true, 0, 0, pages[^1].Number, unit);
            from = r.Cursor; last = from; var chars = pages[from].Text.Length;
            while (last + 1 <= r.End && last + 1 < pages.Count && last - from + 1 < StepPages && chars + pages[last + 1].Text.Length <= StepChars && !LooksLikeChapterStart(pages[last + 1].Text)) { last++; chars += pages[last].Text.Length; }
        }
        var text = string.Join("\n\n", Enumerable.Range(from, last - from + 1).Select(i => $"[{unit} {pages[i].Number}]\n" + Cut(pages[i].Text, PageCut)));
        string summary; lock (_guideLock) summary = r.Summary;
        var req = new ModelRequest(TeacherSystem(lang),
            (summary.Length > 0 ? "Earlier in this reading (only for continuity, do not repeat it):\n" + summary + "\n\n" : "")
            + $"{unit}s {pages[from].Number}-{pages[last].Number} of {pages[^1].Number} of \"{Path.GetFileNameWithoutExtension(r.File)}\":\n<<<\n{text}\n>>>\nJSON:", 700);
        var raw = await AskModelAsync(req, ct).ConfigureAwait(false);
        if (raw is null) return new DocStep(null, "the model did not answer");
        var (spoken, notes) = ParseNotes(raw, $"{unit}s {pages[from].Number}-{pages[last].Number}");
        DocStep result;
        lock (_guideLock)
        {
            r.LastFrom = from; r.LastTo = last; r.Cursor = last + 1;
            r.Summary = Cut((r.Summary + " " + Cut(spoken, 280)).Trim(), 700, tail: true);
            var done = r.Cursor > r.End || r.Cursor >= pages.Count;
            var nf = done ? 0 : pages[r.Cursor].Number;
            var nt = done ? 0 : pages[NextEnd(r)].Number;
            if (notes is not null) r.Covered.Add($"[{unit}s {pages[from].Number}-{pages[last].Number}] {notes.Title}: {string.Join("; ", notes.Points)}" + (notes.Easy.Length > 0 ? " (easy: " + notes.Easy + ")" : ""));
            else r.Covered.Add($"[{unit}s {pages[from].Number}-{pages[last].Number}] {Cut(spoken, 300)}");
            result = new DocStep(spoken.Trim(), null, pages[from].Number, pages[last].Number, done, nf, nt, pages[^1].Number, unit, notes);
            r.Parts.Add(new LiveDocMemory.PartDto(from, last, result)); r.View = r.Parts.Count - 1;
        }
        SaveMemory(r);
        return result;
    }

    public async Task<(string? Answer, string? Why)> AskAsync(ScreenContext? ctx, string question, LanguageCode lang, CancellationToken ct)
    {
        var (r, why) = await EnsureReadingAsync(ctx, ct).ConfigureAwait(false);
        if (r is null) return (null, why);
        var pages = r.Paging.Pages; var unit = r.Paging.Unit ?? "part";
        // English keywords for a Hinglish / Hindi question (the book is usually English); the question's own long words count too
        // the question's own long words first (no model call: "tokenizer kya hota hai" finds "tokenizer" at once); only when no page holds them,
        // one model call turns a Hinglish / Hindi question into English keywords
        List<int> Score(IEnumerable<string> words)
        {
            var kw = words.Select(k => k.ToLowerInvariant()).Distinct().ToList();
            return pages.Select((p, i) => (i, score: kw.Count(k => p.Text.Contains(k, StringComparison.OrdinalIgnoreCase)) * 100 + kw.Sum(k => Math.Min(20, Count(p.Text, k)))))
                .Where(x => x.score > 0).OrderByDescending(x => x.score).Take(3).Select(x => x.i).ToList();
        }
        var scored = Score(NonWord().Split(question.ToLowerInvariant()).Where(t => t.Length > 3 && !Filler.Contains(t)));
        if (scored.Count == 0)
        {
            var kwRaw = await AskModelAsync(new ModelRequest("Give up to 6 short English search keywords (single words or short phrases) that would appear in a book page answering the person's question. Answer ONLY the keywords, comma separated, lowercase.", question, 60), ct).ConfigureAwait(false);
            if (kwRaw is not null) scored = Score(kwRaw.Split(new[] { ',', '\n', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Where(k => k.Length is > 2 and < 40).Take(8));
        }
        int lf, lt; lock (_guideLock) { lf = r.LastFrom; lt = r.LastTo; }
        var chosen = new List<int>();
        if (lf >= 0) for (var i = Math.Max(lf, lt - 1); i <= lt; i++) chosen.Add(i);   // the part she just explained (its last pages)
        foreach (var i in scored) if (!chosen.Contains(i)) chosen.Add(i);
        if (chosen.Count == 0) return (null, "I could not find that in the document's pages");
        var budget = AskChars; var sb = new System.Text.StringBuilder();
        foreach (var i in chosen.OrderBy(x => x))
        {
            var part = Cut(pages[i].Text, Math.Min(2800, budget));
            if (part.Length == 0) break;
            sb.Append($"[{unit} {pages[i].Number}]\n").Append(part).Append("\n\n"); budget -= part.Length; if (budget <= 200) break;
        }
        string covered; lock (_guideLock) covered = string.Join("\n", r.Covered.TakeLast(14));
        var a = await AskModelAsync(new ModelRequest(AskerSystem(lang), (covered.Length > 0 ? "What was already explained in this session (your own notes):\n" + Cut(covered, 2600, tail: true) + "\n\n" : "") + $"Question: {question}\nPages:\n<<<\n{sb}>>>\nAnswer:", 420), ct).ConfigureAwait(false);
        return a is null ? (null, "the model did not answer") : (a.Trim(), null);
    }

    // ---- helpers
    private async Task<(Reading? R, string? Why)> EnsureReadingAsync(ScreenContext? ctx, CancellationToken ct)
    {
        var file = FindFile(ctx);
        lock (_guideLock)
        {
            if (_reading is { } cur && (file is null || string.Equals(cur.File, file, StringComparison.OrdinalIgnoreCase))) return (cur, null);
        }
        if (file is null) return (null, "I could not find which file this window shows (no file address on screen and no matching document in Downloads, Documents or Desktop)");
        if (DocumentReadHandler.Refusal(file, _dataRoot) is { } refusal) return (null, refusal);
        var paging = await Task.Run(() => DocumentPages.Read(file, ct), ct).ConfigureAwait(false);
        if (!paging.HasText) return (null, paging.Why ?? "the file had no readable text");
        var created = new Reading { File = file, Paging = paging, Cursor = 0, End = paging.Pages.Count - 1 };
        // keep is ON and this file was taught before: its memory comes back (the parts already explained answer "back" / "again" / "next" without the model)
        if (Memory.Keep && Memory.Load(file) is { } old && old.Pages == paging.Pages.Count)
        {
            created.Parts.AddRange(old.Parts); created.Summary = old.Summary; created.View = created.Parts.Count - 1;
            if (created.Parts.Count > 0) { created.LastFrom = created.Parts[^1].FromIdx; created.LastTo = created.Parts[^1].ToIdx; created.Cursor = created.LastTo + 1; }
        }
        lock (_guideLock) { _reading = created; }
        return (created, null);
    }

    /// <summary>(start index, end index, why-not, plain "next"). Start null = keep going from the cursor.</summary>
    private (int? Start, int? End, string? Why, bool IsNext) Resolve(string request, Reading r)
    {
        var pages = r.Paging.Pages; var q = request.ToLowerInvariant();
        int IndexOf(int number) => pages.ToList().FindIndex(p => p.Number == number);
        var fc = FirstChapters().Match(q);
        if (fc.Success)
        {
            var n = ChapterCount(fc.Groups[1].Value);
            var s = HeadingIndex(pages, 1); if (s < 0) return (null, null, "I could not find the heading of chapter 1 in this file", false);
            var e = HeadingIndex(pages, n + 1);
            return (s, e < 0 ? pages.Count - 1 : e - 1, null, false);
        }
        var ch = ChapterRange().Match(q);
        if (ch.Success)
        {
            var a = int.Parse(ch.Groups[1].Value); var b = ch.Groups[2].Success ? int.Parse(ch.Groups[2].Value) : a; if (b < a) (a, b) = (b, a);
            var s = HeadingIndex(pages, a);
            if (s < 0) return (null, null, $"I could not find the heading of chapter {a} in this file's text", false);
            var e = HeadingIndex(pages, b + 1);
            return (s, e < 0 ? pages.Count - 1 : Math.Max(s, e - 1), null, false);
        }
        var pr = PageRange().Match(q); var after = PageRangeAfter().Match(q);
        if (pr.Success || after.Success)
        {
            var g = pr.Success ? pr : after;
            var a = int.Parse(g.Groups[1].Value); var b = g.Groups[2].Success ? int.Parse(g.Groups[2].Value) : a; if (b < a) (a, b) = (b, a);
            var s = IndexOf(a);
            if (s < 0) return (null, null, $"this file has no page {a} (it ends at {pages[^1].Number})", false);
            var e = IndexOf(b); if (e < 0) e = pages.Count - 1;
            return (s, e, null, false);
        }
        return (null, null, null, NextWords().IsMatch(q) || q.Trim().Length == 0);
    }

    private static int ChapterCount(string w) => w.ToLowerInvariant() switch
    {
        "one" or "ek" => 1, "two" or "do" => 2, "three" or "teen" => 3, "four" or "char" or "chaar" => 4, "five" or "paanch" => 5, var d when int.TryParse(d, out var n) => Math.Clamp(n, 1, 50), _ => 1,
    };

    [GeneratedRegex(@"^\s*(?:chapter|ch\.?|adhyay|अध्याय)\s*0*(\d{1,3})\b[^\n]*", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Multiline)]
    private static partial Regex ChapterLine();

    private static int HeadingIndex(IReadOnlyList<DocumentPage> pages, int n)
    {
        for (var i = 0; i < pages.Count; i++)
        {
            var head = Cut(pages[i].Text, 160);
            foreach (Match m in ChapterLine().Matches(head))
            {
                if (!int.TryParse(m.Groups[1].Value, out var num) || num != n) continue;
                var line = m.Value.Trim();
                if (line.Contains("....") || Regex.IsMatch(line, @"\s\d{1,4}$") && line.Length > 14) continue;   // a table-of-contents line
                return i;
            }
        }
        return -1;
    }

    private static bool LooksLikeChapterStart(string text)
    {
        foreach (Match m in ChapterLine().Matches(Cut(text, 160)))
        {
            var line = m.Value.Trim();
            if (!line.Contains("....") && !(Regex.IsMatch(line, @"\s\d{1,4}$") && line.Length > 14)) return true;
        }
        return false;
    }

    private static int NextEnd(Reading r)
    {
        var pages = r.Paging.Pages; var from = r.Cursor; var last = from; var chars = pages[from].Text.Length;
        while (last + 1 <= r.End && last + 1 < pages.Count && last - from + 1 < StepPages && chars + pages[last + 1].Text.Length <= StepChars && !LooksLikeChapterStart(pages[last + 1].Text)) { last++; chars += pages[last].Text.Length; }
        return last;
    }

    private async Task<string?> AskModelAsync(ModelRequest req, CancellationToken ct)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(_options.CallTimeout);
            try
            {
                var a = await _model(req, timeout.Token).ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(a)) return a.Trim();
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception) { /* one more try */ }
            await Task.Delay(TimeSpan.FromSeconds(3), ct).ConfigureAwait(false);
        }
        return null;
    }

    private static string LangLine(LanguageCode l) => l switch
    {
        LanguageCode.English => "Answer in simple English.",
        LanguageCode.Hindi => "Answer in simple Hindi (Devanagari).",
        _ => "Answer in Hinglish: simple Hindi written in Roman letters, the way people talk (technical terms in English).",
    };

    private static string TeacherSystem(LanguageCode l) =>
        "You are Vaani, a woman, a patient teacher who turns the pages given into EASY NOTES for a student (not a reading of the book). Answer ONLY one JSON object: " +
        "{\"title\":\"the chapter / section name, max 8 words\",\"points\":[3 to 5 key points, each max 14 words, plain words, one idea each],\"easy\":\"ONE everyday example or analogy that makes the main idea simple, max 25 words\",\"diagram\":null OR {\"title\":\"max 5 words\",\"nodes\":[3 to 6 box labels, each max 3 words, in the order the steps follow each other],\"example\":\"ONE concrete example going through those boxes, max 14 words, e.g. what a real input becomes at the end\"},\"spoken\":\"one short spoken sentence PER point, in the same order, then one sentence for the diagram when there is one, then one for the easy example; no markdown\"}. " +
        "Give a diagram ONLY when the pages describe a process, a flow or the parts of something that a teacher would draw on the blackboard (otherwise null); the boxes come from the text, never invented; the example is an everyday sample, not a new fact. " +
        "Use ONLY what the pages say (the example may be an everyday picture of it, never a new fact). Do not repeat what the earlier summary already said. If the pages are mostly a table of contents, figure captions or blank, say that in 'spoken' and give an empty points list. " +
        "All the text values are in the person's language: " + LangLine(l);

    /// <summary>The model's JSON as (spoken text, notes). A reply that is not that JSON is used as plain spoken text with no card (never invented notes).</summary>
    private static (string Spoken, LiveNotes? Notes) ParseNotes(string raw, string pages)
    {
        try
        {
            var a = raw.IndexOf('{'); var b = raw.LastIndexOf('}');
            if (a < 0 || b <= a) return (raw, null);
            using var doc = System.Text.Json.JsonDocument.Parse(raw[a..(b + 1)]);
            var root = doc.RootElement;
            string Str(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String ? (v.GetString() ?? "").Trim() : "";
            var spoken = Str("spoken");
            var points = root.TryGetProperty("points", out var p) && p.ValueKind == System.Text.Json.JsonValueKind.Array
                ? p.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => (e.GetString() ?? "").Trim()).Where(s => s.Length > 0).Take(5).ToList() : new List<string>();
            if (spoken.Length == 0) return (raw, null);
            var title = Str("title"); var easy = Str("easy");
            LiveDiagram? diagram = null;
            if (root.TryGetProperty("diagram", out var dg) && dg.ValueKind == System.Text.Json.JsonValueKind.Object && dg.TryGetProperty("nodes", out var nd) && nd.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                var nodes = nd.EnumerateArray().Where(e => e.ValueKind == System.Text.Json.JsonValueKind.String).Select(e => Cut((e.GetString() ?? "").Trim(), 24)).Where(s => s.Length > 0).Take(6).ToList();
                if (nodes.Count >= 3) diagram = new LiveDiagram(dg.TryGetProperty("title", out var dt) && dt.ValueKind == System.Text.Json.JsonValueKind.String ? Cut((dt.GetString() ?? "").Trim(), 40) : "", nodes,
                    dg.TryGetProperty("example", out var ex) && ex.ValueKind == System.Text.Json.JsonValueKind.String ? Cut((ex.GetString() ?? "").Trim(), 90) : "", nodes.Count);   // fewer than 3 boxes is no diagram
            }
            return (spoken, points.Count == 0 && easy.Length == 0 && diagram is null ? null : new LiveNotes(title, points, easy, pages, diagram));
        }
        catch (System.Text.Json.JsonException) { return (raw, null); }
    }
    private static string AskerSystem(LanguageCode l) =>
        "You are Vaani, a woman, answering the person's question about a document, aloud. Use ONLY the pages given: at most 6 short spoken sentences, no markdown, and say which page number(s) the answer comes from. " +
        "If the pages do not hold the answer, say so plainly in one sentence (never guess). " + LangLine(l);

    private static int Count(string text, string k) { var n = 0; var i = 0; while (n < 20 && (i = text.IndexOf(k, i, StringComparison.OrdinalIgnoreCase)) >= 0) { n++; i += k.Length; } return n; }
    private static string Cut(string s, int n, bool tail = false) => s.Length <= n ? s : tail ? s[^n..] : s[..n];
}
