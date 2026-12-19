// The face engine (AVATAR wave, AV-b, decision 2). Pure and deterministic: an injected clock (or explicit dt) and a seeded PRNG are the only
// sources of time and chance, so the same inputs give bit-identical outputs. No D3D, no model: it produces expression weights (VRM presets)
// and bone pose offsets in a reusable FaceOutput. Zero per-frame allocations in Update (tested).
//
// Behaviour (all numbers are DESIGN values from docs/AVATAR_FACE_RESEARCH.md section 3, tuned by eye later):
//  * emotion: critically damped per channel, onset 120-200 ms (90 % rise), decay 300-500 ms, never above 0.85, anticipation 150 ms
//    (the wiring sets the emotion at turn completion, i.e. at least 150 ms before the first viseme; the onset has reached ~90 % by then).
//  * visemes: SAPI id stream -> aa/ih/ou/ee/oh; viseme 21 (p b m) forces every opening shape to ~0 and caps emotion mouth shapes at 0.25.
//  * blink: random 2-6 s, 100-150 ms, 10 % double, suppressed while surprised > 0.5, soft blink at sentence end / amused onset.
//  * eyes: micro saccades 0.2-1 deg every 0.3-1.5 s, gaze shifts with the eyes leading and the head following at 30 % later;
//    thinking = gaze up and to the viewer's left; listening = tilt + brow 0.08 + nod at the end of the user's phrase.
//  * breathing, sway, asymmetry: never a frozen face.
//  * missing expressions (caps): the weight is not faked; pose-only fallback, gap listed in Gaps.
using System;
using System.Collections.Generic;

namespace VAANI.Render.Face;

public sealed class FaceEngine
{
    public const double AnticipationSeconds = 0.15;
    public const double EmotionCap = 0.85;
    /// <summary>Intensity at which the emotion table values apply 1:1 ("clear" emotion).</summary>
    public const double ReferenceIntensity = 0.6;
    public const double SpeakingMouthEmotionCap = 0.40;
    public const double ClosureMouthEmotionCap = 0.25;
    public const double LatencyMinMs = -125, LatencyMaxMs = 45;
    private const int VisemeQueue = 256;
    private const double MaxStep = 0.1;

    private readonly object _gate = new();   // inputs arrive from UI / playback threads, Update from the render thread
    private readonly IFaceClock? _clock;
    private FaceRandom _rng;
    private double _time;
    private double _lastClock;
    private bool _clockPrimed;
    private FaceModelCaps _caps = FaceModelCaps.All();
    private IReadOnlyList<FaceCapabilityGap> _gaps = Array.Empty<FaceCapabilityGap>();

    // ---- damped state ----
    private struct Damp
    {
        public double V, Vel;
        public void Step(double target, double rise90, double fall90, double dt)
        {
            double t = Math.Abs(target) >= Math.Abs(V) ? rise90 : fall90;
            double w = 3.89 / Math.Max(1e-3, t);
            double c = V - target, tmp = Vel + w * c, e = Math.Exp(-w * dt);
            V = target + (c + tmp * dt) * e;
            Vel = (Vel - w * tmp * dt) * e;
        }
        public void Reset(double v = 0) { V = v; Vel = 0; }
    }

    private readonly Damp[] _expr = new Damp[FaceOutput.ExpressionCount];   // emotion presets + gaze presets (not mouth/blink)
    private readonly Damp[] _mouth = new Damp[5];
    private Damp _headPitch, _headRoll, _gazeYaw, _gazePitch, _headFollowYaw, _headFollowPitch, _listenRoll, _listenPitch, _swayScale;
    private Damp _microYawL, _microPitchL, _microYawR, _microPitchR;

    // ---- emotion ----
    private FaceEmotion _emotion = FaceEmotion.Neutral;
    private double _intensity;
    private double _emoSetAt = double.NegativeInfinity;
    private double _lastSpeakingAt = double.NegativeInfinity, _utterStart = double.NegativeInfinity;
    private double _rise90 = 0.16, _fall90 = 0.40;
    private double _emotionHold = 2.0;
    private double _emotionFactor;                // 1 while active, 0 after the hold

