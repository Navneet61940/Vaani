using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Memory;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Agents;

public sealed record AdaptiveCorrectionRecord(
    string Id,
    string Category,
    string PriorBehavior,
    string PreferredBehavior,
    string WorkflowHint,
    DateTimeOffset RecordedAtUtc);

public sealed record ToolPerformanceScore(
    string ToolName,
    string TaskCategory,
    int TotalRuns,
    double SuccessRate,
    double AverageLatencyMs,
    double AverageQualityScore,
    double CompositeRankScore);

public sealed record CreatedSkillRecord(
    string Id,
    string SkillName,
    string TriggerPattern,
    string Description,
    string ImplementationSummary,
    DateTimeOffset CreatedAtUtc);

public sealed record PatchVerificationOutcome(
    bool Succeeded,
    bool RolledBack,
    string TargetPath,
    string? BackupPath,
    string VerificationOutput,
    string Detail);

public sealed record ArchitectureProposal(
    string TargetFile,
    string Severity,
    string Finding,
    string ProposedImprovement);

public sealed record ValidatedTrainingExportResult(
    bool Succeeded,
    bool VerifiedByVoe,
    int ValidatedSamplesCount,
    int RejectedSamplesCount,
    string DatasetPath,
    string Sha256Checksum,
    string Detail);

public sealed record SecureSelfUpgradeProposal(
    string UpgradeId,
    string VersionTag,
    string Description,
    string ArtifactSha256,
    string Status, // Proposed | ApprovedForRollout | Blocked
    bool TestsPassed,
    string Detail,
    DateTimeOffset CreatedAtUtc);

public sealed record EvolutionStatusSnapshot(
    int ActiveLevel, // 1..4
    int CorrectionsLearned,
    int ActionEvaluationsLogged,
    int SkillsCreated,
    int ValidatedUpgradesApproved,
    IReadOnlyList<ToolPerformanceScore> TopRankedTools);

/// <summary>
/// 4-Level Controlled Self-Evolution Engine for VAANI:
/// - Level 1 (Adaptive Assistant): Learns preferences, remembers corrections, improves workflows.
/// - Level 2 (Self-Improving Agent): Evaluates actions, learns optimal tool selection &amp; agent coordination.
/// - Level 3 (Autonomous Developer): Creates reusable skills, develops &amp; tests patches (with auto-rollback on failure), proposes architecture improvements.
/// - Level 4 (Continuously Evolving Intelligence): Validated learning dataset curation, controlled optimization cycles, and SHA-256 + PIN-gated secure self-upgrades.
/// </summary>
public sealed class SelfEvolutionEngine
{
    private readonly string _cs;
    private readonly MemoryService _memory;
    private readonly AutonomousDevEngine _dev;
    private readonly CodingAssistantService _coding;
    private readonly PermissionManager _permissions;
    private readonly NonDestructiveGuard _guard;
    private readonly IVoeVerifier _voe;
    private readonly AuditLogService _audit;

    public SelfEvolutionEngine(
        VaaniDatabase db,
        MemoryService memory,
        AutonomousDevEngine dev,
        CodingAssistantService coding,
        PermissionManager permissions,
        NonDestructiveGuard guard,
        IVoeVerifier voe,
        AuditLogService audit)
    {
        _cs = db.ConnectionString;
        _memory = memory;
        _dev = dev;
        _coding = coding;
        _permissions = permissions;
        _guard = guard;
        _voe = voe;
        _audit = audit;
    }

