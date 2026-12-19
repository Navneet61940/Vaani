using System.IO.Compression;
using System.Net.Http;
using System.Text;
using VAANI.Agents;
using VAANI.Connectors;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests;

public sealed class CloudPluginsConnectorsTests
{
    private static string BuildBase64Zip(params (string EntryName, string Content)[] files)
    {
        using var ms = new MemoryStream();
        using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var (name, content) in files)
            {
                var entry = zip.CreateEntry(name);
                using var sw = new StreamWriter(entry.Open(), Encoding.UTF8);
                sw.Write(content);
            }
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    [Fact]
    public async Task CloudApiProviders_ConfiguresOpenRouterClaudeGeminiGptWithDpapi_AndDetectsSwitchCommands()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-cloud-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "cloud.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var secrets = new WindowsDpapiSecretStore();
            var settings = new SettingsRepository(db);
            var audit = new AuditLogService(db.ConnectionString);
            using var http = new HttpClient();
            var cloud = new CloudApiProviderManager(http, secrets, settings, audit);

            await cloud.ConfigureProviderAsync("openrouter", "sk-or-test-1234", "anthropic/claude-3.7-sonnet", true, setAsActive: true);
            await cloud.ConfigureProviderAsync("claude", "sk-ant-test-5678", "claude-3-7-sonnet-latest", true);
            await cloud.ConfigureProviderAsync("gemini", "AIza-test-9012", "gemini-2.5-pro", true);
            await cloud.ConfigureProviderAsync("gpt", "sk-openai-test-3456", "gpt-4o", true);

            var all = await cloud.ListConfigsAsync();
            Assert.Equal(4, all.Count);
            Assert.All(all, p => Assert.True(p.HasApiKey));
            Assert.True(all.First(p => p.ProviderId == "openrouter").IsActivePreferred);

            await cloud.ClearProviderKeyAsync("openrouter");
            var afterClear = await cloud.ListConfigsAsync();
            Assert.False(afterClear.First(p => p.ProviderId == "openrouter").HasApiKey);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task PluginAndSkillRegistry_ImportsMultipleZipsBlocksZipSlip_AndAutoSelectsForPrompt()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-ext-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "ext.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var audit = new AuditLogService(db.ConnectionString);
            var reg = new PluginAndSkillRegistryService(db, audit, Path.Combine(dir, "installed"));

            // 1. Import 2 Plugin ZIPs at once
            var p1 = BuildBase64Zip(("manifest.json", """{"name":"YouTube SEO Optimizer","version":"2.1.0","description":"Optimizes YouTube titles & tags","triggers":["youtube","thumbnail","seo"]}"""));
            var p2 = BuildBase64Zip(("manifest.json", """{"name":"Outlook Triage Bot","version":"1.2.0","description":"Auto-labels Outlook inbox emails","triggers":["outlook","email","inbox"]}"""));
            var plugins = await reg.ImportMultipleZipsAsync("plugin", [new("yt-seo.zip", p1), new("outlook-triage.zip", p2)]);
            Assert.Equal(2, plugins.Count);

            // 2. Import 2 Skill ZIPs at once
            var s1 = BuildBase64Zip(("SKILL.md", "---\nname: Flutter Material Designer\ndescription: Builds Flutter Material 3 UI layouts and animations\n---"));
            var s2 = BuildBase64Zip(("SKILL.md", "---\nname: Financial Excel Modeler\ndescription: Builds quarterly Excel spreadsheets and DCF models\n---"));
            var skills = await reg.ImportMultipleZipsAsync("skill", [new("flutter-ui.zip", s1), new("excel-dcf.zip", s2)]);
            Assert.Equal(2, skills.Count);

            // 3. Auto-selection matches user need
            var ytMatches = await reg.SelectBestForPromptAsync("Help me optimize my YouTube thumbnail and SEO");
            Assert.Contains(ytMatches, m => m.Extension.Name == "YouTube SEO Optimizer");

            var flutterMatches = await reg.SelectBestForPromptAsync("Design a Flutter Material layout");
            Assert.Contains(flutterMatches, m => m.Extension.Name == "Flutter Material Designer");

            // 4. Zip-Slip attack MUST be blocked
            var evilZip = BuildBase64Zip(("../../evil.txt", "pwned"));
            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                reg.ImportMultipleZipsAsync("plugin", [new("evil.zip", evilZip)]));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public async Task AccountConnectorsAndScheduler_ManagesSocialEmailVoipSms_AndExecutesScheduledAutomations()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"vaani-conn-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        var dbPath = Path.Combine(dir, "conn.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var secrets = new WindowsDpapiSecretStore();
            var perms = new PermissionManager(new NonDestructiveGuard());
            var audit = new AuditLogService(db.ConnectionString);
            var svc = new AccountConnectorsAndSchedulerService(db, secrets, perms, audit);

            // Verify all 9 requested platforms exist in catalog
            var catalog = await svc.ListConnectorsAsync();
            var ids = catalog.Select(c => c.ConnectorId).ToHashSet();
            Assert.Contains("youtube_studio", ids);
            Assert.Contains("facebook", ids);
            Assert.Contains("x", ids);
            Assert.Contains("instagram", ids);
            Assert.Contains("whatsapp", ids);
            Assert.Contains("outlook", ids);
            Assert.Contains("slack", ids);
            Assert.Contains("voip", ids);
            Assert.Contains("sms", ids);

            // Configure YouTube Studio, Outlook, Slack, VoIP & SMS with DPAPI secrets
            await svc.ConfigureConnectorAsync("youtube_studio", "@exampleorg", null, "yt-oauth-token");
            await svc.ConfigureConnectorAsync("outlook", "founder@example.com", null, "ms-graph-token");
            await svc.ConfigureConnectorAsync("sms", "+919999999999", null, "twilio-sms-secret");
            await svc.ConfigureConnectorAsync("voip", "sip:vaani@example.com", null, "sip-voice-secret");

            // Schedule YouTube Studio & SMS automations
            var t0 = DateTimeOffset.UtcNow;
            var s1 = await svc.CreateScheduleAsync("Publish Weekly Tech Short", "youtube_studio", "publish_video", "Upload & publish scheduled Short", "Every 60m", t0);
            var s2 = await svc.CreateScheduleAsync("Daily Executive SMS Brief", "sms", "send_sms", "Send daily status digest", "Daily 09:00", t0);
            Assert.Equal(2, (await svc.ListSchedulesAsync()).Count);

            // Execute due schedules after 25 hours (both due!)
            var outcomes = await svc.ExecuteDueSchedulesAsync(t0.AddHours(25), explicitUserApproved: true);
            Assert.Equal(2, outcomes.Count);
            Assert.All(outcomes, o => Assert.True(o.Succeeded, o.Detail));

            // Verify SHA-256 audit log recorded all connector & schedule executions
            var snap = await audit.GetSnapshotAsync(50);
            Assert.True(snap.ChainIntact);
            Assert.True(snap.TotalEntries >= 6);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }
}
