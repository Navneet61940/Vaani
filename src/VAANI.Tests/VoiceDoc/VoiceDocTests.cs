// Owner 2026-12-15 voice document mode: read_aloud (pieces, pages, cursor, explain, stop), screen_scroll (direct scroll Level 2, key fallback asked),
// open_file, the per-turn offers (pending state for short follow-ups) and the catalogue entries. Fakes at the edges only (window view, model, opener).
using System.Runtime.CompilerServices;
using VAANI.App.Work;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Tests.BrainConversation;
using VAANI.Wiring.Actions;
using VAANI.Wiring.VoiceDoc;
using VAANI.Windows;
using Xunit;

namespace VAANI.Tests.VoiceDoc;

internal sealed class FakeWindowView : IWindowView
{
    public readonly List<(ScrollMove Move, int Times)> Scrolls = new();
    public Func<ScrollMove, int, ScrollResult> OnScroll = (_, _) => new ScrollResult(true, "Notes", "notes", 10, 30, true, ScrollFailure.None, null, true);
    public readonly Queue<VisibleText> Texts = new();
    public bool Keyboard = true;
    public Task<ScrollResult> ScrollAsync(ScrollMove move, int times, CancellationToken ct) { Scrolls.Add((move, times)); return Task.FromResult(OnScroll(move, times)); }
    public Task<VisibleText> VisibleTextAsync(CancellationToken ct) => Task.FromResult(Texts.Count > 0 ? Texts.Dequeue() : new VisibleText(true, "Notes", "notes", "", "uia-visible", null));
    public Task<bool> HasKeyboardAsync(CancellationToken ct) => Task.FromResult(Keyboard);
}

internal sealed class KeyScreen : IScreenControlBackend
{
    public readonly List<string> Chords = new();
    public Task<ScreenControlOutcome> ClickAtAsync(int x, int y, bool a, bool d, string? p, CancellationToken ct) => throw new InvalidOperationException("no click here");
    public Task<ScreenControlOutcome> TypeTextAsync(string t, bool a, bool d, string? p, CancellationToken ct) => throw new InvalidOperationException("no typing here");
    public Task<ScreenControlOutcome> HotkeyAsync(string chord, bool approved, bool dryRun, string? pin, CancellationToken ct)
    {
        Chords.Add(chord);
        return Task.FromResult(new ScreenControlOutcome(approved, "hotkey", dryRun, "Old Viewer", approved ? "pressed " + chord : "not approved", DateTimeOffset.UtcNow));
    }
}

