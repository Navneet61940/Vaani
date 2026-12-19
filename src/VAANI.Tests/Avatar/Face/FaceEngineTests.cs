// AV-b: FaceEngine (deterministic, injected time, seeded RNG). No GPU, no model, no audio.
using VAANI.Render.Face;
using Xunit;

namespace VAANI.Tests.Avatar.Face;

public class FaceEngineTests
{
    internal const double Dt = 1.0 / 60.0;

    internal static void Run(FaceEngine e, double seconds, double dt = Dt, Action<double>? each = null)
    {
        int n = (int)Math.Round(seconds / dt);
        for (int i = 0; i < n; i++) { e.Update(dt); each?.Invoke(e.TimeSeconds); }
    }

    internal static float Sum5(FaceOutput o) => o[FaceExpression.Aa] + o[FaceExpression.Ih] + o[FaceExpression.Ou] + o[FaceExpression.Ee] + o[FaceExpression.Oh];

    private static float[] Snapshot(FaceOutput o) =>
        [.. o.Weights, o.HeadPitch, o.HeadYaw, o.HeadRoll, o.NeckPitch, o.ChestPitch, o.ChestRoll, o.LeftEyeYaw, o.LeftEyePitch, o.RightEyeYaw, o.RootOffsetX, o.RootOffsetY];

    // ------------------------------------------------------------ determinism

    private static List<float[]> Script(int seed)
    {
        var e = new FaceEngine(null, seed);
        var frames = new List<float[]>();
        void Rec(double _) => frames.Add(Snapshot(e.Output));
        e.SetPresence(FacePresence.Listening);
        Run(e, 3, Dt, Rec);
        e.NotifyUserPhraseEnd();
        Run(e, 1, Dt, Rec);
        e.SetEmotion(FaceEmotion.Concerned, 0.7);
        e.SetPresence(FacePresence.Speaking);
        e.PushViseme(2, 0.1); Run(e, 0.1, Dt, Rec);
        e.PushViseme(21, 0.06); Run(e, 0.1, Dt, Rec);
        e.PushViseme(7, 0.12); Run(e, 0.5, Dt, Rec);
        e.SetPresence(FacePresence.Idle);
        Run(e, 6, Dt, Rec);
        return frames;
    }

    [Fact]
    public void Same_seed_same_inputs_give_bit_identical_output()
    {
        var a = Script(7); var b = Script(7);
        Assert.Equal(a.Count, b.Count);
        for (int i = 0; i < a.Count; i++) Assert.True(a[i].AsSpan().SequenceEqual(b[i]), $"frame {i} differs");
    }

    [Fact]
    public void Different_seed_differs()
    {
        var a = Script(7); var b = Script(8);
        bool any = false;
        for (int i = 0; i < a.Count && !any; i++) any = !a[i].AsSpan().SequenceEqual(b[i]);
        Assert.True(any);
    }

    [Fact]
    public void Clock_driven_update_matches_explicit_dt()
    {
        var clock = new ManualFaceClock();
        var a = new FaceEngine(clock, 3); var b = new FaceEngine(null, 3);
        a.Update();                                        // primes the clock: no time passes
        for (int i = 0; i < 120; i++) { clock.Advance(Dt); a.Update(); b.Update(Dt); }
        Assert.Equal(b.TimeSeconds, a.TimeSeconds, 9);
        Assert.True(Snapshot(a.Output).AsSpan().SequenceEqual(Snapshot(b.Output)));
    }

    // ------------------------------------------------------------ blink

    private static (List<double> starts, List<double> durs) Blinks(int seed, double seconds, double dt = 1.0 / 120)
    {
        var e = new FaceEngine(null, seed);
        var starts = new List<double>(); var durs = new List<double>();
        bool prev = false; double t0 = 0;
        Run(e, seconds, dt, t =>
        {
            bool b = e.Output.Blinking;
            if (b && !prev) { starts.Add(t); t0 = t; }
            if (!b && prev) durs.Add(t - t0);
            prev = b;
        });
        return (starts, durs);
    }

