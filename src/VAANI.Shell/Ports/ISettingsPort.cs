using System;
using System.Collections.Generic;
using System.Security;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

public sealed record ShellSettings(
    IReadOnlyDictionary<string, bool> ProvidersOn, UserLanguage Language, bool Level3Enabled)
{
    /// <summary>Everything off; language Hinglish (the default); Level-3 off.</summary>
    public static ShellSettings Defaults(IEnumerable<string> providerNames)
    {
        var d = new Dictionary<string, bool>();
        foreach (var n in providerNames) d[n] = false;
        return new ShellSettings(d, UserLanguage.Hinglish, false);
    }
}

/// <summary>Setting keys the Settings view reads and writes (the engines read the same keys).</summary>
public static class SettingKeys
{
    public const string UiLanguage = "ui.language";
    /// <summary>The person's language for replies and speech-to-text: "hinglish" (default) | "hi" | "en". A stored auto / empty / unknown value
    /// is read as Hinglish and rewritten as "hinglish" on load (owner decision 2026-12-13: no language auto-detect).</summary>
    public const string ReplyLanguage = VAANI.Core.Language.VaaniLanguage.SettingKey;
    public const string SttModelPath = "stt.model.path";
    public const string EmbeddingsModelPath = "embeddings.model.path";
    /// <summary>"on"/"off" (default off): closing the window hides it to the tray instead of quitting. Same key as MinimizeToTrayPolicy.SettingKey.</summary>
    public const string MinimizeToTray = "ui.minimizeToTray";
    /// <summary>Avatar: path of a VRM model file (default empty = look in %LOCALAPPDATA%\Vaani\avatar, else the clay bust).</summary>
    public const string AvatarModelPath = "avatar.model.path";
    /// <summary>Avatar: lip-sync timing offset in milliseconds, -125..+45, default 0.</summary>
    public const string AvatarLipSyncLatencyMs = "avatar.lipsync.latencyMs";
    /// <summary>Avatar: hologram effect quality low / medium / high (default medium).</summary>
    public const string AvatarHologramQuality = "avatar.hologram.quality";
    /// <summary>Avatar: "on"/"off" (default off): calmer hologram (less flicker, less rain).</summary>
    public const string AvatarReduceMotion = "avatar.reduceMotion";
    /// <summary>The look of the head: "photo" (the person's own picture, animated), "scan" (a 3D head scan) or "builtin". Unset = the photo when one is installed.</summary>
    public const string AvatarStyle = "avatar.style";
    /// <summary>How the photo portrait is drawn: "natural" (default: the photo as it is) or "hologram" (a light projection with smoke). Photo portrait only.</summary>
    public const string AvatarLook = "avatar.look";
    /// <summary>Camera of the Code hologram: "auto" (default), "full" or "bust".</summary>
    public const string AvatarFraming = "avatar.framing";
    /// <summary>Capture device: a number from the microphone list; empty = the system default. Same key as VaaniRuntimeFactory.InputDeviceSettingKey.</summary>
    public const string InputDevice = "voice.input.device";
    /// <summary>"on"/"off" (default off): the wake word is required also in the focused window. Same key as VaaniRuntimeFactory.WakeWordRequiredSettingKey.</summary>
    public const string WakeWordRequired = "voice.wakeWord.required";
    /// <summary>"on"/"off" (default off): replies to typed messages are spoken aloud too (avatar lip-sync). Same key as TypedReplySpeaker.SettingKey.</summary>
    public const string SpeakTypedReplies = "speak.typedReplies";

    /// <summary>Vaani's voice engine: "windows" (default) or "piper" (the optional Piper Hindi female voice, only while installed). Same key as PiperVoiceOutput.SettingKey.</summary>
    public const string VoiceEngine = "voice.engine";

    /// <summary>Speech-to-text engine: "whisper" (default) or "voicemic" (the live sidecar). Same key as VAANI.Wiring.Voice.SttEngineSelector.SettingKey.</summary>
    public const string SttEngine = "stt.engine";
    /// <summary>python.exe of the voicemic venv (empty = found automatically). Same key as VoiceMicTranscriber.SettingPython.</summary>
    public const string SttVoiceMicPython = "stt.voicemic.python";
    /// <summary>The voicemic model file (empty = %USERPROFILE%\.voicemic\shruti.cact). Same key as VoiceMicTranscriber.SettingModel.</summary>
    public const string SttVoiceMicModel = "stt.voicemic.model";
    /// <summary>"yes" once the one-time question "Use the live speech engine (voicemic) for the microphone?" was shown (never asked again).</summary>
    public const string SttVoiceMicOffered = "stt.voicemic.offered";

