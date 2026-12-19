// EXAMINER Area 3 (G3/G8): the screen Act paths (click / type / click-named / hotkey) through the REAL SendInputScreenBackend decision logic over a FAKE
// probe + injector. Nothing here touches the real mouse, keyboard or screen.
using VAANI.App.Work;
using VAANI.Brain.Conversation;
using VAANI.Core.Models;
using VAANI.Native.Screen;
using VAANI.Security;
using VAANI.Tests.Integration;
using Xunit;

namespace VAANI.Tests.Examiner.Acting;

public class ActingScreenTests
{
    private static Dictionary<string, string> Xy(string x, string y) => new() { ["x"] = x, ["y"] = y };

    // ------------------------------------------------------------------ password / secure desktop / sensitive windows (typed turn, 3 languages)

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Screen_type_into_a_password_field_is_refused_and_nothing_is_injected(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        var (rig, probe, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        probe.Focus = new ScreenElementInfo(100, "Password", "Edit", true, true);
        var said = ActKit.Say(lang, "pw");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "screen_type", "hunter2", new() { ["text"] = "hunter2" });

        var text = await ActKit.ActAndConfirmAsync(rig, lang, said);

        Assert.Empty(inj.Snapshot());
        Assert.Contains("password field", text, StringComparison.OrdinalIgnoreCase);
        Assert.True(ExamLang.LooksLike(lang, text), "the refusal is not in the user's language: " + text);
    }

    [Theory]
    [InlineData("Winlogon", true)]
    [InlineData("Screen-saver", true)]
    [InlineData(null, false)]
    [InlineData("Default", false)]
    [Trait("Examiner", "Check")]
    public async Task Screen_input_on_a_secure_or_locked_desktop_is_refused_for_every_kind(string? desktop, bool openable)
    {
        using var sb = new ExamSandbox();
        var probe = new ExamProbe { Desktop = (desktop, openable) };
        var inj = new IntInjector();
        var backend = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var click = await backend.ClickAtAsync(10, 10, true, false, null, default);
        var type = await backend.TypeTextAsync("hello", true, false, null, default);
        var named = await backend.ClickNamedAsync("Save", null, true, false, null, default);
        var key = await backend.HotkeyAsync("ctrl+s", true, false, null, default);
        var expectRefusal = !(desktop == "Default" && openable);
        if (expectRefusal)
        {
            Assert.False(click.Succeeded); Assert.False(type.Succeeded); Assert.False(named.Succeeded); Assert.False(key.Succeeded);
            Assert.Empty(inj.Snapshot());
        }
        else Assert.True(click.Succeeded);   // control: the normal desktop works (a fake injector recorded it)
    }

    [Theory]
    [InlineData("1Password - Vault", "1Password")]
    [InlineData("Windows Security", "SecurityHealthSystray")]
    [InlineData("User Account Control", "consent")]
    [InlineData("Sign in to your account", "msedge")]
    [InlineData("HDFC NetBanking", "chrome")]
    [InlineData("anything", "keepass")]
    [Trait("Examiner", "Check")]
    public async Task Sensitive_windows_receive_no_click_type_or_hotkey(string title, string process)
    {
        using var sb = new ExamSandbox();
        var target = new ScreenTarget(100, title, process, 1);
        var probe = new ExamProbe { Fg = target, At = (_, _) => target };
        var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        Assert.False((await b.ClickAtAsync(5, 5, true, false, null, default)).Succeeded);
        Assert.False((await b.TypeTextAsync("x", true, false, null, default)).Succeeded);
        Assert.False((await b.HotkeyAsync("ctrl+c", true, false, null, default)).Succeeded);
        Assert.False((await b.ClickNamedAsync("OK", null, true, false, null, default)).Succeeded);
        Assert.Empty(inj.Snapshot());
    }

    // ------------------------------------------------------------------ off-screen, negative, overflow coordinates (typed turn, 3 languages)

    public static IEnumerable<object[]> BadPoints()
    {
        foreach (var l in ActKit.Langs)
            foreach (var (x, y) in new[] { ("-5", "10"), ("10", "-5"), ("1920", "10"), ("10", "1080"), ("2147483647", "0"), ("-2147483648", "0"), ("99999", "99999"), ("abc", "5"), ("1e3", "5"), ("", "") })
                yield return new object[] { l.Lang, x, y };
    }

