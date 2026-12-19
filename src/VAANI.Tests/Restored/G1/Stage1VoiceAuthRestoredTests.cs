// Restored from src/VAANI.Tests/Stage1VoiceAuthTests.cs. Cases 1-3 keep names and assertions unchanged (VoiceIdentityStore now VAANI.App.Interact).
// PythonSidecar_VoiceprintExtractAndVerify_... -> OBSOLETE as sidecar HTTP; re-expressed as NativeVoiceprint_ExtractAndVerify_... (+1 added clear/restart test).
using System.Text;
using System.Text.Json;
using VAANI.Core.Models;
using VAANI.App.Interact;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Voice;
using Microsoft.Data.Sqlite;
using Xunit;

namespace VAANI.Tests.Restored.G1;

public sealed class Stage1VoiceAuthRestoredTests
{
    /// <summary>
    /// Synthesizes a realistic harmonic vocal signal with fundamental pitch F0, formant harmonics,
    /// high-frequency breath brilliance, and natural speech amplitude modulation.
    /// </summary>
    private static float[] SynthesizeSpeakerVoice(double f0Hz, double formant2Hz, double formant3Hz, double phaseShift = 0.0, int sampleRate = 16000, double seconds = 0.6)
    {
        int n = (int)(sampleRate * seconds);
        var pcm = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sampleRate;
            // Natural syllable-like envelope modulation (4.5 Hz)
            double env = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 4.5 * t + phaseShift);
            double sig =
                0.45 * Math.Sin(2.0 * Math.PI * f0Hz * t + phaseShift) +
                0.30 * Math.Sin(2.0 * Math.PI * (f0Hz * 2.0) * t + phaseShift * 1.3) +
                0.28 * Math.Sin(2.0 * Math.PI * formant2Hz * t + phaseShift * 0.7) +
                0.20 * Math.Sin(2.0 * Math.PI * formant3Hz * t + phaseShift * 1.7) +
                0.14 * Math.Sin(2.0 * Math.PI * 4600.0 * t + phaseShift * 0.5);
            pcm[i] = (float)(env * sig * 0.35);
        }
        return pcm;
    }

    private static float[] SynthesizeWhiteNoise(int sampleRate = 16000, double seconds = 0.6)
    {
        var rng = new Random(42);
        int n = (int)(sampleRate * seconds);
        var pcm = new float[n];
        for (int i = 0; i < n; i++)
        {
            pcm[i] = (float)((rng.NextDouble() * 2.0 - 1.0) * 0.25);
        }
        return pcm;
    }

    private static float[] SynthesizeBandLimitedFlatPlayback(double f0Hz, double formant2Hz, int sampleRate = 16000, double seconds = 0.6)
    {
        int n = (int)(sampleRate * seconds);
        var pcm = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sampleRate;
            // Flat envelope (no natural speech modulation) + zero high-frequency energy (>3800Hz cut off)
            double sig =
                0.60 * Math.Sin(2.0 * Math.PI * f0Hz * t) +
                0.40 * Math.Sin(2.0 * Math.PI * formant2Hz * t);
            pcm[i] = (float)(sig * 0.30);
        }
        return pcm;
    }

    [Fact]
    public void SpeakerVerification_TestsAuthorizedUnauthorizedNoiseAndRecordedPlayback()
    {
        var verifier = new SpeakerVerificationService();

        var enrollSample1 = SynthesizeSpeakerVoice(135, 850, 2500, phaseShift: 0.0);
        var enrollSample2 = SynthesizeSpeakerVoice(138, 860, 2520, phaseShift: 0.4);
        var profile = verifier.EnrollFromSamples("owner", "Rohan", [enrollSample1, enrollSample2]);

        Assert.True(verifier.IsEnrolled);
        Assert.Equal("Rohan", profile.DisplayName);

        // 1. Authorized speaker (fresh utterance with slight natural variation)
        var authorizedLive = SynthesizeSpeakerVoice(136, 855, 2510, phaseShift: 1.9);
        var authRes = verifier.Verify(authorizedLive);
        Assert.True(authRes.IsAuthorized, authRes.Reason);
        Assert.Equal("Authorized", authRes.Classification);
        Assert.True(authRes.SimilarityScore >= authRes.Threshold);

        // 2. Unauthorized speaker (different pitch & formant profile)
        var unauthorizedVoice = SynthesizeSpeakerVoice(250, 1500, 3100, phaseShift: 0.8);
        var unauthRes = verifier.Verify(unauthorizedVoice);
        Assert.False(unauthRes.IsAuthorized);
        Assert.Equal("UnauthorizedSpeaker", unauthRes.Classification);

        // 3. Background noise (broadband white noise)
        var noise = SynthesizeWhiteNoise();
        var noiseRes = verifier.Verify(noise);
        Assert.False(noiseRes.IsAuthorized);
        Assert.Equal("BackgroundNoise", noiseRes.Classification);

        // 4a. Recorded voice playback — exact replay of enrolled audio
        var replayRes = verifier.Verify(enrollSample1);
        Assert.False(replayRes.IsAuthorized);
        Assert.Equal("PlaybackSuspected", replayRes.Classification);

        // 4b. Recorded voice playback — band-limited flat-envelope speaker playback
        var flatPlayback = SynthesizeBandLimitedFlatPlayback(135, 850);
        var playbackRes = verifier.Verify(flatPlayback);
        Assert.False(playbackRes.IsAuthorized);
        Assert.Equal("PlaybackSuspected", playbackRes.Classification);
    }

    [Fact]
    public async Task VoiceLoopController_EnforcesDualGateAuthorizedOnlyBargeInAndStandbyTimeout()
    {
        var verifier = new SpeakerVerificationService();
        var ownerEnroll = SynthesizeSpeakerVoice(135, 850, 2500, phaseShift: 0.0);
        verifier.EnrollFromSamples("owner", "Owner", [ownerEnroll]);

        var loop = new VoiceLoopController(verifier) { ConversationTimeoutSeconds = 15 };
        var t0 = DateTimeOffset.UtcNow;

        // Unauthorized speaker saying wake word -> REJECTED
        var intruder = SynthesizeSpeakerVoice(260, 1500, 3100, phaseShift: 1.1);
        var intruderGate = loop.EvaluateVoiceInput("Hey VAANI open settings", intruder, nowUtc: t0);
        Assert.False(intruderGate.Accepted);
        Assert.Equal(VoiceLoopState.Standby, loop.State);

        // Authorized speaker WITHOUT wake word in Standby -> stays in Standby
        var ownerNoWake = SynthesizeSpeakerVoice(136, 855, 2510, phaseShift: 1.5);
        var noWakeGate = loop.EvaluateVoiceInput("aaj ka status batao", ownerNoWake, nowUtc: t0);
        Assert.False(noWakeGate.Accepted);
        Assert.False(noWakeGate.WakeWordMatched);

        // Authorized speaker WITH Hindi/English wake word -> ACCEPTED & switches to Listening
        var ownerWake = SynthesizeSpeakerVoice(137, 852, 2495, phaseShift: 2.3);
        var wakeGate = loop.EvaluateVoiceInput("हे वाणी आज का प्लान बताओ", ownerWake, nowUtc: t0);
        Assert.True(wakeGate.Accepted, wakeGate.Reason);
        Assert.True(wakeGate.WakeWordMatched);
        Assert.Equal(LanguageCode.Hinglish, wakeGate.ResolvedLanguage);   // owner 2026-12-13: the setting (default Hinglish), never detected from the Hindi words (was: Hindi)
        Assert.Equal(VoiceLoopState.Listening, loop.State);

        // Unauthorized speaker attempting barge-in -> IGNORED
        loop.SetState(VoiceLoopState.Speaking);
        var (intruderBarge, _) = await loop.TryAuthorizedBargeInAsync(intruder);
        Assert.False(intruderBarge);
        Assert.Equal(VoiceLoopState.Speaking, loop.State);

        // Authorized speaker attempting barge-in -> INTERRUPTED immediately
        var ownerBarge = SynthesizeSpeakerVoice(134, 848, 2505, phaseShift: 3.1);
        var (authBarge, _) = await loop.TryAuthorizedBargeInAsync(ownerBarge);
        Assert.True(authBarge);
        Assert.Equal(VoiceLoopState.Interrupted, loop.State);

        // Standby conversation timeout auto-returns to Standby after 15s of inactivity
        loop.TouchConversationActivity(t0);
        Assert.False(loop.CheckAndApplyStandbyTimeout(t0.AddSeconds(10)));
        Assert.True(loop.CheckAndApplyStandbyTimeout(t0.AddSeconds(16)));
        Assert.Equal(VoiceLoopState.Standby, loop.State);
    }

    [Fact]
    public async Task VoiceIdentityStore_PersistsDpapiVoiceprintAndEnforcesLevel4SecondaryPin()
    {
        var dbPath = Path.Combine(Path.GetTempPath(), $"vaani-s1-{Guid.NewGuid():N}.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var settings = new SettingsRepository(db);
            var dpapi = new WindowsDpapiSecretStore();
            var verifier1 = new SpeakerVerificationService();
            var secAuth1 = new SecondaryAuthService();
            var loop1 = new VoiceLoopController(verifier1);
            var store1 = new VoiceIdentityStore(settings, dpapi, verifier1, secAuth1, loop1);

            var sample = SynthesizeSpeakerVoice(140, 860, 2500, phaseShift: 0.2);
            // Native store validates >= 1 s total speech (VoiceIdentityStore.MinimumEnrollmentSeconds); legacy passed one 0.6 s clip, so a second clip of the same voice is supplied.
            await store1.EnrollAndPersistAsync("Test Owner", [sample, SynthesizeSpeakerVoice(141, 862, 2505, phaseShift: 0.9)]);
            await store1.SetSecondaryPinAsync("4829");

            // Simulate app restart with fresh service instances loading from DPAPI-encrypted SQLite
            var verifier2 = new SpeakerVerificationService();
            var secAuth2 = new SecondaryAuthService();
            var loop2 = new VoiceLoopController(verifier2);
            var store2 = new VoiceIdentityStore(settings, dpapi, verifier2, secAuth2, loop2);
            await store2.InitializeAsync();

            Assert.True(verifier2.IsEnrolled);
            Assert.Equal("Test Owner", verifier2.GetEnrolledProfile()!.DisplayName);
            Assert.True(secAuth2.IsPinConfigured);

            var perms = new PermissionManager(new NonDestructiveGuard(), secAuth2);
            // Level 4 with explicit confirmation but missing/wrong PIN -> BLOCKED
            var wrongPin = perms.Authorize("user", "Export sensitive credentials", PermissionTier.Level4Sensitive, explicitUserConfirmed: true, isVoiceInput: false, asrConfidence: null, secondaryPin: "0000");
            Assert.False(wrongPin.Allowed);

            // Level 4 with explicit confirmation AND valid PIN -> ALLOWED
            var rightPin = perms.Authorize("user", "Export sensitive credentials", PermissionTier.Level4Sensitive, explicitUserConfirmed: true, isVoiceInput: false, asrConfidence: null, secondaryPin: "4829");
            Assert.True(rightPin.Allowed);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }

    // Original PythonSidecar_VoiceprintExtractAndVerify_DistinguishesAuthorizedVsUnauthorized: the sidecar HTTP route is OBSOLETE
    // (no Python, no loopback, no bearer token). Same intent (extract voiceprint embedding, authorised verifies, intruder rejected,
    // same 0.25 s clips) re-expressed against the native SpeakerVerificationService.
    [Fact]
    public void NativeVoiceprint_ExtractAndVerify_DistinguishesAuthorizedVsUnauthorized()
    {
        var verifier = new SpeakerVerificationService();
        var ownerEnroll = SynthesizeSpeakerVoice(135, 850, 2500, phaseShift: 0.0, seconds: 0.25);
        var ownerTest = SynthesizeSpeakerVoice(136, 855, 2510, phaseShift: 1.5, seconds: 0.25);
        var intruder = SynthesizeSpeakerVoice(255, 1500, 3100, phaseShift: 0.8, seconds: 0.25);

        var profile = verifier.EnrollFromSamples("owner", "Owner", [ownerEnroll]);
        Assert.NotEmpty(profile.Embedding);   // legacy sidecar asserted a fixed 16-dim vector; native engine uses its own (20-dim) embedding
        Assert.All(profile.Embedding, v => Assert.True(double.IsFinite(v)));

        Assert.True(verifier.Verify(ownerTest).IsAuthorized);
        Assert.False(verifier.Verify(intruder).IsAuthorized);
    }

    [Fact]
    public async Task VoiceIdentityStore_ClearedVoiceprintAndPin_DoNotReloadAfterRestart()
    {
        // Added honest counterpart: persistence round trip must also honour clear (no ghost enrolment after restart).
        var dbPath = Path.Combine(Path.GetTempPath(), $"vaani-s1c-{Guid.NewGuid():N}.db");
        try
        {
            var db = new VaaniDatabase(dbPath);
            await db.InitializeAsync();
            var settings = new SettingsRepository(db);
            var dpapi = new WindowsDpapiSecretStore();
            var v1 = new SpeakerVerificationService();
            var s1 = new SecondaryAuthService();
            var store1 = new VoiceIdentityStore(settings, dpapi, v1, s1, new VoiceLoopController(v1));
            await store1.EnrollAndPersistAsync("Owner", [SynthesizeSpeakerVoice(140, 860, 2500, 0.2), SynthesizeSpeakerVoice(141, 862, 2505, 0.9)]);
            await store1.SetSecondaryPinAsync("4829");
            await store1.ClearVoiceprintAsync();
            await store1.ClearSecondaryPinAsync();

            var v2 = new SpeakerVerificationService();
            var s2 = new SecondaryAuthService();
            var store2 = new VoiceIdentityStore(settings, dpapi, v2, s2, new VoiceLoopController(v2));
            var report = await store2.InitializeAsync();
            Assert.False(v2.IsEnrolled);
            Assert.False(s2.IsPinConfigured);
            Assert.False(report.VoiceprintCorrupt);
            Assert.False(report.PinCorrupt);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (File.Exists(dbPath)) File.Delete(dbPath); } catch { }
        }
    }
}
