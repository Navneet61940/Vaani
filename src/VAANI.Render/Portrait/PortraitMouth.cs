// PortraitMouth: the mouth model of every portrait style (pure, no graphics, unit-testable).
// Inputs, all optional and combinable:
//   - real visemes (SAPI ids 0..21: Windows OneCore / SAPI voices) -> five-channel table -> Open / Wide / Round targets;
//   - the loudness envelope of the PCM that is really being played (every engine: Piper, or a Windows voice) -> jaw opening.
// With visemes the envelope scales the opening (a vowel in a quiet frame is a smaller mouth); with the envelope alone the jaw follows the loudness.
// Outputs are smoothed (fast attack, slower release) and advance with Update(dt), so the same event stream always gives the same mouth series.
using VAANI.Render.Face;

namespace VAANI.Render.Portrait;

public sealed class PortraitMouth
{
    /// <summary>Seconds a viseme stays "current" without a newer one (SAPI sends a shape every 50-250 ms while speaking).</summary>
    public const double VisemeHold = 0.6;
    /// <summary>Seconds an envelope frame stays "fresh" (frames come every 40 ms while audio plays).</summary>
    public const double EnvelopeHold = 0.25;

    private double _t, _visemeAt = -100, _envAt = -100;
    private float _vOpen, _vWide, _vRound, _env;
    private bool _closure;

    /// <summary>Smoothed mouth shape, 0..1.</summary>
    public float Open { get; private set; }
    public float Wide { get; private set; }
    public float Round { get; private set; }
    /// <summary>"visemes", "envelope" or "none": what drove the mouth in the last Update.</summary>
    public string Source { get; private set; } = "none";

    /// <summary>A SAPI viseme ("v8", "8") or "envelope". Returns false for an id that is neither.</summary>
    public bool PushViseme(string? id, float weight)
    {
        if (string.Equals(id, "envelope", StringComparison.OrdinalIgnoreCase)) { SetEnvelope(weight); return true; }
        if (!FaceVisemes.TryParseId(id, out int v)) return false;
        float aa = FaceVisemes.Weight(v, 0, 0), ih = FaceVisemes.Weight(v, 1, 0), ou = FaceVisemes.Weight(v, 2, 0), ee = FaceVisemes.Weight(v, 3, 0), oh = FaceVisemes.Weight(v, 4, 0);
        float w = Math.Clamp(weight <= 0 || float.IsNaN(weight) ? 1f : weight, 0f, 1f);
        _visemeAt = _t;
        _closure = FaceVisemes.IsClosure(v);
        if (_closure || v == FaceVisemes.Silence) { _vOpen = _vWide = _vRound = 0; return true; }
        _vOpen = Math.Clamp(aa + 0.75f * oh + 0.40f * ih + 0.35f * ee + 0.30f * ou, 0f, 1f) * w;
        _vWide = Math.Clamp(ee + 0.5f * ih, 0f, 1f) * w;
        _vRound = Math.Clamp(ou + 0.6f * oh, 0f, 1f) * w;
        return true;
    }

    /// <summary>Loudness of the audio being played right now (0..1; 0 = silence between words closes the mouth).</summary>
    public void SetEnvelope(float level)
    {
        _env = Math.Clamp(float.IsNaN(level) ? 0f : level, 0f, 1f);
        _envAt = _t;
    }

    /// <summary>Barge-in / end of speech: the mouth closes now (no smoothing).</summary>
    public void Halt()
    {
        _vOpen = _vWide = _vRound = 0; _env = 0; _visemeAt = _envAt = -100; _closure = false;
        Open = Wide = Round = 0; Source = "none";
    }

    public void Update(double dt)
    {
        dt = Math.Clamp(dt, 0, 0.1); _t += dt; float d = (float)dt;
        bool vis = _t - _visemeAt < VisemeHold, env = _t - _envAt < EnvelopeHold;
        float openT, wideT, roundT;
        if (vis)
        {
            Source = "visemes";
            float gain = env && !_closure ? 0.45f + 0.55f * MathF.Min(1f, _env * 1.4f) : 1f;
            openT = _vOpen * gain; wideT = _vWide; roundT = _vRound;
        }
        else if (env)
        {
            Source = "envelope";
            openT = MathF.Pow(_env, 0.75f) * 0.9f;
            wideT = 0.12f * openT; roundT = 0f;
        }
        else { Source = "none"; openT = wideT = roundT = 0f; }
        Open += (openT - Open) * (1f - MathF.Exp(-(openT > Open ? 28f : 16f) * d));
        Wide += (wideT - Wide) * (1f - MathF.Exp(-16f * d));
        Round += (roundT - Round) * (1f - MathF.Exp(-16f * d));
    }
}
