// Owner 2026-12-15 ("take a screenshot of it and attach it in an email"): screenshot_save, compose_email, send_email through the REAL TurnExecutor +
// PermissionManager + NonDestructiveGuard with a FAKE mail port and a fake screenshot source: NOTHING here touches the real Outlook or the screen.
// Proven: the screenshot is a real PNG in Vaani's work folder and its path is said; "screenshot + email" is one turn ending at the send card with the
// exact recipients (address chosen from the address book), subject, attachment names and sizes; nothing is sent on "no", on a changed mail, without a
// yes, or when Outlook is not set up (said at once, no card); a draft is made and shown only after its card; secret files are never attached.
using System.Buffers.Binary;
using System.IO.Compression;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Brain.Screen;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Tests.Actions;
using VAANI.Wiring;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Mail;
using Xunit;

namespace VAANI.Tests.Mail;

internal sealed class FakeMailPort : IMailPort
{
    public MailStatus Quick = MailStatus.Fine();
    public MailStatus Status = MailStatus.Fine(new MailAccountInfo("Alex (Work)", "owner@example.com"));
    public readonly Dictionary<string, MailResolution> Book = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<MailMessage> Sent = new();
    public readonly List<(MailMessage Message, bool Show)> Drafts = new();
    public int ComCalls;

    public MailStatus QuickStatus() => Quick;
    public Task<MailStatus> StatusAsync(CancellationToken ct) { ComCalls++; return Task.FromResult(Status); }
    public Task<MailResolution> ResolveAsync(string said, CancellationToken ct)
    {
        ComCalls++;
        return Task.FromResult(Book.TryGetValue(said, out var r) ? r : new MailResolution(said, null, null, Array.Empty<string>(), $"no contact or address-book entry matches \"{said}\""));
    }
    public Task<MailDraftResult> CreateDraftAsync(MailMessage m, bool show, CancellationToken ct) { ComCalls++; Drafts.Add((m, show)); return Task.FromResult(new MailDraftResult(true, null, "draft-1")); }
    public Task<MailSendResult> SendAsync(MailMessage m, CancellationToken ct) { ComCalls++; Sent.Add(m); return Task.FromResult(new MailSendResult(true, null, Status.Account?.Address)); }
    public Task<bool> DeleteDraftAsync(string id, CancellationToken ct) => Task.FromResult(true);
}

/// <summary>Writes a real (tiny) PNG where the handler asks; never touches the screen.</summary>
internal sealed class FakeScreens : IScreenshotSource
{
    public readonly List<ScreenshotRequest> Requests = new();
    public ScreenshotResult? Fail;
    public async Task<ScreenshotResult> SaveAsync(ScreenshotRequest request, string file, CancellationToken ct)
    {
        Requests.Add(request);
        if (Fail is not null) return Fail;
        var px = new byte[8 * 4 * 4];
        for (var i = 0; i < px.Length; i++) px[i] = (byte)(i * 7);
        var png = PngEncoder.EncodeBgra(px, 8, 4);
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        await File.WriteAllBytesAsync(file, png, ct);
        var subject = request.Scope == ScreenshotScope.Screen ? "the whole screen" : "Report.xlsx - Excel";
        return new ScreenshotResult(ScreenshotError.None, null, file, 8, 4, png.LongLength, subject, 1, 0, Array.Empty<string>());
    }
}

internal sealed class MailRig : IDisposable
{
    public readonly string Dir = Path.Combine(Path.GetTempPath(), "vaani-mail-" + Guid.NewGuid().ToString("N")[..8]);
    public readonly FakeMailPort Port = new();
    public readonly FakeScreens Screens = new();
    public readonly ExecRig Exec;
    public readonly MailServices S;
    public readonly ScreenshotSaveHandler Shot;
    public readonly ComposeEmailHandler Compose;
    public readonly SendEmailHandler Send;
    public readonly List<ConfirmRequest> Cards = new();

