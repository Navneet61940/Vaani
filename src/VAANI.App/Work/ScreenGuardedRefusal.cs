// Shared typed refusal + gate for the A2b services (screen / docs / sandbox).
// Ported behaviour: every Level 3/4 action is screened by VAANI.Security NonDestructiveGuard and authorized by
// PermissionManager, exactly as the legacy IpcDispatcher path did through its libraries
// (legacy the earlier prototype's IpcDispatcher.cs lines 682-707, 707-774, 1053-1084).
// No keyword intent routing: the guard only screens ALREADY-DECIDED action payloads (text to type, path, tool args).
using VAANI.Core.Models;
using VAANI.Security;

namespace VAANI.App.Work;

/// <summary>Closed set of reasons a guarded action is refused (or failed) without throwing.</summary>
public enum GuardedRefusalKind
{
    None = 0,
    PermissionDenied,
    DestructiveRequest,
    PathTraversal,
    InvalidInput,
    NotConfigured,
    BackendFailed
}

internal static class GuardedWorkGate
{
    /// <summary>
    /// 1) Non-Destructive Guard over every payload string (English / Hindi / Hinglish rules live in the guard),
    /// 2) PermissionManager.Authorize at the given tier. Returns (None, "") when allowed.
    /// </summary>
    public static (GuardedRefusalKind Kind, string Reason) Check(
        PermissionManager permissions,
        NonDestructiveGuard guard,
        string actor,
        string description,
        PermissionTier tier,
        IEnumerable<string?> payloadTexts,
        bool explicitUserApproved,
        string? pin)
    {
        foreach (var text in payloadTexts)
        {
            var ev = guard.EvaluateInput(text);
            if (ev.IsBlocked)
            {
                return (GuardedRefusalKind.DestructiveRequest, $"[{ev.RuleId}] {ev.Reason}");
            }
        }

        var decision = permissions.Authorize(actor, description, tier,
            explicitUserConfirmed: explicitUserApproved, isVoiceInput: false, asrConfidence: null, secondaryPin: pin);
        if (!decision.Allowed)
        {
            // The manager folds its own guard hit into Allowed=false; keep that distinguishable.
            var kind = decision.Reason.StartsWith("[NDG-", StringComparison.Ordinal)
                ? GuardedRefusalKind.DestructiveRequest
                : GuardedRefusalKind.PermissionDenied;
            return (kind, decision.Reason);
        }

        return (GuardedRefusalKind.None, string.Empty);
    }

    /// <summary>True when <paramref name="candidate"/> resolves strictly inside <paramref name="root"/>.</summary>
    public static bool IsInside(string root, string candidate)
    {
        var rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(candidate);
        if (!full.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) return false;
        // Wave 7 (EXB-05): the string check alone is fooled by a junction / symlink inside the root; compare the real paths too.
        try
        {
            return SafePathPolicy.IsInside(SafePathPolicy.RealPath(rootFull.TrimEnd(Path.DirectorySeparatorChar)), SafePathPolicy.RealPath(full));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return false; // a link that cannot be resolved is not trusted
        }
    }

    public static bool HasParentSegment(string path)
        => path.Split('/', '\\').Any(seg => seg == "..");
}