    [Fact]
    public void Blink_statistics_match_the_design_numbers()
    {
        var (starts, durs) = Blinks(11, 3000);
        Assert.True(starts.Count > 500, $"blinks {starts.Count}");
        var gaps = new List<double>();
        int doubles = 0;
        double lastPrimary = starts[0];
        for (int i = 1; i < starts.Count; i++)
        {
            if (starts[i] - starts[i - 1] < 1.0) { doubles++; continue; }      // the second blink of a double blink
            gaps.Add(starts[i] - lastPrimary); lastPrimary = starts[i];
        }
        Assert.InRange(gaps.Min(), 2.0 - 0.05, 6.5);
        Assert.InRange(gaps.Max(), 2.0, 6.0 + 0.5 + 0.3);
        Assert.InRange(gaps.Average(), 3.7, 4.3);                       // uniform 2..6 s -> mean 4
        double primary = starts.Count - doubles;
        Assert.InRange(doubles / primary, 0.06, 0.14);                   // about 10 % double blinks
        Assert.InRange(durs.Min(), 0.09, 0.15);                          // 100-150 ms, one frame of quantisation allowed
        Assert.InRange(durs.Max(), 0.10, 0.16);
    }

    [Fact]
    public void Blink_is_suppressed_during_wide_surprise_but_happens_without_it()
    {
        int controlBlinks = 0;
        for (int seed = 1; seed <= 40; seed++)
        {
            var ctl = new FaceEngine(null, seed);
            var sur = new FaceEngine(null, seed);
            int cb = 0, sb = 0;
            bool pc = false, ps = false;
            Run(ctl, 1.9); Run(sur, 1.9);
            sur.SetEmotion(FaceEmotion.Surprised, 0.85);
            for (int i = 0; i < 90; i++)                                 // 1.5 s
            {
                ctl.Update(Dt); sur.Update(Dt);
                if (ctl.Output.Blinking && !pc) cb++;
                if (sur.Output.Blinking && !ps) sb++;
                pc = ctl.Output.Blinking; ps = sur.Output.Blinking;
            }
            controlBlinks += cb;
            Assert.Equal(0, sb);
        }
        Assert.True(controlBlinks > 3, "sanity: without surprise some seeds blink in that window");
    }

    [Fact]
    public void Sentence_end_triggers_a_soft_blink()
    {
        var e = new FaceEngine(null, 5);
        Run(e, 0.3);
        e.NotifySentenceEnd();
        float peak = 0; bool blinked = false;
        Run(e, 0.3, 1.0 / 240, _ => { peak = Math.Max(peak, e.Output[FaceExpression.Blink]); blinked |= e.Output.Blinking; });
        Assert.True(blinked);
        Assert.InRange(peak, 0.3, 0.7);                                  // soft, not a full blink
    }

    [Fact]
    public void Blink_uses_split_channels_only_when_the_model_has_no_combined_blink()
    {
        var caps = FaceModelCaps.FromNames(["blink_l", "blink_r", "a", "i", "u", "e", "o"], FaceGazeMode.Bone);
        var e = new FaceEngine(null, 5); e.BindModel(caps);
        Run(e, 0.3); e.NotifySentenceEnd();
        float l = 0;
        Run(e, 0.3, 1.0 / 240, _ => { l = Math.Max(l, e.Output[FaceExpression.BlinkLeft]); Assert.Equal(0f, e.Output[FaceExpression.Blink]); });
        Assert.True(l > 0.3);
    }

    // ------------------------------------------------------------ emotion mapping

    private static FaceOutput Settled(FaceEmotion emo, double intensity, FacePresence p = FacePresence.Idle, double seconds = 1.2, FaceModelCaps? caps = null)
    {
        var e = new FaceEngine(null, 2);
        if (caps is not null) e.BindModel(caps);
        e.SetPresence(p);
        e.SetEmotion(emo, intensity);
        Run(e, seconds);
        return e.Output;
    }

