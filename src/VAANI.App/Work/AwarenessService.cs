// Ported from legacy the earlier prototype's IpcDispatcher.cs
//   awareness.toggle lines 447-455 (SetOptIn + status)
//   awareness.pause  lines 457-464 (Pause / Resume + status)
// over VAANI.Vision.ContinuousAwarenessService (opt-in, pause, kill switch, privacy exclusions).
// Typed results replace the awareness.status / toast JSON events.
// Behaviour changes vs legacy: turning awareness ON (active screen capture) is authorised through
// PermissionManager at Level2 (so the Kill-Switch blocks it; legacy had no check besides the library's
// poll-time kill-switch test). Turning OFF and pausing are always allowed (safe direction). Pause/resume
// while opted out is reported as NotOptedIn instead of silently flipping a hidden flag.
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Vision;

namespace VAANI.App.Work;

public enum AwarenessOutcome
{
    Applied,
    Denied,
    NotOptedIn
}

public sealed record AwarenessCommandResult(
    AwarenessOutcome Outcome,
    ContinuousAwarenessStatus Status,
    string Detail)
{
    public bool Succeeded => Outcome == AwarenessOutcome.Applied;
}

public sealed class AwarenessService
{
    private readonly ContinuousAwarenessService _awareness;
    private readonly PermissionManager _permissions;

    public AwarenessService(ContinuousAwarenessService awareness, PermissionManager permissions)
    {
        _awareness = awareness;
        _permissions = permissions;
    }

    public ContinuousAwarenessStatus GetStatus() => _awareness.GetStatus();

    public AwarenessCommandResult SetEnabled(bool enabled)
    {
        if (enabled)
        {
            var d = _permissions.Authorize("awareness-service",
                "enable continuous work awareness (active screen capture)", PermissionTier.Level2Assist);
            if (!d.Allowed)
            {
                return new AwarenessCommandResult(AwarenessOutcome.Denied, _awareness.GetStatus(), d.Reason);
            }
        }

        _awareness.SetOptIn(enabled);
        return new AwarenessCommandResult(AwarenessOutcome.Applied, _awareness.GetStatus(),
            enabled ? "Continuous Work Awareness enabled (active-capture indicator ON)."
                    : "Continuous Work Awareness disabled.");
    }

    public AwarenessCommandResult SetPaused(bool paused)
    {
        if (!_awareness.GetStatus().IsOptedIn)
        {
            return new AwarenessCommandResult(AwarenessOutcome.NotOptedIn, _awareness.GetStatus(),
                "Continuous awareness is not enabled; nothing to pause or resume.");
        }

        if (!paused)
        {
            // Resuming capture is the same privacy act as enabling it: kill switch applies.
            var d = _permissions.Authorize("awareness-service",
                "resume continuous work awareness (active screen capture)", PermissionTier.Level2Assist);
            if (!d.Allowed)
            {
                return new AwarenessCommandResult(AwarenessOutcome.Denied, _awareness.GetStatus(), d.Reason);
            }
            _awareness.Resume();
        }
        else
        {
            _awareness.Pause();
        }

        return new AwarenessCommandResult(AwarenessOutcome.Applied, _awareness.GetStatus(),
            paused ? "Continuous awareness paused." : "Continuous awareness resumed.");
    }
}