    public async Task EnsureSchemaAsync(CancellationToken ct = default)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS evolution_corrections (
                id TEXT PRIMARY KEY,
                category TEXT NOT NULL,
                prior_behavior TEXT NOT NULL,
                preferred_behavior TEXT NOT NULL,
                workflow_hint TEXT NOT NULL,
                recorded_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS evolution_action_metrics (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                tool_name TEXT NOT NULL,
                task_category TEXT NOT NULL,
                succeeded INTEGER NOT NULL,
                elapsed_ms INTEGER NOT NULL,
                quality_score REAL NOT NULL,
                recorded_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS evolution_skills (
                id TEXT PRIMARY KEY,
                skill_name TEXT NOT NULL,
                trigger_pattern TEXT NOT NULL,
                description TEXT NOT NULL,
                implementation_summary TEXT NOT NULL,
                created_at_utc TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS evolution_upgrades (
                id TEXT PRIMARY KEY,
                version_tag TEXT NOT NULL,
                description TEXT NOT NULL,
                artifact_sha256 TEXT NOT NULL,
                status TEXT NOT NULL,
                tests_passed INTEGER NOT NULL,
                created_at_utc TEXT NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    // =========================================================================
    // LEVEL 1: ADAPTIVE ASSISTANT (Preferences, Corrections & Workflow Tuning)
    // =========================================================================

    public async Task<AdaptiveCorrectionRecord> RecordCorrectionAsync(
        string category,
        string priorBehavior,
        string preferredBehavior,
        string workflowHint = "",
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var rec = new AdaptiveCorrectionRecord(
            Guid.NewGuid().ToString("D"),
            string.IsNullOrWhiteSpace(category) ? "general" : category.Trim(),
            priorBehavior.Trim(),
            preferredBehavior.Trim(),
            workflowHint.Trim(),
            now);

        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = """
                INSERT INTO evolution_corrections (id, category, prior_behavior, preferred_behavior, workflow_hint, recorded_at_utc)
                VALUES ($id, $cat, $prior, $pref, $hint, $now);
                """;
            cmd.Parameters.AddWithValue("$id", rec.Id);
            cmd.Parameters.AddWithValue("$cat", rec.Category);
            cmd.Parameters.AddWithValue("$prior", rec.PriorBehavior);
            cmd.Parameters.AddWithValue("$pref", rec.PreferredBehavior);
            cmd.Parameters.AddWithValue("$hint", rec.WorkflowHint);
            cmd.Parameters.AddWithValue("$now", now.ToString("O"));
            await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
        }

        // Sync directly into persistent user memory so future chat/workflows immediately adapt
        await _memory.AddAsync(
            key: $"correction:{rec.Category}",
            content: $"Avoid '{rec.PriorBehavior}' -> Prefer '{rec.PreferredBehavior}'. Workflow: {rec.WorkflowHint}",
            layer: "adaptive_preference",
            source: MemorySource.UserExplicit,
            ct).ConfigureAwait(false);

        await _audit.RecordAsync("evolution-l1", "evolution.recordCorrection", PermissionTier.Level2Assist, "Completed",
            $"Learned correction in '{rec.Category}': prefer '{rec.PreferredBehavior}'.", ct).ConfigureAwait(false);

        return rec;
    }

    public async Task<IReadOnlyList<AdaptiveCorrectionRecord>> ListCorrectionsAsync(string? category = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<AdaptiveCorrectionRecord>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(category)
            ? "SELECT id, category, prior_behavior, preferred_behavior, workflow_hint, recorded_at_utc FROM evolution_corrections ORDER BY recorded_at_utc DESC;"
            : "SELECT id, category, prior_behavior, preferred_behavior, workflow_hint, recorded_at_utc FROM evolution_corrections WHERE lower(category) = lower($cat) ORDER BY recorded_at_utc DESC;";
        if (!string.IsNullOrWhiteSpace(category)) cmd.Parameters.AddWithValue("$cat", category.Trim());

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            list.Add(new AdaptiveCorrectionRecord(
                r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4),
                DateTimeOffset.Parse(r.GetString(5))));
        }
        return list;
    }

    // =========================================================================
    // LEVEL 2: SELF-IMPROVING AGENT (Action Evaluation & Tool/Coordination Tuning)
    // =========================================================================

    public async Task EvaluateActionOutcomeAsync(
        string toolName,
        string taskCategory,
        bool succeeded,
        long elapsedMs,
        double qualityScore,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO evolution_action_metrics (tool_name, task_category, succeeded, elapsed_ms, quality_score, recorded_at_utc)
            VALUES ($tool, $cat, $ok, $ms, $q, $now);
            """;
        cmd.Parameters.AddWithValue("$tool", toolName.Trim());
        cmd.Parameters.AddWithValue("$cat", taskCategory.Trim());
        cmd.Parameters.AddWithValue("$ok", succeeded ? 1 : 0);
        cmd.Parameters.AddWithValue("$ms", Math.Max(0, elapsedMs));
        cmd.Parameters.AddWithValue("$q", Math.Clamp(qualityScore, 0.0, 1.0));
        cmd.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ToolPerformanceScore>> RankToolsForCategoryAsync(string? taskCategory = null, CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var list = new List<ToolPerformanceScore>();
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = string.IsNullOrWhiteSpace(taskCategory)
            ? """
              SELECT tool_name, task_category, COUNT(*), AVG(succeeded), AVG(elapsed_ms), AVG(quality_score)
              FROM evolution_action_metrics
              GROUP BY tool_name, task_category;
              """
            : """
              SELECT tool_name, task_category, COUNT(*), AVG(succeeded), AVG(elapsed_ms), AVG(quality_score)
              FROM evolution_action_metrics
              WHERE lower(task_category) = lower($cat)
              GROUP BY tool_name, task_category;
              """;
        if (!string.IsNullOrWhiteSpace(taskCategory)) cmd.Parameters.AddWithValue("$cat", taskCategory.Trim());

        await using var r = await cmd.ExecuteReaderAsync(ct).ConfigureAwait(false);
        while (await r.ReadAsync(ct).ConfigureAwait(false))
        {
            var tool = r.GetString(0);
            var cat = r.GetString(1);
            var runs = r.GetInt32(2);
            var sr = r.GetDouble(3);
            var avgMs = r.GetDouble(4);
            var avgQ = r.GetDouble(5);
            // Higher success & quality + faster latency => higher composite score
            var speedBonus = 1.0 / (1.0 + avgMs / 2000.0);
            var composite = Math.Round((sr * 0.50) + (avgQ * 0.35) + (speedBonus * 0.15), 4);
            list.Add(new ToolPerformanceScore(tool, cat, runs, Math.Round(sr, 3), Math.Round(avgMs, 1), Math.Round(avgQ, 3), composite));
        }
        return list.OrderByDescending(x => x.CompositeRankScore).ToList();
    }

    public async Task<string?> RecommendBestToolAsync(string taskCategory, CancellationToken ct = default)
    {
        var ranked = await RankToolsForCategoryAsync(taskCategory, ct).ConfigureAwait(false);
        return ranked.FirstOrDefault()?.ToolName;
    }

    // =========================================================================
    // LEVEL 3: AUTONOMOUS DEVELOPER (Skills, Tested Patches w/ Rollback, Arch)
    // =========================================================================

    public async Task<CreatedSkillRecord> CreateReusableSkillAsync(
        string skillName,
        string triggerPattern,
        string description,
        string implementationSummary,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var skill = new CreatedSkillRecord(
            Guid.NewGuid().ToString("D"),
            skillName.Trim(),
            triggerPattern.Trim(),
            description.Trim(),
            implementationSummary.Trim(),
            now);

        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO evolution_skills (id, skill_name, trigger_pattern, description, implementation_summary, created_at_utc)
            VALUES ($id, $name, $trig, $desc, $impl, $now);
            """;
        cmd.Parameters.AddWithValue("$id", skill.Id);
        cmd.Parameters.AddWithValue("$name", skill.SkillName);
        cmd.Parameters.AddWithValue("$trig", skill.TriggerPattern);
        cmd.Parameters.AddWithValue("$desc", skill.Description);
        cmd.Parameters.AddWithValue("$impl", skill.ImplementationSummary);
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);

        await _audit.RecordAsync("evolution-l3", "evolution.createSkill", PermissionTier.Level3Execute, "Completed",
            $"Registered reusable skill '{skill.SkillName}' (trigger: '{skill.TriggerPattern}').", ct).ConfigureAwait(false);
        return skill;
    }

