using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Voice;
using Xunit;

namespace VAANI.Tests.AppInteract;

internal static class A3aAudio
{
    public static float[] Voice(double f0, double f2, double f3, double phase = 0.0, double seconds = 0.6, int sr = 16000)
    {
        int n = (int)(sr * seconds);
        var pcm = new float[n];
        for (int i = 0; i < n; i++)
        {
            double t = (double)i / sr;
            double env = 0.55 + 0.45 * Math.Sin(2.0 * Math.PI * 4.5 * t + phase);
            double sig = 0.45 * Math.Sin(2.0 * Math.PI * f0 * t + phase)
                + 0.30 * Math.Sin(2.0 * Math.PI * f0 * 2.0 * t + phase * 1.3)
                + 0.28 * Math.Sin(2.0 * Math.PI * f2 * t + phase * 0.7)
                + 0.20 * Math.Sin(2.0 * Math.PI * f3 * t + phase * 1.7)
                + 0.14 * Math.Sin(2.0 * Math.PI * 4600.0 * t + phase * 0.5);
            pcm[i] = (float)(env * sig * 0.35);
        }
        return pcm;
    }

    public static float[] Owner(double phase = 0.0, double seconds = 0.6) => Voice(135, 850, 2500, phase, seconds);
    public static float[] Stranger(double phase = 0.8) => Voice(250, 1500, 3100, phase);
}

internal sealed class A3aFakeOutput : IVoiceOutput
{
    public List<string> Spoken { get; } = new();
    public List<VoiceSpeakOptions> Options { get; } = new();
    public int StopCount;
    public int BlockOnClauseIndex = -1;
    public bool FailOnSecond;
    public readonly TaskCompletionSource Blocked = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
    {
        int idx = Spoken.Count;
        Spoken.Add(text);
        Options.Add(options);
        if (idx == BlockOnClauseIndex)
        {
            Blocked.TrySetResult();
            await Task.Delay(Timeout.Infinite, ct);
        }
        return !(FailOnSecond && idx == 1);
    }

    public void Stop() => Interlocked.Increment(ref StopCount);
}

internal sealed class A3aFakeMic : IMicrophoneInput
{
    public bool IsRecording { get; private set; }
    public bool CanStart = true;
    public VoiceTranscription Next = new(true, "hello", 0.9, "fake-stt", null);
    public string? LastLang;
    public (bool Started, string Detail) StartRecording()
    {
        if (!CanStart) return (false, "No microphone device.");
        IsRecording = true;
        return (true, "ok");
    }
    public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default)
    {
        IsRecording = false; LastLang = languageTag; return Task.FromResult(Next);
    }
    public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default)
    {
        LastLang = languageTag; return Task.FromResult(Next);
    }
}

public sealed class A3aVoiceTests
{
    // ---- language detection + clause splitting (en / hi / hinglish) ----

    [Theory]
    [InlineData("What is the weather today", LanguageCode.English)]
    [InlineData("आज मौसम कैसा है", LanguageCode.Hindi)]
    [InlineData("bhai mera kaam kya hai", LanguageCode.Hinglish)]
    [InlineData("Open the file report.pdf please", LanguageCode.English)] // negative: no Hinglish markers
    public void DetectLanguage_EnglishHindiHinglish(string text, LanguageCode expected)
        => Assert.Equal(expected, VoiceService.DetectLanguage(text));

    [Fact]
    public void LanguageTag_HindiAndHinglishUseHindiVoice()
    {
        Assert.Equal("hi-IN", VoiceService.LanguageTag(LanguageCode.Hindi));
        Assert.Equal("hi-IN", VoiceService.LanguageTag(LanguageCode.Hinglish));
        Assert.Equal("en-IN", VoiceService.LanguageTag(LanguageCode.English));
    }

    [Fact]
    public void SplitClauses_English()
    {
        var c = VoiceService.SplitClauses("Hello there! How are you doing today? I am fine.");
        Assert.Equal(new[] { "Hello there!", "How are you doing today?", "I am fine." }, c);
    }

