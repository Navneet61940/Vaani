// Voice language + wake understanding contract (wave 2, item A3.1).
// A spoken sentence is READ by one language-model call that returns a closed-enum packet
//   {"language":"english|hindi|hinglish","switchRequest":"none|english|hindi|hinglish","addressed":"yes|no|unsure","confidence":0..1}
// which LanguagePacketValidator checks STRICTLY; a pure LanguagePolicy then decides the reply language, whether a switch request applies and
// whether the sentence is addressed to Vaani (the wake decision). Modelled on VAANI.Brain/Ears (ContractsEars, PromptEars,
// ValidatorEarsPacket, PolicyEars, EarsService, RuleControl). When no model is configured, or it throws / times out / answers invalid output,
// the closed degraded fallback LanguageRules is used and every result says By = "rules" (model results say By = "model").
// The model is an injected delegate: this assembly (and VAANI.Voice) contain no HTTP / web code.
using VAANI.Core.Models;

namespace VAANI.Core.Language;

/// <summary>The language a sentence is spoken in (the three equal languages).</summary>
public enum SpokenLanguage { English, Hindi, Hinglish }

/// <summary>A request to change the reply language, or none.</summary>
public enum LanguageSwitchRequest { None, English, Hindi, Hinglish }

/// <summary>Is the sentence spoken TO Vaani (not about her, not reported speech).</summary>
public enum VaaniAddressed { Yes, No, Unsure }

/// <summary>One model call: system prompt, user prompt (utterance delimited as a JSON string), token budget.</summary>
public sealed record LanguageModelRequest(string System, string Prompt, int MaxTokens);

/// <summary>A validated understanding of one sentence. <c>By</c>: "model" or "rules" (labelled degraded fallback).</summary>
public sealed record LanguagePacket(SpokenLanguage Language, LanguageSwitchRequest SwitchRequest, VaaniAddressed Addressed, double Confidence, string By);

/// <summary>Why a model answer was rejected (typed; a rejected answer is never half-trusted).</summary>
public enum LanguagePacketFailure
{
    None,
    Empty,
    TooLarge,
    NotJson,
    NotObject,
    UnknownField,
    DuplicateField,
    MissingField,
    BadEnum,
    BadConfidence,
}

/// <summary>Why the model path was not used for a turn.</summary>
public enum LanguageUnderstandingError
{
    None,
    NoModel,
    Timeout,
    Cancelled,
    ModelFailed,
    InvalidOutput,
}

/// <summary>Validation outcome: a packet, or a typed failure with a short detail (no model text is echoed back).</summary>
public sealed record LanguagePacketValidation(LanguagePacket? Packet, LanguagePacketFailure Failure, string Detail)
{
    public bool IsValid => Packet is not null && Failure == LanguagePacketFailure.None;
}

/// <summary>
/// The outcome of reading one sentence. <c>Packet</c> is always present: from the model (<c>By</c> = "model") or from the degraded rules
/// (<c>By</c> = "rules"). <c>Error</c> / <c>Failure</c> say why the model was not used.
/// </summary>
public sealed record LanguageUnderstandingResult(
    LanguagePacket Packet,
    WakeNameHit NameHit,
    string By,
    LanguageUnderstandingError Error,
    LanguagePacketFailure Failure,
    string? Detail);

/// <summary>Reads a spoken sentence: language, switch request and whether it is addressed to Vaani. Never throws.</summary>
public interface ILanguageUnderstanding
{
    Task<LanguageUnderstandingResult> UnderstandAsync(string? utterance, CancellationToken ct = default);
}

/// <summary>Wire names used in the model JSON (exact, lower-case, case-sensitive).</summary>
public static class LanguageWire
{
    public const string By_Model = "model";
    public const string By_Rules = "rules";
    public const string By_None = "none";

    public const string FieldLanguage = "language";
    public const string FieldSwitch = "switchRequest";
    public const string FieldAddressed = "addressed";
    public const string FieldConfidence = "confidence";

    public static IReadOnlyList<string> Fields { get; } = [FieldLanguage, FieldSwitch, FieldAddressed, FieldConfidence];

    private static readonly string[] LanguageNames = ["english", "hindi", "hinglish"];
    private static readonly string[] SwitchNames = ["none", "english", "hindi", "hinglish"];
    private static readonly string[] AddressedNames = ["yes", "no", "unsure"];

    public static IReadOnlyList<string> LanguageValues => LanguageNames;
    public static IReadOnlyList<string> SwitchValues => SwitchNames;
    public static IReadOnlyList<string> AddressedValues => AddressedNames;

    public static string Name(SpokenLanguage l) => Pick(LanguageNames, (int)l);
    public static string Name(LanguageSwitchRequest s) => Pick(SwitchNames, (int)s);
    public static string Name(VaaniAddressed a) => Pick(AddressedNames, (int)a);

    public static bool TryParseLanguage(string? s, out SpokenLanguage v) => TryParse(LanguageNames, s, out v);
    public static bool TryParseSwitch(string? s, out LanguageSwitchRequest v) => TryParse(SwitchNames, s, out v);
    public static bool TryParseAddressed(string? s, out VaaniAddressed v) => TryParse(AddressedNames, s, out v);

    public static LanguageCode ToCode(SpokenLanguage l) => l switch
    {
        SpokenLanguage.Hindi => LanguageCode.Hindi,
        SpokenLanguage.Hinglish => LanguageCode.Hinglish,
        _ => LanguageCode.English,
    };

    public static LanguageCode? ToCode(LanguageSwitchRequest s) => s switch
    {
        LanguageSwitchRequest.English => LanguageCode.English,
        LanguageSwitchRequest.Hindi => LanguageCode.Hindi,
        LanguageSwitchRequest.Hinglish => LanguageCode.Hinglish,
        _ => null,
    };

    public static SpokenLanguage FromCode(LanguageCode c) => c switch
    {
        LanguageCode.Hindi => SpokenLanguage.Hindi,
        LanguageCode.Hinglish => SpokenLanguage.Hinglish,
        _ => SpokenLanguage.English,
    };

    private static string Pick(string[] names, int i) =>
        i >= 0 && i < names.Length ? names[i] : throw new ArgumentOutOfRangeException(nameof(i), i, "not a member of the closed set");

    private static bool TryParse<T>(string[] names, string? s, out T value) where T : struct, Enum
    {
        var i = s is null ? -1 : Array.IndexOf(names, s);   // ordinal, case-sensitive
        value = i >= 0 ? (T)(object)i : default;
        return i >= 0;
    }
}