    [Theory]
    [InlineData(FaceEmotion.Concerned, FaceExpression.Sad, 0.35)]
    [InlineData(FaceEmotion.Apologetic, FaceExpression.Sad, 0.50)]
    [InlineData(FaceEmotion.Curious, FaceExpression.Surprised, 0.20)]
    [InlineData(FaceEmotion.Amused, FaceExpression.Happy, 0.45)]
    [InlineData(FaceEmotion.Serious, FaceExpression.Angry, 0.10)]
    [InlineData(FaceEmotion.Happy, FaceExpression.Happy, 0.60)]
    [InlineData(FaceEmotion.Surprised, FaceExpression.Surprised, 0.65)]
    public void Mapping_table_at_reference_intensity(FaceEmotion emo, FaceExpression channel, double expected)
    {
        var o = Settled(emo, FaceEngine.ReferenceIntensity);
        Assert.Equal(expected, o[channel], 2);
    }

    [Fact]
    public void Warm_is_small_happy_plus_relaxed_and_neutral_is_flat()
    {
        var w = Settled(FaceEmotion.Warm, 0.6);
        Assert.InRange(w[FaceExpression.Happy], 0.1, 0.3); Assert.InRange(w[FaceExpression.Relaxed], 0.1, 0.35);
        var n = Settled(FaceEmotion.Neutral, 0.6);
        foreach (var x in new[] { FaceExpression.Happy, FaceExpression.Sad, FaceExpression.Angry, FaceExpression.Surprised, FaceExpression.Relaxed })
            Assert.Equal(0f, n[x]);
    }

    [Fact]
    public void Concerned_looks_slightly_down_and_tilts_apologetic_lowers_the_head()
    {
        var idle = Settled(FaceEmotion.Neutral, 0.6);
        var con = Settled(FaceEmotion.Concerned, 0.6);
        Assert.True(con.LeftEyePitch < idle.LeftEyePitch - 3, $"{con.LeftEyePitch} vs {idle.LeftEyePitch}");
        Assert.True(Math.Abs(con.HeadRoll + con.NeckRoll - (idle.HeadRoll + idle.NeckRoll)) > 3);
        var ap = Settled(FaceEmotion.Apologetic, 0.6);
        Assert.True(ap.HeadPitch + ap.NeckPitch < idle.HeadPitch + idle.NeckPitch - 4, "head lowered");
    }

    [Fact]
    public void Thinking_gaze_is_up_and_to_the_viewers_left_in_expression_mode()
    {
        var o = Settled(FaceEmotion.Thinking, 0.6, FacePresence.Thinking, 1.5);
        Assert.True(o[FaceExpression.LookUp] > 0.3, "up");
        Assert.True(o[FaceExpression.LookLeft] > 0.4, "left");
        Assert.Equal(0f, o[FaceExpression.LookRight]);
        Assert.True(o.LeftEyePitch > 8 && o.LeftEyeYaw < -12);
    }

    [Fact]
    public void Emotion_never_exceeds_the_cap_for_any_emotion_and_intensity()
    {
        var presets = new[] { FaceExpression.Happy, FaceExpression.Sad, FaceExpression.Angry, FaceExpression.Surprised, FaceExpression.Relaxed };
        foreach (var emo in Enum.GetValues<FaceEmotion>())
        {
            foreach (var inten in new[] { 0.3, 0.6, 1.0, 5.0 })
            {
                var e = new FaceEngine(null, 4);
                e.SetEmotion(emo, inten);
                float max = 0;
                Run(e, 3, Dt, _ => { foreach (var x in presets) max = Math.Max(max, e.Output[x]); });
                Assert.True(max <= 0.85f + 1e-6, $"{emo} {inten}: {max}");
            }
        }
    }

