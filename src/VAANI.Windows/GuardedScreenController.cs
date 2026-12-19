using System.Runtime.InteropServices;
using System.Text;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Windows;

public sealed record ScreenControlOutcome(
    bool Succeeded,
    string Action,
    bool DryRun,
    string ActiveWindowTitle,
    string Detail,
    DateTimeOffset ExecutedAtUtc);

/// <summary>
/// Guarded Windows Screen Control Engine (Mouse &amp; Keyboard GUI Automation).
/// Strictly enforces:
/// - Level 4 explicit user opt-in &amp; confirmation (`explicitUserApproved`)
/// - Emergency Kill-Switch instant abort
/// - Non-Destructive Guard screening on typed text &amp; hotkeys
/// - Privacy-sensitive window exclusion (never clicks/types inside banking or password managers)
/// - Full SHA-256 AuditLogService recording on every action.
/// </summary>
public sealed class GuardedScreenController
{
    private static readonly string[] BlockedSensitiveWindows =
    [
        "1password", "bitwarden", "keepass", "lastpass", "dashlane",
        "netbanking", "hdfc", "icici", "sbi", "bank", "credential"
    ];

    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly AuditLogService _audit;
    private bool _screenControlEnabled;

    public GuardedScreenController(
        PermissionManager permissions,
        NonDestructiveGuard guard,
        AuditLogService audit)
    {
        _permissions = permissions;
        _guard = guard;
        _audit = audit;
    }

    public bool IsScreenControlEnabled => _screenControlEnabled && !_permissions.IsKillSwitchEngaged;

    public void SetScreenControlEnabled(bool enabled) => _screenControlEnabled = enabled;

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetCursorPos(int x, int y);

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint nInputs, INPUT[] pInputs, int cbSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct INPUT
    {
        public uint type;
        public InputUnion U;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MOUSEINPUT
    {
        public int dx;
        public int dy;
        public uint mouseData;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT
    {
        public ushort wVk;
        public ushort wScan;
        public uint dwFlags;
        public uint time;
        public IntPtr dwExtraInfo;
    }

    private const uint INPUT_MOUSE = 0;
    private const uint INPUT_KEYBOARD = 1;
    private const uint MOUSEEVENTF_LEFTDOWN = 0x0002;
    private const uint MOUSEEVENTF_LEFTUP = 0x0004;
    private const uint KEYEVENTF_UNICODE = 0x0004;
    private const uint KEYEVENTF_KEYUP = 0x0002;

    public async Task<ScreenControlOutcome> ClickAtAsync(
        int x,
        int y,
        bool explicitUserApproved,
        bool dryRun = false,
        string? simulatedActiveWindowTitle = null,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        var activeTitle = simulatedActiveWindowTitle ?? ReadForegroundTitle();
        var gate = await AuthorizeControlAsync("screen.click", $"Click at ({x}, {y}) on '{activeTitle}'", activeTitle, explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed)
        {
            return new ScreenControlOutcome(false, "click", dryRun, activeTitle, gate.Reason, DateTimeOffset.UtcNow);
        }

        if (!dryRun)
        {
            SetCursorPos(x, y);
            var inputs = new[]
            {
                new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTDOWN } } },
                new INPUT { type = INPUT_MOUSE, U = new InputUnion { mi = new MOUSEINPUT { dwFlags = MOUSEEVENTF_LEFTUP } } }
            };
            SendInput((uint)inputs.Length, inputs, Marshal.SizeOf<INPUT>());
        }

        await _audit.RecordAsync("screen-controller", "screen.click", PermissionTier.Level4Sensitive,
            dryRun ? "DryRunAuthorized" : "Completed", $"Click ({x},{y}) on '{activeTitle}'.", ct).ConfigureAwait(false);