    public MailRig()
    {
        Directory.CreateDirectory(Dir);
        var probe = new ExecRig();
        var (shot, compose, send, s) = MailWiring.Create(Path.Combine(Dir, "vaani-data"), Port, Screens, probe.Clock);
        (Shot, Compose, Send, S) = (shot, compose, send, s);
        Exec = new ExecRig(Shot, Compose, Send);
        Exec.Exec.ConfirmRequested += c => Cards.Add(c);
        Port.Book["rahul"] = new MailResolution("rahul", "rahul.sharma@example.com", "Rahul Sharma", Array.Empty<string>(), null);
    }

    public string P(string name) => Path.Combine(Dir, name);
    public Task<ExecutionOutcome> Run(string action, string target, LanguageCode l, params (string K, string V)[] args) =>
        Exec.Exec.ExecuteAsync(ExecRig.Act(action, target, l, args), "t1", default);
    public async Task<PendingResolution> Yes(TurnInput? input = null) { Exec.Confirm.Enqueue(ExecRig.Yes()); return await Exec.Exec.TryResolvePendingAsync("haan", input ?? TurnInput.Typed, default); }
    public async Task<PendingResolution> No() { Exec.Confirm.Enqueue(ExecRig.No); return await Exec.Exec.TryResolvePendingAsync("nahi", default); }
    public void Dispose() { try { Directory.Delete(Dir, true); } catch (Exception) { } }
}

public sealed class MailTests
{
    // ------------------------------------------------------------------ PNG + masking (pure)