    [Fact]
    public void Emotion_onset_is_120_to_200_ms_and_leads_the_first_word_by_150_ms()
    {
        var e = new FaceEngine(null, 2);
        e.SetEmotion(FaceEmotion.Concerned, 0.6);
        double t90 = -1; double v150 = 0;
        Run(e, 1.5, 1.0 / 240, t =>
        {
            var v = e.Output[FaceExpression.Sad];
            if (t90 < 0 && v >= 0.9 * 0.35) t90 = t;
            if (Math.Abs(t - 0.15) < 0.003) v150 = v;
        });
        Assert.InRange(t90, 0.10, 0.22);
        Assert.True(v150 >= 0.75 * 0.35, $"anticipation: at 150 ms the emotion is already {v150 / 0.35:P0}");
    }

    [Fact]
    public void Emotion_decays_in_300_to_500_ms_after_the_hold_and_does_not_pop()
    {
        var e = new FaceEngine(null, 2);
        e.SetEmotion(FaceEmotion.Concerned, 0.6);
        double peak = 0, tStart = -1, t10 = -1; float prev = 0; float maxStep = 0;
        Run(e, 6, 1.0 / 240, t =>
        {
            var v = e.Output[FaceExpression.Sad];
            peak = Math.Max(peak, v);
            if (tStart < 0 && t > 1 && v < peak * 0.999 && v < prev) tStart = t;   // first sample of the decay
            if (tStart > 0 && t10 < 0 && v <= 0.1 * peak) t10 = t;
            maxStep = Math.Max(maxStep, Math.Abs(v - prev)); prev = v;
        });
        Assert.True(tStart > 0 && t10 > 0);
        Assert.InRange(t10 - tStart, 0.28, 0.55);
        Assert.True(maxStep < 0.02f, $"largest per-sample step {maxStep}");
    }

    // ------------------------------------------------------------ lip-sync / closure priority

    [Theory]
    [InlineData(2, FaceExpression.Aa)] [InlineData(6, FaceExpression.Ih)] [InlineData(7, FaceExpression.Ou)] [InlineData(4, FaceExpression.Ee)] [InlineData(8, FaceExpression.Oh)]
    public void Vowel_visemes_drive_their_presets(int id, FaceExpression main)
    {
        var e = new FaceEngine(null, 1);
        e.SetPresence(FacePresence.Speaking);
        e.PushViseme(id, 0.4);
        Run(e, 0.25);
        Assert.True(e.Output[main] > 0.45f, $"viseme {id} -> {main} = {e.Output[main]}");
        Assert.Equal(LipSyncStatus.Visemes, e.Output.LipSync);
    }

    [Fact]
    public void Closure_viseme_21_wins_over_vowels_and_emotion_mouth_shapes()
    {
        var e = new FaceEngine(null, 1);
        e.SetEmotion(FaceEmotion.Happy, 1.0);
        e.SetPresence(FacePresence.Speaking);
        Run(e, 0.5);                                                     // emotion settled while speaking
        Assert.True(e.Output[FaceExpression.Happy] <= FaceEngine.SpeakingMouthEmotionCap + 0.01f, "emotion mouth part capped while speaking");
        e.PushViseme(2, 0.3); Run(e, 0.3, 1.0 / 120);
        Assert.True(Sum5(e.Output) > 0.7f);
        e.PushViseme(21, 0.10);
        Run(e, 0.04, 1.0 / 240);
        Assert.True(Sum5(e.Output) <= 0.04f, $"closure leaves mouth open: {Sum5(e.Output)}");
        Assert.True(e.Output[FaceExpression.Happy] <= FaceEngine.ClosureMouthEmotionCap + 0.01f);
        Assert.Equal(21, e.Output.CurrentViseme);
    }

