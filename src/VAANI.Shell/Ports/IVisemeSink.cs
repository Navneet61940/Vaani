using VAANI.Brain.Conversation;

namespace VAANI.Shell.Ports;

/// <summary>
/// Optional second seam of the rendered avatar: mouth shapes and (AVATAR wave) emotion while speaking. The renderer host supplies it; null = no lip-sync target.
/// The emotion members are default-implemented no-ops so an older sink keeps compiling.
/// </summary>
public interface IVisemeSink
{
    void PushViseme(string visemeId, float weight, double timestampSeconds);
    void PushEnvelope(float level, double timestampSeconds);
    /// <summary>Mouth closed at once (stop order, speech ended).</summary>
    void HaltLipSync();

    /// <summary>A new emotion for the face (already constrained by EmotionPolicy upstream). Intensity 0..1. Raised before the words are spoken.</summary>
    void PushEmotion(AvatarEmotion emotion, double intensity) { }

    /// <summary>True: the current utterance carries real viseme data. False: only a loudness envelope (lip-sync is approximate and is labelled so).</summary>
    void SetVisemeData(bool available) { }
}