        return new ScreenControlOutcome(true, "click", dryRun, activeTitle,
            dryRun ? $"Dry-run authorized click at ({x}, {y})." : $"Executed click at ({x}, {y}).", DateTimeOffset.UtcNow);
    }

    public async Task<ScreenControlOutcome> TypeTextAsync(
        string text,
        bool explicitUserApproved,
        bool dryRun = false,
        string? simulatedActiveWindowTitle = null,
        CancellationToken ct = default,
        string? secondaryPin = null)
    {
        var activeTitle = simulatedActiveWindowTitle ?? ReadForegroundTitle();

        // Screen typed text against Non-Destructive Guard so VAANI can never type destructive shell commands
        var ndg = _guard.EvaluateInput(text ?? string.Empty);
        if (ndg.IsBlocked)
        {
            await _audit.RecordAsync("screen-controller", "screen.type", PermissionTier.Level4Sensitive, "Blocked", ndg.Reason, ct).ConfigureAwait(false);
            return new ScreenControlOutcome(false, "type", dryRun, activeTitle, ndg.Reason, DateTimeOffset.UtcNow);
        }

        var gate = await AuthorizeControlAsync("screen.type", $"Type {text?.Length ?? 0} chars into '{activeTitle}'", activeTitle, explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
        if (!gate.Allowed)
        {
            return new ScreenControlOutcome(false, "type", dryRun, activeTitle, gate.Reason, DateTimeOffset.UtcNow);
        }

        if (!dryRun && !string.IsNullOrEmpty(text))
        {
            var inputs = new List<INPUT>(text.Length * 2);
            foreach (var ch in text)
            {
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE } } });
                inputs.Add(new INPUT { type = INPUT_KEYBOARD, U = new InputUnion { ki = new KEYBDINPUT { wScan = ch, dwFlags = KEYEVENTF_UNICODE | KEYEVENTF_KEYUP } } });
            }
            SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
        }

        await _audit.RecordAsync("screen-controller", "screen.type", PermissionTier.Level4Sensitive,
            dryRun ? "DryRunAuthorized" : "Completed", $"Typed {text?.Length ?? 0} chars into '{activeTitle}'.", ct).ConfigureAwait(false);

        return new ScreenControlOutcome(true, "type", dryRun, activeTitle,
            dryRun ? $"Dry-run authorized typing {text?.Length ?? 0} chars." : $"Typed {text?.Length ?? 0} chars.", DateTimeOffset.UtcNow);
    }

    private async Task<(bool Allowed, string Reason)> AuthorizeControlAsync(
        string actionName,
        string description,
        string activeTitle,
        bool explicitUserApproved,
        string? secondaryPin,
        CancellationToken ct)
    {
        if (!_screenControlEnabled)
        {
            const string msg = "Screen Control is disabled (opt-in required).";
            await _audit.RecordAsync("screen-controller", actionName, PermissionTier.Level4Sensitive, "Blocked", msg, ct).ConfigureAwait(false);
            return (false, msg);
        }

        if (BlockedSensitiveWindows.Any(w => activeTitle.Contains(w, StringComparison.OrdinalIgnoreCase)))
        {
            var msg = $"Blocked screen control on privacy-sensitive window '{activeTitle}'.";
            await _audit.RecordAsync("screen-controller", actionName, PermissionTier.Level4Sensitive, "Blocked", msg, ct).ConfigureAwait(false);
            return (false, msg);
        }

        var decision = _permissions.Authorize("screen-controller", description, PermissionTier.Level4Sensitive,
            explicitUserConfirmed: explicitUserApproved, isVoiceInput: false, asrConfidence: null, secondaryPin: secondaryPin);
        if (!decision.Allowed)
        {
            await _audit.RecordAsync("screen-controller", actionName, PermissionTier.Level4Sensitive, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return (false, decision.Reason);
        }

        return (true, "Authorized");
    }

    private static string ReadForegroundTitle()
    {
        var hwnd = GetForegroundWindow();
        if (hwnd == IntPtr.Zero) return "(Desktop)";
        var sb = new StringBuilder(512);
        var len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len).Trim() : "(Desktop)";
    }
}
