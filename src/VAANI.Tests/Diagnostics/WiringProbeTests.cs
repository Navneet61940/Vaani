// Probes and log hooks in VAANI.Wiring / VAANI.Brain: audio (fake devices, no microphone), speech model rules, settings masking, audit, gateway sink + http decorator.
using System.Net;
using System.Text.Json.Nodes;
using VAANI.Brain.Gateway;
using VAANI.Brain.Gateway.Http;
using VAANI.Diagnostics;
using VAANI.Native.Stt;
using VAANI.Wiring.Diagnostics;
using Xunit;

namespace VAANI.Tests.Diagnostics;

[Collection(DiagnosticsGlobalCollection.Name)]
public class WiringProbeTests
{
    private static readonly ProbeContext Ctx = new(TimeSpan.FromSeconds(10), ForExport: true);

    private sealed class FakeEndpoints : IAudioEndpointSource
    {
        public List<AudioEndpoint> Items = new(); public Exception? Throw;
        public IReadOnlyList<AudioEndpoint> List() => Throw is null ? Items : throw Throw;
    }
    private sealed class FakeMeter : IInputLevelMeter
    {
        public InputLevelResult Result = new(true, null, 0.01, 0.05, 20, 2); public int Calls;
        public Task<InputLevelResult> MeasureAsync(TimeSpan duration, int deviceIndex, CancellationToken ct) { Calls++; return Task.FromResult(Result); }
    }

    private static AudioEndpoint Mic(string name, bool def = false, string state = "Active") => new(name, "capture", state, def, def);

