using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading;
using System.Threading.Tasks;
using VAANI.App.Composition;
using VAANI.App.Core;
using VAANI.Brain.Gateway;
using VAANI.Shell.Ports;
using VAANI.Native.Mic;
using VAANI.Wiring;
using VAANI.Wiring.Models;
using VAANI.Wiring.Persistence;
using VAANI.Wiring.Secrets;
using VAANI.Wiring.Voice;

namespace VAANI.Shell.ViewModels;

/// <summary>
/// ISettingsPort over the real stores: provider switches/prices/cap (ProviderSettingsStore + GatewayHub), keys (DpapiSecretProvider, DPAPI
/// for this Windows user), plain settings (SettingsService), Level 3 (SettingsService + Level3PermissionSettings.ApplyAsync) and the
/// speech facts the runtime reports (IVaaniRuntime.Unavailable). Only external providers appear as switches (the local brain is always on).
/// A key arrives as a SecureString, is turned into text only for the encrypt call and is never stored, logged or returned.
/// </summary>
public sealed class SettingsPortAdapter : ISettingsPort
{
    private readonly ProviderSettingsStore _store;
    private readonly GatewayHub _hub;
    private readonly DpapiSecretProvider _secrets;
    private readonly SettingsService _settings;
    private readonly Level3PermissionSettings _level3;
    private readonly IVaaniRuntime? _runtime;
    private readonly Func<IReadOnlyList<string>>? _voices;
    private readonly IReadOnlyList<ProviderDefinition> _external;
    private readonly IMicDeviceCatalog _devices;
    private readonly ISpeechTester? _tester;

    /// <param name="voices">Lists installed voice names (for example from the Windows voice catalog). Null = "not available yet" is shown.</param>
    public SettingsPortAdapter(ProviderSettingsStore store, GatewayHub hub, DpapiSecretProvider secrets, SettingsService settings,
        Level3PermissionSettings level3, IVaaniRuntime? runtime = null, Func<IReadOnlyList<string>>? voices = null,
        IMicDeviceCatalog? devices = null, ISpeechTester? speechTester = null)
    {
        _devices = devices ?? new NAudioMicDeviceCatalog(); _tester = speechTester;
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _hub = hub ?? throw new ArgumentNullException(nameof(hub));
        _secrets = secrets ?? throw new ArgumentNullException(nameof(secrets));
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _level3 = level3 ?? throw new ArgumentNullException(nameof(level3));
        _runtime = runtime; _voices = voices;
        _external = store.Definitions.Where(d => d.IsExternal).ToList();
        ProviderNames = _external.Select(d => d.DisplayName).ToList();
    }

    public IReadOnlyList<string> ProviderNames { get; }

    /// <summary>A refusal or failure in plain words (not "not available yet": the thing exists, the change was refused).</summary>
    private static PortResult Fail(string why) => new(false, why);

    private ProviderDefinition? Def(string name) =>
        _external.FirstOrDefault(d => string.Equals(d.DisplayName, name, StringComparison.OrdinalIgnoreCase) || string.Equals(d.Id, name, StringComparison.OrdinalIgnoreCase));

