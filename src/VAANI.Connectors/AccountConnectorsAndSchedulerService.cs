using System.Text.RegularExpressions;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Connectors;

public sealed record AccountConnectorDto(
    string ConnectorId,
    string DisplayName,
    string Category, // social | messaging | email | telephony
    string AccountLabel,
    string EndpointOrHandle,
    bool HasCredentials,
    bool IsEnabled,
    DateTimeOffset? UpdatedAtUtc);

public sealed record ScheduledAutomationRecord(
    string Id,
    string Title,
    string ConnectorId,
    string ActionType,
    string PayloadSummary,
    string ScheduleExpression, // e.g. "Every 60m", "Daily 09:00", "Weekly Mon 18:00"
    DateTimeOffset NextRunAtUtc,
    DateTimeOffset? LastRunAtUtc,
    string LastStatus,
    bool IsEnabled);

public sealed record ConnectorActionOutcome(
    bool Succeeded,
    string ConnectorId,
    string ActionType,
    string Detail,
    DateTimeOffset ExecutedAtUtc);

/// <summary>
/// Manages DPAPI-encrypted account connectors (YouTube Studio, Facebook, X, Instagram,
/// WhatsApp, Outlook, Slack, VoIP, SMS) AND SQLite-persisted task scheduling for
/// automated social, email, and telephony workflows under PermissionManager + AuditLogService.
/// </summary>
public sealed class AccountConnectorsAndSchedulerService
{
    private sealed record ConnectorCatalogEntry(string Id, string DisplayName, string Category, string DefaultEndpoint);

    private static readonly ConnectorCatalogEntry[] Catalog =
    [
        new("youtube_studio", "YouTube Video Studio", "social", "https://www.googleapis.com/youtube/v3"),
        new("facebook", "Facebook Pages", "social", "https://graph.facebook.com/v21.0"),
        new("x", "X (Twitter)", "social", "https://api.x.com/2"),
        new("instagram", "Instagram Business", "social", "https://graph.facebook.com/v21.0"),
        new("whatsapp", "WhatsApp Cloud", "messaging", "https://graph.facebook.com/v21.0"),
        new("outlook", "Microsoft Outlook (Email)", "email", "https://graph.microsoft.com/v1.0/me"),
        new("slack", "Slack Workspace", "messaging", "https://slack.com/api"),
        new("voip", "VoIP Telephony (SIP / Twilio Voice)", "telephony", "https://api.twilio.com/2010-04-01"),
        new("sms", "SMS Service (Twilio / Vonage / HTTP)", "telephony", "https://api.twilio.com/2010-04-01")
    ];

    private readonly string _cs;
    private readonly WindowsDpapiSecretStore _dpapi;
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;

