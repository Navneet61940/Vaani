// Restored from src/VAANI.Tests/LiveSystemEndToEndTests.cs (parked: used IpcDispatcher / INativeWindowController /
// WindowStateDto / SidecarProcessManager, all removed with the WebView layer).
// Re-expressed against the native services: VoiceService (+ scripted IVoiceOutput / IMicrophoneInput fakes) and the
// AutonomousDevEngine / FullStackWebSkillEngine libraries. No JSON envelope, no chat-keyword routing.
using System.Diagnostics;
using VAANI.Agents;
using VAANI.App.Interact;
using VAANI.Core.Models;
using VAANI.Core.Voe;
using VAANI.Security;
using VAANI.Storage;
using VAANI.Voice;
using Microsoft.Data.Sqlite;
using Xunit;
using Xunit.Abstractions;

namespace VAANI.Tests.Restored.G2;

public sealed class LiveSystemEndToEndRestoredTests
{
    private readonly ITestOutputHelper _output;

    public LiveSystemEndToEndRestoredTests(ITestOutputHelper output) => _output = output;

    // ---- scripted voice engines (the "model/mic" is a fake; the service logic under test is real) ----

    private sealed class ScriptedMic : IMicrophoneInput
    {
        public bool IsRecording => false;
        public string? LastLanguageTag;
        public string? LastEngine;
        public byte[]? LastWav;
        public string TranscriptToReturn = "Open settings and check status today";

        public (bool Started, string Detail) StartRecording() => (true, "scripted");

        public Task<VoiceTranscription> StopAndTranscribeAsync(string languageTag, string engine, CancellationToken ct = default)
            => Task.FromResult(new VoiceTranscription(false, string.Empty, 0.0, "scripted", "not recording"));

        public Task<VoiceTranscription> TranscribeWavAsync(byte[] wavBytes, string languageTag, string engine, CancellationToken ct = default)
        {
            LastWav = wavBytes;
            LastLanguageTag = languageTag;
            LastEngine = engine;
            return Task.FromResult(new VoiceTranscription(true, TranscriptToReturn, 0.91, "scripted-stt", null));
        }
    }

    private sealed class ScriptedOutput : IVoiceOutput
    {
        public List<string> Spoken { get; } = new();
        public List<VoiceSpeakOptions> Options { get; } = new();

        public Task<bool> SpeakAsync(string text, VoiceSpeakOptions options, CancellationToken ct = default)
        {
            Spoken.Add(text);
            Options.Add(options);
            return Task.FromResult(true);
        }

        public void Stop() { }
    }

    /// <summary>16-bit mono 16 kHz PCM WAV of a sine tone: a real, well-formed RIFF/WAVE payload (no SAPI needed).</summary>
    private static byte[] SyntheticWav(double seconds = 1.0, int sampleRate = 16000)
    {
        int samples = (int)(sampleRate * seconds);
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int dataBytes = samples * 2;
        w.Write("RIFF"u8.ToArray());
        w.Write(36 + dataBytes);
        w.Write("WAVE"u8.ToArray());
        w.Write("fmt "u8.ToArray());
        w.Write(16);
        w.Write((short)1);
        w.Write((short)1);
        w.Write(sampleRate);
        w.Write(sampleRate * 2);
        w.Write((short)2);
        w.Write((short)16);
        w.Write("data"u8.ToArray());
        w.Write(dataBytes);
        for (int i = 0; i < samples; i++)
            w.Write((short)(12000 * Math.Sin(2 * Math.PI * 220 * i / sampleRate)));
        w.Flush();
        return ms.ToArray();
    }

    // ---- 1a. original step 1: TTS -> WAV -> offline STT round trip, scripted engines ----

