using System.Collections.Generic;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace VAANI.Shell.Ports;

public enum PortTurnKind { Reply, Act, Work, Remember }
/// <summary>The person's language: exactly three choices, Hinglish first (the default, also default(UserLanguage)). There is no "Auto":
/// owner decision 2026-12-13, language auto-detect is removed.</summary>
public enum UserLanguage { Hinglish, Hindi, English }

/// <summary>UserLanguage &lt;-&gt; the engine's LanguageCode and the stored setting value. An out-of-range value is the default, Hinglish.</summary>
public static class UserLanguages
{
    /// <summary>The selector / chip order: Hinglish, Hindi, English.</summary>
    public static IReadOnlyList<UserLanguage> All { get; } = new[] { UserLanguage.Hinglish, UserLanguage.Hindi, UserLanguage.English };

    public static VAANI.Core.Models.LanguageCode ToCode(UserLanguage l) => l switch
    {
        UserLanguage.English => VAANI.Core.Models.LanguageCode.English,
        UserLanguage.Hindi => VAANI.Core.Models.LanguageCode.Hindi,
        _ => VAANI.Core.Models.LanguageCode.Hinglish,
    };

    public static UserLanguage FromCode(VAANI.Core.Models.LanguageCode l) => VAANI.Core.Language.VaaniLanguage.OrDefault(l) switch
    {
        VAANI.Core.Models.LanguageCode.English => UserLanguage.English,
        VAANI.Core.Models.LanguageCode.Hindi => UserLanguage.Hindi,
        _ => UserLanguage.Hinglish,
    };

    /// <summary>The stored setting value (hinglish / hi / en; anything else = Hinglish).</summary>
    public static UserLanguage Parse(string? stored) => FromCode(VAANI.Core.Language.VaaniLanguage.Parse(stored));
    public static string ToStored(UserLanguage l) => VAANI.Core.Language.VaaniLanguage.ToStored(ToCode(l));
}

/// <summary>One turn produced by the conversation engine (text is shown unchanged; the shell never interprets it).</summary>
public sealed record ConversationTurn(
    PortTurnKind Kind, string Text, string? Why = null, bool CanUndo = false, string? UndoToken = null,
    string? WorkJobId = null, DateTimeOffset? At = null)
{
    /// <summary>The language the engine answered in (informational only; it never changes the setting); null = not reported.</summary>
    public UserLanguage? Language { get; init; }
    /// <summary>Set when the engine could not think because no brain answered: the real reason (the conversation adds ONE note with the fix under this turn). Null otherwise.</summary>
    public VAANI.Wiring.Models.BrainUnavailable? BrainUnavailable { get; init; }
}

public enum InputSource { Typed, Voice }

public sealed record SendRequest(string Text, InputSource Source, UserLanguage LanguageOverride);

/// <summary>FX 2026-12-14 (acceptance run 3, language class): a conversation port whose engine can change the person's language itself (Vaani's
/// settings_set conversation.language). The shell moves the language chip when it fires, so the NEXT turn is sent in the new language.</summary>
public interface ILanguageSettingSource
{
    event Action<UserLanguage>? LanguageSettingChanged;
}

/// <summary>FX 2026-12-14 (Jarvis contract, "open the settings"): Vaani's own Settings pages the engine may open for the person (a Settings hub category
/// id such as "listen" or "brain"). Implemented by the shell; returns true only after the page is really shown.</summary>
public interface IVaaniSettingsNavigator
{
    bool OpenSettingsCategory(string categoryId);
}

/// <summary>Engine boundary. Understanding of the text is the engine's job; the shell only transports.</summary>
public interface IConversationPort
{
    /// <summary>Sends text; returns the turns of the answer, or an honest unavailable result.</summary>
    Task<PortResult<IReadOnlyList<ConversationTurn>>> SendAsync(SendRequest request, CancellationToken ct);
    /// <summary>Turns that arrive without a request (work finished, notices).</summary>
    event Action<ConversationTurn>? TurnArrived;
    Task<PortResult> UndoAsync(string undoToken, CancellationToken ct);
}
