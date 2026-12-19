// voicemic set up by the installer: the install check (venv / model / cached engine library), the setup result file the installer writes
// (state only), the voicemic_setup health item, the one-time "Use the live speech engine (voicemic)?" question (Settings view-model and the chat
// note), and the OFFLINE setup script run for real in a sandbox profile with a small fake payload (no UAC, no winget, no registry, no network).
using System.Diagnostics;
using System.IO;
using VAANI.Diagnostics;
using VAANI.Native.Stt.VoiceMic;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Diagnostics;
using VAANI.Tests.Shell.ViewModels;
using VAANI.Wiring.Diagnostics;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.Native.Stt.VoiceMic;

public class VoiceMicInstallCheckTests
{
    internal static void MakeInstall(string profile, bool venv = true, bool model = true, bool engine = true, long engineBytes = 2_068_480)
    {
        if (venv) { var p = VoiceMicInstall.VenvPython(profile); Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, new byte[16]); }
        if (model) { var m = VoiceMicInstall.Model(profile); Directory.CreateDirectory(Path.GetDirectoryName(m)!); File.WriteAllBytes(m, new byte[2 * 1024 * 1024]); }
        if (engine)
        {
            var d = Path.Combine(profile, ".cache", "cactus", "engine", "4.2.2", "7a7cdaecce37d83bea9060a1b8be81daba02c00c");
            Directory.CreateDirectory(d); File.WriteAllBytes(Path.Combine(d, "libcactus.dll"), new byte[engineBytes]);
        }
    }

    [Fact]
    public void An_empty_profile_is_not_installed_and_names_the_first_missing_part()
    {
        using var t = new TempDir();
        var s = VoiceMicInstall.Check(t.Path, xdgCacheHome: "");
        Assert.False(s.IsComplete);
        Assert.Equal("venv", s.Missing);
    }

    [Fact]
    public void Venv_model_and_cached_engine_library_make_it_complete()
    {
        using var t = new TempDir();
        MakeInstall(t.Path);
        var s = VoiceMicInstall.Check(t.Path, xdgCacheHome: "");
        Assert.True(s.IsComplete);
        Assert.Null(s.Missing);
    }

    [Theory]
    [InlineData(false, true, true, "venv")]
    [InlineData(true, false, true, "model")]
    [InlineData(true, true, false, "engine_library")]
    public void Each_missing_part_is_named(bool venv, bool model, bool engine, string missing)
    {
        using var t = new TempDir();
        MakeInstall(t.Path, venv, model, engine);
        Assert.Equal(missing, VoiceMicInstall.Check(t.Path, xdgCacheHome: "").Missing);
    }

    [Fact]
    public void A_cut_off_engine_library_or_model_does_not_count()
    {
        using var t = new TempDir();
        MakeInstall(t.Path, engineBytes: 100);
        Assert.False(VoiceMicInstall.EngineLibraryCached(t.Path, ""));
        File.WriteAllBytes(VoiceMicInstall.Model(t.Path), new byte[10]);
        Assert.Equal("model", VoiceMicInstall.Check(t.Path, "").Missing);
    }

    [Fact]
    public void XDG_CACHE_HOME_is_followed_like_pythons_cactus_package()
    {
        using var t = new TempDir();
        var xdg = Path.Combine(t.Path, "xdg");
        var d = Path.Combine(xdg, "cactus", "engine", "9.9.9", "rev");
        Directory.CreateDirectory(d); File.WriteAllBytes(Path.Combine(d, "libcactus.dll"), new byte[100_000]);
        Assert.True(VoiceMicInstall.EngineLibraryCached(t.Path, xdg));
        Assert.False(VoiceMicInstall.EngineLibraryCached(t.Path, ""));
    }
}

public class VoiceMicSetupResultTests
{
    [Fact]
    public void No_file_means_the_setup_never_ran()
    {
        using var t = new TempDir();
        Assert.Null(VoiceMicSetupResult.Read(t.File("voicemic-setup-result.json")));
    }