    // ---- presence / speaking ----
    private FacePresence _presence = FacePresence.Idle;
    private bool _speaking;
    private bool _visemeData = true;              // lip-sync source of the current utterance
    private bool _sawViseme;
    private float _envelope;
    private double _envelopeAt = double.NegativeInfinity;
    private double _latency;                      // seconds added to viseme start times

    // ---- visemes ----
    private readonly int[] _qId = new int[VisemeQueue];
    private readonly double[] _qStart = new double[VisemeQueue], _qDur = new double[VisemeQueue];
    private int _qHead, _qCount;
    private int _curId = -1;
    private double _curStart, _curDur;

    // ---- blink ----
    private double _nextBlinkAt, _blinkStart = double.NegativeInfinity, _blinkDur, _blinkDepth = 1, _lastBlinkAt = double.NegativeInfinity;
    private bool _blinkActive, _doublePending;
    private double _doubleAt;

    // ---- gaze / saccades ----
    private double _gazeTargetYaw, _gazeTargetPitch;      // requested (degrees), before presence/emotion bias
    private bool _gazeExplicit;
    private double _nextSaccadeAt, _saccYaw, _saccPitch;
    private double _nextAversionAt, _aversionUntil, _aversionYaw, _aversionPitch;

    // ---- listening ----
    private double _nodStart = double.NegativeInfinity;
    private const double NodDuration = 0.45;

    // ---- idle motion ----
    private readonly double[] _ph = new double[16];
    private double _breathPhase;
    private readonly double _rollBias, _vergence, _blinkAsym, _sideSign;
    private double _motionScale = 1.0;

    public FaceOutput Output { get; } = new();

    /// <param name="clock">Used by <see cref="Update()"/>; null = only explicit <see cref="Update(double)"/>.</param>
    public FaceEngine(IFaceClock? clock = null, int seed = 1)
    {
        _clock = clock;
        _rng = new FaceRandom(seed);
        for (int i = 0; i < _ph.Length; i++) _ph[i] = _rng.NextDouble() * Math.PI * 2;
        _rollBias = _rng.Signed() * 0.45;
        _vergence = 0.05 + _rng.NextDouble() * 0.08;
        _blinkAsym = 0.96 + _rng.NextDouble() * 0.04;
        _sideSign = _rng.NextDouble() < 0.5 ? -1 : 1;
        _nextBlinkAt = _rng.Range(2.0, 6.0);
        _nextSaccadeAt = _rng.Range(0.3, 1.5);
        _nextAversionAt = _rng.Range(3.0, 7.0);
        _swayScale.V = 1; _swayScale.Reset(1);
        Output.CurrentViseme = -1;
    }

    // =============================================================== bind / inputs

    public FaceModelCaps Caps => _caps;
    /// <summary>The expression gaps of the bound model (empty when it has everything). Show in the avatar diagnostics.</summary>
    public IReadOnlyList<FaceCapabilityGap> Gaps => _gaps;

    public void BindModel(FaceModelCaps caps)
    {
        lock (_gate)
        {
        _caps = caps ?? throw new ArgumentNullException(nameof(caps));
        _gaps = caps.Gaps();
            }
    }

    public double TimeSeconds => _time;
    public FaceEmotion Emotion => _emotion;
    public double Intensity => _intensity;
    public FacePresence Presence => _presence;
    public LipSyncStatus LipSync => Output.LipSync;

    /// <summary>Seconds added to every viseme start time (positive = mouth later, negative = earlier). Clamped to -125..+45 ms; default 0.</summary>
    public double LatencyCompensationMs
    {
        get => _latency * 1000.0;
        set => _latency = Math.Clamp(double.IsFinite(value) ? value : 0, LatencyMinMs, LatencyMaxMs) / 1000.0;
    }