    /// <summary>
    /// Level 3: Applies a proposed code patch with pre-edit .bak backup, runs a real verification
    /// command (e.g. `node --check`, `python`, `dotnet test`), and AUTOMATICALLY ROLLS BACK
    /// from the .bak backup if verification fails!
    /// </summary>
    public async Task<PatchVerificationOutcome> ApplyAndTestPatchWithAutoRollbackAsync(
        string repoRoot,
        string relativePath,
        string patchedContent,
        string verifyTool,
        string verifyArguments,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        var editRes = await _coding.ApplyApprovedEditWithBackupAsync(
            repoRoot, relativePath, patchedContent, explicitUserApproved, ct, secondaryPin).ConfigureAwait(false);

        if (!editRes.Succeeded)
        {
            return new PatchVerificationOutcome(false, false, editRes.TargetPath, editRes.BackupPath, "", editRes.Evidence);
        }

        var testRes = await _dev.RunBuildOrTestAsync(repoRoot, verifyTool, verifyArguments, ct).ConfigureAwait(false);
        await EvaluateActionOutcomeAsync(verifyTool, "patch_verification", testRes.Succeeded, testRes.ElapsedMs, testRes.Succeeded ? 1.0 : 0.0, ct).ConfigureAwait(false);

        if (testRes.Succeeded)
        {
            await _audit.RecordAsync("evolution-l3", "evolution.patchVerified", PermissionTier.Level4Sensitive, "Verified",
                $"Patch to '{relativePath}' passed '{verifyTool} {verifyArguments}' in {testRes.ElapsedMs}ms.", ct).ConfigureAwait(false);
            return new PatchVerificationOutcome(true, false, editRes.TargetPath, editRes.BackupPath, testRes.StdOut,
                $"Patch applied and verified via '{verifyTool} {verifyArguments}'.");
        }

        // Verification failed -> AUTOMATICALLY ROLL BACK from .bak backup!
        bool rolledBack = false;
        if (!string.IsNullOrWhiteSpace(editRes.BackupPath) && File.Exists(editRes.BackupPath))
        {
            File.Copy(editRes.BackupPath, editRes.TargetPath, overwrite: true);
            rolledBack = true;
        }
        else if (File.Exists(editRes.TargetPath))
        {
            File.Delete(editRes.TargetPath);
            rolledBack = true;
        }

        await _audit.RecordAsync("evolution-l3", "evolution.patchRollback", PermissionTier.Level4Sensitive, "RolledBack",
            $"Patch to '{relativePath}' failed verification and was rolled back (rolledBack={rolledBack}).", ct).ConfigureAwait(false);

        return new PatchVerificationOutcome(false, rolledBack, editRes.TargetPath, editRes.BackupPath,
            string.IsNullOrWhiteSpace(testRes.StdErr) ? testRes.StdOut : testRes.StdErr,
            $"Verification failed (exit {testRes.ExitCode}); patch automatically rolled back.");
    }