    [Fact]
    public void SplitClauses_HindiDanda()
    {
        var c = VoiceService.SplitClauses("नमस्ते। आप कैसे हैं? मैं ठीक हूँ।");
        Assert.Equal(new[] { "नमस्ते।", "आप कैसे हैं?", "मैं ठीक हूँ।" }, c);
    }

    [Fact]
    public void SplitClauses_HinglishAndTrailingRemainder()
    {
        var c = VoiceService.SplitClauses("Aap kaise ho? Main theek hoon bhai");
        Assert.Equal(new[] { "Aap kaise ho?", "Main theek hoon bhai" }, c);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   \n ")]
    public void SplitClauses_EmptyYieldsNothing(string? text) => Assert.Empty(VoiceService.SplitClauses(text));

    // ---- honest failure without an engine ----

    [Fact]
    public async Task Speak_WithoutEngine_ThrowsTypedException()
    {
        var svc = new VoiceService(new VoiceLoopController());
        var ex = await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => svc.SpeakAsync("Hello"));
        Assert.Equal(VoiceEngineKind.Output, ex.Engine);
        Assert.False(svc.HasOutputEngine);
    }

    [Fact]
    public async Task Listen_WithoutEngine_ThrowsTypedException()
    {
        var svc = new VoiceService(new VoiceLoopController());
        Assert.Equal(VoiceEngineKind.Microphone, Assert.Throws<VoiceEngineUnavailableException>(() => svc.StartListening()).Engine);
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => svc.ListenAsync());
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => svc.StopListeningAsync());
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => svc.TranscribeWavAsync(new byte[] { 1 }));
    }

    [Fact]
    public async Task Identity_WithoutStore_ThrowsTypedException()
    {
        var svc = new VoiceService(new VoiceLoopController());
        var ex = await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => svc.EnrollAsync("x", [A3aAudio.Owner()]));
        Assert.Equal(VoiceEngineKind.SpeakerIdentity, ex.Engine);
        Assert.Throws<VoiceEngineUnavailableException>(() => svc.GetIdentityStatus());
    }

    [Fact]
    public void Stop_WithoutEngine_IsNoOp_AndInterruptStillWorks()
    {
        var loop = new VoiceLoopController();
        var svc = new VoiceService(loop);
        svc.Stop();
        string? halted = null;
        svc.LipSyncHaltRequested += r => halted = r;
        svc.InterruptAsync().GetAwaiter().GetResult();
        Assert.Equal(VoiceLoopState.Interrupted, loop.State);
        Assert.Equal("barge_in", halted);
    }

    // ---- speaking ----

    [Theory]
    [InlineData("Good morning! The meeting is at noon.", LanguageCode.English, 2)]
    [InlineData("सुप्रभात। बैठक दोपहर में है।", LanguageCode.Hindi, 2)]
    [InlineData("Namaste bhai! Aaj ka kaam batao.", LanguageCode.Hinglish, 2)]
    public async Task Speak_SplitsIntoClausesAndUsesTheGivenLanguage_NoLanguageMeansHinglish(string text, LanguageCode lang, int clauses)
    {
        // owner decision 2026-12-13: the spoken language is never detected from the text. Given = used; not given = Hinglish (the default).
        // Was: Speak_SplitsIntoClausesAndDetectsLanguage (the text's script picked the voice language).
        var output = new A3aFakeOutput();
        var loop = new VoiceLoopController();
        var svc = new VoiceService(loop, output: output);
        var r = await svc.SpeakAsync(text, new VoiceSpeakOptions(Language: lang));
        Assert.True(r.Succeeded);
        Assert.False(r.Interrupted);
        Assert.Equal(clauses, r.ClausesSpoken);
        Assert.Equal(lang, r.Language);
        Assert.Equal(clauses, output.Spoken.Count);
        Assert.All(output.Options, o => Assert.Equal(lang, o.Language));
        var d = await svc.SpeakAsync(text);
        Assert.Equal(LanguageCode.Hinglish, d.Language);
        Assert.Equal(1.02, output.Options[0].Rate);
        Assert.Equal(VoiceLoopState.Listening, loop.State);
    }

    [Fact]
    public async Task Speak_EmptyText_FailsHonestlyWithoutCallingEngine()
    {
        var output = new A3aFakeOutput();
        var r = await new VoiceService(new VoiceLoopController(), output: output).SpeakAsync("  ");
        Assert.False(r.Succeeded);
        Assert.NotNull(r.Error);
        Assert.Empty(output.Spoken);
    }

    [Fact]
    public async Task Speak_EngineFailure_IsReportedNotHidden()
    {
        var output = new A3aFakeOutput { FailOnSecond = true };
        var r = await new VoiceService(new VoiceLoopController(), output: output).SpeakAsync("One thing here. Two thing here. Three thing here.");
        Assert.False(r.Succeeded);
        Assert.Equal(1, r.ClausesSpoken);
        Assert.Contains("failure", r.Error);
    }

    // ---- interruption / barge-in ----

    [Fact]
    public async Task Interrupt_DuringSpeech_StopsRemainingClausesAndHaltsLipSync()
    {
        var output = new A3aFakeOutput { BlockOnClauseIndex = 1 };
        var loop = new VoiceLoopController();
        var svc = new VoiceService(loop, output: output);
        var halts = new List<string>();
        svc.LipSyncHaltRequested += halts.Add;

        var speak = svc.SpeakAsync("First clause is here. Second clause is here. Third clause is here.");
        await output.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(VoiceLoopState.Speaking, loop.State);

        await svc.InterruptAsync();
        var r = await speak.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(r.Interrupted);
        Assert.False(r.Succeeded);
        Assert.Equal(1, r.ClausesSpoken);
        Assert.Equal(2, output.Spoken.Count); // third clause never started
        Assert.Equal(VoiceLoopState.Interrupted, loop.State);
        Assert.True(output.StopCount >= 1);
        Assert.Equal(new[] { "barge_in" }, halts);
    }

    [Fact]
    public async Task Stop_DuringSpeech_CancelsRemainingClauses()
    {
        var output = new A3aFakeOutput { BlockOnClauseIndex = 0 };
        var svc = new VoiceService(new VoiceLoopController(), output: output);
        var speak = svc.SpeakAsync("First clause is here. Second clause is here.");
        await output.Blocked.Task.WaitAsync(TimeSpan.FromSeconds(5));
        svc.Stop();
        var r = await speak.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(r.Interrupted);
        Assert.Single(output.Spoken);
        Assert.Equal(1, output.StopCount);
    }

    [Fact]
    public async Task BargeIn_OnlyAuthorizedSpeakerInterrupts()
    {
        var verifier = new SpeakerVerificationService();
        verifier.EnrollFromSamples("owner", "Owner", [A3aAudio.Owner(0.0), A3aAudio.Owner(0.4)]);
        var loop = new VoiceLoopController(verifier);
        var output = new A3aFakeOutput();
        var svc = new VoiceService(loop, output: output);
        int halts = 0;
        svc.LipSyncHaltRequested += _ => halts++;
        loop.SetState(VoiceLoopState.Speaking);

        var stranger = await svc.TryBargeInAsync(A3aAudio.Stranger());
        Assert.False(stranger.Interrupted);
        Assert.Equal("UnauthorizedSpeaker", stranger.Verification.Classification);
        Assert.Equal(VoiceLoopState.Speaking, loop.State);
        Assert.Equal(0, halts);
        Assert.Equal(0, output.StopCount);

        var owner = await svc.TryBargeInAsync(A3aAudio.Owner(1.9));
        Assert.True(owner.Interrupted);
        Assert.Equal(VoiceLoopState.Interrupted, loop.State);
        Assert.Equal(1, halts);
        Assert.Equal(1, output.StopCount);
    }

    [Fact]
    public async Task BargeIn_MicOff_IsRefused()
    {
        var loop = new VoiceLoopController();
        loop.SetState(VoiceLoopState.MicOff);
        var svc = new VoiceService(loop);
        var r = await svc.TryBargeInAsync(A3aAudio.Owner());
        Assert.False(r.Interrupted);
        Assert.Equal("MicOff", r.Verification.Classification);
    }

    // ---- wake word / dual gate (en / hi / hinglish) ----

    [Theory]
    [InlineData("Hey VAANI what is the time", true)]
    [InlineData("हे वाणी आज का मौसम बताओ", true)]
    [InlineData("hey vaani mera status batao", true)]
    [InlineData("what is the time", false)]
    [InlineData("आज का मौसम बताओ", false)]
    [InlineData("mera status batao bhai", false)]
    [InlineData("vaani is a character in the Mahabharata", false)] // negative: name alone is not the wake phrase
    public void EvaluateVoiceInput_InStandby_RequiresWakeWord(string transcript, bool accepted)
    {
        var svc = new VoiceService(new VoiceLoopController());
        var d = svc.EvaluateVoiceInput(transcript, A3aAudio.Owner());
        Assert.Equal(accepted, d.Accepted);
        Assert.Equal(accepted, d.WakeWordMatched);
    }

    [Fact]
    public void EvaluateVoiceInput_UnauthorizedSpeakerIgnoredEvenWithWakeWord()
    {
        var verifier = new SpeakerVerificationService();
        verifier.EnrollFromSamples("owner", "Owner", [A3aAudio.Owner()]);
        var svc = new VoiceService(new VoiceLoopController(verifier));
        var d = svc.EvaluateVoiceInput("hey vaani open mail", A3aAudio.Stranger());
        Assert.False(d.Accepted);
        Assert.True(d.WakeWordMatched);
        Assert.Equal("UnauthorizedSpeaker", d.SpeakerVerification.Classification);
    }

    [Fact]
    public void EvaluateVoiceInput_LanguageOverridePhrases()
    {
        var loop = new VoiceLoopController();
        var svc = new VoiceService(loop);
        var d = svc.EvaluateVoiceInput("hey vaani hinglish mein baat karo", A3aAudio.Owner());
        Assert.True(d.Accepted);
        Assert.Equal(LanguageCode.Hinglish, d.ResolvedLanguage);
        Assert.Equal(LanguageCode.Hinglish, loop.ActiveLanguage);
    }

    // ---- listening ----

    [Fact]
    public async Task Listen_RecordsForClampedWindowThenTranscribes()
    {
        var mic = new A3aFakeMic();
        TimeSpan? waited = null;
        var svc = new VoiceService(new VoiceLoopController(), microphone: mic, delay: (t, _) => { waited = t; return Task.CompletedTask; });
        var r = await svc.ListenAsync(maxSeconds: 1, languageTag: "hi-IN");
        Assert.True(r.Succeeded);
        Assert.Equal("hello", r.Transcript);
        Assert.Equal(TimeSpan.FromSeconds(4), waited); // clamped up to legacy minimum
        Assert.Equal("hi-IN", mic.LastLang);
    }

    [Fact]
    public async Task Listen_DeviceFailure_IsReportedWithReason()
    {
        var svc = new VoiceService(new VoiceLoopController(), microphone: new A3aFakeMic { CanStart = false });
        var r = await svc.ListenAsync();
        Assert.False(r.Succeeded);
        Assert.Equal("No microphone device.", r.Error);
    }

    [Fact]
    public async Task StopListening_WhenNotRecording_FailsHonestly()
    {
        var svc = new VoiceService(new VoiceLoopController(), microphone: new A3aFakeMic());
        var r = await svc.StopListeningAsync();
        Assert.False(r.Succeeded);
        Assert.NotNull(r.Error);
    }

    [Fact]
    public async Task TranscribeWav_EmptyBytes_FailsHonestly()
    {
        var svc = new VoiceService(new VoiceLoopController(), microphone: new A3aFakeMic());
        var r = await svc.TranscribeWavAsync(Array.Empty<byte>());
        Assert.False(r.Succeeded);
        Assert.Equal("Empty audio recording received.", r.Error);
        Assert.True((await svc.TranscribeWavAsync(new byte[] { 1, 2 })).Succeeded);
    }
}

