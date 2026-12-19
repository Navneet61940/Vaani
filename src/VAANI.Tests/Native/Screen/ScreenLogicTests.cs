// Pure-logic tests of the native screen source (fixture data only; no screen, no OCR, no network / GPU).
using VAANI.Brain.Screen;
using VAANI.Native.Screen;
using Xunit;

namespace VAANI.Tests.Native.Screen;

public class ScreenLogicTests
{
    private static readonly ScreenReadOptions O = new();
    private static WindowCandidate Win(string title = "Doc - Editor", string proc = "notepad", int w = 800, int h = 600, nint hwnd = 1,
        bool visible = true, bool iconic = false, bool tool = false, bool noact = false, bool transp = false, bool cloaked = false) =>
        new(hwnd, title, proc, 10, 0, 0, w, h, visible, iconic, tool, noact, transp, cloaked);
    private static ScreenWindow W => new("t", "app", new ScreenRect(100, 50, 800, 600));
    private static readonly ScreenRect Scr = new(0, 0, 1920, 1080);
    private static MergeInput In(IReadOnlyList<RawUiaElement>? uia = null, IReadOnlyList<(ScreenRect, string, List<ScreenWord>)>? ocr = null,
        IReadOnlyList<RawDoc>? docs = null, string? ocrErr = null, string? uiaErr = null, bool trunc = false) =>
        new(W, Scr, uia ?? Array.Empty<RawUiaElement>(), trunc, docs ?? Array.Empty<RawDoc>(), ocr ?? Array.Empty<(ScreenRect, string, List<ScreenWord>)>(),
            "en-US", "screen", ocrErr, uiaErr, Array.Empty<string>(), 12);
    private static (ScreenRect, string, List<ScreenWord>) Line(string t, double x, double y, double w = 100, double h = 20) =>
        (new ScreenRect(x, y, w, h), t, new List<ScreenWord> { new(t, new ScreenRect(x, y, w, h)) });

    // ---- window pick ----
    [Fact] public void Pick_takes_first_real_window_in_z_order()
    {
        var p = WindowPicker.Pick(new[] { Win("a", "WindowsTerminal", hwnd: 1), Win("b", "notepad", hwnd: 2), Win("c", "chrome", hwnd: 3) }, O);
        Assert.Equal(2, (int)p!.Hwnd);
    }
    [Theory]
    [InlineData("visible"), InlineData("iconic"), InlineData("tool"), InlineData("noact"), InlineData("transp"), InlineData("cloaked"), InlineData("small"), InlineData("notitle")]
    public void Pick_skips_unusable_windows(string why)
    {
        var bad = why switch
        {
            "visible" => Win(visible: false), "iconic" => Win(iconic: true), "tool" => Win(tool: true), "noact" => Win(noact: true),
            "transp" => Win(transp: true), "cloaked" => Win(cloaked: true), "small" => Win(w: 200), _ => Win(title: ""),
        };
        Assert.Null(WindowPicker.Pick(new[] { bad }, O));
    }
    [Fact] public void Pick_returns_null_when_only_skipped_processes_are_open()
        => Assert.Null(WindowPicker.Pick(new[] { Win(proc: "powershell"), Win(proc: "LockApp"), Win(proc: "Vaani") }, O));
    [Fact] public void Pick_is_case_insensitive_on_process_names() => Assert.Null(WindowPicker.Pick(new[] { Win(proc: "WINDOWSTERMINAL") }, O));

    [Theory]
    [InlineData("Vault", "KeePassXC", true), InlineData("Sign in", "LogonUI", true), InlineData("Windows Security", "explorer", true),
     InlineData("Notes", "notepad", false), InlineData("Password strength article - Chrome", "chrome", false)]
    public void Sensitive_window_gate(string title, string proc, bool sensitive) => Assert.Equal(sensitive, WindowPicker.IsSensitive(title, proc, O));

