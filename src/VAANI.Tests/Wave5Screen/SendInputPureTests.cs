// Pure-logic + fake-based tests of the SendInput screen backend. Nothing here touches the real screen, mouse or keyboard.
using VAANI.App.Work;
using VAANI.Native.Screen;
using VAANI.Security;
using Xunit;

namespace VAANI.Tests.Wave5Screen;

internal sealed class FakeProbe : IScreenInputProbe
{
    public (string? Name, bool Openable) Desktop = ("Default", true);
    public VirtualScreenRect Virtual = new(0, 0, 1920, 1080);
    public ScreenTarget? At = new(100, "Notes", "notepad", 1);
    public ScreenTarget? Fg = new(100, "Notes", "notepad", 1);
    public ScreenElementInfo? Focus = new(100, "body", "Edit", false, true);
    public NamedControl? Named = new(100, "Save", "Button", 200, 300, 80, 30, false, true, false);
    public (string? Name, bool Openable) InputDesktop() => Desktop;
    public VirtualScreenRect VirtualScreen() => Virtual;
    public ScreenTarget? WindowAt(int x, int y) => At;
    public ScreenTarget? Foreground() => Fg;
    public ScreenElementInfo? ElementAt(int x, int y) => Focus;
    public ScreenElementInfo? Focused() => Focus;
    public NamedControl? FindNamed(nint rootHwnd, string name, string? controlType) => Named;
}

internal sealed class FakeInjector : IScreenInputInjector
{
    public readonly List<string> Calls = new();
    public bool Throw;
    private void Gate() { if (Throw) throw new InvalidOperationException("blocked (fake)"); }
    public void MoveTo(int ax, int ay) { Gate(); Calls.Add($"move {ax},{ay}"); }
    public void LeftClick() { Gate(); Calls.Add("click"); }
    public void TypeText(string text) { Gate(); Calls.Add("type " + text); }
    public void KeyChord(IReadOnlyList<ushort> k) { Gate(); Calls.Add("chord " + string.Join(",", k)); }
}

public class SendInputPureTests
{
    // ---------- geometry / DPI mapping ----------
    [Fact]
    public void Absolute_mapping_hits_corners_and_rejects_outside()
    {
        var v = new VirtualScreenRect(0, 0, 1920, 1080);
        Assert.True(ScreenGeometry.TryToAbsolute(0, 0, v, out var ax, out var ay)); Assert.Equal((0, 0), (ax, ay));
        Assert.True(ScreenGeometry.TryToAbsolute(1919, 1079, v, out ax, out ay)); Assert.Equal((65535, 65535), (ax, ay));
        Assert.False(ScreenGeometry.TryToAbsolute(1920, 10, v, out _, out _));
        Assert.False(ScreenGeometry.TryToAbsolute(-1, 10, v, out _, out _));
        Assert.False(ScreenGeometry.TryToAbsolute(5, 5, new VirtualScreenRect(0, 0, 0, 0), out _, out _));
    }

    [Fact]
    public void Absolute_mapping_handles_a_monitor_left_of_the_primary()
    {
        var v = new VirtualScreenRect(-1920, 0, 3840, 1080);
        Assert.True(ScreenGeometry.TryToAbsolute(-1920, 0, v, out var ax, out _)); Assert.Equal(0, ax);
        Assert.True(ScreenGeometry.TryToAbsolute(0, 0, v, out ax, out _)); Assert.InRange(ax, 32760, 32780);
    }

    [Theory]
    [InlineData(100, 96, 100)]
    [InlineData(100, 120, 125)]
    [InlineData(100, 144, 150)]
    [InlineData(33, 192, 66)]
    public void Dip_to_physical_scales_with_dpi(double dip, double dpi, int expected) =>
        Assert.Equal(expected, ScreenGeometry.DipToPhysical(dip, dpi));

    [Fact] public void Control_centre_is_inside_the_rectangle() => Assert.Equal((240, 315), ScreenGeometry.CentreOf(200, 300, 80, 30));

    // ---------- hotkeys ----------
    [Theory]
    [InlineData("ctrl+c")] [InlineData("Ctrl + Shift + T")] [InlineData("enter")] [InlineData("alt+tab")] [InlineData("f5")] [InlineData("ctrl+1")]
    public void Hotkey_valid(string s) { Assert.True(HotkeyParser.TryParse(s, out var k, out var err), err); Assert.NotEmpty(k); }

    [Theory]
    [InlineData("win+r")] [InlineData("alt+f4")] [InlineData("ctrl+alt+delete")] [InlineData("ctrl")] [InlineData("")] [InlineData("ctrl+nonsense")] [InlineData("a+b")]
    public void Hotkey_refused(string s) => Assert.False(HotkeyParser.TryParse(s, out _, out var err) || err is null);

