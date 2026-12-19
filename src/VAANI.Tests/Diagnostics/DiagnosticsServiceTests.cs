// The diagnostics zip: entries, manifest sha256, re-redacted logs, support gating, the self-check that blocks a planted secret and deletes the zip, health aggregation.
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using VAANI.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class DiagnosticsServiceTests : IDisposable
{
    private sealed class FakeProbe : IDiagnosticProbe
    {
        private readonly Func<ProbeContext, ProbeResult> _run;
        public FakeProbe(string name, Func<ProbeContext, ProbeResult> run) { Name = name; _run = run; }
        public string Name { get; }
        public Task<ProbeResult> RunAsync(ProbeContext c, CancellationToken ct) => Task.FromResult(_run(c));
    }

    private readonly TempDir _t = new();
    public DiagnosticsServiceTests() => SupportMode.Set(null);
    public void Dispose() { SupportMode.Set(null); _t.Dispose(); }

    private string Logs => _t.File("logs");

    private static ProbeResult Ok(string entry, JsonNode data, params HealthItem[] health) => new(entry, data, health, 1);

    private DiagnosticsService Service(DiagnosticsRegistry reg, RollingJsonLogWriter? w = null) =>
        new(reg, new DiagnosticsServiceOptions { LogsDirectory = Logs, Writer = w, AppVersion = "9.9.9-test" });

    private static DiagnosticsRegistry Registry(params IDiagnosticProbe[] probes) { var r = new DiagnosticsRegistry(); foreach (var p in probes) r.Add(p); return r; }

    private void WriteLog(string name, params string[] lines) { Directory.CreateDirectory(Logs); File.WriteAllLines(Path.Combine(Logs, name), lines); }

    private static Dictionary<string, byte[]> ReadZip(string path)
    {
        using var z = ZipFile.OpenRead(path);
        return z.Entries.ToDictionary(e => e.FullName, e => { using var s = e.Open(); using var ms = new MemoryStream(); s.CopyTo(ms); return ms.ToArray(); });
    }

    private static string Text(byte[] b) => Encoding.UTF8.GetString(b);

    [Fact]
    public async Task The_zip_holds_every_probe_json_health_readme_manifest_and_the_logs()
    {
        WriteLog("vaani-20261213-100000-1.jsonl", "{\"ev\":\"app.start\"}", "{\"ev\":\"stt.call\",\"f\":{\"transcribe_ms\":2100}}");
        var reg = Registry(new FakeProbe("system", _ => Ok("system.json", new JsonObject { ["cpu"] = "test cpu" }, new HealthItem("memory", HealthStatus.Green, "health.memory.title", "fine"))),
                           new FakeProbe("network", _ => Ok("network.json", new JsonObject { ["host"] = "model.example", ["tcp"] = true })));
        var zip = _t.File(Path.Combine("out", "diag.zip"));
        var r = await Service(reg).ExportAsync(new ExportOptions(zip));
        Assert.True(r.Ok, r.Error); Assert.Equal(zip, r.ZipPath); Assert.True(r.ZipBytes > 0); Assert.Empty(r.Blocked);
        var entries = ReadZip(zip);
        Assert.Equal(new[] { "README.txt", "health.json", "logs/vaani-20261213-100000-1.jsonl", "manifest.json", "network.json", "system.json" }, entries.Keys.OrderBy(k => k, StringComparer.Ordinal).ToArray());
        Assert.Equal(entries.Keys.OrderBy(k => k).ToArray(), r.Entries.OrderBy(k => k).ToArray());
        Assert.Equal("test cpu", JsonNode.Parse(Text(entries["system.json"]))!["cpu"]!.GetValue<string>());
        var health = JsonNode.Parse(Text(entries["health.json"]))!.AsArray();
        Assert.Equal("memory", health[0]!["id"]!.GetValue<string>());
        Assert.Contains("stt.call", Text(entries["logs/vaani-20261213-100000-1.jsonl"]));
        Assert.False(File.Exists(zip + ".partial"));
    }

    [Fact]
    public async Task The_manifest_lists_every_other_entry_with_its_real_size_and_sha256()
    {
        WriteLog("vaani-20261213-100000-1.jsonl", "{\"ev\":\"x\"}");
        var reg = Registry(new FakeProbe("system", _ => Ok("system.json", new JsonObject { ["a"] = 1 })));
        var zip = _t.File("m.zip");
        Assert.True((await Service(reg).ExportAsync(new ExportOptions(zip))).Ok);
        var entries = ReadZip(zip);
        var manifest = JsonNode.Parse(Text(entries["manifest.json"]))!;
        Assert.Equal("9.9.9-test", manifest["vaani_version"]!.GetValue<string>());
        var listed = manifest["entries"]!.AsArray();
        Assert.Equal(entries.Count - 1, listed.Count);   // everything except the manifest itself
        foreach (var e in listed)
        {
            var name = e!["name"]!.GetValue<string>();
            Assert.Equal(entries[name].Length, e["size"]!.GetValue<int>());
            Assert.Equal(Convert.ToHexString(SHA256.HashData(entries[name])).ToLowerInvariant(), e["sha256"]!.GetValue<string>());
        }
    }

    [Fact]
    public async Task The_readme_is_english_and_hinglish_and_states_what_is_not_inside()
    {
        var zip = _t.File("r.zip");
        Assert.True((await Service(Registry()).ExportAsync(new ExportOptions(zip))).Ok);
        var readme = Text(ReadZip(zip)["README.txt"]);
        Assert.Contains("ENGLISH", readme); Assert.Contains("HINGLISH", readme);
        Assert.Contains("NOT inside", readme); Assert.Contains("KABHI nahi", readme);
        Assert.Contains("recognised text (support mode): not included", readme);
        Assert.Contains("voice recordings (support mode): not included", readme);
    }

    [Fact]
    public async Task Logs_are_redacted_again_on_export_even_when_a_secret_was_in_the_file()
    {
        WriteLog("vaani-20261213-100000-1.jsonl", "{\"ev\":\"old.line\",\"f\":{\"m\":\"x " + Sentinels.CfAuthorization + " y " + Sentinels.Email + "\"}}");
        var zip = _t.File("rl.zip");
        var r = await Service(Registry()).ExportAsync(new ExportOptions(zip));
        Assert.True(r.Ok, r.Error);
        var all = string.Join("\n", ReadZip(zip).Where(e => e.Key.EndsWith(".jsonl")).Select(e => Text(e.Value)));
        foreach (var f in Sentinels.Fragments) Assert.DoesNotContain(f, all);
        Assert.Contains("old.line", all);
    }

    [Fact]
    public async Task A_planted_secret_in_a_probe_is_redacted_before_it_is_written()
    {
        var reg = Registry(new FakeProbe("settings", _ => Ok("settings.json", new JsonObject { ["note"] = "value " + Sentinels.BearerKey, ["mail"] = Sentinels.Email })));
        var zip = _t.File("p.zip");
        var r = await Service(reg).ExportAsync(new ExportOptions(zip));
        Assert.True(r.Ok, r.Error);
        var text = Text(ReadZip(zip)["settings.json"]);
        foreach (var f in Sentinels.Fragments) Assert.DoesNotContain(f, text);
    }

    [Fact]
    public async Task The_self_check_blocks_a_secret_that_slipped_through_and_deletes_the_zip()
    {
        // an extra redactor that undoes the redaction is the worst case: the built-in rules cleaned the text, then a bug put a secret back
        Func<string, string> bug = s => s.Replace("[jwt]", Sentinels.Jwt);
        LogRedaction.AddRedactor(bug);
        try
        {
            var reg = Registry(new FakeProbe("settings", _ => Ok("settings.json", new JsonObject { ["note"] = "x " + Sentinels.Jwt })));
            var zip = _t.File("blocked.zip");
            var r = await Service(reg).ExportAsync(new ExportOptions(zip));
            Assert.False(r.Ok);
            Assert.Null(r.ZipPath);
            Assert.False(File.Exists(zip)); Assert.False(File.Exists(zip + ".partial"));   // the zip is deleted
            var f = Assert.Single(r.Blocked.Where(b => b.Entry == "settings.json"));
            Assert.Equal("jwt", f.Rule); Assert.True(f.Line > 0);
            Assert.Contains("self-check", r.Error);
            foreach (var x in r.Blocked) Assert.DoesNotContain("eyJ", x.Entry + x.Rule);   // a finding never carries the value
        }
        finally { LogRedaction.RemoveRedactor(bug); }
    }

    [Fact]
    public void ZipRedactionCheck_reports_entry_rule_and_line_and_skips_wav_content()
    {
        var path = _t.File("c.zip");
        using (var z = ZipFile.Open(path, ZipArchiveMode.Create))
        {
            void Add(string n, string c) { using var s = z.CreateEntry(n).Open(); var b = Encoding.UTF8.GetBytes(c); s.Write(b, 0, b.Length); }
            Add("ok.txt", "nothing here\njust text");
            Add("bad.jsonl", "fine\n" + Sentinels.CfAccessToken + "\nfine again");
            Add("support/voice-takes/take-1.wav", "RIFF" + Sentinels.Jwt);
        }
        var found = ZipRedactionCheck.Check(path);
        Assert.All(found, f => Assert.Equal(("bad.jsonl", 2), (f.Entry, f.Line)));   // only the bad line of the bad entry; ok.txt and the .wav are clean
        Assert.Contains(found, f => f.Rule == "cf_access_token");
        Assert.DoesNotContain(found, f => f.Entry != "bad.jsonl");
    }

    [Fact]
    public async Task Support_text_lines_are_left_out_unless_the_person_ticked_the_box()
    {
        var plain = "{\"ev\":\"stt.call\",\"f\":{\"result_chars\":11}}";
        var text = "{\"ev\":\"stt.text\",\"support\":true,\"text\":{\"recognised\":\"open notepad please\"}}";
        WriteLog("vaani-20261213-100000-1.jsonl", plain, text);
        var svc = Service(Registry());
        Assert.True(svc.PlanExport().HasSupportText);

        var off = _t.File("off.zip");
        Assert.True((await svc.ExportAsync(new ExportOptions(off))).Ok);
        var offEntries = ReadZip(off);
        Assert.DoesNotContain("open notepad please", string.Join("\n", offEntries.Values.Select(Text)));
        Assert.DoesNotContain(DiagnosticsService.SupportTextEntry, offEntries.Keys);
        Assert.Contains("stt.call", Text(offEntries["logs/vaani-20261213-100000-1.jsonl"]));

        var on = _t.File("on.zip");
        Assert.True((await svc.ExportAsync(new ExportOptions(on, IncludeSupportText: true))).Ok);
        var onEntries = ReadZip(on);
        Assert.Contains("open notepad please", Text(onEntries["logs/vaani-20261213-100000-1.jsonl"]));
        Assert.Contains("open notepad please", Text(onEntries[DiagnosticsService.SupportTextEntry]));
        Assert.DoesNotContain("stt.call", Text(onEntries[DiagnosticsService.SupportTextEntry]));
        Assert.Contains("INCLUDED", Text(onEntries["README.txt"]));
    }

    [Fact]
    public async Task Voice_takes_are_included_only_when_support_mode_is_on_and_the_box_is_ticked()
    {
        var takes = Path.Combine(Logs, "voice-takes");
        Directory.CreateDirectory(takes);
        File.WriteAllBytes(Path.Combine(takes, "take-20261213-100000-000-1-t-abc.wav"), VoiceTakeStore.WavBytes(new short[1600]));
        var svc = Service(Registry());
        Assert.Equal(1, svc.PlanExport().VoiceTakes);

        var ticked = _t.File("ticked.zip");
        Assert.True((await svc.ExportAsync(new ExportOptions(ticked, IncludeVoiceTakes: true))).Ok);   // support mode OFF: nothing is added
        Assert.DoesNotContain(ReadZip(ticked).Keys, k => k.StartsWith("support/voice-takes/"));

        SupportMode.Set(DateTimeOffset.UtcNow.AddHours(1));
        var unticked = _t.File("unticked.zip");
        Assert.True((await svc.ExportAsync(new ExportOptions(unticked, IncludeVoiceTakes: false))).Ok);
        Assert.DoesNotContain(ReadZip(unticked).Keys, k => k.StartsWith("support/voice-takes/"));

        var both = _t.File("both.zip");
        Assert.True((await svc.ExportAsync(new ExportOptions(both, IncludeVoiceTakes: true))).Ok);
        var e = ReadZip(both);
        Assert.Contains("support/voice-takes/take-20261213-100000-000-1-t-abc.wav", e.Keys);
        Assert.Contains("1 take(s) included", Text(e["README.txt"]));
        Assert.True(svc.PlanExport().SupportModeOn);
    }

    [Fact]
    public async Task A_probe_that_throws_or_times_out_becomes_an_amber_probe_error_and_the_export_still_succeeds()
    {
        var reg = Registry(new FakeProbe("boom", _ => throw new InvalidOperationException("probe bug " + Sentinels.BearerKey)),
                           new FakeProbe("fine", _ => Ok("fine.json", new JsonObject { ["a"] = 1 })));
        var svc = Service(reg);
        var zip = _t.File("e.zip");
        var r = await svc.ExportAsync(new ExportOptions(zip));
        Assert.True(r.Ok, r.Error);
        var entries = ReadZip(zip);
        Assert.Contains("boom.json", entries.Keys);
        Assert.DoesNotContain("SENTINEL", Text(entries["boom.json"]) + Text(entries["health.json"]));
        var health = await svc.RunHealthCheckAsync();
        var item = Assert.Single(health.Where(h => h.Id == "probe_error"));
        Assert.Equal(HealthStatus.Amber, item.Status); Assert.Contains("boom", item.Detail);
    }

    [Fact]
    public async Task The_health_check_runs_the_probes_with_ForExport_false_and_the_export_with_true()
    {
        var seen = new List<bool>();
        var reg = Registry(new FakeProbe("a", c => { lock (seen) seen.Add(c.ForExport); return Ok("a.json", new JsonObject()); }));
        var svc = Service(reg);
        await svc.RunHealthCheckAsync();
        await svc.ExportAsync(new ExportOptions(_t.File("x.zip")));
        Assert.Equal(new[] { false, true }, seen);
    }

    [Fact]
    public async Task Bad_output_paths_fail_honestly_without_a_zip()
    {
        var svc = Service(Registry());
        var r = await svc.ExportAsync(new ExportOptions(""));
        Assert.False(r.Ok); Assert.Null(r.ZipPath); Assert.NotNull(r.Error);
        var r2 = await svc.ExportAsync(new ExportOptions(_t.File("not-a-zip.txt")));
        Assert.False(r2.Ok); Assert.Contains(".zip", r2.Error);
        Assert.Empty(Directory.GetFiles(_t.Path, "*.txt"));
    }

    [Fact]
    public async Task The_plan_lists_entries_and_log_sizes_and_an_existing_zip_is_replaced()
    {
        WriteLog("vaani-20261213-100000-1.jsonl", "{\"ev\":\"a\"}", "{\"ev\":\"b\"}");
        var reg = Registry(new FakeProbe("system", _ => Ok("system.json", new JsonObject())));
        var svc = Service(reg);
        var plan = svc.PlanExport();
        Assert.Contains("system.json", plan.Entries); Assert.Contains("logs/vaani-20261213-100000-1.jsonl", plan.Entries); Assert.Contains("manifest.json", plan.Entries);
        Assert.Equal(1, plan.LogFiles); Assert.True(plan.LogBytes > 0); Assert.False(plan.HasSupportText); Assert.False(plan.SupportModeOn);
        var zip = _t.File("again.zip"); File.WriteAllText(zip, "old");
        Assert.True((await svc.ExportAsync(new ExportOptions(zip))).Ok);
        Assert.Contains("README.txt", ReadZip(zip).Keys);
    }

    [Fact]
    public async Task The_log_level_can_be_changed_through_the_service()
    {
        using var w = new RollingJsonLogWriter(Logs);
        var svc = Service(Registry(), w);
        svc.MinLevel = KLogLevel.Debug;
        Assert.Equal(KLogLevel.Debug, w.MinLevel); Assert.Equal(KLogLevel.Debug, svc.MinLevel);
        Assert.Equal(Logs, svc.LogFolder);
        w.Write(KLogLevel.Debug, "dbg"); await w.FlushAsync();
        Assert.Contains("dbg", LogFiles.AllText(Logs));
    }
}
