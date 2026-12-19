// The fully wired service graph of the app (plain constructor wiring, no container).
using VAANI.AI;
using VAANI.App.Core;
using VAANI.App.Interact;
using VAANI.App.Work;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;

namespace VAANI.App.Composition;

public sealed class ServiceGraph
{
    public required VaaniPaths Paths { get; init; }
    public required VaaniDatabase Database { get; init; }
    public required AuditLogService Audit { get; init; }
    public required NonDestructiveGuard Guard { get; init; }
    public required SecondaryAuthService SecondaryAuth { get; init; }
    public required PermissionManager Permissions { get; init; }
    public required Level3PermissionSettings Level3 { get; init; }
    public required IVoeVerifier Voe { get; init; }

    // Core
    public required SettingsService Settings { get; init; }
    public required MemoryFacade Memory { get; init; }
    public required FocusService Focus { get; init; }
    public required IReadOnlyList<IRuntimeProvider> Providers { get; init; }
    public required ProvidersService ProvidersService { get; init; }
    public required SystemSnapshotService SystemSnapshot { get; init; }
    public required SecurityAuditService SecurityAudit { get; init; }
    public required WindowService Window { get; init; }
    public required SessionService Session { get; init; }

    // Work
    public required WorkflowStepActions WorkflowActions { get; init; }
    public required WorkflowService Workflows { get; init; }
    public required TaskQueueService Tasks { get; init; }
    public required AwarenessService Awareness { get; init; }
    public required DocumentService Documents { get; init; }
    public required SandboxService Sandbox { get; init; }
    public required ExtensionService Extensions { get; init; }

    // Interact
    public required KnowledgeService Knowledge { get; init; }
    public required ResearchService Research { get; init; }
    public required AgentsService Agents { get; init; }
    public required LearningService Learning { get; init; }
    public required VisionService Vision { get; init; }
    public required VoiceService Voice { get; init; }
    public required VoiceIdentityLoadReport VoiceIdentityLoad { get; init; }

    /// <summary>SEC-07: the user's dev-tool allowlist (setting devtools.allowed, read at start). Used by the dev engine and the sandbox runner.</summary>
    public VAANI.Agents.Build.DevToolPolicy ToolPolicy { get; init; } = VAANI.Agents.Build.DevToolPolicy.Default;

    /// <summary>The autonomous dev engine, built with <see cref="ToolPolicy"/>. Null only in hand-made graphs.</summary>
    public VAANI.Agents.AutonomousDevEngine? DevEngine { get; init; }

    /// <summary>Outcome of reading permissions.level3 at start-up (OFF unless the user set it).</summary>
    public required Level3Grant InitialLevel3 { get; init; }
}
