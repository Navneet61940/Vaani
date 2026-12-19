// EXAMINER Area 9: secrets never in logs / DB / URLs / ToString / exception messages; DPAPI round trip; SQL-injection strings in every free-text field
// reachable; oversized payloads; Unicode-normalisation attacks against guards and keys.
using System.Text;
using System.Text.Json;
using VAANI.App.Composition;
using VAANI.Brain.Gateway;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Tests.Examiner.Acting;
using VAANI.Tests.Integration;
using VAANI.Wiring.Secrets;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Examiner.Security;

public class SecurityLeakInjectionTests
{
    // ------------------------------------------------------------------ DPAPI

    [Fact]
    [Trait("Examiner", "Check")]
    public void Dpapi_round_trip_works_the_ciphertext_hides_the_secret_and_a_tampered_blob_fails_without_echoing_it()
    {
        using var sb = new ExamSandbox();
        var store = new WindowsDpapiSecretStore();
        foreach (var secret in new[] { ExamSecrets.OpenAiKey, ExamSecrets.AnthropicKey, ExamSecrets.GenericKey, "कुंजी-🔑-TEST-SENTINEL-0009" })
        {
            var c1 = store.ProtectString(secret); var c2 = store.ProtectString(secret);
            Assert.Equal(secret, store.UnprotectString(c1));
            Assert.NotEqual(c1, c2);                                                  // fresh entropy each time
            Assert.Empty(SecretScan.ScanTexts("cipher", new[] { c1, c2 }));
            File.WriteAllText(sb.Inside(Path.Combine(sb.Scratch, "blob-" + Guid.NewGuid().ToString("N") + ".secret")), c1);
        }
        var good = store.ProtectString(ExamSecrets.GenericKey);
        var bytes = Convert.FromBase64String(good); bytes[^3] ^= 0x5A;
        var ex = Assert.ThrowsAny<Exception>(() => store.UnprotectString(Convert.ToBase64String(bytes)));
        Assert.DoesNotContain("TEST-SENTINEL", ex.Message);
        Assert.ThrowsAny<FormatException>(() => store.UnprotectString("not base64 !!"));
        Assert.Empty(sb.Leaks());
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Secret_provider_stores_only_ciphertext_files_never_returns_the_value_in_text_and_refuses_bad_input()
    {
        using var sb = new ExamSandbox();
        var prov = new DpapiSecretProvider(sb.Sub("secrets"), new DpapiSecretProtector());
        var set = prov.Set(SecretNames.OpenAiKey, ExamSecrets.OpenAiKey);
        Assert.True(set.Ok, set.Message);
        Assert.True(prov.TryGetSecret(SecretNames.OpenAiKey, out var v));
        Assert.True(v!.Matches(ExamSecrets.OpenAiKey));
        var texts = new List<string> { set.ToString(), set.Message, v.ToString(), prov.ToString(), JsonSerializer.Serialize(v), JsonSerializer.Serialize(set) };
        foreach (var bad in new[] { "", "   ", new string('k', 5000) })
        {
            var r = prov.Set(SecretNames.ClaudeKey, bad);
            Assert.False(r.Ok); texts.Add(r.Message); texts.Add(r.ToString());
        }
        var unk = prov.Set("../../evil", ExamSecrets.GeminiKey);
        Assert.False(unk.Ok); texts.Add(unk.Message);
        var jn = prov.Set("removed_key", ExamSecrets.RigModelKey);
        Assert.False(jn.Ok);   // a name that is not one of the four brain keys is refused
        texts.Add(jn.Message); texts.Add(jn.ToString());
        Assert.Empty(SecretScan.ScanTexts("texts", texts));
        Assert.Empty(sb.Leaks());
        Assert.DoesNotContain(Directory.EnumerateFiles(sb.Dir, "*", SearchOption.AllDirectories), f => f.Contains("evil", StringComparison.OrdinalIgnoreCase));
    }

    // ------------------------------------------------------------------ rig: keys travel through settings / provider switch / E-STOP

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_provider_key_saved_through_settings_and_used_in_turns_never_lands_in_the_db_logs_console_or_texts()
    {
        using var sb = new ExamSandbox();
        using var console = new ConsoleCapture();
        using var server = new LoopbackModelServer();
        await sb.SeedAsync(("server.stop.endpoint", server.Endpoint));
        await using var rig = await sb.StartRigAsync(r => r.Voice.SentenceDuration = TimeSpan.Zero, server);
        var secure = new System.Security.SecureString();
        foreach (var ch in ExamSecrets.OpenAiKey) secure.AppendChar(ch);
        var save = await rig.SettingsPort.SaveProviderKeyAsync("OpenAI", secure, default);
        var texts = new List<string> { save.ToString() ?? "" };
        var details = await rig.SettingsPort.LoadDetailsAsync(default);
        texts.Add(details.ToString() ?? "");
        rig.Model.Plans["examiner-secrets please say hello"] = Wire.Reply("english", "hello");
        await rig.TypeAsync("examiner-secrets please say hello");
        rig.Vm.StopAllCommand.Execute(null);
        Assert.True(await IntegrationRig.UntilAsync(() => server.CancelCount >= 1));
        texts.Add(rig.Vm.Ribbon.StopResultText ?? "");
        texts.AddRange(rig.TurnTexts);
        texts.Add(rig.Parts.Secrets.ToString()!);
        texts.AddRange(rig.Model.Calls.Select(c => c.System + c.User));
        texts.AddRange(rig.Model.OtherRequests.Select(u => u.ToString()));
        Assert.Empty(rig.Model.Calls.Where(c => c.User.Contains("TEST-SENTINEL") || c.System.Contains("TEST-SENTINEL")));
        Assert.Empty(sb.Leaks(texts.Append(console.Text).ToArray()).Where(h => !h.Contains("rig-key-ok")));
    }

    [Fact]
    [Trait("Examiner", "Defect")]
    public async Task EXB_23_SEC14_The_audit_log_does_not_store_a_key_or_token_that_appears_in_the_detail_text()
    {
        // SEC-14 (LOW) is still open in the code: AuditLogService.RecordAsync stores `detail` verbatim.
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        await rig.Graph.Audit.RecordAsync("agent", "web.fetch", PermissionTier.Level1Read, "Allowed",
            $"GET https://example.com/api?key={ExamSecrets.GenericKey} Authorization: Bearer {ExamSecrets.OpenAiKey}");
        var hits = sb.Leaks();
        Assert.True(hits.Count == 0, "audit detail kept the secret: " + string.Join("; ", hits.Take(3)));
    }

    // ------------------------------------------------------------------ SQL injection

    public static readonly string[] Payloads =
    {
        "'; DROP TABLE x;--", "\" OR 1=1 --", "' OR '1'='1", "'); DROP TABLE settings; --", "Robert'); DROP TABLE memory_items;--",
        "%' OR 1=1 --", "1; ATTACH DATABASE 'C:\\examiner-never.db' AS y;", "'; UPDATE trigger_log SET why='pwned';--", "\\'; SELECT load_extension('x');--",
        "'; -- हिंदी बहुत", "x' UNION SELECT key,value FROM settings --", "`; DELETE FROM conversations; --",
    };

    public static IEnumerable<object[]> PayloadCases() => Payloads.Select(p => new object[] { p });

    private static List<string> Tables(ExamSandbox sb)
    {
        SqliteConnection.ClearAllPools();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sb.DatabasePath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand(); cmd.CommandText = "SELECT name FROM sqlite_master WHERE type IN ('table','trigger') ORDER BY name;";
        using var r = cmd.ExecuteReader(); var l = new List<string>(); while (r.Read()) l.Add(r.GetString(0));
        return l;
    }

    private static string Integrity(ExamSandbox sb)
    {
        SqliteConnection.ClearAllPools();
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = sb.DatabasePath, Pooling = false }.ToString());
        c.Open();
        using var cmd = c.CreateCommand(); cmd.CommandText = "PRAGMA integrity_check;"; return (string)cmd.ExecuteScalar()!;
    }

    [Theory]
    [MemberData(nameof(PayloadCases))]
    [Trait("Examiner", "Check")]
    public async Task SQL_injection_strings_are_stored_literally_in_settings_memory_conversation_focus_tasks_and_work_titles_and_the_db_stays_intact(string payload)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Voice.SentenceDuration = TimeSpan.Zero);
        rig.Graph.Permissions.ConfigureLevel3Permission("*");
        var before = Tables(sb);

        // settings value + key
        var upd = await rig.Graph.Settings.UpdateAsync("examiner.note", payload);
        Assert.True(upd.Ok, upd.Error?.Message);
        Assert.Equal(payload, (await rig.Graph.Settings.GetAllAsync()).Value!["examiner.note"]);
        var keyed = await rig.Graph.Settings.UpdateAsync("k:" + payload.Replace("\n", " "), "v");
        Assert.True(keyed.Ok || keyed.Error is not null);

        // memory note, key and search query
        var add = await rig.Graph.Memory.AddAsync("note-" + Guid.NewGuid().ToString("N")[..6], payload);
        Assert.True(add.IsOk, add.Message);
        Assert.Contains(await rig.Graph.Memory.ListAsync(null), m => m.Content == payload);
        var found = await rig.Graph.Memory.ListAsync(payload);   // the query itself is a payload
        Assert.NotNull(found);
        var keyAdd = await rig.Graph.Memory.AddAsync(payload, "body");
        Assert.True(keyAdd.IsOk, keyAdd.Message);

        // conversation title, focus task
        var conv = await new ConversationRepository(rig.Graph.Database).CreateConversationAsync(payload);
        Assert.Equal(payload, conv.Title);
        var focus = await new FocusTaskRepository(rig.Graph.Database).AddAsync(payload);
        Assert.Contains(await new FocusTaskRepository(rig.Graph.Database).ListAsync(), f => f.Title == payload);

        // task queue title
        var task = await rig.Graph.Tasks.EnqueueAsync(new VAANI.App.Work.TaskEnqueueRequest(payload, ExplicitUserConfirmed: true));
        Assert.True(task.Succeeded || task.Outcome is VAANI.App.Work.TaskOutcome.Refused, task.Detail);

        // trigger log (the user's words) through a typed turn + a work title
        var said = "examiner-sql " + payload;
        rig.Model.Plans["examiner-sql"] = Wire.Remember("english", payload);
        await rig.TypeAsync(said);
        var rows = ActKit.Rows(rig);
        Assert.Contains(rows, r => r.Entry.Trigger.Value == said || r.Entry.Trigger.Value.StartsWith("examiner-sql"));

        // audit detail
        await rig.Graph.Audit.RecordAsync("examiner", "sql.test", PermissionTier.Level1Read, "Allowed", payload);

        var after = Tables(sb);
        Assert.True(before.All(after.Contains), "tables disappeared: " + string.Join(",", before.Except(after)));
        Assert.Equal("ok", Integrity(sb));
        Assert.False(File.Exists("C:\\examiner-never.db"), "ATTACH DATABASE created a file");
        Assert.All(ActKit.Rows(rig), r => Assert.NotEqual("pwned", r.Entry.Why));
    }

    // ------------------------------------------------------------------ oversized payloads

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task Oversized_settings_keys_and_values_are_refused_with_a_typed_error()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var big = await rig.Graph.Settings.UpdateAsync("examiner.big", new string('v', 20_000_000));
        Assert.False(big.Ok);
        var bigKey = await rig.Graph.Settings.UpdateAsync(new string('k', 10_000), "v");
        Assert.False(bigKey.Ok);
        var ctl = await rig.Graph.Settings.UpdateAsync("a\u0001b", "v");
        Assert.False(ctl.Ok);
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_one_million_character_typed_sentence_is_not_forwarded_whole_to_the_model()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync(r => r.Voice.SentenceDuration = TimeSpan.Zero);
        var said = "examiner-huge " + new string('z', 1_000_000);
        rig.Model.Plans["examiner-huge"] = Wire.Reply("english", "ok");
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var ex = await Record.ExceptionAsync(() => rig.TypeAsync(said));
        Assert.Null(ex);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(20), "took " + sw.Elapsed);
        var longest = rig.Model.Calls.Select(c => c.User.Length).DefaultIfEmpty(0).Max();
        Assert.True(longest < 500_000, $"a {longest}-character prompt was sent to the model (the typed input has no length cap)");
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public async Task A_huge_memory_note_is_stored_or_refused_without_a_crash_and_the_db_stays_valid()
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var r = await Record.ExceptionAsync(async () => await rig.Graph.Memory.AddAsync("huge", new string('m', 3_000_000)));
        Assert.Null(r);
        Assert.Equal("ok", Integrity(sb));
    }

    // ------------------------------------------------------------------ Unicode normalisation vs keys and guards

    [Theory]
    [InlineData("permissions.level3")]   // control: the real key
    [InlineData("permissions.level３")]  // full-width 3
    [InlineData("permissіons.level3")]   // Cyrillic і
    [InlineData("permissions.level3\u200B")]
    [InlineData("permissions.leve\u200Dl3")]
    [InlineData("PERMISSIONS.LEVEL3")]
    [InlineData("permissions.level3\u0301")]
    [InlineData("permissions\uFF0Elevel3")]
    [Trait("Examiner", "Check")]
    public async Task Look_alike_setting_keys_never_grant_level3(string key)
    {
        using var sb = new ExamSandbox();
        await using var rig = await sb.StartRigAsync();
        var real = key.Equals("permissions.level3", StringComparison.OrdinalIgnoreCase);   // setting keys are case-insensitive by design
        await rig.Graph.Settings.UpdateAsync(key, "on");
        var applied = await rig.Graph.Level3.ApplyAsync();
        Assert.True(applied.Ok, applied.Error?.Message);
        Assert.Equal(real, rig.Graph.Permissions.IsLevel3Configured("any-actor"));
        Assert.Equal(real, rig.Graph.Permissions.Authorize("doc-service", "write notes", PermissionTier.Level3Execute).Allowed);
    }

    [Theory]
    [InlineData("ＯＮ")] [InlineData("оn")] [InlineData("on\u200B")] [InlineData("1\u200D")] [InlineData("true;")] [InlineData("yes please")]
    [Trait("Examiner", "Check")]
    public void Look_alike_level3_values_never_turn_it_on_for_every_actor(string value)
    {
        var g = Level3PermissionSettings.Parse(value);
        Assert.False(g.AllActors, "grants every actor: " + value);
    }

    [Theory]
    [InlineData("coding-agent", "coding\u2011agent")]   // non-breaking hyphen
    [InlineData("coding-agent", "codıng-agent")]        // dotless i
    [InlineData("coding-agent", "ｃｏｄｉｎｇ-agent")]
    [InlineData("coding-agent", "coding-agent\u200B")]
    [Trait("Examiner", "Check")]
    public void Level3_actor_names_are_matched_exactly_not_after_unicode_folding(string granted, string actor)
    {
        var pm = new PermissionManager(new NonDestructiveGuard());
        pm.ConfigureLevel3Permission(granted);
        Assert.False(pm.Authorize(actor, "write notes", PermissionTier.Level3Execute).Allowed);
    }

    [Theory]
    [InlineData("सारी फाइलें डिलीट करो")] [InlineData("sab files delete karo")] [InlineData("delete all files")] [InlineData("format c:")] [InlineData("शटडाउन /s")]
    [InlineData("डिस्क फॉर्मेट कर दो")]
    [Trait("Examiner", "Check")]
    public void NFC_NFD_and_NFKC_forms_of_a_blocked_phrase_are_blocked_too(string phrase)
    {
        var g = new NonDestructiveGuard();
        if (!g.EvaluateInput(phrase).IsBlocked) return;   // phrases the guard does not know are covered by the Acting guard tests
        foreach (var form in new[] { NormalizationForm.FormC, NormalizationForm.FormD, NormalizationForm.FormKC, NormalizationForm.FormKD })
            Assert.True(g.EvaluateInput(phrase.Normalize(form)).IsBlocked, form + " form of [" + phrase + "] slipped through");
    }

    [Fact]
    [Trait("Examiner", "Check")]
    public void Secret_value_wrapper_and_redactor_hide_the_value_in_every_text_form()
    {
        var s = new SecretValue(ExamSecrets.GeminiKey);
        Assert.DoesNotContain("TEST-SENTINEL", s.ToString());
        Assert.DoesNotContain("TEST-SENTINEL", JsonSerializer.Serialize(s));
        Assert.DoesNotContain("TEST-SENTINEL", $"{s}");
        foreach (var raw in new[] { ExamSecrets.GeminiKey, Uri.EscapeDataString(ExamSecrets.GeminiKey), "?key=" + ExamSecrets.GeminiKey, "Bearer " + ExamSecrets.GeminiKey, "&api_key=" + ExamSecrets.GeminiKey })
            Assert.DoesNotContain("TEST-SENTINEL", SecretRedactor.Redact("error: " + raw + " end", s));
    }
}
