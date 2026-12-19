using System.IO;
// VX-c: the real SettingsPortAdapter over a temp SQLite settings store, with a fake catalog / tester / status source. No network, no microphone.
using VAANI.App.Composition;
using VAANI.Security;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Tests.Shell.RuntimeAdapters;
using VAANI.Tests.Wiring.Persistence;
using VAANI.Wiring.Voice;
using Xunit;

namespace VAANI.Tests.VoiceHonesty.Settings;

internal sealed class StatusStub : IVoiceStatusSource
{
    public event Action<VoiceFault>? Fault { add { } remove { } }
    public event Action<VoiceLevel>? Level { add { } remove { } }
    public event Action<VoiceListenPhase, string?>? Phase { add { } remove { } }
    public SttAvailability SpeechToText { get; set; } = new(SttAvailabilityKind.ModelMissing, "the model file 'x.bin' does not exist", "x.bin");
    public SttAvailability After = new(SttAvailabilityKind.Installed, null, "x.bin");
    public int Rechecks;
    public SttAvailability RecheckSpeechToText() { Rechecks++; SpeechToText = After; return After; }
    public string? InputDeviceName => null;
    public void SetWindowActive(bool active) { }
}

internal sealed class StubTester : ISpeechTester
{
    public SpeechTestResult Result = new(SpeechTestKind.Heard, "hello", 0.9, null, "Realtek Mic");
    public readonly List<(int? Dev, TimeSpan Dur, string Tag)> Calls = new();
    public Task<SpeechTestResult> RunAsync(int? deviceIndex, TimeSpan duration, string languageTag, CancellationToken ct)
    { Calls.Add((deviceIndex, duration, languageTag)); return Task.FromResult(Result); }
}

public class SettingsPortAdapterSpeechTests
{
    private static async Task<(SettingsPortAdapter Port, W4aGateway G)> OpenAsync(W4aTemp t, FakeRuntime? rt = null, ISpeechTester? tester = null, FakeCatalog? cat = null)
    {
        var g = await W4aGateway.OpenAsync(t);
        var perms = new PermissionManager(new NonDestructiveGuard());
        var l3 = new Level3PermissionSettings(g.Settings, perms);
        return (new SettingsPortAdapter(g.Store, g.Hub, g.Secrets, g.Settings, l3, rt, null, cat ?? new FakeCatalog(), tester), g);
    }

    [Fact]
    public async Task Device_and_wake_word_round_trip_through_the_real_store()
    {
        using var t = new W4aTemp(); var (p, _) = await OpenAsync(t);
        Assert.True((await p.SaveSettingAsync(SettingKeys.InputDevice, "2", default)).IsAvailable);
        Assert.True((await p.SaveSettingAsync(SettingKeys.WakeWordRequired, "on", default)).IsAvailable);
        var d = (await p.LoadDetailsAsync(default)).Value!;
        Assert.Equal("2", d.InputDevice); Assert.True(d.WakeWordRequired);
        Assert.True((await p.SaveSettingAsync(SettingKeys.InputDevice, "", default)).IsAvailable);
        Assert.Equal("", (await p.LoadDetailsAsync(default)).Value!.InputDevice);
    }

    [Fact]
    public async Task Defaults_are_the_system_microphone_and_the_wake_word_off()
    {
        using var t = new W4aTemp(); var (p, _) = await OpenAsync(t);
        var d = (await p.LoadDetailsAsync(default)).Value!;
        Assert.Equal("", d.InputDevice); Assert.False(d.WakeWordRequired);
    }

    [Theory]
    [InlineData(SettingKeys.InputDevice, "Realtek Mic")]
    [InlineData(SettingKeys.InputDevice, "-1")]
    [InlineData(SettingKeys.WakeWordRequired, "maybe")]
    [InlineData(SettingKeys.WakeWordRequired, "")]
    public async Task Nonsense_values_are_refused_with_a_reason_and_not_stored(string key, string value)
    {
        using var t = new W4aTemp(); var (p, _) = await OpenAsync(t);
        var r = await p.SaveSettingAsync(key, value, default);
        Assert.False(r.IsAvailable); Assert.False(string.IsNullOrWhiteSpace(r.UnavailableReason));
        var d = (await p.LoadDetailsAsync(default)).Value!;
        Assert.Equal("", d.InputDevice); Assert.False(d.WakeWordRequired);
    }