    public IReadOnlyList<ArchitectureProposal> ProposeArchitectureImprovements(string repoRoot)
    {
        var proposals = new List<ArchitectureProposal>();
        var scan = _dev.ScanAndIndexRepository(repoRoot, 250);
        var fullRoot = Path.GetFullPath(repoRoot);

        var depsByFile = scan.Dependencies.GroupBy(d => d.SourceFile, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.Count(), StringComparer.OrdinalIgnoreCase);

        foreach (var rel in _coding.ListRepositoryFiles(repoRoot, 250))
        {
            var full = Path.Combine(fullRoot, rel);
            if (!File.Exists(full)) continue;
            int lineCount;
            try { lineCount = File.ReadLines(full).Count(); } catch { continue; }

            if (lineCount > 500)
            {
                proposals.Add(new ArchitectureProposal(rel, "Medium",
                    $"File has {lineCount} lines (exceeds 500-line modularity threshold).",
                    "Extract cohesive sub-services or partial modules to improve testability and maintainability."));
            }
            if (depsByFile.TryGetValue(rel, out var depCount) && depCount > 12)
            {
                proposals.Add(new ArchitectureProposal(rel, "Medium",
                    $"High import/dependency fan-out ({depCount} dependencies).",
                    "Introduce facade interfaces or mediator abstractions to reduce tight coupling."));
            }
        }

        if (proposals.Count == 0)
        {
            proposals.Add(new ArchitectureProposal(repoRoot, "Info",
                $"Scanned {scan.FilesScanned} file(s), {scan.Symbols.Count} symbol(s) — modular boundaries look healthy.",
                "Continue enforcing automated unit tests and VOE verification on new modules."));
        }
        return proposals;
    }