    [Fact]
    public void A_35_ms_closure_still_closes_visibly()
    {
        var e = new FaceEngine(null, 1);
        e.SetPresence(FacePresence.Speaking);
        e.PushViseme(2, 0.3); Run(e, 0.3, 1.0 / 240);
        e.PushViseme(21, 0.035);
        float min = 9; Run(e, 0.035, 1.0 / 240, _ => min = Math.Min(min, Sum5(e.Output)));
        Assert.True(min < 0.1f, $"min mouth during a 35 ms closure {min}");
    }

    [Fact]
    public void Scheduled_visemes_respect_their_start_time_and_latency_compensation()
    {
        var a = new FaceEngine(null, 1); a.SetPresence(FacePresence.Speaking);
        a.ScheduleViseme(2, 1.0, 0.3);
        Run(a, 1.0 - 0.03, 1.0 / 240); Assert.True(Sum5(a.Output) < 0.05f);
        Run(a, 0.15, 1.0 / 240); Assert.True(Sum5(a.Output) > 0.3f);

        var b = new FaceEngine(null, 1); b.SetPresence(FacePresence.Speaking);
        b.LatencyCompensationMs = 45;
        b.ScheduleViseme(2, 1.0, 0.3);
        Run(b, 1.03, 1.0 / 240); Assert.True(Sum5(b.Output) < 0.05f, "+45 ms: mouth later");
        Run(b, 0.15, 1.0 / 240); Assert.True(Sum5(b.Output) > 0.3f);

        var c = new FaceEngine(null, 1); c.SetPresence(FacePresence.Speaking);
        c.LatencyCompensationMs = -100;
        c.ScheduleViseme(2, 1.0, 0.3);
        Run(c, 0.93, 1.0 / 240); Assert.True(Sum5(c.Output) > 0.1f, "-100 ms: mouth earlier");
    }

    [Fact]
    public void Latency_setting_is_clamped_and_defaults_to_zero()
    {
        var e = new FaceEngine(null, 1);
        Assert.Equal(0, e.LatencyCompensationMs);
        e.LatencyCompensationMs = 500; Assert.Equal(45, e.LatencyCompensationMs);
        e.LatencyCompensationMs = -500; Assert.Equal(-125, e.LatencyCompensationMs);
        e.LatencyCompensationMs = double.NaN; Assert.Equal(0, e.LatencyCompensationMs);
    }

    [Fact]
    public void Halt_closes_the_mouth_smoothly_and_purges_the_queue()
    {
        var e = new FaceEngine(null, 1);
        e.SetPresence(FacePresence.Speaking);
        for (int i = 0; i < 20; i++) e.ScheduleViseme(2, 0.5 + i * 0.1, 0.1);
        Run(e, 0.7); Assert.True(Sum5(e.Output) > 0.3f);
        e.HaltLipSync();
        float prev = Sum5(e.Output); bool monotone = true;
        Run(e, 0.4, 1.0 / 120, _ => { var s = Sum5(e.Output); if (s > prev + 1e-4f) monotone = false; prev = s; });
        Assert.True(monotone, "mouth closes without bouncing");
        Assert.True(prev < 0.02f);
        Run(e, 2); Assert.True(Sum5(e.Output) < 0.02f, "purged visemes never come back");
    }

    [Fact]
    public void Lip_sync_without_viseme_data_is_labelled_approximate_and_only_flaps_the_jaw()
    {
        var e = new FaceEngine(null, 1);
        e.SetPresence(FacePresence.Speaking);
        e.BeginUtterance(false);
        Run(e, 0.5, Dt, _ => e.SetEnvelope(0.8f));
        Assert.Equal(LipSyncStatus.ApproximateEnvelope, e.Output.LipSync);
        Assert.Equal("lip-sync: approximate (no viseme data)", e.Output.LipSyncLabel);
        Assert.True(e.Output[FaceExpression.Aa] > 0.3f);
        Assert.Equal(0f, e.Output[FaceExpression.Ou]); Assert.Equal(0f, e.Output[FaceExpression.Ih]);
    }