    // ---- locked session ----
    [Theory]
    [InlineData("Default", true, "chrome", CaptureStrategy.Screen)]
    [InlineData("Winlogon", true, "chrome", CaptureStrategy.WindowPrint)]
    [InlineData(null, false, "chrome", CaptureStrategy.WindowPrint)]
    [InlineData("Default", true, "LogonUI", CaptureStrategy.Refuse)]
    [InlineData(null, false, "logonui", CaptureStrategy.Refuse)]
    public void Capture_policy(string? desk, bool openable, string proc, CaptureStrategy expect) => Assert.Equal(expect, CapturePolicy.Decide(desk, openable, proc));
    [Fact] public void Session_state_text_is_honest()
    {
        Assert.Equal("interactive", CapturePolicy.SessionState("Default", true));
        Assert.Contains("locked", CapturePolicy.SessionState(null, false));
    }
    [Fact] public void Blank_image_detection()
    {
        var black = new byte[40 * 40 * 4]; for (int i = 3; i < black.Length; i += 4) black[i] = 255;
        Assert.True(CapturePolicy.IsBlank(black, 160, 40, 40));
        var lit = (byte[])black.Clone(); lit[(20 * 40 + 20) * 4 + 1] = 200;
        // the sampled grid hits (20,20) with step 1 on a 40px image
        Assert.False(CapturePolicy.IsBlank(lit, 160, 40, 40));
        Assert.True(CapturePolicy.IsBlank(black, 0, 0, 0));
    }

    // ---- bounds ----
    [Fact] public void Clip_to_screen_handles_partly_offscreen_and_negative_origin()
    {
        var c = BoundsMath.ClipToScreen(new ScreenRect(-100, 900, 400, 400), Scr)!;
        Assert.Equal(new ScreenRect(0, 900, 300, 180), c);
        var left = BoundsMath.ClipToScreen(new ScreenRect(-1800, 10, 500, 500), new ScreenRect(-1920, 0, 3840, 1080))!;
        Assert.Equal(new ScreenRect(-1800, 10, 500, 500), left);
        Assert.Null(BoundsMath.ClipToScreen(new ScreenRect(2000, 0, 100, 100), Scr));
    }
    [Fact] public void Image_to_screen_applies_origin_and_scale()
    {
        Assert.Equal(new ScreenRect(110, 220, 40, 20), BoundsMath.ImageToScreen(10, 20, 40, 20, 100, 200));
        Assert.Equal(new ScreenRect(120, 240, 80, 40), BoundsMath.ImageToScreen(10, 20, 40, 20, 100, 200, 0.5));
        Assert.Equal(new ScreenRect(-90, 5, 10, 10), BoundsMath.ImageToScreen(10, 5, 10, 10, -100, 0, 0));
    }

    // ---- OCR line dedup (en + hi engines) ----
    [Fact] public void Dedup_keeps_the_line_with_more_letters_and_distinct_lines()
    {
        var a = Line("Hello", 10, 10); var b = Line("Hello world", 12, 11); var c = Line("far away", 10, 200);
        var r = OcrLineMerge.Dedup(new[] { a, b, c });
        Assert.Equal(2, r.Count);
        Assert.Equal("Hello world", r[0].Text);
        Assert.Equal("far away", r[1].Text);
    }