    [Fact]
    public void The_png_is_valid_and_decodes_back_to_the_same_pixels()
    {
        const int w = 5, h = 3;
        var bgra = new byte[w * h * 4];
        for (var i = 0; i < bgra.Length; i++) bgra[i] = (byte)(i * 13 + 1);
        var png = PngEncoder.EncodeBgra(bgra, w, h);
        Assert.Equal(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }, png[..8]);
        var chunks = new Dictionary<string, byte[]>();
        for (var o = 8; o < png.Length;)
        {
            var len = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(o));
            var type = System.Text.Encoding.ASCII.GetString(png, o + 4, 4);
            var data = png.AsSpan(o + 8, len).ToArray();
            Assert.Equal(BinaryPrimitives.ReadUInt32BigEndian(png.AsSpan(o + 8 + len)), PngEncoder.Crc32(png.AsSpan(o + 4, 4), data));
            chunks[type] = data;
            o += 12 + len;
        }
        Assert.Equal(w, BinaryPrimitives.ReadInt32BigEndian(chunks["IHDR"]));
        Assert.Equal(h, BinaryPrimitives.ReadInt32BigEndian(chunks["IHDR"].AsSpan(4)));
        Assert.True(chunks.ContainsKey("IEND"));
        using var z = new ZLibStream(new MemoryStream(chunks["IDAT"]), CompressionMode.Decompress);
        using var raw = new MemoryStream();
        z.CopyTo(raw);
        var rows = raw.ToArray();
        Assert.Equal(h * (1 + w * 3), rows.Length);
        for (var y = 0; y < h; y++)
        {
            Assert.Equal(1, rows[y * (1 + w * 3)]);
            byte pr = 0, pg = 0, pb = 0;
            for (var x = 0; x < w; x++)
            {
                var o = y * (1 + w * 3) + 1 + x * 3;
                byte r = (byte)(rows[o] + pr), g = (byte)(rows[o + 1] + pg), b = (byte)(rows[o + 2] + pb);
                Assert.Equal(bgra[(y * w + x) * 4 + 2], r); Assert.Equal(bgra[(y * w + x) * 4 + 1], g); Assert.Equal(bgra[(y * w + x) * 4], b);
                (pr, pg, pb) = (r, g, b);
            }
        }
    }

    [Fact]
    public void Masking_paints_exactly_the_rectangle_and_ignores_one_off_the_image()
    {
        var px = Enumerable.Repeat((byte)200, 10 * 10 * 4).ToArray();
        Assert.True(ScreenshotMask.Fill(px, 10, 10, new ScreenRect(104, 104, 2, 2), 100, 100));
        Assert.Equal(0, px[(5 * 10 + 5) * 4]);            // inside (with its 1-pixel margin)
        Assert.Equal(200, px[(0 * 10 + 0) * 4]);          // far corner untouched
        Assert.False(ScreenshotMask.Fill(px, 10, 10, new ScreenRect(500, 500, 5, 5), 100, 100));
    }

    [Fact]
    public void Secret_looking_ocr_words_are_found_with_the_screen_readers_redactor()
    {
        var secret = (new ScreenRect(0, 0, 200, 20), "password: hunter2xyz",
            new List<ScreenWord> { new("password:", new ScreenRect(0, 0, 90, 20)), new("hunter2xyz", new ScreenRect(100, 0, 100, 20)) });
        var plain = (new ScreenRect(0, 30, 200, 20), "quarterly report", new List<ScreenWord> { new("quarterly", new ScreenRect(0, 30, 90, 20)), new("report", new ScreenRect(100, 30, 90, 20)) });
        var rects = ScreenshotMask.SecretWordRects(new[] { secret, plain });
        Assert.NotEmpty(rects);
        Assert.Contains(rects, r => r.X == 100 && r.Y == 0);          // the secret word
        Assert.DoesNotContain(rects, r => r.Y == 30);                 // the plain line stays
    }

    [Fact]
    public void A_named_window_is_found_by_program_first_then_by_title()
    {
        var wins = new[]
        {
            new WindowCandidate(1, "chrome notes - Notepad", "notepad", 1, 0, 0, 800, 600),
            new WindowCandidate(2, "Inbox - Google Chrome", "chrome", 2, 0, 0, 800, 600),
            new WindowCandidate(3, "Budget.xlsx - Excel", "EXCEL", 3, 0, 0, 800, 600),
        };
        Assert.Equal(2, ScreenshotMask.FindNamed(wins, "chrome")!.Hwnd);
        Assert.Equal(3, ScreenshotMask.FindNamed(wins, "budget")!.Hwnd);
        Assert.Equal(3, ScreenshotMask.FindNamed(wins, "excel.exe")!.Hwnd);
        Assert.Null(ScreenshotMask.FindNamed(wins, "photoshop"));
    }

    [Theory]
    [InlineData("", ScreenshotScope.Screen)]
    [InlineData("screen", ScreenshotScope.Screen)]
    [InlineData("poori screen", ScreenshotScope.Screen)]
    [InlineData("window", ScreenshotScope.FrontWindow)]
    [InlineData("iska", ScreenshotScope.FrontWindow)]
    [InlineData("this", ScreenshotScope.FrontWindow)]
    [InlineData("Excel", ScreenshotScope.NamedWindow)]
    public void The_target_picks_screen_front_window_or_a_named_window(string target, ScreenshotScope scope) =>
        Assert.Equal(scope, ScreenshotSaveHandler.ScopeOf(target).Request.Scope);

    [Fact]
    public void Outlook_readiness_is_decided_from_the_registry_before_any_com_call()
    {
        Assert.Equal(MailProblem.NotInstalled, OutlookMailPort.Decide(new(false, new[] { "Outlook" }, "Outlook", false, false)).Problem);
        Assert.Equal(MailProblem.NoProfile, OutlookMailPort.Decide(new(true, Array.Empty<string>(), null, false, false)).Problem);
        Assert.Equal(MailProblem.AsksForProfile, OutlookMailPort.Decide(new(true, new[] { "A", "B" }, null, true, false)).Problem);
        Assert.True(OutlookMailPort.Decide(new(true, new[] { "A", "B" }, null, true, true)).Usable);   // already running: no question pops up
        Assert.True(OutlookMailPort.Decide(new(true, new[] { "Outlook" }, "Outlook", false, false)).Usable);
    }

    [Theory]
    [InlineData("rahul@example.com", "rahul@example.com")]
    [InlineData("Rahul Sharma <rahul.s@example.co.in>", "rahul.s@example.co.in")]
    [InlineData("mailto:a.b@example.org", "a.b@example.org")]
    [InlineData("rahul", null)]
    [InlineData("rahul@", null)]
    public void Plain_addresses_are_recognised_without_outlook(string said, string? address) => Assert.Equal(address, MailAddress.Extract(said));

    // ------------------------------------------------------------------ catalogue + offer

    [Fact]
    public void The_three_actions_are_contextual_with_their_tiers_and_handlers()
    {
        Assert.Equal(PermissionTier.Level2Assist, ActionCatalog.Find("screenshot_save")!.Tier);
        Assert.Equal(PermissionTier.Level3Execute, ActionCatalog.Find("compose_email")!.Tier);
        var send = ActionCatalog.Find("send_email")!;
        Assert.Equal(PermissionTier.Level4Sensitive, send.Tier);
        Assert.True(send.AsksEachTime);
        foreach (var n in new[] { "screenshot_save", "compose_email", "send_email" })
        {
            Assert.Contains(ActionCatalog.Contextual, c => c.Name == n);
            Assert.DoesNotContain(ActionCatalog.All, c => c.Name == n);   // the planner system text does not grow
        }
        var (shot, compose, sendH, _) = MailWiring.Create(Path.GetTempPath(), new FakeMailPort(), new FakeScreens());
        Assert.Equal(ActionCatalog.Find("screenshot_save")!.Tier, shot.Tier);
        Assert.Equal(ActionCatalog.Find("compose_email")!.Tier, compose.Tier);
        Assert.Equal(send.Tier, sendH.Tier);
        Assert.True(sendH.AsksEachTime);
        Assert.Contains("send_email", shot.ChainsTo);
        Assert.True(ActionCatalog.Check(new ActionRequest("screenshot_save", "window", new Dictionary<string, string> { ["then"] = "send_email", ["to"] = "rahul" })).Ok);
        Assert.True(ActionCatalog.Check(new ActionRequest("send_email", "", new Dictionary<string, string> { ["to"] = "rahul", ["attach"] = "screenshot" })).Ok);   // "to" = target
    }

    [Theory]
    [InlineData("iska screenshot lo aur rahul ko email kar do", true, true)]
    [InlineData("take a screenshot of it and attach it in an email", true, true)]
    [InlineData("screenshot le lo", true, false)]
    [InlineData("स्क्रीनशॉट लेकर राहुल को ईमेल कर दो", true, true)]
    [InlineData("rahul ko mail bhej do ki meeting 5 baje hai", false, true)]
    [InlineData("Outlook mein draft bana do", false, true)]
    [InlineData("aaj mausam kaisa hai", false, false)]
    [InlineData("volume badha do", false, false)]
    public void The_offer_appears_only_for_screenshot_or_mail_sentences(string sentence, bool shot, bool mail)
    {
        var hint = MailWiring.Hint(sentence);
        Assert.Equal(shot || mail, hint is not null);
        Assert.Equal(shot, hint?.Contains("screenshot_save target") == true);
        Assert.Equal(mail, hint?.Contains("send_email target") == true);
        Assert.Equal(mail, hint?.Contains("compose_email (target") == true);
    }

    [Fact]
    public void The_offer_fits_the_offered_actions_budget_in_front_of_another_offer()
    {
        var other = ConversationPrompt.ActionLinePrefix + new string('x', 200);
        var both = MailWiring.WithHint(_ => other)("iska screenshot lo aur rahul ko email kar do");
        var lines = ConversationPrompt.HintLines(ConversationContext.Empty with { TurnHints = both });
        Assert.Contains("screenshot_save target", lines);
        Assert.Contains("send_email target", lines);
        Assert.Contains("compose_email", lines);
        Assert.True(both!.IndexOf("screenshot_save", StringComparison.Ordinal) < both.IndexOf("xxxx", StringComparison.Ordinal));
    }

    // ------------------------------------------------------------------ screenshot_save through the executor

    [Theory]
    [InlineData(LanguageCode.Hinglish, "Maine poori screen ka screenshot le liya")]
    [InlineData(LanguageCode.English, "I took a screenshot of the whole screen")]
    [InlineData(LanguageCode.Hindi, "मैंने पूरी स्क्रीन का स्क्रीनशॉट ले लिया")]
    public async Task A_screenshot_is_saved_at_once_as_a_png_in_the_work_folder_and_its_path_is_said(LanguageCode l, string start)
    {
        using var rig = new MailRig();
        var o = await rig.Run("screenshot_save", "", l);
        Assert.False(o.NeedsConfirmation);
        Assert.Null(o.ActFailure);
        var file = Assert.Single(Directory.GetFiles(rig.S.ScreenshotFolder, "screenshot-*.png"));
        Assert.StartsWith(start, o.SpokenReply);
        Assert.Contains(file, o.SpokenReply);
        Assert.Contains(l switch { LanguageCode.English => "whatever was on the screen", LanguageCode.Hindi => "जो स्क्रीन पर दिख रहा था", _ => "jo screen par dikh raha tha" }, o.SpokenReply);
        Assert.Equal(0, FeminineVoiceGuard.CountMasculineFirstPerson(o.SpokenReply!));
        Assert.Equal(new[] { "authorized", "done" }, rig.Exec.Audit.Rows.Where(r => r.Action == "screenshot_save").Select(r => r.Outcome));
        Assert.Equal(0x89, File.ReadAllBytes(file)[0]);
        Assert.Empty(rig.Port.Sent);
        Assert.Equal(0, rig.Port.ComCalls);
    }

    [Fact]
    public async Task A_failed_screenshot_says_why_and_saves_nothing()
    {
        using var rig = new MailRig();
        rig.Screens.Fail = ScreenshotResult.Failure(ScreenshotError.SensitiveWindow, "the window in front is a sensitive window (password manager or credential prompt); it is not read", "KeePass");
        var o = await rig.Run("screenshot_save", "window", LanguageCode.Hinglish, ("then", "send_email"), ("to", "rahul"));
        Assert.NotNull(o.ActFailure);
        Assert.Contains("password ya security", o.SpokenReply);
        Assert.False(o.NeedsConfirmation);                            // no mail card for a picture that was not taken
        Assert.False(Directory.Exists(rig.S.ScreenshotFolder) && Directory.GetFiles(rig.S.ScreenshotFolder).Length > 0);
    }

    // ------------------------------------------------------------------ the chain: screenshot -> send card

    [Fact]
    public async Task Screenshot_then_email_is_one_turn_that_ends_at_the_exact_send_card_and_no_sends_nothing()
    {
        using var rig = new MailRig();
        var o = await rig.Run("screenshot_save", "window", LanguageCode.Hinglish, ("then", "send_email"), ("to", "rahul"));
        var file = Assert.Single(Directory.GetFiles(rig.S.ScreenshotFolder, "*.png"));
        Assert.Equal(ScreenshotScope.FrontWindow, Assert.Single(rig.Screens.Requests).Scope);
        Assert.True(o.NeedsConfirmation);
        Assert.Contains("screenshot le liya", o.SpokenReply);                               // what was done ...
        var card = o.Confirm!.PlainQuestion;                                                // ... and the exact mail
        Assert.StartsWith("Kya main yeh email abhi bhej doon?", card);
        Assert.Contains("rahul = Rahul Sharma <rahul.sharma@example.com> (address book)", card);
        Assert.Contains("owner@example.com", card);                                         // from Outlook's default account
        Assert.Contains($"{Path.GetFileName(file)} ({MailText.Size(new FileInfo(file).Length)})", card);
        Assert.Contains("Subject: \"Screenshot ", card);
        Assert.Contains("Screenshot mein woh sab hai jo screen par tha", card);
        Assert.Contains("held_for_yes", rig.Exec.Audit.Rows.Where(r => r.Action == "send_email").Select(r => r.Outcome));
        Assert.Empty(rig.Port.Sent);

        var no = await rig.No();
        Assert.True(no.Handled);
        Assert.Empty(rig.Port.Sent);
        Assert.Empty(rig.Port.Drafts);
    }

    [Fact]
    public async Task After_the_yes_exactly_the_shown_mail_is_sent_once_also_by_voice()
    {
        using var rig = new MailRig();
        var o = await rig.Run("screenshot_save", "", LanguageCode.Hinglish, ("then", "send_email"), ("to", "rahul"), ("subject", "Error screen"), ("body", "Yeh error aa raha hai, dekh lo."));
        Assert.True(o.NeedsConfirmation);
        var res = await rig.Yes(TurnInput.Voice(0.95));
        Assert.True(res.Handled);
        Assert.Null(res.Outcome!.ActFailure);
        var sent = Assert.Single(rig.Port.Sent);
        Assert.Equal(new[] { "rahul.sharma@example.com" }, sent.To);
        Assert.Equal("Error screen", sent.Subject);
        Assert.Equal("Hello Rahul,\r\n\r\nYeh error aa raha hai, dekh lo.\r\n\r\nAttached: " + Path.GetFileName(sent.Attachments[0]) + ".\r\n\r\nRegards,\r\nAlex", sent.Body);   // MailStyle: structure only
        Assert.Equal(Directory.GetFiles(rig.S.ScreenshotFolder, "*.png"), sent.Attachments);
        Assert.Contains("Bhej diya", res.Outcome.SpokenReply);
        Assert.Contains("owner@example.com", res.Outcome.SpokenReply);
    }

    // ------------------------------------------------------------------ send_email on its own

    [Fact]
    public async Task A_named_file_is_attached_with_its_size_on_the_card()
    {
        using var rig = new MailRig();
        File.WriteAllBytes(rig.P("invoice.pdf"), new byte[3000]);
        var o = await rig.Run("send_email", "accounts@example.com, rahul", LanguageCode.English, ("subject", "Invoice"), ("body", "Please find the invoice."), ("attach", rig.P("invoice.pdf")));
        Assert.True(o.NeedsConfirmation);
        Assert.StartsWith("Shall I send this email now?", o.Confirm!.PlainQuestion);
        Assert.Contains("To: accounts@example.com, rahul = Rahul Sharma <rahul.sharma@example.com> (address book)", o.Confirm.PlainQuestion);
        Assert.Contains("invoice.pdf (2.9 KB)", o.Confirm.PlainQuestion);
        Assert.Contains("Please find the invoice.", o.Confirm.PlainQuestion);   // finished by MailStyle (greeting + closing), the card shows it all
        var res = await rig.Yes();
        Assert.Null(res.Outcome!.ActFailure);
        Assert.Equal(new[] { "accounts@example.com", "rahul.sharma@example.com" }, Assert.Single(rig.Port.Sent).To);
    }

    [Fact]
    public async Task Recipients_in_the_to_argument_count_like_the_target()
    {
        using var rig = new MailRig();
        var o = await rig.Run("send_email", "", LanguageCode.Hinglish, ("to", "rahul"), ("subject", "Hi"));
        Assert.True(o.NeedsConfirmation);
        Assert.Contains("rahul.sharma@example.com", o.Confirm!.PlainQuestion);
    }

    [Fact]
    public async Task A_mail_that_changed_after_the_card_is_not_sent()
    {
        using var rig = new MailRig();
        File.WriteAllText(rig.P("notes.txt"), "v1");
        var o = await rig.Run("send_email", "rahul@example.com", LanguageCode.Hinglish, ("attach", rig.P("notes.txt")), ("subject", "Notes"));
        Assert.True(o.NeedsConfirmation);
        File.WriteAllText(rig.P("notes.txt"), "version two, longer");
        var res = await rig.Yes();
        Assert.NotNull(res.Outcome!.ActFailure);
        Assert.Contains("mail badal gaya", res.Outcome.SpokenReply);
        Assert.Empty(rig.Port.Sent);
    }

    [Fact]
    public async Task Without_outlook_set_up_it_says_so_at_once_with_no_card_and_no_outlook_start()
    {
        using var rig = new MailRig();
        rig.Port.Quick = new MailStatus(MailProblem.NoProfile, "Outlook on this PC has no mail profile yet (no account has been set up in Outlook)");
        var o = await rig.Run("send_email", "rahul@example.com", LanguageCode.Hinglish, ("subject", "Hi"));
        Assert.False(o.NeedsConfirmation);
        Assert.Contains("Outlook mein abhi koi mail account set nahi hai", o.ActFailure);
        Assert.Empty(rig.Cards);
        Assert.Equal(0, rig.Port.ComCalls);
        Assert.Contains("refused_cannot", rig.Exec.Audit.Rows.Select(r => r.Outcome));

        // the chained form: the screenshot is still saved and said, then the same honest reason
        var c = await rig.Run("screenshot_save", "window", LanguageCode.Hinglish, ("then", "send_email"), ("to", "rahul@example.com"));
        Assert.False(c.NeedsConfirmation);
        Assert.Contains("screenshot le liya", c.SpokenReply);
        Assert.Contains("Outlook mein abhi koi mail account set nahi hai", c.SpokenReply);
        Assert.Empty(rig.Port.Sent);
    }

    [Theory]
    [InlineData("", "Kisko bhejun?")]
    [InlineData("priya", "\"priya\" ka address nahi mila")]
    [InlineData("amit", "\"amit\" se kai contacts mile: Amit Rao <amit.rao@example.com>; Amit Jain <amit.j@example.com>")]
    public async Task A_missing_unknown_or_ambiguous_recipient_is_asked_never_guessed(string to, string expected)
    {
        using var rig = new MailRig();
        rig.Port.Book["amit"] = new MailResolution("amit", null, null, new[] { "Amit Rao <amit.rao@example.com>", "Amit Jain <amit.j@example.com>" }, "2 contacts match \"amit\"");
        var o = await rig.Exec.Exec.ExecuteAsync(ExecRig.Act("send_email", to, LanguageCode.Hinglish, ("subject", "Hi")), "t1", default);
        Assert.False(o.NeedsConfirmation);
        Assert.Contains(expected, o.SpokenReply);
        Assert.Empty(rig.Port.Sent);
    }

    [Fact]
    public async Task Secret_files_folders_relative_paths_and_a_missing_screenshot_are_never_attached()
    {
        using var rig = new MailRig();
        File.WriteAllText(rig.P(".env"), "KEY=1");
        Directory.CreateDirectory(rig.P("folder"));
        Directory.CreateDirectory(Path.Combine(rig.S.DataRoot, "memory"));
        File.WriteAllText(Path.Combine(rig.S.DataRoot, "memory", "m.db"), "x");
        foreach (var (attach, expected) in new[]
                 {
                     (rig.P(".env"), "key and secret files"), (rig.P("folder"), "it is a folder"), ("report.pdf", "full path"),
                     (Path.Combine(rig.S.DataRoot, "memory", "m.db"), "Vaani's own data"), ("screenshot", "abhi koi screenshot nahi liya"),
                     (rig.P("missing.pdf"), "does not exist"),
                 })
        {
            var o = await rig.Run("send_email", "rahul@example.com", LanguageCode.Hinglish, ("attach", attach));
            Assert.False(o.NeedsConfirmation, attach);
            Assert.Contains(expected, o.SpokenReply);
        }
        Assert.Empty(rig.Port.Sent);
        Assert.Empty(rig.Cards);
    }

    [Fact]
    public async Task The_word_screenshot_attaches_the_one_just_taken_in_a_later_turn()
    {
        using var rig = new MailRig();
        await rig.Run("screenshot_save", "", LanguageCode.Hinglish);
        var file = Assert.Single(Directory.GetFiles(rig.S.ScreenshotFolder, "*.png"));
        var o = await rig.Run("send_email", "rahul", LanguageCode.Hinglish, ("attach", "last screenshot"));
        Assert.True(o.NeedsConfirmation);
        Assert.Contains(Path.GetFileName(file), o.Confirm!.PlainQuestion);
    }

    [Fact]
    public async Task Without_a_yes_the_handler_itself_refuses_to_send()
    {
        using var rig = new MailRig();
        var r = new ActionRequest("send_email", "rahul@example.com", new Dictionary<string, string> { ["subject"] = "x" });
        Assert.Null(await rig.Send.PrepareAsync(r, LanguageCode.English, default));
        var res = await rig.Send.RunAsync(r, userApproved: false, LanguageCode.English, default);
        Assert.False(res.Succeeded);
        Assert.Empty(rig.Port.Sent);
    }

    // ------------------------------------------------------------------ compose_email

    [Fact]
    public async Task A_draft_is_made_and_shown_only_after_its_card_and_nothing_is_sent()
    {
        using var rig = new MailRig();
        var o = await rig.Run("compose_email", "rahul", LanguageCode.Hinglish, ("subject", "Kal ki meeting"), ("body", "Kal 5 baje milte hain."));
        Assert.True(o.NeedsConfirmation);
        Assert.StartsWith("Kya main yeh email Outlook mein draft bana kar aapke liye khol doon? Kuch bheja nahi jayega.", o.Confirm!.PlainQuestion);
        Assert.Empty(rig.Port.Drafts);
        var res = await rig.Yes();
        Assert.Null(res.Outcome!.ActFailure);
        var d = Assert.Single(rig.Port.Drafts);
        Assert.True(d.Show);
        Assert.Equal(new[] { "rahul.sharma@example.com" }, d.Message.To);
        Assert.Empty(rig.Port.Sent);
        Assert.Contains("Maine kuch nahi bheja", res.Outcome.SpokenReply);
    }
}