    [Fact]
    public void The_script_format_is_read()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File("r.json"), "{\"state\":\"failed\",\"step\":\"pip\",\"exit_code\":13,\"at\":\"2026-12-13T13:36:04Z\",\"source\":\"installer\"}");
        var r = VoiceMicSetupResult.Read(t.File("r.json"))!;
        Assert.Equal(("failed", "pip", 13, "2026-12-13T13:36:04Z", "installer"), (r.State, r.Step, r.ExitCode, r.At, r.Source));
        Assert.False(r.IsOk);
    }

    [Fact]
    public void The_installer_format_with_local_time_and_a_bom_is_read()
    {
        using var t = new TempDir();
        File.WriteAllText(t.File("r.json"), "{\"state\":\"skipped\",\"step\":\"uac_declined\",\"exit_code\":1223,\"at\":\"2026-12-13T19:01:02\",\"source\":\"installer\"}", new System.Text.UTF8Encoding(true));
        var r = VoiceMicSetupResult.Read(t.File("r.json"))!;
        Assert.Equal("skipped", r.State); Assert.Equal("uac_declined", r.Step); Assert.Equal(1223, r.ExitCode);
    }

    [Theory]
    [InlineData("{\"state\":\"ok\",\"step\":\"C:\\\\Users\\\\someone\\\\secret\",\"exit_code\":0}", "ok", "unknown")]   // a path in the step is never passed through
    [InlineData("{\"state\":\"hacked\",\"step\":\"pip\"}", "unreadable", "unknown")]
    [InlineData("not json at all", "unreadable", "unknown")]
    [InlineData("[1,2,3]", "unreadable", "unknown")]
    public void Anything_else_is_reduced_to_a_known_state(string content, string state, string step)
    {
        using var t = new TempDir();
        File.WriteAllText(t.File("r.json"), content);
        var r = VoiceMicSetupResult.Read(t.File("r.json"))!;
        Assert.Equal(state, r.State); Assert.Equal(step, r.Step);
    }
}

public class VoiceMicSetupHealthTests
{
    private static readonly ProbeContext Ctx = new(TimeSpan.FromSeconds(10), ForExport: false);
    private static VoiceMicHealthProbe Probe(string engine, VoiceMicSetupResult? r, VoiceMicInstallState inst) =>
        new(k => k switch { "stt.engine" => engine, "stt.voicemic.python" => @"C:\nowhere\python.exe", "stt.voicemic.model" => @"C:\nowhere\shruti.cact", _ => null },
            importCheck: _ => (false, "not run"), setupResult: () => r, install: () => inst);

    [Fact]
    public async Task Never_run_is_green_and_reported_as_not_run()
    {
        var r = await Probe("whisper", null, new(false, false, false)).RunAsync(Ctx, default);
        var h = r.Health.Single(x => x.Id == "voicemic_setup");
        Assert.Equal(HealthStatus.Green, h.Status);
        Assert.Contains("has not run", h.Detail);
        Assert.Equal("not_run", r.Data!["setup"]!["state"]!.GetValue<string>());
    }

    [Fact]
    public async Task A_failed_setup_is_amber_with_whisper_and_red_with_voicemic_chosen_and_carries_state_only()
    {
        var failed = new VoiceMicSetupResult("failed", "pip", 13, "2026-12-13T13:36:04Z", "installer");
        var amber = await Probe("whisper", failed, new(true, false, false)).RunAsync(Ctx, default);
        var h = amber.Health.Single(x => x.Id == "voicemic_setup");
        Assert.Equal(HealthStatus.Amber, h.Status);
        Assert.Equal("health.voicemic_setup.fix", h.FixKey);
        Assert.Contains("last setup: failed (step pip, code 13", h.Detail);
        var json = amber.Data!.ToJsonString();
        Assert.Contains("\"state\":\"failed\"", json); Assert.Contains("\"step\":\"pip\"", json); Assert.Contains("\"engine_library_cached\":false", json);
        var red = await Probe("voicemic", failed, new(true, false, false)).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Red, red.Health.Single(x => x.Id == "voicemic_setup").Status);
    }

    [Fact]
    public async Task An_ok_setup_or_a_complete_install_is_green()
    {
        var ok = await Probe("whisper", new("ok", "done", 0, null, "installer"), new(true, true, true)).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, ok.Health.Single(x => x.Id == "voicemic_setup").Status);
        // an old failure followed by a manual setup that completed the files is green too
        var later = await Probe("whisper", new("failed", "pip", 13, null, "installer"), new(true, true, true)).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, later.Health.Single(x => x.Id == "voicemic_setup").Status);
    }

    [Fact]
    public void The_new_health_texts_exist_in_three_languages()
    {
        foreach (var key in new[] { "health.voicemic_setup.title", "health.voicemic_setup.fix", "voicemic.question.text", "voicemic.btn.yes", "voicemic.btn.notnow",
                     "voicemic.status.chosen", "voicemic.status.stays_whisper" })
            foreach (var lang in new[] { UiLanguage.English, UiLanguage.Hindi, UiLanguage.Hinglish })
                Assert.False(string.IsNullOrWhiteSpace(UiText.Get(key, lang)) || UiText.Get(key, lang).StartsWith("[", StringComparison.Ordinal), key + " " + lang);
    }
}