    [Fact]
    public async Task EndToEnd_VoiceTts_OfflineStt_ScriptedEngines_RoundTrip()
    {
        var wavBytes = SyntheticWav();
        Assert.True(wavBytes.Length > 10000, $"Expected synthesized WAV > 10KB, got {wavBytes.Length}");

        var mic = new ScriptedMic();
        var output = new ScriptedOutput();
        var voice = new VoiceService(new VoiceLoopController(), output: output, microphone: mic);

        // Offline STT path (original: sidecar.TranscribeWavAsync(wav, "en-US", "windows"))
        var stt = await voice.TranscribeWavAsync(wavBytes, "en-US", "windows");
        _output.WriteLine($"[STT] Succeeded={stt.Succeeded} | Engine={stt.Engine} | Transcript='{stt.Transcript}' | Error={stt.Error}");
        Assert.True(stt.Succeeded, $"Offline STT failed: {stt.Error}");
        Assert.False(string.IsNullOrWhiteSpace(stt.Transcript));
        Assert.Equal("en-US", mic.LastLanguageTag);
        Assert.Equal("windows", mic.LastEngine);
        Assert.Equal(wavBytes.Length, mic.LastWav!.Length);

        // Voice playback path (original: sidecar.SpeakWithWindowsSapiAsync("Vaani system test passed.", "auto", 1.1, 0.25))
        var tts = await voice.SpeakAsync("Vaani system test passed.", new VoiceSpeakOptions("auto", 1.1, 0.25));
        _output.WriteLine($"[TTS] Speak succeeded={tts.Succeeded}");
        Assert.True(tts.Succeeded, "Voice playback failed.");
        Assert.Contains("Vaani system test passed.", output.Spoken);
        Assert.Equal(1.1, output.Options[0].Rate);
        Assert.Equal(0.25, output.Options[0].Volume);
    }

    [Theory]
    [InlineData("Open settings and check status today")]                 // English
    [InlineData("सेटिंग्स खोलो और आज का स्टेटस जाँचो")]                    // Hindi (Devanagari)
    [InlineData("settings kholo aur aaj ka status check karo")]          // Hinglish
    public async Task VoiceTts_ReplyIsSpokenInTheSettingLanguage_NeverDetectedFromTheText_AllThreeLanguages(string text)
    {
        // owner decision 2026-12-13: no language auto-detect. Was: ..._ReplyIsSpokenInTheLanguageOfTheText_... (VoiceService.DetectLanguage picked it).
        // With no language given the reply is spoken in the default, Hinglish, whatever the script of the text.
        var output = new ScriptedOutput();
        var voice = new VoiceService(new VoiceLoopController(), output: output);
        var r = await voice.SpeakAsync(text);
        Assert.True(r.Succeeded);
        Assert.Equal(LanguageCode.Hinglish, r.Language);
        Assert.All(output.Options, o => Assert.Equal(r.Language, o.Language));
    }

