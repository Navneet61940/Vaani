namespace VAANI.Avatar;

public enum AvatarEmotion
{
    Neutral,
    Happy,
    Curious,
    Thinking,
    Surprised,
    Concerned,
    Excited
}

public sealed record AvatarVisemeFrame(string VisemeId, float Weight, double TimestampSeconds);

public interface IAvatarController
{
    AvatarEmotion CurrentEmotion { get; }
    void SetEmotion(AvatarEmotion emotion);
    void PushViseme(AvatarVisemeFrame frame);
    void HaltLipSyncImmediate();
}