/// <summary>A settings port for the question: stored plain settings, a switchable install check and the engine status.</summary>
internal sealed class QuestionPort : ISettingsPort
{
    public readonly Dictionary<string, string> Store = new();
    public readonly List<(string Key, string Value)> Saved = new();
    public PortResult<bool> Installed = PortResult<bool>.Ok(true);
    public bool ReadWorks = true, SaveWorks = true;
    public int Rechecks;
    public IReadOnlyList<string> ProviderNames { get; } = Array.Empty<string>();
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Task.FromResult(PortResult<ShellSettings>.Ok(ShellSettings.Defaults(ProviderNames)));
    public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(Array.Empty<ProviderDetail>(), null, 0, "", "", "")
            { SttEngine = Store.TryGetValue(SettingKeys.SttEngine, out var e) && e == "voicemic" ? "voicemic" : "whisper" }));
    public Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) =>
        Task.FromResult(ReadWorks ? PortResult<string>.Ok(Store.TryGetValue(key, out var v) ? v : "") : PortResult<string>.Unavailable("settings could not be read"));
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        if (!SaveWorks) return Task.FromResult(new PortResult(false, "the store is read-only"));
        lock (Saved) { Saved.Add((key, value)); Store[key] = value; }
        return Task.FromResult(PortResult.Ok());
    }
    public Task<PortResult<bool>> IsVoiceMicInstalledAsync(CancellationToken ct) => Task.FromResult(Installed);
    public Task<PortResult<SttEngineStatus>> GetSttEngineStatusAsync(bool recheck, CancellationToken ct)
    {
        if (recheck) Interlocked.Increment(ref Rechecks);
        return Task.FromResult(PortResult<SttEngineStatus>.Ok(Store.TryGetValue(SettingKeys.SttEngine, out var e) && e == "voicemic"
            ? new SttEngineStatus("voicemic", true, "Running (process 4242, model loaded in 120 ms)")
            : new SttEngineStatus("whisper", true, "Whisper on the whole sentence (no live text).")));
    }
}

public class VoiceMicQuestionTests : IDisposable
{
    private readonly IDisposable _lang = UiText.OverrideForCurrentThread(UiLanguage.English);
    public void Dispose() => _lang.Dispose();

    [Fact]
    public async Task Offered_once_when_installed_and_the_engine_was_never_chosen_and_nothing_changes_before_yes()
    {
        var port = new QuestionPort();
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        var raised = 0; vm.VoiceMicQuestionRaised += () => raised++;
        Assert.True(await vm.OfferVoiceMicQuestionAsync());
        Assert.True(vm.ShowVoiceMicQuestion);
        Assert.Equal(1, raised);
        Assert.Equal(new[] { (SettingKeys.SttVoiceMicOffered, "yes") }, port.Saved);   // only "it was asked" is stored, never the engine
        Assert.False(port.Store.ContainsKey(SettingKeys.SttEngine));
        // a second start never asks again
        var vm2 = new SettingsViewModel(port, applyUiLanguage: _ => { });
        Assert.False(await vm2.OfferVoiceMicQuestionAsync());
        Assert.False(vm2.ShowVoiceMicQuestion);
    }

    [Fact]
    public async Task Yes_sets_voicemic_and_runs_the_engine_check()
    {
        var port = new QuestionPort();
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        await vm.OfferVoiceMicQuestionAsync();
        var status = await vm.AnswerVoiceMicQuestionAsync(true);
        Assert.False(vm.ShowVoiceMicQuestion);
        Assert.Contains((SettingKeys.SttEngine, "voicemic"), port.Saved);
        Assert.Single(port.Saved, s => s.Key == SettingKeys.SttEngine);   // saved once, not twice
        Assert.True(vm.SttEngineVoiceMic);
        Assert.True(port.Rechecks >= 1);
        Assert.Contains("Running (process 4242", status);
        Assert.Contains("Running (process 4242", vm.SttEngineStatusText);
    }