    [Fact]
    public async Task VoiceTts_WithoutEngine_FailsHonestly_NotSilently()
    {
        var voice = new VoiceService(new VoiceLoopController());
        var ex = await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => voice.SpeakAsync("Vaani system test passed."));
        Assert.Equal(VoiceEngineKind.Output, ex.Engine);
        await Assert.ThrowsAsync<VoiceEngineUnavailableException>(() => voice.TranscribeWavAsync(SyntheticWav()));
    }

    // ---- 1b. original step 1, live intent: real Windows SAPI synthesis -> real STT ----

    [Fact(Skip = "LIVE: needs a native IMicrophoneInput (offline STT, e.g. Whisper.net) and IVoiceOutput (Windows SAPI/OneCore) implementation registered in the host, " +
                 "plus System.Speech on the machine. No native engine ships yet (VoiceInterfaces.cs); the legacy SidecarProcessManager was removed.")]
    [Trait("Category", "Live")]
    public async Task Live_EndToEnd_WindowsSapiTts_OfflineStt_RoundTrip()
    {
        var wavPath = Path.Combine(Path.GetTempPath(), $"vaani-e2e-speech-{Guid.NewGuid():N}.wav");
        try
        {
            var genPsi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            genPsi.ArgumentList.Add("-NoProfile");
            genPsi.ArgumentList.Add("-Command");
            genPsi.ArgumentList.Add(
                "Add-Type -AssemblyName System.Speech; " +
                "$s = New-Object System.Speech.Synthesis.SpeechSynthesizer; " +
                $"$s.SetOutputToWaveFile('{wavPath.Replace("'", "''")}'); " +
                "$s.Speak('Open settings and check status today'); " +
                "$s.SetOutputToNull(); $s.Dispose();");
            using (var p = Process.Start(genPsi)!)
            {
                await p.WaitForExitAsync();
                Assert.Equal(0, p.ExitCode);
            }

            var wavBytes = await File.ReadAllBytesAsync(wavPath);
            Assert.True(wavBytes.Length > 10000, $"Expected synthesized WAV > 10KB, got {wavBytes.Length}");

            // The host must register the real engines; with none registered the service fails honestly here.
            var voice = new VoiceService(new VoiceLoopController());
            Assert.True(voice.HasMicrophoneEngine && voice.HasOutputEngine, "No native voice engine is registered.");

            var stt = await voice.TranscribeWavAsync(wavBytes, "en-US", "windows");
            Assert.True(stt.Succeeded, $"Offline STT failed: {stt.Error}");
            Assert.False(string.IsNullOrWhiteSpace(stt.Transcript));

            var tts = await voice.SpeakAsync("Vaani system test passed.", new VoiceSpeakOptions("auto", 1.1, 0.25));
            Assert.True(tts.Succeeded, "Windows Native SAPI TTS failed.");
        }
        finally
        {
            try { if (File.Exists(wavPath)) File.Delete(wavPath); } catch { }
        }
    }

    // ---- 2. original step 2: rich 12-product e-commerce storefront generation + verification ----

    [Fact]
    public async Task EndToEnd_RichEcommerceStorefront_GeneratedAndVerified()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"vaani-e2e-store-{Guid.NewGuid():N}");
        var tmpDb = Path.Combine(Path.GetTempPath(), $"vaani-e2e-{Guid.NewGuid():N}.db");
        try
        {
            var db = new VaaniDatabase(tmpDb);
            await db.InitializeAsync();
            var audit = new AuditLogService(db.ConnectionString);
            var perms = new PermissionManager(new NonDestructiveGuard());
            perms.ConfigureLevel3Permission("*"); // user-configured Level 3 permission (precondition; legacy tests ran before this gate existed)
            var coding = new CodingAssistantService(perms, new VoeVerifier(), audit);
            var devEngine = new AutonomousDevEngine(coding, perms, audit);

            var scaffold = await devEngine.ScaffoldWebAppAsync(
                tmpDir, "ecommerce", "ACME LUXE — Modern Store",
                liveProductsJson: null, explicitUserApproved: true);

            _output.WriteLine($"[ECOMMERCE] Succeeded={scaffold.Succeeded} | Files={scaffold.VerifiedFiles.Count} | JsValid={scaffold.JsSyntaxValid}");
            Assert.True(scaffold.Succeeded, scaffold.Detail);
            Assert.True(scaffold.JsSyntaxValid, "Generated app.js failed syntax validation!");

            var html = await File.ReadAllTextAsync(Path.Combine(tmpDir, "index.html"));
            var dataJs = await File.ReadAllTextAsync(Path.Combine(tmpDir, "products-data.js"));
            Assert.Contains("nav-links", html);
            Assert.Contains("hero-pill", html);
            Assert.Contains("VAANI10", html);
            Assert.Contains("wishlistNavBtn", html);
            Assert.Contains("ordersNavBtn", html);
            Assert.Contains("AirPure Smart HEPA Purifier", dataJs); // 12th product verified!
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            try { if (File.Exists(tmpDb)) File.Delete(tmpDb); } catch { }
        }
    }

    [Fact]
    public async Task EcommerceScaffold_WithoutLevel4Approval_WritesNothing()
    {
        // Negative twin of the original: the scaffolder must not write files without explicit approval.
        var tmpDir = Path.Combine(Path.GetTempPath(), $"vaani-e2e-noappr-{Guid.NewGuid():N}");
        var tmpDb = Path.Combine(Path.GetTempPath(), $"vaani-e2e-noappr-{Guid.NewGuid():N}.db");
        try
        {
            var db = new VaaniDatabase(tmpDb);
            await db.InitializeAsync();
            var audit = new AuditLogService(db.ConnectionString);
            var perms = new PermissionManager(new NonDestructiveGuard());
            var devEngine = new AutonomousDevEngine(new CodingAssistantService(perms, new VoeVerifier(), audit), perms, audit);

            var r = await devEngine.ScaffoldWebAppAsync(tmpDir, "ecommerce", "x", null, explicitUserApproved: false);
            Assert.False(r.Succeeded);
            Assert.Empty(r.VerifiedFiles);
            Assert.False(Directory.Exists(tmpDir) && Directory.GetFiles(tmpDir).Length > 0);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
            try { if (File.Exists(tmpDb)) File.Delete(tmpDb); } catch { }
        }
    }

    // ---- 3. original test 2: UI chat -> software development (ecommerce, iterative upgrade, Next.js, Flutter) ----
    // The chat.send envelope, the assistant chat.message extraction and the Contains("ecommerce"/"flutter"...)
    // intent routing of IpcDispatcher are OBSOLETE (JSON plumbing + keyword routing are banned natively).
    // What is kept: each of the four user requests runs the SAME engines the dispatcher called, with the same
    // on-disk assertions.

    [Fact]
    public async Task SoftwareDevelopment_CreatesEcommerceNextJsAndFlutterAppsWithoutModel()
    {
        var root = Path.Combine(Path.GetTempPath(), $"vaani-ui-dev-{Guid.NewGuid():N}");
        var tmpDb = Path.Combine(root, "vaani.db");
        Directory.CreateDirectory(root);

        try
        {
            var db = new VaaniDatabase(tmpDb);
            await db.InitializeAsync();
            var perms = new PermissionManager(new NonDestructiveGuard());
            perms.ConfigureLevel3Permission("*"); // user-configured Level 3 permission (precondition; legacy tests ran before this gate existed)
            var audit = new AuditLogService(db.ConnectionString);
            var coding = new CodingAssistantService(perms, new VoeVerifier(), audit);
            var devEngine = new AutonomousDevEngine(coding, perms, audit);
            var webSkills = new FullStackWebSkillEngine(devEngine, audit);

            // 1. Ecommerce HTML/CSS/JS
            var ecomDir = Path.Combine(root, "ecom-store");
            var ecom = await devEngine.ScaffoldWebAppAsync(ecomDir, "ecommerce", "ACME LUXE — Modern Store", null, explicitUserApproved: true);
            _output.WriteLine("=== DEV 1 (ECOMMERCE) ===\n" + ecom.Detail);
            Assert.True(ecom.Succeeded, ecom.Detail);
            Assert.Equal("ECOMMERCE", ecom.AppType.ToUpperInvariant());
            Assert.True(File.Exists(Path.Combine(ecomDir, "index.html")));
            Assert.True(File.Exists(Path.Combine(ecomDir, "styles.css")));
            Assert.True(File.Exists(Path.Combine(ecomDir, "products-data.js")));
            Assert.True(File.Exists(Path.Combine(ecomDir, "app.js")));

            // 2. Iterative upgrade of the SAME folder (original: reply must name ecomDir without the path being repeated).
            // Native: the follow-up works on the same output directory and the outcome reports it.
            var upgrade = await devEngine.ScaffoldWebAppAsync(ecomDir, "ecommerce", "ACME LUXE — Modern Store", null, explicitUserApproved: true);
            _output.WriteLine("=== DEV 2 (ITERATIVE UPGRADE) ===\n" + upgrade.Detail);
            Assert.True(upgrade.Succeeded, upgrade.Detail);
            Assert.Contains(ecomDir, upgrade.OutputDirectory);
            Assert.True(File.Exists(Path.Combine(ecomDir, "index.html")));

            // 3. Next.js app
            var nextDir = Path.Combine(root, "nextjs-app");
            var next = await webSkills.ScaffoldFrameworkProjectAsync(nextDir, "nextjs", "nextjs-app", "glass-cyber", explicitUserApproved: true);
            _output.WriteLine("=== DEV 3 (NEXT.JS) ===\n" + next.Detail);
            Assert.True(next.Succeeded, next.Detail);
            Assert.Equal("NEXTJS", next.Framework.ToUpperInvariant());
            Assert.True(Directory.GetFiles(nextDir, "*", SearchOption.AllDirectories).Length >= 3);

            // 4. Flutter mobile app
            var flutterDir = Path.Combine(root, "flutter-app");
            var flutter = await webSkills.ScaffoldFrameworkProjectAsync(flutterDir, "flutter", "flutter-app", "glass-cyber", explicitUserApproved: true);
            _output.WriteLine("=== DEV 4 (FLUTTER) ===\n" + flutter.Detail);
            Assert.True(flutter.Succeeded, flutter.Detail);
            Assert.Equal("FLUTTER", flutter.Framework.ToUpperInvariant());
            Assert.True(Directory.GetFiles(flutterDir, "*", SearchOption.AllDirectories).Length >= 3);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, true); } catch { }
        }
    }
}
