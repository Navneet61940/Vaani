using System;
using System.Collections.Generic;
using System.Linq;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.Shell.Ports;
using VAANI.Wiring.Assembly;

namespace VAANI.Shell.Composition;

/// <summary>
/// ISettingsPort that exists from the first frame and forwards to the real <see cref="VAANI.Shell.ViewModels.SettingsPortAdapter"/> once the runtime
/// is attached (RuntimeHost.Settings). Before that it answers "starting..." / the start failure; if the runtime has no settings stores it says so.
/// The provider names are the fixed external providers of the default definitions, so the switches exist before the runtime does.
/// </summary>
public sealed class RuntimeSettingsPort : ISettingsPort
{
    public const string NoStores = "the settings store is not connected in this runtime";
    private readonly RuntimeHost _host;

    public RuntimeSettingsPort(RuntimeHost host)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        ProviderNames = VaaniRuntimeFactory.DefaultDefinitions().Where(d => d.IsExternal).Select(d => d.DisplayName).ToList();
    }

    public IReadOnlyList<string> ProviderNames { get; }

    private ISettingsPort? Inner => _host.State == RuntimeHostState.Ready ? _host.Settings : null;
    private string Why => _host.State == RuntimeHostState.Ready ? NoStores : _host.NotReadyText;

    private Task<PortResult> Run(Func<ISettingsPort, Task<PortResult>> f) => Inner is { } i ? f(i) : Task.FromResult(PortResult.Unavailable(Why));
    private Task<PortResult<T>> Run<T>(Func<ISettingsPort, Task<PortResult<T>>> f) => Inner is { } i ? f(i) : Task.FromResult(PortResult<T>.Unavailable(Why));

    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) => Run(i => i.LoadAsync(ct));
    public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Run(i => i.SaveAsync(settings, ct));
    public Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) => Run(i => i.LoadDetailsAsync(ct));
    public Task<PortResult> SaveProviderKeyAsync(string providerName, SecureString key, CancellationToken ct) => Run(i => i.SaveProviderKeyAsync(providerName, key, ct));
    public Task<PortResult> SaveProviderTermsAsync(ProviderTerms terms, CancellationToken ct) => Run(i => i.SaveProviderTermsAsync(terms, ct));
    public Task<PortResult> SaveMonthlyCapAsync(decimal? cap, CancellationToken ct) => Run(i => i.SaveMonthlyCapAsync(cap, ct));
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) => Run(i => i.SaveSettingAsync(key, value, ct));
    public Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) => Run(i => i.ReadSettingAsync(key, ct));
    public Task<PortResult> SetLevel3Async(bool enabled, CancellationToken ct) => Run(i => i.SetLevel3Async(enabled, ct));
    public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) => Run(i => i.GetSpeechStatusAsync(ct));
    public Task<PortResult<SttModelStatus>> GetSttModelStatusAsync(bool recheck, CancellationToken ct) => Run(i => i.GetSttModelStatusAsync(recheck, ct));
    public Task<PortResult<IReadOnlyList<InputDeviceInfo>>> ListInputDevicesAsync(CancellationToken ct) => Run(i => i.ListInputDevicesAsync(ct));
    public Task<PortResult<SpeechTestOutcome>> TestSpeechAsync(int? deviceIndex, TimeSpan duration, CancellationToken ct) => Run(i => i.TestSpeechAsync(deviceIndex, duration, ct));
    public Task<PortResult<SttEngineStatus>> GetSttEngineStatusAsync(bool recheck, CancellationToken ct) => Run(i => i.GetSttEngineStatusAsync(recheck, ct));
    // these two had no forward (the interface default answered "not connected" in the running app)
    public Task<PortResult<VoiceTestOutcome>> TestVoiceAsync(string line, UserLanguage language, CancellationToken ct) => Run(i => i.TestVoiceAsync(line, language, ct));
    // FX 2026-12-14 (D): the OpenRouter card (forwarded, so the running app never answers with the interface default)
    public Task<PortResult<OpenRouterCardState>> LoadOpenRouterAsync(bool refreshList, CancellationToken ct) => Run(i => i.LoadOpenRouterAsync(refreshList, ct));
    public Task<PortResult> SaveOpenRouterKeyAsync(SecureString key, CancellationToken ct) => Run(i => i.SaveOpenRouterKeyAsync(key, ct));
    public Task<PortResult> RemoveOpenRouterKeyAsync(CancellationToken ct) => Run(i => i.RemoveOpenRouterKeyAsync(ct));
    public Task<PortResult> SetOpenRouterModelAsync(string modelId, CancellationToken ct) => Run(i => i.SetOpenRouterModelAsync(modelId, ct));
    public Task<PortResult> SetOpenRouterBrainAsync(bool on, CancellationToken ct) => Run(i => i.SetOpenRouterBrainAsync(on, ct));
    public Task<PortResult> SetOpenRouterFreeConsentAsync(bool on, CancellationToken ct) => Run(i => i.SetOpenRouterFreeConsentAsync(on, ct));
    public Task<PortResult<VAANI.Wiring.OpenRouterTestResult>> TestOpenRouterModelAsync(string modelId, CancellationToken ct) => Run(i => i.TestOpenRouterModelAsync(modelId, ct));
    // BR 2026-12-19: the Brains page
    public Task<PortResult<BrainsState>> LoadBrainsAsync(CancellationToken ct) => Run(i => i.LoadBrainsAsync(ct));
    public Task<PortResult> SaveBrainKeyAsync(string providerId, SecureString key, CancellationToken ct) => Run(i => i.SaveBrainKeyAsync(providerId, key, ct));
    public Task<PortResult> RemoveBrainKeyAsync(string providerId, CancellationToken ct) => Run(i => i.RemoveBrainKeyAsync(providerId, ct));
    public Task<PortResult> SetBrainEnabledAsync(string providerId, bool on, CancellationToken ct) => Run(i => i.SetBrainEnabledAsync(providerId, on, ct));
    public Task<PortResult> SetBrainModelAsync(string providerId, string model, CancellationToken ct) => Run(i => i.SetBrainModelAsync(providerId, model, ct));
    public Task<PortResult> SetBrainBaseUrlAsync(string providerId, string url, CancellationToken ct) => Run(i => i.SetBrainBaseUrlAsync(providerId, url, ct));
    public Task<PortResult> SetBrainOrderAsync(IReadOnlyList<string> providerIds, CancellationToken ct) => Run(i => i.SetBrainOrderAsync(providerIds, ct));
    public Task<PortResult<VAANI.Wiring.BrainTestResult>> TestBrainAsync(string providerId, string model, string baseUrl, CancellationToken ct) => Run(i => i.TestBrainAsync(providerId, model, baseUrl, ct));
}