    // ---- merge ----
    [Fact] public void Merge_numbers_ocr_and_uia_items_like_the_skillpack_normaliser()
    {
        var uia = new[] { new RawUiaElement("Button", "Save file", 110, 60, 80, 24), new RawUiaElement("Pane", "skip", 0, 0, 10, 10), new RawUiaElement("Text", "", 0, 0, 50, 50) };
        var r = ScreenMerger.Merge(In(uia, new[] { Line("First line", 120, 100), Line("Second", 120, 130) }), O);
        var ctx = r.Context;
        Assert.True(ctx.Ok);
        Assert.Equal(new[] { "o1", "o2", "u1" }, ctx.Items.Select(i => i.Id));
        Assert.Equal(ScreenItem.SrcOcr, ctx.Items[0].Src); Assert.Equal("text", ctx.Items[0].Kind);
        Assert.Equal(ScreenItem.SrcUia, ctx.Items[2].Src); Assert.Equal("Button", ctx.Items[2].Kind); Assert.Equal("Save file", ctx.Items[2].Text);
        Assert.Single(ctx.Items[0].Words!);
        Assert.Equal("en-US", ctx.OcrLang); Assert.Equal("screen", ctx.CaptureBy); Assert.Equal(12, ctx.Ms);
        // the Brain's own consumer can use it
        Assert.Contains("o1 First line", ScreenContextTools.ForModel(ctx));
        Assert.True(ScreenContextTools.ItemIndex(ctx).ContainsKey("u1"));
    }
    [Fact] public void Unnamed_edit_is_kept_unnamed_other_controls_and_offscreen_dropped()
    {
        var uia = new[] { new RawUiaElement("Edit", "", 110, 60, 80, 24), new RawUiaElement("Button", "gone", 110, 60, 80, 24, IsOffscreen: true), new RawUiaElement("Button", "tiny", 1, 1, 2, 2) };
        var ctx = ScreenMerger.Merge(In(uia), O).Context;
        Assert.Single(ctx.Items); Assert.Equal("Edit", ctx.Items[0].Kind); Assert.Equal("", ctx.Items[0].Text);
    }
    [Fact] public void Uia_cap_marks_truncation_honestly()
    {
        var uia = Enumerable.Range(0, 30).Select(i => new RawUiaElement("Button", $"b{i}", 100 + i, 60, 50, 20)).ToList();
        var o = new ScreenReadOptions { MaxUia = 10 };
        var ctx = ScreenMerger.Merge(In(uia), o).Context;
        Assert.Equal(10, ctx.Items.Count(i => i.IsUia));
        Assert.Contains(ctx.Notes, n => n.Contains("cut at its limit"));
    }
    [Fact] public void Total_item_cap_applies()
    {
        var ocr = Enumerable.Range(0, 40).Select(i => Line($"line {i}", 100, 60 + i * 5)).ToList();
        var o = new ScreenReadOptions { MaxItems = 25 };
        var ctx = ScreenMerger.Merge(In(ocr: ocr), o).Context;
        Assert.Equal(25, ctx.Items.Count);
        Assert.Contains(ctx.Notes, n => n.Contains("item list was cut"));
    }
    [Fact] public void Ocr_line_cap()
    {
        var ocr = Enumerable.Range(0, 400).Select(i => Line($"L{i}", 100, 60 + i)).ToList();
        var ctx = ScreenMerger.Merge(In(ocr: ocr), new ScreenReadOptions { MaxItems = 1000 }).Context;
        Assert.Equal(260, ctx.Items.Count);
    }
    [Fact] public void Text_is_collapsed_clipped_and_control_chars_removed()
    {
        var ocr = new[] { Line("a\tb \u0001  c" + new string('x', 400), 100, 60) };
        var t = ScreenMerger.Merge(In(ocr: ocr), O).Context.Items[0].Text;
        Assert.StartsWith("a b c", t); Assert.Equal(240, t.Length);
    }