public sealed class A3aVoiceIdentityTests : IDisposable
{
    private readonly string _dir;
    private readonly VaaniDatabase _db;

    public A3aVoiceIdentityTests()
    {
        _dir = Path.Combine(Path.GetTempPath(), "vaani-a3a-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_dir);
        _db = new VaaniDatabase(Path.Combine(_dir, "a3a.db"));
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(_dir, true); } catch { }
    }

    private (VoiceService Svc, VoiceIdentityStore Store, SpeakerVerificationService Verifier, VoiceLoopController Loop, SettingsRepository Settings, WindowsDpapiSecretStore Dpapi) Build(AuditLogService? audit = null)
    {
        var verifier = new SpeakerVerificationService();
        var loop = new VoiceLoopController(verifier);
        var settings = new SettingsRepository(_db);
        var dpapi = new WindowsDpapiSecretStore();
        var store = new VoiceIdentityStore(settings, dpapi, verifier, new SecondaryAuthService(), loop);
        return (new VoiceService(loop, store, audit: audit), store, verifier, loop, settings, dpapi);
    }

    [Fact]
    public async Task Enroll_ValidSamples_PersistsEncryptedAndReloads()
    {
        await _db.InitializeAsync();
        var audit = new AuditLogService(_db.ConnectionString);
        var a = Build(audit);
        var profile = await a.Svc.EnrollAsync("Alex", [A3aAudio.Owner(0.0), A3aAudio.Owner(0.4)]);
        Assert.Equal("Alex", profile.DisplayName);
        var status = a.Svc.GetIdentityStatus();
        Assert.True(status.IsEnrolled);
        Assert.Equal(2, status.SampleCount);

        var raw = (await a.Settings.GetAllAsync())[VoiceIdentityStore.VoiceprintSettingKey];
        Assert.DoesNotContain("Alex", raw); // encrypted at rest

        var b = Build();
        var report = await b.Store.InitializeAsync();
        Assert.False(report.VoiceprintCorrupt);
        Assert.True(b.Verifier.IsEnrolled);
        Assert.True(b.Verifier.Verify(A3aAudio.Owner(1.9)).IsAuthorized);

        var snap = await audit.GetSnapshotAsync();
        Assert.Contains(snap.Entries, e => e.Action == "voice.enroll" && e.Outcome == "Allowed");
    }