    [Fact]
    public async Task Not_now_changes_nothing_and_closes_the_question()
    {
        var port = new QuestionPort();
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        await vm.OfferVoiceMicQuestionAsync();
        Assert.Null(await vm.AnswerVoiceMicQuestionAsync(false));
        Assert.False(vm.ShowVoiceMicQuestion);
        Assert.DoesNotContain(port.Saved, s => s.Key == SettingKeys.SttEngine);
        Assert.True(vm.SttEngineWhisper);
        Assert.Null(await vm.AnswerVoiceMicQuestionAsync(true));   // a late second click does nothing
        Assert.DoesNotContain(port.Saved, s => s.Key == SettingKeys.SttEngine);
    }

    [Theory]
    [InlineData("engine_set")]
    [InlineData("engine_whisper")]
    [InlineData("offered")]
    [InlineData("not_installed")]
    [InlineData("install_unknown")]
    [InlineData("read_fails")]
    [InlineData("save_fails")]
    public async Task Not_offered_when(string why)
    {
        var port = new QuestionPort();
        switch (why)
        {
            case "engine_set": port.Store[SettingKeys.SttEngine] = "voicemic"; break;
            case "engine_whisper": port.Store[SettingKeys.SttEngine] = "whisper"; break;
            case "offered": port.Store[SettingKeys.SttVoiceMicOffered] = "yes"; break;
            case "not_installed": port.Installed = PortResult<bool>.Ok(false); break;
            case "install_unknown": port.Installed = PortResult<bool>.Unavailable("no check"); break;
            case "read_fails": port.ReadWorks = false; break;
            case "save_fails": port.SaveWorks = false; break;
        }
        var vm = new SettingsViewModel(port, applyUiLanguage: _ => { });
        var raised = 0; vm.VoiceMicQuestionRaised += () => raised++;
        Assert.False(await vm.OfferVoiceMicQuestionAsync());
        Assert.False(vm.ShowVoiceMicQuestion);
        Assert.Equal(0, raised);
        Assert.DoesNotContain(port.Saved, s => s.Key == SettingKeys.SttEngine);
    }

    [Fact]
    public async Task A_port_without_the_install_check_never_asks()
    {
        var vm = new SettingsViewModel(new FakeSettings(), applyUiLanguage: _ => { });
        Assert.False(await vm.OfferVoiceMicQuestionAsync());
    }

    [Fact]
    public async Task At_app_start_the_chat_shows_one_note_and_yes_switches_the_engine()
    {
        var port = new QuestionPort();
        var main = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), new FakeVoice(), port);
        await main.InitializeAsync();
        var note = Assert.Single(main.Conversation.Turns, t => t.IsSystemNote && t.NoteReasonCode == "voicemic_question");
        Assert.StartsWith("The live speech engine (voicemic) is set up on this PC", note.Text);
        Assert.Equal(new[] { "yes", "not_now" }, note.NoteActions.Select(a => a.Id));
        Assert.True(note.NoteActions[0].IsPrimary);
        Assert.DoesNotContain(port.Saved, s => s.Key == SettingKeys.SttEngine);   // nothing changed before the click

        note.NoteActions.Single(a => a.Id == "yes").Command.Execute(null);
        for (var i = 0; i < 200 && !(note.NoteStatus ?? "").Contains("voicemic is now", StringComparison.Ordinal); i++) await Task.Delay(10);
        Assert.Contains("voicemic is now the speech engine", note.NoteStatus);
        Assert.Contains("Running (process 4242", note.NoteStatus);
        Assert.Empty(note.NoteActions);
        Assert.Contains((SettingKeys.SttEngine, "voicemic"), port.Saved);

        // the next start: no second note
        var again = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), new FakeVoice(), port);
        await again.InitializeAsync();
        Assert.DoesNotContain(again.Conversation.Turns, t => t.NoteReasonCode == "voicemic_question");
    }

    [Fact]
    public async Task Not_now_in_the_chat_keeps_whisper()
    {
        var port = new QuestionPort();
        var main = new MainViewModel(new FakeConversation(), new FakeWork(), new FakeStatus(), new FakeVoice(), port);
        await main.InitializeAsync();
        var note = Assert.Single(main.Conversation.Turns, t => t.NoteReasonCode == "voicemic_question");
        note.NoteActions.Single(a => a.Id == "not_now").Command.Execute(null);
        for (var i = 0; i < 200 && string.IsNullOrEmpty(note.NoteStatus); i++) await Task.Delay(10);
        Assert.StartsWith("Nothing changed: Whisper stays", note.NoteStatus);
        Assert.DoesNotContain(port.Saved, s => s.Key == SettingKeys.SttEngine);
    }
}

