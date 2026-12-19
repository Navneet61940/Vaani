// Real screen-control backend: move / click / type / hotkey through SendInput, DPI-aware, UIA named-control click preferred.
// It is only meant to be reached through VAANI.App.Work.ScreenActionService (permission Level 4, kill switch, NonDestructiveGuard).
// Defence in depth: the backend itself refuses (never throws a silent success) when
//   - the action is not explicitly approved (non dry-run),
//   - the input desktop is not the user's interactive desktop (locked screen, UAC / secure desktop, no access),
//   - the target window is on the sensitive list or outside the optional target policy,
//   - the keyboard focus is a password field (UIA IsPassword) or sits in another window than the foreground one.
// Coordinates are physical screen pixels (per-monitor v2 DPI context is entered for the call).
using VAANI.App.Work;
using VAANI.Windows;

namespace VAANI.Native.Screen;

/// <summary>Reads what is on the screen right now. Default = Win32 + UIA; tests substitute a fake.</summary>
public interface IScreenInputProbe
{
    /// <summary>The desktop that receives input: Name "Default" + Openable = usable; anything else = locked / secure / no access.</summary>
    (string? Name, bool Openable) InputDesktop();
    VirtualScreenRect VirtualScreen();
    ScreenTarget? WindowAt(int x, int y);
    ScreenTarget? Foreground();
    ScreenElementInfo? ElementAt(int x, int y);
    ScreenElementInfo? Focused();
    NamedControl? FindNamed(nint rootHwnd, string name, string? controlType);
}

/// <summary>Injects raw input. Throws <see cref="InvalidOperationException"/> when the OS rejects it (e.g. UIPI, secure desktop).</summary>
public interface IScreenInputInjector
{
    void MoveTo(int ax, int ay);
    void LeftClick();
    void TypeText(string text);
    void KeyChord(IReadOnlyList<ushort> virtualKeys);
}

public sealed class SendInputOptions
{
    /// <summary>Extra target restriction: return a refusal reason to block the window, null to allow. Null = no extra restriction.</summary>
    public Func<ScreenTarget, string?>? TargetPolicy { get; init; }
    public bool RequireInteractiveDesktop { get; init; } = true;
    public TimeSpan SettleAfterMove { get; init; } = TimeSpan.FromMilliseconds(120);   // 2026-12-19: 30 ms let WinUI (Calculator) drop the press of a button the pointer had just arrived on; 120 ms worked every time

    /// <summary>Skydive S4: how fast the pointer glides to its target. Default Instant (the old behaviour); VAANI_MOUSE_SPEED = fast | balanced | deliberate sets it.</summary>
    public MouseSpeed MouseSpeed { get; init; } = MouseGlideMath.Parse(Environment.GetEnvironmentVariable("VAANI_MOUSE_SPEED"));

    /// <summary>Reads the real pointer (for the glide start and for "the person moved the mouse"). Null = the Win32 one.</summary>
    public ICursorReader? Cursor { get; init; }

    /// <summary>Wave 7 (EXB-02): longest text typed in one action. Longer text is refused as a whole (never cut silently), so a model
    /// or an injected page cannot make the assistant hammer the keyboard for minutes.</summary>
    public int MaxTypedChars { get; init; } = DefaultMaxTypedChars;

    public const int DefaultMaxTypedChars = 10_000;
}

public sealed class SendInputScreenBackend : IScreenControlBackend
{
    private readonly IScreenInputProbe _probe;
    private readonly IScreenInputInjector _input;
    private readonly SendInputOptions _o;

    public SendInputScreenBackend() : this(new Win32ScreenInputProbe(), new Win32ScreenInputInjector(), new SendInputOptions()) { }
    public SendInputScreenBackend(SendInputOptions options) : this(new Win32ScreenInputProbe(), new Win32ScreenInputInjector(), options) { }
    public SendInputScreenBackend(IScreenInputProbe probe, IScreenInputInjector input, SendInputOptions? options = null)
    {
        _probe = probe; _o = options ?? new SendInputOptions();
        // a glide wraps the raw injector; with Instant speed and no cursor reader given the injector is used as it was (the person-moved-the-mouse check needs a cursor reader)
        _input = _o.MouseSpeed != MouseSpeed.Instant || _o.Cursor is not null
            ? new GlideInjector(input, _o.Cursor ?? new Win32CursorReader(), probe.VirtualScreen, _o.MouseSpeed)
            : input;
    }

    // ---- IScreenControlBackend -------------------------------------------------------------------------------------

