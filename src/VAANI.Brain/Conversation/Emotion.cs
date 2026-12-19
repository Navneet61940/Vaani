// Avatar emotion contract (AVATAR wave, AV-b). The planner packet may carry a closed-enum emotion + intensity; EmotionPolicy.Constrain makes
// sure the face never contradicts the words. This type is the Brain-side twin of VAANI.Render.Face.FaceEmotion (same member names, same
// order, same wire names); a test pins that they cannot drift. VAANI.Brain must not reference the renderer, and the older
// VAANI.Avatar.AvatarEmotion (7 members, no policy) is a different enum on purpose.
using VAANI.Core.Models;

namespace VAANI.Brain.Conversation;

/// <summary>The closed set of emotions the avatar face can show. Neutral is the default (value 0). There is no "angry": the assistant never shows anger.</summary>
public enum AvatarEmotion { Neutral, Warm, Happy, Amused, Curious, Thinking, Concerned, Apologetic, Serious, Surprised }

/// <summary>Where a reply sits, for the policy. Anything but Normal restricts which emotions are allowed (the face must match the words).</summary>
public enum EmotionSituation
{
    /// <summary>Ordinary reply / done action.</summary>
    Normal,
    /// <summary>The reply declines, cannot do, or warns.</summary>
    Refusal,
    /// <summary>The turn failed (no model, engine fault, planner error) or the reply reports an error.</summary>
    Error,
    /// <summary>A kill-switch / E-STOP / stop-order acknowledgement.</summary>
    StopAck,
    /// <summary>The engine is not sure what the person said: "please say it again".</summary>
    LowConfidence,
    /// <summary>A permission was denied.</summary>
    PermissionDenied,
    /// <summary>An action or work item could not run or failed.</summary>
    ActionFailed,
    /// <summary>A sensitive step (delete / send / spend / share) is being confirmed or reported.</summary>
    Sensitive,
    /// <summary>Bad news, loss, condolence.</summary>
    Sorrow,
    /// <summary>One short clarifying question the model chose to ask.</summary>
    Clarify,
}

/// <summary>An emotion with its intensity (0..<see cref="EmotionPolicy.MaxIntensity"/>) and, when the policy changed the proposal, why.</summary>
public readonly record struct EmotionDecision(AvatarEmotion Emotion, double Intensity, string? ClampReason)
{
    public static EmotionDecision Neutral { get; } = new(AvatarEmotion.Neutral, 0.0, null);
    public bool WasClamped => ClampReason is not null;
}

/// <summary>Closed wire names for the planner JSON "emotion" field (lower-case, exact).</summary>
public static class EmotionWire
{
    public static IReadOnlyList<string> Names { get; } =
        ["neutral", "warm", "happy", "amused", "curious", "thinking", "concerned", "apologetic", "serious", "surprised"];

    public static string Name(AvatarEmotion e) => Names[(int)e];

    /// <summary>Exact lower-case name only; anything else is not a member.</summary>
    public static bool TryParse(string? s, out AvatarEmotion e)
    {
        e = AvatarEmotion.Neutral;
        if (s is null) return false;
        for (var i = 0; i < Names.Count; i++)
            if (string.Equals(Names[i], s, StringComparison.Ordinal)) { e = (AvatarEmotion)i; return true; }
        return false;
    }

    /// <summary>
    /// The lenient reading used for the model's field: trimmed, case-insensitive; an unknown or empty value is Neutral (contract decision 3:
    /// "unknown -> neutral"), never a rejection of the whole packet. <paramref name="known"/> says whether it was a real member.
    /// </summary>
    public static AvatarEmotion Parse(string? s, out bool known)
    {
        known = false;
        if (string.IsNullOrWhiteSpace(s)) return AvatarEmotion.Neutral;
        var t = s.Trim().ToLowerInvariant();
        if (TryParse(t, out var e)) { known = true; return e; }
        return AvatarEmotion.Neutral;
    }
}

/// <summary>
/// "The face never contradicts the words." Pure, deterministic, no model, no state.
/// Rules: refusals, errors, kill-switch / stop acknowledgements, low confidence ("please say again"), permission denials, failed or
/// sensitive actions and bad news can only be apologetic / serious / concerned / neutral (stop acknowledgements only serious / neutral).
/// A model-provided happy / amused / surprised / warm on such a turn is clamped to the situation's default. Intensity never exceeds
/// <see cref="MaxIntensity"/>; restricted situations are capped lower (<see cref="RestrictedMaxIntensity"/>). The text scan below can only
/// RESTRICT (it never adds an emotion): it is a safety net for a model that forgets, not a way to understand the person.
/// </summary>
public static class EmotionPolicy
{
    public const double MaxIntensity = 0.85;
    public const double RestrictedMaxIntensity = 0.6;