    [Fact]
    public async Task Enroll_TooFewSamples_IsRejectedAndNothingPersisted()
    {
        await _db.InitializeAsync();
        var a = Build();
        var ex = await Assert.ThrowsAsync<VoiceEnrollmentException>(() => a.Svc.EnrollAsync("X", [A3aAudio.Owner(0, 0.3)]));
        Assert.Equal(VoiceEnrollmentFailure.TooFewSamples, ex.Reason);
        Assert.False(a.Verifier.IsEnrolled);
        Assert.False((await a.Settings.GetAllAsync()).ContainsKey(VoiceIdentityStore.VoiceprintSettingKey));

        var none = await Assert.ThrowsAsync<VoiceEnrollmentException>(() => a.Svc.EnrollAsync("X", Array.Empty<float[]>()));
        Assert.Equal(VoiceEnrollmentFailure.TooFewSamples, none.Reason);
    }

    [Fact]
    public async Task Enroll_SilenceAndNoise_IsRejectedAsNoValidSpeech()
    {
        await _db.InitializeAsync();
        var a = Build();
        var ex = await Assert.ThrowsAsync<VoiceEnrollmentException>(() => a.Svc.EnrollAsync("X", [new float[32000]]));
        Assert.Equal(VoiceEnrollmentFailure.NoValidSpeech, ex.Reason);
        Assert.False(a.Verifier.IsEnrolled);
    }