/// <summary>LIVE Outlook (opt-in: VAANI_OUTLOOK_LIVE=1, and only when Outlook has a mail profile): a DRAFT is created in the real Outlook (not shown,
/// never sent) and deleted again.</summary>
public sealed class OutlookLiveFactAttribute : FactAttribute
{
    public OutlookLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VAANI_OUTLOOK_LIVE") != "1") { Skip = "LIVE: set VAANI_OUTLOOK_LIVE=1 to create (and delete) one draft in the real Outlook"; return; }
        var status = OutlookMailPort.Decide(OutlookMailPort.ReadRegistry());
        if (!status.Usable) Skip = "LIVE: Outlook cannot be used without showing a setup window: " + status.Detail;
    }
}

/// <summary>LIVE screen (opt-in: VAANI_SCREENSHOT_LIVE=1): the real Windows source saves a whole-screen PNG (no window is opened or activated).</summary>
public sealed class ScreenshotLiveFactAttribute : FactAttribute
{
    public ScreenshotLiveFactAttribute()
    {
        if (Environment.GetEnvironmentVariable("VAANI_SCREENSHOT_LIVE") != "1") Skip = "LIVE: set VAANI_SCREENSHOT_LIVE=1 to capture the real screen (needs a connected Windows session)";
    }
}