    [Fact]
    public void Envelope_alone_without_a_begin_call_becomes_approximate_after_a_short_wait()
    {
        var e = new FaceEngine(null, 1);
        e.SetPresence(FacePresence.Speaking);                            // assumes visemes first
        Run(e, 0.2, Dt, _ => e.SetEnvelope(0.7f));
        Run(e, 0.4, Dt, _ => e.SetEnvelope(0.7f));
        Assert.Equal(LipSyncStatus.ApproximateEnvelope, e.Output.LipSync);
        e.PushViseme(2, 0.2);
        Run(e, 0.1, Dt, _ => e.SetEnvelope(0.7f));
        Assert.Equal(LipSyncStatus.Visemes, e.Output.LipSync);
        Assert.Equal("lip-sync: visemes", e.Output.LipSyncLabel);
    }

    [Fact]
    public void Viseme_table_is_complete_and_closure_is_all_zero()
    {
        for (int id = 0; id < FaceVisemes.Count; id++)
            for (int c = 0; c < 5; c++) Assert.InRange(FaceVisemes.Weight(id, c, 0.5f), 0f, 1f);
        for (int c = 0; c < 5; c++) Assert.Equal(0f, FaceVisemes.Weight(21, c, 0.5f));
        Assert.Equal(1f, FaceVisemes.Weight(2, 0, 0));
        Assert.Equal(1f, FaceVisemes.Weight(7, 2, 0));
        Assert.Equal(1f, FaceVisemes.Weight(8, 4, 0));
        Assert.Equal(0f, FaceVisemes.Weight(22, 0, 0)); Assert.Equal(0f, FaceVisemes.Weight(-1, 0, 0));
        Assert.True(FaceVisemes.Weight(9, 0, 0) > 0.9f && FaceVisemes.Weight(9, 0, 1) < 0.1f && FaceVisemes.Weight(9, 2, 1) > 0.7f);   // aw: aa then ou
        Assert.True(FaceVisemes.Weight(18, 0, 0) <= 0.15f, "f/v keeps the jaw nearly shut");
    }

    [Theory]
    [InlineData("v21", true, 21)] [InlineData("V0", true, 0)] [InlineData("7", true, 7)] [InlineData(" v5 ", true, 5)]
    [InlineData("envelope", false, -1)] [InlineData("v22", false, -1)] [InlineData("v-1", false, -1)] [InlineData("", false, -1)] [InlineData(null, false, -1)]
    public void Viseme_id_strings_from_the_sink_parse_strictly(string? s, bool ok, int id)
    {
        Assert.Equal(ok, FaceVisemes.TryParseId(s, out var got));
        if (ok) Assert.Equal(id, got);
    }

    // ------------------------------------------------------------ never frozen, listening, hitches, allocations

