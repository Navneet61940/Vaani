// Ported from legacy IpcDispatcher.cs "window.action" (lines 340-344) and the window-state part of
// HandleInitAsync (line 1497); action names from legacy MainWindow.xaml.cs ApplyWindowAction (172-192).
// Behaviour kept: the returned state always carries the live kill-switch flag.
// Improved: unknown actions give a typed error (legacy silently ignored them); controller exceptions are typed.
using VAANI.Security;

namespace VAANI.App.Core;

public static class WindowActions
{
    public const string Fullscreen = "fullscreen";
    public const string AlwaysOnTop = "alwaysOnTop";
    public const string MinimizeToTray = "minimizeToTray";
    public const string Normal = "normal";
    public const string HardRefresh = "hardRefresh";

    public static readonly IReadOnlyList<string> All =
        new[] { Fullscreen, AlwaysOnTop, MinimizeToTray, Normal, HardRefresh };
}

public sealed class WindowService
{
    private readonly INativeWindowController _controller;
    private readonly PermissionManager _permissions;

    public WindowService(INativeWindowController controller, PermissionManager permissions)
    {
        _controller = controller ?? throw new ArgumentNullException(nameof(controller));
        _permissions = permissions ?? throw new ArgumentNullException(nameof(permissions));
    }

    public A1aOutcome<WindowStateDto> GetState()
    {
        try
        {
            return A1aOutcome<WindowStateDto>.Success(
                _controller.GetWindowState() with { KillSwitchEngaged = _permissions.IsKillSwitchEngaged });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return A1aOutcome<WindowStateDto>.Fail(A1aErrorCode.WindowControllerFailed, $"Window state unavailable: {ex.Message}");
        }
    }

    public A1aOutcome<WindowStateDto> Apply(string? action)
    {
        if (string.IsNullOrWhiteSpace(action))
            return A1aOutcome<WindowStateDto>.Fail(A1aErrorCode.InvalidArgument, "Window action is empty.");
        var name = WindowActions.All.FirstOrDefault(a => string.Equals(a, action.Trim(), StringComparison.Ordinal));
        if (name is null)
            return A1aOutcome<WindowStateDto>.Fail(A1aErrorCode.UnknownWindowAction,
                $"Unknown window action '{action}'. Known: {string.Join(", ", WindowActions.All)}.");
        try
        {
            return A1aOutcome<WindowStateDto>.Success(
                _controller.ApplyWindowAction(name) with { KillSwitchEngaged = _permissions.IsKillSwitchEngaged });
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return A1aOutcome<WindowStateDto>.Fail(A1aErrorCode.WindowControllerFailed, $"Window action '{name}' failed: {ex.Message}");
        }
    }
}