public sealed class MailLiveTests
{
    [OutlookLiveFact]
    public async Task A_real_outlook_draft_is_created_and_deleted_never_sent()
    {
        var port = new OutlookMailPort();
        var status = await port.StatusAsync(default);
        Assert.True(status.Usable, status.Detail);
        var d = await port.CreateDraftAsync(new MailMessage(new[] { "vaani.test@example.com" }, Array.Empty<string>(), "Vaani live draft test (delete me)", "test", Array.Empty<string>()), show: false, default);
        Assert.True(d.Ok, d.Error);
        Assert.False(string.IsNullOrEmpty(d.DraftId));
        Assert.True(await port.DeleteDraftAsync(d.DraftId!, default));
    }

    [ScreenshotLiveFact]
    public async Task The_real_screen_is_saved_as_a_png()
    {
        var dir = Path.Combine(Path.GetTempPath(), "vaani-shot-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var r = await new WindowsScreenshotSource().SaveAsync(new ScreenshotRequest(ScreenshotScope.Screen), Path.Combine(dir, "s.png"), default);
            Assert.True(r.Ok, r.Error + " " + r.Detail);
            Assert.True(r.Width > 100 && r.Height > 100);
            Assert.Equal(r.Bytes, new FileInfo(r.File!).Length);
        }
        finally { try { Directory.Delete(dir, true); } catch (Exception) { } }
    }
}
