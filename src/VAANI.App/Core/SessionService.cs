// Ported from legacy IpcDispatcher.cs "app.init" (lines 183-185) + HandleInitAsync (1485-1522) and the
// active-conversation tracking (_activeConversationId, 1488; chat.clear 191-195).
// Scope: the core-app parts of the hydrate payload (conversation, messages, settings, telemetry, audit, window state,
// database path). Focus tasks / memory / providers come from the A1b services; the shell composes them.
// Improved: a failing telemetry / audit / window section degrades that section (listed in DegradedSections)
// instead of failing the whole startup; conversation or settings failure is a typed hard error.
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.App.Core;

public sealed record AppSessionSnapshot(
    string ConversationId,
    string DatabasePath,
    IReadOnlyList<ChatMessage> Messages,
    IReadOnlyDictionary<string, string> Settings,
    SystemTelemetrySnapshot? Telemetry,
    AuditSnapshot? Audit,
    WindowStateDto? WindowState,
    IReadOnlyList<string> DegradedSections);

public sealed class SessionService
{
    public const int MessageHistoryLimit = 100;

    private readonly ConversationRepository _conversations;
    private readonly VaaniDatabase _db;
    private readonly SettingsService _settings;
    private readonly SystemSnapshotService _system;
    private readonly SecurityAuditService _audit;
    private readonly WindowService _window;

    public string? ActiveConversationId { get; private set; }

    public SessionService(
        ConversationRepository conversations,
        VaaniDatabase db,
        SettingsService settings,
        SystemSnapshotService system,
        SecurityAuditService audit,
        WindowService window)
    {
        _conversations = conversations ?? throw new ArgumentNullException(nameof(conversations));
        _db = db ?? throw new ArgumentNullException(nameof(db));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _system = system ?? throw new ArgumentNullException(nameof(system));
        _audit = audit ?? throw new ArgumentNullException(nameof(audit));
        _window = window ?? throw new ArgumentNullException(nameof(window));
    }

    public async Task<A1aOutcome<AppSessionSnapshot>> InitAsync(CancellationToken ct = default)
    {
        Conversation conv;
        IReadOnlyList<ChatMessage> messages;
        try
        {
            conv = await _conversations.GetOrCreateActiveAsync(ct).ConfigureAwait(false);
            messages = await _conversations.GetMessagesAsync(conv.Id, MessageHistoryLimit, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<AppSessionSnapshot>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            return A1aOutcome<AppSessionSnapshot>.Fail(A1aErrorCode.StorageFailed, $"Conversation store unavailable: {ex.Message}");
        }
        ActiveConversationId = conv.Id;

        var settings = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!settings.Ok)
            return A1aOutcome<AppSessionSnapshot>.Fail(settings.Error!.Code, settings.Error.Message);

        var degraded = new List<string>();
        var telemetry = await _system.RefreshAsync(ct).ConfigureAwait(false);
        if (!telemetry.Ok) degraded.Add("telemetry: " + telemetry.Error!.Message);
        var audit = await _audit.GetAuditAsync(SecurityAuditService.DefaultLimit, ct).ConfigureAwait(false);
        if (!audit.Ok) degraded.Add("audit: " + audit.Error!.Message);
        var window = _window.GetState();
        if (!window.Ok) degraded.Add("window: " + window.Error!.Message);

        return A1aOutcome<AppSessionSnapshot>.Success(new AppSessionSnapshot(
            conv.Id, _db.DatabasePath, messages, settings.Value!,
            telemetry.Ok ? telemetry.Value : null,
            audit.Ok ? audit.Value!.Snapshot : null,
            window.Ok ? window.Value : null,
            degraded));
    }

    /// <summary>Legacy "chat.clear": start a fresh conversation and make it active.</summary>
    public async Task<A1aOutcome<string>> StartFreshConversationAsync(CancellationToken ct = default)
    {
        try
        {
            var fresh = await _conversations.CreateConversationAsync("Session " + DateTime.Now.ToString("HH:mm"), ct).ConfigureAwait(false);
            ActiveConversationId = fresh.Id;
            return A1aOutcome<string>.Success(fresh.Id);
        }
        catch (OperationCanceledException)
        {
            return A1aOutcome<string>.Fail(A1aErrorCode.Cancelled, "Cancelled.");
        }
        catch (Exception ex) when (ex is Microsoft.Data.Sqlite.SqliteException or IOException or InvalidOperationException)
        {
            return A1aOutcome<string>.Fail(A1aErrorCode.StorageFailed, $"Could not start a new conversation: {ex.Message}");
        }
    }
}