    [Fact]
    public async Task A_working_microphone_is_green_and_the_level_numbers_are_kept_but_no_audio()
    {
        var ep = new FakeEndpoints { Items = { Mic("Microphone (USB)", true) } }; var meter = new FakeMeter();
        var r = await new AudioProbe(ep, meter).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, r.Health.Single(h => h.Id == "mic").Status);
        Assert.Equal(HealthStatus.Green, r.Health.Single(h => h.Id == "mic_remote").Status);
        Assert.Equal(HealthStatus.Green, r.Health.Single(h => h.Id == "mic_level").Status);
        Assert.False(r.Data["level_probe"]!["kept_audio"]!.GetValue<bool>());
        Assert.Equal(1, meter.Calls);
    }

    [Fact]
    public async Task No_microphone_is_red_and_the_microphone_is_not_opened()
    {
        var meter = new FakeMeter();
        var r = await new AudioProbe(new FakeEndpoints(), meter).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Red, r.Health.Single(h => h.Id == "mic").Status);
        Assert.Equal(HealthStatus.Red, r.Health.Single(h => h.Id == "mic_level").Status);
        Assert.Equal(0, meter.Calls);
        var disabled = new FakeEndpoints { Items = { Mic("Mic", true, "Disabled") } };
        Assert.Equal(HealthStatus.Red, (await new AudioProbe(disabled, meter).RunAsync(Ctx, default)).Health.Single(h => h.Id == "mic").Status);
    }

    [Fact]
    public async Task The_remote_desktop_microphone_as_default_is_amber_and_a_non_default_one_is_not()
    {
        var bad = new FakeEndpoints { Items = { Mic("Remote Audio", true), Mic("Microphone (USB)") } };
        var r = await new AudioProbe(bad, new FakeMeter()).RunAsync(Ctx, default);
        var h = r.Health.Single(x => x.Id == "mic_remote");
        Assert.Equal(HealthStatus.Amber, h.Status); Assert.Equal("health.mic_remote.fix", h.FixKey);
        var ok = new FakeEndpoints { Items = { Mic("Remote Audio"), Mic("Microphone (USB)", true) } };
        Assert.Equal(HealthStatus.Green, (await new AudioProbe(ok, new FakeMeter()).RunAsync(Ctx, default)).Health.Single(x => x.Id == "mic_remote").Status);
        Assert.True(AudioProbe.IsRemoteAudio("Remote Audio")); Assert.True(AudioProbe.IsRemoteAudio("remote audio (2)")); Assert.False(AudioProbe.IsRemoteAudio("Realtek Microphone")); Assert.False(AudioProbe.IsRemoteAudio(null));
    }

    [Fact]
    public async Task While_vaani_is_listening_the_level_probe_is_skipped_with_a_reason_and_a_listing_error_is_red()
    {
        var meter = new FakeMeter();
        var r = await new AudioProbe(new FakeEndpoints { Items = { Mic("Mic", true) } }, meter, levelSkipReason: () => "Vaani is listening on the microphone").RunAsync(Ctx, default);
        Assert.Equal(0, meter.Calls);
        Assert.Contains("listening", r.Data["level_probe"]!["skipped"]!.GetValue<string>());
        var broken = await new AudioProbe(new FakeEndpoints { Throw = new InvalidOperationException("com failure") }, meter).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Red, broken.Health.Single(h => h.Id == "mic").Status);
    }

    [Theory]
    [InlineData(false, 0, 0, 0, HealthStatus.Red)]
    [InlineData(true, 0, 0, 0, HealthStatus.Red)]       // opened but no blocks
    [InlineData(true, 0.0, 0.0, 20, HealthStatus.Red)]  // digital silence
    [InlineData(true, 0.5, 1.0, 20, HealthStatus.Amber)] // clipping
    [InlineData(true, 0.0001, 0.001, 20, HealthStatus.Amber)] // very low
    [InlineData(true, 0.01, 0.05, 20, HealthStatus.Green)]
    public void The_level_rule_classifies_silence_clipping_and_a_normal_level(bool ok, double rms, double peak, int blocks, HealthStatus expected) =>
        Assert.Equal(expected, AudioProbe.ClassifyLevel(new InputLevelResult(ok, ok ? null : "busy", rms, peak, blocks, 2)).Status);

    [Theory]
    [InlineData("ggml-tiny.bin", 75_000_000L, "tiny")]
    [InlineData("ggml-base.en.bin", 148_000_000L, "base")]
    [InlineData("ggml-small.bin", 466_000_000L, "small")]
    [InlineData("ggml-large-v3.bin", 3_000_000_000L, "large")]
    [InlineData("model.bin", 50L * 1048576, "tiny")]
    [InlineData("model.bin", 466L * 1048576, "small")]
    [InlineData("model.bin", 3000L * 1048576, "large")]
    public void The_model_size_is_read_from_the_file_name_or_guessed_from_the_size(string file, long bytes, string expected) => Assert.Equal(expected, SpeechProbe.ModelHint(file, bytes));

    [Theory]
    [InlineData("tiny", HealthStatus.Amber)] [InlineData("base", HealthStatus.Amber)] [InlineData("small", HealthStatus.Green)] [InlineData("medium", HealthStatus.Green)]
    public void A_tiny_or_base_model_is_amber_because_it_is_the_usual_cause_of_wrong_transcripts(string size, HealthStatus expected) =>
        Assert.Equal(expected, SpeechProbe.ModelHealth(new SttProbe(SttProbeKind.Installed, null, @"D:\m\ggml-" + size + ".bin"), size, @"D:\m\ggml-" + size + ".bin").Status);

    [Theory]
    [InlineData(SttProbeKind.ModelMissing)] [InlineData(SttProbeKind.ModelInvalid)] [InlineData(SttProbeKind.NotConfigured)]
    public void A_missing_or_invalid_model_is_red_with_a_fix(SttProbeKind kind)
    {
        var h = SpeechProbe.ModelHealth(new SttProbe(kind, "no model", null), null, null);
        Assert.Equal(HealthStatus.Red, h.Status); Assert.Equal("health.stt_model.fix", h.FixKey);
    }

    [Fact]
    public async Task The_speech_probe_finds_a_model_in_a_temp_folder_and_calls_a_bad_header_red()
    {
        using var t = new TempDir();
        File.WriteAllBytes(t.File("ggml-small.bin"), new byte[4096]);   // not a ggml file
        var probe = new SpeechProbe(_ => null, () => t.Path, () => new WhisperRuntimeProbe(true, "fake runtime"));
        var r = await probe.RunAsync(Ctx, default);
        Assert.Null(r.Error);
        Assert.Equal("speech.json", r.EntryName);
        Assert.Equal(HealthStatus.Red, r.Health.Single(h => h.Id == "stt_model").Status);
        Assert.Contains(r.Health, h => h.Id == "stt_runtime");
        Assert.DoesNotContain(Environment.UserName, r.Data.ToJsonString().Replace(Path.GetTempPath(), ""), StringComparison.OrdinalIgnoreCase);
    }

    // ------------------------------------------------------------------ settings / audit

    [Fact]
    public void Secret_named_settings_are_shown_as_set_or_empty_and_long_values_are_cut()
    {
        Assert.Equal("<set>", SettingsProbe.Present("hosting.token", Sentinels.Jwt));
        Assert.Equal("<set>", SettingsProbe.Present("openai_key", Sentinels.ApiKey));
        Assert.Equal("<empty>", SettingsProbe.Present("cf_access_token", ""));
        Assert.Equal("English", SettingsProbe.Present("language.default", "English"));            // negative
        Assert.Equal("120", SettingsProbe.Present("brain.max_tokens", "120"));                     // negative: not a secret name
        var longValue = SettingsProbe.Present("notes", new string('x', 1000));
        Assert.True(longValue.Length < 300); Assert.Contains("(+760 chars)", longValue);
        Assert.DoesNotContain(Sentinels.Email, SettingsProbe.Present("owner.contact", "me " + Sentinels.Email));
    }

    [Fact]
    public async Task The_settings_probe_never_lets_a_sentinel_into_its_json()
    {
        var all = new Dictionary<string, string>
        {
            ["hosting.token"] = Sentinels.Jwt, ["model_key"] = Sentinels.ApiKey, ["cookie.store"] = Sentinels.CfAuthorization,
            ["owner.note"] = "call " + Sentinels.BearerKey, ["voice.language"] = "hinglish", ["stt.threads"] = "4",
        };
        var probe = new SettingsProbe(_ => Task.FromResult<IReadOnlyDictionary<string, string>?>(all), () => new[] { "model_key", "openai_key" }, n => n == "model_key");
        var r = await probe.RunAsync(Ctx, default);
        var text = r.Data.ToJsonString();
        foreach (var f in Sentinels.Fragments) Assert.DoesNotContain(f, text);
        Assert.Equal("hinglish", r.Data["settings"]!["voice.language"]!.GetValue<string>());
        Assert.Equal("<set>", r.Data["dpapi_secrets"]!["model_key"]!.GetValue<string>());
        Assert.Equal("<empty>", r.Data["dpapi_secrets"]!["openai_key"]!.GetValue<string>());
        Assert.Equal(6, r.Data["count"]!.GetValue<int>());
    }

    [Fact]
    public async Task An_unreadable_settings_store_is_reported_honestly()
    {
        var r = await new SettingsProbe(_ => Task.FromResult<IReadOnlyDictionary<string, string>?>(null), () => Array.Empty<string>()).RunAsync(Ctx, default);
        Assert.NotNull(r.Error); Assert.Contains("settings_error", r.Data.ToJsonString());
    }

    [Fact]
    public async Task A_broken_audit_chain_is_red_and_an_intact_one_green()
    {
        var bad = await new AuditProbe(_ => Task.FromResult(new AuditChainResult(false, 40, 17))).RunAsync(Ctx, default);
        var h = Assert.Single(bad.Health); Assert.Equal(HealthStatus.Red, h.Status); Assert.Contains("row 17", h.Detail); Assert.Equal("health.audit.fix", h.FixKey);
        var good = await new AuditProbe(_ => Task.FromResult(new AuditChainResult(true, 40))).RunAsync(Ctx, default);
        Assert.Equal(HealthStatus.Green, Assert.Single(good.Health).Status);
        var boom = await new AuditProbe(_ => throw new IOException("db locked")).RunAsync(Ctx, default);
        Assert.NotNull(boom.Error); Assert.Equal(HealthStatus.Amber, Assert.Single(boom.Health).Status);
    }

    [Fact]
    public async Task A_skipped_probe_says_why()
    {
        var r = await new SkippedProbe("hosting", "no running runtime in this process").RunAsync(Ctx, default);
        Assert.Contains("no running runtime", r.Data.ToJsonString());
    }

    // ------------------------------------------------------------------ gateway logging

    [Fact]
    public void The_gateway_attempt_sink_logs_numbers_and_ids_but_never_text()
    {
        var log = new RecordingLog();
        using (VaaniLog.Capture(log))
        {
            new GatewayAttemptLogSink().Record(new GatewayAttempt("req-1", 0, "local", BrainProviderKind.Local, "qwen", true, false, GatewayErrorCode.Timeout,
                "the prompt was: " + Sentinels.BearerKey, 120, 0, false, null, 8123, GatewayPrivacy.Private, GatewayTaskCategory.Question, DateTimeOffset.UtcNow));
        }
        var e = Assert.Single(log.Named("gateway.attempt"));
        var json = e.Fields!.ToJsonString();
        Assert.DoesNotContain("SENTINEL", json); Assert.DoesNotContain("prompt was", json);
        Assert.Equal(8123, e.Fields["latency_ms"]!.GetValue<long>()); Assert.Equal("Timeout", e.Fields["error"]!.GetValue<string>());
        Assert.False(e.Fields["external"]!.GetValue<bool>());
    }

    private sealed class FakeTransport : IHttpTransport
    {
        public Exception? Throw; public HttpTransportResponse Response = new(200, "{\"ok\":true}");
        public Task<HttpTransportResponse> SendAsync(HttpTransportRequest request, CancellationToken ct) => Throw is null ? Task.FromResult(Response) : Task.FromException<HttpTransportResponse>(Throw);
        public Task<HttpTransportStream> OpenStreamAsync(HttpTransportRequest request, CancellationToken ct) =>
            Throw is null ? Task.FromResult(new HttpTransportStream(200, null, null)) : Task.FromException<HttpTransportStream>(Throw);
    }

    private static HttpTransportRequest Req() =>
        new(HttpMethod.Post, new Uri("https://model.example.test/v1/chat/completions?key=SENTINELquerysecret"), "{\"messages\":[\"my private question " + Sentinels.PlainPassword + "\"]}")
        {
            SecretHeaders = new[] { new SecretHeader("Authorization", new SecretValue(Sentinels.BearerKey)) },
        };

    [Fact]
    public async Task The_http_decorator_logs_host_status_and_timing_only_and_passes_the_response_through()
    {
        var log = new RecordingLog(); var inner = new FakeTransport();
        using (VaaniLog.Capture(log))
        {
            var r = await new LoggingHttpTransport(inner).SendAsync(Req(), default);
            Assert.Equal(200, r.StatusCode); Assert.Equal("{\"ok\":true}", r.Body);
            await using var s = await new LoggingHttpTransport(inner).OpenStreamAsync(Req(), default);
        }
        Assert.Equal(2, log.Named("gateway.http").Count);
        foreach (var e in log.Named("gateway.http"))
        {
            var j = e.Fields!.ToJsonString();
            Assert.Equal("model.example.test", e.Fields["host"]!.GetValue<string>());
            Assert.Equal(200, e.Fields["status"]!.GetValue<int>());
            Assert.DoesNotContain("SENTINEL", j); Assert.DoesNotContain("private question", j); Assert.DoesNotContain("chat/completions", j); Assert.DoesNotContain("Authorization", j);
            Assert.True(e.Fields["request_chars"]!.GetValue<int>() > 20);
        }
    }

    [Theory]
    [InlineData(typeof(TimeoutException), "timeout")]
    [InlineData(typeof(HttpRequestException), "http_request")]
    [InlineData(typeof(InvalidOperationException), "InvalidOperationException")]
    public async Task A_transport_failure_is_logged_with_an_error_class_and_rethrown_unchanged(Type type, string cls)
    {
        var log = new RecordingLog();
        var boom = (Exception)Activator.CreateInstance(type, "failed " + Sentinels.BearerKey)!;
        using (VaaniLog.Capture(log))
        {
            var ex = await Assert.ThrowsAsync(type, () => new LoggingHttpTransport(new FakeTransport { Throw = boom }).SendAsync(Req(), default));
            Assert.Same(boom, ex);
        }
        var e = Assert.Single(log.Named("gateway.http"));
        Assert.Equal(cls, e.Fields!["error_class"]!.GetValue<string>());
        Assert.DoesNotContain("SENTINEL", e.Fields.ToJsonString());
    }

    [Fact]
    public async Task A_cancelled_request_is_logged_as_cancelled_not_as_a_timeout()
    {
        var log = new RecordingLog(); using var cts = new CancellationTokenSource(); cts.Cancel();
        using (VaaniLog.Capture(log))
            await Assert.ThrowsAsync<OperationCanceledException>(() => new LoggingHttpTransport(new FakeTransport { Throw = new OperationCanceledException(cts.Token) }).SendAsync(Req(), cts.Token));
        Assert.Equal("cancelled", Assert.Single(log.Named("gateway.http")).Fields!["error_class"]!.GetValue<string>());
    }
}