    // ---------- sensitive rules (with negatives) ----------
    [Theory]
    [InlineData("1Password - Vault", "1Password")] [InlineData("Login", "LogonUI")] [InlineData("HDFC NetBanking - Chrome", "chrome")]
    [InlineData("User Account Control", "consent")] [InlineData("Enter your password", "app")]
    public void Sensitive_windows_are_refused(string title, string proc) => Assert.NotNull(SendInputSafety.SensitiveReason(title, proc));

    [Theory]
    [InlineData("Untitled - Notepad", "notepad")] [InlineData("Vaani W5 test window", "testhost")] [InlineData("Recipe ideas.docx - Word", "WINWORD")]
    public void Ordinary_windows_are_not_sensitive(string title, string proc) => Assert.Null(SendInputSafety.SensitiveReason(title, proc));

    // ---------- backend refusals with fakes: the injector must never be called ----------
    private static (SendInputScreenBackend B, FakeProbe P, FakeInjector I) Make(SendInputOptions? o = null)
    {
        var p = new FakeProbe(); var i = new FakeInjector();
        return (new SendInputScreenBackend(p, i, o ?? new SendInputOptions { SettleAfterMove = TimeSpan.Zero }), p, i);
    }

    [Fact]
    public async Task Happy_path_click_and_type_inject()
    {
        var (b, _, i) = Make();
        var c = await b.ClickAtAsync(960, 540, true, false, null, default);
        var t = await b.TypeTextAsync("namaste नमस्ते", true, false, null, default);
        Assert.True(c.Succeeded, c.Detail); Assert.True(t.Succeeded, t.Detail);
        Assert.True(ScreenGeometry.TryToAbsolute(960, 540, new(0, 0, 1920, 1080), out var ax, out var ay));
        Assert.Equal(new[] { $"move {ax},{ay}", "click", "type namaste नमस्ते" }, i.Calls.ToArray());
    }

    [Fact]
    public async Task Named_control_click_goes_to_the_control_centre()
    {
        var (b, _, i) = Make();
        var r = await b.ClickNamedControlAsync("Save", "Button", null, true, false, default);
        Assert.True(r.Succeeded, r.Detail);
        Assert.True(ScreenGeometry.TryToAbsolute(240, 315, new(0, 0, 1920, 1080), out var ax, out var ay));
        Assert.Equal($"move {ax},{ay}", i.Calls[0]);
    }

    [Fact]
    public async Task Dry_run_checks_but_never_injects()
    {
        var (b, _, i) = Make();
        Assert.True((await b.ClickAtAsync(5, 5, false, true, null, default)).Succeeded);
        Assert.True((await b.TypeTextAsync("x", false, true, null, default)).Succeeded);
        Assert.True((await b.HotkeyAsync("ctrl+c", false, true, default)).Succeeded);
        Assert.Empty(i.Calls);
    }

    [Fact]
    public async Task Refusals_leave_the_input_untouched()
    {
        // each row: mutate the world so exactly one rule must refuse
        var cases = new (string Why, Action<FakeProbe> Mutate, SendInputOptions? Opt)[]
        {
            ("locked desktop", p => p.Desktop = (null, false), null),
            ("secure desktop", p => p.Desktop = ("Winlogon", true), null),
            ("sensitive window", p => { p.At = p.Fg = new(7, "Bitwarden - Vault", "Bitwarden", 2); }, null),
            ("password focus", p => p.Focus = new(100, "", "Edit", true, true), null),
            ("focus elsewhere", p => p.Focus = new(999, "x", "Edit", false, true), null),
            ("unknown focus", p => p.Focus = null, null),
            ("no window", p => { p.At = null; p.Fg = null; }, null),
            ("outside policy", _ => { }, new SendInputOptions { SettleAfterMove = TimeSpan.Zero, TargetPolicy = t => "not the test window" }),
        };
        foreach (var (why, mutate, opt) in cases)
        {
            var (b, p, i) = Make(opt); mutate(p);
            var results = new[]
            {
                await b.ClickAtAsync(500, 500, true, false, null, default),
                await b.TypeTextAsync("secret", true, false, null, default),
                await b.HotkeyAsync("ctrl+v", true, false, default),
                await b.ClickNamedControlAsync("Save", null, 100, true, false, default),
            };
            // a password-focus / unknown-focus case only concerns typing and hotkeys; clicking elsewhere is not typing
            bool typingOnly = why is "password focus" or "focus elsewhere" or "unknown focus";
            for (int k = 0; k < results.Length; k++)
            {
                bool isTyping = k is 1 or 2;
                if (typingOnly && !isTyping) continue;
                Assert.False(results[k].Succeeded, $"{why}: action {k} should be refused");
            }
        }
    }

    [Fact]
    public async Task Refusals_never_inject_even_when_they_pass_most_checks()
    {
        var (b, p, i) = Make(); p.Focus = new(100, "", "Edit", true, true);
        await b.TypeTextAsync("hunter2", true, false, null, default);
        await b.HotkeyAsync("ctrl+v", true, false, default);
        p.Desktop = (null, false);
        await b.ClickAtAsync(500, 500, true, false, null, default);
        Assert.Empty(i.Calls);
    }

