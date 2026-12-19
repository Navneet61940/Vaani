using VAANI.App.Core; using VAANI.Storage; using VAANI.Wiring;
using Xunit;
namespace VAANI.Tests.Config;

public sealed class VaaniConfigFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-cfg-" + Guid.NewGuid().ToString("N"));
    public VaaniConfigFileTests() { Directory.CreateDirectory(_dir); VaaniConfigFile.ResetForTests(); }
    public void Dispose() { VaaniConfigFile.ResetForTests(); try { Directory.Delete(_dir, true); } catch (IOException) { } }

    private SettingsService Store() { var db = new VaaniDatabase(Path.Combine(_dir, "k.db")); db.InitializeAsync().GetAwaiter().GetResult(); return new SettingsService(new SettingsRepository(db)); }
    private string Write(string json) { var p = Path.Combine(_dir, "vaani-config.json"); File.WriteAllText(p, json); return p; }

    [Fact]
    public async Task Absent_settings_are_seeded_and_a_value_the_person_set_is_never_overwritten()
    {
        var s = Store(); await s.UpdateAsync("conversation.language", "hi");
        var p = Write("{\"version\":1,\"settings\":{\"conversation.language\":\"en\",\"live.docs.keep\":\"off\"},\"tuning\":{}}");
        var written = await VaaniConfigFile.ApplyAsync(s, p);
        Assert.Equal(new[] { "live.docs.keep" }, written);
        var all = (await s.GetAllAsync()).Value!;
        Assert.Equal("hi", all["conversation.language"]); Assert.Equal("off", all["live.docs.keep"]);
    }

    [Fact]
    public async Task The_same_version_is_seeded_once_a_removed_key_stays_removed_a_new_version_adds_new_keys()
    {
        var s = Store();
        var p = Write("{\"version\":1,\"settings\":{\"a.b\":\"1\"}}");
        Assert.Single(await VaaniConfigFile.ApplyAsync(s, p));
        Assert.Empty(await VaaniConfigFile.ApplyAsync(s, p));
        p = Write("{\"version\":2,\"settings\":{\"a.b\":\"1\",\"c.d\":\"2\"}}");
        Assert.Equal(new[] { "c.d" }, (await VaaniConfigFile.ApplyAsync(s, p)).ToArray());   // a.b is already there
    }

    [Fact]
    public async Task Tuning_comes_from_the_file_and_a_real_environment_variable_wins_and_a_broken_file_changes_nothing()
    {
        var s = Store();
        await VaaniConfigFile.ApplyAsync(s, Write("{\"version\":1,\"tuning\":{\"VAANI_TEST_TUNE_X\":\"7\"}}"));
        Assert.Equal("7", VaaniConfigFile.Tune("VAANI_TEST_TUNE_X"));
        Environment.SetEnvironmentVariable("VAANI_TEST_TUNE_X", "9");
        try { Assert.Equal("9", VaaniConfigFile.Tune("VAANI_TEST_TUNE_X")); } finally { Environment.SetEnvironmentVariable("VAANI_TEST_TUNE_X", null); }
        Assert.Empty(await VaaniConfigFile.ApplyAsync(s, Write("{ not json")));
        Assert.Empty(await VaaniConfigFile.ApplyAsync(s, Path.Combine(_dir, "missing.json")));
    }

    [Fact]
    public void The_shipped_config_file_parses_and_holds_no_secret()
    {
        var p = Path.Combine(AppContext.BaseDirectory, "vaani-config.json");
        var repo = FindUp("installer", "vaani-config.json");
        var r = VaaniConfigFile.Read(repo);
        Assert.NotNull(r); Assert.DoesNotContain("conversation.language", r!.Value.Settings.Keys); Assert.DoesNotContain("ui.language", r.Value.Settings.Keys); Assert.Equal("off", r.Value.Settings["live.docs.keep"]);
        var text = File.ReadAllText(repo).ToLowerInvariant();
        foreach (var bad in new[] { "password", "secret", "token", "apikey", "api_key" }) Assert.DoesNotContain(bad, text.Replace("no secrets", ""));
    }

    private static string FindUp(string folder, string file)
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, folder, file))) return Path.Combine(d.FullName, folder, file);
        throw new FileNotFoundException(file);
    }
}
