// Ported from legacy IpcDispatcher.cs "settings.update" (lines 346-356) and settings load in HandleInitAsync (1493).
// Behaviour kept: blank key rejected, null value stored as "", key trimmed, full settings returned after save.
// Improved: typed errors, key/value size limits, storage failures typed. Values are never logged (may be secrets).
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.App.Core;

public sealed class SettingsService
{
    public const int MaxKeyLength = 200;
    public const int MaxValueLength = 65536;

    private readonly SettingsRepository _repo;

    public SettingsService(SettingsRepository repo) => _repo = repo ?? throw new ArgumentNullException(nameof(repo));

    public async Task<A1aOutcome<IReadOnlyDictionary<string, string>>> GetAllAsync(CancellationToken ct = default)
    {
        try
        {
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Success(await _repo.GetAllAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.StorageFailed, $"Settings read failed: {ex.Message}");
        }
    }

    /// <summary>Saves one setting and returns the full settings map after the save.</summary>
    public async Task<A1aOutcome<IReadOnlyDictionary<string, string>>> UpdateAsync(string? key, string? value, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(key))
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.InvalidArgument, "Setting key is empty.");
        var k = key.Trim();
        if (k.Length > MaxKeyLength)
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.InvalidArgument, $"Setting key longer than {MaxKeyLength} characters.");
        if (k.Any(char.IsControl))
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.InvalidArgument, "Setting key contains control characters.");
        var v = value ?? string.Empty;
        if (v.Length > MaxValueLength)
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.InvalidArgument, $"Setting value longer than {MaxValueLength} characters.");
        try
        {
            await _repo.SetAsync(k, v, ct).ConfigureAwait(false);
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Success(await _repo.GetAllAsync(ct).ConfigureAwait(false));
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is SqliteException or IOException or InvalidOperationException)
        {
            return A1aOutcome<IReadOnlyDictionary<string, string>>.Fail(A1aErrorCode.StorageFailed, $"Saving setting '{k}' failed: {ex.Message}");
        }
    }
}