    public async Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct)
    {
        var (s, err) = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (s is null) return PortResult<ShellSettings>.Unavailable("settings could not be read (" + err + ")");
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return PortResult<ShellSettings>.Unavailable("settings could not be read (" + all.Error!.Message + ")");
        var on = _external.ToDictionary(d => d.DisplayName, d => s.Find(d.Id)?.Enabled == true);
        all.Value!.TryGetValue(Level3PermissionSettings.SettingKey, out var l3raw);
        all.Value!.TryGetValue(SettingKeys.ReplyLanguage, out var langRaw);
        var lang = UserLanguages.Parse(langRaw);   // missing / auto / empty / unknown = Hinglish
        if (!VAANI.Core.Language.VaaniLanguage.IsCanonical(langRaw))
        {
            // migration (owner decision 2026-12-13, no auto-detect): a fresh profile or an old "auto" / unknown value is written back as the canonical value
            var w = await _settings.UpdateAsync(SettingKeys.ReplyLanguage, UserLanguages.ToStored(lang), ct).ConfigureAwait(false);
            VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = SettingKeys.ReplyLanguage, ok = w.Ok, value = UserLanguages.ToStored(lang), migrated_from = langRaw is null ? "(none)" : langRaw.Length > 20 ? langRaw[..20] : langRaw });
        }
        ApplyLanguageToRuntime(lang);
        return PortResult<ShellSettings>.Ok(new ShellSettings(on, lang, !Level3PermissionSettings.Parse(l3raw).IsOff));
    }

    /// <summary>The runtime (typed turns + the voice loop) uses the person's language at once.</summary>
    private void ApplyLanguageToRuntime(UserLanguage lang)
    {
        try { (_runtime as VaaniRuntime)?.SetLanguageSetting(UserLanguages.ToCode(lang)); } catch (Exception) { /* the runtime reads the stored value at its next start */ }
    }

    /// <summary>Saves the provider switches and the person's language (conversation.language: hinglish / hi / en). Level 3 goes through <see cref="SetLevel3Async"/>.</summary>
    public async Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct)
    {
        var langValue = UserLanguages.ToStored(settings.Language);
        var stored = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        var storedLang = stored.Ok && stored.Value!.TryGetValue(SettingKeys.ReplyLanguage, out var sl) ? sl : null;
        if (!string.Equals(storedLang, langValue, StringComparison.Ordinal))
        {
            var w = await _settings.UpdateAsync(SettingKeys.ReplyLanguage, langValue, ct).ConfigureAwait(false);
            VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = SettingKeys.ReplyLanguage, ok = w.Ok, value = langValue });
            if (!w.Ok) return Fail(w.Error!.Message);
        }
        ApplyLanguageToRuntime(settings.Language);
        foreach (var d in _external)
        {
            if (!settings.ProvidersOn.TryGetValue(d.DisplayName, out var on)) continue;
            var cur = (await _store.LoadAsync(ct).ConfigureAwait(false)).Settings?.Find(d.Id);
            if (cur is not null && cur.Enabled == on) continue;
            var r = await _store.SetEnabledAsync(d.Id, on, ct).ConfigureAwait(false);
            if (!r.Ok) return Fail(r.Error ?? "the setting was refused");
        }
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct)
    {
        var (s, err) = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (s is null) return PortResult<SettingsDetails>.Unavailable("provider settings could not be read (" + err + ")");
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return PortResult<SettingsDetails>.Unavailable("settings could not be read (" + all.Error!.Message + ")");
        string Get(string k) => all.Value!.TryGetValue(k, out var v) ? v ?? "" : "";
        var list = new List<ProviderDetail>();
        foreach (var d in _external)
        {
            var p = s.Find(d.Id);
            var hasKey = !string.IsNullOrWhiteSpace(p?.SecretName) && _secrets.Has(p!.SecretName!);
            list.Add(new ProviderDetail(d.DisplayName, p?.Enabled == true, p?.Model, p?.Price?.InputPerMillion, p?.Price?.OutputPerMillion, hasKey));
        }
        var piper = VAANI.Native.Tts.PiperLocator.Locate();
        return PortResult<SettingsDetails>.Ok(new SettingsDetails(list, s.MonthlyCap, _hub.BudgetUsed,
            Get(SettingKeys.UiLanguage), Get(SettingKeys.SttModelPath), Get(SettingKeys.EmbeddingsModelPath))
            {
                MinimizeToTray = SettingKeys.ParseOn(Get(SettingKeys.MinimizeToTray)),
                Avatar = new AvatarOptions(Get(SettingKeys.AvatarModelPath).Trim(), AvatarOptions.ParseLatency(Get(SettingKeys.AvatarLipSyncLatencyMs)),
                    AvatarOptions.ParseQuality(Get(SettingKeys.AvatarHologramQuality)), SettingKeys.ParseOn(Get(SettingKeys.AvatarReduceMotion)), AvatarOptions.ParseStyle(Get(SettingKeys.AvatarStyle)), AvatarOptions.ParseLook(Get(SettingKeys.AvatarLook)), AvatarOptions.ParseFraming(Get(SettingKeys.AvatarFraming))),
                InputDevice = Get(SettingKeys.InputDevice).Trim(),
                WakeWordRequired = SettingKeys.ParseOn(Get(SettingKeys.WakeWordRequired)),
                SpeakTypedReplies = SettingKeys.ParseOn(Get(SettingKeys.SpeakTypedReplies)),
                VoiceEngine = VAANI.Native.Tts.PiperVoiceOutput.ParseChoice(Get(SettingKeys.VoiceEngine)) == VAANI.Native.Tts.VoiceEngineChoice.Piper ? "piper" : "windows",
                PiperAvailable = piper.Available,
                PiperUnavailableReason = piper.Reason,
                SttEngine = SttEngineSelector.Parse(Get(SettingKeys.SttEngine)) == SttEngineKind.VoiceMic ? "voicemic" : "whisper",
            });
    }

    public async Task<PortResult> SaveProviderKeyAsync(string providerName, SecureString key, CancellationToken ct)
    {
        var d = Def(providerName);
        if (d is null) return Fail("unknown provider");
        var secretName = (await _store.LoadAsync(ct).ConfigureAwait(false)).Settings?.Find(d.Id)?.SecretName ?? d.DefaultSecretName;
        if (string.IsNullOrWhiteSpace(secretName)) return Fail("this provider has no key name");
        var ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.SecureStringToGlobalAllocUnicode(key);
            var text = Marshal.PtrToStringUni(ptr) ?? "";   // transient: goes straight into the encrypt call below
            var r = _secrets.Set(secretName, text);
            if (!r.Ok) return Fail(r.Message);   // messages never carry the value
        }
        finally { if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SaveProviderTermsAsync(ProviderTerms t, CancellationToken ct)
    {
        var d = Def(t.ProviderName);
        if (d is null) return Fail("unknown provider");
        ProviderPrice? price = t.PriceInPerMillion is { } pi && t.PriceOutPerMillion is { } po ? new ProviderPrice(pi, po) : null;
        if (price is null && (t.PriceInPerMillion is not null || t.PriceOutPerMillion is not null))
            return Fail("both prices are needed (input and output), or leave both empty");
        var m = await _store.SetModelAsync(d.Id, t.Model, ct).ConfigureAwait(false);
        if (!m.Ok) return Fail(m.Error ?? "refused");
        var p = await _store.SetPriceAsync(d.Id, price, ct).ConfigureAwait(false);
        if (!p.Ok) return Fail(p.Error ?? "refused");
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SaveMonthlyCapAsync(decimal? cap, CancellationToken ct)
    {
        var r = await _store.SetMonthlyCapAsync(cap, ct).ConfigureAwait(false);
        if (!r.Ok) return Fail(r.Error ?? "refused");
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct)
    {
        if (key is not (SettingKeys.UiLanguage or SettingKeys.SttModelPath or SettingKeys.EmbeddingsModelPath or SettingKeys.MinimizeToTray
                or SettingKeys.AvatarModelPath or SettingKeys.AvatarLipSyncLatencyMs or SettingKeys.AvatarHologramQuality or SettingKeys.AvatarReduceMotion or SettingKeys.AvatarStyle or SettingKeys.AvatarLook or SettingKeys.AvatarFraming
                or SettingKeys.InputDevice or SettingKeys.WakeWordRequired or SettingKeys.SpeakTypedReplies or VAANI.Diagnostics.SupportMode.SettingKey
                or SettingKeys.VoiceEngine or VAANI.Wiring.Models.BrainTimeBudget.RemoteTimeoutSettingKey
                or SettingKeys.SttEngine or SettingKeys.SttVoiceMicPython or SettingKeys.SttVoiceMicModel or SettingKeys.SttVoiceMicOffered
                // FX 2026-12-14 (E6): the news feed list and the weather city of Settings > Brain & internet
                or VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey or VAANI.Wiring.Research.PublicDataLookup.CitySettingKey))
            return Fail("this setting cannot be changed from here");
        if (key == VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey)
        {
            var lines = value.Split(new[] { '\n', '\r', ',', ';', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (lines.Any(l => !VAANI.Wiring.Research.PublicDataLookup.IsFeedUrl(l))) return Fail("every feed must be an https address (one per line)");
            if (lines.Length > VAANI.Wiring.Research.PublicDataLookup.MaxFeeds) return Fail("at most " + VAANI.Wiring.Research.PublicDataLookup.MaxFeeds + " feeds");
            value = string.Join("\n", lines);
        }
        if (key == VAANI.Wiring.Research.PublicDataLookup.CitySettingKey && (value.Trim().Length > 60 || value.Any(char.IsControl)))
            return Fail("the city name is too long");
        if (key == SettingKeys.SttEngine && !(string.Equals(value.Trim(), "whisper", StringComparison.OrdinalIgnoreCase) || string.Equals(value.Trim(), "voicemic", StringComparison.OrdinalIgnoreCase)))
            return Fail("the speech recognition engine must be whisper or voicemic");
        if (key is SettingKeys.SttVoiceMicPython or SettingKeys.SttVoiceMicModel && value.Trim().Length > 0 && !System.IO.Path.IsPathFullyQualified(value.Trim().Trim('"')))
            return Fail("the path must be empty (found automatically) or a full path");
        if (key == SettingKeys.InputDevice && value.Trim().Length > 0 && !(int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out _)))
            return Fail("the microphone must be empty (default) or a device number");
        if (key == SettingKeys.SpeakTypedReplies && !(string.Equals(value.Trim(), "on", StringComparison.OrdinalIgnoreCase) || string.Equals(value.Trim(), "off", StringComparison.OrdinalIgnoreCase)))
            return Fail("the typed reply speech setting must be on or off");
        if (key == SettingKeys.WakeWordRequired && !(string.Equals(value.Trim(), "on", StringComparison.OrdinalIgnoreCase) || string.Equals(value.Trim(), "off", StringComparison.OrdinalIgnoreCase)))
            return Fail("the wake word setting must be on or off");
        if (key == SettingKeys.VoiceEngine && !(string.Equals(value.Trim(), "piper", StringComparison.OrdinalIgnoreCase) || string.Equals(value.Trim(), "windows", StringComparison.OrdinalIgnoreCase)))
            return Fail("the voice engine must be windows or piper");
        if (key == SettingKeys.VoiceEngine && string.Equals(value.Trim(), "piper", StringComparison.OrdinalIgnoreCase) && !VAANI.Native.Tts.PiperLocator.Locate().Available)
            return Fail(VAANI.Native.Tts.PiperLocator.Locate().Reason);
        if (key == VAANI.Wiring.Models.BrainTimeBudget.RemoteTimeoutSettingKey
            && !(int.TryParse(value.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out var secs) && secs >= VAANI.Wiring.Models.BrainTimeBudget.MinRemoteSeconds && secs <= VAANI.Wiring.Models.BrainTimeBudget.MaxRemoteSeconds))
            return Fail("the remote brain wait must be a whole number of seconds from 10 to 300");
        if (key == SettingKeys.AvatarHologramQuality && !AvatarOptions.IsQualityCode(value)) return Fail("quality must be low, medium or high");
        if (key == SettingKeys.AvatarStyle && !AvatarOptions.IsStyleCode(value)) return Fail("avatar style must be photo, scan, builtin or code");
        if (key == SettingKeys.AvatarFraming && !AvatarOptions.IsFramingCode(value)) return Fail("avatar framing must be auto, full or bust");
        if (key == SettingKeys.AvatarLook && !AvatarOptions.IsLookCode(value)) return Fail("avatar look must be natural or hologram");
        if (key == SettingKeys.AvatarLipSyncLatencyMs
            && (!int.TryParse(value?.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out var ms)
                || ms < AvatarOptions.MinLatencyMs || ms > AvatarOptions.MaxLatencyMs))
            return Fail("lip-sync timing must be a whole number from " + AvatarOptions.MinLatencyMs + " to +" + AvatarOptions.MaxLatencyMs + " ms");
        var r = await _settings.UpdateAsync(key, value, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key, ok = r.Ok, value = VAANI.Wiring.Diagnostics.SettingsProbe.Present(key, value is { Length: > 80 } ? value[..80] : value) });
        return r.Ok ? PortResult.Ok() : Fail(r.Error!.Message);
    }

    /// <summary>Reads one stored plain setting (unset = ""). Only the keys this view owns are readable from here.</summary>
    public async Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct)
    {
        if (key is not (VAANI.Diagnostics.SupportMode.SettingKey or SettingKeys.VoiceEngine or VAANI.Wiring.Models.BrainTimeBudget.RemoteTimeoutSettingKey
                or SettingKeys.SttEngine or SettingKeys.SttVoiceMicOffered
                // SU 2026-12-14: the redesigned page's own plain keys (internet search without asking, page colours, simple / advanced)
                or SettingsViewModel.WebSearchKey or SettingsViewModel.ThemeKey or SettingsViewModel.ViewKey
                or VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey or VAANI.Wiring.Research.PublicDataLookup.CitySettingKey))
            return PortResult<string>.Unavailable("this setting cannot be read from here");
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return PortResult<string>.Unavailable("settings could not be read (" + all.Error!.Message + ")");
        return PortResult<string>.Ok(all.Value!.TryGetValue(key, out var v) ? v ?? "" : "");
    }

    /// <summary>Writes permissions.level3 and applies it with Level3PermissionSettings.ApplyAsync (which reads the store back: fail closed).</summary>
    public async Task<PortResult> SetLevel3Async(bool enabled, CancellationToken ct)
    {
        var w = await _settings.UpdateAsync(Level3PermissionSettings.SettingKey, enabled ? "on" : "off", ct).ConfigureAwait(false);
        if (!w.Ok) return Fail(w.Error!.Message);
        var a = await _level3.ApplyAsync(ct).ConfigureAwait(false);
        if (!a.Ok) return Fail(a.Error?.Message ?? "Level 3 could not be applied");
        return a.Value!.IsOff == !enabled ? PortResult.Ok() : Fail("Level 3 did not take the new value");
    }

    public Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct)
    {
        if (_runtime is null) return Task.FromResult(PortResult<SpeechStatus>.Unavailable("the runtime is not started"));
        var missing = _runtime.Unavailable.ToDictionary(u => u.Id, u => u.PlainReason, StringComparer.OrdinalIgnoreCase);
        EngineStatus E(string id) => missing.TryGetValue(id, out var why) ? new(id, false, why) : new(id, true, "");
        var engines = new[] { E("speech_to_text"), E("text_to_speech"), E("microphone") };
        IReadOnlyList<string> voices = Array.Empty<string>(); var note = "";
        if (_voices is null) note = "the voice list is not connected";
        else
        {
            try { voices = _voices(); if (voices.Count == 0) note = "no voices were reported"; }
            catch (Exception ex) when (ex is not OperationCanceledException) { note = "the voice list could not be read (" + ex.GetType().Name + ")"; }
        }
        return Task.FromResult(PortResult<SpeechStatus>.Ok(new SpeechStatus(engines, voices, note)));
    }

    public async Task<PortResult<SttModelStatus>> GetSttModelStatusAsync(bool recheck, CancellationToken ct)
    {
        var vs = _runtime?.VoiceStatus;
        if (_runtime is null) return PortResult<SttModelStatus>.Unavailable("the runtime is not started");
        if (vs is null) return PortResult<SttModelStatus>.Unavailable("this runtime does not report the speech-to-text state");
        try
        {
            var a = recheck ? await vs.RecheckSpeechToTextAsync(ct).ConfigureAwait(false) : vs.SpeechToText;
            return PortResult<SttModelStatus>.Ok(new SttModelStatus(Map(a.Kind), a.Reason, a.ModelPath));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new PortResult<SttModelStatus>(false, "the speech-to-text check failed (" + ex.GetType().Name + "): " + ex.Message, null);
        }
    }

    private static SttModelKind Map(SttAvailabilityKind k) => k switch
    {
        SttAvailabilityKind.Installed => SttModelKind.Installed,
        SttAvailabilityKind.NotConfigured => SttModelKind.NotConfigured,
        SttAvailabilityKind.ModelMissing => SttModelKind.ModelMissing,
        SttAvailabilityKind.ModelInvalid => SttModelKind.ModelInvalid,
        SttAvailabilityKind.RuntimeMissing => SttModelKind.RuntimeMissing,
        _ => SttModelKind.NoTranscriber,
    };

    public Task<PortResult<IReadOnlyList<InputDeviceInfo>>> ListInputDevicesAsync(CancellationToken ct)
    {
        try
        {
            IReadOnlyList<InputDeviceInfo> l = _devices.List().Select(d => new InputDeviceInfo(d.Index, d.Name)).ToList();
            return Task.FromResult(PortResult<IReadOnlyList<InputDeviceInfo>>.Ok(l));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return Task.FromResult(new PortResult<IReadOnlyList<InputDeviceInfo>>(false, "the microphone list could not be read (" + ex.GetType().Name + "): " + ex.Message, null));
        }
    }

    public async Task<PortResult<SpeechTestOutcome>> TestSpeechAsync(int? deviceIndex, TimeSpan duration, CancellationToken ct)
    {
        // stt.engine = voicemic: the test records the same way and transcribes with the runtime's voicemic engine (its sidecar), never Whisper
        var tester = _tester ?? (SttEngineSelector.Parse(ReadSettingNow(SettingKeys.SttEngine)) == SttEngineKind.VoiceMic
            ? ((_runtime as VaaniRuntime)?.SttEngines?.VoiceMic is { } vm
                ? SpeechTestService.CreateVoiceMic(vm)
                : null)
            : SpeechTestService.CreateDefault(ReadSettingNow));
        if (tester is null) return new PortResult<SpeechTestOutcome>(false, "voicemic is chosen but the runtime has no voicemic engine (the runtime is not started or brings its own microphone)", null);
        // the test listens in the person's language (conversation.language; never "auto": owner decision 2026-12-13)
        var r = await tester.RunAsync(deviceIndex, duration, VAANI.Core.Language.VaaniLanguage.SttTag(VAANI.Core.Language.VaaniLanguage.Parse(ReadSettingNow(SettingKeys.ReplyLanguage))), ct).ConfigureAwait(false);
        return r.Kind switch
        {
            VAANI.Wiring.Voice.SpeechTestKind.Heard => PortResult<SpeechTestOutcome>.Ok(new(SpeechHeardKind.Heard, r.Text, r.Confidence, r.Device)),
            VAANI.Wiring.Voice.SpeechTestKind.LowConfidence => PortResult<SpeechTestOutcome>.Ok(new(SpeechHeardKind.LowConfidence, r.Text, r.Confidence, r.Device)),
            VAANI.Wiring.Voice.SpeechTestKind.NoSpeech => PortResult<SpeechTestOutcome>.Ok(new(SpeechHeardKind.NoSpeech, "", 0, r.Device)),
            _ => new PortResult<SpeechTestOutcome>(false, r.Reason ?? "the speech test failed", null),
        };
    }

    public async Task<PortResult<VoiceTestOutcome>> TestVoiceAsync(string line, UserLanguage language, CancellationToken ct)
    {
        if (_runtime is null) return PortResult<VoiceTestOutcome>.Unavailable("the runtime is not started");
        if ((_runtime as VaaniRuntime)?.SpeechOutput is not VAANI.App.Interact.IVoiceEngineTest tester)
            return PortResult<VoiceTestOutcome>.Unavailable("this runtime has no voice engine that can be tested (no speaking voice is connected)");
        var lang = UserLanguages.ToCode(language);
        try
        {
            var r = await tester.TestVoiceAsync(line, lang, ct).ConfigureAwait(false);
            VAANI.Diagnostics.VaaniLog.Info("voice.test", new { engine = r.Engine, spoken = r.Spoken, first_audio_ms = r.FirstAudioMs, total_ms = r.TotalMs });
            return r.Spoken ? PortResult<VoiceTestOutcome>.Ok(new VoiceTestOutcome(r.Engine, r.FirstAudioMs, r.TotalMs))
                : new PortResult<VoiceTestOutcome>(false, r.Reason ?? "the voice engine did not speak", null);
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new PortResult<VoiceTestOutcome>(false, "the voice test failed (" + ex.GetType().Name + ")", null); }
    }

    public async Task<PortResult<SttEngineStatus>> GetSttEngineStatusAsync(bool recheck, CancellationToken ct)
    {
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        if (!all.Ok) return PortResult<SttEngineStatus>.Unavailable("settings could not be read (" + all.Error!.Message + ")");
        var kind = SttEngineSelector.Parse(all.Value!.TryGetValue(SettingKeys.SttEngine, out var e) ? e : null);
        var engines = (_runtime as VaaniRuntime)?.SttEngines;
        if (kind == SttEngineKind.Whisper)
            return PortResult<SttEngineStatus>.Ok(new SttEngineStatus("whisper", true, "Whisper on the whole sentence (no live text)."));
        if (engines?.VoiceMic is not { } vm)
            return PortResult<SttEngineStatus>.Ok(new SttEngineStatus("voicemic", false, "voicemic is chosen but this runtime has no voicemic engine (the runtime is not started or brings its own microphone)."));
        if (recheck) vm.ResetFault();
        var (ready, detail) = VoiceMicStatus.Describe(vm);
        return PortResult<SttEngineStatus>.Ok(new SttEngineStatus("voicemic", ready, detail));
    }

    /// <summary>The default install of the setup (venv python, model, cached engine library) for this user: files only.</summary>
    public Task<PortResult<bool>> IsVoiceMicInstalledAsync(CancellationToken ct)
    {
        try { return Task.FromResult(PortResult<bool>.Ok(VAANI.Native.Stt.VoiceMic.VoiceMicInstall.Check().IsComplete)); }
        catch (Exception ex) when (ex is not OperationCanceledException) { return Task.FromResult(new PortResult<bool>(false, "the voicemic install check failed (" + ex.GetType().Name + ")", false)); }
    }

    // ---- FX 2026-12-14 (D): the OpenRouter card ----

    /// <summary>The OpenRouter model list service (set by the launcher; null = the card says "not connected").</summary>
    public VAANI.Wiring.OpenRouterModels? OpenRouter { get; init; }

    /// <summary>The transport of "Test this model" (the app's own HTTP transport; tests: a fake).</summary>
    public IHttpTransport? OpenRouterTransport { get; init; }

    private const string OrId = VAANI.Wiring.Assembly.VaaniRuntimeFactory.OpenRouterProviderId;

    public async Task<PortResult<OpenRouterCardState>> LoadOpenRouterAsync(bool refreshList, CancellationToken ct)
    {
        if (OpenRouter is null) return PortResult<OpenRouterCardState>.Unavailable("the OpenRouter model list is not connected");
        var list = await OpenRouter.LoadAsync(refreshList, ct).ConfigureAwait(false);
        var (s, err) = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (s is null) return PortResult<OpenRouterCardState>.Unavailable("provider settings could not be read (" + err + ")");
        var p = s.Find(OrId);
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        var brain = p?.Enabled == true;   // the provider's own switch is the brain switch
        var keySaved = !string.IsNullOrWhiteSpace(p?.SecretName) && _secrets.Has(p!.SecretName!);
        var free = all.Ok && all.Value!.TryGetValue(VAANI.Wiring.CloudBrainRoute.FreeConsentKey, out var fc) && VAANI.Wiring.CloudBrainRoute.IsOn(fc);
        return PortResult<OpenRouterCardState>.Ok(new OpenRouterCardState(list, p?.Model ?? VAANI.Wiring.OpenRouterModels.DefaultModel, keySaved, brain, p?.Enabled == true) { FreeConsent = free });
    }

    public async Task<PortResult> SaveOpenRouterKeyAsync(SecureString key, CancellationToken ct)
    {
        var ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.SecureStringToGlobalAllocUnicode(key);
            var text = Marshal.PtrToStringUni(ptr) ?? "";   // transient: goes straight into the encrypt call below
            if (text.Trim().Length == 0) return Fail("the key is empty");
            var r = _secrets.Set(SecretNames.OpenRouterKey, text.Trim());
            if (!r.Ok) return Fail(r.Message);   // messages never carry the value
        }
        finally { if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "openrouter.key", by = "person", value = "<saved>" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> RemoveOpenRouterKeyAsync(CancellationToken ct)
    {
        var r = _secrets.Delete(SecretNames.OpenRouterKey);
        if (!r.Ok && _secrets.Has(SecretNames.OpenRouterKey)) return Fail(r.Message);
        await _store.SetEnabledAsync(OrId, false, ct).ConfigureAwait(false);   // no key = no OpenRouter brain
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "openrouter.key", by = "person", value = "<removed>" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetOpenRouterModelAsync(string modelId, CancellationToken ct)
    {
        var id = OpenRouter?.Validate(modelId) ?? VAANI.Wiring.OpenRouterModels.NormalizeId(modelId);
        if (id is null) return Fail("that is not an OpenRouter model id (vendor/model)");
        var m = await _store.SetModelAsync(OrId, id, ct).ConfigureAwait(false);
        if (!m.Ok) return Fail(m.Error ?? "refused");
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "gateway.provider.openrouter.model", by = "person", value = id });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetOpenRouterBrainAsync(bool on, CancellationToken ct)
    {
        if (on && !_secrets.Has(SecretNames.OpenRouterKey)) return Fail("save an OpenRouter key first");
        var e = await _store.SetEnabledAsync(OrId, on, ct).ConfigureAwait(false);
        if (!e.Ok) return Fail(e.Error ?? "refused");
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "gateway.provider.openrouter.enabled", by = "person", value = on ? "on" : "off" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetOpenRouterFreeConsentAsync(bool on, CancellationToken ct)
    {
        var w = await _settings.UpdateAsync(VAANI.Wiring.CloudBrainRoute.FreeConsentKey, on ? "on" : "off", ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = VAANI.Wiring.CloudBrainRoute.FreeConsentKey, by = "person", value = on ? "on" : "off" });
        return w.Ok ? PortResult.Ok() : Fail(w.Error!.Message);
    }

    public async Task<PortResult<VAANI.Wiring.OpenRouterTestResult>> TestOpenRouterModelAsync(string modelId, CancellationToken ct)
    {
        var id = OpenRouter?.Validate(modelId) ?? modelId?.Trim();
        if (string.IsNullOrWhiteSpace(id)) return new(false, "choose a model first", null);
        var transport = OpenRouterTransport ?? new VAANI.Brain.Gateway.Http.HttpClientTransport(VAANI.Brain.Gateway.Http.HttpClientTransport.CreateDefaultClient());
        var r = await VAANI.Wiring.OpenRouterModels.TestAsync(id, transport, _secrets, SecretNames.OpenRouterKey, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Info("openrouter.test", new { model = r.Model, ok = r.Ok, ms = r.LatencyMs, error = r.Error });
        return PortResult<VAANI.Wiring.OpenRouterTestResult>.Ok(r);
    }

    // ---- BR 2026-12-19: the Brains page ----

    private static readonly System.Collections.Generic.Dictionary<string, string> BrainKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        ["openrouter"] = SecretNames.OpenRouterKey, ["gemini"] = SecretNames.GeminiKey, ["claude"] = SecretNames.ClaudeKey, ["openai"] = SecretNames.OpenAiKey, ["custom"] = SecretNames.CustomKey,
    };

    private ProviderDefinition? BrainDef(string id) => _external.FirstOrDefault(d => string.Equals(d.Id, id, StringComparison.OrdinalIgnoreCase));

    private bool HasKey(ProviderSetting? p, ProviderDefinition d) => !string.IsNullOrWhiteSpace(p?.SecretName ?? d.DefaultSecretName) && _secrets.Has((p?.SecretName ?? d.DefaultSecretName)!);

    public async Task<PortResult<BrainsState>> LoadBrainsAsync(CancellationToken ct)
    {
        var (s, err) = await _store.LoadAsync(ct).ConfigureAwait(false);
        if (s is null) return PortResult<BrainsState>.Unavailable("provider settings could not be read (" + err + ")");
        var cards = new System.Collections.Generic.List<BrainCardState>();
        foreach (var d in _external)
        {
            var spec = VAANI.Wiring.BrainCatalog.Find(d.Id);
            if (spec is null) continue;
            var p = s.Find(d.Id);
            cards.Add(new BrainCardState(d.Id, spec.DisplayName, p?.Enabled == true, HasKey(p, d), p?.Model ?? spec.DefaultModel, p?.BaseUrl ?? "", spec.DefaultModel,
                spec.SuggestedModels, spec.KeyHint, spec.IsCustom, spec.ListedOn));
        }
        var ordered = cards.OrderBy(c => { var i = s.CloudOrder.ToList().FindIndex(x => string.Equals(x, c.Id, StringComparison.OrdinalIgnoreCase)); return i < 0 ? int.MaxValue : i; }).ToList();
        return PortResult<BrainsState>.Ok(new BrainsState(ordered));
    }

    public async Task<PortResult> SaveBrainKeyAsync(string providerId, SecureString key, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return Fail("unknown brain");
        var secretName = (await _store.LoadAsync(ct).ConfigureAwait(false)).Settings?.Find(d.Id)?.SecretName ?? d.DefaultSecretName;
        if (string.IsNullOrWhiteSpace(secretName)) return Fail("this brain has no key name");
        var ptr = IntPtr.Zero;
        try
        {
            ptr = Marshal.SecureStringToGlobalAllocUnicode(key);
            var text = (Marshal.PtrToStringUni(ptr) ?? "").Trim();   // transient: goes straight into the encrypt call below
            if (text.Length == 0) return Fail("the key is empty");
            var r = _secrets.Set(secretName, text);
            if (!r.Ok) return Fail(r.Message);   // messages never carry the value
        }
        finally { if (ptr != IntPtr.Zero) Marshal.ZeroFreeGlobalAllocUnicode(ptr); }
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = d.Id + ".key", by = "person", value = "<saved>" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> RemoveBrainKeyAsync(string providerId, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return Fail("unknown brain");
        var secretName = (await _store.LoadAsync(ct).ConfigureAwait(false)).Settings?.Find(d.Id)?.SecretName ?? d.DefaultSecretName;
        if (!string.IsNullOrWhiteSpace(secretName))
        {
            var r = _secrets.Delete(secretName!);
            if (!r.Ok && _secrets.Has(secretName!)) return Fail(r.Message);
        }
        await _store.SetEnabledAsync(d.Id, false, ct).ConfigureAwait(false);   // no key = no brain
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = d.Id + ".key", by = "person", value = "<removed>" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetBrainEnabledAsync(string providerId, bool on, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return Fail("unknown brain");
        if (on)
        {
            var s = (await _store.LoadAsync(ct).ConfigureAwait(false)).Settings?.Find(d.Id);
            var loopback = d.CustomBaseUrl && VAANI.Brain.Gateway.LoopbackEndpoint.IsLoopback(s?.BaseUrl);
            if (d.CustomBaseUrl && ProviderSettingsStore.ValidateBaseUrl(s?.BaseUrl) is { } why) return Fail("enter the server address first (" + why.TrimEnd('.') + ")");
            if (!loopback && !HasKey(s, d)) return Fail("save a key first");
            if (string.IsNullOrWhiteSpace(s?.Model)) return Fail("choose a model first");
        }
        var e = await _store.SetEnabledAsync(d.Id, on, ct).ConfigureAwait(false);
        if (!e.Ok) return Fail(e.Error ?? "refused");
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "gateway.provider." + d.Id + ".enabled", by = "person", value = on ? "on" : "off" });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetBrainModelAsync(string providerId, string model, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return Fail("unknown brain");
        var m = (model ?? "").Trim();
        if (m.Length > 200 || m.Any(char.IsControl)) return Fail("that is not a model name");
        var r = await _store.SetModelAsync(d.Id, m.Length == 0 ? null : (d.Id == VAANI.Wiring.Assembly.VaaniRuntimeFactory.OpenRouterProviderId ? (OpenRouter?.Validate(m) ?? VAANI.Wiring.OpenRouterModels.NormalizeId(m) ?? m) : m), ct).ConfigureAwait(false);
        if (!r.Ok) return Fail(r.Error ?? "refused");
        VAANI.Diagnostics.VaaniLog.Info("settings.changed", new { key = "gateway.provider." + d.Id + ".model", by = "person", value = m });
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetBrainBaseUrlAsync(string providerId, string url, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return Fail("unknown brain");
        var r = await _store.SetBaseUrlAsync(d.Id, url, ct).ConfigureAwait(false);
        if (!r.Ok) return Fail(r.Error ?? "refused");
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult> SetBrainOrderAsync(System.Collections.Generic.IReadOnlyList<string> providerIds, CancellationToken ct)
    {
        var r = await _store.SetCloudOrderAsync(providerIds, ct).ConfigureAwait(false);
        if (!r.Ok) return Fail(r.Error ?? "refused");
        var reload = await _hub.ReloadAsync(ct).ConfigureAwait(false);
        return reload is null ? PortResult.Ok() : Fail(reload);
    }

    public async Task<PortResult<VAANI.Wiring.BrainTestResult>> TestBrainAsync(string providerId, string model, string baseUrl, CancellationToken ct)
    {
        var d = BrainDef(providerId);
        if (d is null) return new(false, "unknown brain", null);
        var (st, _) = await _store.LoadAsync(ct).ConfigureAwait(false);
        var setting = st?.Find(d.Id) ?? new ProviderSetting(d.Id, false, null, d.DefaultSecretName, d.DefaultModel);
        var transport = OpenRouterTransport ?? new VAANI.Brain.Gateway.Http.HttpClientTransport(VAANI.Brain.Gateway.Http.HttpClientTransport.CreateDefaultClient());
        var r = await VAANI.Wiring.BrainTester.TestAsync(d, setting, string.IsNullOrWhiteSpace(model) ? setting.Model ?? "" : model, string.IsNullOrWhiteSpace(baseUrl) ? setting.BaseUrl : baseUrl, transport, _secrets, ct).ConfigureAwait(false);
        VAANI.Diagnostics.VaaniLog.Info("brain.test", new { provider = d.Id, model = r.Model, ok = r.Ok, kind = r.Kind.ToString(), ms = r.LatencyMs, status = r.HttpStatus });
        return PortResult<VAANI.Wiring.BrainTestResult>.Ok(r);
    }

    private string? ReadSettingNow(string key)
    {
        try
        {
            var all = Task.Run(() => _settings.GetAllAsync(CancellationToken.None)).GetAwaiter().GetResult();
            return all.Ok && all.Value!.TryGetValue(key, out var v) ? v : null;
        }
        catch (Exception) { return null; }
    }
}
