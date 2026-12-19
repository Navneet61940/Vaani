using System;
using VAANI.Avatar;
using VAANI.Shell.Ports;
using VAANI.Shell.Presence;

namespace VAANI.Shell.Composition;

/// <summary>Feeds mouth shapes into the rendered avatar (call on the UI thread: the adapters already marshal).</summary>
public sealed class RenderedVisemeSink : IVisemeSink
{
    private readonly RenderedAvatarSurface _surface;
    public RenderedVisemeSink(RenderedAvatarSurface surface) => _surface = surface ?? throw new ArgumentNullException(nameof(surface));
    public void PushViseme(string visemeId, float weight, double timestampSeconds) => _surface.PushViseme(new AvatarVisemeFrame(visemeId, weight, timestampSeconds));
    public void PushEnvelope(float level, double timestampSeconds) => _surface.PushEnvelope(level, timestampSeconds);
    public void HaltLipSync() => _surface.InterruptSpeech();
    public void PushEmotion(VAANI.Brain.Conversation.AvatarEmotion emotion, double intensity) => _surface.PushEmotion(emotion, intensity);
    public void SetVisemeData(bool available) => _surface.SetVisemeData(available);
}