    [Fact]
    public async Task The_wiring_keys_and_the_settings_keys_are_the_same_strings()
    {
        Assert.Equal(VAANI.Wiring.Assembly.VaaniRuntimeFactory.InputDeviceSettingKey, SettingKeys.InputDevice);
        Assert.Equal(VAANI.Wiring.Assembly.VaaniRuntimeFactory.WakeWordRequiredSettingKey, SettingKeys.WakeWordRequired);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Stt_status_comes_from_the_runtimes_voice_status_and_recheck_asks_again()
    {
        using var t = new W4aTemp(); var rt = new FakeRuntime(); var vs = new StatusStub(); rt.VoiceStatus = vs;
        var (p, _) = await OpenAsync(t, rt);
        var a = (await p.GetSttModelStatusAsync(false, default)).Value!;
        Assert.Equal(SttModelKind.ModelMissing, a.Kind); Assert.Equal("the model file 'x.bin' does not exist", a.Reason); Assert.Equal(0, vs.Rechecks);
        var b = (await p.GetSttModelStatusAsync(true, default)).Value!;
        Assert.Equal(SttModelKind.Installed, b.Kind); Assert.True(b.IsReady); Assert.Equal(1, vs.Rechecks);
    }

    [Fact]
    public async Task Stt_status_without_a_runtime_or_without_voice_status_is_unavailable_never_invented()
    {
        using var t = new W4aTemp();
        var (none, _) = await OpenAsync(t);
        Assert.False((await none.GetSttModelStatusAsync(false, default)).IsAvailable);
        var (noVs, _) = await OpenAsync(new W4aTemp(), new FakeRuntime());
        var r = await noVs.GetSttModelStatusAsync(false, default);
        Assert.False(r.IsAvailable); Assert.Contains("does not report", r.UnavailableReason);
    }

    [Fact]
    public async Task Input_devices_come_from_the_catalog_and_a_failing_catalog_says_why()
    {
        using var t = new W4aTemp(); var cat = new FakeCatalog();
        var (p, _) = await OpenAsync(t, cat: cat);
        var l = (await p.ListInputDevicesAsync(default)).Value!;
        Assert.Equal(new[] { "Realtek Mic", "USB Headset" }, l.Select(x => x.Name)); Assert.Equal(new[] { 0, 2 }, l.Select(x => x.Index));
        cat.Throw = new InvalidOperationException("audio service stopped");
        var bad = await p.ListInputDevicesAsync(default);
        Assert.False(bad.IsAvailable); Assert.Contains("audio service stopped", bad.UnavailableReason);
    }

    [Fact]
    public async Task Test_speech_maps_every_kind_and_passes_device_and_duration()
    {
        using var t = new W4aTemp(); var tester = new StubTester();
        var (p, _) = await OpenAsync(t, tester: tester);
        var heard = await p.TestSpeechAsync(2, TimeSpan.FromSeconds(3), default);
        Assert.Equal(SpeechHeardKind.Heard, heard.Value!.Kind); Assert.Equal("hello", heard.Value.Text);
        Assert.Equal((2, TimeSpan.FromSeconds(3)), (tester.Calls[0].Dev, tester.Calls[0].Dur));

        tester.Result = new(SpeechTestKind.LowConfidence, "kuch", 0.2, null, "Realtek Mic");
        Assert.Equal(SpeechHeardKind.LowConfidence, (await p.TestSpeechAsync(null, TimeSpan.FromSeconds(3), default)).Value!.Kind);
        tester.Result = new(SpeechTestKind.NoSpeech, "", 0, "no speech recognised", "Realtek Mic");
        Assert.Equal(SpeechHeardKind.NoSpeech, (await p.TestSpeechAsync(null, TimeSpan.FromSeconds(3), default)).Value!.Kind);

        foreach (var k in new[] { SpeechTestKind.SttUnavailable, SpeechTestKind.MicFailed, SpeechTestKind.SttFailed })
        {
            tester.Result = new(k, "", 0, "exact reason for " + k, null);
            var r = await p.TestSpeechAsync(null, TimeSpan.FromSeconds(3), default);
            Assert.False(r.IsAvailable); Assert.Equal("exact reason for " + k, r.UnavailableReason);        // not wrapped, not shortened
        }
    }

    [Fact]
    public async Task Test_speech_with_no_model_configured_fails_with_the_real_transcribers_reason_and_opens_no_microphone()
    {
        using var t = new W4aTemp();
        // The real transcriber also looks in the app models folder (%LOCALAPPDATA%\Vaani\models): point it at an empty folder so this test does not depend on what is installed on the machine.
        var empty = Path.Combine(Path.GetTempPath(), "vaani-nomodel-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(empty);
        var old = Environment.GetEnvironmentVariable("VAANI_MODELS_DIR");
        Environment.SetEnvironmentVariable("VAANI_MODELS_DIR", empty);
        try
        {
            var (p, _) = await OpenAsync(t);                  // default tester: real WhisperNetTranscriber over the (empty) settings store, fake-free catalog never reached
            var r = await p.TestSpeechAsync(null, TimeSpan.FromMilliseconds(10), default);
            Assert.False(r.IsAvailable);
            Assert.Contains("stt.model.path", r.UnavailableReason);
        }
        finally { Environment.SetEnvironmentVariable("VAANI_MODELS_DIR", old); try { Directory.Delete(empty, true); } catch { } }
    }
}
