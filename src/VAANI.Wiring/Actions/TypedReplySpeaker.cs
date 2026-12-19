// Typed replies are spoken only when the setting `speak.typedReplies` is on (default OFF). Voice turns are spoken by the voice loop itself;
// this class is for turns the user TYPED. Stretch of the owned paths: lives in Actions/ so it cannot collide with VoiceConversationLoop.
using VAANI.App.Interact;
using VAANI.Core.Models;

namespace VAANI.Wiring.Actions;

public enum TypedSpeakStatus { Disabled, NothingToSpeak, SpeechUnavailable, Spoken, Failed }
public sealed record TypedSpeakResult(TypedSpeakStatus Status, string Detail);

public sealed class TypedReplySpeaker
{
    public const string SettingKey = "speak.typedReplies";
    private readonly IVoiceOutput? _voice;
    private readonly Func<CancellationToken, Task<bool>> _enabled;

    /// <param name="voice">Null = no speech output exists (reported, never faked).</param>
    /// <param name="enabled">Reads the setting <see cref="SettingKey"/> each time (default off when unset).</param>
    public TypedReplySpeaker(IVoiceOutput? voice, Func<bool>? enabled = null)
    {
        _voice = voice;
        var f = enabled ?? (() => false);
        _enabled = _ => Task.FromResult(f());
    }

    /// <summary>The setting is read asynchronously each time (no blocking wait): <paramref name="enabledAsync"/> reads <see cref="SettingKey"/>.</summary>
    public TypedReplySpeaker(IVoiceOutput? voice, Func<CancellationToken, Task<bool>> enabledAsync)
    {
        _voice = voice;
        _enabled = enabledAsync ?? throw new ArgumentNullException(nameof(enabledAsync));
    }

    /// <summary>True for the usual setting spellings ("true", "1", "on", "yes"); anything else (or unset) is off.</summary>
    public static bool IsOn(string? value) => value is not null && value.Trim().ToLowerInvariant() is "true" or "1" or "on" or "yes";

    /// <summary>Speaks the reply of a typed turn when enabled. Never throws for engine problems; the status says what happened.</summary>
    public async Task<TypedSpeakResult> SpeakAsync(string? replyText, LanguageCode language, CancellationToken ct = default)
    {
        if (!await _enabled(ct).ConfigureAwait(false)) return new(TypedSpeakStatus.Disabled, SettingKey + " is off");
        if (string.IsNullOrWhiteSpace(replyText)) return new(TypedSpeakStatus.NothingToSpeak, "the reply has no text");
        if (_voice is null) return new(TypedSpeakStatus.SpeechUnavailable, "no speech output is available on this machine");
        try
        {
            bool ok = await _voice.SpeakAsync(replyText, new VoiceSpeakOptions(Language: language), ct).ConfigureAwait(false);
            return ok ? new(TypedSpeakStatus.Spoken, "spoken") : new(TypedSpeakStatus.Failed, "the speech engine reported a failure");
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception ex) { return new(TypedSpeakStatus.Failed, ex.GetType().Name + ": " + ex.Message); }
    }
}