    [Fact]
    public async Task Enroll_BadSampleRate_IsRejected()
    {
        await _db.InitializeAsync();
        var a = Build();
        var ex = await Assert.ThrowsAsync<VoiceEnrollmentException>(() => a.Svc.EnrollAsync("X", [A3aAudio.Owner(0, 2.0)], sampleRate: 100));
        Assert.Equal(VoiceEnrollmentFailure.InvalidSampleRate, ex.Reason);
    }

    [Fact]
    public async Task SpeakerMismatch_AfterEnrolment_IsRejectedAndOwnerAccepted()
    {
        await _db.InitializeAsync();
        var a = Build();
        await a.Svc.EnrollAsync("Owner", [A3aAudio.Owner(0.0), A3aAudio.Owner(0.4)]);
        var stranger = a.Verifier.Verify(A3aAudio.Stranger());
        Assert.False(stranger.IsAuthorized);
        Assert.Equal("UnauthorizedSpeaker", stranger.Classification);
        Assert.True(a.Verifier.Verify(A3aAudio.Owner(1.9)).IsAuthorized);
        // dual gate through the service: stranger with wake word is ignored
        Assert.False(a.Svc.EvaluateVoiceInput("हे वाणी ईमेल खोलो", A3aAudio.Stranger()).Accepted);
    }