    // =========================================================================
    // LEVEL 4: CONTINUOUSLY EVOLVING INTELLIGENCE (Validated Learning & Upgrades)
    // =========================================================================

    /// <summary>
    /// Level 4: Curates a validated JSONL training dataset from learned user corrections,
    /// screening every entry through NonDestructiveGuard so poisoned/unsafe prompts are
    /// NEVER included in controlled local model fine-tuning (LoRA).
    /// </summary>
    public async Task<ValidatedTrainingExportResult> ExportValidatedLearningDatasetAsync(
        string outputPath,
        CancellationToken ct = default)
    {
        var corrections = await ListCorrectionsAsync(null, ct).ConfigureAwait(false);
        var sb = new StringBuilder();
        int valid = 0, rejected = 0;

        foreach (var c in corrections)
        {
            var check = _guard.EvaluateUntrustedExternalText($"{c.PriorBehavior} {c.PreferredBehavior}");
            if (check.IsBlocked)
            {
                rejected++;
                continue;
            }
            var row = JsonSerializer.Serialize(new
            {
                category = c.Category,
                instruction = $"Apply learned preference for {c.Category} (avoid: {c.PriorBehavior})",
                response = c.PreferredBehavior,
                workflowHint = c.WorkflowHint,
                validatedAtUtc = c.RecordedAtUtc
            });
            sb.AppendLine(row);
            valid++;
        }

        var fullPath = Path.GetFullPath(outputPath);
        var dir = Path.GetDirectoryName(fullPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        var content = sb.ToString();
        await File.WriteAllTextAsync(fullPath, content, Encoding.UTF8, ct).ConfigureAwait(false);

        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content))).ToLowerInvariant();
        bool verified = valid > 0
            ? (await _voe.VerifyFileReadBackAsync(fullPath, "\"instruction\"", ct).ConfigureAwait(false)).Verified
            : File.Exists(fullPath);

        await _audit.RecordAsync("evolution-l4", "evolution.exportDataset", PermissionTier.Level3Execute,
            verified ? "Verified" : "Failed",
            $"Exported {valid} validated training sample(s) (rejected {rejected}), SHA-256={sha[..12]}...", ct).ConfigureAwait(false);

        return new ValidatedTrainingExportResult(verified, verified, valid, rejected, fullPath, sha,
            $"Validated learning dataset exported ({valid} accepted, {rejected} rejected).");
    }

    /// <summary>
    /// Level 4: Proposes and gates a secure self-upgrade. Requires:
    /// (1) TestsPassed == true, (2) explicit Level 4 user confirmation, (3) valid secondary PIN if configured,
    /// and (4) records cryptographic SHA-256 artifact checksum in SQLite + AuditLogService.
    /// Silent/unapproved self-upgrades are ALWAYS blocked.
    /// </summary>
    public async Task<SecureSelfUpgradeProposal> ProposeSecureSelfUpgradeAsync(
        string versionTag,
        string description,
        string upgradeArtifactContent,
        bool testsPassed,
        bool explicitUserApproved,
        string? secondaryPin = null,
        CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        var sha = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(upgradeArtifactContent ?? ""))).ToLowerInvariant();
        var id = Guid.NewGuid().ToString("D");
        var now = DateTimeOffset.UtcNow;

        if (!testsPassed)
        {
            const string msg = "Blocked self-upgrade: automated verification tests did not pass.";
            await PersistUpgradeAsync(id, versionTag, description, sha, "Blocked", false, now, ct).ConfigureAwait(false);
            await _audit.RecordAsync("evolution-l4", "evolution.selfUpgrade", PermissionTier.Level4Sensitive, "Blocked", msg, ct).ConfigureAwait(false);
            return new SecureSelfUpgradeProposal(id, versionTag, description, sha, "Blocked", false, msg, now);
        }

        var decision = _permissions.Authorize(
            "evolution-l4",
            $"Approve secure self-upgrade '{versionTag}': {description}",
            PermissionTier.Level4Sensitive,
            explicitUserConfirmed: explicitUserApproved,
            isVoiceInput: false,
            asrConfidence: null,
            secondaryPin: secondaryPin);

        var status = decision.Allowed ? "ApprovedForRollout" : "Blocked";
        await PersistUpgradeAsync(id, versionTag, description, sha, status, true, now, ct).ConfigureAwait(false);
        await _audit.RecordAsync("evolution-l4", "evolution.selfUpgrade", PermissionTier.Level4Sensitive, status,
            $"Upgrade '{versionTag}' (SHA256={sha[..12]}...): {decision.Reason}", ct).ConfigureAwait(false);

        return new SecureSelfUpgradeProposal(id, versionTag, description, sha, status, true, decision.Reason, now);
    }

    public async Task<EvolutionStatusSnapshot> GetStatusAsync(CancellationToken ct = default)
    {
        await EnsureSchemaAsync(ct).ConfigureAwait(false);
        int corr = 0, metrics = 0, skills = 0, upgrades = 0;
        await using (var conn = new SqliteConnection(_cs))
        {
            await conn.OpenAsync(ct).ConfigureAwait(false);
            corr = await ScalarCountAsync(conn, "SELECT COUNT(*) FROM evolution_corrections;", ct).ConfigureAwait(false);
            metrics = await ScalarCountAsync(conn, "SELECT COUNT(*) FROM evolution_action_metrics;", ct).ConfigureAwait(false);
            skills = await ScalarCountAsync(conn, "SELECT COUNT(*) FROM evolution_skills;", ct).ConfigureAwait(false);
            upgrades = await ScalarCountAsync(conn, "SELECT COUNT(*) FROM evolution_upgrades WHERE status = 'ApprovedForRollout';", ct).ConfigureAwait(false);
        }

        var ranked = await RankToolsForCategoryAsync(null, ct).ConfigureAwait(false);
        int activeLevel = upgrades > 0 ? 4 : skills > 0 ? 3 : metrics > 0 ? 2 : 1;
        return new EvolutionStatusSnapshot(activeLevel, corr, metrics, skills, upgrades, ranked.Take(5).ToList());
    }

    private async Task PersistUpgradeAsync(string id, string tag, string desc, string sha, string status, bool testsPassed, DateTimeOffset now, CancellationToken ct)
    {
        await using var conn = new SqliteConnection(_cs);
        await conn.OpenAsync(ct).ConfigureAwait(false);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO evolution_upgrades (id, version_tag, description, artifact_sha256, status, tests_passed, created_at_utc)
            VALUES ($id, $tag, $desc, $sha, $status, $tp, $now);
            """;
        cmd.Parameters.AddWithValue("$id", id);
        cmd.Parameters.AddWithValue("$tag", tag);
        cmd.Parameters.AddWithValue("$desc", desc);
        cmd.Parameters.AddWithValue("$sha", sha);
        cmd.Parameters.AddWithValue("$status", status);
        cmd.Parameters.AddWithValue("$tp", testsPassed ? 1 : 0);
        cmd.Parameters.AddWithValue("$now", now.ToString("O"));
        await cmd.ExecuteNonQueryAsync(ct).ConfigureAwait(false);
    }

    private static async Task<int> ScalarCountAsync(SqliteConnection conn, string sql, CancellationToken ct)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt32(await cmd.ExecuteScalarAsync(ct).ConfigureAwait(false));
    }
}
