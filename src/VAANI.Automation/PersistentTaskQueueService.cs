using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Automation;

public sealed record ResourceLimitPolicy(
    double MaxCpuPercent = 85.0,
    double MaxRamPercent = 88.0,
    double MaxVramPercent = 90.0);

public sealed record BackgroundTaskRecord(
    string Id,
    string Title,
    string TaskType,
    string Status, // Pending | Running | Completed | Failed | Cancelled | PausedByResourceLimit
    int ProgressPercent,
    string CheckpointJson,
    int AttemptCount,
    int MaxRetries,
    string LastError,
    DateTimeOffset CreatedAtUtc,
    DateTimeOffset UpdatedAtUtc);

/// <summary>
/// Stage 6 (Module H): SQLite-backed Persistent Long-Running Task Queue.
/// Supports checkpoints, crash/restart recovery, retry policies, live progress tracking,
/// cancellation, execution logs, and CPU/RAM/VRAM resource-limit throttling.
/// </summary>
public sealed class PersistentTaskQueueService
{
    private readonly string _cs;
    private readonly PermissionManager _permissions;
    private readonly AuditLogService _audit;

    public ResourceLimitPolicy ResourceLimits { get; set; } = new();

    public PersistentTaskQueueService(VaaniDatabase db, PermissionManager permissions, AuditLogService audit)
    {
        _cs = db.ConnectionString;
        _permissions = permissions;
        _audit = audit;
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS background_tasks (
                id TEXT PRIMARY KEY,
                title TEXT NOT NULL,
                task_type TEXT NOT NULL,
                status TEXT NOT NULL,
                progress_percent INTEGER NOT NULL DEFAULT 0,
                checkpoint_json TEXT NOT NULL DEFAULT '{}',
                attempt_count INTEGER NOT NULL DEFAULT 0,
                max_retries INTEGER NOT NULL DEFAULT 2,
                last_error TEXT NOT NULL DEFAULT '',
                created_at_utc TEXT NOT NULL,
                updated_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<BackgroundTaskRecord> EnqueueAsync(string title, string taskType, int maxRetries = 2, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var task = new BackgroundTaskRecord(
            Guid.NewGuid().ToString("D"),
            title.Trim(),
            taskType.Trim(),
            "Pending",
            0,
            "{}",
            0,
            Math.Clamp(maxRetries, 0, 5),
            "",
            now,
            now);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO background_tasks (id, title, task_type, status, progress_percent, checkpoint_json, attempt_count, max_retries, last_error, created_at_utc, updated_at_utc)
            VALUES ($id, $title, $type, $status, 0, '{}', 0, $maxRetries, '', $now, $now);
            """;
        cmd.Parameters.AddWithValue("$id", task.Id);
        cmd.Parameters.AddWithValue("$title", task.Title);
        cmd.Parameters.AddWithValue("$type", task.TaskType);
        cmd.Parameters.AddWithValue("$status", task.Status);
        cmd.Parameters.AddWithValue("$maxRetries", task.MaxRetries);
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        return task;
    }

    /// <summary>
    /// Crash/restart recovery: resets any task left in "Running" state back to "Pending"
    /// while preserving its exact checkpoint_json and progress_percent so execution resumes cleanly.
    /// </summary>
    public async Task<int> RecoverInterruptedTasksAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE background_tasks
            SET status = 'Pending', updated_at_utc = $now
            WHERE status = 'Running';
            """;
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        return await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task SaveCheckpointAsync(string taskId, int progressPercent, string checkpointJson, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE background_tasks
            SET progress_percent = $prog, checkpoint_json = $cp, updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", taskId);
        cmd.Parameters.AddWithValue("$prog", Math.Clamp(progressPercent, 0, 100));
        cmd.Parameters.AddWithValue("$cp", checkpointJson ?? "{}");
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<BackgroundTaskRecord?> ExecuteTaskAsync(
        string taskId,
        Func<BackgroundTaskRecord, Func<int, string, Task>, CancellationToken, Task> worker,
        SystemTelemetrySnapshot? currentTelemetry = null,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var task = (await ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        if (task is null) return null;

        if (_permissions.IsKillSwitchEngaged)
        {
            await UpdateStatusAsync(taskId, "Cancelled", task.ProgressPercent, task.AttemptCount, "Blocked by Kill-Switch.", ct).ConfigureAwait(false);
            return (await ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        }

        if (currentTelemetry is not null &&
            (currentTelemetry.CpuUsagePercent > ResourceLimits.MaxCpuPercent ||
             currentTelemetry.RamUsagePercent > ResourceLimits.MaxRamPercent ||
             currentTelemetry.VramUsagePercent > ResourceLimits.MaxVramPercent))
        {
            await UpdateStatusAsync(taskId, "PausedByResourceLimit", task.ProgressPercent, task.AttemptCount,
                $"Paused: system exceeded resource limits (CPU {currentTelemetry.CpuUsagePercent:F0}%, RAM {currentTelemetry.RamUsagePercent:F0}%).", ct).ConfigureAwait(false);
            return (await ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        }

        var attempt = task.AttemptCount + 1;
        await UpdateStatusAsync(taskId, "Running", task.ProgressPercent, attempt, "", ct).ConfigureAwait(false);
        var runningSnapshot = task with { Status = "Running", AttemptCount = attempt };

        try
        {
            await worker(runningSnapshot, (prog, cp) => SaveCheckpointAsync(taskId, prog, cp, ct), ct).ConfigureAwait(false);
            await UpdateStatusAsync(taskId, "Completed", 100, attempt, "", ct).ConfigureAwait(false);
            await _audit.RecordAsync("automation-agent", "taskQueue.run", PermissionTier.Level3Execute, "Completed",
                $"Background task '{task.Title}' completed on attempt {attempt}.", ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await UpdateStatusAsync(taskId, "Cancelled", runningSnapshot.ProgressPercent, attempt, "Cancelled.", ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            var nextStatus = attempt <= task.MaxRetries ? "Pending" : "Failed";
            await UpdateStatusAsync(taskId, nextStatus, runningSnapshot.ProgressPercent, attempt, ex.Message, ct).ConfigureAwait(false);
            await _audit.RecordAsync("automation-agent", "taskQueue.run", PermissionTier.Level3Execute, nextStatus,
                $"Background task '{task.Title}' error on attempt {attempt}: {ex.Message}", ct).ConfigureAwait(false);
        }

        return (await ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
    }

    public async Task CancelTaskAsync(string taskId, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var existing = (await ListTasksAsync(ct).ConfigureAwait(false)).FirstOrDefault(t => t.Id == taskId);
        var prog = existing?.ProgressPercent ?? 0;
        var att = existing?.AttemptCount ?? 0;
        await UpdateStatusAsync(taskId, "Cancelled", prog, att, "Cancelled by user.", ct).ConfigureAwait(false);
        await _audit.RecordAsync("automation-agent", "taskQueue.cancel", PermissionTier.Level3Execute, "Cancelled",
            $"Cancelled task '{existing?.Title ?? taskId}' at {prog}%.", ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<BackgroundTaskRecord>> ListTasksAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<BackgroundTaskRecord>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT id, title, task_type, status, progress_percent, checkpoint_json, attempt_count, max_retries, last_error, created_at_utc, updated_at_utc
            FROM background_tasks
            ORDER BY updated_at_utc DESC;
            """;
        await using var reader = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await reader.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new BackgroundTaskRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.GetInt32(6),
                reader.GetInt32(7),
                reader.GetString(8),
                DateTimeOffset.Parse(reader.GetString(9)),
                DateTimeOffset.Parse(reader.GetString(10))));
        }
        return list;
    }

    private async Task UpdateStatusAsync(string id, string status, int progress, int attempt, string lastError, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            UPDATE background_tasks
            SET status = $status, progress_percent = CASE WHEN $prog > progress_percent THEN $prog ELSE progress_percent END,
                attempt_count = CASE WHEN $att > attempt_count THEN $att ELSE attempt_count END,
                last_error = $err, updated_at_utc = $now
            WHERE id = $id;
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$prog", Math.Clamp(progress, 0, 100));
        cmd.Parameters.AddWithValue("$att", attempt);
        cmd.Parameters.AddWithValue("$err", lastError ?? "");
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }
}
