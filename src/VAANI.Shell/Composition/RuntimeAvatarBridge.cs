using System;
using VAANI.Shell.Ports;
using VAANI.Wiring;

namespace VAANI.Shell.Composition;

/// <summary>
/// Runtime avatar events -> the shell. Presence (listening / speaking) goes to the view-model callbacks, which push the rendered avatar through
/// IAvatarHostPort; mouth shapes (viseme frames, or the loudness envelope when no viseme is given) go to the optional <see cref="IVisemeSink"/>.
/// </summary>
public sealed class RuntimeAvatarBridge : RuntimePortBase
{
    private readonly IVisemeSink? _sink;
    private readonly Action<bool> _setSpeaking;
    private readonly Action<bool> _setListening;
    private bool _wasSpeaking;

    public RuntimeAvatarBridge(RuntimeHost host, IUiDispatcher ui, Action<bool> setSpeaking, Action<bool> setListening, IVisemeSink? sink = null)
        : base(host, ui)
    {
        _setSpeaking = setSpeaking ?? throw new ArgumentNullException(nameof(setSpeaking));
        _setListening = setListening ?? throw new ArgumentNullException(nameof(setListening));
        _sink = sink;
        Start();
    }

    protected override void Subscribe(IVaaniRuntime rt) => rt.Avatar += OnAvatar;
    protected override void Unsubscribe(IVaaniRuntime rt) => rt.Avatar -= OnAvatar;

    private void OnAvatar(AvatarEvent e) => Ui.Post(() =>
    {
        var speaking = e.Presence == PresenceState.Speaking;
        _setSpeaking(speaking);
        _setListening(e.Presence == PresenceState.Listening);
        if (_sink is not null)
        {
            if (e.VisemeData is { } hasData) _sink.SetVisemeData(hasData);
            if (e.Emotion is { } emo) _sink.PushEmotion(emo, e.EmotionIntensity);
            if (e.Viseme is { } v) _sink.PushViseme(v.VisemeId, v.Weight, v.TimestampSeconds);
            else if (speaking && (e.EnvelopeFrame || e.Envelope > 0f)) _sink.PushEnvelope(e.Envelope, 0);   // zeros are real frames: they close the mouth between words
            if (_wasSpeaking && !speaking) _sink.HaltLipSync();
        }
        _wasSpeaking = speaking;
    });
}