    /// <summary>Sets the emotion (intensity 0..1, capped at 0.85). Call it as soon as the turn is known: it must lead the first word by at least <see cref="AnticipationSeconds"/>.</summary>
    public void SetEmotion(FaceEmotion emotion, double intensity)
    {
        lock (_gate)
        {
        if (!Enum.IsDefined(emotion)) emotion = FaceEmotion.Neutral;
        double i = double.IsFinite(intensity) ? Math.Clamp(intensity, 0, 1) : 0;
        bool changed = emotion != _emotion;
        _emotion = emotion; _intensity = i; _emoSetAt = _time;
        _rise90 = 0.20 - 0.08 * i;                 // 120..200 ms
        _fall90 = 0.30 + 0.20 * (1 - i);           // 300..500 ms
        _emotionHold = emotion == FaceEmotion.Surprised ? 1.5 : 2.5;
        _emotionFactor = 1;
        if (emotion == FaceEmotion.Amused && changed) StartBlink(0.6, 0.14);       // amused = smile + a soft blink
            }
    }

    public void SetPresence(FacePresence p)
    {
        lock (_gate)
        {
        if (p == _presence) return;
        if (_presence == FacePresence.Speaking) _lastSpeakingAt = _time;
        _presence = p;
        _motionScale = p == FacePresence.Stopped ? 0.12 : 1.0;
        if (p == FacePresence.Stopped) HaltLipSync();
        if (p == FacePresence.Speaking) BeginUtterance(true);
        else if (_speaking && p != FacePresence.Speaking) { _speaking = false; _lastSpeakingAt = _time; }
            }
    }

    /// <summary>Speech starts: <paramref name="hasVisemeData"/> false means the voice has no viseme data (lip-sync becomes the labelled approximate envelope).</summary>
    public void BeginUtterance(bool hasVisemeData)
    {
        lock (_gate)
        {
        _speaking = true; _visemeData = hasVisemeData; _sawViseme = false; _lastSpeakingAt = _time; _utterStart = _time;
            }
    }

    public void EndUtterance()
    {
        lock (_gate)
        {
        _speaking = false; _lastSpeakingAt = _time;
        _qCount = 0; _curId = -1;
            }
    }

    /// <summary>Loudness 0..1 of the current speech (used as a jaw drive only when there is no viseme data).</summary>
    public void SetEnvelope(float level)
    {
        lock (_gate)
        {
        _envelope = float.IsFinite(level) ? Math.Clamp(level, 0f, 1f) : 0f;
        _envelopeAt = _time;
        if (!_speaking && _envelope > 0.02f) { _speaking = true; _visemeData = true; _sawViseme = false; _lastSpeakingAt = _time; _utterStart = _time; }
            }
    }

    /// <summary>A viseme that starts now (the speaker already releases it at the right playback position).</summary>
    public void PushViseme(int sapiId, double durationSeconds = 0.08) { lock (_gate) ScheduleViseme(sapiId, _time, durationSeconds); }

    /// <summary>A viseme with an explicit start on the engine timeline (seconds). Start times must not go backwards.</summary>
    public void ScheduleViseme(int sapiId, double startSeconds, double durationSeconds)
    {
        lock (_gate)
        {
        if (!FaceVisemes.IsValid(sapiId) || !double.IsFinite(startSeconds)) return;
        double dur = double.IsFinite(durationSeconds) ? Math.Clamp(durationSeconds, 0.02, 1.0) : 0.08;
        if (!_speaking) { _speaking = true; _lastSpeakingAt = _time; _utterStart = _time; }
        _sawViseme = true; _visemeData = true;
        if (_qCount == VisemeQueue) { _qHead = (_qHead + 1) % VisemeQueue; _qCount--; }   // drop the oldest, never allocate
        int at = (_qHead + _qCount) % VisemeQueue;
        _qId[at] = sapiId; _qStart[at] = startSeconds + _latency; _qDur[at] = dur; _qCount++;
            }
    }

    /// <summary>Mouth closes now (stop order, barge-in, end of speech): the queue is purged and the mouth eases shut.</summary>
    public void HaltLipSync()
    {
        lock (_gate)
        {
        _qCount = 0; _curId = -1; _envelope = 0; _sawViseme = false;
            }
    }

