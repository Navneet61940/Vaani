// Port of legacy screen.click / screen.type
//   the earlier prototype's IpcDispatcher.cs lines 682-693 (screen.click) and 695-705 (screen.type)
// Legacy forwarded x/y/text + approved/dryRun/pin to GuardedScreenController (VAANI.Windows). Same here, but typed
// (no JSON), with the PermissionManager + NonDestructiveGuard gate applied in front of the controller and the
// controller behind an interface so tests never move the real mouse.
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Windows;

namespace VAANI.App.Work;

public enum ScreenActionKind { Click, Type, ClickNamed, Hotkey }

public sealed record ScreenActionRequest(
    ScreenActionKind Kind,
    int X = 0,
    int Y = 0,
    string? Text = null,
    bool ExplicitUserApproved = false,
    bool DryRun = false,
    string? Pin = null,
    string? ControlName = null,
    string? ControlType = null,
    string? Chord = null);

public sealed record ScreenActionResult(
    bool Succeeded,
    ScreenActionKind Kind,
    GuardedRefusalKind Refusal,
    bool DryRun,
    string ActiveWindowTitle,
    string Detail,
    DateTimeOffset AtUtc);

/// <summary>Boundary over the OS input layer (GuardedScreenController in production, a fake in tests).</summary>
public interface IScreenControlBackend
{
    Task<ScreenControlOutcome> ClickAtAsync(int x, int y, bool approved, bool dryRun, string? pin, CancellationToken ct);
    Task<ScreenControlOutcome> TypeTextAsync(string text, bool approved, bool dryRun, string? pin, CancellationToken ct);

    /// <summary>Click a control by its accessible name ("Save") in the foreground window. A backend that cannot do it says so (never a silent success).</summary>
    Task<ScreenControlOutcome> ClickNamedAsync(string controlName, string? controlType, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => Task.FromResult(new ScreenControlOutcome(false, "click", dryRun, "", "This screen backend cannot click a control by its name.", DateTimeOffset.UtcNow));

    /// <summary>Press a key chord such as "ctrl+s". A backend that cannot do it says so.</summary>
    Task<ScreenControlOutcome> HotkeyAsync(string chord, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => Task.FromResult(new ScreenControlOutcome(false, "hotkey", dryRun, "", "This screen backend cannot press hotkeys.", DateTimeOffset.UtcNow));
}

/// <summary>Production backend: the imported GuardedScreenController (does its own opt-in / sensitive-window / audit checks).</summary>
public sealed class GuardedScreenControlBackend : IScreenControlBackend
{
    private readonly GuardedScreenController _controller;
    public GuardedScreenControlBackend(GuardedScreenController controller) => _controller = controller;

    public Task<ScreenControlOutcome> ClickAtAsync(int x, int y, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => _controller.ClickAtAsync(x, y, approved, dryRun, null, ct, pin);

    public Task<ScreenControlOutcome> TypeTextAsync(string text, bool approved, bool dryRun, string? pin, CancellationToken ct)
        => _controller.TypeTextAsync(text, approved, dryRun, null, ct, pin);
}

public sealed class ScreenActionService
{
    private readonly IScreenControlBackend _backend;
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;

    public ScreenActionService(IScreenControlBackend backend, PermissionManager permissions, NonDestructiveGuard guard)
    {
        _backend = backend;
        _permissions = permissions;
        _guard = guard;
    }

    public async Task<ScreenActionResult> ExecuteAsync(ScreenActionRequest request, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Kind == ScreenActionKind.Type && request.Text is null)
            return Refused(request, GuardedRefusalKind.InvalidInput, "Nothing to type: text is missing.");
        if (request.Kind == ScreenActionKind.ClickNamed && string.IsNullOrWhiteSpace(request.ControlName))
            return Refused(request, GuardedRefusalKind.InvalidInput, "No control name was given to click.");
        if (request.Kind == ScreenActionKind.Hotkey && string.IsNullOrWhiteSpace(request.Chord))
            return Refused(request, GuardedRefusalKind.InvalidInput, "No hotkey was given.");

        var description = request.Kind switch
        {
            ScreenActionKind.Click => $"Click at ({request.X}, {request.Y})",
            ScreenActionKind.ClickNamed => $"Click the control named '{request.ControlName}'",
            ScreenActionKind.Hotkey => $"Press the hotkey {request.Chord}",
            _ => $"Type {request.Text!.Length} chars"
        };
        var payload = request.Kind switch
        {
            ScreenActionKind.Type => new[] { request.Text },
            ScreenActionKind.ClickNamed => new[] { request.ControlName },
            ScreenActionKind.Hotkey => new[] { request.Chord },
            _ => Array.Empty<string?>()
        };

        var gate = GuardedWorkGate.Check(_permissions, _guard, "screen-service", description,
            PermissionTier.Level4Sensitive, payload, request.ExplicitUserApproved, request.Pin);
        if (gate.Kind != GuardedRefusalKind.None)
            return Refused(request, gate.Kind, gate.Reason);

        ScreenControlOutcome outcome;
        try
        {
            outcome = request.Kind switch
            {
                ScreenActionKind.Click => await _backend.ClickAtAsync(request.X, request.Y, request.ExplicitUserApproved, request.DryRun, request.Pin, ct).ConfigureAwait(false),
                ScreenActionKind.ClickNamed => await _backend.ClickNamedAsync(request.ControlName!, request.ControlType, request.ExplicitUserApproved, request.DryRun, request.Pin, ct).ConfigureAwait(false),
                ScreenActionKind.Hotkey => await _backend.HotkeyAsync(request.Chord!, request.ExplicitUserApproved, request.DryRun, request.Pin, ct).ConfigureAwait(false),
                _ => await _backend.TypeTextAsync(request.Text!, request.ExplicitUserApproved, request.DryRun, request.Pin, ct).ConfigureAwait(false)
            };
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex)
        {
            return Refused(request, GuardedRefusalKind.BackendFailed, $"Screen backend failed: {ex.Message}");
        }

        // The controller itself can still refuse (opt-in off, sensitive window): surface that as a typed refusal.
        return new ScreenActionResult(outcome.Succeeded, request.Kind,
            outcome.Succeeded ? GuardedRefusalKind.None : GuardedRefusalKind.PermissionDenied,
            outcome.DryRun, outcome.ActiveWindowTitle, outcome.Detail, outcome.ExecutedAtUtc);
    }

    private static ScreenActionResult Refused(ScreenActionRequest r, GuardedRefusalKind kind, string reason)
        => new(false, r.Kind, kind, r.DryRun, string.Empty, reason, DateTimeOffset.UtcNow);
}
