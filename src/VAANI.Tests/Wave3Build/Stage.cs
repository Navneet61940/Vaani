using VAANI.Agents;
using VAANI.Agents.Build;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;

namespace VAANI.Tests.Wave3Build;

internal static class Stage
{
    private static (AutonomousDevEngine dev, AuditLogService audit) Build(IBuildCheckRunner? runner)
    {
        var db = new VaaniDatabase(Path.Combine(Path.GetTempPath(), $"vaani-w3b-{Guid.NewGuid():N}.db"));
        db.InitializeAsync().GetAwaiter().GetResult();
        var audit = new AuditLogService(db.ConnectionString);
        var perms = new PermissionManager(new NonDestructiveGuard());
        perms.ConfigureLevel3Permission("coding-agent");
        var dev = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit, runner);
        return (dev, audit);
    }

    public static AutonomousDevEngine Make(IBuildCheckRunner? runner) => Build(runner).dev;

    public static FullStackWebSkillEngine Web(IBuildCheckRunner? runner = null)
    {
        var (dev, audit) = Build(runner);
        return new FullStackWebSkillEngine(dev, audit);
    }
}