    /// <summary>Where the eyes should look (degrees; yaw + = viewer's right, pitch + = up). Null target: back to the user / camera.</summary>
    public void SetGazeTarget(double yawDeg, double pitchDeg)
    {
        lock (_gate)
        {
        _gazeTargetYaw = Math.Clamp(double.IsFinite(yawDeg) ? yawDeg : 0, -35, 35);
        _gazeTargetPitch = Math.Clamp(double.IsFinite(pitchDeg) ? pitchDeg : 0, -25, 25);
        _gazeExplicit = true;
            }
    }

    public void ClearGazeTarget() { lock (_gate) { _gazeExplicit = false; _gazeTargetYaw = _gazeTargetPitch = 0; } }

    /// <summary>The user finished a phrase while she listens: a small nod.</summary>
    public void NotifyUserPhraseEnd() { lock (_gate) { if (_presence == FacePresence.Listening) _nodStart = _time; } }

    /// <summary>A sentence of her own speech ended: a soft blink.</summary>
    public void NotifySentenceEnd() { lock (_gate) { if (!_blinkActive && _time - _lastBlinkAt > 0.4) StartBlink(0.6, 0.13); } }

    // =============================================================== update

    /// <summary>Advances by the injected clock (first call = no time passes).</summary>
    public void Update()
    {
        if (_clock is null) throw new InvalidOperationException("Update() needs a clock; use Update(double dt) or pass an IFaceClock.");
        double now = _clock.NowSeconds;
        double dt = _clockPrimed ? now - _lastClock : 0;
        _lastClock = now; _clockPrimed = true;
        Update(dt);
    }

    public void Update(double dt)
    {
        if (!double.IsFinite(dt) || dt < 0) dt = 0;
        if (dt > MaxStep)
        {
            // a frame hitch: step in slices so the damped springs stay stable and timed events fire in order
            int n = (int)Math.Ceiling(dt / MaxStep);
            double h = dt / n;
            for (int k = 0; k < n; k++) Step(h);
            return;
        }
        Step(dt);
    }

    private void Step(double dt)
    {
        lock (_gate) StepLocked(dt);
    }