    public Task<ScreenControlOutcome> ClickAtAsync(int x, int y, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => Task.FromResult(Guarded(ct, () => ClickPoint(x, y, approved, dryRun, "click")));

    public Task<ScreenControlOutcome> TypeTextAsync(string text, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => Task.FromResult(Guarded(ct, () => Type(text, approved, dryRun)));

    public Task<ScreenControlOutcome> ClickNamedAsync(string controlName, string? controlType, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => ClickNamedControlAsync(controlName, controlType, null, approved, dryRun, ct);

    public Task<ScreenControlOutcome> HotkeyAsync(string chord, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => HotkeyAsync(chord, approved, dryRun, ct);

    // ---- extras -----------------------------------------------------------------

    /// <summary>Preferred click: find a control by its accessible name in the window (or the foreground window), click its centre.</summary>
    public Task<ScreenControlOutcome> ClickNamedControlAsync(string name, string? controlType, nint? windowHwnd, bool approved, bool dryRun, CancellationToken ct)
        => Task.FromResult(Guarded(ct, () => ClickNamed(name, controlType, windowHwnd, approved, dryRun)));

    public Task<ScreenControlOutcome> HotkeyAsync(string chord, bool approved, bool dryRun, CancellationToken ct)
        => Task.FromResult(Guarded(ct, () => Hotkey(chord, approved, dryRun)));

    public Task<ScreenControlOutcome> MoveAsync(int x, int y, bool approved, bool dryRun, CancellationToken ct)
        => Task.FromResult(Guarded(ct, () => ClickPoint(x, y, approved, dryRun, "move")));

    // ---- implementation --------------------------------------------------------------------------------------------

    private ScreenControlOutcome Guarded(CancellationToken ct, Func<ScreenControlOutcome> work)
    {
        ct.ThrowIfCancellationRequested();
        using var _ = Win32Dpi.EnterPerMonitorV2();
        try { return work(); }
        catch (UserTookOverException ex) { return Fail("input", false, "", ex.Message); }
        catch (InvalidOperationException ex) { return Fail("input", false, "", "Input was rejected by Windows: " + ex.Message); }
        catch (System.ComponentModel.Win32Exception ex) { return Fail("input", false, "", "Windows input call failed: " + ex.Message); }
    }

    private ScreenControlOutcome ClickPoint(int x, int y, bool approved, bool dryRun, string action)
    {
        if (!approved && !dryRun) return Fail(action, dryRun, "", "Not explicitly approved: the backend does not act without approval.");
        var desk = DesktopRefusal(); if (desk is not null) return Fail(action, dryRun, "", desk);
        if (!ScreenGeometry.TryToAbsolute(x, y, _probe.VirtualScreen(), out var ax, out var ay))
            return Fail(action, dryRun, "", $"Point ({x}, {y}) is outside the screen; nothing was clicked.");
        var win = _probe.WindowAt(x, y);
        if (win is null) return Fail(action, dryRun, "", $"No window found at ({x}, {y}); nothing was clicked.");
        var why = TargetRefusal(win); if (why is not null) return Fail(action, dryRun, win.Title, why);
        if (dryRun) return Ok(action, true, win.Title, $"Dry-run: would {action} at ({x}, {y}) in '{win.Title}'.");
        _input.MoveTo(ax, ay);
        if (_o.SettleAfterMove > TimeSpan.Zero) Thread.Sleep(_o.SettleAfterMove);
        if (action == "click")
        {
            // Re-check what is really under the pointer right before pressing (a window may have moved in front meanwhile).
            var again = _probe.WindowAt(x, y);
            if (again is null || again.Hwnd != win.Hwnd) return Fail(action, false, win.Title, $"The window under the pointer changed before the click ({win.Process} -> {again?.Process ?? "none"}); nothing was clicked.");
            _input.LeftClick();
        }
        return Ok(action, false, win.Title, action == "click" ? $"Clicked ({x}, {y}) in '{win.Title}'." : $"Moved the pointer to ({x}, {y}).");
    }

    private ScreenControlOutcome ClickNamed(string name, string? controlType, nint? windowHwnd, bool approved, bool dryRun)
    {
        const string action = "click";
        if (string.IsNullOrWhiteSpace(name)) return Fail(action, dryRun, "", "No control name given.");
        if (!approved && !dryRun) return Fail(action, dryRun, "", "Not explicitly approved: the backend does not act without approval.");
        var desk = DesktopRefusal(); if (desk is not null) return Fail(action, dryRun, "", desk);
        var root = windowHwnd ?? _probe.Foreground()?.Hwnd ?? 0;
        if (root == 0) return Fail(action, dryRun, "", "There is no window to look in.");
        var ctl = _probe.FindNamed(root, name, controlType);
        if (ctl is null) return Fail(action, dryRun, "", $"No control named '{name}' was found in that window.");
        if (ctl.IsOffscreen || ctl.W <= 0 || ctl.H <= 0) return Fail(action, dryRun, "", $"The control '{name}' is not visible.");
        if (!ctl.IsEnabled) return Fail(action, dryRun, "", $"The control '{name}' is disabled.");
        return ClickPoint(ctl.CenterX, ctl.CenterY, approved, dryRun, action);
    }

    private ScreenControlOutcome Type(string text, bool approved, bool dryRun)
    {
        const string action = "type";
        if (text is null) return Fail(action, dryRun, "", "Nothing to type.");
        if (!approved && !dryRun) return Fail(action, dryRun, "", "Not explicitly approved: the backend does not act without approval.");
        if (text.Length > _o.MaxTypedChars)
            return Fail(action, dryRun, "", $"The text is too long to type in one go ({text.Length} characters; the limit is {_o.MaxTypedChars}). Nothing was typed. Put it in a document instead.");
        var desk = DesktopRefusal(); if (desk is not null) return Fail(action, dryRun, "", desk);
        var fg = _probe.Foreground();
        if (fg is null) return Fail(action, dryRun, "", "No window has the keyboard focus; nothing was typed.");
        var why = TargetRefusal(fg); if (why is not null) return Fail(action, dryRun, fg.Title, why);
        var focus = FocusRefusal(fg); if (focus is not null) return Fail(action, dryRun, fg.Title, focus);
        if (dryRun) return Ok(action, true, fg.Title, $"Dry-run: would type {text.Length} chars into '{fg.Title}'.");
        if (text.Length > 0) _input.TypeText(text);
        return Ok(action, false, fg.Title, $"Typed {text.Length} chars into '{fg.Title}'.");
    }

    private ScreenControlOutcome Hotkey(string chord, bool approved, bool dryRun)
    {
        const string action = "hotkey";
        if (!approved && !dryRun) return Fail(action, dryRun, "", "Not explicitly approved: the backend does not act without approval.");
        if (!HotkeyParser.TryParse(chord, out var keys, out var err)) return Fail(action, dryRun, "", "Hotkey refused: " + err);
        var desk = DesktopRefusal(); if (desk is not null) return Fail(action, dryRun, "", desk);
        var fg = _probe.Foreground();
        if (fg is null) return Fail(action, dryRun, "", "No window has the keyboard focus; no key was sent.");
        var why = TargetRefusal(fg); if (why is not null) return Fail(action, dryRun, fg.Title, why);
        var focus = FocusRefusal(fg); if (focus is not null) return Fail(action, dryRun, fg.Title, focus);
        if (dryRun) return Ok(action, true, fg.Title, $"Dry-run: would press {chord} in '{fg.Title}'.");
        _input.KeyChord(keys);
        return Ok(action, false, fg.Title, $"Pressed {chord} in '{fg.Title}'.");
    }

    private string? DesktopRefusal()
    {
        if (!_o.RequireInteractiveDesktop) return null;
        var (name, openable) = _probe.InputDesktop();
        if (!openable) return "The input desktop is not accessible (screen locked, secure desktop, or no session access); no input was sent.";
        if (!string.Equals(name, "Default", StringComparison.OrdinalIgnoreCase)) return $"The input desktop is '{name}', not the user's desktop; no input was sent.";
        return null;
    }

    private string? TargetRefusal(ScreenTarget t)
    {
        var s = SendInputSafety.SensitiveReason(t.Title, t.Process);
        if (s is not null) return $"Refused: {s}.";
        return _o.TargetPolicy?.Invoke(t) is { } p ? "Refused: " + p : null;
    }

    private string? FocusRefusal(ScreenTarget fg)
    {
        var f = _probe.Focused();
        if (f is null) return "Cannot tell which control has the focus; refusing to type blind.";
        if (f.IsPassword) return "Refused: the focused control is a password field.";
        if (f.RootHwnd != 0 && f.RootHwnd != fg.Hwnd) return "Refused: the focused control is not in the foreground window.";
        return null;
    }

    private static ScreenControlOutcome Ok(string action, bool dry, string title, string detail) => new(true, action, dry, title, detail, DateTimeOffset.UtcNow);
    private static ScreenControlOutcome Fail(string action, bool dry, string title, string detail) => new(false, action, dry, title, detail, DateTimeOffset.UtcNow);
}