    [Theory]
    [InlineData(FacePresence.Idle)] [InlineData(FacePresence.Listening)] [InlineData(FacePresence.Thinking)] [InlineData(FacePresence.Speaking)]
    public void The_face_is_never_frozen(FacePresence p)
    {
        var e = new FaceEngine(null, 9);
        e.SetPresence(p); e.SetEmotion(FaceEmotion.Serious, 0.6);
        Run(e, 2);
        for (int w = 0; w < 6; w++)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            Run(e, 1, Dt, _ =>
            {
                var v = e.Output.HeadYaw + e.Output.HeadRoll + e.Output.HeadPitch + e.Output.LeftEyeYaw + e.Output.ChestPitch;
                lo = Math.Min(lo, v); hi = Math.Max(hi, v);
            });
            Assert.True(hi - lo > 0.05f, $"window {w}: motion range {hi - lo}");
        }
    }

    [Fact]
    public void Listening_tilts_raises_the_brow_a_little_and_nods_at_the_phrase_end()
    {
        var idle = new FaceEngine(null, 6); var lis = new FaceEngine(null, 6);
        lis.SetPresence(FacePresence.Listening);
        Run(idle, 2); Run(lis, 2);
        Assert.InRange(lis.Output[FaceExpression.Surprised], 0.07f, 0.09f);
        Assert.Equal(0f, idle.Output[FaceExpression.Surprised]);
        float dRoll = Math.Abs((lis.Output.HeadRoll + lis.Output.NeckRoll) - (idle.Output.HeadRoll + idle.Output.NeckRoll));
        Assert.InRange(dRoll, 2.8f, 4.2f);
        lis.NotifyUserPhraseEnd();
        float minDelta = 0;
        for (int i = 0; i < 30; i++)
        {
            lis.Update(Dt); idle.Update(Dt);
            minDelta = Math.Min(minDelta, (lis.Output.HeadPitch + lis.Output.NeckPitch) - (idle.Output.HeadPitch + idle.Output.NeckPitch));
        }
        Assert.True(minDelta < -3.0f, $"nod depth {minDelta}");
    }

    [Fact]
    public void Nod_request_is_ignored_when_not_listening()
    {
        var a = new FaceEngine(null, 6); var b = new FaceEngine(null, 6);
        Run(a, 1); Run(b, 1);
        a.NotifyUserPhraseEnd();
        Run(a, 0.5); Run(b, 0.5);
        Assert.Equal(b.Output.HeadPitch, a.Output.HeadPitch);
    }

    [Fact]
    public void A_one_second_frame_hitch_gives_finite_stable_output()
    {
        var e = new FaceEngine(null, 3);
        e.SetPresence(FacePresence.Speaking); e.SetEmotion(FaceEmotion.Happy, 0.8);
        Run(e, 1);
        e.Update(1.0);
        e.Update(30.0);
        e.Update(double.NaN); e.Update(-5);
        Run(e, 1);
        foreach (var w in e.Output.Weights) Assert.True(float.IsFinite(w) && w >= 0 && w <= 1f);
        Assert.True(float.IsFinite(e.Output.HeadPitch) && Math.Abs(e.Output.HeadPitch) < 30);
    }

    [Fact]
    public void Stopped_presence_is_still_with_a_closed_mouth()
    {
        var e = new FaceEngine(null, 3);
        e.SetPresence(FacePresence.Speaking); e.PushViseme(2, 1.0); Run(e, 0.3);
        e.SetPresence(FacePresence.Stopped);
        Run(e, 3);
        Assert.True(Sum5(e.Output) < 0.02f);
        Assert.True(Math.Abs(e.Output.HeadYaw) < 0.3f && Math.Abs(e.Output.LeftEyeYaw) < 0.3f);
        Assert.False(e.Output.Blinking);
    }

    [Fact]
    public void Update_allocates_nothing_over_600_frames_while_speaking_with_visemes_and_emotion_changes()
    {
        var e = new FaceEngine(null, 12);
        e.BindModel(FaceModelCaps.All());
        e.SetPresence(FacePresence.Speaking);
        var ids = new[] { 2, 7, 21, 4, 6, 8, 21, 1 };
        for (int i = 0; i < 300; i++) e.Update(Dt);                      // warm up (JIT, statics)
        // A steady-state allocation shows up in EVERY window; a one-off (tiered-JIT promotion, runtime housekeeping on this thread) shows
        // in some. Take the minimum over several 600-frame windows.
        long best = long.MaxValue;
        for (int attempt = 0; attempt < 5; attempt++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 600; i++)
            {
                if (i % 5 == 0) e.PushViseme(ids[(i / 5) % ids.Length], 0.08);
                if (i % 120 == 0) e.SetEmotion((FaceEmotion)((i / 120) % 10), 0.6);
                if (i % 200 == 0) e.NotifySentenceEnd();
                e.SetEnvelope(0.5f);
                e.Update(Dt);
            }
            best = Math.Min(best, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        long before2 = 0, after = best;
        Assert.True(after - before2 <= 256, $"allocated at least {after} bytes over 600 frames (best of 5 windows)");
    }
}
