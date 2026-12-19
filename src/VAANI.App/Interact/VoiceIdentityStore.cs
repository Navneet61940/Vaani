// Port of the earlier prototype's VoiceIdentityStore.cs (whole file) and the
// identity part of IpcDispatcher.cs lines 1090-1095 (voice.identityStatus), 1239-1299
// (voice.enroll / voice.clearEnrollment / security.setPin / security.clearPin).
// Changes vs legacy: typed status record instead of an anonymous DTO; a corrupt or foreign-user DPAPI blob
// is reported in VoiceIdentityLoadReport instead of being swallowed silently; enrolment is validated
// (VoiceEnrollmentException) before anything is persisted.
using System.Text.Json;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Voice;

namespace VAANI.App.Interact;

public sealed record VoiceIdentityStatus(
    bool IsEnrolled,
    string DisplayName,
    DateTimeOffset? EnrolledAtUtc,
    double BaselinePitchHz,
    int SampleCount,
    double Threshold,
    int StandbyTimeoutSeconds,
    bool SecondaryPinConfigured,
    string BiometricNotice);

public sealed record VoiceIdentityLoadReport(bool VoiceprintCorrupt, bool PinCorrupt);

/// <summary>Persists the owner's voiceprint and optional Level 4 PIN, DPAPI-encrypted in SQLite settings. Never uploaded.</summary>
public sealed class VoiceIdentityStore
{
    public const string VoiceprintSettingKey = "voiceprint_dpapi_v1";
    public const string SecondaryPinSettingKey = "secondary_pin_dpapi_v1";
    public const string StandbyTimeoutKey = "voice_standby_timeout_sec";
    public const string SpeakerThresholdKey = "voice_speaker_threshold";

    /// <summary>Minimum total audio (all clips together) accepted for enrolment.</summary>
    public const double MinimumEnrollmentSeconds = 1.0;
    public const int MinimumPinLength = 4;

    private readonly SettingsRepository _settings;
    private readonly WindowsDpapiSecretStore _dpapi;
    private readonly SpeakerVerificationService _speakerVerifier;
    private readonly SecondaryAuthService _secondaryAuth;
    private readonly VoiceLoopController _voiceLoop;

    public VoiceIdentityStore(
        SettingsRepository settings,
        WindowsDpapiSecretStore dpapi,
        SpeakerVerificationService speakerVerifier,
        SecondaryAuthService secondaryAuth,
        VoiceLoopController voiceLoop)
    {
        _settings = settings;
        _dpapi = dpapi;
        _speakerVerifier = speakerVerifier;
        _secondaryAuth = secondaryAuth;
        _voiceLoop = voiceLoop;
    }

    public async Task<VoiceIdentityLoadReport> InitializeAsync(CancellationToken ct = default)
    {
        var all = await _settings.GetAllAsync(ct).ConfigureAwait(false);
        bool vpCorrupt = false, pinCorrupt = false;

        if (all.TryGetValue(StandbyTimeoutKey, out var timeoutStr) && int.TryParse(timeoutStr, out var sec))
            _voiceLoop.ConversationTimeoutSeconds = sec;

        if (all.TryGetValue(SpeakerThresholdKey, out var threshStr)
            && double.TryParse(threshStr, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var th))
            _speakerVerifier.VerificationThreshold = th;

        if (all.TryGetValue(VoiceprintSettingKey, out var encVp) && !string.IsNullOrWhiteSpace(encVp))
        {
            try
            {
                var profile = JsonSerializer.Deserialize<VoiceprintProfile>(_dpapi.UnprotectString(encVp));
                if (profile is null) vpCorrupt = true; else _speakerVerifier.LoadProfile(profile);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.Security.Cryptography.CryptographicException or FormatException)
            {
                vpCorrupt = true;
            }
        }

        if (all.TryGetValue(SecondaryPinSettingKey, out var encPin) && !string.IsNullOrWhiteSpace(encPin))
        {
            try
            {
                _secondaryAuth.LoadHashRecord(_dpapi.UnprotectString(encPin));
            }
            catch (Exception ex) when (ex is InvalidOperationException or System.Security.Cryptography.CryptographicException or FormatException)
            {
                pinCorrupt = true;
            }
        }

        return new VoiceIdentityLoadReport(vpCorrupt, pinCorrupt);
    }

    public async Task<VoiceprintProfile> EnrollAndPersistAsync(
        string displayName,
        IReadOnlyList<float[]> pcmSamples,
        int sampleRate = 16000,
        CancellationToken ct = default)
    {
        if (sampleRate < 8000 || sampleRate > 96000)
            throw new VoiceEnrollmentException(VoiceEnrollmentFailure.InvalidSampleRate, $"Sample rate {sampleRate} Hz is not supported for enrolment.");

        long frames = 0;
        if (pcmSamples is not null) foreach (var s in pcmSamples) frames += s?.Length ?? 0;
        if (frames < MinimumEnrollmentSeconds * sampleRate)
            throw new VoiceEnrollmentException(VoiceEnrollmentFailure.TooFewSamples,
                $"Enrolment needs at least {MinimumEnrollmentSeconds:0.#} s of speech; got {(double)frames / sampleRate:0.##} s.");

        VoiceprintProfile profile;
        try
        {
            profile = _speakerVerifier.EnrollFromSamples("owner", displayName, pcmSamples!, sampleRate);
        }
        catch (InvalidOperationException ex)
        {
            throw new VoiceEnrollmentException(VoiceEnrollmentFailure.NoValidSpeech, ex.Message);
        }

        var encrypted = _dpapi.ProtectString(JsonSerializer.Serialize(profile));
        await _settings.SetAsync(VoiceprintSettingKey, encrypted, ct).ConfigureAwait(false);
        return profile;
    }

    public async Task ClearVoiceprintAsync(CancellationToken ct = default)
    {
        _speakerVerifier.ClearEnrollment();
        await _settings.SetAsync(VoiceprintSettingKey, string.Empty, ct).ConfigureAwait(false);
    }

    public async Task SetSecondaryPinAsync(string pin, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(pin) || pin.Trim().Length < MinimumPinLength)
            throw new ArgumentException($"PIN must be at least {MinimumPinLength} characters.", nameof(pin));
        var hashRecord = _secondaryAuth.SetPin(pin);
        await _settings.SetAsync(SecondaryPinSettingKey, _dpapi.ProtectString(hashRecord), ct).ConfigureAwait(false);
    }

    public async Task ClearSecondaryPinAsync(CancellationToken ct = default)
    {
        _secondaryAuth.ClearPin();
        await _settings.SetAsync(SecondaryPinSettingKey, string.Empty, ct).ConfigureAwait(false);
    }

    public VoiceIdentityStatus GetStatus()
    {
        var prof = _speakerVerifier.GetEnrolledProfile();
        return new VoiceIdentityStatus(
            prof is not null,
            prof?.DisplayName ?? string.Empty,
            prof?.EnrolledAtUtc,
            prof?.BaselinePitchHz ?? 0,
            prof?.SampleCount ?? 0,
            _speakerVerifier.VerificationThreshold,
            _voiceLoop.ConversationTimeoutSeconds,
            _secondaryAuth.IsPinConfigured,
            SpeakerVerificationService.HonestBiometricNotice);
    }
}
