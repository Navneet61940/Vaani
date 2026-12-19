// FAST PATH for catalogue facts and actions (2026-12-14). A pure optimisation: when a sentence is a plain, complete, unambiguous request for ONE
// catalogue fact / action ("what's the time", "kitne baje hain", "volume 50 karo", "downloads kholo", "chrome kholo") it is answered without a
// model call. On ANY doubt it returns NoMatch and the sentence goes to the model planner (which understands intent):
//   - the recogniser (ReflexMatcher) does not cover the WHOLE sentence, or sees a negation / doubt word (reported speech, a question about
//     the feature, a condition, another day);
//   - a SPOKEN sentence whose speech-to-text confidence is known and below MinConfidence (facts and acts), or unknown (acts);
//   - the port it would need is not connected (no OS access: the planner / the handler says so honestly);
//   - an app name that is not exactly ONE installed app (exact or strong match): a similar name goes to the planner, whose open_app act
//     then asks "did you mean ...?".
// Facts come back as a Reply (real readings: clock, battery, volume). Acts come back as an ActionRequest with a CATALOGUE name; the engine
// records the trigger and the TurnExecutor runs it through the permission tier, the voice-confidence fail-safe, the kill switch and the
// audit log exactly like a planned act (same handler, same confirmation rules).
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;

namespace VAANI.Brain.Reflex;

/// <summary>Where the sentence came from: typed, or spoken with the speech-to-text confidence (null = unknown).</summary>
public sealed record FastPathInput(bool IsVoice, double? SttConfidence)
{
    public static FastPathInput Typed { get; } = new(false, null);
    public bool KnownConfidence => SttConfidence is { } c && double.IsFinite(c) && c >= 0 && c <= 1;
}

public sealed class DeviceFastPath
{
    /// <summary>Points one "volume up / down" moves (the volume_up / volume_down default).</summary>
    public const int VolumeStep = 10;

    /// <summary>Below this speech-to-text confidence the fast path never answers (same floor as PermissionManager.DefaultVoiceMinConfidence).</summary>
    public const double MinConfidence = 0.60;

    private readonly TimeProvider _time;
    private readonly DevicePorts _devices;

    public DeviceFastPath(TimeProvider? time = null, DevicePorts? devices = null)
    {
        _time = time ?? TimeProvider.System;
        _devices = devices ?? DevicePorts.None;
    }

    public ReflexResult Try(string? text, LanguageCode languageHint = LanguageCode.Auto, FastPathInput? input = null)
    {
        input ??= FastPathInput.Typed;
        if (input.IsVoice && input.KnownConfidence && input.SttConfidence!.Value < MinConfidence) return ReflexResult.NoMatch;

        IReadOnlyList<AppEntry>? apps = null;
        bool IsSureApp(string name)
        {
            if (_devices.Apps is null || _devices.Shell is null) return false;
            try { apps ??= _devices.Apps.List(); } catch (Exception) { apps = Array.Empty<AppEntry>(); }
            return AppNameMatcher.Find(name, apps).Sure;
        }

        ReflexMatch m;
        try { m = ReflexMatcher.Match(text, IsSureApp); }
        catch (Exception) { return ReflexResult.NoMatch; }
        if (!m.Matched) return ReflexResult.NoMatch;

        // the person's setting is the reply language; with no setting (direct component use) Devanagari words -> Hindi, else the default
        var lang = languageHint is LanguageCode.English or LanguageCode.Hindi or LanguageCode.Hinglish ? languageHint
            : ReflexText.HasDevanagari(text!) ? LanguageCode.Hindi : VaaniLanguage.Default;

        switch (m.Intent)
        {
            case ReflexIntent.Time: return ClockReflex.Answer(ReflexKind.Time, lang, _time.GetLocalNow());
            case ReflexIntent.Date: return ClockReflex.Answer(ReflexKind.Date, lang, _time.GetLocalNow());
            case ReflexIntent.Day: return ClockReflex.Answer(ReflexKind.Day, lang, _time.GetLocalNow());
            case ReflexIntent.Battery when _devices.Power is { } power:
                return Fact(ActionReplies.Battery(lang, Safe(power.Read)), lang, ReflexKind.Battery, "get_battery");
            case ReflexIntent.VolumeGet when _devices.Volume is { } vol:
                var v = Safe(vol.Read);
                return Fact(v is null ? ActionReplies.NoSpeaker(lang) : ActionReplies.VolumeIs(lang, v), lang, ReflexKind.VolumeGet, "get_volume");
        }

        // an ACT from a spoken sentence with unknown confidence is not a plain sure request: the planner (and the executor's fail-safe) decide
        if (input.IsVoice && !input.KnownConfidence) return ReflexResult.NoMatch;
        var hasVolume = _devices.Volume is not null;
        return m.Intent switch
        {
            ReflexIntent.VolumeSet when hasVolume => Act("volume_set", "", lang, ReflexKind.VolumeSet,
                ("level", Math.Clamp(m.Level ?? 0, 0, 100).ToString(System.Globalization.CultureInfo.InvariantCulture))),
            ReflexIntent.VolumeUp when hasVolume => Act("volume_up", "", lang, ReflexKind.VolumeUp),
            ReflexIntent.VolumeDown when hasVolume => Act("volume_down", "", lang, ReflexKind.VolumeDown),
            ReflexIntent.Mute when hasVolume => Act("volume_mute", "", lang, ReflexKind.Mute),
            ReflexIntent.Unmute when hasVolume => Act("volume_unmute", "", lang, ReflexKind.Unmute),
            ReflexIntent.UndoSort => Act("organize_folder", "last", lang, ReflexKind.UndoSort, ("mode", "undo")),
            ReflexIntent.OpenFolder when m.Folder is { } f && _devices.Folders is not null && _devices.Shell is not null =>
                Act("open_folder", f.ToString().ToLowerInvariant(), lang, ReflexKind.OpenFolder),
            ReflexIntent.OpenApp when m.App is { Length: > 0 } a && _devices.Apps is not null && _devices.Shell is not null =>
                Act("open_app", a, lang, ReflexKind.OpenApp),
            _ => ReflexResult.NoMatch,
        };
    }

    private static T? Safe<T>(Func<T?> f) where T : class
    {
        try { return f(); } catch (Exception) { return null; }
    }

    private static ReflexResult Fact(string reply, LanguageCode lang, ReflexKind kind, string handler) =>
        new(true, reply, lang, kind) { Handler = handler };

    private static ReflexResult Act(string action, string target, LanguageCode lang, ReflexKind kind, params (string Key, string Value)[] args) =>
        new(true, string.Empty, lang, kind)
        {
            Action = new ActionRequest(action, target, args.ToDictionary(a => a.Key, a => a.Value, StringComparer.Ordinal)),
            Handler = action,
        };
}
