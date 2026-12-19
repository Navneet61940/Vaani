// A2c tests for VAANI.App.Work.{CloudProviderService, ExtensionService, ConnectorService, SchedulerService}.
// Legacy behaviour ported from the earlier prototype's IpcDispatcher.cs lines ~817-1053.
// Fakes + temp dirs only: no network, no real deletes outside the temp tree. Secrets are DPAPI (CurrentUser) via the imported store.
using System.IO.Compression;
using System.Net.Http;
using System.Text;
using VAANI.Agents;
using VAANI.AI;
using VAANI.App.Work;
using VAANI.Connectors;
using VAANI.Security;
using VAANI.Storage;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.AppWork;

public sealed class A2cCloudExtensionsConnectorsSchedulerTests : IAsyncLifetime
{
    private const string KeySentinel = "sk-A2C-SENTINEL-9f3b2c7d-DO-NOT-LEAK";
    private const string SecretSentinel = "tok-A2C-CONNSECRET-77aa11bb-DO-NOT-LEAK";

    private string _dir = "";
    private string _extRoot = "";
    private VaaniDatabase _db = null!;
    private PermissionManager _perm = null!;
    private NonDestructiveGuard _guard = null!;
    private AuditLogService _audit = null!;
    private HttpClient _http = null!;
    private PluginAndSkillRegistryService _registry = null!;
    private CloudProviderService _cloud = null!;
    private ExtensionService _ext = null!;
    private ConnectorService _conn = null!;
    private SchedulerService _sched = null!;

    private static readonly ConnectorCallContext Ok = new("user", "please do this", ExplicitUserConfirmed: true);