    /// <summary>Reads an on/off style stored value. Anything else (including empty) is off, so an unreadable value never traps the user in the tray.</summary>
    public static bool ParseOn(string? raw) => raw?.Trim().ToLowerInvariant() is "on" or "true" or "1" or "yes";
}

/// <summary>One outside provider as stored: switch, model, prices per 1M tokens and whether a key is saved. Never carries a key.</summary>
public sealed record ProviderDetail(string Name, bool Enabled, string? Model, decimal? PriceInPerMillion, decimal? PriceOutPerMillion, bool KeySaved);

/// <summary>What the Settings view shows beyond the switches: provider terms, monthly cap, spend this month, stored paths and UI language.</summary>
public sealed record SettingsDetails(IReadOnlyList<ProviderDetail> Providers, decimal? MonthlyCap, decimal SpentThisMonth,
    string UiLanguageCode, string SttModelPath, string EmbeddingsModelPath)
{
    /// <summary>The stored ui.minimizeToTray value (default off).</summary>
    public bool MinimizeToTray { get; init; }
    /// <summary>The stored avatar options (defaults when nothing is stored).</summary>
    public AvatarOptions Avatar { get; init; } = AvatarOptions.Default;
    /// <summary>The stored voice.input.device (empty = system default).</summary>
    public string InputDevice { get; init; } = "";
    /// <summary>The stored voice.wakeWord.required (default off).</summary>
    public bool WakeWordRequired { get; init; }
    /// <summary>The stored speak.typedReplies (default off).</summary>
    public bool SpeakTypedReplies { get; init; }
    /// <summary>The stored voice.engine ("windows" when unset).</summary>
    public string VoiceEngine { get; init; } = "windows";
    /// <summary>True when piper.exe and the Piper voice model were found on this PC (the Piper choice is offered only then).</summary>
    public bool PiperAvailable { get; init; }
    /// <summary>Why Piper is not offered ("not installed: ..."); empty when it is available.</summary>
    public string PiperUnavailableReason { get; init; } = "";
    /// <summary>The stored stt.engine: "whisper" (default, also when unset) or "voicemic".</summary>
    public string SttEngine { get; init; } = "whisper";
}

/// <summary>Model and prices a user typed for one provider. Null price = not set.</summary>
public sealed record ProviderTerms(string ProviderName, string? Model, decimal? PriceInPerMillion, decimal? PriceOutPerMillion);

/// <summary>One engine (microphone, speech-to-text, text-to-speech) as the runtime reports it. Reason is set only when it is missing.</summary>
public sealed record EngineStatus(string Id, bool Available, string Reason);

/// <summary>The speech engines and installed voices as the runtime reports them. VoicesNote explains an empty voice list.</summary>
public sealed record SpeechStatus(IReadOnlyList<EngineStatus> Engines, IReadOnlyList<string> Voices, string VoicesNote);

/// <summary>Why speech-to-text can or cannot work (mirrors the wiring SttAvailability so Ports never depend on Wiring). Unknown = the port cannot tell.</summary>
public enum SttModelKind { Unknown, Installed, NotConfigured, ModelMissing, ModelInvalid, RuntimeMissing, NoTranscriber }

public sealed record SttModelStatus(SttModelKind Kind, string? Reason, string? ModelPath)
{
    public bool IsReady => Kind == SttModelKind.Installed;
}

/// <summary>One capture device as listed by the system. Index is the number stored in voice.input.device.</summary>
public sealed record InputDeviceInfo(int Index, string Name);

public enum SpeechHeardKind { Heard, LowConfidence, NoSpeech }

/// <summary>What the speech test heard. Failures are not outcomes: they come back as an unavailable PortResult with the exact reason.</summary>
public sealed record SpeechTestOutcome(SpeechHeardKind Kind, string Text, double Confidence, string? Device);

