// Ported from legacy IpcDispatcher.cs "security.audit" (lines 317-321): limit default 25, snapshot of the
// hash-chained audit log (VAANI.Security.AuditLogService). VOE (VAANI.Core.Voe) read-back is added to verify the
// audit store file exists and is readable (new; legacy had no such check).
// Improved: typed errors, limit validated (legacy passed anything to the log, which clamped to >= 1),
// tampering is reported as a flag AND the call still returns the entries so the owner can see what is there.
using VAANI.Core.Voe;
using VAANI.Security;
using Microsoft.Data.Sqlite;

namespace VAANI.App.Core;

public sealed record SecurityAuditReport(AuditSnapshot Snapshot, bool TamperDetected);

public sealed class SecurityAuditService
{
    public const int DefaultLimit = 25;
    public const int MaxLimit = 1000;

    private readonly AuditLogService _audit;
    private readonly IVoeVerifier? _voe;

    public SecurityAuditService(AuditLogService audit, IVoeVerifier? voe = null)
    {
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _voe = voe;
    }

    public async Task<A1aOutcome<SecurityAuditReport>> GetAuditAsync(int? limit = null, CancellationToken ct = default)
    {
        var n = limit ?? DefaultLimit;
        if (n < 1 || n > MaxLimit)
            return A1aOutcome<SecurityAuditReport>.Fail(A1aErrorCode.InvalidArgument, $"Audit limit must be 1..{MaxLimit}, got {n}.");
        try
        {
            var snap = await _audit.GetSnapshotAsync(n, ct).ConfigureAwait(false);
            return A1aOutcome<SecurityAuditReport>.Success(new SecurityAuditReport(snap, !snap.ChainIntact));
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<SecurityAuditReport>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            return A1aOutcome<SecurityAuditReport>.Fail(A1aErrorCode.StorageFailed, $"Audit log unreadable: {ex.Message}");
        }
    }

    /// <summary>Independent VOE read-back that the audit store file exists and can be read.</summary>
    public async Task<A1aOutcome<VoeVerificationResult>> VerifyAuditStoreAsync(string databasePath, CancellationToken ct = default)
    {
        if (_voe is null)
            return A1aOutcome<VoeVerificationResult>.Fail(A1aErrorCode.InvalidArgument, "No VOE verifier configured.");
        if (string.IsNullOrWhiteSpace(databasePath))
            return A1aOutcome<VoeVerificationResult>.Fail(A1aErrorCode.InvalidArgument, "Database path is empty.");
        try
        {
            var r = await _voe.VerifyFileReadBackAsync(databasePath, null, ct).ConfigureAwait(false);
            return r.Verified
                ? A1aOutcome<VoeVerificationResult>.Success(r)
                : A1aOutcome<VoeVerificationResult>.Fail(A1aErrorCode.DataInvalid, r.Evidence);
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<VoeVerificationResult>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return A1aOutcome<VoeVerificationResult>.Fail(A1aErrorCode.StorageFailed, $"Audit store not readable: {ex.Message}");
        }
    }
}