    /// <summary>The emotion + intensity used when the model gave none, by turn kind.</summary>
    public static EmotionDecision DefaultFor(TurnKind kind) => kind switch
    {
        TurnKind.Reply => new(AvatarEmotion.Warm, 0.30, null),
        TurnKind.Remember => new(AvatarEmotion.Warm, 0.25, null),
        _ => new(AvatarEmotion.Neutral, 0.20, null),
    };

    /// <summary>What a situation falls back to when the proposal is not allowed (or missing).</summary>
    public static EmotionDecision FallbackFor(EmotionSituation s) => s switch
    {
        EmotionSituation.Refusal => new(AvatarEmotion.Serious, 0.40, null),
        EmotionSituation.Error => new(AvatarEmotion.Apologetic, 0.50, null),
        EmotionSituation.StopAck => new(AvatarEmotion.Serious, 0.35, null),
        EmotionSituation.LowConfidence => new(AvatarEmotion.Apologetic, 0.30, null),
        EmotionSituation.PermissionDenied => new(AvatarEmotion.Serious, 0.40, null),
        EmotionSituation.ActionFailed => new(AvatarEmotion.Apologetic, 0.50, null),
        EmotionSituation.Sensitive => new(AvatarEmotion.Serious, 0.35, null),
        EmotionSituation.Sorrow => new(AvatarEmotion.Concerned, 0.55, null),
        EmotionSituation.Clarify => new(AvatarEmotion.Curious, 0.30, null),
        _ => new(AvatarEmotion.Warm, 0.30, null),
    };

    /// <summary>True when <paramref name="e"/> may be shown in this situation.</summary>
    public static bool IsAllowed(EmotionSituation s, AvatarEmotion e) => s switch
    {
        EmotionSituation.Normal => true,
        EmotionSituation.StopAck => e is AvatarEmotion.Serious or AvatarEmotion.Neutral,
        EmotionSituation.Clarify => e is not (AvatarEmotion.Happy or AvatarEmotion.Amused or AvatarEmotion.Surprised),
        _ => e is AvatarEmotion.Apologetic or AvatarEmotion.Serious or AvatarEmotion.Concerned or AvatarEmotion.Neutral,
    };

    /// <summary>
    /// Applies the rules. <paramref name="proposed"/> null = the model gave none (default of the situation). When <paramref name="situation"/> is
    /// Normal the reply text is scanned for refusal / error / apology / loss cues (English, Hindi, Hinglish) and the strictest hit applies.
    /// </summary>
    public static EmotionDecision Constrain(AvatarEmotion? proposed, double? intensity, EmotionSituation situation, string? replyText = null,
        TurnKind kind = TurnKind.Reply)
    {
        var effective = situation;
        if (situation is EmotionSituation.Normal or EmotionSituation.Clarify)
        {
            var cue = ScanText(replyText);
            if (cue != EmotionSituation.Normal) effective = cue;
        }

        string? reason = null;
        AvatarEmotion emotion;
        double value;
        if (proposed is null)
        {
            var d = effective == EmotionSituation.Normal ? DefaultFor(kind) : FallbackFor(effective);
            emotion = d.Emotion; value = intensity is { } iv && double.IsFinite(iv) && effective == EmotionSituation.Normal ? iv : d.Intensity;
        }
        else if (!Enum.IsDefined(proposed.Value))
        {
            var d = effective == EmotionSituation.Normal ? DefaultFor(kind) : FallbackFor(effective);
            emotion = d.Emotion; value = d.Intensity; reason = "unknown emotion -> default";
        }
        else if (!IsAllowed(effective, proposed.Value))
        {
            var d = FallbackFor(effective);
            emotion = d.Emotion; value = d.Intensity;
            reason = $"{EmotionWire.Name(proposed.Value)} is not allowed in a {effective} turn -> {EmotionWire.Name(d.Emotion)}";
        }
        else
        {
            emotion = proposed.Value;
            value = intensity is { } iv && double.IsFinite(iv) ? iv : (effective == EmotionSituation.Normal ? 0.5 : FallbackFor(effective).Intensity);
        }

        var cap = effective == EmotionSituation.Normal ? MaxIntensity : RestrictedMaxIntensity;
        value = Math.Clamp(double.IsFinite(value) ? value : 0.0, 0.0, cap);
        if (emotion == AvatarEmotion.Neutral) value = Math.Min(value, 0.5);
        return new EmotionDecision(emotion, value, reason);
    }