public sealed class VoiceDocTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-voicedoc-" + Guid.NewGuid().ToString("N"));
    private readonly ManualTimeProvider _clock = new();

    public VoiceDocTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch (Exception) { } }

    private static ActionRequest Req(string action, string target = "", params (string K, string V)[] args) =>
        new(action, target, args.ToDictionary(a => a.K, a => a.V));

    private static string Para(string word, int n) => string.Join(" ", Enumerable.Range(1, n).Select(i => $"{word}{i}")) + ".";

    private string WriteText(string name, string text) { var p = Path.Combine(_dir, name); File.WriteAllText(p, text); return p; }

    // ------------------------------------------------------------------------------------------------------------ pieces / pages

    [Fact]
    public void Pieces_keep_every_word_never_mix_pages_and_cut_long_paragraphs_at_sentences()
    {
        var text = Para("alpha", 30) + "\n\n" + Para("beta", 30) + "\n\n" + string.Join(" ", Enumerable.Range(1, 40).Select(i => $"Sentence number {i} is here.")) + "\n\nShort end.";
        var pieces = ReadAloudParts.Pieces(text, 300).ToList();
        Assert.True(pieces.Count >= 4);
        Assert.All(pieces, p => Assert.True(p.Length <= 300, p.Length.ToString()));
        Assert.Equal(string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), string.Join(" ", string.Join(" ", pieces).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)));
        Assert.All(pieces.Where(p => p.Contains("Sentence")), p => Assert.EndsWith(".", p.Trim()));   // cut at a sentence end

        var paging = new DocumentPaging(new[] { new DocumentPage(1, "Page one text."), new DocumentPage(2, ""), new DocumentPage(3, "Page three text.") }, "page", "pdf", null);
        var parts = ReadAloudParts.Build(paging);
        Assert.Equal(new int?[] { 1, 3 }, parts.Select(p => p.Page).ToArray());   // an empty page gives no piece, numbers stay the file's
    }

    [Fact]
    public void After_a_page_down_only_the_lines_that_came_into_view_are_new()
    {
        Assert.Equal("d\ne", ReadAloudParts.NewLines("a\nb\nc", "b\nc\nd\ne"));
        Assert.Equal("x\ny", ReadAloudParts.NewLines("a\nb", "x\ny"));
        Assert.Equal("", ReadAloudParts.NewLines("a\nb", "a\nb"));
    }

    [Fact]
    public void Slide_and_sheet_markers_become_pages_and_a_real_pdf_keeps_its_page_numbers()
    {
        var split = DocumentPages.Split("[slide 1]\nIntro\n[slide 2]\nResults\n");
        Assert.NotNull(split);
        Assert.Equal("slide", split!.Value.Unit);
        Assert.Equal(new[] { 1, 2 }, split.Value.Pages.Select(p => p.Number));
        Assert.Equal("Results", split.Value.Pages[1].Text);
        var sheets = DocumentPages.Split("[sheet Sales]\na,b\n[sheet Costs]\nc,d")!;
        Assert.Equal("Costs", sheets.Value.Pages[1].Label);

        var pdf = Path.Combine(_dir, "three.pdf");
        var b = new UglyToad.PdfPig.Writer.PdfDocumentBuilder();
        var font = b.AddStandard14Font(UglyToad.PdfPig.Fonts.Standard14Fonts.Standard14Font.Helvetica);
        b.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("First page about rivers", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        b.AddPage(UglyToad.PdfPig.Content.PageSize.A4);   // a blank page
        b.AddPage(UglyToad.PdfPig.Content.PageSize.A4).AddText("Third page about mountains", 12, new UglyToad.PdfPig.Core.PdfPoint(50, 700), font);
        File.WriteAllBytes(pdf, b.Build());
        var paging = DocumentPages.Read(pdf);
        Assert.Equal("page", paging.Unit);
        Assert.Equal(new[] { 1, 2, 3 }, paging.Pages.Select(p => p.Number));
        Assert.Contains("rivers", paging.Pages[0].Text);
        Assert.Equal("", paging.Pages[1].Text);
        Assert.Contains("mountains", paging.Pages[2].Text);
    }

    // ------------------------------------------------------------------------------------------------------------ read_aloud

    private (ReadAloudHandler H, ReadAloudSessions S, List<ModelRequest> Calls, FakeWindowView View) Reader(string? dataRoot = null, int partChars = 200,
        Func<string, CancellationToken, DocumentPaging>? pages = null, string answer = "Iska matlab yeh hai ki nadiyan pahadon se nikalti hain.")
    {
        var sessions = new ReadAloudSessions(dataRoot ?? Path.Combine(_dir, "data"), _clock);
        var calls = new List<ModelRequest>();
        var view = new FakeWindowView();
        var services = new ReadAloudServices
        {
            Sessions = sessions, Window = view, DataRoot = Path.Combine(_dir, "vaani-data"), PartChars = partChars,
            Model = (r, ct) => { calls.Add(r); return Task.FromResult("<think>x</think>" + answer); },
        };
        if (pages is not null) services = new ReadAloudServices { Sessions = sessions, Window = view, DataRoot = services.DataRoot, PartChars = partChars, Model = services.Model, ReadPages = pages };
        return (new ReadAloudHandler(services), sessions, calls, view);
    }

    private string ThreeParts() => WriteText("notes.txt", Para("one", 25) + "\n\n" + Para("two", 25) + "\n\n" + Para("three", 25));

    [Fact]
    public async Task A_file_is_read_aloud_piece_by_piece_and_short_follow_ups_need_no_file_name()
    {
        var file = ThreeParts();
        var (h, s, _, _) = Reader();
        var first = await h.RunAsync(Req("read_aloud", file), false, LanguageCode.Hinglish, default);
        Assert.True(first.Succeeded);
        Assert.StartsWith("notes.txt padh kar suna rahi hoon (3 hisse)", first.Spoken);
        Assert.Contains("one1 ", first.Spoken);
        Assert.DoesNotContain("two1", first.Spoken);

        var next = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.Hinglish, default);
        Assert.StartsWith("two1 ", next.Spoken);
        var back = await h.RunAsync(Req("read_aloud", "", ("do", "back")), false, LanguageCode.Hinglish, default);
        Assert.StartsWith("one1 ", back.Spoken);
        var again = await h.RunAsync(Req("read_aloud", "", ("do", "repeat")), false, LanguageCode.Hinglish, default);
        Assert.StartsWith("one1 ", again.Spoken);
        await h.RunAsync(Req("read_aloud", ""), false, LanguageCode.Hinglish, default);   // no do + no target = next
        var third = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.Hinglish, default);
        Assert.StartsWith("three1 ", third.Spoken);
        var end = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.Hinglish, default);
        Assert.Contains("poora ho gaya", end.Spoken);
        Assert.Equal(2, s.Active!.Index);
    }

    [Fact]
    public async Task A_stop_while_a_piece_is_spoken_keeps_the_place_and_read_on_starts_that_piece_again()
    {
        var (h, s, _, _) = Reader();
        await h.RunAsync(Req("read_aloud", ThreeParts()), false, LanguageCode.English, default);
        await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        _clock.Advance(TimeSpan.FromSeconds(3));
        s.NoteStopped();   // "ruko" during piece 2 (stop_speech through the speech port)
        Assert.True(s.Active!.Ended);
        var resumed = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        Assert.StartsWith("From where I stopped: two1 ", resumed.Spoken);
        _clock.Advance(TimeSpan.FromMinutes(10));
        s.NoteStopped();   // long after the piece ended: not interrupted
        var next = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        Assert.StartsWith("three1 ", next.Spoken);
    }

    [Fact]
    public async Task The_place_survives_the_session_and_a_changed_file_starts_again()
    {
        var file = ThreeParts();
        var data = Path.Combine(_dir, "data");
        var (h1, _, _, _) = Reader(data);
        await h1.RunAsync(Req("read_aloud", file), false, LanguageCode.Hinglish, default);
        await h1.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.Hinglish, default);
        Assert.True(File.Exists(Path.Combine(data, "reading", "cursors.json")));
        Assert.DoesNotContain("one1", File.ReadAllText(Path.Combine(data, "reading", "cursors.json")));   // positions only, never the text

        var (h2, _, _, _) = Reader(data);   // a new run of Vaani
        var resumed = await h2.RunAsync(Req("read_aloud", file), false, LanguageCode.Hinglish, default);
        Assert.Contains("pichhli baar maine 3 mein se 2 hisse tak padha tha", resumed.Spoken);
        Assert.Contains("three1", resumed.Spoken);
        var restart = await h2.RunAsync(Req("read_aloud", file, ("do", "restart")), false, LanguageCode.Hinglish, default);
        Assert.Contains("one1", restart.Spoken);

        File.WriteAllText(file, Para("new", 10));
        File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddMinutes(5));
        var (h3, _, _, _) = Reader(data);
        var changed = await h3.RunAsync(Req("read_aloud", file), false, LanguageCode.Hinglish, default);
        Assert.Contains("new1", changed.Spoken);
        Assert.DoesNotContain("pichhli baar", changed.Spoken);
    }

    [Fact]
    public async Task Page_n_goes_to_the_real_page_and_a_file_without_pages_says_so()
    {
        var paged = new DocumentPaging(new[] { new DocumentPage(1, Para("p1w", 10)), new DocumentPage(2, ""), new DocumentPage(3, Para("p3w", 10)), new DocumentPage(4, Para("p4w", 10)) }, "page", "pdf", null);
        var file = WriteText("book.pdf", "x");
        var (h, _, _, _) = Reader(pages: (_, _) => paged);
        var start = await h.RunAsync(Req("read_aloud", file), false, LanguageCode.English, default);
        Assert.Contains("4 pages", start.Spoken);
        Assert.Contains("Page 1. p1w1", start.Spoken);
        var p3 = await h.RunAsync(Req("read_aloud", "", ("do", "goto"), ("page", "3")), false, LanguageCode.English, default);
        Assert.StartsWith("Page 3. p3w1", p3.Spoken);
        var p2 = await h.RunAsync(Req("read_aloud", "", ("do", "goto"), ("page", "2")), false, LanguageCode.English, default);
        Assert.False(p2.Succeeded);
        Assert.Contains("Page 2 has no text", p2.Spoken);
        var p9 = await h.RunAsync(Req("read_aloud", "", ("do", "goto"), ("page", "9")), false, LanguageCode.English, default);
        Assert.Contains("There is no page 9: it has 4", p9.Spoken);

        var (h2, _, _, _) = Reader();
        await h2.RunAsync(Req("read_aloud", ThreeParts()), false, LanguageCode.English, default);
        var part = await h2.RunAsync(Req("read_aloud", "", ("do", "goto"), ("page", "3")), false, LanguageCode.English, default);
        Assert.StartsWith("This file has no pages of its own, so I go to part 3 of 3. three1", part.Spoken);
    }

    [Fact]
    public async Task Explain_and_summary_use_the_brain_on_the_piece_just_read_or_the_whole_page()
    {
        var paged = new DocumentPaging(new[] { new DocumentPage(1, Para("aa", 30) + "\n\n" + Para("bb", 30)), new DocumentPage(2, Para("cc", 10)) }, "page", "pdf", null);
        var (h, _, calls, _) = Reader(pages: (_, _) => paged);
        await h.RunAsync(Req("read_aloud", WriteText("r.pdf", "x")), false, LanguageCode.Hinglish, default);
        var ex = await h.RunAsync(Req("read_aloud", "", ("do", "explain"), ("question", "nadiyan kahan se aati hain?")), false, LanguageCode.Hinglish, default);
        Assert.True(ex.Succeeded);
        Assert.Equal("Iska matlab yeh hai ki nadiyan pahadon se nikalti hain.", ex.Spoken);   // the thinking block is removed
        Assert.Contains("aa1 ", calls[0].Prompt);
        Assert.DoesNotContain("bb1 ", calls[0].Prompt);
        Assert.Contains("nadiyan kahan se aati hain?", calls[0].Prompt);
        Assert.Contains("Hinglish", calls[0].System);
        var sum = await h.RunAsync(Req("read_aloud", "", ("do", "summary")), false, LanguageCode.Hinglish, default);
        Assert.True(sum.Succeeded);
        Assert.Contains("aa1 ", calls[1].Prompt);
        Assert.Contains("bb1 ", calls[1].Prompt);   // the whole page
        Assert.DoesNotContain("cc1", calls[1].Prompt);
        Assert.Contains("SUMMARY", calls[1].System);
    }

    [Fact]
    public async Task A_step_word_in_the_target_is_the_step_and_a_bare_file_name_is_never_a_path_under_the_app_folder()
    {
        var paged = new DocumentPaging(new[] { new DocumentPage(1, Para("p1w", 10)), new DocumentPage(2, Para("p2w", 10)), new DocumentPage(3, Para("p3w", 10)) }, "page", "pdf", null);
        var (h, s, _, _) = Reader(pages: (_, _) => paged);
        await h.RunAsync(Req("read_aloud", WriteText("m.pdf", "x")), false, LanguageCode.Hinglish, default);
        // live 2026-12-15: the planner put the step in the target ("goto" + page 3, "stop")
        var p3 = await h.RunAsync(Req("read_aloud", "goto", ("page", "3")), false, LanguageCode.Hinglish, default);
        Assert.True(p3.Succeeded, p3.Detail);
        Assert.StartsWith("Page 3. p3w1", p3.Spoken);
        var stop = await h.RunAsync(Req("read_aloud", "stop"), false, LanguageCode.Hinglish, default);
        Assert.True(stop.Succeeded);
        Assert.StartsWith("Rok diya.", stop.Spoken);
        Assert.True(s.Active!.Ended);
        var byName = await h.RunAsync(Req("read_aloud", "m.pdf", ("do", "repeat")), false, LanguageCode.Hinglish, default);
        Assert.StartsWith("p3w1", byName.Spoken);   // the running reading's own file name (same page: no page mark again)
        var other = await h.RunAsync(Req("read_aloud", "other.pdf"), false, LanguageCode.Hinglish, default);
        Assert.False(other.Succeeded);
        Assert.Contains("poora path", other.Spoken);
    }

    [Fact]
    public async Task No_session_secret_places_and_folders_are_answered_honestly()
    {
        var (h, _, _, _) = Reader();
        var none = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        Assert.False(none.Succeeded);
        Assert.Contains("No document is being read", none.Spoken);
        var env = WriteText(".env", "KEY=1");
        var refused = await h.RunAsync(Req("read_aloud", env), false, LanguageCode.English, default);
        Assert.False(refused.Succeeded);
        Assert.Contains("secret", refused.Spoken);
        var folder = await h.RunAsync(Req("read_aloud", _dir), false, LanguageCode.English, default);
        Assert.False(folder.Succeeded);
        Assert.Contains("folder", folder.Spoken);
    }

    [Fact]
    public async Task The_screen_is_read_and_at_its_end_it_scrolls_one_page_and_reads_only_the_new_lines()
    {
        var (h, s, _, view) = Reader();
        view.Texts.Enqueue(new VisibleText(true, "Study notes", "viewer", "Line A one.\nLine B two.\nLine C three.", "uia-visible", null));
        view.Texts.Enqueue(new VisibleText(true, "Study notes", "viewer", "Line C three.\nLine D four.", "uia-visible", null));
        var first = await h.RunAsync(Req("read_aloud", "screen"), false, LanguageCode.English, default);
        Assert.StartsWith("Reading what \"Study notes\" shows. Line A one.", first.Spoken);
        var next = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        Assert.Equal(ScrollMove.PageDown, Assert.Single(view.Scrolls).Move);
        Assert.Equal("I scrolled one page down. Line D four.", next.Spoken);
        view.OnScroll = (_, _) => new ScrollResult(true, "Study notes", "viewer", 100, 100, false, ScrollFailure.None, null);
        var end = await h.RunAsync(Req("read_aloud", "", ("do", "next")), false, LanguageCode.English, default);
        Assert.Contains("does not scroll further", end.Spoken);
        Assert.Equal(ReadSource.Screen, s.Active!.Source);
    }

    // ------------------------------------------------------------------------------------------------------------ screen_scroll

    [Fact]
    public async Task A_direct_scroll_is_level_2_and_says_where_the_view_is()
    {
        var view = new FakeWindowView();
        var state = new VoiceDocState(_clock);
        var h = new ScreenScrollHandler(view, null, state);
        var risk = h.RiskOf(Req("screen_scroll", "down"), LanguageCode.Hinglish);
        Assert.Equal(PermissionTier.Level2Assist, risk.Tier);
        Assert.False(risk.AsksEachTime);
        var r = await h.RunAsync(Req("screen_scroll", "down", ("times", "2")), false, LanguageCode.Hinglish, default);
        Assert.True(r.Succeeded);
        Assert.Equal((ScrollMove.Down, 2), view.Scrolls[0]);
        Assert.Equal("\"Notes\" ko neeche scroll kar diya (document ka 10% se 30%).", r.Spoken);
        Assert.Equal(ScrollMove.Down, state.RecentScroll!.Value.Move);
        view.OnScroll = (_, _) => new ScrollResult(true, "Notes", "notes", 100, 100, false, ScrollFailure.None, null);
        Assert.Contains("pehle se sabse neeche", (await h.RunAsync(Req("screen_scroll", "page_down"), false, LanguageCode.Hinglish, default)).Spoken);
        view.OnScroll = (_, _) => ScrollResult.Fail(ScrollFailure.NotScrollable, "short", "Notes");
        Assert.Contains("scroll karne ko kuch nahi", (await h.RunAsync(Req("screen_scroll", "up"), false, LanguageCode.Hinglish, default)).Spoken);
        Assert.False((await h.RunAsync(Req("screen_scroll", "sideways"), false, LanguageCode.Hinglish, default)).Succeeded);
    }

    [Fact]
    public async Task Without_a_scroll_pattern_the_key_fallback_is_a_separate_level_3_question_and_keys_only_reach_the_document()
    {
        var view = new FakeWindowView { OnScroll = (_, _) => ScrollResult.Fail(ScrollFailure.NoScrollPattern, "none", "Old Viewer", "old", foreground: true) };
        var guard = new NonDestructiveGuard();
        var keys = new KeyScreen();
        var svc = new ScreenActionService(keys, TestGrants.L3(new PermissionManager(guard)), guard);
        var h = new ScreenScrollHandler(view, svc);
        var r = await h.RunAsync(Req("screen_scroll", "page_down"), false, LanguageCode.English, default);
        Assert.True(r.Succeeded);
        Assert.Contains("does not let me scroll it directly", r.Spoken);
        Assert.NotNull(r.FollowUp);
        Assert.Equal("keys", r.FollowUp!.Args["way"]);
        Assert.Empty(keys.Chords);   // nothing pressed yet

        var risk = h.RiskOf(r.FollowUp, LanguageCode.English);
        Assert.Equal(PermissionTier.Level3Execute, risk.Tier);
        Assert.True(risk.AsksEachTime);
        Assert.Equal("That window does not let me scroll it directly. Shall I press pagedown in it?", risk.ConfirmLine);

        var refused = await h.RunAsync(r.FollowUp, false, LanguageCode.English, default);   // never without the yes
        Assert.False(refused.Succeeded);
        Assert.Empty(keys.Chords);
        var pressed = await h.RunAsync(r.FollowUp with { Args = new Dictionary<string, string> { ["way"] = "keys", ["times"] = "2" } }, true, LanguageCode.English, default);
        Assert.True(pressed.Succeeded, pressed.Detail);
        Assert.Equal(new[] { "pagedown", "pagedown" }, keys.Chords);

        view.Keyboard = false;   // Vaani's own window took the keyboard meanwhile: no key is sent
        var mine = await h.RunAsync(r.FollowUp, true, LanguageCode.English, default);
        Assert.False(mine.Succeeded);
        Assert.Equal(2, keys.Chords.Count);

        view.OnScroll = (_, _) => ScrollResult.Fail(ScrollFailure.NoScrollPattern, "none", "Old Viewer", "old", foreground: false);
        var notFront = await h.RunAsync(Req("screen_scroll", "down"), false, LanguageCode.English, default);
        Assert.False(notFront.Succeeded);
        Assert.Null(notFront.FollowUp);
        Assert.Contains("Bring it to the front", notFront.Spoken);
    }

    [Fact]
    public void The_window_in_front_is_the_foreground_one_else_the_first_that_is_not_always_on_top()
    {
        var o = new VAANI.Native.Screen.ScreenReadOptions();
        VAANI.Native.Screen.WindowCandidate W(int h, string title, string proc) => new(h, title, proc, h, 0, 0, 800, 600);
        var z = new[] { W(1, "Bitdefender", "bdagent"), W(2, "Vaani", "Vaani"), W(3, "Rivers - notes", "viewer"), W(4, "Mail", "outlook") };
        bool Top(nint h) => h == 1;
        Assert.Equal(3, (int)VAANI.Native.Screen.WindowsWindowView.Front(z, 3, o, Top)!.Hwnd);   // the document has the keyboard
        Assert.Equal(3, (int)VAANI.Native.Screen.WindowsWindowView.Front(z, 2, o, Top)!.Hwnd);   // Vaani has it: the first normal window, not the pop-up
        Assert.Equal(4, (int)VAANI.Native.Screen.WindowsWindowView.Front(z, 4, o, Top)!.Hwnd);
        Assert.Equal(1, (int)VAANI.Native.Screen.WindowsWindowView.Front(new[] { z[0], z[1] }, 0, o, Top)!.Hwnd);   // only a pop-up: it is what is there
    }

    // ------------------------------------------------------------------------------------------------------------ open_file

    [Fact]
    public async Task Open_file_opens_documents_only_and_asks_outside_the_profile()
    {
        var opened = new List<string>();
        var profile = Path.Combine(_dir, "profile");
        Directory.CreateDirectory(profile);
        var inside = Path.Combine(profile, "report.pdf"); File.WriteAllText(inside, "x");
        var outside = WriteText("other.docx", "x");
        var state = new VoiceDocState(_clock);
        var h = new OpenFileHandler(p => { opened.Add(p); return true; }, Path.Combine(_dir, "vaani-data"), profile, state);
        Assert.Equal(PermissionTier.Level2Assist, h.RiskOf(Req("open_file", inside), LanguageCode.English).Tier);
        var r = await h.RunAsync(Req("open_file", inside), false, LanguageCode.Hinglish, default);
        Assert.True(r.Succeeded);
        Assert.Equal("report.pdf khol rahi hoon.", r.Spoken);
        Assert.Equal(inside, state.RecentDocument);

        var risk = h.RiskOf(Req("open_file", outside), LanguageCode.English);
        Assert.Equal(PermissionTier.Level3Execute, risk.Tier);
        Assert.True(risk.AsksEachTime);
        Assert.False((await h.RunAsync(Req("open_file", outside), false, LanguageCode.English, default)).Succeeded);
        Assert.True((await h.RunAsync(Req("open_file", outside), true, LanguageCode.English, default)).Succeeded);

        foreach (var bad in new[] { "run.bat", "tool.exe", "script.ps1", "link.lnk" })
        {
            var p = Path.Combine(profile, bad); File.WriteAllText(p, "x");
            var no = await h.RunAsync(Req("open_file", p), true, LanguageCode.English, default);
            Assert.False(no.Succeeded, bad);
            Assert.Contains("would run them", no.Spoken);
        }
        var env = Path.Combine(profile, ".env"); File.WriteAllText(env, "K=1");
        Assert.False((await h.RunAsync(Req("open_file", env), true, LanguageCode.English, default)).Succeeded);
        Assert.Equal(2, opened.Count);
        Assert.False((await new OpenFileHandler(null).RunAsync(Req("open_file", inside), true, LanguageCode.English, default)).Succeeded);   // no opener connected
    }

    // ------------------------------------------------------------------------------------------------------------ offers (pending state)

    [Fact]
    public async Task While_a_reading_is_open_every_turn_is_offered_read_aloud_first_with_its_place()
    {
        var (h, s, _, _) = Reader();
        var state = new VoiceDocState(_clock);
        var none = VoiceDocWiring.Hint("aage padho", s, state);   // nothing open: no session line (only the screen reading is offered for a reading word)
        Assert.Null(none.First);
        Assert.DoesNotContain("READING SESSION", none.Last);
        await h.RunAsync(Req("read_aloud", ThreeParts()), false, LanguageCode.Hinglish, default);
        var (first, _) = VoiceDocWiring.Hint("aage padho", s, state);
        Assert.StartsWith(ConversationPrompt.ActionLinePrefix + "read_aloud args do", first);
        Assert.Contains("back = the part BEFORE the one just read (pichhla hissa / wapas), repeat = the same part again (dobara)", first);
        Assert.Contains("READING SESSION is open: \"notes.txt\", part 1 of 3", first);
        // any sentence keeps the offer (the model decides), and it is in FRONT of the other notes
        var joined = VoiceDocWiring.WithHint(_ => ConversationPrompt.ActionLinePrefix + "read_document target \"x\"", s, state)("is line ka matlab kya hai?")!;
        Assert.StartsWith(ConversationPrompt.ActionLinePrefix + "read_aloud args", joined);
        var lines = ConversationPrompt.HintLines(ConversationContext.Empty with { TurnHints = joined });
        Assert.Contains("READING SESSION is open", lines);
        Assert.StartsWith(ConversationPrompt.TurnActionsHeader, lines);
        _clock.Advance(ReadAloudSessions.ActiveFor + TimeSpan.FromMinutes(1));
        Assert.Null(VoiceDocWiring.Hint("aage padho", s, state).First);   // an old reading is no longer assumed
    }

    [Fact]
    public void A_named_file_a_recent_document_the_screen_scroll_words_and_the_last_scroll_are_offered()
    {
        var s = new ReadAloudSessions(null, _clock);
        var state = new VoiceDocState(_clock);
        var file = ThreeParts();
        var (_, named) = VoiceDocWiring.Hint($"{file} padh kar sunao", s, state);
        Assert.Contains($"read_aloud target \"{file}\"", named);
        Assert.DoesNotContain("open_file", named);
        Assert.Contains("open_file target", VoiceDocWiring.Hint($"{file} kholo", s, state).Last);
        Assert.Null(VoiceDocWiring.Hint("aaj mausam kaisa hai?", s, state).Last);
        Assert.Contains("read_aloud target \"screen\"", VoiceDocWiring.Hint("jo screen par hai woh padh kar sunao", s, state).Last);
        state.NoteDocument(file);
        Assert.Contains($"read_aloud target \"{file}\" (args do=start|restart): I read that document ALOUD, part by part, for 'padh kar sunao' / 'read it to me' (the document the person just used)",
            VoiceDocWiring.Hint("yeh document padh kar sunao", s, state).Last);
        Assert.Contains("screen_scroll target down|up", VoiceDocWiring.Hint("neeche scroll karo", s, state).Last);
        Assert.Null(VoiceDocWiring.Hint("aur", s, state).Last);
        state.NoteScroll(ScrollMove.Down);
        _clock.Advance(TimeSpan.FromSeconds(20));
        Assert.Contains("last scroll: down 20 s ago ('aur' = same way)", VoiceDocWiring.Hint("aur", s, state).Last);
        Assert.Null(VoiceDocWiring.Hint("aur", s, state, screenAvailable: false).Last);
    }

    [Fact]
    public async Task Stop_speech_through_the_speech_port_reaches_the_reading()
    {
        var (h, s, _, _) = Reader();
        await h.RunAsync(Req("read_aloud", ThreeParts()), false, LanguageCode.English, default);
        var inner = new CountingSpeech();
        var hooked = VoiceDocWiring.HookSpeech(inner, s)!;
        hooked.StopSpeech();
        Assert.Equal(1, inner.Stops);
        Assert.True(s.Active!.Ended);
        Assert.True(s.Active.Interrupted);
        Assert.Null(VoiceDocWiring.HookSpeech(null, s));
    }

    private sealed class CountingSpeech : ISpeechControl
    {
        public int Stops;
        public void StopSpeech() => Stops++;
        public void StopLipSync() { }
        public void StopListening() { }
    }

    // ------------------------------------------------------------------------------------------------------------ catalogue

    public static IEnumerable<object[]> Names => new[] { "read_aloud", "screen_scroll", "open_file" }.Select(n => new object[] { n });

    [Theory]
    [MemberData(nameof(Names))]
    public void The_new_entries_are_contextual_complete_and_bound_to_a_handler_with_the_same_tier(string name)
    {
        var spec = ActionCatalog.Find(name)!;
        Assert.Contains(ActionCatalog.Contextual, c => c.Name == name);
        Assert.DoesNotContain(ActionCatalog.All, c => c.Name == name);   // the planner system text does not grow
        Assert.Equal(PermissionTier.Level2Assist, spec.Tier);
        IActionHandler h = name switch
        {
            "read_aloud" => (IActionHandler)RuntimeHelpers.GetUninitializedObject(typeof(ReadAloudHandler)),
            "screen_scroll" => (IActionHandler)RuntimeHelpers.GetUninitializedObject(typeof(ScreenScrollHandler)),
            _ => (IActionHandler)RuntimeHelpers.GetUninitializedObject(typeof(OpenFileHandler)),
        };
        Assert.Equal(spec.Tier, h.Tier);
        Assert.Equal(spec.AsksEachTime, h.AsksEachTime);
        Assert.Equal(spec.RisesPerRequest, h is IRequestRiskHandler);
        var sample = new ActionRequest(name, name == "screen_scroll" ? "down" : @"C:\Users\a\b.pdf", new Dictionary<string, string>());
        Assert.True(ActionCatalog.Check(sample).Ok, ActionCatalog.Check(sample).Reason);
        var lines = new[] { LanguageCode.English, LanguageCode.Hindi, LanguageCode.Hinglish }.Select(l => spec.Confirm(sample, l)).ToList();
        Assert.All(lines, l => Assert.EndsWith("?", l));
        Assert.Contains(lines[1], c => c >= 'ऀ' && c <= 'ॿ');
        Assert.DoesNotContain(lines[2], c => c >= 'ऀ' && c <= 'ॿ');
        Assert.All(lines, l => Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(l)));
        Assert.True(ActionCatalog.Check(new ActionRequest("read_aloud", "", new Dictionary<string, string> { ["do"] = "goto", ["page"] = "5" })).Ok);
        Assert.False(ActionCatalog.Check(new ActionRequest("read_aloud", "", new Dictionary<string, string> { ["page"] = "five" })).Ok);
        Assert.False(ActionCatalog.Check(new ActionRequest("screen_scroll", "down", new Dictionary<string, string> { ["times"] = "500" })).Ok);
    }
}