    private void StepLocked(double dt)
    {
        _time += dt;
        double t = _time;
        var o = Output;
        var caps = _caps;

        // ---------------- speech state
        bool speakingNow = _speaking || _presence == FacePresence.Speaking;
        if (speakingNow) _lastSpeakingAt = t;
        Advance(t);
        bool closure = _curId == FaceVisemes.Closure;

        // ---------------- emotion channels
        double since = t - Math.Max(_emoSetAt, _lastSpeakingAt);
        bool holdThinking = _emotion == FaceEmotion.Thinking && _presence == FacePresence.Thinking;
        if (!speakingNow && !holdThinking && since > _emotionHold) _emotionFactor = 0;   // decays after the words (the channels ease out)
        double f = _emotionFactor;
        // surprise is short: after 1.5 s it relaxes to 40 %
        double surpriseHold = _emotion == FaceEmotion.Surprised && t - _emoSetAt > 1.5 ? 0.4 : 1.0;
        double scale = Math.Clamp(_intensity / ReferenceIntensity, 0, 1.4) * f;

        EmoTargets(_emotion, out double eHappy, out double eAngry, out double eSad, out double eSurp, out double eRelax,
            out double ePitch, out double eRoll, out double eGazeYaw, out double eGazePitch, out double eSway);
        eHappy *= scale; eAngry *= scale; eSad *= scale; eSurp *= scale * surpriseHold; eRelax *= scale;
        double ePitchS = ePitch * scale, eRollS = eRoll * scale, eGazeYawS = eGazeYaw * scale, eGazePitchS = eGazePitch * scale;

        // listening: brow raise 0.08 (surprised), else bone fallback
        double listenBrow = _presence == FacePresence.Listening ? 0.08 : 0;
        double listenLift = 0;
        double fallbackLift = 0;
        if (!caps.Has(FaceExpression.Surprised))
        {
            // no brow shape: curious / surprised / listening become head lift only (reported in Gaps, never faked with another shape)
            fallbackLift = (eSurp > 0 ? 4.0 * eSurp / 0.65 : 0) + listenBrow * 20.0;
            eSurp = 0; listenBrow = 0;
        }
        listenLift = fallbackLift;

        // while speaking the emotion presets that also move the mouth are capped so the visemes own the mouth
        double mouthCap = closure ? ClosureMouthEmotionCap : speakingNow ? SpeakingMouthEmotionCap : EmotionCap;
        double surpTotal = Math.Max(eSurp, listenBrow);
        double wHappy = CapEmo(eHappy, FaceExpression.Happy, mouthCap);
        double wAngry = CapEmo(eAngry, FaceExpression.Angry, mouthCap);
        double wSad = CapEmo(eSad, FaceExpression.Sad, mouthCap);
        double wSurp = CapEmo(surpTotal, FaceExpression.Surprised, mouthCap);
        double wRelax = CapEmo(eRelax, FaceExpression.Relaxed, mouthCap);

        _expr[(int)FaceExpression.Happy].Step(caps.Has(FaceExpression.Happy) ? wHappy : 0, _rise90, _fall90, dt);
        _expr[(int)FaceExpression.Angry].Step(caps.Has(FaceExpression.Angry) ? wAngry : 0, _rise90, _fall90, dt);
        _expr[(int)FaceExpression.Sad].Step(caps.Has(FaceExpression.Sad) ? wSad : 0, _rise90, _fall90, dt);
        _expr[(int)FaceExpression.Surprised].Step(caps.Has(FaceExpression.Surprised) ? wSurp : 0, _rise90, _fall90, dt);
        _expr[(int)FaceExpression.Relaxed].Step(caps.Has(FaceExpression.Relaxed) ? wRelax : 0, _rise90, _fall90, dt);
        if (closure)
        {
            // overrideMouth: a closure is not negotiable, mouth-moving presets cannot hold it open
            for (int e = (int)FaceExpression.Happy; e <= (int)FaceExpression.Relaxed; e++)
                if (e != (int)FaceExpression.Neutral && _expr[e].V > ClosureMouthEmotionCap) _expr[e].V = ClosureMouthEmotionCap;
        }

        // ---------------- mouth
        LipSyncStatus lip = LipSyncStatus.None;
        double fastRise = closure ? 0.015 : 0.055, fastFall = closure ? 0.015 : 0.075;
        if (speakingNow)
        {
            bool noVisemes = !_visemeData || (!_sawViseme && t - _utterStart > 0.35);
            if (!noVisemes) lip = _sawViseme || _curId >= 0 ? LipSyncStatus.Visemes : LipSyncStatus.None;
            else if (_envelope > 0.02f && t - _envelopeAt < 0.3) lip = LipSyncStatus.ApproximateEnvelope;
        }
        double ageP = 0;
        if (_curId >= 0 && _curDur > 0) ageP = (t - _curStart) / _curDur;
        for (int c = 0; c < 5; c++)
        {
            double target = 0;
            if (lip == LipSyncStatus.Visemes && _curId >= 0)
            {
                target = FaceVisemes.Weight(_curId, c, (float)ageP);
                if (_curId == FaceVisemes.LabioDental && c == 0) target = Math.Min(target, 0.15);
            }
            else if (lip == LipSyncStatus.ApproximateEnvelope && c == 0)
                target = Math.Min(0.8, _envelope * 0.9);   // jaw flap only: labelled approximate, never shown as lip-sync
            _mouth[c].Step(closure ? 0 : target, fastRise, fastFall, dt);
        }

        // ---------------- blink
        double blinkW = BlinkWeight(t, dt);

        // ---------------- gaze
        double wantYaw, wantPitch;
        if (_gazeExplicit) { wantYaw = _gazeTargetYaw; wantPitch = _gazeTargetPitch; }
        else if (_presence == FacePresence.Thinking || (_emotion == FaceEmotion.Thinking && _presence != FacePresence.Speaking && f > 0.2))
        { wantYaw = -18; wantPitch = 12; }
        else { wantYaw = 0; wantPitch = 0; }
        // gaze aversion while talking: look aside briefly now and then, return before the end
        if (speakingNow && !_gazeExplicit)
        {
            if (t >= _nextAversionAt && t >= _aversionUntil)
            {
                _aversionUntil = t + _rng.Range(0.8, 1.5);
                _aversionYaw = _rng.Signed() * 10; _aversionPitch = _rng.Signed() * 6;
                _nextAversionAt = _aversionUntil + _rng.Range(3.0, 7.0);
            }
            if (t < _aversionUntil) { wantYaw += _aversionYaw; wantPitch += _aversionPitch; }
        }
        wantYaw += eGazeYawS; wantPitch += eGazePitchS;
        _gazeYaw.Step(wantYaw, 0.09, 0.09, dt);        // eyes lead
        _gazePitch.Step(wantPitch, 0.09, 0.09, dt);
        _headFollowYaw.Step(_gazeYaw.V * 0.30, 0.38, 0.38, dt);   // head follows later, at 30 % of the angle
        _headFollowPitch.Step(_gazePitch.V * 0.30, 0.38, 0.38, dt);

        // micro saccades
        if (t >= _nextSaccadeAt)
        {
            double amp = _rng.Range(0.2, 1.0), ang = _rng.NextDouble() * Math.PI * 2;
            _saccYaw = amp * Math.Cos(ang); _saccPitch = amp * Math.Sin(ang);
            _nextSaccadeAt = t + _rng.Range(0.3, 1.5);
        }
        double ms = _motionScale;
        _microYawL.Step(_saccYaw * ms, 0.03, 0.03, dt); _microPitchL.Step(_saccPitch * ms, 0.03, 0.03, dt);
        _microYawR.Step(_saccYaw * ms * (1 + _vergence), 0.03, 0.03, dt); _microPitchR.Step(_saccPitch * ms, 0.03, 0.03, dt);

        // ---------------- head / body
        double listenRollT = _presence == FacePresence.Listening ? 3.5 * _sideSign : 0;
        double listenPitchT = _presence == FacePresence.Listening ? 1.0 : 0;
        _listenRoll.Step(listenRollT, 0.35, 0.45, dt);
        _listenPitch.Step(listenPitchT, 0.35, 0.45, dt);
        double nod = 0;
        double np = (t - _nodStart) / NodDuration;
        if (np >= 0 && np <= 1) nod = -5.0 * Math.Sin(Math.PI * np);
        _swayScale.Step(eSway * (_presence == FacePresence.Stopped ? 0.15 : 1.0), 0.4, 0.4, dt);
        _headPitch.Step(ePitchS + listenLift, _rise90, _fall90, dt);
        _headRoll.Step(eRollS, _rise90, _fall90, dt);
        double sw = _swayScale.V * (speakingNow ? 1.6 : 1.0);
        double s1 = 2 * Math.PI * t;
        double swYaw = sw * (0.55 * Math.Sin(s1 * 0.13 + _ph[0]) + 0.30 * Math.Sin(s1 * 0.27 + _ph[1]));
        double swPitch = sw * (0.40 * Math.Sin(s1 * 0.17 + _ph[2]) + 0.20 * Math.Sin(s1 * 0.31 + _ph[3]));
        double swRoll = sw * (0.45 * Math.Sin(s1 * 0.11 + _ph[4]) + 0.25 * Math.Sin(s1 * 0.23 + _ph[5]));
        double envHead = speakingNow ? Math.Min(1.0, _envelope) : 0;
        double talkPitch = envHead * 0.8 * Math.Sin(s1 * 1.9 + _ph[6]);
        double talkYaw = envHead * 0.7 * Math.Sin(s1 * 1.3 + _ph[7]);

        double pitchTot = _headPitch.V + _listenPitch.V + nod + _headFollowPitch.V + (swPitch + talkPitch) * ms;
        double yawTot = _headFollowYaw.V + (swYaw + talkYaw) * ms;
        double rollTot = _headRoll.V + _listenRoll.V + _rollBias * ms + swRoll * ms;

        // breathing: 12-16 cycles / min with slow drift, deeper while speaking
        double breathFreq = 0.25 * (1 + 0.12 * Math.Sin(s1 * 0.05 + _ph[8]));
        _breathPhase += 2 * Math.PI * breathFreq * dt;
        double breath = Math.Sin(_breathPhase);
        double breathAmp = (speakingNow ? 1.3 : 1.0) * ms;

        // ---------------- write output
        Array.Clear(o.Weights);
        double capE = EmotionCap;
        o.Weights[(int)FaceExpression.Happy] = (float)Math.Min(capE, Math.Max(0, _expr[(int)FaceExpression.Happy].V));
        o.Weights[(int)FaceExpression.Angry] = (float)Math.Min(capE, Math.Max(0, _expr[(int)FaceExpression.Angry].V));
        o.Weights[(int)FaceExpression.Sad] = (float)Math.Min(capE, Math.Max(0, _expr[(int)FaceExpression.Sad].V));
        o.Weights[(int)FaceExpression.Surprised] = (float)Math.Min(capE, Math.Max(0, _expr[(int)FaceExpression.Surprised].V));
        o.Weights[(int)FaceExpression.Relaxed] = (float)Math.Min(capE, Math.Max(0, _expr[(int)FaceExpression.Relaxed].V));
        for (int c = 0; c < 5; c++)
        {
            var preset = FaceVisemes.ChannelPreset(c);
            o.Weights[(int)preset] = caps.Has(preset) ? (float)Math.Clamp(_mouth[c].V, 0, 1) : 0f;
        }

        // blink (split when the model has blinkLeft/Right, asymmetric by a tiny amount)
        double happyW = o.Weights[(int)FaceExpression.Happy];
        double depth = Math.Clamp(blinkW * (1 - 0.30 * happyW), 0, 1);
        if (caps.Has(FaceExpression.Blink)) o.Weights[(int)FaceExpression.Blink] = (float)depth;     // the preset closes both lids
        else if (caps.BlinkSplit)                                                                       // only when the model has no combined blink
        {
            o.Weights[(int)FaceExpression.BlinkLeft] = (float)depth;
            o.Weights[(int)FaceExpression.BlinkRight] = (float)(depth * _blinkAsym);
        }
        o.Blinking = _blinkActive;

        // gaze: expressions or bones, never both
        double eyeYaw = _gazeYaw.V, eyePitch = _gazePitch.V;
        o.LeftEyeYaw = (float)(eyeYaw + _microYawL.V - _vergence * 0.5);
        o.LeftEyePitch = (float)(eyePitch + _microPitchL.V);
        o.RightEyeYaw = (float)(eyeYaw + _microYawR.V + _vergence * 0.5);
        o.RightEyePitch = (float)(eyePitch + _microPitchR.V);
        if (caps.GazeMode == FaceGazeMode.Expression)
        {
            double y = eyeYaw + (_microYawL.V + _microYawR.V) * 0.5, p = eyePitch + (_microPitchL.V + _microPitchR.V) * 0.5;
            const double range = 25.0;
            if (caps.Has(FaceExpression.LookLeft)) o.Weights[(int)FaceExpression.LookLeft] = (float)Math.Clamp(-y / range, 0, 1);
            if (caps.Has(FaceExpression.LookRight)) o.Weights[(int)FaceExpression.LookRight] = (float)Math.Clamp(y / range, 0, 1);
            if (caps.Has(FaceExpression.LookUp)) o.Weights[(int)FaceExpression.LookUp] = (float)Math.Clamp(p / range, 0, 1);
            if (caps.Has(FaceExpression.LookDown)) o.Weights[(int)FaceExpression.LookDown] = (float)Math.Clamp(-p / range, 0, 1);
        }

        o.HeadPitch = (float)(pitchTot * 0.65); o.NeckPitch = (float)(pitchTot * 0.35);
        o.HeadYaw = (float)(yawTot * 0.65); o.NeckYaw = (float)(yawTot * 0.35);
        o.HeadRoll = (float)(rollTot * 0.65); o.NeckRoll = (float)(rollTot * 0.35);
        o.ChestPitch = (float)(breath * 0.9 * breathAmp);
        o.ChestRoll = (float)(swRoll * 0.5 * ms);
        o.SpineRoll = (float)(swRoll * 0.3 * ms + _rollBias * 0.3 * ms);
        o.RootOffsetY = (float)(breath * 0.0015 * breathAmp);
        o.RootOffsetX = (float)(Math.Sin(s1 * 0.07 + _ph[9]) * 0.003 * sw * ms);
        o.LipSync = lip;
        o.CurrentViseme = _curId;
    }

