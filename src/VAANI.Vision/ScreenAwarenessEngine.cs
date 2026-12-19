using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.Vision;

/// <summary>
/// Permitted Windows Screen Awareness Engine: inspects active foreground window title,
/// process name, bounds, and child control text via native Win32 APIs, and screens all
/// captured text through VAANI's Prompt-Injection Guard before passing to any LLM.
/// </summary>
public sealed class ScreenAwarenessEngine : IScreenAwarenessEngine
{
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;

    public ScreenAwarenessEngine(PermissionManager permissions, NonDestructiveGuard guard)
    {
        _permissions = permissions;
        _guard = guard;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetWindowRect(IntPtr hWnd, out Rect lpRect);

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }

    public Task<ScreenCaptureResult> CapturePermittedAsync(ScreenCaptureScope scope, CancellationToken ct = default)
    {
        var decision = _permissions.Authorize("vision-agent", $"Screen capture ({scope})", PermissionTier.Level1Read);
        if (!decision.Allowed)
        {
            return Task.FromResult(new ScreenCaptureResult(
                Permitted: false,
                Scope: scope,
                ActiveWindowTitle: null,
                ExtractedText: decision.Reason,
                CapturedAtUtc: DateTimeOffset.UtcNow));
        }

        var hwnd = GetForegroundWindow();
        var title = ReadWindowText(hwnd);
        var procName = "unknown";
        if (hwnd != IntPtr.Zero)
        {
            GetWindowThreadProcessId(hwnd, out var pid);
            if (pid > 0)
            {
                try
                {
                    using var proc = Process.GetProcessById((int)pid);
                    procName = $"{proc.ProcessName} (PID {pid})";
                }
                catch { }
            }
        }

        var boundsInfo = string.Empty;
        if (hwnd != IntPtr.Zero && GetWindowRect(hwnd, out var r))
        {
            boundsInfo = $"{Math.Max(0, r.Right - r.Left)}x{Math.Max(0, r.Bottom - r.Top)}";
        }

        var childTexts = new List<string>();
        if (hwnd != IntPtr.Zero)
        {
            EnumChildWindows(hwnd, (child, _) =>
            {
                var t = ReadWindowText(child);
                if (!string.IsNullOrWhiteSpace(t) && childTexts.Count < 40)
                {
                    childTexts.Add(t);
                }
                return childTexts.Count < 40;
            }, IntPtr.Zero);
        }

        var combined = new StringBuilder();
        combined.AppendLine($"Active Window: {title}");
        combined.AppendLine($"Process: {procName} | Bounds: {boundsInfo}");
        if (childTexts.Count > 0)
        {
            combined.AppendLine("Visible UI Controls:");
            foreach (var ctText in childTexts.Distinct().Take(25))
            {
                combined.AppendLine($"- {ctText}");
            }
        }

        var rawText = combined.ToString().Trim();

        // Screen captured text as untrusted external data against prompt injection
        var inj = _guard.EvaluateUntrustedExternalText(rawText);
        var safeText = inj.IsBlocked
            ? $"[PROMPT-INJECTION SANITIZED: {inj.Reason}]\nActive Window: {title} ({procName})"
            : rawText;

        return Task.FromResult(new ScreenCaptureResult(
            Permitted: true,
            Scope: scope,
            ActiveWindowTitle: string.IsNullOrWhiteSpace(title) ? "(Desktop / No Active Window)" : title,
            ExtractedText: safeText,
            CapturedAtUtc: DateTimeOffset.UtcNow));
    }

    private static string ReadWindowText(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return string.Empty;
        var sb = new StringBuilder(512);
        var len = GetWindowText(hwnd, sb, sb.Capacity);
        return len > 0 ? sb.ToString(0, len).Trim() : string.Empty;
    }
}