/// <summary>
/// Settings storage + runtime facts. The base members are the switches/language/Level-3 snapshot; every member after them is
/// additive and defaults to "not available yet" so an older port keeps compiling. A secret is handed over as a
/// <see cref="SecureString"/> (disposed by the caller after the call) and is never returned.
/// </summary>
public interface ISettingsPort
{
    IReadOnlyList<string> ProviderNames { get; }
    Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct);
    Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct);

    Task<PortResult<SettingsDetails>> LoadDetailsAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<SettingsDetails>.Unavailable("provider terms and stored paths are not connected"));

    /// <summary>Stores a provider key encrypted (DPAPI, this Windows user). Never echoes or logs the value.</summary>
    Task<PortResult> SaveProviderKeyAsync(string providerName, SecureString key, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("key storage is not connected"));

    Task<PortResult> SaveProviderTermsAsync(ProviderTerms terms, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("provider settings are not connected"));

    Task<PortResult> SaveMonthlyCapAsync(decimal? cap, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("provider settings are not connected"));

    /// <summary>Writes one plain (non-secret) setting such as ui.language or stt.model.path.</summary>
    Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("settings storage is not connected"));

    /// <summary>Reads one plain (non-secret) setting; an unset key is a value of "" (DX-c: support mode expiry restored at start).</summary>
    Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) =>
        Task.FromResult(PortResult<string>.Unavailable("settings storage is not connected"));

    /// <summary>Persists the Level-3 choice and applies it (Level3PermissionSettings.ApplyAsync) before the next action.</summary>
    Task<PortResult> SetLevel3Async(bool enabled, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the permission manager is not connected"));

    Task<PortResult<SpeechStatus>> GetSpeechStatusAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<SpeechStatus>.Unavailable("the speech engine status is not connected"));

    /// <summary>Whether speech-to-text can run (model file, header, native runtime). <paramref name="recheck"/> forgets the cache first.</summary>
    Task<PortResult<SttModelStatus>> GetSttModelStatusAsync(bool recheck, CancellationToken ct) =>
        Task.FromResult(PortResult<SttModelStatus>.Unavailable("the speech-to-text check is not connected"));

    /// <summary>The capture devices the system lists (empty list = none found; unavailable = the list could not be read).</summary>
    Task<PortResult<IReadOnlyList<InputDeviceInfo>>> ListInputDevicesAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<IReadOnlyList<InputDeviceInfo>>.Unavailable("the microphone list is not connected"));

    /// <summary>Records <paramref name="duration"/> from the device (null = system default) and transcribes it locally. A failure is an unavailable result carrying the exact reason.</summary>
    Task<PortResult<SpeechTestOutcome>> TestSpeechAsync(int? deviceIndex, TimeSpan duration, CancellationToken ct) =>
        Task.FromResult(PortResult<SpeechTestOutcome>.Unavailable("the speech test is not connected"));

    /// <summary>Speaks <paramref name="line"/> with the chosen voice engine and measures when the first sound started. A failure is an unavailable result with the reason.</summary>
    Task<PortResult<VoiceTestOutcome>> TestVoiceAsync(string line, UserLanguage language, CancellationToken ct) =>
        Task.FromResult(PortResult<VoiceTestOutcome>.Unavailable("the voice test is not connected"));

    /// <summary>One plain line about the chosen speech-to-text engine (voicemic: python / model / sidecar state). <paramref name="recheck"/> forgets a sticky sidecar fault.</summary>
    Task<PortResult<SttEngineStatus>> GetSttEngineStatusAsync(bool recheck, CancellationToken ct) =>
        Task.FromResult(PortResult<SttEngineStatus>.Unavailable("the speech-to-text engine status is not connected"));

    /// <summary>True when the voicemic live speech engine is installed for this user the way the installer sets it up (venv python, model,
    /// cached engine library). Files only: nothing is started. Unavailable = this port cannot tell (then nothing is offered).</summary>
    Task<PortResult<bool>> IsVoiceMicInstalledAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<bool>.Unavailable("the voicemic install check is not connected"));

    // ---- FX 2026-12-14 (D): the OpenRouter card (Settings > Brain & internet) ----

    /// <summary>The card's state: the model list (live / 24 h cache / offline built-in), the chosen model, whether a key is saved (never the key) and the switches.</summary>
    Task<PortResult<OpenRouterCardState>> LoadOpenRouterAsync(bool refreshList, CancellationToken ct) =>
        Task.FromResult(PortResult<OpenRouterCardState>.Unavailable("OpenRouter is not connected"));

    /// <summary>Stores the OpenRouter key encrypted (the DPAPI secret store, this Windows user). Never echoes, logs or returns the value.</summary>
    Task<PortResult> SaveOpenRouterKeyAsync(SecureString key, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("key storage is not connected"));

    /// <summary>Removes the stored OpenRouter key (and switches the OpenRouter brain off).</summary>
    Task<PortResult> RemoveOpenRouterKeyAsync(CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("key storage is not connected"));

    /// <summary>Chooses the model (an id from the list or of the shape vendor/model); takes effect at once (the gateway reloads).</summary>
    Task<PortResult> SetOpenRouterModelAsync(string modelId, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("OpenRouter is not connected"));

    /// <summary>The owner switch "Use OpenRouter as Vaani's brain" (Normal-privacy turns only).</summary>
    Task<PortResult> SetOpenRouterBrainAsync(bool on, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("OpenRouter is not connected"));

    /// <summary>The extra, explicit consent for FREE models (VAANI.Wiring.CloudBrainRoute.FreeConsentKey).</summary>
    Task<PortResult> SetOpenRouterFreeConsentAsync(bool on, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("OpenRouter is not connected"));

    /// <summary>"Test this model": one tiny request through the app's provider code; latency + OK or a plain error (never the key).</summary>
    Task<PortResult<VAANI.Wiring.OpenRouterTestResult>> TestOpenRouterModelAsync(string modelId, CancellationToken ct) =>
        Task.FromResult(PortResult<VAANI.Wiring.OpenRouterTestResult>.Unavailable("OpenRouter is not connected"));

    // ---- BR 2026-12-19: the Brains page (one card per provider: OpenRouter, Gemini, Claude, OpenAI, Custom endpoint) ----

    /// <summary>The cards in the person's priority order (first = tried first). Never carries a key: only "a key is saved" yes / no.</summary>
    Task<PortResult<BrainsState>> LoadBrainsAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<BrainsState>.Unavailable("the brain settings are not connected"));

    /// <summary>Stores the provider's key in the DPAPI secret store (this Windows user). Never echoes, logs or returns the value.</summary>
    Task<PortResult> SaveBrainKeyAsync(string providerId, SecureString key, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("key storage is not connected"));

    /// <summary>Removes the stored key and switches that brain off.</summary>
    Task<PortResult> RemoveBrainKeyAsync(string providerId, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("key storage is not connected"));

    /// <summary>The enable switch of a brain. Refused in words when the key (or, for the custom endpoint, the address) is missing.</summary>
    Task<PortResult> SetBrainEnabledAsync(string providerId, bool on, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the brain settings are not connected"));

    Task<PortResult> SetBrainModelAsync(string providerId, string model, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the brain settings are not connected"));

    /// <summary>Base URL of the custom endpoint (empty clears it).</summary>
    Task<PortResult> SetBrainBaseUrlAsync(string providerId, string url, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the brain settings are not connected"));

    /// <summary>The priority order of the brains (provider ids). The first working one is used, the next is the fallback.</summary>
    Task<PortResult> SetBrainOrderAsync(IReadOnlyList<string> providerIds, CancellationToken ct) =>
        Task.FromResult(PortResult.Unavailable("the brain settings are not connected"));

    /// <summary>"Test": ONE tiny request through the app's provider code with the typed model / address; typed result (bad key, busy, network, model not found ...).</summary>
    Task<PortResult<VAANI.Wiring.BrainTestResult>> TestBrainAsync(string providerId, string model, string baseUrl, CancellationToken ct) =>
        Task.FromResult(PortResult<VAANI.Wiring.BrainTestResult>.Unavailable("the brain settings are not connected"));
}

/// <summary>One card of the Brains page. Never carries a key.</summary>
public sealed record BrainCardState(string Id, string Name, bool Enabled, bool KeySaved, string Model, string BaseUrl, string DefaultModel,
    IReadOnlyList<string> SuggestedModels, string KeyHint, bool IsCustom, string ListedOn);

public sealed record BrainsState(IReadOnlyList<BrainCardState> Cards);

/// <summary>FX 2026-12-14 (D): what the OpenRouter card shows. <see cref="KeySaved"/> is a yes / no only; the key itself never reaches the shell.</summary>
public sealed record OpenRouterCardState(VAANI.Wiring.OpenRouterModelList List, string Model, bool KeySaved, bool BrainOn, bool ProviderOn)
{
    /// <summary>The extra consent for FREE models (their serving provider's data policy is unknown).</summary>
    public bool FreeConsent { get; init; }
}

/// <summary>The chosen speech-to-text engine ("whisper" / "voicemic"), whether it can run now and the exact reason or state in English.</summary>
public sealed record SttEngineStatus(string Engine, bool Ready, string Detail);

/// <summary>What the voice test measured: the engine that spoke ("Windows" / "Piper"), the first-audio and whole-line times in ms.</summary>
public sealed record VoiceTestOutcome(string Engine, long? FirstAudioMs, long TotalMs);
