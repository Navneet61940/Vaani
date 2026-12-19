using System;
using VAANI.Avatar;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Presence;

/// <summary>Pure shell-state to renderer-state mapping (no WPF, no GPU).</summary>
public static class AvatarStateMapping
{
    public static AvatarPresenceState ToPresence(AvatarState state) => state switch
    {
        AvatarState.Idle => AvatarPresenceState.Idle,
        AvatarState.Listening => AvatarPresenceState.Listening,
        AvatarState.Thinking => AvatarPresenceState.Thinking,
        AvatarState.Speaking => AvatarPresenceState.Speaking,
        AvatarState.Working => AvatarPresenceState.Thinking,   // the renderer has no separate "working" pose
        _ => AvatarPresenceState.Idle,
    };

    public static AvatarEmotion ToEmotion(AvatarState state) => state switch
    {
        AvatarState.Idle => AvatarEmotion.Neutral,
        AvatarState.Listening => AvatarEmotion.Curious,
        AvatarState.Thinking => AvatarEmotion.Thinking,
        AvatarState.Speaking => AvatarEmotion.Happy,
        AvatarState.Working => AvatarEmotion.Thinking,
        _ => AvatarEmotion.Neutral,
    };

    /// <summary>
    /// True when the lip-sync must be halted for this transition: leaving Speaking, or stop-all. After a halt the renderer
    /// reports Interrupted, so the next utterance MUST call SetPresence(Speaking) again (see <see cref="RenderedAvatarSurface"/>).
    /// </summary>
    public static bool ShouldHaltLipSync(AvatarState from, AvatarState to, bool stopped)
        => (from == AvatarState.Speaking && to != AvatarState.Speaking) || stopped;

    /// <summary>Loudness envelope (0..1) to a viseme frame on the open-mouth viseme; below the floor it is silence.</summary>
    public static AvatarVisemeFrame EnvelopeToViseme(float level, double timestampSeconds)
    {
        float l = float.IsNaN(level) ? 0f : Math.Clamp(level, 0f, 1f);
        return l < 0.04f ? new AvatarVisemeFrame("sil", 0f, timestampSeconds) : new AvatarVisemeFrame("aa", l, timestampSeconds);
    }
}