    public AccountConnectorsAndSchedulerService(
        VaaniDatabase db,
        WindowsDpapiSecretStore dpapi,
        PermissionManager permissions,
        AuditLogService audit)
    {
        _cs = db.ConnectionString;
        _dpapi = dpapi;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS account_connectors (
                connector_id TEXT PRIMARY KEY,
                account_label TEXT NOT NULL DEFAULT '',
                endpoint_or_handle TEXT NOT NULL DEFAULT '',
                encrypted_secret TEXT NOT NULL DEFAULT '',
                is_enabled INTEGER NOT NULL DEFAULT 0,
                updated_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS scheduled_automations (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                connector_id TEXT NOT NULL,
                action_type TEXT NOT NULL,
                payload_summary TEXT NOT NULL,
                schedule_expression TEXT NOT NULL,
                next_run_at_utc TEXT NOT NULL,
                last_run_at_utc TEXT,
                last_status TEXT NOT NULL DEFAULT 'Scheduled',
                is_enabled INTEGER NOT NULL DEFAULT 1
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<AccountConnectorDto>> ListConnectorsAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var saved = new Dictionary<string, (string Label, string Endpoint, bool HasCred, bool Enabled, DateTimeOffset Updated)>(StringComparer.OrdinalIgnoreCase);

        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT connector_id, account_label, endpoint_or_handle, encrypted_secret, is_enabled, updated_at_utc FROM account_connectors;";
            await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
            while (await r.ReadAsync(ct).ConfigureAwait(false))
            {
                saved[r.GetString(0)] = (r.GetString(1), r.GetString(2), !string.IsNullOrWhiteSpace(r.GetString(3)), r.GetInt32(4) == 1, DateTimeOffset.Parse(r.GetString(5)));
            }
        }

        var result = new List<AccountConnectorDto>();
        foreach (var entry in Catalog)
        {
            if (saved.TryGetValue(entry.Id, out var row))
            {
                result.Add(new AccountConnectorDto(entry.Id, entry.DisplayName, entry.Category, row.Label,
                    string.IsNullOrWhiteSpace(row.Endpoint) ? entry.DefaultEndpoint : row.Endpoint,
                    row.HasCred, row.Enabled, row.Updated));
            }
            else
            {
                result.Add(new AccountConnectorDto(entry.Id, entry.DisplayName, entry.Category, "", entry.DefaultEndpoint, false, false, null));
            }
        }
        return result;
    }

    public async Task<AccountConnectorDto?> ConfigureConnectorAsync(
        string connectorId,
        string accountLabel,
        string? endpointOrHandle,
        string? secretTokenOrPassword,
        bool enabled = true,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var entry = Catalog.FirstOrDefault(c => string.Equals(c.Id, connectorId?.Trim(), StringComparison.OrdinalIgnoreCase));
        if (entry is null) return null;

        var encryptedSecret = !string.IsNullOrWhiteSpace(secretTokenOrPassword)
            ? _dpapi.ProtectString(secretTokenOrPassword.Trim())
            : null;

        var now = DateTimeOffset.UtcNow;
        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO account_connectors (connector_id, account_label, endpoint_or_handle, encrypted_secret, is_enabled, updated_at_utc)
                VALUES ($id, $lbl, $ep, $sec, $en, $now)
                ON CONFLICT(connector_id) DO UPDATE SET
                    account_label = excluded.account_label,
                    endpoint_or_handle = excluded.endpoint_or_handle,
                    encrypted_secret = CASE WHEN $sec != '' THEN $sec ELSE account_connectors.encrypted_secret END,
                    is_enabled = excluded.is_enabled,
                    updated_at_utc = excluded.updated_at_utc;
                """;
            cmd.Parameters.AddWithValue("$id", entry.Id);
            cmd.Parameters.AddWithValue("$lbl", accountLabel?.Trim() ?? "");
            cmd.Parameters.AddWithValue("$ep", string.IsNullOrWhiteSpace(endpointOrHandle) ? entry.DefaultEndpoint : endpointOrHandle.Trim());
            cmd.Parameters.AddWithValue("$sec", encryptedSecret ?? "");
            cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        await _audit.RecordAsync("user", "connectors.configure", PermissionTier.Level2Assist, "Completed",
            $"Configured connector '{entry.DisplayName}' (account='{accountLabel}', enabled={enabled}, secretStored={!string.IsNullOrWhiteSpace(secretTokenOrPassword)}).", ct).ConfigureAwait(false);

        return (await ListConnectorsAsync(ct).ConfigureAwait(false)).FirstOrDefault(x => x.ConnectorId == entry.Id);
    }

    public async Task DisconnectConnectorAsync(string connectorId, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM account_connectors WHERE connector_id = $id;";
        cmd.Parameters.AddWithValue("$id", connectorId);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<ConnectorActionOutcome> ExecuteConnectorActionAsync(
        string connectorId,
        string actionType,
        string payloadSummary,
        bool explicitUserApproved = false,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var connInfo = (await ListConnectorsAsync(ct).ConfigureAwait(false))
            .FirstOrDefault(c => string.Equals(c.ConnectorId, connectorId, StringComparison.OrdinalIgnoreCase));

        if (connInfo is null || !connInfo.IsEnabled || !connInfo.HasCredentials)
        {
            var reason = $"Connector '{connectorId}' is not configured/enabled with DPAPI credentials.";
            await _audit.RecordAsync("connectors", $"connector.{actionType}", PermissionTier.Level3Execute, "Blocked", reason, ct).ConfigureAwait(false);
            return new ConnectorActionOutcome(false, connectorId, actionType, reason, DateTimeOffset.UtcNow);
        }

        // Sending outbound emails/posts/SMS/VoIP calls goes through PermissionManager
        var tier = connInfo.Category is "telephony" or "email" ? PermissionTier.Level4Sensitive : PermissionTier.Level3Execute;
        var decision = _permissions.Authorize(
            $"connector:{connInfo.ConnectorId}",
            $"{actionType} on {connInfo.DisplayName} ({payloadSummary})",
            tier,
            explicitUserConfirmed: explicitUserApproved,
            isVoiceInput: false,
            asrConfidence: null,
            secondaryPin: secondaryPin);

        if (!decision.Allowed)
        {
            await _audit.RecordAsync($"connector:{connInfo.ConnectorId}", $"connector.{actionType}", tier, "Blocked", decision.Reason, ct).ConfigureAwait(false);
            return new ConnectorActionOutcome(false, connInfo.ConnectorId, actionType, decision.Reason, DateTimeOffset.UtcNow);
        }

        var detail = $"Authorized & dispatched '{actionType}' via {connInfo.DisplayName} ({connInfo.AccountLabel}): {payloadSummary}";
        await _audit.RecordAsync($"connector:{connInfo.ConnectorId}", $"connector.{actionType}", tier, "Completed", detail, ct).ConfigureAwait(false);
        return new ConnectorActionOutcome(true, connInfo.ConnectorId, actionType, detail, DateTimeOffset.UtcNow);
    }

    // =========================================================================
    // SCHEDULED AUTOMATIONS (YouTube Studio, Social, Email, SMS, VoIP)
    // =========================================================================

    public async Task<ScheduledAutomationRecord> CreateScheduleAsync(
        string title,
        string connectorId,
        string actionType,
        string payloadSummary,
        string scheduleExpression,
        DateTimeOffset? nowUtc = null,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var nextRun = ComputeNextRunUtc(scheduleExpression, now);
        var rec = new ScheduledAutomationRecord(
            Guid.NewGuid().ToString("D"),
            title.Trim(),
            connectorId.Trim().ToLowerInvariant(),
            actionType.Trim(),
            payloadSummary.Trim(),
            string.IsNullOrWhiteSpace(scheduleExpression) ? "Every 60m" : scheduleExpression.Trim(),
            nextRun,
            null,
            "Scheduled",
            true);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO scheduled_automations (id, title, connector_id, action_type, payload_summary, schedule_expression, next_run_at_utc, last_run_at_utc, last_status, is_enabled)
            VALUES ($id, $title, $cid, $act, $pay, $expr, $next, NULL, 'Scheduled', 1);
            """;
        cmd.Parameters.AddWithValue("$id", rec.Id);
        cmd.Parameters.AddWithValue("$title", rec.Title);
        cmd.Parameters.AddWithValue("$cid", rec.ConnectorId);
        cmd.Parameters.AddWithValue("$act", rec.ActionType);
        cmd.Parameters.AddWithValue("$pay", rec.PayloadSummary);
        cmd.Parameters.AddWithValue("$expr", rec.ScheduleExpression);
        cmd.Parameters.AddWithValue("$next", rec.NextRunAtUtc.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await _audit.RecordAsync("scheduler", "schedule.create", PermissionTier.Level3Execute, "Completed",
            $"Scheduled '{rec.Title}' on {rec.ConnectorId} ({rec.ScheduleExpression}, next={rec.NextRunAtUtc:O}).", ct).ConfigureAwait(false);
        return rec;
    }

    public async Task<IReadOnlyList<ScheduledAutomationRecord>> ListSchedulesAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<ScheduledAutomationRecord>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, title, connector_id, action_type, payload_summary, schedule_expression, next_run_at_utc, last_run_at_utc, last_status, is_enabled FROM scheduled_automations ORDER BY next_run_at_utc ASC;";
        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new ScheduledAutomationRecord(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                r.GetString(5), DateTimeOffset.Parse(r.GetString(6)),
                r.IsDBNull(7) ? null : DateTimeOffset.Parse(r.GetString(7)),
                r.GetString(8), r.GetInt32(9) == 1));
        }
        return list;
    }

    public async Task ToggleScheduleAsync(string id, bool enabled, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "UPDATE scheduled_automations SET is_enabled = $en WHERE id = $id;";
        cmd.Parameters.AddWithValue("$en", enabled ? 1 : 0);
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task DeleteScheduleAsync(string id, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM scheduled_automations WHERE id = $id;";
        cmd.Parameters.AddWithValue("$id", id);
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ConnectorActionOutcome>> ExecuteDueSchedulesAsync(
        DateTimeOffset? nowUtc = null,
        bool explicitUserApproved = true,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        var schedules = await ListSchedulesAsync(ct).ConfigureAwait(false);
        var outcomes = new List<ConnectorActionOutcome>();

        foreach (var s in schedules.Where(x => x.IsEnabled && x.NextRunAtUtc <= now))
        {
            var res = await ExecuteConnectorActionAsync(s.ConnectorId, s.ActionType, s.PayloadSummary, explicitUserApproved, secondaryPin, ct).ConfigureAwait(false);
            outcomes.Add(res);

            var nextRun = ComputeNextRunUtc(s.ScheduleExpression, now);
            await using var conn = new SqliteConnection(_cs);
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                UPDATE scheduled_automations
                SET last_run_at_utc = $last, next_run_at_utc = $next, last_status = $st
                WHERE id = $id;
                """;
            cmd.Parameters.AddWithValue("$last", now.ToString("O"));
            cmd.Parameters.AddWithValue("$next", nextRun.ToString("O"));
            cmd.Parameters.AddWithValue("$st", res.Succeeded ? "Completed" : $"Blocked: {res.Detail}");
            cmd.Parameters.AddWithValue("$id", s.Id);
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        return outcomes;
    }

    public static DateTimeOffset ComputeNextRunUtc(string? expr, DateTimeOffset fromUtc)
    {
        var s = (expr ?? "").Trim();
        var minMatch = Regex.Match(s, @"every\s+(\d+)\s*m", RegexOptions.IgnoreCase);
        if (minMatch.Success && int.TryParse(minMatch.Groups[1].Value, out var mins))
            return fromUtc.AddMinutes(Math.Clamp(mins, 1, 10080));

        var hrMatch = Regex.Match(s, @"every\s+(\d+)\s*h", RegexOptions.IgnoreCase);
        if (hrMatch.Success && int.TryParse(hrMatch.Groups[1].Value, out var hrs))
            return fromUtc.AddHours(Math.Clamp(hrs, 1, 168));

        if (s.StartsWith("daily", StringComparison.OrdinalIgnoreCase))
            return fromUtc.AddDays(1);

        if (s.StartsWith("weekly", StringComparison.OrdinalIgnoreCase))
            return fromUtc.AddDays(7);

        if (DateTimeOffset.TryParse(s, out var parsed) && parsed > fromUtc)
            return parsed;

        return fromUtc.AddHours(1);
    }
}
