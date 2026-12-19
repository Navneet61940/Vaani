// Owner QA 2026-12-18: Live Mode must READ and EXPLAIN the document in front of her (a PDF in Chrome), not answer from the window title.
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Tests.Actions;
using VAANI.Wiring.LiveMode;
using Xunit;

namespace VAANI.Tests.LiveMode;

public class LiveDocumentTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-livedoc-" + Guid.NewGuid().ToString("N")[..8]);
    public LiveDocumentTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static ScreenContext Window(string title, params string[] itemTexts) =>
        new(new ScreenWindow(title, "chrome", new ScreenRect(0, 0, 800, 600)),
            itemTexts.Select((t, i) => new ScreenItem("i" + i, t, new ScreenRect(10, 10 + i * 20, 300, 18), "Edit", ScreenItem.SrcUia)).ToList());

    private LiveDocumentReader Reader(Func<ModelRequest, CancellationToken, Task<string>>? model = null) =>
        new(model ?? ((_, _) => Task.FromResult("answer")), Path.Combine(_dir, "vaani-data"), new[] { _dir });

    [Fact]
    public void The_file_is_found_from_the_address_bar_title_and_plain_paths()
    {
        var pdf = Path.Combine(_dir, "Hands-On-Large-Language-Models.pdf"); File.WriteAllText(pdf, "x");
        var r = Reader();
        var url = "file:///" + pdf.Replace('\\', '/').Replace(" ", "%20");
        Assert.Equal(pdf, r.FindFile(Window("whatever - Google Chrome", url)));                                   // address bar
        Assert.Equal(pdf, r.FindFile(Window("Hands-On Large Language Models - Google Chrome")));                 // title -> the one matching file
        Assert.Equal(pdf, r.FindFile(Window("Hands-On-Large-Language-Models.pdf - Adobe Acrobat")));            // title with the file name
        Assert.Equal(pdf, r.FindFile(Window("Hands-On-Large-Language-Models.pdf - Personal - Microsoft\u200B Edge")));    // Edge: profile name + hidden zero-width space (owner QA 2026-12-19)
        Assert.Equal(pdf, r.FindFile(Window("Reader", "Opened: " + pdf)));                                      // a path shown as text
    }

    [Fact]
    public void Nothing_is_guessed_for_a_title_that_matches_no_file_or_two_files()
    {
        File.WriteAllText(Path.Combine(_dir, "Sales Report 2026.pdf"), "x");
        File.WriteAllText(Path.Combine(_dir, "Sales Report 2026.docx"), "x");
        var r = Reader();
        Assert.Null(r.FindFile(Window("WhatsApp - Google Chrome")));
        Assert.Null(r.FindFile(Window("Sales Report 2026 - Google Chrome")));   // two equally good files: ambiguous, so not guessed
        Assert.Null(r.FindFile(ScreenContext.Failure("no window")));
    }

    [Fact]
    public async Task Explain_reads_the_whole_file_and_returns_the_models_answer_or_an_honest_reason()
    {
        var txt = Path.Combine(_dir, "Rivers Notes.txt"); File.WriteAllText(txt, "The Ganga is a river. The Yamuna is a river.");
        var asked = new List<string>();
        var r = Reader((rq, _) => { asked.Add(rq.Prompt); return Task.FromResult("Ganga aur Yamuna nadiyan hain."); });
        var ok = await r.ExplainAsync(Window("Rivers Notes - Notepad"), "isko hindi me explain karo", LanguageCode.Hinglish, null, default);
        Assert.True(ok.Why is null, "why: " + ok.Why); Assert.Equal("Ganga aur Yamuna nadiyan hain.", ok.Answer);
        Assert.Contains(asked, p => p.Contains("Ganga"));                                   // the model saw the FILE's text, not the title
        var no = await r.ExplainAsync(Window("Unknown - Google Chrome"), "explain", LanguageCode.English, null, default);
        Assert.Null(no.Answer); Assert.Contains("could not find which file", no.Why);
    }

    // ---- guided reading: one part at a time, the chapters the person named, questions in between
    private string MakeBook()
    {
        var path = Path.Combine(_dir, "Little Book.pdf");
        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        void Page(string head, string body) { var p = b.AddPage(595, 842); p.AddText(head, 14, new UglyToad.PdfPig.Core.PdfPoint(40, 780), font); p.AddText(body, 11, new UglyToad.PdfPig.Core.PdfPoint(40, 740), font); }
        Page("Contents", "Alpha overview and Beta models and Gamma end");
        Page("Chapter 1 Alpha", "Alpha text about rivers and mountains.");
        Page("Rivers continue", "More about rivers, still chapter one.");
        Page("Chapter 2 Beta", "Beta text: attention lets a model weigh words.");
        Page("Beta details", "Attention uses queries and keys.");
        Page("Chapter 3 Gamma", "Gamma text, the last part.");
        File.WriteAllBytes(path, b.Build());
        return path;
    }

    private static (List<string> Calls, Func<ModelRequest, CancellationToken, Task<string>> Model) Spy(string answer = "Samjhaya.")
    {
        var calls = new List<string>();
        return (calls, (rq, _) => { lock (calls) calls.Add(rq.System + "\n" + rq.Prompt); return Task.FromResult(rq.System.StartsWith("Give up to 6") ? "attention, queries" : answer); });
    }

    [Fact]
    public async Task A_named_chapter_is_read_alone_and_the_reading_stops_at_its_end()
    {
        MakeBook(); var (calls, model) = Spy(); var r = Reader(model);
        var step = await r.ReadStepAsync(Window("Little Book - Google Chrome"), "chapter 2 samjhao", LanguageCode.Hinglish, default);
        Assert.True(step.Why is null, step.Why);
        Assert.Equal((4, 5), (step.From, step.To)); Assert.True(step.Finished);                         // chapter 2 = pages 4-5; chapter 3 is NOT read
        Assert.Single(calls); Assert.Contains("Beta text", calls[0]); Assert.DoesNotContain("Gamma", calls[0]); Assert.DoesNotContain("Alpha text", calls[0]);
        var more = await r.ReadStepAsync(Window("Little Book - Google Chrome"), "next", LanguageCode.Hinglish, default);
        // the asked part ends there; only an explicit "next" goes on past it (owner 2026-12-18: it answered "finished" and read nothing)
        Assert.NotNull(more.Spoken); Assert.Equal(6, more.From); Assert.Equal(2, calls.Count); Assert.Contains("Gamma", calls[1]);
    }

    [Fact]
    public async Task Without_a_range_it_reads_one_part_then_waits_for_next_and_never_crosses_a_chapter_start()
    {
        MakeBook(); var (calls, model) = Spy(); var r = Reader(model); var w = Window("Little Book - Google Chrome");
        var s1 = await r.ReadStepAsync(w, "is pdf ko explain karo", LanguageCode.Hinglish, default);
        Assert.Equal((1, 1), (s1.From, s1.To)); Assert.False(s1.Finished); Assert.Equal(2, s1.NextFrom); Assert.Contains("page 2", r.Status());   // the contents page; chapter 1 starts on page 2
        var s2 = await r.ReadStepAsync(w, "haan aage", LanguageCode.Hinglish, default);
        Assert.Equal((2, 3), (s2.From, s2.To)); Assert.Equal(4, s2.NextFrom);                           // chapter 1 only (page 4 starts chapter 2)
        Assert.Equal(2, calls.Count);
        Assert.Contains("Alpha text", calls[1]); Assert.Contains("Earlier in this reading", calls[1]); Assert.DoesNotContain("Beta text", calls[1]);
    }

    [Fact]
    public async Task Page_ranges_and_missing_things_are_honest()
    {
        MakeBook(); var (calls, model) = Spy(); var r = Reader(model); var w = Window("Little Book - Google Chrome");
        var p = await r.ReadStepAsync(w, "page 2 se 3 padho", LanguageCode.Hinglish, default);
        Assert.Equal((2, 3), (p.From, p.To)); Assert.True(p.Finished);
        var no = await r.ReadStepAsync(w, "chapter 9", LanguageCode.English, default);
        Assert.Null(no.Spoken); Assert.Contains("chapter 9", no.Why);
        var far = await r.ReadStepAsync(w, "page 99", LanguageCode.English, default);
        Assert.Contains("no page 99", far.Why);
    }

    [Fact]
    public async Task A_question_in_between_is_answered_from_the_pages_that_hold_it_with_the_page_numbers()
    {
        MakeBook(); var (calls, model) = Spy("Attention page 5 par hai."); var r = Reader(model); var w = Window("Little Book - Google Chrome");
        await r.ReadStepAsync(w, "page 2 se 3", LanguageCode.Hinglish, default);
        var a = await r.AskAsync(w, "attention kya hota hai", LanguageCode.Hinglish, default);
        Assert.Equal("Attention page 5 par hai.", a.Answer); Assert.Null(a.Why);
        var ask = calls.Last(); Assert.Contains("[page 5]", ask); Assert.Contains("queries and keys", ask); Assert.Contains("Question: attention kya hota hai", ask);
        var none = await Reader((rq, _) => Task.FromResult(rq.System.StartsWith("Give up to 6") ? "zebra" : "x")).AskAsync(Window("Rivers Notes - Notepad"), "zebra", LanguageCode.English, default);
        Assert.Null(none.Answer);                                                                       // (no such file here: an honest reason, never an invented answer)
        Assert.NotNull(none.Why);
    }

    // ---- the live loop
    private sealed class Docs : ILiveDocReader
    {
        public readonly List<string> Asked = new(); public DocStep Step = new("Yeh kitaab LLM ke baare mein hai.", null, 1, 3, false, 4, 6, 598, "page"); public (string?, string?) Answer = ("Page 5 par hai.", null);
        public Task<(string? Answer, string? Why)> ExplainAsync(ScreenContext? ctx, string question, LanguageCode lang, Action<string>? progress, CancellationToken ct) => Task.FromResult<(string?, string?)>((null, "not used"));
        public Task<DocStep> ReadStepAsync(ScreenContext? ctx, string request, LanguageCode lang, CancellationToken ct) { lock (Asked) Asked.Add("read:" + request); return Task.FromResult(Step); }
        public Task<(string? Answer, string? Why)> AskAsync(ScreenContext? ctx, string question, LanguageCode lang, CancellationToken ct) { lock (Asked) Asked.Add("ask:" + question); return Task.FromResult<(string?, string?)>(Answer); }
        public string? Status() => "Book.pdf: just explained pages 1-3 of 598; next is page 4";
    }
    private sealed class Scr : IScreenContextSource { public Task<ScreenContext?> ReadAsync(CancellationToken ct) => Task.FromResult<ScreenContext?>(Window("Book - Google Chrome")); }
    private sealed class Talker : ILiveSpeaker
    {
        public readonly List<string> Said = new(), Posted = new();
        public readonly List<LiveNotes?> Shown = new();
        public void ShowNotes(LiveNotes? n) { lock (Said) Shown.Add(n); }
        public void Say(string t, LanguageCode l) { lock (Said) Said.Add(t); }
        public void Post(string t, LanguageCode l) { lock (Said) Posted.Add(t); }
    }
    private sealed class NoAct : ILiveActor
    {
        public readonly List<string> Did = new();
        public Task<LiveActResult> ActAsync(LiveStep s, ScreenContext? c, CancellationToken ct) { lock (Did) Did.Add(s.Do + ":" + (s.Name ?? s.Chord ?? s.Text)); return Task.FromResult(new LiveActResult(true, "ok")); }
    }

    private static async Task<(Talker Speaker, string Prompt)> RunAsync(ILiveDocReader? docs, string json, string said = "is pdf ko explain karo", int sayCount = 2)
    {
        var session = new LiveSession(new FixedClock(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero))); session.Start();
        var say = new Talker(); var prompt = "";
        var ctl = new LiveController(session, new Scr(), (rq, _) => { prompt = rq.System + "\n" + rq.Prompt; return Task.FromResult(json); }, new NoAct(), say, null, null, docs);
        ctl.OnUtterance(said, LanguageCode.Hinglish, 0.95);
        await ctl.WhenIdleAsync();
        for (var i = 0; i < 80 && say.Said.Count < sayCount; i++) await Task.Delay(50);   // the part is read apart from the loop (it arrives a moment later)
        return (say, prompt);
    }

    [Fact]
    public async Task The_explain_step_speaks_one_part_then_asks_for_the_next_and_posts_it_to_the_chat()
    {
        var docs = new Docs();
        var (say, prompt) = await RunAsync(docs, "{\"do\":\"explain_document\",\"text\":\"chapter 2\",\"say\":\"padh rahi hoon\"}");
        Assert.Equal(new[] { "read:chapter 2" }, docs.Asked);
        Assert.DoesNotContain("padh rahi hoon", say.Said);   // the model's filler is not spoken (it was cut off by the answer and said again)
        Assert.StartsWith("Yeh kitaab LLM ke baare mein hai.", say.Said[0]); Assert.Contains("page 4 se 6", say.Said[0]);   // she asks whether to go on
        Assert.Single(say.Posted); Assert.Contains("Yeh kitaab", say.Posted[0]);
        Assert.Contains("document", prompt); Assert.Contains("just explained pages 1-3 of 598", prompt);          // the model sees where the reading stands
    }

    [Fact]
    public async Task A_question_in_between_goes_to_doc_ask_and_the_answer_is_spoken_and_posted()
    {
        var docs = new Docs();
        var (say, _) = await RunAsync(docs, "{\"do\":\"doc_ask\",\"text\":\"attention kya hai\",\"say\":\"dekhti hoon\"}", "attention kya hai", 2);
        Assert.Equal(new[] { "ask:attention kya hai" }, docs.Asked);
        Assert.Equal(new[] { "dekhti hoon", "Page 5 par hai." }, say.Said); Assert.Equal(new[] { "Page 5 par hai." }, say.Posted);
    }

    [Fact]
    public async Task A_part_that_cannot_be_read_is_said_honestly_and_no_reader_is_said_too()
    {
        var (say, _) = await RunAsync(new Docs { Step = new DocStep(null, "no file") }, "{\"do\":\"explain_document\",\"say\":\"padh rahi hoon\"}");
        Assert.Contains(say.Said, s => s.Contains("no file")); Assert.DoesNotContain(say.Said, s => s.Contains("kitaab"));
        var (say2, _) = await RunAsync(null, "{\"do\":\"explain_document\",\"say\":\"padh rahi hoon\"}");
        Assert.Contains(say2.Said, s => s.Contains("juda nahi"));
    }

    [Fact]
    public async Task She_scrolls_the_viewer_to_the_page_she_explains_and_draws_nothing()
    {
        var session = new LiveSession(new FixedClock(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero))); session.Start();
        var say = new Talker(); var act = new NoAct();
        var docs = new Docs { Step = new DocStep("Chapter 2 ki shuruaat.", null, 67, 70, false, 71, 74, 598, "page") };
        var ctl = new LiveController(session, new Scr(), (_, _) => Task.FromResult("{\"do\":\"explain_document\",\"text\":\"chapter 2\",\"say\":\"padh rahi hoon\"}"), act, say, null, null, docs);
        ctl.OnUtterance("chapter 2 samjhao", LanguageCode.Hinglish, 0.95);
        await ctl.WhenIdleAsync();
        for (var i = 0; i < 80 && say.Said.Count < 1; i++) await Task.Delay(50);
        Assert.Equal(new[] { "focus_window:", "click_named:Page number", "hotkey:ctrl+a", "type:67", "hotkey:enter" }, act.Did.Take(5));   // the document window first, then the viewer's page box, nothing else (no drawing, no other clicks)
    }

    private const string NotesJson = "{\"title\":\"Tokens and Embeddings\",\"points\":[\"Tokens are pieces of text\",\"Embeddings are numbers for tokens\"],\"easy\":\"Like Lego bricks for words\",\"spoken\":\"Pehle tokens. Phir embeddings. Lego jaisa socho.\"}";

    [Fact]
    public async Task The_explanation_comes_as_easy_notes_and_everything_explained_is_remembered_for_questions()
    {
        MakeBook(); var prompts = new List<string>();
        var r = Reader((rq, _) => { lock (prompts) prompts.Add(rq.System + "\n" + rq.Prompt); return Task.FromResult(rq.System.Contains("EASY NOTES") ? NotesJson : "Embeddings numbers hain."); });
        var w = Window("Little Book - Google Chrome");
        var step = await r.ReadStepAsync(w, "chapter 2", LanguageCode.Hinglish, default);
        Assert.Equal("Pehle tokens. Phir embeddings. Lego jaisa socho.", step.Spoken);
        Assert.NotNull(step.Notes); Assert.Equal("Tokens and Embeddings", step.Notes!.Title); Assert.Equal(2, step.Notes.Points.Count); Assert.Equal("Like Lego bricks for words", step.Notes.Easy);
        var a = await r.AskAsync(w, "embeddings kya hain", LanguageCode.Hinglish, default);   // page 4 is about "attention", the notes she gave are in her memory
        Assert.Equal("Embeddings numbers hain.", a.Answer);
        Assert.Contains("What was already explained", prompts.Last()); Assert.Contains("Embeddings are numbers for tokens", prompts.Last());
        // a reply that is not the JSON is still spoken, with no invented card
        var plain = await Reader((_, _) => Task.FromResult("Sirf ek seedha jawab.")).ReadStepAsync(Window("Little Book - Google Chrome"), "chapter 2", LanguageCode.Hinglish, default);
        Assert.Equal("Sirf ek seedha jawab.", plain.Spoken); Assert.Null(plain.Notes);
    }

    [Fact]
    public async Task The_notes_card_opens_with_its_title_and_grows_point_by_point_while_she_speaks_and_goes_away_with_live_mode()
    {
        var session = new LiveSession(new FixedClock(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero))); session.Start();
        var say = new Talker(); var act = new NoAct();
        var notes = new LiveNotes("Tokens", new[] { "one", "two" }, "like Lego", "pages 67-68");
        var docs = new Docs { Step = new DocStep("Pehle ek. Phir do.", null, 67, 68, false, 69, 70, 598, "page", notes) };
        var ctl = new LiveController(session, new Scr(), (_, _) => Task.FromResult("{\"do\":\"explain_document\",\"say\":\"padh rahi hoon\"}"), act, say, null, null, docs);
        ctl.OnUtterance("chapter 2 samjhao", LanguageCode.Hinglish, 0.95);
        await ctl.WhenIdleAsync();
        for (var i = 0; i < 160; i++) { lock (say.Said) if (say.Shown.Count >= 4) break; await Task.Delay(50); }
        List<LiveNotes?> shown; lock (say.Said) shown = say.Shown.ToList();
        Assert.Empty(shown[0]!.Points);                                                         // the card opens with the title only
        Assert.Equal(new[] { 1, 2 }, shown.Skip(1).Take(2).Select(n => n!.Points.Count));       // then the points arrive one after the other
        Assert.Equal("like Lego", shown.Where(n => n is not null).Last()!.Easy);                // the easy example last
        Assert.Contains(act.Did, d => d == "type:68");                                          // and the viewer is scrolled on to the second page while she explains
        session.Stop("stopped");
        Assert.Null(say.Shown.Last());                                                          // Live Mode ends: the card is taken away
    }

        [Fact]
    public void The_notes_pad_has_a_header_numbered_points_and_the_easy_example_and_nothing_else()
    {
        var n = new LiveNotes("Tokens and Embeddings", new[] { "Tokens are pieces", "Embeddings are numbers" }, "Like Lego bricks", "pages 67-70");
        var rows = VAANI.Shell.Overlay.LiveNotesOverlay.Rows(n);
        Assert.Equal(new[] { VAANI.Shell.Overlay.PadRowKind.Header, VAANI.Shell.Overlay.PadRowKind.Point, VAANI.Shell.Overlay.PadRowKind.Point, VAANI.Shell.Overlay.PadRowKind.Easy }, rows.Select(r => r.Kind));
        Assert.Equal("Tokens and Embeddings", rows[0].Text); Assert.Equal("pages 67-70", rows[0].Sub);
        Assert.Equal(new[] { 1, 2 }, rows.Where(r => r.Kind == VAANI.Shell.Overlay.PadRowKind.Point).Select(r => r.Number));
        Assert.Equal("Like Lego bricks", rows[^1].Text);
        var title = VAANI.Shell.Overlay.LiveNotesOverlay.Rows(new LiveNotes("", Array.Empty<string>(), "", ""));   // the card opens with a header only
        Assert.Single(title); Assert.Equal("Notes", title[0].Text);
    }

        private static byte[] Png(System.Windows.UIElement ui, double width)
    {
        ui.Measure(new System.Windows.Size(width, double.PositiveInfinity)); ui.Arrange(new System.Windows.Rect(ui.DesiredSize));
        var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)ui.DesiredSize.Width, (int)ui.DesiredSize.Height, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(ui);
        var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
        using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
    }

    [Fact]
    public void The_notes_pad_and_the_blackboard_build_and_render()
    {
        Exception? error = null; byte[]? pad = null, board = null;
        var t = new Thread(() =>
        {
            try
            {
                VAANI.Shell.Overlay.OverlayCardWindow.Animations = false;
                var w = new VAANI.Shell.Overlay.LiveNotesPadWindow();
                w.Render(VAANI.Shell.Overlay.LiveNotesOverlay.Rows(new LiveNotes("Tokens and Embeddings", new[] { "Tokens are small pieces of text a model reads.", "A tokenizer splits text into those pieces.", "Embeddings turn every token into a list of numbers." }, "Think of tokens as Lego bricks and embeddings as each brick's colour and shape.", "pages 67-70")));
                pad = Png((System.Windows.UIElement)w.Content, VAANI.Shell.Overlay.LiveNotesPadWindow.PadWidth + 44); w.Close();
                var b = new VAANI.Shell.Overlay.LiveBlackboardWindow();
                b.Render(new LiveDiagram("How text becomes numbers", new[] { "Text", "Tokenizer", "Tokens", "Embedding", "Model" }, "\"Hello world\" becomes [15496, 995]", 5), null, 0);
                board = Png((System.Windows.UIElement)b.Content, VAANI.Shell.Overlay.LiveBlackboardWindow.BoardWidth + 44); b.Close();
            }
            catch (Exception e) { error = e; }
        });
        t.SetApartmentState(ApartmentState.STA); t.Start(); t.Join(TimeSpan.FromSeconds(30));
        Assert.Null(error); Assert.True(pad is { Length: > 3000 }); Assert.True(board is { Length: > 3000 });
        if (Environment.GetEnvironmentVariable("VAANI_PAD_PNG") is { Length: > 0 } path) { File.WriteAllBytes(path, pad!); File.WriteAllBytes(path.Replace(".png", "_board.png"), board!); }
    }

    [Fact]
    public async Task A_flow_in_the_pages_becomes_a_blackboard_diagram_and_a_non_flow_gets_none()
    {
        MakeBook();
        var json = "{\"title\":\"Beta\",\"points\":[\"a\",\"b\"],\"easy\":\"e\",\"diagram\":{\"title\":\"How it flows\",\"nodes\":[\"Text\",\"Tokenizer\",\"Tokens\",\"Embedding\",\"Model\",\"Output\",\"Seventh\"],\"example\":\"Hello world becomes two token ids\"},\"spoken\":\"Bola.\"}";
        var step = await Reader((_, _) => Task.FromResult(json)).ReadStepAsync(Window("Little Book - Google Chrome"), "chapter 2", LanguageCode.English, default);
        Assert.NotNull(step.Notes?.Diagram); Assert.Equal("How it flows", step.Notes!.Diagram!.Title); Assert.Equal(6, step.Notes.Diagram.Nodes.Count);   // at most six boxes
        Assert.Equal(new[] { "Text", "Tokenizer", "Tokens" }, step.Notes.Diagram.Nodes.Take(3)); Assert.Equal("Hello world becomes two token ids", step.Notes.Diagram.Example); Assert.Equal(6, step.Notes.Diagram.TotalNodes);
        var two = "{\"title\":\"T\",\"points\":[\"a\"],\"easy\":\"\",\"diagram\":{\"title\":\"x\",\"nodes\":[\"A\",\"B\"]},\"spoken\":\"Bola.\"}";
        var s2 = await Reader((_, _) => Task.FromResult(two)).ReadStepAsync(Window("Little Book - Google Chrome"), "chapter 2", LanguageCode.English, default);
        Assert.Null(s2.Notes!.Diagram);                                                          // fewer than three boxes is not a diagram
        var none = "{\"title\":\"T\",\"points\":[\"a\"],\"easy\":\"e\",\"diagram\":null,\"spoken\":\"Bola.\"}";
        Assert.Null((await Reader((_, _) => Task.FromResult(none)).ReadStepAsync(Window("Little Book - Google Chrome"), "chapter 2", LanguageCode.English, default)).Notes!.Diagram);
        var rows = VAANI.Shell.Overlay.LiveNotesOverlay.Rows(step.Notes);
        Assert.Equal(new[] { VAANI.Shell.Overlay.PadRowKind.Header, VAANI.Shell.Overlay.PadRowKind.Point, VAANI.Shell.Overlay.PadRowKind.Point, VAANI.Shell.Overlay.PadRowKind.Easy }, rows.Select(r => r.Kind));   // the pad is notes only: the drawing is the blackboard's
    }

    [Theory]
    [InlineData(3, 1)] [InlineData(4, 2)] [InlineData(6, 2)]
    public void The_blackboard_boxes_stay_inside_the_board_three_to_a_row(int count, int rows)
    {
        var rects = VAANI.Shell.Overlay.LiveBlackboardWindow.NodeRects(count);
        Assert.Equal(count, rects.Count); Assert.Equal(rows, rects.Select(r => r.Y).Distinct().Count());
        Assert.All(rects, r => { Assert.True(r.X >= 0 && r.Right <= VAANI.Shell.Overlay.LiveBlackboardWindow.Inner, r.ToString()); Assert.True(r.Width >= 90); });
    }
    [Theory]
    [InlineData("next", true)] [InlineData("Go on.", true)] [InlineData("haan aage padho", true)] [InlineData("नेक्स्ट", true)] [InlineData("कंटिन्यू", true)] [InlineData("गो ऑन", true)]
    [InlineData("what comes next in chapter 3?", false)] [InlineData("page 90 se 93 samjhao", false)] [InlineData("tokens kya hote hain", false)]
    public async Task A_bare_go_on_is_recognised_in_latin_and_devanagari_but_a_question_or_a_range_is_not(string said, bool expected)
    {
        MakeBook(); var r = Reader((_, _) => Task.FromResult(NotesJson));
        Assert.False(r.IsContinue(said));   // nothing read yet: there is nothing to go on with
        await r.ReadStepAsync(Window("Little Book - Google Chrome"), "is pdf ko explain karo", LanguageCode.Hinglish, default);
        Assert.Equal(expected, r.IsContinue(said));
    }

    [Fact]
    public async Task A_short_spoken_command_below_the_normal_floor_still_reaches_live_mode_but_a_pending_yes_keeps_the_strict_floor()
    {
        var session = new LiveSession(new FixedClock(new DateTimeOffset(2026, 12, 18, 10, 0, 0, TimeSpan.Zero))); session.Start();
        var say = new Talker(); var asked = 0;
        var ctl = new LiveController(session, new Scr(), (_, _) => { asked++; return Task.FromResult("{\"do\":\"say\",\"say\":\"ok\"}"); }, new NoAct(), say, null, null, null);
        ctl.OnUtterance("continue", LanguageCode.Hinglish, 0.50);   // 0.50 is below 0.60 but above the Live floor
        await ctl.WhenIdleAsync();
        Assert.Equal(1, asked); Assert.DoesNotContain(say.Said, x => x.Contains("dobara", StringComparison.OrdinalIgnoreCase));
        ctl.OnUtterance("continue", LanguageCode.Hinglish, 0.30);   // below the Live floor: she asks to say it again, no model call
        await ctl.WhenIdleAsync();
        Assert.Equal(1, asked); Assert.NotEmpty(say.Said);
    }
}