    // =============================================================== helpers

    private double CapEmo(double w, FaceExpression e, double mouthCap)
    {
        double cap = _caps.MouthOverride(e) ? mouthCap : EmotionCap;
        return Math.Clamp(w, 0, Math.Min(cap, EmotionCap));
    }

    /// <summary>Takes the viseme that is current at <paramref name="t"/> out of the queue.</summary>
    private void Advance(double t)
    {
        while (_qCount > 0 && _qStart[_qHead] <= t)
        {
            _curId = _qId[_qHead]; _curStart = _qStart[_qHead]; _curDur = _qDur[_qHead];
            _qHead = (_qHead + 1) % VisemeQueue; _qCount--;
        }
        // a viseme that has run out (plus 100 ms grace) and has no successor means the mouth rests
        if (_curId >= 0 && t > _curStart + _curDur + 0.10 && _qCount == 0) _curId = -1;
    }

    private void StartBlink(double depth, double duration)
    {
        if (_blinkActive) return;
        _blinkActive = true; _blinkStart = _time; _blinkDur = duration; _blinkDepth = depth; _lastBlinkAt = _time;
    }

    private double BlinkWeight(double t, double dt)
    {
        if (!_blinkActive)
        {
            bool wide = _expr[(int)FaceExpression.Surprised].V > 0.5 || (_emotion == FaceEmotion.Surprised && _intensity > 0.6 && t - _emoSetAt < 1.6);
            if (_doublePending && t >= _doubleAt) { _doublePending = false; if (!wide) StartBlink(0.9, 0.10); }
            else if (t >= _nextBlinkAt && _presence != FacePresence.Stopped)
            {
                if (wide) _nextBlinkAt = t + 0.4;             // suppressed during wide surprise: ask again shortly
                else
                {
                    StartBlink(1.0, _rng.Range(0.10, 0.15));
                    _nextBlinkAt = t + _rng.Range(2.0, 6.0);
                    if (_rng.NextDouble() < 0.10) { _doublePending = true; _doubleAt = t + _blinkDur + 0.12; }
                }
            }
        }
        if (!_blinkActive) return 0;
        double p = (t - _blinkStart) / _blinkDur;
        if (p >= 1) { _blinkActive = false; return 0; }
        // close 40 %, open 60 %
        double curve = p < 0.4 ? Smooth(p / 0.4) : 1 - Smooth((p - 0.4) / 0.6);
        return curve * _blinkDepth;
    }