/// <summary>The OFFLINE setup script (tools\voicemic-sidecar\setup\Setup-Voicemic.ps1) run with powershell.exe in a sandbox profile and a small
/// fake payload. Never UAC, never winget, never the registry, never the network: the script only copies from the payload folder.</summary>
public class VoiceMicSetupScriptTests
{
    private static string SetupDir()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d is not null; d = d.Parent)
        {
            var p = Path.Combine(d.FullName, "tools", "voicemic-sidecar", "setup");
            if (File.Exists(Path.Combine(p, "Setup-Voicemic.ps1"))) return p;
        }
        throw new InvalidOperationException("tools\\voicemic-sidecar\\setup not found above " + AppContext.BaseDirectory);
    }

    private static string PowerShell => Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe");

    /// <summary>A sandbox: a fake profile, data root and LOCALAPPDATA, PATH = System32 only, network env pointed at a dead proxy.</summary>
    private sealed class Box : IDisposable
    {
        public readonly TempDir Dir = new();
        public string Profile => Path.Combine(Dir.Path, "profile");
        public string Data => Path.Combine(Dir.Path, "data");
        public string Payload => Path.Combine(Dir.Path, "payload");
        public string Root => Path.Combine(Profile, ".voicemic");
        public Box() { foreach (var d in new[] { Profile, Data, Payload, Path.Combine(Dir.Path, "lad") }) Directory.CreateDirectory(d); }
        public void Dispose() => Dir.Dispose();

        /// <summary>Four small stand-in files and a voicemic-payload.json that describes them (sizes + sha256), like Build-Payload.py writes.</summary>
        public void FakePayload(int longest = 123, string? damage = null)
        {
            var files = new System.Text.StringBuilder();
            foreach (var n in new[] { "python-runtime.zip", "site-packages.zip", "shruti.cact", "libcactus.dll" })
            {
                var bytes = System.Text.Encoding.ASCII.GetBytes("stand-in " + n + " " + new string('x', 100));
                File.WriteAllBytes(Path.Combine(Payload, n), bytes);
                var sha = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
                if (files.Length > 0) files.Append(',');
                files.Append($"\"{n}\":{{\"bytes\":{bytes.Length},\"sha256\":\"{sha}\"}}");
            }
            File.WriteAllText(Path.Combine(Payload, "voicemic-payload.json"),
                "{\"schema\":1,\"engine_version\":\"4.2.2\",\"engine_revision\":\"7a7cdaecce37d83bea9060a1b8be81daba02c00c\",\"longest_relative_path_under_voicemic_root\":" + longest + ",\"files\":{" + files + "}}");
            if (damage is not null) File.AppendAllText(Path.Combine(Payload, damage), "!");
        }

        public (int Code, string Out) Run(params string[] args)
        {
            var psi = new ProcessStartInfo(PowerShell) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(SetupDir(), "Setup-Voicemic.ps1"), "-PayloadDir", Payload }.Concat(args)) psi.ArgumentList.Add(a);
            psi.Environment["PATH"] = Environment.SystemDirectory + ";" + Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0");
            psi.Environment["USERPROFILE"] = Profile; psi.Environment["HOME"] = Profile;
            psi.Environment["VAANI_DATA_DIR"] = Data;
            psi.Environment["LOCALAPPDATA"] = Path.Combine(Dir.Path, "lad");
            psi.Environment["TEMP"] = Dir.Path; psi.Environment["TMP"] = Dir.Path;
            psi.Environment["HTTP_PROXY"] = "http://127.0.0.1:9"; psi.Environment["HTTPS_PROXY"] = "http://127.0.0.1:9";
            using var p = Process.Start(psi)!;
            var o = p.StandardOutput.ReadToEndAsync(); var e = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(120_000)) { try { p.Kill(true); } catch (Exception) { } throw new TimeoutException("Setup-Voicemic.ps1 did not finish in 120 s"); }
            return (p.ExitCode, o.GetAwaiter().GetResult() + e.GetAwaiter().GetResult());
        }

        public string Result => File.ReadAllText(Path.Combine(Data, "logs", "voicemic-setup-result.json"));
        public string Logs => string.Join("\n", Directory.GetFiles(Path.Combine(Data, "logs"), "*.log").Select(File.ReadAllText));
    }

    [Fact]
    public void No_payload_ends_with_exit_11_an_honest_message_a_state_file_and_a_status_line_and_changes_nothing()
    {
        using var b = new Box();
        var status = Path.Combine(b.Dir.Path, "status.txt");
        var (code, output) = b.Run("-Silent", "-Source", "test", "-StatusFile", status);
        Assert.Equal(11, code);
        Assert.Contains("STATUS: 1/6 Checking the speech engine files", output);
        Assert.Contains("voicemic-payload.json is missing", output);
        Assert.Contains("works with Whisper", output);
        Assert.Contains("Nothing was downloaded", output);
        Assert.Contains("\"state\":\"failed\"", b.Result);
        Assert.Contains("\"step\":\"payload\"", b.Result);
        Assert.Contains("\"exit_code\":11", b.Result);
        Assert.StartsWith("Not finished:", File.ReadAllText(status));
        Assert.Contains("STATUS 1/6", b.Logs);
        Assert.False(Directory.Exists(b.Root));
    }

    [Theory]
    [InlineData("site-packages.zip")]
    [InlineData("shruti.cact")]
    [InlineData("libcactus.dll")]
    public void A_damaged_payload_file_is_exit_11_and_nothing_is_created_in_the_profile(string damaged)
    {
        using var b = new Box();
        b.FakePayload(damage: damaged);
        var (code, output) = b.Run("-Silent", "-Source", "test");
        Assert.Equal(11, code);
        Assert.Contains(damaged, output);
        Assert.Contains("Run the Vaani setup again", output);
        Assert.False(Directory.Exists(b.Root));
        // the log shows profile paths as placeholders
        Assert.DoesNotContain(b.Profile, b.Logs, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void A_profile_path_too_long_for_the_files_is_exit_14_before_anything_is_written()
    {
        using var b = new Box();
        b.FakePayload(longest: 240);
        var (code, output) = b.Run("-Silent", "-Source", "test");
        Assert.Equal(14, code);
        Assert.Contains("the user folder path is too long", output);
        Assert.Contains("\"step\":\"path\"", b.Result);
        Assert.False(Directory.Exists(b.Root));
    }

    [Fact]
    public void The_dry_run_checks_every_payload_file_and_changes_nothing_in_the_profile()
    {
        using var b = new Box();
        b.FakePayload();
        var (code, output) = b.Run("-Silent", "-Source", "installer", "-DryRun");
        Assert.True(code == 0, output);
        foreach (var n in new[] { "python-runtime.zip", "site-packages.zip", "shruti.cact", "libcactus.dll" }) Assert.Contains(n + " ", output);
        Assert.Contains("sha256 ok", output);
        Assert.Contains("Dry run", output);
        Assert.Contains("\"state\":\"skipped\"", b.Result);
        Assert.Contains("\"step\":\"dry_run\"", b.Result);
        Assert.False(Directory.Exists(b.Root));
        Assert.False(Directory.Exists(Path.Combine(b.Profile, ".cache")));
    }

    [Fact]
    public void A_cancel_file_stops_the_setup_with_exit_30()
    {
        using var b = new Box();
        b.FakePayload();
        var cancel = Path.Combine(b.Dir.Path, "cancel.flag"); File.WriteAllText(cancel, "x");
        var (code, _) = b.Run("-Silent", "-CancelFile", cancel);
        Assert.Equal(30, code);
        Assert.Contains("\"step\":\"cancelled\"", b.Result);
    }

    [Fact]
    public void A_stand_in_python_zip_that_is_not_a_zip_is_exit_12_with_the_reason()
    {
        using var b = new Box();
        b.FakePayload();   // sizes and hashes match, but the "zip" is text: unpacking must fail honestly
        var (code, output) = b.Run("-Silent", "-Source", "test");
        Assert.Equal(12, code);
        Assert.Contains("the private Python could not be unpacked", output);
        Assert.Contains("\"step\":\"python\"", b.Result);
    }

    [Fact]
    public void Detect_only_reports_the_parts_without_changing_anything()
    {
        using var b = new Box();
        b.FakePayload();
        var detect = Path.Combine(b.Dir.Path, "detect.txt");
        var (code, _) = b.Run("-DetectOnly", "-Silent", "-ResultFile", detect);
        Assert.Equal(0, code);
        var lines = File.ReadAllLines(detect);
        Assert.Contains("payload=1", lines);
        Assert.Contains("venv=0", lines);
        Assert.Contains("model=0", lines);
        Assert.Contains("python_private=0", lines);
        Assert.False(Directory.Exists(b.Root));
        Assert.False(File.Exists(Path.Combine(b.Data, "logs", "voicemic-setup-result.json")));   // detection writes no setup result
    }

    [Fact]
    public void The_scripts_never_elevate_download_or_touch_the_registry()
    {
        var dir = SetupDir();
        Assert.False(File.Exists(Path.Combine(dir, "Setup-Machine.ps1")));   // the UAC / winget / long-paths part is gone
        foreach (var f in new[] { "Setup-Voicemic.ps1", "VoicemicCommon.ps1" })
        {
            var t = File.ReadAllText(Path.Combine(dir, f));
            Assert.DoesNotContain("-Verb RunAs", t, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("LongPathsEnabled", t);
            Assert.DoesNotContain("'pip', 'install'", t);
            Assert.DoesNotContain("fetch_library", t);
            Assert.DoesNotContain("Invoke-WebRequest", t);
            Assert.DoesNotContain("HKLM:", t);
        }
        var s = File.ReadAllText(Path.Combine(dir, "Setup-Voicemic.ps1"));
        foreach (var env in new[] { "'HF_HUB_OFFLINE', '1'", "'TRANSFORMERS_OFFLINE', '1'", "'PIP_NO_INDEX', '1'" }) Assert.Contains(env, s);
        var v = File.ReadAllText(Path.Combine(dir, "verify_voicemic.py"));
        Assert.Contains("--wav", v);
        Assert.Contains("PartialText", v);
    }

    [Fact]
    public void The_installer_bundles_everything_offline_offers_the_page_and_keeps_user_data_on_uninstall()
    {
        var iss = File.ReadAllText(Path.Combine(SetupDir(), "..", "..", "..", "installer", "Vaani.iss"));
        Assert.Contains("'Set up the live speech engine (voicemic) now'", iss);
        Assert.Contains("{param:VOICEMIC|}", iss);
        Assert.Contains("{param:VOICEMICDRYRUN|0}", iss);
        Assert.Contains("Result := not WizardSilent();", iss);                              // silent installs: off unless /VOICEMIC=1
        Assert.DoesNotContain("ShellExec('runas'", iss);                                    // no permission prompt any more
        Assert.DoesNotContain("Setup-Machine.ps1", iss);
        Assert.Contains("-Silent -Source installer", iss);
        Assert.Contains("Name: \"{group}\\Vaani - Set up live speech\"", iss);
        Assert.Contains("{%USERPROFILE}\\.voicemic", iss);
        Assert.Contains("MB_YESNO or MB_DEFBUTTON2, IDNO) = IDYES then\r\n      DelTree(Vm", iss.Replace("\r\n", "\n").Replace("\n", "\r\n"));
        Assert.Contains("DiskSpanning=yes", iss);
        Assert.Contains("DiskSliceSize=max", iss);
        foreach (var id in new[] { "whisper", "avatar", "selfbrain" }) Assert.Contains("Check: PayloadNeeded('" + id + "')", iss);
        Assert.Contains("nocompression uninsneveruninstall", iss);                         // models: stored as they are, kept on uninstall
        Assert.Contains("Verify-Payload.ps1", iss);
        var build = File.ReadAllText(Path.Combine(SetupDir(), "..", "..", "..", "installer", "Build-Installer.ps1"));
        foreach (var f in new[] { "Setup-Voicemic.ps1", "VoicemicCommon.ps1", "verify_voicemic.py" })
        {
            Assert.Contains("'" + f + "'", build);
            Assert.True(File.Exists(Path.Combine(SetupDir(), f)), f);
        }
        foreach (var f in new[] { "Build-Payload.py", "payload-manifest.json", "llama-server.exe", "LICENSE-llama.cpp.txt" }) Assert.Contains(f, build);
        Assert.DoesNotContain("Invoke-WebRequest", build);
        Assert.True(File.Exists(Path.Combine(SetupDir(), "..", "..", "..", "installer", "licenses", "LICENSE-llama.cpp.txt")));
    }
}
