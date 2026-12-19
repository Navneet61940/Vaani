using VAANI.Automation;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests;

public sealed class EphemeralSandboxTests
{
    [Fact]
    public async Task EphemeralSandbox_StagesCleanWorkspaceStripsSecrets_RunsSetupAndTests_AndGuaranteesCleanup()
    {
        var baseDir = Path.Combine(Path.GetTempPath(), $"vaani-sbxtest-{Guid.NewGuid():N}");
        var srcDir = Path.Combine(baseDir, "source-app");
        var sandboxRoot = Path.Combine(baseDir, "sandboxes");
        Directory.CreateDirectory(srcDir);
        var dbPath = Path.Combine(baseDir, "sbx.db");

        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var guard = new NonDestructiveGuard();
            var perms = TestGrants.L3(new PermissionManager(guard));
            var audit = new AuditLogService(db.ConnectionString);
            var runner = new EphemeralSandboxTestService(perms, guard, audit, sandboxRoot);

            // Seed real workspace with source file + secret files that MUST NOT be copied into sandbox
            await File.WriteAllTextAsync(Path.Combine(srcDir, "app.js"), "const fs = require('fs');\nif (fs.existsSync('.env') || fs.existsSync('vaaniadmin.txt')) process.exit(2);\nif (process.env.VAANI_SANDBOX !== '1') process.exit(3);\nfs.writeFileSync('temp-artifact.log', 'created during test');\nconsole.log('SANDBOX_NODE_OK');\n");
            await File.WriteAllTextAsync(Path.Combine(srcDir, ".env"), "SECRET_KEY=topsecret");
            await File.WriteAllTextAsync(Path.Combine(srcDir, "vaaniadmin.txt"), "test_key_secret");

            // 1. Passing setup + test run -> verifies env isolation, secret exclusion, temp artifact creation, AND 100% cleanup!
            var okRep = await runner.RunInCleanSandboxAsync(
                sourceWorkspaceDir: srcDir,
                seedFiles: new Dictionary<string, string>
                {
                    ["verify.py"] = "import os\nassert os.environ.get('VAANI_SANDBOX') == '1'\nopen('py-temp.dat', 'w').write('tmp')\nprint('SANDBOX_PY_OK')\n"
                },
                setupCommands: [new SandboxCommandSpec("node", "--check app.js")],
                testCommands:
                [
                    new SandboxCommandSpec("node", "app.js"),
                    new SandboxCommandSpec("python", "verify.py")
                ]);

            Assert.True(okRep.AllTestsPassed, okRep.Summary);
            Assert.True(okRep.EnvironmentCleaned);
            Assert.True(okRep.FilesRemovedOnCleanup >= 4); // app.js, verify.py, temp-artifact.log, py-temp.dat
            Assert.False(Directory.Exists(Path.Combine(sandboxRoot, okRep.SandboxId)));

            // 2. Failing test run -> MUST STILL clean up the sandbox completely!
            var failRep = await runner.RunInCleanSandboxAsync(
                sourceWorkspaceDir: null,
                seedFiles: new Dictionary<string, string> { ["fail.py"] = "import sys\nopen('junk.tmp','w').write('x')\nsys.exit(1)\n" },
                setupCommands: null,
                testCommands: [new SandboxCommandSpec("python", "fail.py")]);

            Assert.False(failRep.AllTestsPassed);
            Assert.True(failRep.EnvironmentCleaned);
            Assert.False(Directory.Exists(Path.Combine(sandboxRoot, failRep.SandboxId)));

            // 3. Disallowed shell tool blocked cleanly
            var blockedRep = await runner.RunInCleanSandboxAsync(
                sourceWorkspaceDir: null,
                seedFiles: null,
                setupCommands: null,
                testCommands: [new SandboxCommandSpec("powershell", "-Command dir")]);
            Assert.False(blockedRep.AllTestsPassed);
            Assert.True(blockedRep.EnvironmentCleaned);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(baseDir)) Directory.Delete(baseDir, true); } catch { }
        }
    }
}