    // ---- redaction ----
    [Fact] public void Password_field_is_never_read_and_is_counted()
    {
        var uia = new[] { new RawUiaElement("Edit", "Password", 200, 300, 300, 30, IsPassword: true), new RawUiaElement("Button", "Sign in", 200, 350, 100, 30) };
        var ocr = new[] { Line("●●●●●●●●", 210, 305, 120, 20), Line("Welcome back", 200, 100) };
        var r = ScreenMerger.Merge(In(uia, ocr, docs: new[] { new RawDoc("Edit", "Password", "hunter2", 200, 300, 300, 30, IsPassword: true) }), O);
        var ctx = r.Context;
        Assert.Equal(2, r.RedactedFields);          // the control + its text value
        Assert.Equal(1, r.RedactedOcrLines);
        Assert.DoesNotContain(ctx.Items, i => i.Text.Contains("●") || i.Text.Contains("hunter2"));
        Assert.Equal(ScreenMerger.RedactedText, ctx.Items.Single(i => i.Kind == "Edit").Text);
        Assert.Empty(ctx.DocText);
        Assert.Contains(ctx.Notes, n => n.Contains("redacted"));
        Assert.DoesNotContain("hunter2", ScreenContextTools.ForModel(ctx));
    }
    [Fact] public void Ocr_line_only_partly_over_a_password_box_is_kept()
    {
        var uia = new[] { new RawUiaElement("Edit", "", 200, 300, 100, 30, IsPassword: true) };
        var ocr = new[] { Line("label to the left", 0, 300, 400, 30) };   // 25 % inside
        var r = ScreenMerger.Merge(In(uia, ocr), O);
        Assert.Equal(0, r.RedactedOcrLines); Assert.Contains(r.Context.Items, i => i.Text == "label to the left");
    }
    [Fact] public void No_redaction_note_when_nothing_was_redacted()
        => Assert.DoesNotContain(ScreenMerger.Merge(In(ocr: new[] { Line("x", 100, 100) }), O).Context.Notes, n => n.Contains("redacted"));

    // ---- document text ----
    [Fact] public void Doc_text_capped_in_count_and_length()
    {
        var docs = Enumerable.Range(0, 7).Select(i => new RawDoc("Document", $"d{i}", new string('w', 3000), 100, 60, 400, 400)).ToList();
        var ctx = ScreenMerger.Merge(In(docs: docs), O).Context;
        Assert.Equal(4, ctx.DocText.Count); Assert.All(ctx.DocText, d => Assert.Equal(1500, d.Text.Length));
    }

    // ---- honest errors / notes ----
    [Fact] public void Ocr_error_becomes_a_note_not_a_fake_result()
    {
        var ctx = ScreenMerger.Merge(In(new[] { new RawUiaElement("Button", "OK", 110, 60, 50, 20) }, ocrErr: ScreenErrors.NoOcrLanguage), O).Context;
        Assert.True(ctx.Ok); Assert.Contains(ctx.Notes, n => n.StartsWith("OCR unavailable:") && n.Contains("no OCR language"));
        Assert.DoesNotContain(ctx.Items, i => !i.IsUia);
    }
    [Fact] public void Uia_error_and_empty_window_notes()
    {
        var ctx = ScreenMerger.Merge(In(uiaErr: "boom"), O).Context;
        Assert.Contains(ctx.Notes, n => n.Contains("UI Automation error: boom")); Assert.Contains(ctx.Notes, n => n.Contains("nothing readable"));
    }
    [Fact] public void Window_without_size_is_a_failure()
    {
        var m = In() with { Window = new ScreenWindow("t", "a", new ScreenRect(0, 0, 0, 0)) };
        var c = ScreenMerger.Merge(m, O).Context;
        Assert.False(c.Ok); Assert.Equal("the window has no usable size", c.Error);
    }
    [Fact] public void Error_texts_are_the_skillpack_texts_the_brain_surfaces()
    {
        Assert.StartsWith("no suitable window", ScreenErrors.NoWindow);
        Assert.Equal("screen read timed out after 25000 ms", ScreenErrors.Timeout(25000));
        Assert.Contains("locked", ScreenErrors.LockedNoWindowImage);
    }
    [Theory]
    [InlineData("Button", true), InlineData("Edit", true), InlineData("Pane", false), InlineData("Window", false), InlineData("Image", true)]
    public void Kept_control_types(string t, bool kept) => Assert.Equal(kept, ScreenMerger.IsKeptControlType(t));
}
