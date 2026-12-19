// VX-c test kit: an in-memory ISettingsPort for the Settings > Speech section, a scripted file picker. No microphone, model, dialog or network.
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;

namespace VAANI.Tests.VoiceHonesty.Settings;

internal sealed class SpeechSettingsPort : ISettingsPort
{
    public IReadOnlyList<string> ProviderNames { get; } = new[] { "OpenAI" };
    public Dictionary<string, string> Plain { get; } = new();
    public List<string> Log { get; } = new();
    public PortResult<SttModelStatus> Stt { get; set; } = PortResult<SttModelStatus>.Ok(new SttModelStatus(SttModelKind.NotConfigured, "setting 'stt.model.path' is empty (no Whisper ggml model is configured)", null));
    /// <summary>What a re-check (after the path was saved) answers; null = same as Stt.</summary>
    public PortResult<SttModelStatus>? AfterRecheck { get; set; }
    public int Rechecks, SttReads;
    public PortResult<IReadOnlyList<InputDeviceInfo>> Devices { get; set; } =
        PortResult<IReadOnlyList<InputDeviceInfo>>.Ok(new[] { new InputDeviceInfo(0, "Realtek Mic"), new InputDeviceInfo(1, "USB Headset") });
    public Func<int?, TimeSpan, CancellationToken, Task<PortResult<SpeechTestOutcome>>> OnTest { get; set; } =
        (_, _, _) => Task.FromResult(new PortResult<SpeechTestOutcome>(false, "the speech test is not set up in this test", null));
    public List<int?> TestDevices { get; } = new();
    public List<TimeSpan> TestDurations { get; } = new();
    public Func<string, string, PortResult>? SaveOverride { get; set; }

    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<ShellSettings>.Ok(new ShellSettings(new Dictionary<string, bool> { ["OpenAI"] = false }, UserLanguage.Hinglish, false)));
    public Task<PortResult> SaveAsync(ShellSettings s, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct)
    {
        Plain.TryGetValue(SettingKeys.SttModelPath, out var stt); Plain.TryGetValue(SettingKeys.InputDevice, out var dev); Plain.TryGetValue(SettingKeys.WakeWordRequired, out var wake);
        return Task.FromResult(PortResult<SettingsDetails>.Ok(new SettingsDetails(new[] { new ProviderDetail("OpenAI", false, null, null, null, false) }, null, 0m, "", stt ?? "", "")
        { InputDevice = dev ?? "", WakeWordRequired = SettingKeys.ParseOn(wake) }));
    }
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        Log.Add("set:" + key + "=" + value);
        if (SaveOverride?.Invoke(key, value) is { } r) return Task.FromResult(r);
        Plain[key] = value; return Task.FromResult(PortResult.Ok());
    }
    public Task<PortResult<SttModelStatus>> GetSttModelStatusAsync(bool recheck, CancellationToken ct)
    {
        if (recheck) { Rechecks++; Log.Add("recheck"); if (AfterRecheck is not null) Stt = AfterRecheck; } else SttReads++;
        return Task.FromResult(Stt);
    }
    public Task<PortResult<IReadOnlyList<InputDeviceInfo>>> ListInputDevicesAsync(CancellationToken ct) => Task.FromResult(Devices);
    public Task<PortResult<SpeechTestOutcome>> TestSpeechAsync(int? deviceIndex, TimeSpan duration, CancellationToken ct)
    {
        TestDevices.Add(deviceIndex); TestDurations.Add(duration);
        return OnTest(deviceIndex, duration, ct);
    }
}

internal sealed class ScriptedPicker : IFilePicker
{
    public string? Result; public Exception? Throw; public int Calls; public string? LastFilter, LastCurrent;
    public string? PickFile(string filter, string? currentPath)
    {
        Calls++; LastFilter = filter; LastCurrent = currentPath;
        if (Throw is not null) throw Throw;
        return Result;
    }
}

internal static class SpeechKit
{
    public static SettingsViewModel Vm(SpeechSettingsPort port, IFilePicker? picker = null) => new(port, post: null, applyUiLanguage: _ => { }, filePicker: picker);
    public static Task Settle() => Task.Delay(60);
    public static PortResult<SttModelStatus> Status(SttModelKind k, string? why = null, string? path = null) => PortResult<SttModelStatus>.Ok(new SttModelStatus(k, why, path));
    public static PortResult<SpeechTestOutcome> Heard(string text, double conf = 0.9, SpeechHeardKind k = SpeechHeardKind.Heard) =>
        PortResult<SpeechTestOutcome>.Ok(new SpeechTestOutcome(k, text, conf, "Realtek Mic"));
    public static PortResult<SpeechTestOutcome> Fail(string why) => new(false, why, null);

    public static IEnumerable<object[]> Languages => new[]
    {
        new object[] { VAANI.Shell.Theme.UiLanguage.English }, new object[] { VAANI.Shell.Theme.UiLanguage.Hindi }, new object[] { VAANI.Shell.Theme.UiLanguage.Hinglish },
    };
}