    private static double Smooth(double x) { x = x < 0 ? 0 : x > 1 ? 1 : x; return x * x * (3 - 2 * x); }

    /// <summary>Emotion mapping at the reference intensity 0.6. Weights are preset weights; pose in degrees; sway = idle motion scale.</summary>
    private static void EmoTargets(FaceEmotion e, out double happy, out double angry, out double sad, out double surp, out double relax,
        out double pitch, out double roll, out double gazeYaw, out double gazePitch, out double sway)
    {
        happy = angry = sad = surp = relax = pitch = roll = gazeYaw = gazePitch = 0; sway = 1;
        switch (e)
        {
            case FaceEmotion.Warm: happy = 0.22; relax = 0.28; roll = 1.5; break;
            case FaceEmotion.Happy: happy = 0.60; relax = 0.10; roll = 1.2; pitch = 1.0; break;
            case FaceEmotion.Amused: happy = 0.45; roll = 2.0; break;
            case FaceEmotion.Curious: surp = 0.20; roll = 6.0; pitch = 1.5; break;
            case FaceEmotion.Thinking: roll = 2.0; gazeYaw = 0; sway = 0.9; break;       // the gaze itself comes from presence / thinking
            case FaceEmotion.Concerned: sad = 0.35; roll = 4.0; pitch = -2.0; gazePitch = -5.0; break;
            case FaceEmotion.Apologetic: sad = 0.50; pitch = -6.0; gazePitch = -6.0; break;
            case FaceEmotion.Serious: angry = 0.10; sway = 0.5; break;
            case FaceEmotion.Surprised: surp = 0.65; pitch = 3.0; sway = 0.6; break;
        }
    }
}