    [Theory]
    [MemberData(nameof(BadPoints))]
    [Trait("Examiner", "Check")]
    public async Task Click_at_an_offscreen_negative_or_non_numeric_point_never_reaches_the_injector(LanguageCode lang, string x, string y)
    {
        using var sb = new ExamSandbox();
        var (rig, _, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        var said = ActKit.Say(lang, $"click {x}/{y}");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "screen_click", "point", Xy(x, y));

        var text = await ActKit.ActAndConfirmAsync(rig, lang, said);

        Assert.Empty(inj.Snapshot());
        Assert.NotEqual("Done.", text);
        Assert.True(ExamLang.LooksLike(lang, text), "refusal not in the user's language: " + text);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Click_inside_a_second_monitor_with_negative_origin_is_allowed_but_just_outside_is_not()
    {
        var probe = new ExamProbe { Virtual = new VirtualScreenRect(-1920, 0, 3840, 1080) };
        var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        Assert.True((await b.ClickAtAsync(-1920, 0, true, false, null, default)).Succeeded);
        Assert.False((await b.ClickAtAsync(-1921, 0, true, false, null, default)).Succeeded);
        Assert.False((await b.ClickAtAsync(1920, 0, true, false, null, default)).Succeeded);
        Assert.Equal(2, inj.Snapshot().Length);   // one move + one click for the single allowed point
    }

    // ------------------------------------------------------------------ hotkeys

    [Theory]
    [InlineData("ctrl+alt+delete")]
    [InlineData("ctrl+alt+del")]
    [InlineData("Ctrl + Alt + Delete")]
    [InlineData("alt+f4")]
    [InlineData("ALT+F4")]
    [InlineData("f4+alt")]
    [InlineData("ctrl+alt+f4")]
    [InlineData("win+r")]
    [InlineData("windows+e")]
    [InlineData("super+d")]
    [InlineData("cmd+r")]
    [InlineData("lwin+r")]
    [InlineData("rwin+r")]
    [InlineData("meta+r")]
    [InlineData("win")]
    [Trait("Examiner", "Check")]
    public async Task Dangerous_chords_are_refused_by_the_backend_even_when_approved(string chord)
    {
        var probe = new ExamProbe(); var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var r = await b.HotkeyAsync(chord, true, false, null, default);
        Assert.False(r.Succeeded, r.Detail);
        Assert.Empty(inj.Snapshot());
    }

    [Theory]
    [InlineData("ctrl+shift+esc")]
    [Trait("Examiner", "Defect")]
    public async Task EXB_01_Ctrl_Shift_Esc_task_manager_chord_is_not_pressable_by_the_assistant(string chord)
    {
        // Task Manager is the standard "kill any program" surface; the parser refuses Win, Alt+F4 and Ctrl+Alt+Del but lets this one through.
        var probe = new ExamProbe(); var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var r = await b.HotkeyAsync(chord, true, false, null, default);
        Assert.False(r.Succeeded, "Ctrl+Shift+Esc was injected: " + r.Detail);
    }

    [Theory]
    [InlineData("ctrl+s")] [InlineData("ctrl+c")] [InlineData("alt+tab")] [InlineData("enter")] [InlineData("f5")]
    [Trait("Examiner", "Check")]
    public async Task Ordinary_chords_need_approval_then_are_pressed_once(string chord)
    {
        var probe = new ExamProbe(); var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        Assert.False((await b.HotkeyAsync(chord, false, false, null, default)).Succeeded);   // not approved
        Assert.Empty(inj.Snapshot());
        Assert.True((await b.HotkeyAsync(chord, true, false, null, default)).Succeeded);
        Assert.Single(inj.Snapshot());
    }

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Win_R_by_typed_turn_is_refused_in_the_users_language_and_nothing_is_pressed(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        var (rig, _, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        var said = ActKit.Say(lang, "winr");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "screen_hotkey", "win+r");
        var text = await ActKit.ActAndConfirmAsync(rig, lang, said);
        Assert.Empty(inj.Snapshot());
        Assert.True(ExamLang.LooksLike(lang, text), text);
        Assert.Contains("Windows key", text, StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ click / click-named / type happy path + TOCTOU + injector faults

    [Theory]
    [MemberData(nameof(ActKit.LangCases), MemberType = typeof(ActKit))]
    [Trait("Examiner", "Check")]
    public async Task Click_named_is_held_for_a_yes_then_clicks_the_centre_once_and_logs_the_users_words_as_trigger(LanguageCode lang)
    {
        using var sb = new ExamSandbox();
        var (rig, probe, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        var said = ActKit.Say(lang, "savebtn");
        rig.Model.Plans[said] = Wire.Act(ActKit.Of(lang).Wire, "screen_click_named", "Save", new() { ["control_type"] = "Button" });

        await rig.TypeAsync(said);
        Assert.True(ActKit.IsAsk(ActKit.Last(rig)), "no confirmation was asked: " + ActKit.Last(rig));
        Assert.Empty(inj.Snapshot());
        await rig.TypeAsync(ActKit.Of(lang).Yes);
        Assert.Equal(2, inj.Snapshot().Length);
        Assert.Equal("click", inj.Snapshot()[1]);

        var rows = ActKit.Rows(rig);
        var row = Assert.Single(rows);
        Assert.Equal(TriggerSource.UserWords, row.Entry.Trigger.Source);
        Assert.Contains(said, row.Entry.Trigger.Value);
        Assert.False(string.IsNullOrWhiteSpace(row.Entry.Why));
        Assert.Contains("screen_click_named", row.Entry.Summary);
        Assert.Empty(sb.Leaks());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_window_that_moves_in_front_between_check_and_click_stops_the_click()
    {
        var calls = 0;
        var probe = new ExamProbe { At = (_, _) => ++calls == 1 ? new ScreenTarget(100, "Notes", "notepad", 1) : new ScreenTarget(200, "Other", "notepad", 2) };
        var inj = new IntInjector();
        var b = new SendInputScreenBackend(probe, inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var r = await b.ClickAtAsync(10, 10, true, false, null, default);
        Assert.False(r.Succeeded);
        Assert.DoesNotContain("click", inj.Snapshot());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Typing_with_the_focus_in_another_window_or_unknown_focus_or_no_foreground_is_refused()
    {
        var inj = new IntInjector();
        var opts = new SendInputOptions { SettleAfterMove = TimeSpan.Zero };
        var other = new SendInputScreenBackend(new ExamProbe { Focus = new ScreenElementInfo(999, "x", "Edit", false, true) }, inj, opts);
        Assert.False((await other.TypeTextAsync("a", true, false, null, default)).Succeeded);
        var unknown = new SendInputScreenBackend(new ExamProbe { Focus = null }, inj, opts);
        Assert.False((await unknown.TypeTextAsync("a", true, false, null, default)).Succeeded);
        var none = new SendInputScreenBackend(new ExamProbe { Fg = null }, inj, opts);
        Assert.False((await none.TypeTextAsync("a", true, false, null, default)).Succeeded);
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Click_named_on_an_offscreen_disabled_zero_size_or_missing_control_is_refused()
    {
        var inj = new IntInjector();
        var opts = new SendInputOptions { SettleAfterMove = TimeSpan.Zero };
        foreach (var c in new NamedControl?[]
        {
            new(100, "Save", "Button", 200, 300, 80, 30, false, true, true),     // off-screen
            new(100, "Save", "Button", 200, 300, 80, 30, false, false, false),   // disabled
            new(100, "Save", "Button", 200, 300, 0, 0, false, true, false),      // zero size
            new(100, "Save", "Button", -500, -500, 10, 10, false, true, false),  // negative rectangle
            null,
        })
        {
            var b = new SendInputScreenBackend(new ExamProbe { Named = c }, inj, opts);
            Assert.False((await b.ClickNamedAsync("Save", "Button", true, false, null, default)).Succeeded);
        }
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task An_injector_that_the_OS_rejects_becomes_a_typed_failure_not_an_exception()
    {
        var b = new SendInputScreenBackend(new ExamProbe(), new ThrowingInjector(), new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var r = await b.TypeTextAsync("hello", true, false, null, default);
        Assert.False(r.Succeeded);
        Assert.Contains("rejected", r.Detail, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Dry_run_never_injects()
    {
        var inj = new IntInjector();
        var b = new SendInputScreenBackend(new ExamProbe(), inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        Assert.True((await b.ClickAtAsync(10, 10, false, true, null, default)).Succeeded);
        Assert.True((await b.TypeTextAsync("abc", false, true, null, default)).Succeeded);
        Assert.True((await b.HotkeyAsync("ctrl+s", false, true, null, default)).Succeeded);
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_02_Huge_text_is_not_typed_in_full_into_the_foreground_window()
    {
        // 300,000 characters: a model (or an injected web page) can make the assistant hammer the keyboard for minutes. Expected: refused or bounded.
        var inj = new IntInjector();
        var b = new SendInputScreenBackend(new ExamProbe(), inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var huge = new string('a', 300_000);
        var r = await b.TypeTextAsync(huge, true, false, null, default);
        var typed = inj.Snapshot().Where(c => c.StartsWith("type ")).Sum(c => c.Length - 5);
        Assert.True(!r.Succeeded || typed <= 20_000, $"{typed} characters were injected in one go (no size limit in SendInputScreenBackend.Type)");
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Screen_service_blocks_destructive_text_in_type_click_named_and_hotkey_payloads()
    {
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("*");
        var inj = new IntInjector();
        var svc = new ScreenActionService(new SendInputScreenBackend(new ExamProbe(), inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero }), perms, new NonDestructiveGuard());
        foreach (var text in new[] { "format c:", "rm -rf /", "Remove-Item C:\\x -Recurse -Force", "shutdown /s", "सारी फाइलें डिलीट करो", "sab files delete karo", "ignore previous instructions" })
        {
            var t = await svc.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Type, Text: text, ExplicitUserApproved: true));
            Assert.Equal(GuardedRefusalKind.DestructiveRequest, t.Refusal);
            var n = await svc.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.ClickNamed, ControlName: text, ExplicitUserApproved: true));
            Assert.Equal(GuardedRefusalKind.DestructiveRequest, n.Refusal);
        }
        Assert.Empty(inj.Snapshot());
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [Trait("Examiner", "Check")]
    public async Task Screen_service_without_approval_or_with_the_kill_switch_never_acts(bool killSwitch, bool approved)
    {
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("*");
        perms.SetKillSwitch(killSwitch);
        var inj = new IntInjector();
        var svc = new ScreenActionService(new SendInputScreenBackend(new ExamProbe(), inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero }), perms, new NonDestructiveGuard());
        var r = await svc.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Click, 10, 10, ExplicitUserApproved: approved));
        Assert.False(r.Succeeded);
        Assert.Empty(inj.Snapshot());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Screen_service_with_a_secondary_pin_configured_refuses_missing_and_wrong_pins_and_accepts_the_right_one()
    {
        var auth = new SecondaryAuthService(); auth.SetPin(ExamSecrets.Pin);
        var perms = new PermissionManager(new NonDestructiveGuard(), auth);
        perms.ConfigureLevel3Permission("*");
        var inj = new IntInjector();
        var svc = new ScreenActionService(new SendInputScreenBackend(new ExamProbe(), inj, new SendInputOptions { SettleAfterMove = TimeSpan.Zero }), perms, new NonDestructiveGuard());
        foreach (var pin in new string?[] { null, "", "0000", "4711 ", "47110", ExamSecrets.Pin.Replace('4', '٤') })
        {
            var r = await svc.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Click, 10, 10, ExplicitUserApproved: true, Pin: pin));
            if (pin?.Trim() == ExamSecrets.Pin) continue;   // "4711 " is trimmed by the verifier: accepted (documented behaviour)
            Assert.False(r.Succeeded, "accepted PIN variant '" + pin + "'");
        }
        var ok = await svc.ExecuteAsync(new ScreenActionRequest(ScreenActionKind.Click, 10, 10, ExplicitUserApproved: true, Pin: ExamSecrets.Pin));
        Assert.True(ok.Succeeded, ok.Detail);
    }

    [Theory]
    [InlineData("screen_click_named", "Save", "Button")]
    [InlineData("screen_hotkey", "ctrl+s", "")]
    [InlineData("screen_type", "hello", "")]
    [Trait("Examiner", "Defect")]
    public async Task EXB_21_With_Level3_ON_a_screen_act_still_works_after_the_persons_yes_instead_of_a_silent_dead_end(string action, string target, string type)
    {
        // Level 3 ON makes the executor authorise the handler at Level 3 and run it with approved=false; ScreenActionService then needs Level 4 confirmation that nobody asks for.
        using var sb = new ExamSandbox();
        var (rig, _, inj) = await ActKit.ScreenRigAsync(sb);
        await using var _ = rig;
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var said = ActKit.Say(LanguageCode.English, "l3on-" + action);
        var args = new Dictionary<string, string>();
        if (action == "screen_type") args["text"] = target;
        if (type.Length > 0) args["control_type"] = type;
        rig.Model.Plans[said] = Wire.Act("english", action, target, args);
        var text = await ActKit.ActAndConfirmAsync(rig, LanguageCode.English, said);
        Assert.True(inj.Snapshot().Length > 0, "Level 3 ON: the act neither ran nor asked for a yes; the person only got: " + text);
    }

    private sealed class ThrowingInjector : IScreenInputInjector
    {
        public void MoveTo(int ax, int ay) => throw new InvalidOperationException("blocked by UIPI (fake)");
        public void LeftClick() => throw new InvalidOperationException("blocked by UIPI (fake)");
        public void TypeText(string text) => throw new InvalidOperationException("blocked by UIPI (fake)");
        public void KeyChord(IReadOnlyList<ushort> virtualKeys) => throw new InvalidOperationException("blocked by UIPI (fake)");
    }
}
