// Ported from the earlier prototype core/reflex-lane.mjs (lines 1-52: socialReply result shape { kind, lang, text }).
// Typed result of the reflex lane. By is always "rules": the reflex lane is a closed, tiny, labelled degraded path
// (no model call). It only answers when the WHOLE utterance is one of the closed phrases; anything else is NoMatch
// and goes on to the model-based understanding.
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public enum ReflexKind
{
    None,
    HowAreYou,
    Thanks,
    GoodMorning,
    GoodAfternoon,
    GoodEvening,
    GoodNight,
    Hello,
    WhoAreYou,
    Goodbye,
    Time,
    Date,
    Day,
    // device fast path (2026-12-14): facts read from Windows, and catalogue acts handed to the action executor (same tiers / confirmation)
    Battery,
    VolumeGet,
    VolumeSet,
    VolumeUp,
    VolumeDown,
    Mute,
    Unmute,
    OpenFolder,
    OpenApp,
    UndoSort,
    // 2026-12-17: exact worked arithmetic when the person asks for steps
    Arithmetic,
}

/// <summary>Result of a reflex-lane attempt. <see cref="Language"/> is never Auto when Matched.</summary>
public sealed record ReflexResult(bool Matched, string Reply, LanguageCode Language, ReflexKind Kind = ReflexKind.None, string By = "rules")
{
    /// <summary>Set for an ACT of the device lane (open a folder / app, change the volume): the engine records it in the trigger log and the
    /// executor runs it through the permission tier, the voice-confidence fail-safe and the audit log like every other act. Reply is empty then.</summary>
    public VAANI.Brain.Conversation.ActionRequest? Action { get; init; }

    /// <summary>What the voice says when it differs from the screen text (the time: "do baj kar paanch minute" instead of "2:05"). Null = say Reply.</summary>
    public string? Spoken { get; init; }

    /// <summary>Short handler name for the turn summary ("clock_time", "get_battery", "volume_set", "open_app" ...). Never user text.</summary>
    public string? Handler { get; init; }

    public static ReflexResult NoMatch { get; } = new(false, string.Empty, LanguageCode.Auto, ReflexKind.None);
}