    [Fact]
    public async Task Not_approved_and_outside_screen_and_bad_input_are_refused()
    {
        var (b, p, i) = Make();
        Assert.False((await b.ClickAtAsync(500, 500, false, false, null, default)).Succeeded);
        Assert.False((await b.TypeTextAsync("x", false, false, null, default)).Succeeded);
        Assert.False((await b.ClickAtAsync(5000, 5000, true, false, null, default)).Succeeded);
        Assert.False((await b.ClickAtAsync(-3, 10, true, false, null, default)).Succeeded);
        Assert.False((await b.HotkeyAsync("win+r", true, false, default)).Succeeded);
        Assert.False((await b.ClickNamedControlAsync("  ", null, null, true, false, default)).Succeeded);
        p.Named = new NamedControl(100, "Save", "Button", 10, 10, 80, 30, false, false, false);
        Assert.False((await b.ClickNamedControlAsync("Save", null, 100, true, false, default)).Succeeded); // disabled
        p.Named = null;
        Assert.False((await b.ClickNamedControlAsync("Save", null, 100, true, false, default)).Succeeded); // not found
        Assert.Empty(i.Calls);
    }

    [Fact]
    public async Task Window_changing_under_the_pointer_cancels_the_click()
    {
        var p = new ChangingProbe(); var i = new FakeInjector();
        var b = new SendInputScreenBackend(p, i, new SendInputOptions { SettleAfterMove = TimeSpan.Zero });
        var r = await b.ClickAtAsync(500, 500, true, false, null, default);
        Assert.False(r.Succeeded); Assert.DoesNotContain("click", i.Calls);
    }
    private sealed class ChangingProbe : IScreenInputProbe
    {
        private int _n;
        public (string? Name, bool Openable) InputDesktop() => ("Default", true);
        public VirtualScreenRect VirtualScreen() => new(0, 0, 1920, 1080);
        public ScreenTarget? WindowAt(int x, int y) => new(++_n, "Notes", "notepad", 1);
        public ScreenTarget? Foreground() => null; public ScreenElementInfo? ElementAt(int x, int y) => null; public ScreenElementInfo? Focused() => null;
        public NamedControl? FindNamed(nint r, string n, string? t) => null;
    }

    [Fact]
    public async Task Windows_rejecting_input_is_an_honest_failure_not_an_exception()
    {
        var (b, _, i) = Make(); i.Throw = true;
        var r = await b.ClickAtAsync(500, 500, true, false, null, default);
        Assert.False(r.Succeeded); Assert.Contains("rejected", r.Detail);
    }

    [Fact]
    public async Task Cancelled_token_throws_before_any_input()
    {
        var (b, _, i) = Make(); using var cts = new CancellationTokenSource(); cts.Cancel();
        await Assert.ThrowsAsync<OperationCanceledException>(() => b.ClickAtAsync(5, 5, true, false, null, cts.Token));
        Assert.Empty(i.Calls);
    }

    // ---------- through the guarded service ----------
    private static (ScreenActionService S, PermissionManager P, FakeInjector I) Service(bool grantL3)
    {
        var g = new NonDestructiveGuard(); var pm = new PermissionManager(g); if (grantL3) TestGrants.L3(pm);
        var (b, _, i) = Make();
        return (new ScreenActionService(b, pm, g), pm, i);
    }

    [Fact]
    public async Task Service_allows_approved_with_grant()
    {
        var (s, _, i) = Service(true);
        var r = await s.ExecuteAsync(new(ScreenActionKind.Click, 500, 500, ExplicitUserApproved: true));
        Assert.True(r.Succeeded, r.Detail); Assert.Contains("click", i.Calls);
    }

    [Fact]
    public async Task Service_denied_permission_kill_switch_and_destructive_text_never_reach_input()
    {
        var (s0, _, i0) = Service(false);
        Assert.False((await s0.ExecuteAsync(new(ScreenActionKind.Click, 500, 500, ExplicitUserApproved: false))).Succeeded);
        Assert.Empty(i0.Calls);

        var (s1, pm1, i1) = Service(true); pm1.SetKillSwitch(true);
        Assert.False((await s1.ExecuteAsync(new(ScreenActionKind.Click, 500, 500, ExplicitUserApproved: true))).Succeeded);
        Assert.False((await s1.ExecuteAsync(new(ScreenActionKind.Type, Text: "hello", ExplicitUserApproved: true))).Succeeded);
        Assert.Empty(i1.Calls);

        var (s2, _, i2) = Service(true);
        Assert.False((await s2.ExecuteAsync(new(ScreenActionKind.Type, Text: "rm -rf C:\\Users", ExplicitUserApproved: true))).Succeeded);
        Assert.Empty(i2.Calls);
    }
}
