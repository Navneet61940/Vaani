namespace VAANI.Avatar;

public enum AvatarPresenceState
{
    Idle,
    Listening,
    Thinking,
    Speaking,
    Interrupted
}

public sealed record AvatarStateSnapshot(
    string Emotion,
    string Presence,
    float MouthOpen,
    string ActiveViseme,
    float GazeX,
    float GazeY,
    bool Is3DMode);

/// <summary>
/// Thread-safe 3D Avatar state machine and multilingual (English / Hindi Devanagari / Hinglish)
/// phoneme-to-viseme mapper. Immediately zeroes all lip-sync weights on barge-in/interruption.
/// </summary>
public sealed class AvatarStateMachine : IAvatarController
{
    private readonly object _gate = new();
    private AvatarEmotion _emotion = AvatarEmotion.Neutral;
    private AvatarPresenceState _presence = AvatarPresenceState.Idle;
    private float _mouthOpen;
    private string _activeViseme = "sil";
    private float _gazeX;
    private float _gazeY;
    private bool _is3DMode = true;

    public AvatarEmotion CurrentEmotion
    {
        get { lock (_gate) return _emotion; }
    }

    public AvatarPresenceState Presence
    {
        get { lock (_gate) return _presence; }
    }

    public void SetEmotion(AvatarEmotion emotion)
    {
        lock (_gate) _emotion = emotion;
    }

    public void SetPresence(AvatarPresenceState presence)
    {
        lock (_gate)
        {
            _presence = presence;
            if (presence is AvatarPresenceState.Idle or AvatarPresenceState.Interrupted or AvatarPresenceState.Listening)
            {
                _mouthOpen = 0f;
                _activeViseme = "sil";
            }
        }
    }

    public void SetGaze(float x, float y)
    {
        lock (_gate)
        {
            _gazeX = Math.Clamp(x, -1f, 1f);
            _gazeY = Math.Clamp(y, -1f, 1f);
        }
    }

    public void SetRenderMode(bool is3D)
    {
        lock (_gate) _is3DMode = is3D;
    }

    public void PushViseme(AvatarVisemeFrame frame)
    {
        lock (_gate)
        {
            if (_presence == AvatarPresenceState.Interrupted)
            {
                _mouthOpen = 0f;
                _activeViseme = "sil";
                return;
            }
            _activeViseme = frame.VisemeId;
            _mouthOpen = Math.Clamp(frame.Weight, 0f, 1f);
        }
    }

    public void HaltLipSyncImmediate()
    {
        lock (_gate)
        {
            _presence = AvatarPresenceState.Interrupted;
            _mouthOpen = 0f;
            _activeViseme = "sil";
        }
    }

    public AvatarStateSnapshot GetSnapshot()
    {
        lock (_gate)
        {
            return new AvatarStateSnapshot(
                _emotion.ToString().ToLowerInvariant(),
                _presence.ToString().ToLowerInvariant(),
                _mouthOpen,
                _activeViseme,
                _gazeX,
                _gazeY,
                _is3DMode);
        }
    }

    /// <summary>
    /// Maps English, Hinglish, and Hindi Devanagari characters into ARKit/VRM viseme IDs
    /// (`aa`, `ee`, `ih`, `oh`, `ou`, `pp`, `ff`, `sil`) for audio-synchronized lip-sync.
    /// </summary>
    public static IReadOnlyList<AvatarVisemeFrame> TextToVisemeTimeline(string text, double totalDurationSeconds)
    {
        if (string.IsNullOrWhiteSpace(text) || totalDurationSeconds <= 0)
        {
            return [new AvatarVisemeFrame("sil", 0f, 0)];
        }

        var chars = text.Trim();
        var frames = new List<AvatarVisemeFrame>(chars.Length + 1);
        var step = totalDurationSeconds / Math.Max(1, chars.Length);

        for (int i = 0; i < chars.Length; i++)
        {
            var ch = char.ToLowerInvariant(chars[i]);
            var (viseme, weight) = ch switch
            {
                'a' or 'अ' or 'आ' or 'ा' => ("aa", 0.85f),
                'e' or 'ए' or 'ऐ' or 'े' or 'ै' => ("ee", 0.65f),
                'i' or 'y' or 'इ' or 'ई' or 'ि' or 'ी' => ("ih", 0.55f),
                'o' or 'ओ' or 'औ' or 'ो' or 'ौ' => ("oh", 0.78f),
                'u' or 'उ' or 'ऊ' or 'ु' or 'ू' => ("ou", 0.70f),
                'p' or 'b' or 'm' or 'प' or 'ब' or 'म' => ("pp", 0.12f),
                'f' or 'v' or 'w' or 'फ' or 'व' => ("ff", 0.28f),
                ' ' or '.' or ',' or '!' or '?' or '।' or '\n' => ("sil", 0.0f),
                _ => ("aa", 0.35f)
            };

            frames.Add(new AvatarVisemeFrame(viseme, weight, Math.Round(i * step, 3)));
        }

        frames.Add(new AvatarVisemeFrame("sil", 0f, Math.Round(totalDurationSeconds, 3)));
        return frames;
    }
}
