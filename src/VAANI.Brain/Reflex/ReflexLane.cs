// Facade over the reflex lane (prototype core/reflex-lane.mjs lines 1-9: "three small, sure things - none of them guesses an answer").
// Order: social turn, then clock/date (exact phrases), then the device fast path (DeviceFastPath: more time/date phrasings always; battery,
// volume, open a folder / an installed app only when built with DevicePorts). Everything here is a PURE OPTIMISATION: anything that is not a
// plain, complete, sure request is NoMatch and goes on to the model planner (which understands intent). No model call happens here.
// A spoken sentence whose speech-to-text confidence is known and below DeviceFastPath.MinConfidence never takes the lane.
using VAANI.Brain.Actions;
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

public sealed class ReflexLane
{
    private readonly SocialReflex _social;
    private readonly ClockReflex _clock;
    private readonly DeviceFastPath _device;
    private readonly ArithmeticReflex _arith = new();

    /// <param name="devices">The OS ports of the fast path (battery, volume, folders, apps). Null = only the clock / date / social answers.</param>
    public ReflexLane(TimeProvider? time = null, DevicePorts? devices = null)
    {
        _social = new SocialReflex(time);
        _clock = new ClockReflex(time);
        _device = new DeviceFastPath(time, devices);
    }

    /// <summary><paramref name="languageHint"/> = the person's language setting: a concrete language is the reply language (owner decision
    /// 2026-12-13, the setting drives the reply). Auto (no setting given: direct component use only) keeps the language of the matched phrase.</summary>
    public ReflexResult Try(string? text, LanguageCode languageHint = LanguageCode.Auto, FastPathInput? input = null)
    {
        input ??= FastPathInput.Typed;
        if (input.IsVoice && input.KnownConfidence && input.SttConfidence!.Value < DeviceFastPath.MinConfidence) return ReflexResult.NoMatch;
        var s = _social.TryReply(text, languageHint);
        if (s.Matched) return s with { Handler = "social" };
        var c = _clock.TryAnswer(text, languageHint);
        if (c.Matched) return c;
        var ar = _arith.TryAnswer(text, languageHint);
        return ar.Matched ? ar : _device.Try(text, languageHint, input);
    }
}