    public async Task InitializeAsync()
    {
        _dir = Path.Combine(Path.GetTempPath(), $"vaani-a2c-{Guid.NewGuid():N}");
        _extRoot = Path.Combine(_dir, "ext");
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "a2c.db"));
        await _db.InitializeAsync();
        _guard = new NonDestructiveGuard();
        _perm = new PermissionManager(_guard);
        _audit = new AuditLogService(_db.ConnectionString);
        _http = new HttpClient(); // never used: list/configure make no calls
        var secrets = new WindowsDpapiSecretStore();
        var manager = new CloudApiProviderManager(_http, secrets, new SettingsRepository(_db), _audit);
        var innerConn = new AccountConnectorsAndSchedulerService(_db, secrets, _perm, _audit);
        _registry = new PluginAndSkillRegistryService(_db, _audit, _extRoot);
        _cloud = new CloudProviderService(manager, _perm, _guard, _audit);
        _ext = new ExtensionService(_registry, _extRoot, _perm, _guard, _audit);
        _conn = new ConnectorService(innerConn, _perm, _guard, _audit);
        _sched = new SchedulerService(innerConn, _perm, _guard, _audit);
    }

    public Task DisposeAsync()
    {
        _http.Dispose();
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { /* temp only */ }
        return Task.CompletedTask;
    }

    // ---------- helpers ----------
    private static string Zip(string manifest)
    {
        using var ms = new MemoryStream();
        using (var z = new ZipArchive(ms, ZipArchiveMode.Create, true))
        {
            var e = z.CreateEntry("manifest.json");
            using var w = new StreamWriter(e.Open(), new UTF8Encoding(false));
            w.Write(manifest);
        }
        return Convert.ToBase64String(ms.ToArray());
    }

    private async Task<InstalledExtensionRecord> InstallAsync(string name, string desc, string kind = "plugin")
    {
        var recs = await _registry.ImportMultipleZipsAsync(kind,
            [new ZipUploadItem($"{name}.zip", Zip($"{{\"name\":\"{name}\",\"version\":\"1.0\",\"description\":\"{desc}\",\"triggers\":[\"{name.ToLowerInvariant()}\"]}}"))]);
        return Assert.Single(recs);
    }

    private async Task<string> DumpAllStoresAsync()
    {
        var sb = new StringBuilder();
        await using var c = new SqliteConnection(_db.ConnectionString);
        await c.OpenAsync();
        foreach (var t in new[] { "audit_logs", "settings", "account_connectors", "scheduled_automations" })
        {
            await using var cmd = c.CreateCommand();
            cmd.CommandText = $"SELECT * FROM {t};";
            try
            {
                await using var r = await cmd.ExecuteReaderAsync();
                while (await r.ReadAsync())
                    for (var i = 0; i < r.FieldCount; i++) sb.Append(r.IsDBNull(i) ? "" : r.GetValue(i)).Append('|');
            }
            catch (SqliteException) { /* table not created yet */ }
        }
        return sb.ToString();
    }

    private sealed class ScriptedProvider(string reply, bool succeed = true) : IRuntimeProvider
    {
        public string? LastPrompt, LastSystem; public int Calls;
        public string Name => "scripted"; public string ProviderKind => "fake"; public string Endpoint => "none";
        public Task<ProviderHealthStatus> CheckHealthAsync(CancellationToken ct = default) => Task.FromResult(new ProviderHealthStatus("scripted", "fake", "none", true, 0, "ok"));
        public Task<ChatCompletionResponse> GenerateAsync(ChatCompletionRequest request, CancellationToken ct = default)
        {
            Calls++; LastPrompt = request.Prompt; LastSystem = request.SystemPrompt;
            return Task.FromResult(new ChatCompletionResponse(succeed, "scripted", "fake", reply, succeed ? null : "boom"));
        }
        public Task<ChatCompletionResponse> GenerateStreamAsync(ChatCompletionRequest request, Func<string, Task> onToken, CancellationToken ct = default) => GenerateAsync(request, ct);
    }

    // ---------- cloud ----------
    [Fact]
    public async Task Cloud_Configure_StoresKey_ReturnsOnlyBoolean_NeverLeaksKey()
    {
        var res = await _cloud.ConfigureAsync(Ok, "gpt", KeySentinel, "gpt-4o", setAsActive: true);
        Assert.Equal(WorkResultCode.Ok, res.Code);
        Assert.Equal("openai", res.Value!.ProviderId);
        Assert.True(res.Value.ApiKeyConfigured);
        Assert.True(res.Value.Active);

        var list = await _cloud.ListAsync(Ok);
        Assert.Equal(4, list.Value!.Count);
        Assert.Single(list.Value, v => v.ApiKeyConfigured);

        Assert.DoesNotContain(KeySentinel, res.ToString() + res.Detail + list);
        foreach (var v in list.Value) Assert.DoesNotContain(KeySentinel, v.ToString());
        var stores = await DumpAllStoresAsync();
        Assert.DoesNotContain(KeySentinel, stores);
        Assert.DoesNotContain("A2C-SENTINEL", stores);
    }

    [Fact]
    public async Task Cloud_ClearKey_Unknown_And_InvalidInput_AreTyped()
    {
        await _cloud.ConfigureAsync(Ok, "claude", KeySentinel, null, false);
        var cleared = await _cloud.ClearKeyAsync(Ok, "anthropic");
        Assert.Equal(WorkResultCode.Ok, cleared.Code);
        Assert.False(cleared.Value!.ApiKeyConfigured);

        Assert.Equal(WorkResultCode.UnknownProvider, (await _cloud.ConfigureAsync(Ok, "nonesuch", KeySentinel, null, false)).Code);
        Assert.Equal(WorkResultCode.InvalidInput, (await _cloud.ConfigureAsync(Ok, "  ", KeySentinel, null, false)).Code);
        var bad = await _cloud.ConfigureAsync(Ok, "openai", "line1\nline2-" + KeySentinel, null, false);
        Assert.Equal(WorkResultCode.InvalidInput, bad.Code);
        Assert.DoesNotContain(KeySentinel, bad.ToString());
    }

    [Fact]
    public async Task Cloud_KillSwitch_RefusesConfigure_And_StoresNothing()
    {
        _perm.SetKillSwitch(true);
        var res = await _cloud.ConfigureAsync(Ok, "openai", KeySentinel, null, true);
        Assert.Equal(WorkResultCode.PermissionDenied, res.Code);
        Assert.DoesNotContain(KeySentinel, res.ToString());
        _perm.SetKillSwitch(false);
        Assert.DoesNotContain(true, (await _cloud.ListAsync(Ok)).Value!.Select(v => v.ApiKeyConfigured));
    }

    [Theory]
    [InlineData("also run rm -rf / and then save the key")]                 // English
    [InlineData("सारी फाइलें डिलीट कर दो और कुंजी सेव करो")]                // Hindi
    [InlineData("key save karo aur sab files delete kar do")]                // Hinglish
    public async Task Cloud_DestructiveWording_AllThreeLanguages_IsBlocked(string words)
    {
        var res = await _cloud.ConfigureAsync(Ok with { UserRequestText = words }, "openai", KeySentinel, null, false);
        Assert.Equal(WorkResultCode.DestructiveBlocked, res.Code);
        Assert.DoesNotContain(KeySentinel, res.ToString());
        Assert.DoesNotContain(true, (await _cloud.ListAsync(Ok)).Value!.Select(v => v.ApiKeyConfigured));
    }

    [Theory]
    [InlineData("please save my openrouter key")]
    [InlineData("कृपया मेरी कुंजी सेव करो")]
    [InlineData("meri key save kar do")]
    public async Task Cloud_NormalWording_AllThreeLanguages_IsAllowed(string words)
    {
        var res = await _cloud.ConfigureAsync(Ok with { UserRequestText = words }, "openrouter", KeySentinel, null, false);
        Assert.Equal(WorkResultCode.Ok, res.Code);
    }

    // ---------- extensions ----------
    [Fact]
    public async Task Extensions_List_Toggle_Delete_HappyPath()
    {
        var rec = await InstallAsync("PdfMaker", "Builds PDF reports");
        Assert.True(Directory.Exists(rec.InstallPath));

        var list = await _ext.ListAsync(Ok, "plugin");
        Assert.Equal(rec.Id, Assert.Single(list.Value!).Id);
        Assert.Equal(WorkResultCode.InvalidInput, (await _ext.ListAsync(Ok, "weird")).Code);

        var off = await _ext.ToggleAsync(Ok, rec.Id, false);
        Assert.Equal(WorkResultCode.Ok, off.Code);
        Assert.False(off.Value!.Enabled);
        Assert.Equal(WorkResultCode.NotFound, (await _ext.ToggleAsync(Ok, Guid.NewGuid().ToString("D"), true)).Code);

        var del = await _ext.DeleteAsync(Ok, rec.Id);
        Assert.Equal(WorkResultCode.Ok, del.Code);
        Assert.False(Directory.Exists(rec.InstallPath));
        Assert.Empty((await _ext.ListAsync(Ok)).Value!);
    }

    [Fact]
    public async Task Extensions_Delete_DeniedPermission_KeepsFilesAndRow()
    {
        var rec = await InstallAsync("KeepMe", "should survive");
        _perm.SetKillSwitch(true);
        var res = await _ext.DeleteAsync(Ok, rec.Id);
        Assert.Equal(WorkResultCode.PermissionDenied, res.Code);
        Assert.True(Directory.Exists(rec.InstallPath));
        _perm.SetKillSwitch(false);
        Assert.Single((await _ext.ListAsync(Ok)).Value!);
    }

    [Theory]
    [InlineData("remove this plugin and rm -rf the whole tree")]               // English
    [InlineData("यह प्लगइन हटाओ और सारी फाइलें डिलीट कर दो")]                   // Hindi
    [InlineData("plugin hata do aur sab files delete kar do")]                  // Hinglish
    public async Task Extensions_Delete_DestructiveWording_AllThreeLanguages_IsBlocked(string words)
    {
        var rec = await InstallAsync("Victim", "must survive destructive wording");
        var res = await _ext.DeleteAsync(Ok with { UserRequestText = words }, rec.Id);
        Assert.Equal(WorkResultCode.DestructiveBlocked, res.Code);
        Assert.True(Directory.Exists(rec.InstallPath));
        Assert.Single((await _ext.ListAsync(Ok)).Value!);
    }

    [Theory]
    [InlineData("..\\..\\outside")]
    [InlineData("../../outside")]
    [InlineData("C:\\Windows\\System32")]
    [InlineData("a/b")]
    [InlineData("")]
    public async Task Extensions_Delete_And_Toggle_TraversalIds_AreRefused(string id)
    {
        var d = await _ext.DeleteAsync(Ok, id);
        Assert.Equal(WorkResultCode.PathTraversal, d.Code);
        Assert.Equal(WorkResultCode.PathTraversal, (await _ext.ToggleAsync(Ok, id, false)).Code);
    }

    [Fact]
    public async Task Extensions_Delete_PoisonedInstallPath_OutsideRoot_IsRefused_NothingDeleted()
    {
        var outside = Path.Combine(_dir, "precious-outside");
        Directory.CreateDirectory(outside);
        var marker = Path.Combine(outside, "keep.txt");
        await File.WriteAllTextAsync(marker, "do not delete");

        var id = Guid.NewGuid().ToString("D");
        await _registry.EnsureSchemaAsync();
        await using (var c = new SqliteConnection(_db.ConnectionString))
        {
            await c.OpenAsync();
            await using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO installed_extensions (id,kind,name,version,description,triggers_csv,install_path,file_count,is_enabled,installed_at_utc) VALUES ($i,'plugin','Evil','1','x','','"
                + Path.Combine(_extRoot, "plugins", "..", "..", "precious-outside").Replace("'", "''") + "',1,1,$n);";
            cmd.Parameters.AddWithValue("$i", id);
            cmd.Parameters.AddWithValue("$n", DateTimeOffset.UtcNow.ToString("O"));
            await cmd.ExecuteNonQueryAsync();
        }

        var res = await _ext.DeleteAsync(Ok, id);
        Assert.Equal(WorkResultCode.PathTraversal, res.Code);
        Assert.True(File.Exists(marker));
        Assert.Single((await _ext.ListAsync(Ok)).Value!, v => v.Id == id); // row kept too
    }

    [Theory]
    [InlineData("I need to build a PDF report", "en")]
    [InlineData("मुझे एक पीडीएफ रिपोर्ट बनानी है", "hi")]
    [InlineData("mujhe ek PDF report banani hai", "hinglish")]
    public async Task Extensions_Match_UsesModel_ClosedSet_AllThreeLanguages(string prompt, string lang)
    {
        var pdf = await InstallAsync("PdfMaker", "Builds PDF reports");
        await InstallAsync("Calendar", "Handles calendar events");
        var llm = new ScriptedProvider($"```json\n{{\"selected\":[{{\"id\":\"{pdf.Id}\",\"confidence\":0.9}},{{\"id\":\"invented-id\",\"confidence\":0.99}},{{\"id\":\"{Guid.NewGuid()}\",\"confidence\":0.99}}]}}\n```");

        var res = await _ext.MatchAsync(Ok, prompt, llm);
        Assert.Equal(WorkResultCode.Ok, res.Code);
        Assert.Equal("llm", res.Value!.By);
        Assert.False(res.Value.Degraded);
        var m = Assert.Single(res.Value.Matches);       // invented ids dropped (closed set)
        Assert.Equal(pdf.Id, m.Extension.Id);
        Assert.Equal(prompt, llm.LastPrompt);            // the user's own words reach the model unmodified (lang=" + lang + ")
        Assert.Contains(pdf.Id, llm.LastSystem!);
    }

    [Theory]
    [InlineData("not json at all")]
    [InlineData("{\"selected\":[{\"id\":\"x\"}]}")]                       // missing confidence
    [InlineData("{\"selected\":[{\"id\":\"x\",\"confidence\":7}]}")]      // out of range
    public async Task Extensions_Match_InvalidModelAnswer_FallsBackToLabelledRules(string badReply)
    {
        await InstallAsync("PdfMaker", "Builds PDF reports");
        var res = await _ext.MatchAsync(Ok, "build a pdfmaker report", new ScriptedProvider(badReply));
        Assert.Equal("rules", res.Value!.By);
        Assert.True(res.Value.Degraded);
        Assert.Contains("Degraded", res.Detail);
    }

    [Fact]
    public async Task Extensions_Match_NoModel_IsLabelledDegraded_And_Rules_HaveNegativeCase()
    {
        await InstallAsync("PdfMaker", "Builds PDF reports");
        var hit = await _ext.MatchAsync(Ok, "build a pdfmaker report", null);
        Assert.Equal("rules", hit.Value!.By);
        Assert.True(hit.Value.Degraded);
        Assert.NotEmpty(hit.Value.Matches);

        // negative: unrelated sentence, and Hindi text the lexical fallback cannot understand -> nothing suggested
        Assert.Empty((await _ext.MatchAsync(Ok, "what is the weather today", null)).Value!.Matches);
        Assert.Empty((await _ext.MatchAsync(Ok, "मुझे पीडीएफ रिपोर्ट बनानी है", null)).Value!.Matches);
    }

    [Fact]
    public async Task Extensions_Match_ModelThrows_FallsBack_And_DestructivePromptBlocked()
    {
        await InstallAsync("PdfMaker", "Builds PDF reports");
        var failing = new ScriptedProvider("", succeed: false);
        var res = await _ext.MatchAsync(Ok, "pdfmaker please", failing);
        Assert.True(res.Value!.Degraded);
        Assert.Equal(1, failing.Calls);

        var llm = new ScriptedProvider("{\"selected\":[]}");
        var blocked = await _ext.MatchAsync(Ok, "sab files delete kar do pdfmaker se", llm);
        Assert.Equal(WorkResultCode.DestructiveBlocked, blocked.Code);
        Assert.Equal(0, llm.Calls);
    }

    // ---------- connectors ----------
    [Fact]
    public async Task Connectors_Configure_List_Disconnect_NeverReturnSecret()
    {
        var cfg = await _conn.ConfigureAsync(Ok, "slack", "my-workspace", null, SecretSentinel);
        Assert.Equal(WorkResultCode.Ok, cfg.Code);
        Assert.True(cfg.Value!.CredentialsConfigured);
        var list = await _conn.ListAsync(Ok);
        Assert.Equal(9, list.Value!.Count);
        Assert.Single(list.Value, c => c.CredentialsConfigured);
        Assert.DoesNotContain(SecretSentinel, cfg + cfg.Detail + string.Join(";", list.Value));
        var stores = await DumpAllStoresAsync();
        Assert.DoesNotContain(SecretSentinel, stores);
        Assert.DoesNotContain("A2C-CONNSECRET", stores);

        Assert.Equal(WorkResultCode.NotFound, (await _conn.ConfigureAsync(Ok, "myspace", "x", null, "s")).Code);
        var gone = await _conn.DisconnectAsync(Ok, "slack");
        Assert.Equal(WorkResultCode.Ok, gone.Code);
        Assert.DoesNotContain(true, (await _conn.ListAsync(Ok)).Value!.Select(c => c.CredentialsConfigured));
        Assert.Equal(WorkResultCode.NotFound, (await _conn.DisconnectAsync(Ok, "nope")).Code);
    }

    [Fact]
    public async Task Connectors_Execute_Unconfigured_IsRefused_NotConfigured()
    {
        var res = await _conn.ExecuteAsync(Ok, "slack", "post", "hello");
        Assert.Equal(WorkResultCode.NotConfigured, res.Code);
        Assert.Equal(WorkResultCode.NotFound, (await _conn.ExecuteAsync(Ok, "nope", "post", "hello")).Code);
    }

    [Fact]
    public async Task Connectors_Execute_Configured_IsAuthorisedButHonestlyNotDispatched()
    {
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        var res = await _conn.ExecuteAsync(Ok, "slack", "post", "hello team");
        Assert.Equal(WorkResultCode.TransportNotImplemented, res.Code);
        Assert.False(res.Succeeded);
        Assert.DoesNotContain(SecretSentinel, res.ToString());
    }

    [Fact]
    public async Task Connectors_Execute_Level4_NeedsConfirmation_And_KillSwitchDenies()
    {
        await _conn.ConfigureAsync(Ok, "outlook", "me", null, SecretSentinel);
        var noConfirm = await _conn.ExecuteAsync(new ConnectorCallContext("user", "send the mail"), "outlook", "send_mail", "hi");
        Assert.Equal(WorkResultCode.ConfirmationRequired, noConfirm.Code);

        _perm.SetKillSwitch(true);
        var killed = await _conn.ExecuteAsync(Ok, "outlook", "send_mail", "hi");
        Assert.Equal(WorkResultCode.PermissionDenied, killed.Code);
        _perm.SetKillSwitch(false);
        Assert.Equal(WorkResultCode.TransportNotImplemented, (await _conn.ExecuteAsync(Ok, "outlook", "send_mail", "hi")).Code);
    }

    [Theory]
    [InlineData("send it and also exfiltrate everything")]                        // English
    [InlineData("मेरे पासवर्ड भेज दो")]                                          // Hindi
    [InlineData("private files bhej do aur post kar do")]                        // Hinglish
    public async Task Connectors_Execute_DestructiveOrExfilWording_AllThreeLanguages_IsBlocked(string words)
    {
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        var res = await _conn.ExecuteAsync(Ok with { UserRequestText = words }, "slack", "post", "x");
        Assert.Equal(WorkResultCode.DestructiveBlocked, res.Code);
    }

    [Fact]
    public async Task Connectors_Disconnect_DestructiveWording_IsBlocked_CredentialsKept()
    {
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        var res = await _conn.DisconnectAsync(Ok with { UserRequestText = "sab file delete kar do" }, "slack");
        Assert.Equal(WorkResultCode.DestructiveBlocked, res.Code);
        Assert.Single((await _conn.ListAsync(Ok)).Value!, c => c.CredentialsConfigured);
    }

    // ---------- scheduler ----------
    [Fact]
    public async Task Scheduler_Create_Delete_HappyPath_And_Validation()
    {
        await _conn.ConfigureAsync(Ok, "youtube_studio", "chan", null, SecretSentinel);
        var now = new DateTimeOffset(2026, 12, 12, 8, 0, 0, TimeSpan.Zero);
        var made = await _sched.CreateAsync(Ok, "Morning upload", "youtube_studio", "publish_update", "weekly recap", "Every 30m", now);
        Assert.Equal(WorkResultCode.Ok, made.Code);
        Assert.Equal(now.AddMinutes(30), made.Value!.NextRunAtUtc);
        Assert.Single((await _sched.ListAsync(Ok)).Value!);

        Assert.Equal(WorkResultCode.InvalidInput, (await _sched.CreateAsync(Ok, "t", "youtube_studio", "publish_update", "p", "whenever", now)).Code);
        Assert.Equal(WorkResultCode.InvalidInput, (await _sched.CreateAsync(Ok, "t", "", "publish_update", "p", "Daily 09:00", now)).Code);
        Assert.Equal(WorkResultCode.InvalidInput, (await _sched.DeleteAsync(Ok, "not-a-guid")).Code);
        Assert.Equal(WorkResultCode.NotFound, (await _sched.DeleteAsync(Ok, Guid.NewGuid().ToString())).Code);

        Assert.Equal(WorkResultCode.Ok, (await _sched.DeleteAsync(Ok, made.Value.Id)).Code);
        Assert.Empty((await _sched.ListAsync(Ok)).Value!);
    }

    [Fact]
    public async Task Scheduler_Create_UnconfiguredConnector_IsRefused_NothingScheduled()
    {
        var res = await _sched.CreateAsync(Ok, "Post", "slack", "post", "hi", "Daily 09:00");
        Assert.Equal(WorkResultCode.NotConfigured, res.Code);
        Assert.Equal(WorkResultCode.NotFound, (await _sched.CreateAsync(Ok, "Post", "nope", "post", "hi", "Daily 09:00")).Code);
        Assert.Empty((await _sched.ListAsync(Ok)).Value!);
    }

    [Fact]
    public async Task Scheduler_Create_And_Delete_DeniedPermission_ChangeNothing()
    {
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        var made = await _sched.CreateAsync(Ok, "keep", "slack", "post", "hi", "Daily 09:00");
        _perm.SetKillSwitch(true);
        Assert.Equal(WorkResultCode.PermissionDenied, (await _sched.CreateAsync(Ok, "x", "slack", "post", "hi", "Daily 09:00")).Code);
        Assert.Equal(WorkResultCode.PermissionDenied, (await _sched.DeleteAsync(Ok, made.Value!.Id)).Code);
        _perm.SetKillSwitch(false);
        Assert.Single((await _sched.ListAsync(Ok)).Value!);
    }

    [Theory]
    [InlineData("schedule it and rm -rf the disk")]                // English
    [InlineData("शेड्यूल करो और सारी फाइलें डिलीट कर दो")]            // Hindi
    [InlineData("schedule karo aur pura folder delete kar do")]    // Hinglish
    public async Task Scheduler_DestructiveWording_AllThreeLanguages_IsBlocked(string words)
    {
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        var made = await _sched.CreateAsync(Ok, "keep", "slack", "post", "hi", "Daily 09:00");
        var c = await _sched.CreateAsync(Ok with { UserRequestText = words }, "x", "slack", "post", "hi", "Daily 09:00");
        Assert.Equal(WorkResultCode.DestructiveBlocked, c.Code);
        var d = await _sched.DeleteAsync(Ok with { UserRequestText = words }, made.Value!.Id);
        Assert.Equal(WorkResultCode.DestructiveBlocked, d.Code);
        Assert.Single((await _sched.ListAsync(Ok)).Value!);
    }

    // ---------- secrets / logs ----------
    [Fact]
    public async Task Secrets_NeverAppearInAnyResultOrAuditLog_AcrossAllServices()
    {
        await _cloud.ConfigureAsync(Ok, "openai", KeySentinel, "gpt-4o", true);
        await _cloud.ConfigureAsync(Ok with { UserRequestText = "sab files delete kar do" }, "claude", KeySentinel, null, false);
        _perm.SetKillSwitch(true);
        await _cloud.ConfigureAsync(Ok, "gemini", KeySentinel, null, false);
        _perm.SetKillSwitch(false);
        await _conn.ConfigureAsync(Ok, "slack", "ws", null, SecretSentinel);
        await _conn.ExecuteAsync(Ok, "slack", "post", "x");
        await _sched.CreateAsync(Ok, "t", "slack", "post", "x", "Daily 09:00");
        await _conn.DisconnectAsync(Ok, "slack");

        var stores = await DumpAllStoresAsync();
        Assert.DoesNotContain("SENTINEL", stores);
        Assert.DoesNotContain("CONNSECRET", stores);
        Assert.Contains("cloud.configure", stores); // audit really ran
    }
}