    /// <summary>The situation of a finished turn, from structure first (error, control order, failure, confirmation) and the plan second.</summary>
    public static EmotionSituation SituationOf(TurnResult r, string? actFailure = null, bool needsConfirmation = false)
    {
        ArgumentNullException.ThrowIfNull(r);
        if (r.Control is not null && r.Kind == TurnKind.Act && r.Action is { } ca && ca.Action is "stop_all" or "stop_speech" or "cancel_one")
            return EmotionSituation.StopAck;
        if (r.Degraded || !string.IsNullOrEmpty(r.Error)) return EmotionSituation.Error;
        if (!string.IsNullOrEmpty(actFailure)) return EmotionSituation.ActionFailed;
        if (needsConfirmation) return EmotionSituation.Sensitive;
        if (r.IsClarifyingQuestion)
            return r.By == TurnOutcomeBy.Model && r.Plan is { IsClarifyingQuestion: true } ? EmotionSituation.Clarify : EmotionSituation.LowConfidence;
        return EmotionSituation.Normal;
    }

    /// <summary>The emotion of a turn: the plan's proposal (if any) constrained by the situation. Never throws.</summary>
    public static EmotionDecision Resolve(TurnResult r, string? actFailure = null, bool needsConfirmation = false)
    {
        if (r is null) return EmotionDecision.Neutral;
        try
        {
            var sit = SituationOf(r, actFailure, needsConfirmation);
            var plan = r.Plan;
            var proposed = r.By == TurnOutcomeBy.Model ? plan?.Emotion : null;
            double? inten = r.By == TurnOutcomeBy.Model ? plan?.EmotionIntensity : null;
            return Constrain(proposed, inten, sit, r.ReplyText, r.Kind);
        }
        catch (Exception) { return EmotionDecision.Neutral; }
    }

    // ---- text cues (restrict only) ----

    private static readonly string[] RefusalCues =
    [
        // English
        "can't", "cannot", "can not", "unable to", "not able to", "won't", "will not", "i refuse", "not allowed", "isn't allowed", "i'm not allowed",
        "permission denied", "denied", "not permitted", "declin",
        // Hindi (Devanagari; nukta stripped)
        "नहीं कर सकती", "नहीं कर सकता", "नहीं दे सकती", "नहीं हो सकता", "अनुमति नहीं", "इजाज़त नहीं", "इजाजत नहीं", "मना",
        // Hinglish (Roman)
        "nahi kar sakti", "nahi kar sakta", "nahi de sakti", "nahi ho sakta", "nahi kar paungi", "ijazat nahi", "ijaazat nahi", "permission nahi", "mana kar", "mana hai",
    ];

    private static readonly string[] ErrorCues =
    [
        "error", "failed", "failure", "did not work", "didn't work", "went wrong", "something wrong", "could not", "couldn't", "not working",
        "त्रुटि", "असफल", "नहीं हो पाया", "नहीं हो पाई", "गड़बड़", "गलती", "काम नहीं किया",
        "nahi ho paya", "nahi ho payi", "nahi ho paaya", "fail ho", "galti", "gadbad", "kaam nahi kiya", "error aa",
    ];

    private static readonly string[] ApologyCues =
    [
        "sorry", "apolog", "unfortunately", "regret", "my mistake", "my bad",
        "माफ", "क्षमा", "खेद", "दुर्भाग्य", "अफ़सोस", "अफसोस",
        "maaf", "maafi", "afsos", "afsoos", "khed hai", "dukh hai", "sorry",
    ];

    private static readonly string[] SorrowCues =
    [
        "condolence", "passed away", "sad news", "bad news", "my deepest", "lost your", "has died", "funeral",
        "निधन", "श्रद्धांजलि", "दुखद", "बुरी खबर", "बुरी ख़बर",
        "nidhan", "shraddhanjali", "dukhad", "buri khabar", "bura samachar", "guzar gaye", "guzar gayi",
    ];

    /// <summary>The strictest situation the text hints at, or Normal. Sorrow > Refusal > Error > apology (treated as Error).</summary>
    public static EmotionSituation ScanText(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return EmotionSituation.Normal;
        var t = Normalize(text);
        if (HasAny(t, SorrowCues)) return EmotionSituation.Sorrow;
        if (HasAny(t, RefusalCues)) return EmotionSituation.Refusal;
        if (HasAny(t, ErrorCues)) return EmotionSituation.Error;
        if (HasAny(t, ApologyCues)) return EmotionSituation.Error;
        return EmotionSituation.Normal;
    }

    private static string Normalize(string s)
    {
        var chars = new char[s.Length];
        var n = 0;
        foreach (var c in s)
        {
            if (c == '़') continue;                 // Devanagari nukta: "माफ़" == "माफ"
            chars[n++] = c switch { '’' or '‘' => '\'', _ => char.ToLowerInvariant(c) };
        }
        return new string(chars, 0, n);
    }

    private static bool HasAny(string text, string[] cues)
    {
        foreach (var c in cues)
            if (text.Contains(Normalize(c), StringComparison.Ordinal)) return true;
        return false;
    }
}