    [Fact]
    public async Task ClearEnrollment_RemovesVoiceprint()
    {
        await _db.InitializeAsync();
        var a = Build();
        await a.Svc.EnrollAsync("Owner", [A3aAudio.Owner(0.0), A3aAudio.Owner(0.4)]);
        await a.Svc.ClearEnrollmentAsync();
        Assert.False(a.Svc.GetIdentityStatus().IsEnrolled);
        var b = Build();
        await b.Store.InitializeAsync();
        Assert.False(b.Verifier.IsEnrolled);
    }

    [Fact]
    public async Task CorruptVoiceprintBlob_IsReportedNotSwallowed()
    {
        await _db.InitializeAsync();
        var a = Build();
        await a.Settings.SetAsync(VoiceIdentityStore.VoiceprintSettingKey, "bm90LWEtZHBhcGktYmxvYg==");
        var report = await a.Store.InitializeAsync();
        Assert.True(report.VoiceprintCorrupt);
        Assert.False(a.Verifier.IsEnrolled);
    }

    [Fact]
    public async Task Pin_ShortRejected_ValidPersistsAndClears()
    {
        await _db.InitializeAsync();
        var a = Build();
        await Assert.ThrowsAsync<ArgumentException>(() => a.Svc.SetPinAsync("123"));
        Assert.False(a.Svc.GetIdentityStatus().SecondaryPinConfigured);
        await a.Svc.SetPinAsync("2468");
        Assert.True(a.Svc.GetIdentityStatus().SecondaryPinConfigured);
        await a.Svc.ClearPinAsync();
        Assert.False(a.Svc.GetIdentityStatus().SecondaryPinConfigured);
    }

    [Fact]
    public async Task Initialize_AppliesStoredThresholdAndTimeout()
    {
        await _db.InitializeAsync();
        var a = Build();
        await a.Settings.SetAsync(VoiceIdentityStore.SpeakerThresholdKey, "0.9");
        await a.Settings.SetAsync(VoiceIdentityStore.StandbyTimeoutKey, "45");
        await a.Store.InitializeAsync();
        Assert.Equal(0.9, a.Verifier.VerificationThreshold);
        Assert.Equal(45, a.Loop.ConversationTimeoutSeconds);
    }
}
